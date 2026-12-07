namespace Blackglass.Trace.Core;

/// <summary>
/// Lays two logs out side by side. Entries are handed over in time order, each with the side
/// it belongs to, and come out as two columns of rows. With alignment on, the columns have the
/// same number of rows: entries from the two sides that happened within the tolerance of each
/// other share a row, and an entry with nothing beside it gets a gap on the other side. With
/// alignment off, each column simply lists its own entries.
/// </summary>
public sealed class RowAligner(bool align, long toleranceTicks)
{
    /// <summary>The value held by a row that has no entry on that side.</summary>
    public const long Gap = -1;

    private readonly ChunkedList<long>[] _rows = [new(), new()];

    // What the last row holds: nothing yet, one entry waiting for a partner, or a pair.
    private int _lastSide = -1;
    private long _lastValue;
    private long _lastTime;
    private long _partnerTime;
    private bool _paired;

    /// <summary>The usual tolerance: entries within a second of each other count as the same moment.</summary>
    public static long DefaultTolerance => TimeSpan.TicksPerSecond;

    public bool Align { get; } = align;

    /// <summary>Goes up every time an entry is added, so a change to the last row can be noticed.</summary>
    public long Stamp { get; private set; }

    /// <summary>The rows of one side: 0 for the left, 1 for the right.</summary>
    public ChunkedList<long> Rows(int side) => _rows[side];

    /// <summary>
    /// The one row that may still change as more entries arrive, or -1 if there is none. It is
    /// always the last row, and only when the sides are aligned. Every row before it is settled.
    /// </summary>
    public int Unsettled => Align ? _rows[0].Count - 1 : -1;

    /// <summary>Adds the next entry in time order.</summary>
    public void Add(int side, long value, long time)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(side);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(side, 1);
        Stamp++;
        ChunkedList<long> mine = _rows[side];
        ChunkedList<long> other = _rows[1 - side];
        if (!Align)
        {
            mine.Add(value);
            return;
        }

        if (_lastSide == 1 - side)
        {
            if (!_paired && time - _lastTime <= toleranceTicks)
            {
                // The last row has an entry on the other side only, from about the same moment: share it.
                mine.Set(mine.Count - 1, value);
                _partnerTime = _lastTime;
                Remember(side, value, time, paired: true);
                return;
            }

            if (_paired && time - _lastTime < _lastTime - _partnerTime)
            {
                // The later entry of the last pair is nearer in time to this one than to the
                // partner it was given, so it moves down a row to sit beside this one instead.
                other.Set(other.Count - 1, Gap);
                other.Add(_lastValue);
                mine.Add(value);
                _partnerTime = _lastTime;
                Remember(side, value, time, paired: true);
                return;
            }
        }

        mine.Add(value);
        other.Add(Gap);
        Remember(side, value, time, paired: false);
    }

    private void Remember(int side, long value, long time, bool paired)
    {
        _lastSide = side;
        _lastValue = value;
        _lastTime = time;
        _paired = paired;
    }
}
