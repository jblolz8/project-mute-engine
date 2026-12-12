using System.Text;
using Brutal.GlfwApi;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Studio.Editor;

public enum MuteDocumentKind
{
    MuteScript = 0,
    ProjectJson = 1,
    MuteIgnore = 2,
    MuteCredits = 3
}

public readonly record struct PendingEditorInput(
    bool IsChar,
    uint Codepoint,
    GlfwKey Key,
    GlfwModifier Mods,
    bool IsRepeat = false);

public readonly record struct EditorSnapshot(
    string[] Lines,
    int CursorLine,
    int CursorCol,
    int SelectionAnchorLine,
    int SelectionAnchorCol,
    int Revision);

public sealed class OpenScriptTab
{
    private const int MaxUndoHistory = 200;
    private readonly List<EditorSnapshot> _undoStack = new();
    private readonly List<EditorSnapshot> _redoStack = new();
    private int _nextRevision = 1;
    private int _savedRevision = 0;

    public required string FullPath { get; set; }
    public required string FileName { get; set; }
    public MuteDocumentKind DocumentKind => ResolveDocumentKind(FileName);
    public List<string> Lines { get; } = new();
    public int Revision { get; private set; } = 0;

    public static MuteDocumentKind ResolveDocumentKind(string? fileNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath))
            return MuteDocumentKind.MuteScript;

        string name = Path.GetFileName(fileNameOrPath.Trim());
        if (string.Equals(name, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase))
            return MuteDocumentKind.ProjectJson;
        if (string.Equals(name, MuteProject.MuteIgnoreFileName, StringComparison.OrdinalIgnoreCase))
            return MuteDocumentKind.MuteIgnore;
        if (MuteAssetTypes.IsCreditsFile(name))
            return MuteDocumentKind.MuteCredits;
        return MuteDocumentKind.MuteScript;
    }

    public static bool IsEditableTextFile(string? fileNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath))
            return false;

        string name = Path.GetFileName(fileNameOrPath.Trim());
        return MuteAssetTypes.IsScriptFile(name) ||
               MuteAssetTypes.IsCreditsFile(name) ||
               string.Equals(name, MuteProject.ProjectFileName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, MuteProject.MuteIgnoreFileName, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsDirty
    {
        get => Revision != _savedRevision;
        set
        {
            if (!value)
                _savedRevision = Revision;
            else if (Revision == _savedRevision)
                Revision = _nextRevision++;
        }
    }

    public void MarkSaved()
    {
        _savedRevision = Revision;
    }
    public int CursorLine { get; set; }
    public int CursorCol { get; set; }
    public int SelectionAnchorLine { get; set; } = -1;
    public int SelectionAnchorCol { get; set; } = -1;
    public MuteParsedScript Parsed { get; set; } = null!;

    public bool HasSelection =>
        SelectionAnchorLine >= 0 &&
        SelectionAnchorCol >= 0 &&
        (SelectionAnchorLine != CursorLine || SelectionAnchorCol != CursorCol);

    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;

    public string GetFullText() => string.Join("\n", Lines);

    public void EnsureValidCursor()
    {
        if (Lines.Count == 0)
            Lines.Add(string.Empty);

        CursorLine = Math.Clamp(CursorLine, 0, Lines.Count - 1);
        string line = Lines[CursorLine] ?? string.Empty;
        Lines[CursorLine] = line;
        CursorCol = Math.Clamp(CursorCol, 0, line.Length);

        if (SelectionAnchorLine >= 0)
        {
            SelectionAnchorLine = Math.Clamp(SelectionAnchorLine, 0, Lines.Count - 1);
            string anchorLine = Lines[SelectionAnchorLine] ?? string.Empty;
            Lines[SelectionAnchorLine] = anchorLine;
            SelectionAnchorCol = Math.Clamp(SelectionAnchorCol, 0, anchorLine.Length);
        }
    }

    public void ClearSelection()
    {
        SelectionAnchorLine = -1;
        SelectionAnchorCol = -1;
    }

    public void StartSelectionIfNone()
    {
        EnsureValidCursor();
        if (SelectionAnchorLine < 0 || SelectionAnchorCol < 0)
        {
            SelectionAnchorLine = CursorLine;
            SelectionAnchorCol = CursorCol;
        }
    }

    public void SelectAll()
    {
        EnsureValidCursor();
        SelectionAnchorLine = 0;
        SelectionAnchorCol = 0;
        CursorLine = Lines.Count - 1;
        CursorCol = Lines[CursorLine].Length;
    }

    public void SelectWordAt(int line, int col)
    {
        EnsureValidCursor();
        line = Math.Clamp(line, 0, Lines.Count - 1);
        string text = Lines[line];
        if (text.Length == 0)
        {
            CursorLine = line;
            CursorCol = 0;
            ClearSelection();
            return;
        }

        col = Math.Clamp(col, 0, text.Length - 1);
        bool isWord = IsWordChar(text[col]);
        bool isSpace = char.IsWhiteSpace(text[col]);

        int start = col;
        while (start > 0 && ClassifyChar(text[start - 1]) == (isWord ? 1 : isSpace ? 2 : 3))
            start--;

        int end = col + 1;
        while (end < text.Length && ClassifyChar(text[end]) == (isWord ? 1 : isSpace ? 2 : 3))
            end++;

        SelectionAnchorLine = line;
        SelectionAnchorCol = start;
        CursorLine = line;
        CursorCol = end;
    }

    public void SelectLine(int line)
    {
        EnsureValidCursor();
        line = Math.Clamp(line, 0, Lines.Count - 1);
        SelectionAnchorLine = line;
        SelectionAnchorCol = 0;
        CursorLine = line;
        CursorCol = Lines[line].Length;
    }

    public void SelectLineRange(int anchorLine, int targetLine)
    {
        EnsureValidCursor();
        anchorLine = Math.Clamp(anchorLine, 0, Lines.Count - 1);
        targetLine = Math.Clamp(targetLine, 0, Lines.Count - 1);

        if (targetLine >= anchorLine)
        {
            SelectionAnchorLine = anchorLine;
            SelectionAnchorCol = 0;
            CursorLine = targetLine;
            CursorCol = Lines[targetLine].Length;
        }
        else
        {
            SelectionAnchorLine = anchorLine;
            SelectionAnchorCol = Lines[anchorLine].Length;
            CursorLine = targetLine;
            CursorCol = 0;
        }
    }

    public void DeleteCurrentLine()
    {
        EnsureValidCursor();
        PushUndoSnapshot();

        if (Lines.Count <= 1)
        {
            Lines[0] = string.Empty;
            CursorLine = 0;
            CursorCol = 0;
        }
        else
        {
            Lines.RemoveAt(CursorLine);
            if (CursorLine >= Lines.Count)
                CursorLine = Lines.Count - 1;
            CursorCol = Math.Min(CursorCol, Lines[CursorLine].Length);
        }

        ClearSelection();
    }

    public (int StartLine, int StartCol, int EndLine, int EndCol) GetOrderedSelection()
    {
        EnsureValidCursor();
        if (!HasSelection)
            return (CursorLine, CursorCol, CursorLine, CursorCol);

        if (SelectionAnchorLine < CursorLine ||
            (SelectionAnchorLine == CursorLine && SelectionAnchorCol <= CursorCol))
        {
            return (SelectionAnchorLine, SelectionAnchorCol, CursorLine, CursorCol);
        }

        return (CursorLine, CursorCol, SelectionAnchorLine, SelectionAnchorCol);
    }

    public string GetSelectedText()
    {
        if (!HasSelection)
            return string.Empty;

        var (sLine, sCol, eLine, eCol) = GetOrderedSelection();
        if (sLine == eLine)
        {
            return Lines[sLine].Substring(sCol, eCol - sCol);
        }

        var sb = new StringBuilder();
        sb.Append(Lines[sLine][sCol..]);
        for (int i = sLine + 1; i < eLine; i++)
        {
            sb.Append('\n');
            sb.Append(Lines[i]);
        }
        sb.Append('\n');
        sb.Append(Lines[eLine][..eCol]);
        return sb.ToString();
    }

    public int GetSelectedCharCount()
    {
        if (!HasSelection)
            return 0;

        var (sLine, sCol, eLine, eCol) = GetOrderedSelection();
        if (sLine == eLine)
            return eCol - sCol;

        int count = (Lines[sLine].Length - sCol) + 1 + eCol;
        for (int i = sLine + 1; i < eLine; i++)
        {
            count += Lines[i].Length + 1;
        }
        return count;
    }

    public void PushUndoSnapshot()
    {
        EnsureValidCursor();
        var snap = CaptureSnapshot();
        if (_undoStack.Count >= MaxUndoHistory)
            _undoStack.RemoveAt(0);
        _undoStack.Add(snap);
        _redoStack.Clear();
        Revision = _nextRevision++;
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0)
            return false;

        _redoStack.Add(CaptureSnapshot());
        var snap = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        RestoreSnapshot(snap);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0)
            return false;

        _undoStack.Add(CaptureSnapshot());
        var snap = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        RestoreSnapshot(snap);
        return true;
    }

    private EditorSnapshot CaptureSnapshot() =>
        new(Lines.ToArray(), CursorLine, CursorCol, SelectionAnchorLine, SelectionAnchorCol, Revision);

    private void RestoreSnapshot(EditorSnapshot snap)
    {
        Lines.Clear();
        Lines.AddRange(snap.Lines.Length > 0 ? snap.Lines : [string.Empty]);
        CursorLine = snap.CursorLine;
        CursorCol = snap.CursorCol;
        SelectionAnchorLine = snap.SelectionAnchorLine;
        SelectionAnchorCol = snap.SelectionAnchorCol;
        Revision = snap.Revision;
        EnsureValidCursor();
    }

    public bool DeleteSelection(bool recordUndo = true)
    {
        if (!HasSelection)
            return false;

        if (recordUndo)
            PushUndoSnapshot();

        var (sLine, sCol, eLine, eCol) = GetOrderedSelection();
        if (sLine == eLine)
        {
            Lines[sLine] = Lines[sLine].Remove(sCol, eCol - sCol);
        }
        else
        {
            string prefix = Lines[sLine][..sCol];
            string suffix = Lines[eLine][eCol..];
            Lines[sLine] = prefix + suffix;
            Lines.RemoveRange(sLine + 1, eLine - sLine);
        }

        CursorLine = sLine;
        CursorCol = sCol;
        ClearSelection();
        return true;
    }

    public bool MoveCursorUp(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
            StartSelectionIfNone();
        else
            ClearSelection();

        if (CursorLine <= 0)
            return false;

        CursorLine--;
        CursorCol = Math.Min(CursorCol, Lines[CursorLine].Length);
        return true;
    }

    public bool MoveCursorDown(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
            StartSelectionIfNone();
        else
            ClearSelection();

        if (CursorLine + 1 >= Lines.Count)
            return false;

        CursorLine++;
        CursorCol = Math.Min(CursorCol, Lines[CursorLine].Length);
        return true;
    }

    public void MoveCursorLeft(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
        {
            StartSelectionIfNone();
        }
        else if (HasSelection)
        {
            var (sLine, sCol, _, _) = GetOrderedSelection();
            CursorLine = sLine;
            CursorCol = sCol;
            ClearSelection();
            return;
        }
        else
        {
            ClearSelection();
        }

        if (CursorCol > 0)
        {
            CursorCol--;
        }
        else if (CursorLine > 0)
        {
            CursorLine--;
            CursorCol = Lines[CursorLine].Length;
        }
    }

    public void MoveCursorRight(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
        {
            StartSelectionIfNone();
        }
        else if (HasSelection)
        {
            var (_, _, eLine, eCol) = GetOrderedSelection();
            CursorLine = eLine;
            CursorCol = eCol;
            ClearSelection();
            return;
        }
        else
        {
            ClearSelection();
        }

        if (CursorCol < Lines[CursorLine].Length)
        {
            CursorCol++;
        }
        else if (CursorLine + 1 < Lines.Count)
        {
            CursorLine++;
            CursorCol = 0;
        }
    }

    public void MoveCursorWordLeft(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
            StartSelectionIfNone();
        else
            ClearSelection();

        if (CursorCol == 0)
        {
            if (CursorLine > 0)
            {
                CursorLine--;
                CursorCol = Lines[CursorLine].Length;
            }
            return;
        }

        string line = Lines[CursorLine];
        int col = CursorCol;
        while (col > 0 && char.IsWhiteSpace(line[col - 1]))
            col--;

        if (col > 0)
        {
            bool wordChar = IsWordChar(line[col - 1]);
            while (col > 0 && !char.IsWhiteSpace(line[col - 1]) && IsWordChar(line[col - 1]) == wordChar)
                col--;
        }

        CursorCol = col;
    }

    public void MoveCursorWordRight(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
            StartSelectionIfNone();
        else
            ClearSelection();

        string line = Lines[CursorLine];
        if (CursorCol >= line.Length)
        {
            if (CursorLine + 1 < Lines.Count)
            {
                CursorLine++;
                CursorCol = 0;
            }
            return;
        }

        int col = CursorCol;
        if (char.IsWhiteSpace(line[col]))
        {
            while (col < line.Length && char.IsWhiteSpace(line[col]))
                col++;
        }
        else
        {
            bool wordChar = IsWordChar(line[col]);
            while (col < line.Length && !char.IsWhiteSpace(line[col]) && IsWordChar(line[col]) == wordChar)
                col++;
            while (col < line.Length && char.IsWhiteSpace(line[col]))
                col++;
        }

        CursorCol = col;
    }

    public void MoveCursorHome(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
            StartSelectionIfNone();
        else
            ClearSelection();

        string line = Lines[CursorLine];
        int firstNonSpace = 0;
        while (firstNonSpace < line.Length && char.IsWhiteSpace(line[firstNonSpace]))
            firstNonSpace++;

        // Smart Home (VS Code / Notepad++): toggle between first non-whitespace column and column 0
        CursorCol = (CursorCol == firstNonSpace) ? 0 : firstNonSpace;
    }

    public void MoveCursorEnd(bool extendSelection = false)
    {
        EnsureValidCursor();
        if (extendSelection)
            StartSelectionIfNone();
        else
            ClearSelection();

        CursorCol = Lines[CursorLine].Length;
    }

    public void SplitLineAtCursor(bool preserveIndent = true)
    {
        PushUndoSnapshot();
        if (HasSelection)
            DeleteSelection(recordUndo: false);

        EnsureValidCursor();
        string current = Lines[CursorLine];
        int splitCol = Math.Clamp(CursorCol, 0, current.Length);
        string leftPart = current[..splitCol];
        string rightPart = current[splitCol..];

        string outerIndent = string.Empty;
        string indentPrefix = string.Empty;
        string leftTrimmed = string.Empty;
        if (preserveIndent)
        {
            int firstNonWs = 0;
            int visualIndent = 0;
            while (firstNonWs < current.Length && char.IsWhiteSpace(current[firstNonWs]))
            {
                visualIndent += current[firstNonWs] == '\t' ? MuteScriptFormatter.TabSpaceWidth : 1;
                firstNonWs++;
            }

            // Preserve indentation when already on a tab or >= 2-space continuation line,
            // while staying at column 0 for unindented lines until the user explicitly indents.
            int prefixLen = Math.Min(splitCol, firstNonWs);
            if (prefixLen > 0 && visualIndent >= MuteScriptFormatter.TabSpaceWidth)
            {
                int prefixVisual = 0;
                for (int i = 0; i < prefixLen; i++)
                    prefixVisual += current[i] == '\t' ? MuteScriptFormatter.TabSpaceWidth : 1;

                if (prefixVisual >= MuteScriptFormatter.TabSpaceWidth)
                    outerIndent = current[..prefixLen];
            }

            indentPrefix = outerIndent;
            leftTrimmed = DocumentKind == MuteDocumentKind.MuteScript
                ? StripTrailingCommentOutsideStrings(leftPart).TrimEnd()
                : leftPart.TrimEnd();
            if (DocumentKind == MuteDocumentKind.ProjectJson)
            {
                if (leftTrimmed.EndsWith('{') || leftTrimmed.EndsWith('['))
                    indentPrefix += "  ";
            }
            else if (DocumentKind == MuteDocumentKind.MuteScript)
            {
                if (leftTrimmed.EndsWith('{') || leftTrimmed.EndsWith('[') || IsSwitchCaseHeaderWithoutInlineBody(leftTrimmed))
                {
                    indentPrefix += "\t";
                }
            }

            // Smart 3-line block expansion when pressing Enter directly between '{' and '}' (or '[' and ']')
            if (DocumentKind != MuteDocumentKind.MuteIgnore &&
                (leftTrimmed.EndsWith('{') || leftTrimmed.EndsWith('[')))
            {
                char expectedClose = leftTrimmed.EndsWith('{') ? '}' : ']';
                string rightTrimmedStart = rightPart.TrimStart();
                if (rightTrimmedStart.StartsWith(expectedClose))
                {
                    Lines[CursorLine] = leftPart;
                    Lines.Insert(CursorLine + 1, indentPrefix);
                    Lines.Insert(CursorLine + 2, outerIndent + rightTrimmedStart);
                    CursorLine++;
                    CursorCol = indentPrefix.Length;
                    ClearSelection();
                    return;
                }
            }
        }

        Lines[CursorLine] = leftPart;
        Lines.Insert(CursorLine + 1, indentPrefix + rightPart);
        CursorLine++;
        CursorCol = indentPrefix.Length;
        ClearSelection();
    }

    private static bool IsSwitchCaseHeaderWithoutInlineBody(string trimmedLine)
    {
        if (!trimmedLine.EndsWith(':'))
            return false;
        string trimmedStart = trimmedLine.TrimStart();
        return trimmedStart.StartsWith("case ", StringComparison.Ordinal) ||
               string.Equals(trimmedStart, "default:", StringComparison.Ordinal);
    }

    private static string StripTrailingCommentOutsideStrings(string text)
    {
        bool inStr = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inStr)
            {
                if (ch == '\\' && i + 1 < text.Length)
                {
                    i++;
                    continue;
                }
                if (ch == '"')
                    inStr = false;
                continue;
            }

            if (ch == '"')
                inStr = true;
            else if (ch == '/' && i + 1 < text.Length && text[i + 1] == '/')
                return text[..i];
        }
        return text;
    }

    public bool BackspaceAtCursor(bool wordMode = false, bool autoClosingPairs = true)
    {
        EnsureValidCursor();
        if (HasSelection)
            return DeleteSelection(recordUndo: true);

        if (wordMode && CursorCol > 0)
        {
            PushUndoSnapshot();
            StartSelectionIfNone();
            MoveCursorWordLeft(extendSelection: true);
            return DeleteSelection(recordUndo: false);
        }

        string current = Lines[CursorLine];
        if (CursorCol > 0)
        {
            // Paired Backspace: remove both delimiters when deleting inside empty "", {}, or (in .mscript only) **
            if (autoClosingPairs && CursorCol < current.Length && DocumentKind != MuteDocumentKind.MuteIgnore)
            {
                char prevChar = current[CursorCol - 1];
                char nextChar = current[CursorCol];
                bool isEmptyQuotePair = prevChar == '"' && nextChar == '"' && !IsOddBackslashRunEndingAt(current, CursorCol - 2);
                bool isEmptyBracePair = prevChar == '{' && nextChar == '}' && !IsOddBackslashRunEndingAt(current, CursorCol - 2);
                bool isEmptyStarPair = DocumentKind == MuteDocumentKind.MuteScript && prevChar == '*' && nextChar == '*';
                if (isEmptyQuotePair || isEmptyBracePair || isEmptyStarPair)
                {
                    PushUndoSnapshot();
                    Lines[CursorLine] = current.Remove(CursorCol - 1, 2);
                    CursorCol--;
                    return true;
                }
            }

            PushUndoSnapshot();
            Lines[CursorLine] = current.Remove(CursorCol - 1, 1);
            CursorCol--;
            return true;
        }

        if (CursorLine > 0)
        {
            PushUndoSnapshot();
            string prev = Lines[CursorLine - 1];
            int newCol = prev.Length;
            Lines[CursorLine - 1] = prev + current;
            Lines.RemoveAt(CursorLine);
            CursorLine--;
            CursorCol = newCol;
            return true;
        }

        return false;
    }

    public bool DeleteAtCursor(bool wordMode = false)
    {
        EnsureValidCursor();
        if (HasSelection)
            return DeleteSelection(recordUndo: true);

        string current = Lines[CursorLine];
        if (wordMode && CursorCol < current.Length)
        {
            PushUndoSnapshot();
            StartSelectionIfNone();
            MoveCursorWordRight(extendSelection: true);
            return DeleteSelection(recordUndo: false);
        }

        if (CursorCol < current.Length)
        {
            PushUndoSnapshot();
            Lines[CursorLine] = current.Remove(CursorCol, 1);
            return true;
        }

        if (CursorLine + 1 < Lines.Count)
        {
            PushUndoSnapshot();
            Lines[CursorLine] = current + Lines[CursorLine + 1];
            Lines.RemoveAt(CursorLine + 1);
            return true;
        }

        return false;
    }

    public void InsertTypedCharacter(string ch, bool autoClosingPairs = true)
    {
        EnsureValidCursor();

        bool allowQuoteOrBracePair = DocumentKind != MuteDocumentKind.MuteIgnore;
        bool allowStarPair = DocumentKind == MuteDocumentKind.MuteScript;
        if (!autoClosingPairs ||
            !((ch == "\"" && allowQuoteOrBracePair) ||
              (ch == "*" && allowStarPair) ||
              ((ch == "{" || ch == "}") && allowQuoteOrBracePair)))
        {
            PushUndoSnapshot();
            if (HasSelection)
                DeleteSelection(recordUndo: false);

            InsertTextAtCursorWithoutUndo(ch);
            ClearSelection();
            return;
        }

        // Smart wrap: if text is selected and user types '"', '*', or '{', wrap the selection
        if (HasSelection)
        {
            if (ch == "{")
            {
                WrapOrUnwrapSelection("{", "}");
                return;
            }
            if (ch == "\"" || ch == "*")
            {
                WrapSelectionWithDelimiter(ch);
                return;
            }

            PushUndoSnapshot();
            DeleteSelection(recordUndo: false);
            InsertTextAtCursorWithoutUndo(ch);
            ClearSelection();
            return;
        }

        string line = Lines[CursorLine];
        int col = Math.Clamp(CursorCol, 0, line.Length);
        AnalyzeLineDelimiterState(
            line,
            col,
            out bool inComment,
            out bool inStringBefore,
            out bool escapedBeforeCursor,
            out bool inDirectiveBefore,
            out int totalUnescapedQuotesOutsideComments,
            out int totalStarsOutsideStringsAndComments);

        if (!inComment)
        {
            if (ch == "\"")
            {
                if (inStringBefore)
                {
                    if (!escapedBeforeCursor && col < line.Length && line[col] == '"')
                    {
                        // Type-over existing closing quote
                        CursorCol = col + 1;
                        ClearSelection();
                        return;
                    }

                    // Either writing an escaped \" or closing an unclosed string -> insert single quote
                    PushUndoSnapshot();
                    Lines[CursorLine] = line.Insert(col, "\"");
                    CursorCol = col + 1;
                    ClearSelection();
                    return;
                }

                // Outside string: auto-close "" only when quotes on this line are balanced and not inside a directive or glued before word/quote
                if (!inDirectiveBefore &&
                    totalUnescapedQuotesOutsideComments % 2 == 0 &&
                    (col >= line.Length || (!IsWordChar(line[col]) && line[col] != '"')))
                {
                    PushUndoSnapshot();
                    Lines[CursorLine] = line.Insert(col, "\"\"");
                    CursorCol = col + 1;
                    ClearSelection();
                    return;
                }
            }
            else if (ch == "*" && !inStringBefore && !MuteLexer.IsNonBeatStatementLine(line))
            {
                if (inDirectiveBefore)
                {
                    if (col < line.Length && line[col] == '*')
                    {
                        // Type-over existing closing asterisk
                        CursorCol = col + 1;
                        ClearSelection();
                        return;
                    }

                    // Closing an unclosed directive block -> insert single '*'
                    PushUndoSnapshot();
                    Lines[CursorLine] = line.Insert(col, "*");
                    CursorCol = col + 1;
                    ClearSelection();
                    return;
                }

                // Outside string and directive: auto-close ** when asterisks on this line are balanced and not glued before word/star/dot
                if (totalStarsOutsideStringsAndComments % 2 == 0 &&
                    (col >= line.Length || (!IsWordChar(line[col]) && line[col] != '*' && line[col] != '.')))
                {
                    PushUndoSnapshot();
                    Lines[CursorLine] = line.Insert(col, "**");
                    CursorCol = col + 1;
                    ClearSelection();
                    return;
                }
            }
            else if (ch == "}")
            {
                if (!escapedBeforeCursor && col < line.Length && line[col] == '}')
                {
                    // Type-over existing closing curly brace
                    CursorCol = col + 1;
                    ClearSelection();
                    return;
                }
            }
            else if (ch == "{")
            {
                if (inStringBefore)
                {
                    // Inside a .mscript dialogue/speaker string: auto-close {} for variable interpolation {var}
                    if (DocumentKind == MuteDocumentKind.MuteScript &&
                        !escapedBeforeCursor &&
                        (col >= line.Length || (!IsWordChar(line[col]) && line[col] != '}')))
                    {
                        PushUndoSnapshot();
                        Lines[CursorLine] = line.Insert(col, "{}");
                        CursorCol = col + 1;
                        ClearSelection();
                        return;
                    }
                }
                else if (!inDirectiveBefore)
                {
                    // Outside string & directive: auto-close {} for storyline/if/else/switch/while blocks and JSON objects
                    if (col >= line.Length ||
                        char.IsWhiteSpace(line[col]) ||
                        line[col] is '}' or ']' or ')' or ',' or ';')
                    {
                        PushUndoSnapshot();
                        Lines[CursorLine] = line.Insert(col, "{}");
                        CursorCol = col + 1;
                        ClearSelection();
                        return;
                    }
                }
            }
        }

        // Default single-character insert (e.g. inside // comments, '*' inside dialogue string, or completing an unbalanced delimiter)
        PushUndoSnapshot();
        Lines[CursorLine] = line.Insert(col, ch);
        CursorCol = col + 1;
        ClearSelection();
    }

    public void InsertTextAtCursor(string text)
    {
        EnsureValidCursor();

        // Smart wrap: if text is selected and user types '"', '*' (in .mscript), or '{', wrap the selection
        if (HasSelection)
        {
            if (text == "{" && DocumentKind != MuteDocumentKind.MuteIgnore)
            {
                WrapOrUnwrapSelection("{", "}");
                return;
            }

            if ((text == "\"" && DocumentKind != MuteDocumentKind.MuteIgnore) ||
                (text == "*" && DocumentKind == MuteDocumentKind.MuteScript))
            {
                WrapSelectionWithDelimiter(text);
                return;
            }
        }

        PushUndoSnapshot();
        if (HasSelection)
            DeleteSelection(recordUndo: false);

        InsertTextAtCursorWithoutUndo(text);
        ClearSelection();
    }

    private void WrapSelectionWithDelimiter(string delimiter)
    {
        PushUndoSnapshot();
        var (sLine, sCol, eLine, eCol) = GetOrderedSelection();
        Lines[eLine] = Lines[eLine].Insert(eCol, delimiter);
        Lines[sLine] = Lines[sLine].Insert(sCol, delimiter);

        SelectionAnchorLine = sLine;
        SelectionAnchorCol = sCol + delimiter.Length;
        CursorLine = eLine;
        CursorCol = (sLine == eLine) ? eCol + delimiter.Length : eCol;
    }

    public bool WrapOrUnwrapSelection(string openTag, string closeTag)
    {
        EnsureValidCursor();
        if (string.IsNullOrEmpty(openTag) || string.IsNullOrEmpty(closeTag))
            return false;

        if (!HasSelection)
        {
            PushUndoSnapshot();
            string curLine = Lines[CursorLine];
            int col = Math.Clamp(CursorCol, 0, curLine.Length);
            Lines[CursorLine] = curLine.Insert(col, openTag + closeTag);
            CursorCol = col + openTag.Length;
            ClearSelection();
            return true;
        }

        var (sLine, sCol, eLine, eCol) = GetOrderedSelection();
        if (sLine == eLine)
        {
            string line = Lines[sLine];
            int selLen = eCol - sCol;

            // 1. Check if selection itself starts with openTag (or matching [tag=...]) and ends with closeTag
            if (TryMatchClosingBracketTagName(closeTag, out ReadOnlySpan<char> tagFamily) &&
                TryUnwrapParameterizedBracketSelection(line, sLine, sCol, eCol, tagFamily, closeTag))
            {
                return true;
            }

            if (selLen >= openTag.Length + closeTag.Length &&
                line.AsSpan(sCol, openTag.Length).Equals(openTag, StringComparison.OrdinalIgnoreCase) &&
                line.AsSpan(eCol - closeTag.Length, closeTag.Length).Equals(closeTag, StringComparison.OrdinalIgnoreCase))
            {
                PushUndoSnapshot();
                Lines[sLine] = line.Remove(eCol - closeTag.Length, closeTag.Length).Remove(sCol, openTag.Length);
                SelectionAnchorLine = sLine;
                SelectionAnchorCol = sCol;
                CursorLine = sLine;
                CursorCol = eCol - openTag.Length - closeTag.Length;
                return true;
            }

            // 2. Check if openTag immediately precedes selection and closeTag immediately follows selection
            if (sCol >= openTag.Length &&
                eCol + closeTag.Length <= line.Length &&
                line.AsSpan(sCol - openTag.Length, openTag.Length).Equals(openTag, StringComparison.OrdinalIgnoreCase) &&
                line.AsSpan(eCol, closeTag.Length).Equals(closeTag, StringComparison.OrdinalIgnoreCase))
            {
                PushUndoSnapshot();
                Lines[sLine] = line.Remove(eCol, closeTag.Length).Remove(sCol - openTag.Length, openTag.Length);
                SelectionAnchorLine = sLine;
                SelectionAnchorCol = sCol - openTag.Length;
                CursorLine = sLine;
                CursorCol = eCol - openTag.Length;
                return true;
            }
        }

        PushUndoSnapshot();
        Lines[eLine] = Lines[eLine].Insert(eCol, closeTag);
        Lines[sLine] = Lines[sLine].Insert(sCol, openTag);
        SelectionAnchorLine = sLine;
        SelectionAnchorCol = sCol + openTag.Length;
        CursorLine = eLine;
        CursorCol = (sLine == eLine) ? eCol + openTag.Length : eCol;
        return true;
    }

    private static bool TryMatchClosingBracketTagName(string closeTag, out ReadOnlySpan<char> tagName)
    {
        tagName = default;
        if (closeTag.Length < 4 || closeTag[0] != '[' || closeTag[1] != '/' || closeTag[^1] != ']')
            return false;

        tagName = closeTag.AsSpan(2, closeTag.Length - 3).Trim();
        return !tagName.IsEmpty;
    }

    private static bool IsMatchingOpenBracketTag(ReadOnlySpan<char> candidate, ReadOnlySpan<char> tagFamily)
    {
        if (candidate.Length < tagFamily.Length + 2 || candidate[0] != '[' || candidate[^1] != ']')
            return false;

        ReadOnlySpan<char> inner = candidate[1..^1].Trim();
        if (inner.Equals(tagFamily, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!inner.StartsWith(tagFamily, StringComparison.OrdinalIgnoreCase))
            return false;

        ReadOnlySpan<char> rest = inner[tagFamily.Length..].TrimStart();
        return !rest.IsEmpty && rest[0] == '=';
    }

    private bool TryUnwrapParameterizedBracketSelection(
        string line,
        int sLine,
        int sCol,
        int eCol,
        ReadOnlySpan<char> tagFamily,
        string closeTag)
    {
        int selLen = eCol - sCol;

        // Case A: Selection itself includes [tag=...]...[/tag]
        if (selLen >= closeTag.Length + tagFamily.Length + 2 &&
            line[sCol] == '[' &&
            line.AsSpan(eCol - closeTag.Length, closeTag.Length).Equals(closeTag, StringComparison.OrdinalIgnoreCase))
        {
            int openEnd = line.IndexOf(']', sCol + 1);
            if (openEnd > sCol && openEnd < eCol - closeTag.Length)
            {
                int foundOpenLen = openEnd - sCol + 1;
                if (IsMatchingOpenBracketTag(line.AsSpan(sCol, foundOpenLen), tagFamily))
                {
                    PushUndoSnapshot();
                    Lines[sLine] = line.Remove(eCol - closeTag.Length, closeTag.Length).Remove(sCol, foundOpenLen);
                    SelectionAnchorLine = sLine;
                    SelectionAnchorCol = sCol;
                    CursorLine = sLine;
                    CursorCol = eCol - foundOpenLen - closeTag.Length;
                    return true;
                }
            }
        }

        // Case B: [tag=...] immediately precedes selection and [/tag] immediately follows selection
        if (sCol >= tagFamily.Length + 2 &&
            line[sCol - 1] == ']' &&
            eCol + closeTag.Length <= line.Length &&
            line.AsSpan(eCol, closeTag.Length).Equals(closeTag, StringComparison.OrdinalIgnoreCase))
        {
            int openStart = line.LastIndexOf('[', sCol - 2);
            if (openStart >= 0)
            {
                int foundOpenLen = sCol - openStart;
                if (IsMatchingOpenBracketTag(line.AsSpan(openStart, foundOpenLen), tagFamily))
                {
                    PushUndoSnapshot();
                    Lines[sLine] = line.Remove(eCol, closeTag.Length).Remove(openStart, foundOpenLen);
                    SelectionAnchorLine = sLine;
                    SelectionAnchorCol = sCol - foundOpenLen;
                    CursorLine = sLine;
                    CursorCol = eCol - foundOpenLen;
                    return true;
                }
            }
        }

        return false;
    }

    public bool WrapOrUnwrapSelectionEscapedQuotes()
    {
        EnsureValidCursor();
        var (sLine, sCol, _, _) = HasSelection
            ? GetOrderedSelection()
            : (CursorLine, CursorCol, CursorLine, CursorCol);

        string line = Lines[Math.Clamp(sLine, 0, Lines.Count - 1)];
        AnalyzeLineDelimiterState(
            line,
            Math.Clamp(sCol, 0, line.Length),
            out _,
            out bool inStringBefore,
            out _,
            out _,
            out _,
            out _);

        string quotePair = inStringBefore ? "\\\"" : "\"";
        return WrapOrUnwrapSelection(quotePair, quotePair);
    }

    public void ApplyCompletion(int replaceStartCol, int replaceLength, string insertText)
    {
        EnsureValidCursor();
        PushUndoSnapshot();

        string line = Lines[CursorLine];
        int safeStart = Math.Clamp(replaceStartCol, 0, line.Length);
        int safeLen = Math.Clamp(replaceLength, 0, line.Length - safeStart);

        Lines[CursorLine] = line.Remove(safeStart, safeLen).Insert(safeStart, insertText);
        CursorCol = safeStart + insertText.Length;
        ClearSelection();
    }

    public bool ReplaceSpanOnLine(int lineIndex, int startCol, int length, string newText, bool recordUndo = true)
    {
        EnsureValidCursor();
        if (lineIndex < 0 || lineIndex >= Lines.Count)
            return false;

        string line = Lines[lineIndex] ?? string.Empty;
        if (startCol < 0 || length < 0 || startCol + length > line.Length)
            return false;

        string currentSlice = line.Substring(startCol, length);
        if (string.Equals(currentSlice, newText, StringComparison.Ordinal))
            return false;

        if (recordUndo)
        {
            PushUndoSnapshot();
        }
        else
        {
            Revision = _nextRevision++;
        }

        int delta = newText.Length - length;
        Lines[lineIndex] = line.Remove(startCol, length).Insert(startCol, newText);

        if (CursorLine == lineIndex)
        {
            if (CursorCol >= startCol + length)
                CursorCol += delta;
            else if (CursorCol > startCol)
                CursorCol = startCol + newText.Length;
        }

        if (SelectionAnchorLine == lineIndex)
        {
            if (SelectionAnchorCol >= startCol + length)
                SelectionAnchorCol += delta;
            else if (SelectionAnchorCol > startCol)
                SelectionAnchorCol = startCol + newText.Length;
        }

        EnsureValidCursor();
        return true;
    }

    public bool MoveLinesVertical(int direction)
    {
        EnsureValidCursor();
        var (sLine, _, eLine, _) = GetOrderedSelection();

        if (direction < 0)
        {
            if (sLine <= 0)
                return false;

            PushUndoSnapshot();
            string above = Lines[sLine - 1];
            Lines.RemoveAt(sLine - 1);
            Lines.Insert(eLine, above);
            CursorLine--;
            if (SelectionAnchorLine >= 0)
                SelectionAnchorLine--;
            return true;
        }
        else
        {
            if (eLine + 1 >= Lines.Count)
                return false;

            PushUndoSnapshot();
            string below = Lines[eLine + 1];
            Lines.RemoveAt(eLine + 1);
            Lines.Insert(sLine, below);
            CursorLine++;
            if (SelectionAnchorLine >= 0)
                SelectionAnchorLine++;
            return true;
        }
    }

    public void DuplicateLineOrSelection()
    {
        EnsureValidCursor();
        PushUndoSnapshot();

        if (HasSelection)
        {
            string selected = GetSelectedText();
            var (_, _, eLine, eCol) = GetOrderedSelection();
            CursorLine = eLine;
            CursorCol = eCol;
            ClearSelection();
            InsertTextAtCursorWithoutUndo(selected);
        }
        else
        {
            string lineCopy = Lines[CursorLine];
            Lines.Insert(CursorLine + 1, lineCopy);
            CursorLine++;
        }
    }

    public void ToggleLineComment()
    {
        if (DocumentKind == MuteDocumentKind.ProjectJson)
            return;

        string marker = DocumentKind == MuteDocumentKind.MuteIgnore ? "#" : "//";
        string markerWithSpace = marker + " ";

        EnsureValidCursor();
        PushUndoSnapshot();

        var (sLine, _, eLine, _) = GetOrderedSelection();
        bool allCommented = true;
        for (int i = sLine; i <= eLine; i++)
        {
            string trimmed = Lines[i].TrimStart();
            if (!trimmed.StartsWith(marker, StringComparison.Ordinal))
            {
                allCommented = false;
                break;
            }
        }

        for (int i = sLine; i <= eLine; i++)
        {
            string line = Lines[i];
            if (allCommented)
            {
                int idx = line.IndexOf(marker, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    int mLen = marker.Length;
                    int removeLen = (idx + mLen < line.Length && line[idx + mLen] == ' ') ? (mLen + 1) : mLen;
                    Lines[i] = line.Remove(idx, removeLen);
                    if (i == CursorLine && CursorCol > idx)
                        CursorCol = Math.Max(idx, CursorCol - removeLen);
                    if (i == SelectionAnchorLine && SelectionAnchorCol > idx)
                        SelectionAnchorCol = Math.Max(idx, SelectionAnchorCol - removeLen);
                }
            }
            else
            {
                Lines[i] = markerWithSpace + line;
                if (i == CursorLine)
                    CursorCol += markerWithSpace.Length;
                if (i == SelectionAnchorLine)
                    SelectionAnchorCol += markerWithSpace.Length;
            }
        }
    }

    public bool IndentOrUnindentLines(bool unindent)
    {
        EnsureValidCursor();
        var (sLine, _, eLine, _) = GetOrderedSelection();

        if (!unindent && !HasSelection)
        {
            InsertTextAtCursor("\t");
            return true;
        }

        bool changed = false;

        for (int i = sLine; i <= eLine; i++)
        {
            string line = Lines[i];
            if (unindent)
            {
                int removeCount = 0;
                if (line.Length > 0 && line[0] == '\t')
                {
                    removeCount = 1;
                }
                else
                {
                    while (removeCount < MuteScriptFormatter.TabSpaceWidth && removeCount < line.Length && line[removeCount] == ' ')
                        removeCount++;
                }

                if (removeCount > 0)
                {
                    if (!changed)
                    {
                        PushUndoSnapshot();
                        changed = true;
                    }

                    Lines[i] = line[removeCount..];
                    if (i == CursorLine)
                        CursorCol = Math.Max(0, CursorCol - Math.Min(CursorCol, removeCount));
                    if (i == SelectionAnchorLine)
                        SelectionAnchorCol = Math.Max(0, SelectionAnchorCol - Math.Min(SelectionAnchorCol, removeCount));
                }
            }
            else
            {
                if (!changed)
                {
                    PushUndoSnapshot();
                    changed = true;
                }

                Lines[i] = "\t" + line;
                if (i == CursorLine)
                    CursorCol += 1;
                if (i == SelectionAnchorLine)
                    SelectionAnchorCol += 1;
            }
        }

        return changed;
    }

    public bool FormatDocument()
    {
        EnsureValidCursor();
        List<string> formattedLines;
        switch (DocumentKind)
        {
            case MuteDocumentKind.ProjectJson:
                formattedLines = MuteConfigValidator.FormatProjectJsonLines(Lines, out bool jsonOk);
                if (!jsonOk)
                    return false;
                break;
            case MuteDocumentKind.MuteIgnore:
                formattedLines = MuteConfigValidator.FormatMuteIgnoreLines(Lines);
                break;
            case MuteDocumentKind.MuteCredits:
                formattedLines = Lines.Select(static l => (l ?? string.Empty).TrimEnd()).ToList();
                break;
            default:
                formattedLines = MuteScriptFormatter.FormatLines(Lines);
                break;
        }

        bool identical = formattedLines.Count == Lines.Count;
        if (identical)
        {
            for (int i = 0; i < formattedLines.Count; i++)
            {
                if (!string.Equals(formattedLines[i], Lines[i], StringComparison.Ordinal))
                {
                    identical = false;
                    break;
                }
            }
        }

        if (identical)
            return false;

        int mappedCursorLine = DocumentKind == MuteDocumentKind.ProjectJson
            ? CursorLine
            : MapLineIndexAfterFormat(Lines, CursorLine);

        PushUndoSnapshot();
        Lines.Clear();
        Lines.AddRange(formattedLines);

        CursorLine = Math.Clamp(mappedCursorLine, 0, Lines.Count - 1);
        CursorCol = Math.Clamp(CursorCol, 0, Lines[CursorLine].Length);
        ClearSelection();
        return true;
    }

    public bool CutCurrentLine(out string cutText)
    {
        EnsureValidCursor();
        PushUndoSnapshot();
        cutText = Lines[CursorLine] + "\n";

        if (Lines.Count == 1)
        {
            Lines[0] = string.Empty;
            CursorCol = 0;
        }
        else
        {
            Lines.RemoveAt(CursorLine);
            if (CursorLine >= Lines.Count)
                CursorLine = Lines.Count - 1;
            CursorCol = Math.Min(CursorCol, Lines[CursorLine].Length);
        }

        ClearSelection();
        return true;
    }

    private void InsertTextAtCursorWithoutUndo(string text)
    {
        string[] parts = text.Split('\n');
        for (int i = 0; i < parts.Length; i++)
        {
            string line = Lines[CursorLine];
            int col = Math.Clamp(CursorCol, 0, line.Length);
            if (i == 0)
            {
                Lines[CursorLine] = line.Insert(col, parts[0]);
                CursorCol = col + parts[0].Length;
            }
            else
            {
                string current = Lines[CursorLine];
                int splitCol = Math.Clamp(CursorCol, 0, current.Length);
                string left = current[..splitCol];
                string right = current[splitCol..];
                Lines[CursorLine] = left;
                Lines.Insert(CursorLine + 1, parts[i] + right);
                CursorLine++;
                CursorCol = parts[i].Length;
            }
        }
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int ClassifyChar(char c)
    {
        if (IsWordChar(c))
            return 1;
        if (char.IsWhiteSpace(c))
            return 2;
        return 3;
    }

    private static bool IsOddBackslashRunEndingAt(string line, int index)
    {
        int backslashes = 0;
        for (int i = index; i >= 0 && i < line.Length && line[i] == '\\'; i--)
            backslashes++;
        return (backslashes % 2) == 1;
    }

    private static void AnalyzeLineDelimiterState(
        string line,
        int cursorCol,
        out bool inComment,
        out bool inStringBefore,
        out bool escapedBeforeCursor,
        out bool inDirectiveBefore,
        out int totalUnescapedQuotesOutsideComments,
        out int totalStarsOutsideStringsAndComments)
    {
        inComment = false;
        inStringBefore = false;
        escapedBeforeCursor = false;
        inDirectiveBefore = false;
        totalUnescapedQuotesOutsideComments = 0;
        totalStarsOutsideStringsAndComments = 0;

        bool curInString = false;
        int starsBefore = 0;

        for (int i = 0; i < line.Length; i++)
        {
            if (i == cursorCol)
            {
                inStringBefore = curInString;
                escapedBeforeCursor = curInString && IsOddBackslashRunEndingAt(line, cursorCol - 1);
                inDirectiveBefore = !curInString && (starsBefore % 2 == 1);
            }

            char c = line[i];
            if (curInString)
            {
                if (c == '\\' && i + 1 < line.Length)
                {
                    // If cursor lands right between '\' and the next char, capture state at i + 1
                    if (i + 1 == cursorCol)
                    {
                        inStringBefore = true;
                        escapedBeforeCursor = true;
                        inDirectiveBefore = false;
                    }
                    i++;
                    continue;
                }

                if (c == '"')
                {
                    curInString = false;
                    totalUnescapedQuotesOutsideComments++;
                }
            }
            else
            {
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    if (cursorCol >= i + 2)
                        inComment = true;
                    break;
                }

                if (c == '"')
                {
                    curInString = true;
                    totalUnescapedQuotesOutsideComments++;
                }
                else if (c == '*')
                {
                    totalStarsOutsideStringsAndComments++;
                    if (i < cursorCol)
                        starsBefore++;
                }
            }
        }

        if (cursorCol >= line.Length && !inComment)
        {
            inStringBefore = curInString;
            escapedBeforeCursor = curInString && IsOddBackslashRunEndingAt(line, line.Length - 1);
            inDirectiveBefore = !curInString && (starsBefore % 2 == 1);
        }
    }

    private static int MapLineIndexAfterFormat(IReadOnlyList<string> oldLines, int oldCursorLine)
    {
        int clamped = Math.Clamp(oldCursorLine, 0, Math.Max(0, oldLines.Count - 1));
        int outIndex = -1;
        int consecutiveBlanks = 0;
        for (int i = 0; i <= clamped && i < oldLines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(oldLines[i]))
            {
                consecutiveBlanks++;
                if (consecutiveBlanks <= 1)
                    outIndex++;
            }
            else
            {
                consecutiveBlanks = 0;
                outIndex++;
            }
        }

        return Math.Max(0, outIndex);
    }
}
