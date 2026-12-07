using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Blackglass.Trace.Core;

/// <summary>
/// An open log file. Entries are indexed by position and decoded only when asked for, so the
/// size of the file does not determine how much memory is used.
/// </summary>
/// <remarks>
/// <para>
/// The file is never held open. It is opened for the instant of each read and closed again, so
/// the application writing the log, and anything that moves, replaces or syncs it, is never
/// refused because a viewer has it open.
/// </para>
/// <para>
/// <see cref="Refresh"/> may be called from one thread at a time. <see cref="Count"/> and the
/// read methods are safe to call from any thread while a refresh is running.
/// </para>
/// </remarks>
public sealed class LogFile : IDisposable
{
    private const int InitialBufferSize = 1024 * 1024;
    private const int RecheckAfterMilliseconds = 3000;

    private readonly Lock _refreshGate = new();
    private readonly ChunkedList<EntryPosition> _committed = new();
    private readonly List<BufferSpan> _found = [];
    private readonly Encoding? _ansiFallback;

    private EntryPosition[] _tail = [];
    private LogTextDecoder? _decoder;
    private LogEntryScanner? _scanner;
    private long _committedTo;
    private long _length;
    private DateTime _lastWrite;
    private long _lastOpened;

    // The last few bytes that were indexed. If they are no longer where they were, the file is
    // not the one that was read before, however long it is.
    private byte[] _fingerprint = [];
    private long _fingerprintAt;

    // The stretch of the file most recently read for display, so that drawing a screenful of
    // rows opens the file once and not once for every row.
    private Chunk? _chunk;
    private bool _caughtUp = true;
    private int _generation;
    private bool _disposed;

    private LogFile(string path, Encoding? ansiFallback)
    {
        Path = path;
        _ansiFallback = ansiFallback;
    }

    /// <summary>The full path the file was opened from.</summary>
    public string Path { get; }

    /// <summary>The detected text encoding, or <c>null</c> while the file is still empty.</summary>
    public Encoding? Encoding => Volatile.Read(ref _decoder)?.Encoding;

    /// <summary>The number of entries currently available.</summary>
    public int Count => _committed.Count + Volatile.Read(ref _tail).Length;

    /// <summary>
    /// Increases each time the file is found to have been truncated or rewritten, which
    /// invalidates every entry index handed out before.
    /// </summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>The size of the file when it was last looked at.</summary>
    public long Length => Volatile.Read(ref _length);

    /// <summary>False while part of the file is still waiting to be indexed.</summary>
    public bool CaughtUp => Volatile.Read(ref _caughtUp);

    /// <summary>The number of bytes of the file that have been indexed so far.</summary>
    public long IndexedLength => Volatile.Read(ref _committedTo);

