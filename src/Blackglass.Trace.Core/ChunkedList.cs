namespace Blackglass.Trace.Core;

/// <summary>
/// An append-only list that grows in fixed-size blocks, so adding tens of millions of items
/// never copies what is already there. One thread may append while others read.
/// </summary>
public sealed class ChunkedList<T>
    where T : struct
{
    private const int Shift = 16;
    private const int ChunkSize = 1 << Shift;
    private const int Mask = ChunkSize - 1;

    private T[][] _chunks = new T[16][];
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            return Volatile.Read(ref _chunks)[index >> Shift][index & Mask];
        }
    }

    /// <summary>Replaces an item that is already in the list. Only the appending thread may do this.</summary>
    public void Set(int index, T item)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);
        _chunks[index >> Shift][index & Mask] = item;
    }

    public void Add(T item)
    {
        int count = _count;
        int chunkIndex = count >> Shift;
        T[][] chunks = _chunks;
        if (chunkIndex == chunks.Length)
        {
            var grown = new T[chunks.Length * 2][];
            Array.Copy(chunks, grown, chunks.Length);
            Volatile.Write(ref _chunks, grown);
            chunks = grown;
        }

        T[] chunk = chunks[chunkIndex] ??= new T[ChunkSize];
        chunk[count & Mask] = item;
        Volatile.Write(ref _count, count + 1);
    }

    public void Clear() => Volatile.Write(ref _count, 0);
}
