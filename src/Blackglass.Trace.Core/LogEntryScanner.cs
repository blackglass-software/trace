using System.Text;

namespace Blackglass.Trace.Core;

/// <summary>The position of one entry inside a buffer.</summary>
public readonly record struct BufferSpan(int Offset, int Length);

/// <summary>
/// Finds where each log entry starts and ends in raw file bytes, without decoding them.
/// This is what lets very large files be indexed quickly: only the entries actually shown
/// are ever turned into text.
/// </summary>
/// <remarks>
/// The scanner is deliberately forgiving. Structured entries may span lines, several may share
/// a line, they may be truncated, and plain text may be mixed in. Every non-blank byte ends up
/// in exactly one entry.
/// </remarks>
public sealed class LogEntryScanner
{
    /// <summary>
    /// The most an unfinished entry, or a line with no line break, may grow before it is cut.
    /// Without a limit, one truncated entry could swallow the rest of a huge file.
    /// </summary>
    public const int MaxOpenEntryBytes = 4 * 1024 * 1024;

    private readonly int _unit;
    private readonly bool _bigEndian;
    private readonly byte[] _newline;
    private readonly byte[] _start;
    private readonly byte[] _end;
    private readonly int _maxOpen;

    public LogEntryScanner(Encoding encoding)
        : this(encoding, MaxOpenEntryBytes)
    {
    }

