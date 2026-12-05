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
/// The file is opened without locking it, so the application writing the log is never blocked
/// and can still rename or delete it.
/// </para>
/// <para>
/// <see cref="Refresh"/> may be called from one thread at a time. <see cref="Count"/> and the
/// read methods are safe to call from any thread while a refresh is running.
/// </para>
/// </remarks>
public sealed class LogFile : IDisposable
{
    private const int InitialBufferSize = 1024 * 1024;

    private readonly SafeFileHandle _handle;
    private readonly Lock _refreshGate = new();
    private readonly ChunkedList<EntryPosition> _committed = new();
    private readonly List<BufferSpan> _found = [];
    private readonly Encoding? _ansiFallback;

    private EntryPosition[] _tail = [];
    private LogTextDecoder? _decoder;
    private LogEntryScanner? _scanner;
    private long _committedTo;
    private int _generation;
    private bool _disposed;

    private LogFile(string path, SafeFileHandle handle, Encoding? ansiFallback)
    {
        Path = path;
        _handle = handle;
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

    /// <summary>The number of bytes of the file that have been indexed so far.</summary>
    public long IndexedLength => Volatile.Read(ref _committedTo);

    /// <summary>Opens a log file and indexes its current contents.</summary>
    /// <param name="path">The file to open.</param>
    /// <param name="ansiFallback">
    /// The encoding to use for text that is not valid UTF-8. Defaults to the system ANSI code page.
    /// </param>
    public static LogFile Open(string path, Encoding? ansiFallback = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        string fullPath = System.IO.Path.GetFullPath(path);
        SafeFileHandle handle = File.OpenHandle(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        var file = new LogFile(fullPath, handle, ansiFallback);
        try
        {
            file.Refresh();
        }
        catch
        {
            file.Dispose();
            throw;
        }

        return file;
    }

    /// <summary>
    /// Indexes anything written to the file since the last call.
    /// </summary>
    /// <returns>True if the set of entries changed.</returns>
    public bool Refresh()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_refreshGate)
        {
            long length = RandomAccess.GetLength(_handle);
            int countBefore = Count;
            int generationBefore = _generation;
            EntryPosition[] tailBefore = _tail;

            if (length < _committedTo)
            {
                // The file is shorter than what was already read: it was truncated or replaced.
                Reset();
            }

            if (_scanner is null)
            {
                if (length == 0)
                {
                    return _generation != generationBefore;
                }

                DetectEncoding(length);
            }

            LogEntryScanner scanner = _scanner!;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
            try
            {
                long pos = _committedTo;
                int filled = 0;
                while (pos + filled < length)
                {
                    if (filled == buffer.Length)
                    {
                        byte[] bigger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                        buffer.AsSpan(0, filled).CopyTo(bigger);
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = bigger;
                    }

                    int wanted = (int)Math.Min(buffer.Length - filled, length - (pos + filled));
                    int read = RandomAccess.Read(_handle, buffer.AsSpan(filled, wanted), pos + filled);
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
                EntryPosition[] tail = [];
                if (filled > 0)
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

        byte[] rented = ArrayPool<byte>.Shared.Rent(position.Length);
        try
        {
            Span<byte> bytes = rented.AsSpan(0, position.Length);
            int total = 0;
            while (total < bytes.Length)
            {
                int read = RandomAccess.Read(_handle, bytes[total..], position.Offset + total);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return decoder.Decode(bytes[..total]);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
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
        ArgumentNullException.ThrowIfNull(onMatch);
        ObjectDisposedException.ThrowIf(_disposed, this);

        end = Math.Min(end, Count);
        LogTextDecoder? decoder = Volatile.Read(ref _decoder);
        if (decoder is null || start >= end)
        {
            return;
        }

        if (text.Length == 0)
        {
            for (int i = start; i < end; i++)
            {
                onMatch(i);
            }

            return;
        }

        var matcher = new EntryMatcher(text, decoder);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(4 * 1024 * 1024);
        long bufferStart = 0;
        int bufferLength = 0;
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
                    // The file was truncated while it was being searched.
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
                        int read = RandomAccess.Read(_handle, buffer.AsSpan(bufferLength), bufferStart + bufferLength);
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

                if (matcher.IsMatch(buffer.AsSpan((int)(position.Offset - bufferStart), position.Length)))
                {
                    onMatch(i);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _handle.Dispose();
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

    private void DetectEncoding(long length)
    {
        Span<byte> head = stackalloc byte[(int)Math.Min(length, 4096)];
        int total = 0;
        while (total < head.Length)
        {
            int read = RandomAccess.Read(_handle, head[total..], total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        (Encoding encoding, int preamble) = LogEncoding.Detect(head[..total]);
        _scanner = new LogEntryScanner(encoding);
        Volatile.Write(ref _decoder, new LogTextDecoder(encoding, _ansiFallback));
        Volatile.Write(ref _committedTo, preamble);
    }

    private void Reset()
    {
        Volatile.Write(ref _tail, []);
        _committed.Clear();
        _scanner = null;
        Volatile.Write(ref _decoder, null);
        Volatile.Write(ref _committedTo, 0);
        Interlocked.Increment(ref _generation);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly record struct EntryPosition(long Offset, int Length);
}
