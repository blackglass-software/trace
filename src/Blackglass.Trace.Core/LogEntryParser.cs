namespace Blackglass.Trace.Core;

/// <summary>
/// Turns the text of one log entry into a <see cref="LogEntry"/>. Never throws on bad input:
/// anything that cannot be understood is returned as plain text so nothing is ever hidden.
/// </summary>
public static class LogEntryParser
{
    internal const string CmTraceStart = "<![LOG[";
    internal const string CmTraceEnd = "]LOG]!>";
    private const string LegacyMarker = "$$<";

    public static LogEntry Parse(ReadOnlySpan<char> text)
    {
        text = text.TrimEnd("\r\n");

        if (text.StartsWith(CmTraceStart, StringComparison.Ordinal))
        {
            return ParseCmTrace(text);
        }

        int legacy = text.LastIndexOf(LegacyMarker, StringComparison.Ordinal);
        if (legacy >= 0 && TryParseLegacy(text, legacy, out LogEntry? entry))
        {
            return entry;
        }

        return new LogEntry { Message = text.ToString(), Format = LogEntryFormat.Plain };
    }

    private static LogEntry ParseCmTrace(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> body = text[CmTraceStart.Length..];

        // Prefer a terminator that is followed by the attribute block, so a message that
        // happens to contain the terminator text does not cut the entry short.
        int end = body.IndexOf(CmTraceEnd + "<", StringComparison.Ordinal);
        if (end < 0)
        {
            end = body.IndexOf(CmTraceEnd, StringComparison.Ordinal);
        }

        if (end < 0)
        {
            return new LogEntry
            {
                Message = body.ToString(),
                Format = LogEntryFormat.CmTrace,
                IsMalformed = true,
            };
        }

        ReadOnlySpan<char> message = body[..end];
        ReadOnlySpan<char> header = body[(end + CmTraceEnd.Length)..];

        ReadOnlySpan<char> time = default;
        ReadOnlySpan<char> date = default;
        string component = string.Empty;
        string context = string.Empty;
        string thread = string.Empty;
        string file = string.Empty;
        LogSeverity severity = LogSeverity.Info;
        bool sawAttribute = false;

        int i = 0;
        while (i < header.Length)
        {
            while (i < header.Length && !char.IsAsciiLetter(header[i]))
            {
                i++;
            }

            int nameStart = i;
            while (i < header.Length && (char.IsAsciiLetterOrDigit(header[i]) || header[i] == '_'))
            {
                i++;
            }

            ReadOnlySpan<char> name = header[nameStart..i];
            if (name.IsEmpty || i + 1 >= header.Length || header[i] != '=' || header[i + 1] != '"')
            {
                continue;
            }

            i += 2;
            int valueLength = header[i..].IndexOf('"');
            ReadOnlySpan<char> value;
            if (valueLength < 0)
            {
                value = header[i..];
                i = header.Length;
            }
            else
            {
                value = header.Slice(i, valueLength);
                i += valueLength + 1;
            }

            sawAttribute = true;
            if (name.Equals("time", StringComparison.OrdinalIgnoreCase))
            {
                time = value;
            }
            else if (name.Equals("date", StringComparison.OrdinalIgnoreCase))
            {
                date = value;
            }
            else if (name.Equals("component", StringComparison.OrdinalIgnoreCase))
            {
                component = value.ToString();
            }
            else if (name.Equals("context", StringComparison.OrdinalIgnoreCase))
            {
                context = value.ToString();
            }
            else if (name.Equals("type", StringComparison.OrdinalIgnoreCase))
            {
                severity = ParseSeverity(value);
            }
            else if (name.Equals("thread", StringComparison.OrdinalIgnoreCase))
            {
                thread = value.ToString();
            }
            else if (name.Equals("file", StringComparison.OrdinalIgnoreCase))
            {
                file = value.ToString();
            }
        }

        DateTime? timestamp = null;
        int? bias = null;
        if (TryParseTime(time, out TimeSpan timeOfDay, out int? parsedBias))
        {
            bias = parsedBias;
            if (TryParseDate(date, out DateTime day))
            {
                timestamp = day + timeOfDay;
            }
        }

        return new LogEntry
        {
            Message = message.ToString(),
            Format = LogEntryFormat.CmTrace,
            Severity = severity,
            Timestamp = timestamp,
            BiasMinutes = bias,
            Component = component,
            Context = context,
            Thread = thread,
            SourceFile = file,
            IsMalformed = !sawAttribute,
        };
    }

