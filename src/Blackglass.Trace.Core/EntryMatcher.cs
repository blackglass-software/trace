namespace Blackglass.Trace.Core;

/// <summary>
/// Tests whether an entry's message or component contains some text, ignoring case. Where it can,
/// it works directly on the file's bytes so that filtering a very large log stays fast.
/// </summary>
internal sealed class EntryMatcher
{
    private readonly string _text;
    private readonly LogTextDecoder _decoder;
    private readonly byte[]? _lower;

    public EntryMatcher(string text, LogTextDecoder decoder)
    {
        _text = text;
        _decoder = decoder;

        // Plain ASCII text can be matched against UTF-8 or ANSI bytes without decoding them,
        // because an ASCII byte never appears inside a multi-byte character.
        if (!LogEncoding.IsUtf16(decoder.Encoding) && System.Text.Ascii.IsValid(text))
        {
            _lower = System.Text.Encoding.ASCII.GetBytes(text.ToLowerInvariant());
        }
    }

    public bool IsMatch(ReadOnlySpan<byte> entry)
    {
        if (_lower is null)
        {
            LogEntry parsed = LogEntryParser.Parse(_decoder.Decode(entry));
            return parsed.Message.Contains(_text, StringComparison.OrdinalIgnoreCase)
                || parsed.Component.Contains(_text, StringComparison.OrdinalIgnoreCase);
        }

        if (entry.StartsWith("<![LOG["u8))
        {
            int end = entry.LastIndexOf("]LOG]!>"u8);
            if (end >= 7)
            {
                if (ContainsFolded(entry[7..end]))
                {
                    return true;
                }

                ReadOnlySpan<byte> header = entry[(end + 7)..];
                int component = header.IndexOf("component=\""u8);
                if (component < 0)
                {
                    return false;
                }

                ReadOnlySpan<byte> value = header[(component + 11)..];
                int quote = value.IndexOf((byte)'"');
                return ContainsFolded(quote < 0 ? value : value[..quote]);
            }
        }

        return ContainsFolded(entry);
    }

    private bool ContainsFolded(ReadOnlySpan<byte> haystack)
    {
        byte[] needle = _lower!;
        int last = haystack.Length - needle.Length;
        byte first = needle[0];
        byte firstUpper = first is >= (byte)'a' and <= (byte)'z' ? (byte)(first - 32) : first;

        int i = 0;
        while (i <= last)
        {
            int found = haystack[i..(last + 1)].IndexOfAny(first, firstUpper);
            if (found < 0)
            {
                return false;
            }

            i += found;
            if (MatchesAt(haystack, i, needle))
            {
                return true;
            }

            i++;
        }

        return false;
    }

    private static bool MatchesAt(ReadOnlySpan<byte> haystack, int at, byte[] needle)
    {
        for (int j = 1; j < needle.Length; j++)
        {
            byte actual = haystack[at + j];
            byte wanted = needle[j];
            if (actual != wanted && !(wanted is >= (byte)'a' and <= (byte)'z' && actual == wanted - 32))
            {
                return false;
            }
        }

        return true;
    }
}
