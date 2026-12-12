using System.Globalization;
using MuteEngine.Core.Project;

namespace MuteEngine.Core.Scripting;

public static class MuteLinter
{
    public static void Lint(
        MuteParsedScript parsed,
        MuteProject? project = null,
        MuteProjectScriptIndex? scriptIndex = null,
        bool includeProjectAssetDiagnostics = true)
    {
        var inlineDeclaredChars = new HashSet<string>(StringComparer.Ordinal);
        CollectInlineCharDeclarations(parsed.Statements, inlineDeclaredChars);

        var definitelyAssigned = new Dictionary<string, MuteExprType>(StringComparer.Ordinal);
        var possiblyAssigned = new Dictionary<string, MuteExprType>(StringComparer.Ordinal);
        var knownChoiceKeys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        // 1. Seed externally-injected global characters
        foreach (var kv in parsed.Characters)
        {
            if (!inlineDeclaredChars.Contains(kv.Key))
            {
                definitelyAssigned[kv.Key] = MuteExprType.String;
                possiblyAssigned[kv.Key] = MuteExprType.String;
            }
        }

        // 2. Seed project-wide global variables
        if (scriptIndex != null)
        {
            foreach (var kv in scriptIndex.GlobalVariables)
            {
                if (!string.Equals(kv.Value.FilePath, parsed.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    definitelyAssigned[kv.Key] = kv.Value.InferredType;
                    possiblyAssigned[kv.Key] = kv.Value.InferredType;
                }
            }
        }

        // 3. Pre-seed top-level `char` and `global` declarations in this file so `storyline` blocks can reference
        // file-level characters/globals regardless of top-to-bottom declaration order at file top-level
        var topLevelBaseDef = new Dictionary<string, MuteExprType>(definitelyAssigned, StringComparer.Ordinal);
        var topLevelBasePos = new Dictionary<string, MuteExprType>(possiblyAssigned, StringComparer.Ordinal);
        foreach (var stmt in parsed.Statements)
        {
            if (stmt is MuteCharDeclStatement charDecl)
            {
                topLevelBaseDef[charDecl.Declaration.CharId] = MuteExprType.String;
                topLevelBasePos[charDecl.Declaration.CharId] = MuteExprType.String;
            }
            else if (stmt is MuteAssignmentStatement { IsGlobal: true } globalAssign)
            {
                MuteExprType inferred = InferQuickExprType(globalAssign.Expression, topLevelBaseDef);
                topLevelBaseDef[globalAssign.TargetVariable] = inferred;
                topLevelBasePos[globalAssign.TargetVariable] = inferred;
            }
        }

        string accumulatedBoxDialogue = string.Empty;
        LintStatementBlock(
            parsed,
            project,
            scriptIndex,
            parsed.Statements,
            definitelyAssigned,
            possiblyAssigned,
            knownChoiceKeys,
            topLevelBaseDef,
            topLevelBasePos,
            ref accumulatedBoxDialogue);

        if (project != null && includeProjectAssetDiagnostics)
        {
            LintProjectAssetNames(project, parsed.Diagnostics);
        }
    }

    private static MuteExprType InferQuickExprType(MuteExpr expr, Dictionary<string, MuteExprType> env)
    {
        return expr switch
        {
            MuteLiteralExpr lit => lit.Value.Kind switch
            {
                MuteValueKind.String => MuteExprType.String,
                MuteValueKind.Number => MuteExprType.Number,
                MuteValueKind.Bool => MuteExprType.Bool,
                _ => MuteExprType.Unknown
            },
            MuteVariableExpr v => env.GetValueOrDefault(v.Name, MuteExprType.Unknown),
            MuteUnaryExpr u => u.Op == MuteUnaryOp.Not ? MuteExprType.Bool : MuteExprType.Number,
            MuteBinaryExpr b => b.Op switch
            {
                MuteBinaryOp.Or or MuteBinaryOp.And or MuteBinaryOp.Equals or MuteBinaryOp.NotEquals or
                    MuteBinaryOp.GreaterThan or MuteBinaryOp.LessThan or MuteBinaryOp.GreaterOrEqual or MuteBinaryOp.LessOrEqual
                    => MuteExprType.Bool,
                MuteBinaryOp.Add => (InferQuickExprType(b.Left, env) == MuteExprType.String || InferQuickExprType(b.Right, env) == MuteExprType.String)
                    ? MuteExprType.String
                    : MuteExprType.Number,
                _ => MuteExprType.Number
            },
            MuteMatchInExpr => MuteExprType.Bool,
            MuteCallExpr c => string.Equals(c.FunctionName, "length", StringComparison.Ordinal) ||
                              string.Equals(c.FunctionName, "len", StringComparison.Ordinal)
                ? MuteExprType.Number
                : MuteExprType.String,
            _ => MuteExprType.Unknown
        };
    }

    private static void CollectInlineCharDeclarations(
        IReadOnlyList<MuteStatement> statements,
        HashSet<string> destination)
    {
        for (int i = 0; i < statements.Count; i++)
        {
            switch (statements[i])
            {
                case MuteCharDeclStatement charStmt:
                    destination.Add(charStmt.Declaration.CharId);
                    break;

                case MuteStorylineStatement storylineStmt:
                    CollectInlineCharDeclarations(storylineStmt.Body, destination);
                    break;

                case MuteIfChainStatement ifChain:
                    for (int b = 0; b < ifChain.Branches.Count; b++)
                        CollectInlineCharDeclarations(ifChain.Branches[b].Body, destination);
                    break;

                case MuteSwitchStatement switchStmt:
                    for (int c = 0; c < switchStmt.Cases.Count; c++)
                        CollectInlineCharDeclarations(switchStmt.Cases[c].Body, destination);
                    break;

                case MuteWhileStatement whileStmt:
                    CollectInlineCharDeclarations(whileStmt.Body, destination);
                    break;
            }
        }
    }

    private static bool BlockAlwaysTerminates(IReadOnlyList<MuteStatement> statements)
    {
        for (int i = statements.Count - 1; i >= 0; i--)
        {
            switch (statements[i])
            {
                case MuteJumpStatement:
                case MuteReturnStatement:
                case MuteBreakStatement:
                case MuteContinueStatement:
                    return true;
            }
        }
        return false;
    }

    private static Dictionary<string, HashSet<string>> CloneChoiceKeys(Dictionary<string, HashSet<string>> source)
    {
        var copy = new Dictionary<string, HashSet<string>>(source.Count, StringComparer.Ordinal);
        foreach (var kv in source)
        {
            copy[kv.Key] = new HashSet<string>(kv.Value, StringComparer.Ordinal);
        }
        return copy;
    }

    private static void LintStatementBlock(
        MuteParsedScript parsed,
        MuteProject? project,
        MuteProjectScriptIndex? scriptIndex,
        IReadOnlyList<MuteStatement> statements,
        Dictionary<string, MuteExprType> definitelyAssigned,
        Dictionary<string, MuteExprType> possiblyAssigned,
        Dictionary<string, HashSet<string>> knownChoiceKeys,
        Dictionary<string, MuteExprType> storylineBaseDef,
        Dictionary<string, MuteExprType> storylineBasePos,
        ref string accumulatedBoxDialogue)
    {
        for (int i = 0; i < statements.Count; i++)
        {
            switch (statements[i])
            {
                case MuteCharDeclStatement charDecl:
                    definitelyAssigned[charDecl.Declaration.CharId] = MuteExprType.String;
                    possiblyAssigned[charDecl.Declaration.CharId] = MuteExprType.String;
                    storylineBaseDef[charDecl.Declaration.CharId] = MuteExprType.String;
                    storylineBasePos[charDecl.Declaration.CharId] = MuteExprType.String;
                    break;

                case MuteInputStatement inputStmt:
                    definitelyAssigned[inputStmt.TargetVariable] = MuteExprType.String;
                    possiblyAssigned[inputStmt.TargetVariable] = MuteExprType.String;
                    knownChoiceKeys.Remove(inputStmt.TargetVariable);
                    break;

                case MuteInputChoiceStatement choiceStmt:
                {
                    if (parsed.Characters.ContainsKey(choiceStmt.TargetVariable))
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            parsed.FilePath,
                            choiceStmt.StartLine,
                            choiceStmt.TargetCol,
                            "MUTE087",
                            $"Cannot store 'input_choice' result in declared character '{choiceStmt.TargetVariable}' (would overwrite speaker nameplate). Use a separate choice variable."));
                    }

                    bool anyUnconditional = false;
                    var validKeys = new HashSet<string>(StringComparer.Ordinal);

                    for (int optIdx = 0; optIdx < choiceStmt.Options.Count; optIdx++)
                    {
                        var opt = choiceStmt.Options[optIdx];
                        if (!string.IsNullOrEmpty(opt.Key))
                            validKeys.Add(opt.Key);

                        foreach (var (varName, col) in opt.Interpolations)
                        {
                            ValidateVariableRead(
                                parsed,
                                varName,
                                opt.Line,
                                col,
                                definitelyAssigned,
                                possiblyAssigned,
                                out _);
                        }

                        if (opt.Condition != null)
                        {
                            var guardType = ValidateExpression(
                                parsed,
                                opt.Condition,
                                definitelyAssigned,
                                possiblyAssigned,
                                knownChoiceKeys);

                            if (guardType is not MuteExprType.Bool and not MuteExprType.Unknown)
                            {
                                parsed.Diagnostics.Add(new MuteDiagnostic(
                                    MuteDiagnosticSeverity.Error,
                                    parsed.FilePath,
                                    opt.Condition.Line,
                                    opt.Condition.StartCol,
                                    "MUTE076",
                                    $"Choice option 'if' condition must evaluate to true/false (got {DescribeType(guardType)})."));
                            }
                        }
                        else
                        {
                            anyUnconditional = true;
                        }
                    }

                    if (choiceStmt.Options.Count > 0 && !anyUnconditional)
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            parsed.FilePath,
                            choiceStmt.StartLine,
                            choiceStmt.TargetCol,
                            "MUTE089",
                            $"All options in 'input_choice {choiceStmt.TargetVariable}' are conditional; if every condition is false at runtime, no choices will be shown."));
                    }

                    definitelyAssigned[choiceStmt.TargetVariable] = MuteExprType.String;
                    possiblyAssigned[choiceStmt.TargetVariable] = MuteExprType.String;
                    knownChoiceKeys[choiceStmt.TargetVariable] = validKeys;
                    break;
                }

                case MuteAssignmentStatement assignStmt:
                {
                    MuteExprType rhsType = ValidateExpression(
                        parsed,
                        assignStmt.Expression,
                        definitelyAssigned,
                        possiblyAssigned,
                        knownChoiceKeys);

                    knownChoiceKeys.Remove(assignStmt.TargetVariable);

                    if (assignStmt.Op is MuteAssignOp.AddAssign or MuteAssignOp.SubAssign)
                    {
                        ValidateVariableRead(
                            parsed,
                            assignStmt.TargetVariable,
                            assignStmt.Line,
                            assignStmt.TargetCol,
                            definitelyAssigned,
                            possiblyAssigned,
                            out var existingType);

                        if (assignStmt.Op == MuteAssignOp.SubAssign &&
                            ((existingType is not MuteExprType.Number and not MuteExprType.Unknown) ||
                             (rhsType is not MuteExprType.Number and not MuteExprType.Unknown)))
                        {
                            parsed.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                parsed.FilePath,
                                assignStmt.Line,
                                assignStmt.OpCol,
                                "MUTE076",
                                "Operator '-=' requires numeric operands."));
                        }

                        MuteExprType resultType = assignStmt.Op == MuteAssignOp.SubAssign
                            ? MuteExprType.Number
                            : (existingType == MuteExprType.String || rhsType == MuteExprType.String)
                                ? MuteExprType.String
                                : MuteExprType.Number;

                        definitelyAssigned[assignStmt.TargetVariable] = resultType;
                        possiblyAssigned[assignStmt.TargetVariable] = MergeTypes(
                            possiblyAssigned.GetValueOrDefault(assignStmt.TargetVariable, resultType),
                            resultType);
                    }
                    else
                    {
                        definitelyAssigned[assignStmt.TargetVariable] = rhsType;
                        possiblyAssigned[assignStmt.TargetVariable] = possiblyAssigned.TryGetValue(assignStmt.TargetVariable, out var prev)
                            ? MergeTypes(prev, rhsType)
                            : rhsType;

                        if (assignStmt.IsGlobal || ReferenceEquals(statements, parsed.Statements))
                        {
                            storylineBaseDef[assignStmt.TargetVariable] = rhsType;
                            storylineBasePos[assignStmt.TargetVariable] = rhsType;
                        }
                    }
                    break;
                }

                case MuteStorylineStatement storylineStmt:
                {
                    var storyDef = new Dictionary<string, MuteExprType>(storylineBaseDef, StringComparer.Ordinal);
                    var storyPos = new Dictionary<string, MuteExprType>(storylineBasePos, StringComparer.Ordinal);
                    var storyChoices = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    string storyDialogue = string.Empty;

                    LintStatementBlock(
                        parsed,
                        project,
                        scriptIndex,
                        storylineStmt.Body,
                        storyDef,
                        storyPos,
                        storyChoices,
                        storylineBaseDef,
                        storylineBasePos,
                        ref storyDialogue);
                    break;
                }

                case MuteJumpStatement jumpStmt:
                {
                    bool found = scriptIndex != null
                        ? scriptIndex.Storylines.ContainsKey(jumpStmt.TargetStoryline) || parsed.Storylines.ContainsKey(jumpStmt.TargetStoryline)
                        : parsed.Storylines.ContainsKey(jumpStmt.TargetStoryline);

                    if (!found)
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            parsed.FilePath,
                            jumpStmt.Line,
                            jumpStmt.TargetCol,
                            "MUTE082",
                            $"Unknown storyline '{jumpStmt.TargetStoryline}'. Define it with: storyline \"{jumpStmt.TargetStoryline}\" {{ ... }}"));
                    }
                    break;
                }

                case MuteReturnStatement:
                case MuteBreakStatement:
                case MuteContinueStatement:
                    break;

                case MuteCreditsStatement creditsStmt:
                {
                    if (project != null && !project.CreditsKeys.Contains(creditsStmt.TargetCredits))
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            parsed.FilePath,
                            creditsStmt.Line,
                            creditsStmt.TargetCol,
                            "MUTE093",
                            $"Credits file '{creditsStmt.TargetCredits}.mcredits' not found in scripts/ (create scripts/{creditsStmt.TargetCredits}.mcredits)."));
                    }
                    break;
                }

                case MuteWhileStatement whileStmt:
                {
                    var condType = ValidateExpression(
                        parsed,
                        whileStmt.Condition,
                        definitelyAssigned,
                        possiblyAssigned,
                        knownChoiceKeys);

                    if (condType is not MuteExprType.Bool and not MuteExprType.Unknown)
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            parsed.FilePath,
                            whileStmt.HeaderLine,
                            whileStmt.Condition.StartCol,
                            "MUTE076",
                            $"Condition in 'while' must evaluate to true/false (got {DescribeType(condType)})."));
                    }

                    var loopDef = new Dictionary<string, MuteExprType>(definitelyAssigned, StringComparer.Ordinal);
                    var loopPos = new Dictionary<string, MuteExprType>(possiblyAssigned, StringComparer.Ordinal);
                    var loopChoices = CloneChoiceKeys(knownChoiceKeys);
                    string loopDialogue = accumulatedBoxDialogue;

                    LintStatementBlock(
                        parsed,
                        project,
                        scriptIndex,
                        whileStmt.Body,
                        loopDef,
                        loopPos,
                        loopChoices,
                        storylineBaseDef,
                        storylineBasePos,
                        ref loopDialogue);

                    foreach (var kv in loopPos)
                    {
                        possiblyAssigned[kv.Key] = possiblyAssigned.TryGetValue(kv.Key, out var existing)
                            ? MergeTypes(existing, kv.Value)
                            : kv.Value;
                    }
                    break;
                }

                case MuteSwitchStatement switchStmt:
                {
                    var targetType = ValidateExpression(
                        parsed,
                        switchStmt.Target,
                        definitelyAssigned,
                        possiblyAssigned,
                        knownChoiceKeys);

                    if (switchStmt.Cases.Count == 0)
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            parsed.FilePath,
                            switchStmt.StartLine,
                            switchStmt.Target.StartCol,
                            "MUTE085",
                            "Empty 'switch' block has no 'case' or 'default' branches."));
                        break;
                    }

                    HashSet<string>? targetChoiceKeys = null;
                    string? targetChoiceVarName = null;
                    if (switchStmt.Target is MuteVariableExpr switchVar &&
                        knownChoiceKeys.TryGetValue(switchVar.Name, out var cKeys) &&
                        cKeys.Count > 0)
                    {
                        targetChoiceKeys = cKeys;
                        targetChoiceVarName = switchVar.Name;
                    }

                    var seenCaseLiterals = new HashSet<string>(StringComparer.Ordinal);
                    string dialogueBeforeSwitch = accumulatedBoxDialogue;
                    string lastCaseDialogue = dialogueBeforeSwitch;
                    bool hasDefault = false;
                    var continuingBranchDefs = new List<Dictionary<string, MuteExprType>>(switchStmt.Cases.Count);

                    for (int c = 0; c < switchStmt.Cases.Count; c++)
                    {
                        var branch = switchStmt.Cases[c];
                        if (branch.IsDefault)
                        {
                            hasDefault = true;
                        }
                        else
                        {
                            for (int v = 0; v < branch.Values.Count; v++)
                            {
                                var valExpr = branch.Values[v];
                                var valType = ValidateExpression(
                                    parsed,
                                    valExpr,
                                    definitelyAssigned,
                                    possiblyAssigned,
                                    knownChoiceKeys);

                                if (targetType != MuteExprType.Unknown &&
                                    valType != MuteExprType.Unknown &&
                                    valType != targetType)
                                {
                                    parsed.Diagnostics.Add(new MuteDiagnostic(
                                        MuteDiagnosticSeverity.Error,
                                        parsed.FilePath,
                                        valExpr.Line,
                                        valExpr.StartCol,
                                        "MUTE076",
                                        $"Case value type {DescribeType(valType)} does not match switch target type {DescribeType(targetType)}."));
                                }

                                if (valExpr is MuteLiteralExpr litExpr)
                                {
                                    string sig = $"{litExpr.Value.Kind}:{litExpr.Value.ToDisplayString()}";
                                    if (!seenCaseLiterals.Add(sig))
                                    {
                                        parsed.Diagnostics.Add(new MuteDiagnostic(
                                            MuteDiagnosticSeverity.Warning,
                                            parsed.FilePath,
                                            litExpr.Line,
                                            litExpr.StartCol,
                                            "MUTE086",
                                            $"Duplicate case value '{litExpr.Value.ToDisplayString()}' in 'switch' block."));
                                    }

                                    if (targetChoiceKeys != null &&
                                        targetChoiceVarName != null &&
                                        litExpr.Value.Kind == MuteValueKind.String &&
                                        !targetChoiceKeys.Contains(litExpr.Value.StringValue))
                                    {
                                        parsed.Diagnostics.Add(new MuteDiagnostic(
                                            MuteDiagnosticSeverity.Warning,
                                            parsed.FilePath,
                                            litExpr.Line,
                                            litExpr.StartCol,
                                            "MUTE090",
                                            $"Case key \"{litExpr.Value.StringValue}\" does not match any option in 'input_choice {targetChoiceVarName}' (valid keys: {FormatKeyList(targetChoiceKeys)})."));
                                    }
                                }
                            }
                        }

                        var caseDef = new Dictionary<string, MuteExprType>(definitelyAssigned, StringComparer.Ordinal);
                        var casePos = new Dictionary<string, MuteExprType>(possiblyAssigned, StringComparer.Ordinal);
                        var caseChoices = CloneChoiceKeys(knownChoiceKeys);
                        string caseDialogue = dialogueBeforeSwitch;

                        LintStatementBlock(
                            parsed,
                            project,
                            scriptIndex,
                            branch.Body,
                            caseDef,
                            casePos,
                            caseChoices,
                            storylineBaseDef,
                            storylineBasePos,
                            ref caseDialogue);

                        if (!BlockAlwaysTerminates(branch.Body))
                        {
                            continuingBranchDefs.Add(caseDef);
                            lastCaseDialogue = caseDialogue;
                        }

                        foreach (var kv in casePos)
                        {
                            possiblyAssigned[kv.Key] = possiblyAssigned.TryGetValue(kv.Key, out var existing)
                                ? MergeTypes(existing, kv.Value)
                                : kv.Value;
                        }
                    }

                    bool exhaustiveViaChoiceKeys = !hasDefault &&
                                                   targetChoiceKeys != null &&
                                                   targetChoiceKeys.All(k => seenCaseLiterals.Contains($"String:{k}"));

                    if ((hasDefault || exhaustiveViaChoiceKeys) && continuingBranchDefs.Count > 0)
                    {
                        MergeCommonBranchAssignments(continuingBranchDefs, definitelyAssigned);
                    }

                    accumulatedBoxDialogue = lastCaseDialogue;
                    break;
                }

                case MuteIfChainStatement chainStmt:
                {
                    string dialogueBeforeChain = accumulatedBoxDialogue;
                    string lastBranchDialogue = dialogueBeforeChain;
                    bool hasFinalElse = false;
                    var continuingBranchDefs = new List<Dictionary<string, MuteExprType>>(chainStmt.Branches.Count);

                    for (int b = 0; b < chainStmt.Branches.Count; b++)
                    {
                        var branch = chainStmt.Branches[b];
                        if (branch.Condition != null)
                        {
                            var condType = ValidateExpression(
                                parsed,
                                branch.Condition,
                                definitelyAssigned,
                                possiblyAssigned,
                                knownChoiceKeys);

                            if (condType is not MuteExprType.Bool and not MuteExprType.Unknown)
                            {
                                parsed.Diagnostics.Add(new MuteDiagnostic(
                                    MuteDiagnosticSeverity.Error,
                                    parsed.FilePath,
                                    branch.HeaderLine,
                                    branch.Condition.StartCol,
                                    "MUTE076",
                                    $"Condition in 'if' must evaluate to true/false (got {DescribeType(condType)}). Use an operator like 'equals' or 'match_in'."));
                            }
                        }
                        else
                        {
                            hasFinalElse = true;
                        }

                        var branchDef = new Dictionary<string, MuteExprType>(definitelyAssigned, StringComparer.Ordinal);
                        var branchPos = new Dictionary<string, MuteExprType>(possiblyAssigned, StringComparer.Ordinal);
                        var branchChoices = CloneChoiceKeys(knownChoiceKeys);
                        string branchDialogue = dialogueBeforeChain;

                        LintStatementBlock(
                            parsed,
                            project,
                            scriptIndex,
                            branch.Body,
                            branchDef,
                            branchPos,
                            branchChoices,
                            storylineBaseDef,
                            storylineBasePos,
                            ref branchDialogue);

                        if (!BlockAlwaysTerminates(branch.Body))
                        {
                            continuingBranchDefs.Add(branchDef);
                            lastBranchDialogue = branchDialogue;
                        }

                        foreach (var kv in branchPos)
                        {
                            possiblyAssigned[kv.Key] = possiblyAssigned.TryGetValue(kv.Key, out var existing)
                                ? MergeTypes(existing, kv.Value)
                                : kv.Value;
                        }
                    }

                    if (hasFinalElse && continuingBranchDefs.Count > 0)
                    {
                        MergeCommonBranchAssignments(continuingBranchDefs, definitelyAssigned);
                    }

                    accumulatedBoxDialogue = lastBranchDialogue;
                    break;
                }

                case MuteBeatStatement beatStmt:
                {
                    LintBeat(
                        parsed,
                        project,
                        beatStmt.Beat,
                        definitelyAssigned,
                        possiblyAssigned,
                        ref accumulatedBoxDialogue);
                    break;
                }
            }
        }
    }

    private static void MergeCommonBranchAssignments(
        List<Dictionary<string, MuteExprType>> branchDefs,
        Dictionary<string, MuteExprType> definitelyAssigned)
    {
        foreach (var kv in branchDefs[0])
        {
            bool inEveryBranch = true;
            MuteExprType mergedType = kv.Value;
            for (int b = 1; b < branchDefs.Count; b++)
            {
                if (!branchDefs[b].TryGetValue(kv.Key, out var otherType))
                {
                    inEveryBranch = false;
                    break;
                }
                mergedType = MergeTypes(mergedType, otherType);
            }

            if (inEveryBranch)
            {
                definitelyAssigned[kv.Key] = mergedType;
            }
        }
    }

    private static string FormatKeyList(IEnumerable<string> keys) =>
        string.Join(", ", keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => $"\"{k}\""));

    private static void LintBeat(
        MuteParsedScript parsed,
        MuteProject? project,
        MuteStoryBeat beat,
        Dictionary<string, MuteExprType> definitelyAssigned,
        Dictionary<string, MuteExprType> possiblyAssigned,
        ref string accumulatedBoxDialogue)
    {
        foreach (var dir in beat.Directives)
        {
            LintDirective(dir, beat.ParagraphSpeakerId, parsed.FilePath, project, parsed);
            if (string.Equals(dir.Category, "clear", StringComparison.OrdinalIgnoreCase))
            {
                accumulatedBoxDialogue = string.Empty;
            }
        }

        foreach (var (varName, col) in beat.Interpolations)
        {
            ValidateVariableRead(
                parsed,
                varName,
                beat.Line,
                col,
                definitelyAssigned,
                possiblyAssigned,
                out _);
        }

        if (!beat.IsStandaloneSpeakerHeader && beat.DialogueText != null)
        {
            string estimatedBeatText = MuteInlineDialogue.Interpolate(
                beat.DialogueText,
                varName => parsed.Characters.TryGetValue(varName, out var cDecl) ? cDecl.DisplayName : varName);

            if (beat.StartsFreshBox || string.IsNullOrEmpty(accumulatedBoxDialogue))
            {
                accumulatedBoxDialogue = estimatedBeatText;
            }
            else
            {
                accumulatedBoxDialogue = MuteDialogueStyle.AppendBeatDialogue(accumulatedBoxDialogue, estimatedBeatText);
            }

            int visibleChars = MuteDialogueStyle.CountVisibleDialogueCharacters(accumulatedBoxDialogue);
            int wrappedRows = MuteDialogueStyle.EstimateWrappedRowCount(accumulatedBoxDialogue);
            int maxChars = MuteDialogueStyle.DefaultMaxDialogueChars;
            int maxRows = MuteDialogueStyle.DefaultMaxDialogueRows;

            if (visibleChars > maxChars)
            {
                parsed.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    parsed.FilePath,
                    beat.Line,
                    Math.Max(0, beat.DialogueStartCol),
                    "MUTE053",
                    $"Dialogue exceeds maximum {maxChars}-character limit ({visibleChars}/{maxChars} chars, ~{wrappedRows} rows). Split into another line."));
            }
            else if (wrappedRows > maxRows)
            {
                parsed.Diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    parsed.FilePath,
                    beat.Line,
                    Math.Max(0, beat.DialogueStartCol),
                    "MUTE053",
                    $"Dialogue spans {wrappedRows} rows, exceeding the {maxRows}-row dialogue box limit ({visibleChars}/{maxChars} chars)."));
            }
        }
    }

    private static MuteExprType ValidateExpression(
        MuteParsedScript parsed,
        MuteExpr expr,
        Dictionary<string, MuteExprType> definitelyAssigned,
        Dictionary<string, MuteExprType> possiblyAssigned,
        Dictionary<string, HashSet<string>>? knownChoiceKeys = null)
    {
        switch (expr)
        {
            case MuteErrorExpr:
                return MuteExprType.Unknown;

            case MuteLiteralExpr lit:
                return lit.Value.Kind switch
                {
                    MuteValueKind.String => MuteExprType.String,
                    MuteValueKind.Number => MuteExprType.Number,
                    MuteValueKind.Bool => MuteExprType.Bool,
                    _ => MuteExprType.Unknown
                };

            case MuteVariableExpr varExpr:
            {
                ValidateVariableRead(
                    parsed,
                    varExpr.Name,
                    varExpr.Line,
                    varExpr.StartCol,
                    definitelyAssigned,
                    possiblyAssigned,
                    out var varType);
                return varType;
            }

            case MuteUnaryExpr unary:
            {
                var operandType = ValidateExpression(parsed, unary.Operand, definitelyAssigned, possiblyAssigned, knownChoiceKeys);
                if (unary.Op == MuteUnaryOp.Not)
                {
                    if (operandType is not MuteExprType.Bool and not MuteExprType.Unknown)
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            parsed.FilePath,
                            unary.Line,
                            unary.StartCol,
                            "MUTE076",
                            $"Operator '{unary.OpText}' requires a boolean condition, not {DescribeType(operandType)}."));
                    }
                    return MuteExprType.Bool;
                }

                if (operandType is not MuteExprType.Number and not MuteExprType.Unknown)
                {
                    parsed.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        parsed.FilePath,
                            unary.Line,
                        unary.StartCol,
                        "MUTE076",
                        $"Unary '-' requires a numeric value, not {DescribeType(operandType)}."));
                }
                return MuteExprType.Number;
            }

            case MuteBinaryExpr bin:
            {
                var leftType = ValidateExpression(parsed, bin.Left, definitelyAssigned, possiblyAssigned, knownChoiceKeys);
                var rightType = ValidateExpression(parsed, bin.Right, definitelyAssigned, possiblyAssigned, knownChoiceKeys);

                switch (bin.Op)
                {
                    case MuteBinaryOp.Or:
                    case MuteBinaryOp.And:
                        if (leftType is not MuteExprType.Bool and not MuteExprType.Unknown)
                        {
                            parsed.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                parsed.FilePath,
                                bin.Left.Line,
                                bin.Left.StartCol,
                                "MUTE076",
                                $"Operator '{bin.OpText}' requires boolean conditions on both sides (left side is {DescribeType(leftType)}). To match multiple values, use 'match_in (\"a\", \"b\")'."));
                        }
                        if (rightType is not MuteExprType.Bool and not MuteExprType.Unknown)
                        {
                            parsed.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                parsed.FilePath,
                                bin.Right.Line,
                                bin.Right.StartCol,
                                "MUTE076",
                                $"Operator '{bin.OpText}' requires boolean conditions on both sides (right side is {DescribeType(rightType)}). To match multiple values, use 'match_in (\"a\", \"b\")'."));
                        }
                        return MuteExprType.Bool;

                    case MuteBinaryOp.Equals:
                    case MuteBinaryOp.NotEquals:
                        if (leftType != MuteExprType.Unknown &&
                            rightType != MuteExprType.Unknown &&
                            leftType != rightType)
                        {
                            parsed.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                parsed.FilePath,
                                bin.Line,
                                bin.Left.StartCol,
                                "MUTE076",
                                $"Cannot compare {DescribeType(leftType)} and {DescribeType(rightType)} with '{bin.OpText}'."));
                        }
                        else if (knownChoiceKeys != null)
                        {
                            CheckChoiceKeyEqualityComparison(parsed, bin.Left, bin.Right, knownChoiceKeys);
                            CheckChoiceKeyEqualityComparison(parsed, bin.Right, bin.Left, knownChoiceKeys);
                        }
                        return MuteExprType.Bool;

                    case MuteBinaryOp.GreaterThan:
                    case MuteBinaryOp.LessThan:
                    case MuteBinaryOp.GreaterOrEqual:
                    case MuteBinaryOp.LessOrEqual:
                        if ((leftType == MuteExprType.Bool || rightType == MuteExprType.Bool) ||
                            (leftType != MuteExprType.Unknown && rightType != MuteExprType.Unknown && leftType != rightType))
                        {
                            parsed.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                parsed.FilePath,
                                bin.Line,
                                bin.Left.StartCol,
                                "MUTE076",
                                $"Comparison operator '{bin.OpText}' requires matching numeric or string operands (got {DescribeType(leftType)} and {DescribeType(rightType)})."));
                        }
                        return MuteExprType.Bool;

                    case MuteBinaryOp.Add:
                        if (leftType == MuteExprType.String || rightType == MuteExprType.String)
                            return MuteExprType.String;
                        if (leftType == MuteExprType.Bool || rightType == MuteExprType.Bool)
                        {
                            parsed.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                parsed.FilePath,
                                bin.Line,
                                bin.Left.StartCol,
                                "MUTE076",
                                "Operator '+' requires numeric or string operands."));
                        }
                        return (leftType == MuteExprType.Unknown || rightType == MuteExprType.Unknown)
                            ? MuteExprType.Unknown
                            : MuteExprType.Number;

                    case MuteBinaryOp.Subtract:
                    case MuteBinaryOp.Multiply:
                    case MuteBinaryOp.Divide:
                    case MuteBinaryOp.Modulo:
                        if ((leftType is not MuteExprType.Number and not MuteExprType.Unknown) ||
                            (rightType is not MuteExprType.Number and not MuteExprType.Unknown))
                        {
                            parsed.Diagnostics.Add(new MuteDiagnostic(
                                MuteDiagnosticSeverity.Error,
                                parsed.FilePath,
                                bin.Line,
                                bin.Left.StartCol,
                                "MUTE076",
                                $"Arithmetic operator '{bin.OpText}' requires numeric operands."));
                        }
                        return MuteExprType.Number;
                }
                return MuteExprType.Unknown;
            }

            case MuteMatchInExpr matchIn:
            {
                var targetType = ValidateExpression(parsed, matchIn.Target, definitelyAssigned, possiblyAssigned, knownChoiceKeys);
                HashSet<string>? choiceKeys = null;
                string? choiceVarName = null;
                if (knownChoiceKeys != null &&
                    matchIn.Target is MuteVariableExpr targetVar &&
                    knownChoiceKeys.TryGetValue(targetVar.Name, out var foundKeys) &&
                    foundKeys.Count > 0)
                {
                    choiceKeys = foundKeys;
                    choiceVarName = targetVar.Name;
                }

                for (int i = 0; i < matchIn.Candidates.Count; i++)
                {
                    var cand = matchIn.Candidates[i];
                    var candType = ValidateExpression(parsed, cand, definitelyAssigned, possiblyAssigned, knownChoiceKeys);
                    if (targetType != MuteExprType.Unknown &&
                        candType != MuteExprType.Unknown &&
                        targetType != candType)
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            parsed.FilePath,
                            cand.Line,
                            cand.StartCol,
                            "MUTE076",
                            $"Candidate type {DescribeType(candType)} in '{matchIn.OpText}' does not match target type {DescribeType(targetType)}."));
                    }
                    else if (choiceKeys != null &&
                             choiceVarName != null &&
                             cand is MuteLiteralExpr { Value.Kind: MuteValueKind.String } candLit &&
                             !choiceKeys.Contains(candLit.Value.StringValue))
                    {
                        parsed.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            parsed.FilePath,
                            candLit.Line,
                            candLit.StartCol,
                            "MUTE090",
                            $"Choice key \"{candLit.Value.StringValue}\" does not match any option in 'input_choice {choiceVarName}' (valid keys: {FormatKeyList(choiceKeys)})."));
                    }
                }
                return MuteExprType.Bool;
            }

            case MuteCallExpr call:
            {
                if (MuteKeywords.RenamedBuiltinFunctions.TryGetValue(call.FunctionName, out string? replacementFn))
                {
                    parsed.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        parsed.FilePath,
                        call.Line,
                        call.StartCol,
                        "MUTE074",
                        $"Built-in function '{call.FunctionName}(...)' was renamed to '{replacementFn}(...)'."));
                    for (int i = 0; i < call.Arguments.Count; i++)
                        ValidateExpression(parsed, call.Arguments[i], definitelyAssigned, possiblyAssigned, knownChoiceKeys);
                    return string.Equals(replacementFn, "length", StringComparison.Ordinal)
                        ? MuteExprType.Number
                        : MuteExprType.String;
                }

                if (!MuteKeywords.BuiltinFunctions.Contains(call.FunctionName))
                {
                    parsed.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        parsed.FilePath,
                        call.Line,
                        call.StartCol,
                        "MUTE074",
                        $"Unknown function '{call.FunctionName}'. Built-in functions: normalized, lowercase, uppercase, trim, length."));
                    for (int i = 0; i < call.Arguments.Count; i++)
                        ValidateExpression(parsed, call.Arguments[i], definitelyAssigned, possiblyAssigned, knownChoiceKeys);
                    return MuteExprType.Unknown;
                }

                if (call.Arguments.Count != 1)
                {
                    parsed.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        parsed.FilePath,
                        call.Line,
                        call.StartCol,
                        "MUTE074",
                        $"Function '{call.FunctionName}' expects exactly 1 argument, but got {call.Arguments.Count}."));
                }

                for (int i = 0; i < call.Arguments.Count; i++)
                    ValidateExpression(parsed, call.Arguments[i], definitelyAssigned, possiblyAssigned, knownChoiceKeys);

                return string.Equals(call.FunctionName, "length", StringComparison.Ordinal)
                    ? MuteExprType.Number
                    : MuteExprType.String;
            }

            default:
                return MuteExprType.Unknown;
        }
    }

    private static void CheckChoiceKeyEqualityComparison(
        MuteParsedScript parsed,
        MuteExpr maybeVar,
        MuteExpr maybeLiteral,
        Dictionary<string, HashSet<string>> knownChoiceKeys)
    {
        if (maybeVar is MuteVariableExpr varExpr &&
            maybeLiteral is MuteLiteralExpr { Value.Kind: MuteValueKind.String } strLit &&
            knownChoiceKeys.TryGetValue(varExpr.Name, out var validKeys) &&
            validKeys.Count > 0 &&
            !validKeys.Contains(strLit.Value.StringValue))
        {
            parsed.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Warning,
                parsed.FilePath,
                strLit.Line,
                strLit.StartCol,
                "MUTE090",
                $"Choice key \"{strLit.Value.StringValue}\" does not match any option in 'input_choice {varExpr.Name}' (valid keys: {FormatKeyList(validKeys)})."));
        }
    }

    private static void ValidateVariableRead(
        MuteParsedScript parsed,
        string variableName,
        int line,
        int col,
        Dictionary<string, MuteExprType> definitelyAssigned,
        Dictionary<string, MuteExprType> possiblyAssigned,
        out MuteExprType resolvedType)
    {
        if (definitelyAssigned.TryGetValue(variableName, out resolvedType))
            return;

        if (possiblyAssigned.TryGetValue(variableName, out resolvedType))
        {
            parsed.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Warning,
                parsed.FilePath,
                line,
                col,
                "MUTE078",
                $"Variable '{variableName}' may not be assigned on all branches before being read here."));
            return;
        }

        resolvedType = MuteExprType.Unknown;
        parsed.Diagnostics.Add(new MuteDiagnostic(
            MuteDiagnosticSeverity.Error,
            parsed.FilePath,
            line,
            col,
            "MUTE077",
            $"Variable '{variableName}' is used before being declared or assigned. Declare with 'char {variableName} = ...', 'global {variableName} = ...', 'input_text {variableName}', 'input_choice {variableName} [...]', or '{variableName} = ...' first."));
    }

    private static MuteExprType MergeTypes(MuteExprType a, MuteExprType b) =>
        a == b ? a : MuteExprType.Unknown;

    private static string DescribeType(MuteExprType t) => t switch
    {
        MuteExprType.String => "string",
        MuteExprType.Number => "number",
        MuteExprType.Bool => "bool",
        _ => "value"
    };

    public static void LintDirective(
        MuteDirectiveItem dir,
        string? activeSpeaker,
        string filePath,
        MuteProject? project,
        MuteParsedScript result)
    {
        string cat = dir.Category.ToLowerInvariant();
        string? effectiveSpeaker = dir.SubjectCharId ?? activeSpeaker;

        if (!MuteKeywords.ValidDirectiveCategories.Contains(cat))
        {
            result.Diagnostics.Add(new MuteDiagnostic(
                MuteDiagnosticSeverity.Error,
                filePath,
                dir.Line,
                dir.StartCol,
                "MUTE040",
                $"Unknown directive category '{dir.Category}'. Valid categories: expression, position, bg, transition, bgm, sfx, hide, show, clear, pause."));
            return;
        }

        switch (cat)
        {
            case "position":
            case "pos":
                if (string.IsNullOrEmpty(dir.Target) || !MuteKeywords.ValidPositions.Contains(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE041",
                        $"Invalid position '{dir.Target ?? ""}'. Valid positions: {string.Join(", ", MuteKeywords.OrderedPositions)}."));
                }
                break;

            case "transition":
            case "trans":
                if (string.IsNullOrEmpty(dir.Target) || !MuteKeywords.ValidTransitions.Contains(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE042",
                        $"Unknown transition '{dir.Target ?? ""}'. Standard transitions: {string.Join(", ", MuteKeywords.OrderedTransitions)}."));
                }
                break;

            case "expression":
            case "expr":
                if (string.IsNullOrEmpty(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE043",
                        "Expression directive requires an expression name (e.g., *expression.annoyed*)."));
                }
                else if (string.IsNullOrEmpty(effectiveSpeaker))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE044",
                        $"*expression.{dir.Target}* used without an active speaker or *show.<char>* subject."));
                }
                else if (project != null)
                {
                    if (!project.CharacterExpressions.TryGetValue(effectiveSpeaker, out var exprs) || !exprs.Contains(dir.Target))
                    {
                        result.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Warning,
                            filePath,
                            dir.Line,
                            dir.StartCol,
                            "MUTE045",
                            $"Missing sprite file for '{effectiveSpeaker}' expression '{dir.Target}' (expected assets/sprites/{effectiveSpeaker}/{dir.Target}.png, .gif, .webp, or .apng)."));
                    }
                }
                break;

            case "show":
                if (!string.IsNullOrEmpty(dir.Target) && !result.Characters.ContainsKey(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE052",
                        $"Undeclared character '{dir.Target}' in *show.{dir.Target}*. Declare it first with: char {dir.Target} = \"Name\""));
                }
                break;

            case "bg":
            case "background":
                if (string.IsNullOrEmpty(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE046",
                        "Background directive requires an asset name (e.g., *bg.classroom*)."));
                }
                else if (project != null && !string.Equals(dir.Target, "none", StringComparison.OrdinalIgnoreCase) && !project.BackgroundKeys.Contains(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE047",
                        $"Background asset '{dir.Target}' not found in assets/bg/ ({dir.Target}.png, .jpg, .webp, or .gif)."));
                }
                break;

            case "bgm":
            case "music":
                if (string.IsNullOrEmpty(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE048",
                        "BGM directive requires an audio name or 'stop' (e.g., *bgm.rain_loop* or *bgm.stop*)."));
                }
                else if (project != null && !string.Equals(dir.Target, "stop", StringComparison.OrdinalIgnoreCase) && !project.BgmKeys.Contains(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE049",
                        $"BGM audio '{dir.Target}' not found in assets/bgm/ ({dir.Target}.ogg, .mp3, or .wav)."));
                }
                break;

            case "sfx":
            case "sound":
                if (string.IsNullOrEmpty(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Error,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE050",
                        "SFX directive requires an audio name (e.g., *sfx.chair*)."));
                }
                else if (project != null && !project.SfxKeys.Contains(dir.Target))
                {
                    result.Diagnostics.Add(new MuteDiagnostic(
                        MuteDiagnosticSeverity.Warning,
                        filePath,
                        dir.Line,
                        dir.StartCol,
                        "MUTE051",
                        $"SFX audio '{dir.Target}' not found in assets/sfx/ ({dir.Target}.ogg, .mp3, or .wav)."));
                }
                break;

            case "pause":
            case "wait":
                if (!string.IsNullOrEmpty(dir.Target))
                {
                    if (!double.TryParse(dir.Target, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) ||
                        double.IsNaN(seconds) ||
                        double.IsInfinity(seconds) ||
                        seconds < 0.0)
                    {
                        result.Diagnostics.Add(new MuteDiagnostic(
                            MuteDiagnosticSeverity.Error,
                            filePath,
                            dir.Line,
                            dir.StartCol,
                            "MUTE054",
                            $"Invalid {cat} duration '{dir.Target}'. Expected seconds (e.g., *{cat}.1.5*) or bare *{cat}* to wait for click."));
                    }
                }
                break;
        }
    }

    public static void LintProjectAssetNames(MuteProject project, List<MuteDiagnostic> diagnostics)
    {
        foreach (var entry in project.Entries)
        {
            if (entry.IsIgnored || entry.IsDirectory || entry.Category is "other" or "scripts")
                continue;

            string stem = entry.AssetKey;
            if (MuteKeywords.BannedIdentifiersAndFilenames.Contains(stem))
            {
                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Error,
                    entry.RelativePath,
                    0,
                    0,
                    "MUTE060",
                    $"Asset filename '{entry.FileName}' uses banned reserved keyword '{stem}'. Please rename the file."));
            }

            if (stem.Contains(' ') || stem.Contains('.') || stem.Contains('*'))
            {
                diagnostics.Add(new MuteDiagnostic(
                    MuteDiagnosticSeverity.Warning,
                    entry.RelativePath,
                    0,
                    0,
                    "MUTE061",
                    $"Asset filename '{entry.FileName}' contains spaces or special characters. Use snake_case (a-z, 0-9, _)."));
            }
        }
    }
}
