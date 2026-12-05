namespace Blackglass.Trace.Core;

/// <summary>Severity of a log entry.</summary>
public enum LogSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>The on-disk format an entry was written in.</summary>
public enum LogEntryFormat
{
    /// <summary>A line of text with no recognised structure.</summary>
    Plain = 0,

    /// <summary><c>&lt;![LOG[message]LOG]!&gt;&lt;time="..." date="..." ...&gt;</c></summary>
    CmTrace = 1,

    /// <summary><c>message $$&lt;component&gt;&lt;date time&gt;&lt;thread=...&gt;</c></summary>
    Legacy = 2,
}

/// <summary>A single parsed log entry.</summary>
public sealed record LogEntry
{
    /// <summary>The message text. May span several lines.</summary>
    public required string Message { get; init; }

    public LogEntryFormat Format { get; init; }

    public LogSeverity Severity { get; init; }

    /// <summary>
    /// The wall-clock time exactly as the writer recorded it, or <c>null</c> when the entry has
    /// no usable timestamp. No time zone conversion is applied.
    /// </summary>
    public DateTime? Timestamp { get; init; }

    /// <summary>
    /// The raw time zone bias, in minutes, that followed the time, or <c>null</c> when absent.
    /// Writers disagree on its sign, so it is preserved as written and never applied.
    /// </summary>
    public int? BiasMinutes { get; init; }

    public string Component { get; init; } = string.Empty;

    public string Context { get; init; } = string.Empty;

    public string Thread { get; init; } = string.Empty;

    public string SourceFile { get; init; } = string.Empty;

    /// <summary>
    /// True when the entry looked like a structured entry but could not be fully parsed, for
    /// example because it was truncated. The text is preserved in <see cref="Message"/>.
    /// </summary>
    public bool IsMalformed { get; init; }
}
