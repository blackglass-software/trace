using System.Text;
using Blackglass.Trace.Core;

namespace Blackglass.Trace.Core.Tests;

public class LogEntryScannerTests
{
    private const string Header = "<time=\"09:15:42.123-060\" date=\"12-05-2026\" component=\"C\" context=\"\" type=\"1\" thread=\"1\" file=\"f:1\">";

    public static TheoryData<string> Encodings => new() { "utf-8", "utf-16", "utf-16BE" };

    private static string Entry(string message) => $"<![LOG[{message}]LOG]!>{Header}";

    private static List<string> ScanAll(string text, string encodingName = "utf-8", bool isFinal = true)
    {
        Encoding encoding = Encoding.GetEncoding(encodingName);
        byte[] bytes = encoding.GetBytes(text);
        var spans = new List<BufferSpan>();
        new LogEntryScanner(encoding).Scan(bytes, isFinal, spans);
        return spans.ConvertAll(s => encoding.GetString(bytes, s.Offset, s.Length));
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Splits_one_entry_per_line(string encoding)
    {
        string text = Entry("one") + "\r\n" + Entry("two") + "\r\n" + Entry("three") + "\r\n";

        Assert.Equal([Entry("one"), Entry("two"), Entry("three")], ScanAll(text, encoding));
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Keeps_a_multi_line_entry_together(string encoding)
    {
        string multi = Entry("first\r\nsecond\r\n\r\nfourth");
        string text = Entry("before") + "\r\n" + multi + "\r\n" + Entry("after") + "\r\n";

        Assert.Equal([Entry("before"), multi, Entry("after")], ScanAll(text, encoding));
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Handles_unix_line_endings_and_a_missing_final_line_break(string encoding)
    {
        string text = Entry("one") + "\n" + Entry("two\nmore") + "\n" + Entry("three");

        Assert.Equal([Entry("one"), Entry("two\nmore"), Entry("three")], ScanAll(text, encoding));
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Splits_entries_written_on_one_line_with_no_line_break(string encoding)
    {
        string text = Entry("one") + Entry("two") + Entry("three") + "\r\n" + Entry("four");

        Assert.Equal([Entry("one"), Entry("two"), Entry("three"), Entry("four")], ScanAll(text, encoding));
    }

    [Fact]
    public void Text_after_an_entry_on_the_same_line_becomes_its_own_entry()
    {
        string text = Entry("one") + " trailing words\r\n" + Entry("two");

        Assert.Equal([Entry("one"), " trailing words", Entry("two")], ScanAll(text));
    }

    [Fact]
    public void Trailing_whitespace_after_an_entry_is_kept_with_it_not_split_off()
    {
        string text = Entry("one") + "  \t\r\n" + Entry("two") + "\r\n";

        List<string> entries = ScanAll(text);

        Assert.Equal(2, entries.Count);
        Assert.StartsWith(Entry("one"), entries[0]);
        Assert.Equal(Entry("two"), entries[1]);
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Plain_lines_and_blank_lines_are_handled(string encoding)
    {
        string text = "plain one\r\n\r\n\r\nplain two\r\n" + Entry("structured") + "\r\n\r\nplain three";

        Assert.Equal(["plain one", "plain two", Entry("structured"), "plain three"], ScanAll(text, encoding));
    }

    [Fact]
    public void An_entry_cut_short_ends_where_the_next_one_begins()
    {
        string text = "<![LOG[never finished\r\nsecond line of it\r\n" + Entry("next") + "\r\n";

        Assert.Equal(["<![LOG[never finished\r\nsecond line of it", Entry("next")], ScanAll(text));
    }

    [Fact]
    public void An_unfinished_last_entry_is_emitted_only_when_final()
    {
        string text = Entry("done") + "\r\n<![LOG[still being writ";

        Assert.Equal([Entry("done"), "<![LOG[still being writ"], ScanAll(text, isFinal: true));
        Assert.Equal([Entry("done")], ScanAll(text, isFinal: false));
    }

    [Fact]
    public void An_unfinished_last_line_is_emitted_only_when_final()
    {
        string text = "complete line\r\npartial li";

        Assert.Equal(["complete line", "partial li"], ScanAll(text, isFinal: true));
        Assert.Equal(["complete line"], ScanAll(text, isFinal: false));
    }

    [Fact]
    public void Header_values_containing_angle_brackets_do_not_end_the_entry_early()
    {
        string entry = "<![LOG[m]LOG]!><time=\"01:00:00.000+000\" date=\"01-01-2026\" component=\"<unknown>\" context=\"\" type=\"1\" thread=\"1\" file=\"a>b\">";
        string text = entry + Entry("two") + "\r\n";

        Assert.Equal([entry, Entry("two")], ScanAll(text));
    }

    [Fact]
    public void Returns_the_number_of_bytes_consumed()
    {
        byte[] complete = Encoding.UTF8.GetBytes(Entry("one") + "\r\n");
        byte[] bytes = [.. complete, .. Encoding.UTF8.GetBytes("<![LOG[part")];
        var spans = new List<BufferSpan>();

        int consumed = new LogEntryScanner(Encoding.UTF8).Scan(bytes, isFinal: false, spans);

        Assert.Equal(complete.Length, consumed);
        Assert.Single(spans);
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void Feeding_the_data_in_pieces_gives_the_same_entries_wherever_the_pieces_split(string encodingName)
    {
        Encoding encoding = Encoding.GetEncoding(encodingName);
        string text =
            "plain first\r\n" +
            Entry("one") + "\r\n" +
            Entry("multi\r\nline\r\nentry") + "\r\n" +
            Entry("a") + Entry("b") + "\r\n" +
            "\r\n" +
            "<![LOG[cut short\r\n" +
            Entry("café ✓ unicode") + "\n" +
            "plain last";
        byte[] bytes = encoding.GetBytes(text);
        List<string> expected = ScanAll(text, encodingName);
        Assert.Equal(
            [
                "plain first",
                Entry("one"),
                Entry("multi\r\nline\r\nentry"),
                Entry("a"),
                Entry("b"),
                "<![LOG[cut short",
                Entry("café ✓ unicode"),
                "plain last",
            ],
            expected);

        for (int split = 0; split <= bytes.Length; split++)
        {
            var scanner = new LogEntryScanner(encoding);
            var actual = new List<string>();
            var spans = new List<BufferSpan>();

            // First piece: more data is still to come.
            int consumed = scanner.Scan(bytes.AsSpan(0, split), isFinal: false, spans);
            actual.AddRange(spans.ConvertAll(s => encoding.GetString(bytes, s.Offset, s.Length)));

            // Second piece: everything not yet consumed, and this time it is the end.
            spans.Clear();
            scanner.Scan(bytes.AsSpan(consumed), isFinal: true, spans);
            actual.AddRange(spans.ConvertAll(s => encoding.GetString(bytes, consumed + s.Offset, s.Length)));

            Assert.True(expected.SequenceEqual(actual), $"Mismatch when split at byte {split}.");
        }
    }

    [Fact]
    public void A_runaway_unfinished_entry_is_cut_back_to_its_first_line()
    {
        var scanner = new LogEntryScanner(Encoding.UTF8, maxOpenEntryBytes: 64);
        string text = "<![LOG[never finished\r\n" + string.Concat(Enumerable.Repeat("filler line\r\n", 20));
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        var spans = new List<BufferSpan>();

        int consumed = scanner.Scan(bytes, isFinal: false, spans);

        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(21, spans.Count);
        Assert.Equal("<![LOG[never finished", Encoding.UTF8.GetString(bytes, spans[0].Offset, spans[0].Length));
        Assert.Equal("filler line", Encoding.UTF8.GetString(bytes, spans[1].Offset, spans[1].Length));
    }

    [Fact]
    public void A_huge_line_with_no_line_break_is_cut_into_pieces_without_losing_anything()
    {
        var scanner = new LogEntryScanner(Encoding.UTF8, maxOpenEntryBytes: 64);
        string text = string.Concat(Enumerable.Repeat("café ", 100));
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        var spans = new List<BufferSpan>();

        int consumed = scanner.Scan(bytes, isFinal: true, spans);

        Assert.Equal(bytes.Length, consumed);
        Assert.True(spans.Count > 1);
        Assert.All(spans, s => Assert.True(s.Length <= 64));
        Assert.Equal(text, string.Concat(spans.ConvertAll(s => Encoding.UTF8.GetString(bytes, s.Offset, s.Length))));
    }

    [Fact]
    public void Empty_input_gives_nothing()
    {
        var spans = new List<BufferSpan>();

        Assert.Equal(0, new LogEntryScanner(Encoding.UTF8).Scan([], isFinal: true, spans));
        Assert.Empty(spans);
    }
}
