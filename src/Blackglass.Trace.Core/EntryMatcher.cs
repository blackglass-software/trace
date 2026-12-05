using System.Text;

namespace Blackglass.Trace.Core;

/// <summary>Which part of an entry a filter text is matched against.</summary>
public enum FilterField
{
    /// <summary>The message or the component contains the text.</summary>
    Any = 0,

    /// <summary>The message contains the text.</summary>
    Message = 1,

    /// <summary>The component is exactly the text.</summary>
    Component = 2,

    /// <summary>The thread is exactly the text.</summary>
    Thread = 3,
}

/// <summary>One text to look for, and where to look for it.</summary>
public readonly record struct FilterTerm(string Text, FilterField Field = FilterField.Any);

/// <summary>
/// What to show: an entry passes when it contains every <see cref="All"/> text, at least one
/// <see cref="Any"/> text (if there are any), and no <see cref="None"/> text. Text is matched
/// against the part of the entry its <see cref="FilterField"/> names, ignoring case.
/// </summary>
public sealed class LogFilter
{
    public static readonly LogFilter Empty = new(Array.Empty<FilterTerm>(), [], []);

    public LogFilter(IEnumerable<string> all, IEnumerable<string> any, IEnumerable<string> none)
        : this(Terms(all), Terms(any), Terms(none))
    {
    }

    public LogFilter(IEnumerable<FilterTerm> all, IEnumerable<FilterTerm> any, IEnumerable<FilterTerm> none)
    {
        All = Clean(all);
        Any = Clean(any);
        None = Clean(none);
    }

    public IReadOnlyList<FilterTerm> All { get; }

    public IReadOnlyList<FilterTerm> Any { get; }

    public IReadOnlyList<FilterTerm> None { get; }

    public bool IsEmpty => All.Count == 0 && Any.Count == 0 && None.Count == 0;

    public static LogFilter Containing(string text) => new([text], [], []);

    public bool SameAs(LogFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return All.SequenceEqual(other.All) && Any.SequenceEqual(other.Any) && None.SequenceEqual(other.None);
    }

    private static IEnumerable<FilterTerm> Terms(IEnumerable<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return texts.Select(t => new FilterTerm(t));
    }

    private static FilterTerm[] Clean(IEnumerable<FilterTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return [.. terms.Where(t => !string.IsNullOrEmpty(t.Text))];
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
    private readonly bool _fields;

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
        _fields = _all.Concat(_any).Concat(_none).Any(n => n.Field != FilterField.Any);
    }

    public bool IsMatch(ReadOnlySpan<byte> entry)
    {
        // Anything but the usual format is parsed in full when a filter names a column, so the
        // older format's component and thread are found too.
        bool usual = entry.StartsWith("<![LOG["u8);
        if (!_bytes || (_fields && !usual))
        {
            LogEntry parsed = LogEntryParser.Parse(_decoder.Decode(entry));
            return Evaluate(n => n.Matches(parsed));
        }

        ReadOnlySpan<byte> message = entry;
        ReadOnlySpan<byte> component = default;
        ReadOnlySpan<byte> thread = default;
        if (usual)
        {
            int end = entry.LastIndexOf("]LOG]!>"u8);
            if (end >= 7)
            {
                message = entry[7..end];
                ReadOnlySpan<byte> header = entry[(end + 7)..];
                component = Attribute(header, "component=\""u8);
                if (_fields)
                {
                    thread = Attribute(header, "thread=\""u8);
                }
            }
        }

        foreach (Needle needle in _all)
        {
            if (!needle.Matches(message, component, thread))
            {
                return false;
            }
        }

        foreach (Needle needle in _none)
        {
            if (needle.Matches(message, component, thread))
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
            if (needle.Matches(message, component, thread))
            {
                return true;
            }
        }

        return false;
    }

    private static ReadOnlySpan<byte> Attribute(ReadOnlySpan<byte> header, ReadOnlySpan<byte> name)
    {
        int start = header.IndexOf(name);
        if (start < 0)
        {
            return default;
        }

        ReadOnlySpan<byte> value = header[(start + name.Length)..];
        int quote = value.IndexOf((byte)'"');
        return quote >= 0 ? value[..quote] : value;
    }

    private bool Evaluate(Func<Needle, bool> matches) =>
        _all.All(matches) && !_none.Any(matches) && (_any.Length == 0 || _any.Any(matches));

    private sealed class Needle
    {
        private readonly string _text;

        public Needle(FilterTerm term)
        {
            _text = term.Text;
            Field = term.Field;
            Lower = Ascii.IsValid(_text) ? Encoding.ASCII.GetBytes(_text.ToLowerInvariant()) : null;
        }

        public byte[]? Lower { get; }

        public FilterField Field { get; }

        public bool Matches(LogEntry entry) => Field switch
        {
            FilterField.Message => In(entry.Message),
            FilterField.Component => string.Equals(entry.Component, _text, StringComparison.OrdinalIgnoreCase),
            FilterField.Thread => string.Equals(entry.Thread, _text, StringComparison.OrdinalIgnoreCase),
            _ => In(entry.Message) || In(entry.Component),
        };

        public bool Matches(ReadOnlySpan<byte> message, ReadOnlySpan<byte> component, ReadOnlySpan<byte> thread) => Field switch
        {
            FilterField.Message => In(message),
            FilterField.Component => component.Length == Lower!.Length && In(component),
            FilterField.Thread => thread.Length == Lower!.Length && In(thread),
            _ => In(message) || In(component),
        };

        private bool In(string haystack) => haystack.Contains(_text, StringComparison.OrdinalIgnoreCase);

        private bool In(ReadOnlySpan<byte> haystack)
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
