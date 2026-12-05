using System.Text;

namespace Blackglass.Trace.Core;

/// <summary>
/// What to show: an entry passes when it contains every <see cref="All"/> text, at least one
/// <see cref="Any"/> text (if there are any), and no <see cref="None"/> text. Text is matched
/// against the entry's message and component, ignoring case.
/// </summary>
public sealed class LogFilter
{
    public static readonly LogFilter Empty = new([], [], []);

    public LogFilter(IEnumerable<string> all, IEnumerable<string> any, IEnumerable<string> none)
    {
        All = Clean(all);
        Any = Clean(any);
        None = Clean(none);
    }

    public IReadOnlyList<string> All { get; }

    public IReadOnlyList<string> Any { get; }

    public IReadOnlyList<string> None { get; }

    public bool IsEmpty => All.Count == 0 && Any.Count == 0 && None.Count == 0;

    public static LogFilter Containing(string text) => new([text], [], []);

    public bool SameAs(LogFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return All.SequenceEqual(other.All) && Any.SequenceEqual(other.Any) && None.SequenceEqual(other.None);
    }

    private static string[] Clean(IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return [.. texts.Where(t => !string.IsNullOrEmpty(t))];
    }
}

/// <summary>
/// Tests entries against a <see cref="LogFilter"/>. Where it can, it works directly on the
/// file's bytes so that filtering a very large log stays fast.
/// </summary>
internal sealed class EntryMatcher
{
    private readonly LogTextDecoder _decoder;
    private readonly Needle[] _all;
    private readonly Needle[] _any;
    private readonly Needle[] _none;
    private readonly bool _bytes;

    public EntryMatcher(LogFilter filter, LogTextDecoder decoder)
    {
        _decoder = decoder;
        _all = [.. filter.All.Select(t => new Needle(t))];
        _any = [.. filter.Any.Select(t => new Needle(t))];
        _none = [.. filter.None.Select(t => new Needle(t))];

        // Plain ASCII text can be matched against UTF-8 or ANSI bytes without decoding them,
        // because an ASCII byte never appears inside a multi-byte character.
        _bytes = !LogEncoding.IsUtf16(decoder.Encoding)
            && _all.Concat(_any).Concat(_none).All(n => n.Lower is not null);
    }

    public bool IsMatch(ReadOnlySpan<byte> entry)
    {
        if (!_bytes)
        {
            LogEntry parsed = LogEntryParser.Parse(_decoder.Decode(entry));
            return Evaluate(n => n.In(parsed.Message) || n.In(parsed.Component));
        }

        ReadOnlySpan<byte> message = entry;
        ReadOnlySpan<byte> component = default;
        if (entry.StartsWith("<![LOG["u8))
        {
            int end = entry.LastIndexOf("]LOG]!>"u8);
            if (end >= 7)
            {
                message = entry[7..end];
                ReadOnlySpan<byte> header = entry[(end + 7)..];
                int start = header.IndexOf("component=\""u8);
                if (start >= 0)
                {
                    component = header[(start + 11)..];
                    int quote = component.IndexOf((byte)'"');
                    if (quote >= 0)
                    {
                        component = component[..quote];
                    }
                }
            }
        }

        foreach (Needle needle in _all)
        {
            if (!needle.In(message) && !needle.In(component))
            {
                return false;
            }
        }

        foreach (Needle needle in _none)
        {
            if (needle.In(message) || needle.In(component))
            {
                return false;
            }
        }

        if (_any.Length == 0)
        {
            return true;
        }

        foreach (Needle needle in _any)
        {
            if (needle.In(message) || needle.In(component))
            {
                return true;
            }
        }

        return false;
    }

    private bool Evaluate(Func<Needle, bool> contains) =>
        _all.All(contains) && !_none.Any(contains) && (_any.Length == 0 || _any.Any(contains));

    private sealed class Needle
    {
        private readonly string _text;

        public Needle(string text)
        {
            _text = text;
            Lower = Ascii.IsValid(text) ? Encoding.ASCII.GetBytes(text.ToLowerInvariant()) : null;
        }

        public byte[]? Lower { get; }

        public bool In(string haystack) => haystack.Contains(_text, StringComparison.OrdinalIgnoreCase);

        public bool In(ReadOnlySpan<byte> haystack)
        {
            byte[] needle = Lower!;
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
}
