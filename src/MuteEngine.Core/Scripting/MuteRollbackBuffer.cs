using MuteEngine.Core.Persistence;

namespace MuteEngine.Core.Scripting;

internal sealed class MuteRollbackEntry
{
    public required MuteParsedScript Script { get; init; }
    public required MutePlayerSnapshot Snapshot { get; init; }
    public required MuteHistoryEntry[] AddedHistoryEntries { get; init; }
    public required MuteHistoryEntry? HistoryTailEntry { get; init; }
    public required bool BeatWasPreviouslySeen { get; init; }
}

/// <summary>
/// Bounded O(1) circular ring buffer storing immutable beat snapshots for Ren'Py-style Rollback
/// and Roll-Forward inside <see cref="MuteLivePlayer"/>.
/// </summary>
internal sealed class MuteRollbackBuffer
{
    private int _maxDepth;
    private MuteRollbackEntry?[] _ring;
    private int _head;
    private int _count;
    private int _cursor = -1;
    private bool _finishedFromTail;

    public MuteRollbackBuffer(int initialMaxDepth = MuteLivePlayer.DefaultMaxRollbackDepth)
    {
        _maxDepth = Math.Max(1, initialMaxDepth);
        _ring = new MuteRollbackEntry?[_maxDepth + 1];
    }

    public int MaxDepth => _maxDepth;
    public int Count => _count;
    public int Cursor => _cursor;
    public bool FinishedFromTail => _finishedFromTail;

    public bool CanRollback => _finishedFromTail ? _count > 0 : _cursor > 0;
    public bool CanRollForward => !_finishedFromTail && _cursor >= 0 && _cursor + 1 < _count;

    public MuteRollbackEntry? Current =>
        !_finishedFromTail && _cursor >= 0 && _cursor < _count ? Get(_cursor) : null;

    public MuteRollbackEntry? Get(int logicalIndex)
    {
        if (logicalIndex < 0 || logicalIndex >= _count || _ring.Length == 0)
            return null;

        return _ring[(_head + logicalIndex) % _ring.Length];
    }

    public void Push(MuteRollbackEntry entry)
    {
        TruncateAfterCursor();

        int capacity = _maxDepth + 1;
        if (_ring.Length != capacity)
            Resize(_maxDepth);

        if (_count == capacity)
        {
            _ring[_head] = entry;
            _head = (_head + 1) % capacity;
            _cursor = _count - 1;
        }
        else
        {
            int writeSlot = (_head + _count) % capacity;
            _ring[writeSlot] = entry;
            _count++;
            _cursor = _count - 1;
        }

        _finishedFromTail = false;
    }

    public bool TryStepBack(out MuteRollbackEntry? target)
    {
        if (!CanRollback)
        {
            target = null;
            return false;
        }

        int targetIdx = _finishedFromTail ? _count - 1 : _cursor - 1;
        target = Get(targetIdx);
        if (target == null)
            return false;

        _finishedFromTail = false;
        _cursor = targetIdx;
        return true;
    }

    public bool TryStepForward(out MuteRollbackEntry? target)
    {
        if (!CanRollForward)
        {
            target = null;
            return false;
        }

        int targetIdx = _cursor + 1;
        target = Get(targetIdx);
        if (target == null)
            return false;

        _cursor = targetIdx;
        return true;
    }

    public void TruncateAfterCursor()
    {
        _finishedFromTail = false;

        if (_cursor >= 0 && _cursor + 1 < _count)
        {
            int capacity = _ring.Length;
            for (int i = _cursor + 1; i < _count; i++)
            {
                _ring[(_head + i) % capacity] = null;
            }
            _count = _cursor + 1;
        }
    }

    public void Clear()
    {
        Array.Clear(_ring, 0, _ring.Length);
        _head = 0;
        _count = 0;
        _cursor = -1;
        _finishedFromTail = false;
    }

    public void MarkFinishedFromTail()
    {
        if (_count > 0 && _cursor == _count - 1)
        {
            _finishedFromTail = true;
        }
    }

    public void Resize(int newMaxDepth)
    {
        int clamped = Math.Max(1, newMaxDepth);
        if (clamped == _maxDepth && _ring.Length == clamped + 1)
            return;

        int newCapacity = clamped + 1;
        var newRing = new MuteRollbackEntry?[newCapacity];

        int keepCount = Math.Min(_count, newCapacity);
        int startLogical = _count - keepCount;
        if (_cursor >= 0 && startLogical > _cursor)
        {
            startLogical = Math.Max(0, _cursor - (newCapacity - 1));
            keepCount = Math.Min(_count - startLogical, newCapacity);
        }

        for (int i = 0; i < keepCount; i++)
        {
            newRing[i] = Get(startLogical + i);
        }

        _maxDepth = clamped;
        _ring = newRing;
        _head = 0;
        _count = keepCount;
        _cursor = _cursor >= 0
            ? Math.Clamp(_cursor - startLogical, 0, Math.Max(0, keepCount - 1))
            : -1;
    }

    public void CopyFrom(MuteRollbackBuffer source)
    {
        _maxDepth = source._maxDepth;
        _ring = new MuteRollbackEntry?[_maxDepth + 1];
        _head = 0;
        _count = source._count;
        _cursor = source._cursor;
        _finishedFromTail = source._finishedFromTail;
        for (int i = 0; i < source._count; i++)
        {
            _ring[i] = source.Get(i);
        }
    }
}