    internal LogEntryScanner(Encoding encoding, int maxOpenEntryBytes)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOpenEntryBytes, 16);

        _unit = LogEncoding.IsUtf16(encoding) ? 2 : 1;
        _bigEndian = LogEncoding.IsBigEndian(encoding);
        _newline = Encode("\n");
        _start = Encode(LogEntryParser.CmTraceStart);
        _end = Encode(LogEntryParser.CmTraceEnd);
        _maxOpen = maxOpenEntryBytes - (maxOpenEntryBytes % _unit);
    }

    /// <summary>
    /// Scans <paramref name="buffer"/> and appends the entries found to <paramref name="entries"/>.
    /// </summary>
    /// <param name="buffer">File bytes, starting on an entry boundary.</param>
    /// <param name="isFinal">
    /// True when no more data will follow, so an unfinished last line or entry is emitted as it
    /// stands. False when more may arrive, in which case it is left unconsumed.
    /// </param>
    /// <param name="entries">Receives entry positions relative to the start of the buffer.</param>
    /// <returns>The number of bytes consumed. The caller keeps the rest for the next call.</returns>
    public int Scan(ReadOnlySpan<byte> buffer, bool isFinal, List<BufferSpan> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (_unit == 2 && (buffer.Length & 1) != 0)
        {
            // A dangling half character can only be finished by more data.
            buffer = buffer[..^1];
        }

        int pos = 0;
        while (pos < buffer.Length)
        {
            ReadOnlySpan<byte> rest = buffer[pos..];
            int newline = IndexOf(rest, _newline);
            if (newline < 0)
            {
                if (rest.Length > _maxOpen)
                {
                    int cut = SafeCut(rest, _maxOpen);
                    Emit(buffer, pos, cut, entries);
                    pos += cut;
                    continue;
                }

                if (!isFinal)
                {
                    break;
                }
            }

            int lineLength = newline < 0 ? rest.Length : newline;
            int next = newline < 0 ? buffer.Length : pos + newline + _newline.Length;

            if (!buffer.Slice(pos, lineLength).StartsWith(_start))
            {
                Emit(buffer, pos, lineLength, entries);
                pos = next;
                continue;
            }

            int resume = ScanStructured(buffer, pos, lineLength, next, newline >= 0, isFinal, entries);
            if (resume < 0)
            {
                break;
            }

            pos = resume;
        }

        return pos;
    }

    /// <summary>
    /// Handles an entry that starts with the structured marker at <paramref name="entryStart"/>.
    /// Returns the position to continue from, or -1 to wait for more data.
    /// </summary>
    private int ScanStructured(
        ReadOnlySpan<byte> buffer,
        int entryStart,
        int firstLineLength,
        int firstNext,
        bool firstHasNewline,
        bool isFinal,
        List<BufferSpan> entries)
    {
        int linePos = entryStart;
        int lineLength = firstLineLength;
        int next = firstNext;
        bool hasNewline = firstHasNewline;

        while (true)
        {
            ReadOnlySpan<byte> line = buffer.Slice(linePos, lineLength);
            int searchFrom = linePos == entryStart ? _start.Length : 0;
            int end = IndexOf(line[searchFrom..], _end);
            if (end >= 0)
            {
                int afterEnd = searchFrom + end + _end.Length;
                int headerEnd = FindHeaderEnd(line, afterEnd);
                if (headerEnd < 0 || IsBlank(line[headerEnd..]))
                {
                    Emit(buffer, entryStart, linePos + lineLength - entryStart, entries);
                    return next;
                }

                // Something follows the entry on the same line, usually another entry written
                // without a line break. Close this one and rescan from there.
                Emit(buffer, entryStart, linePos + headerEnd - entryStart, entries);
                return linePos + headerEnd;
            }

            bool atEnd = !hasNewline || next >= buffer.Length;
            int nextLength = 0;
            int nextNext = buffer.Length;
            bool nextHasNewline = false;
            if (!atEnd)
            {
                ReadOnlySpan<byte> rest = buffer[next..];
                int newline = IndexOf(rest, _newline);
                nextHasNewline = newline >= 0;
                if (!nextHasNewline && !isFinal)
                {
                    atEnd = true;
                }
                else
                {
                    nextLength = nextHasNewline ? newline : rest.Length;
                    nextNext = nextHasNewline ? next + newline + _newline.Length : buffer.Length;
                }
            }

            if (atEnd)
            {
                // Ran out of data without finding the end of the entry.
                if (buffer.Length - entryStart > _maxOpen)
                {
                    // Too long to be a real entry: treat the opening line as text and move on.
                    Emit(buffer, entryStart, firstLineLength, entries);
                    return firstNext;
                }

                if (!isFinal)
                {
                    return -1;
                }

                Emit(buffer, entryStart, buffer.Length - entryStart, entries);
                return buffer.Length;
            }

            if (buffer.Slice(next, nextLength).StartsWith(_start))
            {
                // A new entry begins before this one finished: this one was cut short.
                Emit(buffer, entryStart, next - entryStart, entries);
                return next;
            }

            linePos = next;
            lineLength = nextLength;
            next = nextNext;
            hasNewline = nextHasNewline;
        }
    }

    /// <summary>
    /// Finds the end of the attribute block that follows the message terminator. Returns the
    /// index just past its closing '&gt;', or -1 if there is no complete block on the line.
    /// </summary>
    private int FindHeaderEnd(ReadOnlySpan<byte> line, int from)
    {
        if (from >= line.Length || UnitAt(line, from) != '<')
        {
            return -1;
        }

        bool inQuotes = false;
        for (int i = from + _unit; i + _unit <= line.Length; i += _unit)
        {
            int c = UnitAt(line, i);
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == '>' && !inQuotes)
            {
                return i + _unit;
            }
        }

        return -1;
    }

    private void Emit(ReadOnlySpan<byte> buffer, int offset, int length, List<BufferSpan> entries)
    {
        // Drop trailing line-break characters, and skip the entry altogether if nothing is left.
        while (length >= _unit)
        {
            int c = UnitAt(buffer, offset + length - _unit);
            if (c is not ('\r' or '\n'))
            {
                break;
            }

            length -= _unit;
        }

        if (length > 0)
        {
            entries.Add(new BufferSpan(offset, length));
        }
    }

    private bool IsBlank(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i + _unit <= bytes.Length; i += _unit)
        {
            int c = UnitAt(bytes, i);
            if (c is not (' ' or '\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Chooses a cut point at or below <paramref name="limit"/> that does not split a character.</summary>
    private int SafeCut(ReadOnlySpan<byte> bytes, int limit)
    {
        if (_unit == 2)
        {
            return limit;
        }

        int cut = limit;
        while (cut > limit - 4 && cut > 1 && (bytes[cut] & 0xC0) == 0x80)
        {
            cut--;
        }

        return cut;
    }

    private int UnitAt(ReadOnlySpan<byte> bytes, int index)
    {
        if (_unit == 1)
        {
            return bytes[index];
        }

        return _bigEndian
            ? (bytes[index] << 8) | bytes[index + 1]
            : bytes[index] | (bytes[index + 1] << 8);
    }

    private int IndexOf(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> pattern)
    {
        if (_unit == 1)
        {
            return bytes.IndexOf(pattern);
        }

        // In UTF-16 a match only counts when it starts on a character boundary.
        int from = 0;
        while (true)
        {
            int index = bytes[from..].IndexOf(pattern);
            if (index < 0)
            {
                return -1;
            }

            index += from;
            if ((index & 1) == 0)
            {
                return index;
            }

            from = index + 1;
        }
    }

    private byte[] Encode(string text)
    {
        if (_unit == 1)
        {
            return Encoding.ASCII.GetBytes(text);
        }

        return (_bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes(text);
    }
}
