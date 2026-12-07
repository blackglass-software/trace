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
    private int _openSide = -1;
    private long _openTime;

    /// <summary>The usual tolerance: entries within a second of each other count as the same moment.</summary>
    public static long DefaultTolerance => TimeSpan.TicksPerSecond;

    public bool Align { get; } = align;

    /// <summary>The rows of one side: 0 for the left, 1 for the right.</summary>
    public ChunkedList<long> Rows(int side) => _rows[side];

    /// <summary>
    /// The side whose last row is a gap that the next entry may still fill, or -1 if there is
    /// none. Every other row is settled and never changes.
    /// </summary>
    public int OpenGapSide => _openSide < 0 ? -1 : 1 - _openSide;

    /// <summary>Adds the next entry in time order.</summary>
    public void Add(int side, long value, long time)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(side);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(side, 1);
        ChunkedList<long> mine = _rows[side];
        if (!Align)
        {
            mine.Add(value);
            return;
        }

        // The last row has an entry on the other side only, from about the same moment: share it.
        if (_openSide == 1 - side && time - _openTime <= toleranceTicks)
        {
            mine.Set(mine.Count - 1, value);
            _openSide = -1;
            return;
        }

        mine.Add(value);
        _rows[1 - side].Add(Gap);
        _openSide = side;
        _openTime = time;
    }
}