    /// <summary>Opens a log file and indexes its current contents.</summary>
    /// <param name="path">The file to open.</param>
    /// <param name="ansiFallback">
    /// The encoding to use for text that is not valid UTF-8. Defaults to the system ANSI code page.
    /// </param>
    /// <param name="indexBudget">
    /// The most bytes to index before returning. Call <see cref="Refresh"/> for the rest, so a
    /// very large file can show its first entries straight away.
    /// </param>
    public static LogFile Open(string path, Encoding? ansiFallback = null, long indexBudget = long.MaxValue)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        var file = new LogFile(System.IO.Path.GetFullPath(path), ansiFallback);
        file.Refresh(indexBudget);
        return file;
    }

    /// <summary>
    /// Indexes anything written to the file since the last call.
    /// </summary>
    /// <param name="budget">The most bytes to index in this call. <see cref="CaughtUp"/> says whether more remain.</param>
    /// <returns>True if the set of entries changed.</returns>
    public bool Refresh(long budget = long.MaxValue)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_refreshGate)
        {
            if (LooksUnchanged())
            {
                return false;
            }

            SafeFileHandle handle;
            try
            {
                handle = OpenHandle();
                _lastOpened = Environment.TickCount64;
            }
            catch (Exception ex) when (_scanner is not null && (ex is FileNotFoundException or DirectoryNotFoundException))
            {
                // The log has been moved away or deleted, as happens when logs roll over. Keep
                // what is known and carry on watching the path for a new file.
                return false;
            }

            using SafeFileHandle opened = handle;
            long length = RandomAccess.GetLength(handle);
            DateTime written = File.GetLastWriteTimeUtc(handle);
            if (_scanner is not null && _caughtUp && length == _length && written == _lastWrite)
            {
                // Nothing has been written since the last look.
                return false;
            }

            Volatile.Write(ref _length, length);
            _lastWrite = written;
            int countBefore = Count;
            int generationBefore = _generation;
            EntryPosition[] tailBefore = _tail;

            if (length < _committedTo || !StillHasWhatWasRead(handle))
            {
                // The file is shorter than what was already read, or what was read is no longer
                // there: it was truncated, rewritten or replaced by a different file. A file that
                // was replaced by a longer copy of itself, as sync tools do, carries straight on.
                Reset();
            }

            if (_scanner is null)
            {
                if (length == 0)
                {
                    return _generation != generationBefore;
                }

                DetectEncoding(handle, length);
            }

            LogEntryScanner scanner = _scanner!;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
            try
            {
                long pos = _committedTo;
                int filled = 0;
                long stopAt = budget >= long.MaxValue - pos ? long.MaxValue : pos + budget;
                while (pos + filled < length && pos < stopAt)
                {
                    if (filled == buffer.Length)
                    {
                        byte[] bigger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                        buffer.AsSpan(0, filled).CopyTo(bigger);
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = bigger;
                    }

                    int wanted = (int)Math.Min(buffer.Length - filled, length - (pos + filled));
                    int read = RandomAccess.Read(handle, buffer.AsSpan(filled, wanted), pos + filled);
                    if (read == 0)
                    {
                        break;
                    }

                    filled += read;

                    _found.Clear();
                    int consumed = scanner.Scan(buffer.AsSpan(0, filled), isFinal: false, _found);
                    foreach (BufferSpan span in _found)
                    {
                        _committed.Add(new EntryPosition(pos + span.Offset, span.Length));
                    }

                    if (consumed > 0)
                    {
                        buffer.AsSpan(consumed, filled - consumed).CopyTo(buffer);
                        filled -= consumed;
                        pos += consumed;
                        Volatile.Write(ref _committedTo, pos);
                    }
                }

                // Whatever is left is an unfinished last line or entry. Show it as it stands, but
                // do not commit it: the next refresh reads it again in case more was written.
                bool caughtUp = pos + filled >= length;
                Volatile.Write(ref _caughtUp, caughtUp);
                EntryPosition[] tail = [];
                if (filled > 0 && caughtUp)
                {
                    _found.Clear();
                    scanner.Scan(buffer.AsSpan(0, filled), isFinal: true, _found);
                    if (_found.Count > 0)
                    {
                        tail = new EntryPosition[_found.Count];
                        for (int i = 0; i < tail.Length; i++)
                        {
                            tail[i] = new EntryPosition(pos + _found[i].Offset, _found[i].Length);
                        }
                    }
                }

                Volatile.Write(ref _tail, tail);
                RememberWhatWasRead(handle);
                return _generation != generationBefore
                    || Count != countBefore
                    || !tail.AsSpan().SequenceEqual(tailBefore);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    /// <summary>Reads and parses the entry at <paramref name="index"/>.</summary>
    public LogEntry GetEntry(int index) => LogEntryParser.Parse(GetText(index));

    /// <summary>Reads the raw text of the entry at <paramref name="index"/>, exactly as written.</summary>
    public string GetText(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        EntryPosition position = GetPosition(index);
        LogTextDecoder decoder = Volatile.Read(ref _decoder)
            ?? throw new InvalidOperationException("The file has no entries.");

        // Finished entries never change, so they are served from the stretch of the file read
        // for the rows around them.
        int committed = _committed.Count;
        if (index < committed)
        {
            Chunk? chunk = Volatile.Read(ref _chunk);
            if (chunk is null || chunk.Generation != Generation || index < chunk.First || index >= chunk.First + chunk.Count)
            {
                chunk = ReadChunk(index, committed);
                Volatile.Write(ref _chunk, chunk);
            }

            long start = position.Offset - chunk.Offset;
            if (start >= 0 && start + position.Length <= chunk.Bytes.Length)
            {
                return decoder.Decode(chunk.Bytes.AsSpan((int)start, position.Length));
            }
        }

        // An entry that is still being written is read afresh each time.
        byte[] rented = ArrayPool<byte>.Shared.Rent(position.Length);
        try
        {
            using SafeFileHandle handle = OpenHandle();
            int total = ReadFully(handle, rented.AsSpan(0, position.Length), position.Offset);
            return decoder.Decode(rented.AsSpan(0, total));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Reads the part of the file holding the entries around <paramref name="index"/>.</summary>
    private Chunk ReadChunk(int index, int committed)
    {
        const int Before = 64;
        const int Entries = 256;
        const long MaxBytes = 2 * 1024 * 1024;

        int first = Math.Max(0, index - Before);
        int last = Math.Min(committed, first + Entries) - 1;
        long start = _committed[first].Offset;
        EntryPosition end = _committed[last];

        // Unusually long entries could make this a lot to read, so trim whichever side is
        // further from the entry that was asked for.
        while (end.Offset + end.Length - start > MaxBytes && last > first)
        {
            if (index - first > last - index)
            {
                first++;
                start = _committed[first].Offset;
            }
            else
            {
                last--;
                end = _committed[last];
            }
        }

        byte[] bytes = new byte[end.Offset + end.Length - start];
        using SafeFileHandle handle = OpenHandle();
        int total = ReadFully(handle, bytes, start);
        if (total < bytes.Length)
        {
            Array.Resize(ref bytes, total);
        }

        return new Chunk(Generation, first, last - first + 1, start, bytes);
    }

    /// <summary>
    /// The number of entries that are complete and will not change. Entries from here up to
    /// <see cref="Count"/> are an unfinished last line or entry and may still be rewritten.
    /// </summary>
    public int StableCount => _committed.Count;

    /// <summary>
    /// Finds the entries in the range whose message or component contains <paramref name="text"/>,
    /// ignoring case, and reports the index of each one in order.
    /// </summary>
    public void FindMatches(string text, int start, int end, Action<int> onMatch)
    {
        ArgumentNullException.ThrowIfNull(text);
        FindMatches(text.Length == 0 ? LogFilter.Empty : LogFilter.Containing(text), start, end, onMatch);
    }

    /// <summary>Finds the entries in the range that pass <paramref name="filter"/>, in order.</summary>
    public void FindMatches(LogFilter filter, int start, int end, Action<int> onMatch)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(onMatch);

        LogTextDecoder? decoder = Volatile.Read(ref _decoder);
        if (decoder is null)
        {
            return;
        }

        if (filter.IsEmpty)
        {
            end = Math.Min(end, Count);
            for (int i = start; i < end; i++)
            {
                onMatch(i);
            }

            return;
        }

        var matcher = new EntryMatcher(filter, decoder);
        Visit(start, end, (index, bytes) =>
        {
            if (matcher.IsMatch(bytes))
            {
                onMatch(index);
            }
        });
    }

    /// <summary>
    /// Reads the time and severity of each entry in the range without building full entries.
    /// The time is in ticks, or zero when the entry has none.
    /// </summary>
    public void ReadSummaries(int start, int end, Action<int, long, LogSeverity> onEntry)
    {
        ArgumentNullException.ThrowIfNull(onEntry);

        LogTextDecoder? decoder = Volatile.Read(ref _decoder);
        if (decoder is null)
        {
            return;
        }

        bool utf16 = LogEncoding.IsUtf16(decoder.Encoding);
        Visit(start, end, (index, bytes) =>
        {
            LogEntry? entry = null;
            if (utf16)
            {
                entry = LogEntryParser.Parse(decoder.Decode(bytes));
            }
            else if (bytes.StartsWith("<![LOG["u8))
            {
                // Only the attribute block after the message is needed, and it is plain ASCII.
                int close = bytes.LastIndexOf("]LOG]!>"u8);
                if (close >= 7)
                {
                    entry = LogEntryParser.Parse(string.Concat("<![LOG[]LOG]!>", Encoding.Latin1.GetString(bytes[(close + 7)..])));
                }
            }
            else if (bytes.IndexOf("$$<"u8) >= 0)
            {
                entry = LogEntryParser.Parse(decoder.Decode(bytes));
            }

            onEntry(index, entry?.Timestamp?.Ticks ?? 0, entry?.Severity ?? LogSeverity.Info);
        });
    }

    /// <summary>Tests a single entry against <paramref name="filter"/>.</summary>
    public bool IsMatch(LogFilter filter, int index)
    {
        bool matched = false;
        FindMatches(filter, index, index + 1, _ => matched = true);
        return matched;
    }

    private delegate void EntryVisitor(int index, ReadOnlySpan<byte> bytes);

    /// <summary>Reads the raw bytes of each entry in the range, in order, using one large buffer.</summary>
    private void Visit(int start, int end, EntryVisitor visitor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        end = Math.Min(end, Count);
        if (start >= end)
        {
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(end - start == 1 ? 64 * 1024 : 4 * 1024 * 1024);
        long bufferStart = 0;
        int bufferLength = 0;
        SafeFileHandle handle = OpenHandle();
        try
        {
            for (int i = start; i < end; i++)
            {
                EntryPosition position;
                try
                {
                    position = GetPosition(i);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // The file was truncated while it was being read.
                    return;
                }

                if (position.Offset < bufferStart || position.Offset + position.Length > bufferStart + bufferLength)
                {
                    if (position.Length > buffer.Length)
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = ArrayPool<byte>.Shared.Rent(position.Length);
                    }

                    bufferStart = position.Offset;
                    bufferLength = 0;
                    while (bufferLength < buffer.Length)
                    {
                        int read = RandomAccess.Read(handle, buffer.AsSpan(bufferLength), bufferStart + bufferLength);
                        if (read == 0)
                        {
                            break;
                        }

                        bufferLength += read;
                    }

                    if (bufferLength < position.Length)
                    {
                        return;
                    }
                }

                visitor(i, buffer.AsSpan((int)(position.Offset - bufferStart), position.Length));
            }
        }
        finally
        {
            handle.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Stops the file being read. Nothing is held open, so there is nothing to release.</summary>
    public void Dispose() => _disposed = true;

    /// <summary>
    /// Opens the file for one read, sharing it fully. If something else has it to itself for a
    /// moment, as a sync tool does while swapping in a new copy, a few quick retries ride it out.
    /// </summary>
    private SafeFileHandle OpenHandle()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.OpenHandle(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (attempt < 3 && ex is IOException or UnauthorizedAccessException
                && ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                Thread.Sleep(10);
            }
        }
    }

    private EntryPosition GetPosition(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        int committed = _committed.Count;
        if (index < committed)
        {
            return _committed[index];
        }

        EntryPosition[] tail = Volatile.Read(ref _tail);
        int tailIndex = index - committed;
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tailIndex, tail.Length, nameof(index));
        return tail[tailIndex];
    }

    private void DetectEncoding(SafeFileHandle handle, long length)
    {
        Span<byte> head = stackalloc byte[(int)Math.Min(length, 4096)];
        int total = ReadFully(handle, head, 0);

        (Encoding encoding, int preamble) = LogEncoding.Detect(head[..total]);
        _scanner = new LogEntryScanner(encoding);
        Volatile.Write(ref _decoder, new LogTextDecoder(encoding, _ansiFallback));
        Volatile.Write(ref _committedTo, preamble);
    }

    /// <summary>
    /// Checks the file's size and time without opening it, which can never get in the way of
    /// another program. The file is only opened when these have changed, and every few seconds
    /// regardless, because a network share can report them a little late.
    /// </summary>
    private bool LooksUnchanged()
    {
        if (_scanner is null || !_caughtUp || Environment.TickCount64 - _lastOpened >= RecheckAfterMilliseconds)
        {
            return false;
        }

        try
        {
            var info = new FileInfo(Path);
            return info.Exists && info.Length == _length && info.LastWriteTimeUtc == _lastWrite;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True if the last bytes that were indexed are still where they were.</summary>
    private bool StillHasWhatWasRead(SafeFileHandle handle)
    {
        byte[] expected = _fingerprint;
        if (expected.Length == 0)
        {
            return true;
        }

        byte[] actual = new byte[expected.Length];
        return ReadFully(handle, actual, _fingerprintAt) == expected.Length && actual.AsSpan().SequenceEqual(expected);
    }

    private void RememberWhatWasRead(SafeFileHandle handle)
    {
        long indexed = _committedTo;
        if (indexed == _fingerprintAt + _fingerprint.Length)
        {
            return;
        }

        byte[] sample = new byte[(int)Math.Min(4096, indexed)];
        _fingerprintAt = indexed - sample.Length;
        _fingerprint = ReadFully(handle, sample, _fingerprintAt) == sample.Length ? sample : [];
    }

    private static int ReadFully(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = RandomAccess.Read(handle, buffer[total..], offset + total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private void Reset()
    {

        Volatile.Write(ref _tail, []);
        _committed.Clear();
        _scanner = null;
        Volatile.Write(ref _decoder, null);
        Volatile.Write(ref _committedTo, 0);
        Volatile.Write(ref _chunk, null);
        _fingerprint = [];
        _fingerprintAt = 0;
        Interlocked.Increment(ref _generation);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly record struct EntryPosition(long Offset, int Length);

    private sealed record Chunk(int Generation, int First, int Count, long Offset, byte[] Bytes);
}
