using Blackglass.Trace.Core;

namespace Blackglass.Trace.Core.Tests;

public class LogEntryParserTests
{
    [Fact]
    public void Parses_a_standard_entry()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[Policy evaluation started]LOG]!><time=\"09:15:42.123-060\" date=\"12-05-2026\" component=\"PolicyAgent\" context=\"\" type=\"1\" thread=\"4312\" file=\"policyagent.cpp:812\">");

        Assert.Equal(LogEntryFormat.CmTrace, entry.Format);
        Assert.Equal("Policy evaluation started", entry.Message);
        Assert.Equal(new DateTime(2026, 12, 5, 9, 15, 42, 123), entry.Timestamp);
        Assert.Equal(-60, entry.BiasMinutes);
        Assert.Equal("PolicyAgent", entry.Component);
        Assert.Equal(string.Empty, entry.Context);
        Assert.Equal(LogSeverity.Info, entry.Severity);
        Assert.Equal("4312", entry.Thread);
        Assert.Equal("policyagent.cpp:812", entry.SourceFile);
        Assert.False(entry.IsMalformed);
    }

    [Theory]
    [InlineData("0", LogSeverity.Info)]
    [InlineData("1", LogSeverity.Info)]
    [InlineData("2", LogSeverity.Warning)]
    [InlineData("3", LogSeverity.Error)]
    [InlineData("", LogSeverity.Info)]
    [InlineData("9", LogSeverity.Info)]
    [InlineData("error", LogSeverity.Info)]
    public void Maps_type_to_severity(string type, LogSeverity expected)
    {
        LogEntry entry = LogEntryParser.Parse(
            $"<![LOG[x]LOG]!><time=\"01:02:03.000+000\" date=\"01-02-2026\" component=\"c\" context=\"\" type=\"{type}\" thread=\"1\" file=\"\">");

        Assert.Equal(expected, entry.Severity);
    }

    [Fact]
    public void Keeps_line_breaks_inside_a_message()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[First line\r\nSecond line\r\n  Third line]LOG]!><time=\"10:00:00.000+000\" date=\"03-04-2026\" component=\"c\" context=\"\" type=\"3\" thread=\"7\" file=\"f\">");

        Assert.Equal("First line\r\nSecond line\r\n  Third line", entry.Message);
        Assert.Equal(LogSeverity.Error, entry.Severity);
    }

    [Fact]
    public void Parses_intune_style_times_with_seven_digits_and_unpadded_dates()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[[Win32App] Processing app]LOG]!><time=\"7:05:09.1234567\" date=\"3-9-2026\" component=\"IntuneManagementExtension\" context=\"\" type=\"1\" thread=\"12\" file=\"\">");

        Assert.Equal(new DateTime(2026, 3, 9, 7, 5, 9).AddTicks(1234567), entry.Timestamp);
        Assert.Null(entry.BiasMinutes);
        Assert.Equal("[Win32App] Processing app", entry.Message);
    }

    [Fact]
    public void Accepts_attributes_in_any_order_and_ignores_unknown_ones()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[m]LOG]!><type=\"2\" extra=\"zzz\" component=\"Comp\" date=\"11-30-2026\" time=\"23:59:59.999+300\">");

        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.Equal("Comp", entry.Component);
        Assert.Equal(new DateTime(2026, 11, 30, 23, 59, 59, 999), entry.Timestamp);
        Assert.Equal(300, entry.BiasMinutes);
    }

    [Fact]
    public void Message_may_contain_angle_brackets_quotes_and_xml()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[<Policy name=\"a\"><Rule id=\"1\"/></Policy> returned \"OK\"]LOG]!><time=\"01:00:00.000+000\" date=\"01-01-2026\" component=\"c\" context=\"\" type=\"1\" thread=\"1\" file=\"\">");

        Assert.Equal("<Policy name=\"a\"><Rule id=\"1\"/></Policy> returned \"OK\"", entry.Message);
        Assert.Equal("c", entry.Component);
    }

    [Fact]
    public void Message_containing_the_terminator_text_is_not_cut_short()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[Saw ]LOG]!> in the text]LOG]!><time=\"01:00:00.000+000\" date=\"01-01-2026\" component=\"c\" context=\"\" type=\"1\" thread=\"1\" file=\"\">");

        Assert.Equal("Saw ]LOG]!> in the text", entry.Message);
        Assert.Equal("c", entry.Component);
    }

    [Fact]
    public void Empty_message_is_allowed()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[]LOG]!><time=\"01:00:00.000+000\" date=\"01-01-2026\" component=\"c\" context=\"\" type=\"1\" thread=\"1\" file=\"\">");

        Assert.Equal(string.Empty, entry.Message);
        Assert.False(entry.IsMalformed);
    }

    [Fact]
    public void Truncated_entry_keeps_its_text_and_is_flagged()
    {
        LogEntry entry = LogEntryParser.Parse("<![LOG[The writer stopped half way thr");

        Assert.Equal(LogEntryFormat.CmTrace, entry.Format);
        Assert.Equal("The writer stopped half way thr", entry.Message);
        Assert.True(entry.IsMalformed);
        Assert.Null(entry.Timestamp);
    }

    [Fact]
    public void Entry_with_terminator_but_no_attributes_is_flagged()
    {
        LogEntry entry = LogEntryParser.Parse("<![LOG[Message only]LOG]!>");

        Assert.Equal("Message only", entry.Message);
        Assert.True(entry.IsMalformed);
    }

    [Fact]
    public void Truncated_attribute_block_still_yields_what_was_written()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[m]LOG]!><time=\"08:00:00.000+000\" date=\"02-03-2026\" component=\"Half");

        Assert.Equal("m", entry.Message);
        Assert.Equal(new DateTime(2026, 2, 3, 8, 0, 0), entry.Timestamp);
        Assert.Equal("Half", entry.Component);
    }

    [Theory]
    [InlineData("25:00:00.000", "01-01-2026")]
    [InlineData("10:61:00.000", "01-01-2026")]
    [InlineData("10:00:00.000", "13-01-2026")]
    [InlineData("10:00:00.000", "02-30-2026")]
    [InlineData("garbage", "01-01-2026")]
    [InlineData("10:00:00.000", "garbage")]
    [InlineData("", "")]
    public void Invalid_time_or_date_gives_no_timestamp_but_keeps_the_entry(string time, string date)
    {
        LogEntry entry = LogEntryParser.Parse(
            $"<![LOG[still here]LOG]!><time=\"{time}\" date=\"{date}\" component=\"c\" context=\"\" type=\"2\" thread=\"1\" file=\"\">");

        Assert.Null(entry.Timestamp);
        Assert.Equal("still here", entry.Message);
        Assert.Equal(LogSeverity.Warning, entry.Severity);
    }

    [Fact]
    public void Year_first_dates_are_understood()
    {
        LogEntry entry = LogEntryParser.Parse(
            "<![LOG[m]LOG]!><time=\"10:00:00\" date=\"2026-12-05\" component=\"c\" context=\"\" type=\"1\" thread=\"1\" file=\"\">");

        Assert.Equal(new DateTime(2026, 12, 5, 10, 0, 0), entry.Timestamp);
    }

    [Fact]
    public void Parses_a_legacy_entry()
    {
        LogEntry entry = LogEntryParser.Parse(
            "Raising event: instance of CCM_Event  $$<CcmExec><12-05-2026 09:15:42.123-060><thread=5120 (0x1400)>");

        Assert.Equal(LogEntryFormat.Legacy, entry.Format);
        Assert.Equal("Raising event: instance of CCM_Event", entry.Message);
        Assert.Equal("CcmExec", entry.Component);
        Assert.Equal(new DateTime(2026, 12, 5, 9, 15, 42, 123), entry.Timestamp);
        Assert.Equal(-60, entry.BiasMinutes);
        Assert.Equal("5120", entry.Thread);
        Assert.Equal(LogSeverity.Info, entry.Severity);
    }

    [Fact]
    public void Legacy_entry_without_a_thread_group_still_parses()
    {
        LogEntry entry = LogEntryParser.Parse("Started $$<SMS_EXECUTIVE><01-02-2026 03:04:05.006+000>");

        Assert.Equal(LogEntryFormat.Legacy, entry.Format);
        Assert.Equal("SMS_EXECUTIVE", entry.Component);
        Assert.Equal(string.Empty, entry.Thread);
    }

    [Theory]
    [InlineData("Cost was $$<5 today")]
    [InlineData("text $$<comp><not a date><thread=1>")]
    [InlineData("text $$<comp>")]
    public void Text_that_only_resembles_the_legacy_format_stays_plain(string text)
    {
        LogEntry entry = LogEntryParser.Parse(text);

        Assert.Equal(LogEntryFormat.Plain, entry.Format);
        Assert.Equal(text, entry.Message);
    }

    [Theory]
    [InlineData("Just a line of text")]
    [InlineData("  indented, with trailing spaces  ")]
    [InlineData("")]
    [InlineData("<not a log entry>")]
    [InlineData(" <![LOG[leading space means it is not at the start]LOG]!>")]
    public void Anything_else_is_plain_text(string text)
    {
        LogEntry entry = LogEntryParser.Parse(text);

        Assert.Equal(LogEntryFormat.Plain, entry.Format);
        Assert.Equal(text, entry.Message);
        Assert.Null(entry.Timestamp);
    }

    [Fact]
    public void Trailing_line_breaks_are_not_part_of_the_entry()
    {
        Assert.Equal("plain", LogEntryParser.Parse("plain\r\n").Message);
        Assert.Equal("plain", LogEntryParser.Parse("plain\n").Message);
    }

    [Theory]
    [InlineData("09:15:42", 9, 15, 42, 0, null)]
    [InlineData("09:15:42.5", 9, 15, 42, 5_000_000, null)]
    [InlineData("09:15:42.123", 9, 15, 42, 1_230_000, null)]
    [InlineData("09:15:42.123456789", 9, 15, 42, 1_234_567, null)]
    [InlineData("09:15:42.123+060", 9, 15, 42, 1_230_000, 60)]
    [InlineData("09:15:42.123-480", 9, 15, 42, 1_230_000, -480)]
    [InlineData("9:05:02.000+0", 9, 5, 2, 0, 0)]
    public void Time_parsing_handles_the_variants_seen_in_real_logs(
        string text, int hours, int minutes, int seconds, long fractionTicks, int? bias)
    {
        Assert.True(LogEntryParser.TryParseTime(text, out TimeSpan time, out int? parsedBias));
        Assert.Equal(new TimeSpan(hours, minutes, seconds) + TimeSpan.FromTicks(fractionTicks), time);
        Assert.Equal(bias, parsedBias);
    }

    [Theory]
    [InlineData("")]
    [InlineData("9")]
    [InlineData("09:15")]
    [InlineData("09:15:42x")]
    [InlineData("09:15:42.123+")]
    [InlineData("aa:bb:cc")]
    [InlineData("24:00:00")]
    public void Time_parsing_rejects_nonsense(string text)
    {
        Assert.False(LogEntryParser.TryParseTime(text, out _, out int? bias));
        Assert.Null(bias);
    }
}