    private static bool TryParseLegacy(ReadOnlySpan<char> text, int marker, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out LogEntry? entry)
    {
        entry = null;
        ReadOnlySpan<char> message = text[..marker];
        ReadOnlySpan<char> rest = text[(marker + 2)..];

        if (!TryReadGroup(ref rest, out ReadOnlySpan<char> component) ||
            !TryReadGroup(ref rest, out ReadOnlySpan<char> stamp))
        {
            return false;
        }

        stamp = stamp.Trim();
        int space = stamp.IndexOf(' ');
        if (space < 0 ||
            !TryParseDate(stamp[..space], out DateTime day) ||
            !TryParseTime(stamp[(space + 1)..], out TimeSpan timeOfDay, out int? bias))
        {
            return false;
        }

        string thread = string.Empty;
        if (TryReadGroup(ref rest, out ReadOnlySpan<char> threadGroup))
        {
            const string Prefix = "thread=";
            threadGroup = threadGroup.Trim();
            if (threadGroup.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                threadGroup = threadGroup[Prefix.Length..];
                int end = threadGroup.IndexOf(' ');
                thread = (end < 0 ? threadGroup : threadGroup[..end]).ToString();
            }
        }

        entry = new LogEntry
        {
            Message = message.TrimEnd().ToString(),
            Format = LogEntryFormat.Legacy,
            Timestamp = day + timeOfDay,
            BiasMinutes = bias,
            Component = component.Trim().ToString(),
            Thread = thread,
        };
        return true;
    }

    private static bool TryReadGroup(ref ReadOnlySpan<char> rest, out ReadOnlySpan<char> group)
    {
        group = default;
        if (rest.IsEmpty || rest[0] != '<')
        {
            return false;
        }

        int close = rest.IndexOf('>');
        if (close < 0)
        {
            return false;
        }

        group = rest[1..close];
        rest = rest[(close + 1)..];
        return true;
    }

    private static LogSeverity ParseSeverity(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        if (value.Length == 1)
        {
            if (value[0] == '2')
            {
                return LogSeverity.Warning;
            }

            if (value[0] == '3')
            {
                return LogSeverity.Error;
            }
        }

        return LogSeverity.Info;
    }

    /// <summary>Parses <c>H:mm:ss[.fraction][+|-bias]</c>.</summary>
    internal static bool TryParseTime(ReadOnlySpan<char> text, out TimeSpan time, out int? bias)
    {
        time = default;
        bias = null;
        text = text.Trim();

        int p = 0;
        if (!ReadDigits(text, ref p, 2, out int hours) || !Expect(text, ref p, ':') ||
            !ReadDigits(text, ref p, 2, out int minutes) || !Expect(text, ref p, ':') ||
            !ReadDigits(text, ref p, 2, out int seconds))
        {
            return false;
        }

        long fractionTicks = 0;
        if (p < text.Length && (text[p] == '.' || text[p] == ','))
        {
            p++;
            int digits = 0;
            while (p < text.Length && char.IsAsciiDigit(text[p]))
            {
                // Ticks are 100 ns, so anything beyond seven digits is dropped.
                if (digits < 7)
                {
                    fractionTicks = (fractionTicks * 10) + (text[p] - '0');
                    digits++;
                }

                p++;
            }

            for (; digits < 7; digits++)
            {
                fractionTicks *= 10;
            }
        }

        if (p < text.Length && (text[p] == '+' || text[p] == '-'))
        {
            bool negative = text[p] == '-';
            p++;
            if (!ReadDigits(text, ref p, 4, out int value))
            {
                return false;
            }

            bias = negative ? -value : value;
        }

        if (p != text.Length || hours > 23 || minutes > 59 || seconds > 59)
        {
            bias = null;
            return false;
        }

        time = new TimeSpan(hours, minutes, seconds) + TimeSpan.FromTicks(fractionTicks);
        return true;
    }

    /// <summary>Parses <c>M-d-yyyy</c> or <c>yyyy-M-d</c>, with '-' or '/' as the separator.</summary>
    internal static bool TryParseDate(ReadOnlySpan<char> text, out DateTime date)
    {
        date = default;
        text = text.Trim();

        int p = 0;
        if (!ReadDigits(text, ref p, 4, out int a) || !ExpectSeparator(text, ref p))
        {
            return false;
        }

        int firstLength = p - 1;
        if (!ReadDigits(text, ref p, 2, out int b) || !ExpectSeparator(text, ref p) ||
            !ReadDigits(text, ref p, 4, out int c) || p != text.Length)
        {
            return false;
        }

        int year, month, day;
        if (firstLength == 4)
        {
            (year, month, day) = (a, b, c);
        }
        else
        {
            (month, day, year) = (a, b, c);
        }

        if (year < 1 || year > 9999 || month < 1 || month > 12 ||
            day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateTime(year, month, day);
        return true;
    }

    private static bool ReadDigits(ReadOnlySpan<char> text, ref int p, int maxDigits, out int value)
    {
        value = 0;
        int start = p;
        while (p < text.Length && p - start < maxDigits && char.IsAsciiDigit(text[p]))
        {
            value = (value * 10) + (text[p] - '0');
            p++;
        }

        return p > start;
    }

    private static bool Expect(ReadOnlySpan<char> text, ref int p, char expected)
    {
        if (p < text.Length && text[p] == expected)
        {
            p++;
            return true;
        }

        return false;
    }

    private static bool ExpectSeparator(ReadOnlySpan<char> text, ref int p)
    {
        if (p < text.Length && (text[p] == '-' || text[p] == '/'))
        {
            p++;
            return true;
        }

        return false;
    }
}
