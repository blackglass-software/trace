using System.Text;
using Blackglass.Trace.Core;

namespace Blackglass.Trace.Core.Tests;

public sealed class LogFileTests : IDisposable
{
    private const string Header = "<time=\"09:15:42.123-060\" date=\"12-05-2026\" component=\"C\" context=\"\" type=\"1\" thread=\"1\" file=\"f:1\">";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"blackglass-trace-test-{Guid.NewGuid():N}.log");

    public void Dispose()
    {
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
        }
    }

    private static string Entry(string message) => $"<![LOG[{message}]LOG]!>{Header}";

    private static void Append(string path, string text, Encoding? encoding = null)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        byte[] bytes = (encoding ?? new UTF8Encoding(false)).GetBytes(text);
        stream.Write(bytes);
    }

    private static List<string> Messages(LogFile file) =>
        [.. Enumerable.Range(0, file.Count).Select(i => file.GetEntry(i).Message)];

    [Fact]
    public void Reads_entries_from_a_file()
    {
        File.WriteAllText(_path, Entry("one") + "\r\n" + Entry("two\r\nlines") + "\r\nplain\r\n");

        using LogFile file = LogFile.Open(_path);

        Assert.Equal(["one", "two\r\nlines", "plain"], Messages(file));
        Assert.Equal(LogEntryFormat.CmTrace, file.GetEntry(0).Format);
        Assert.Equal(LogEntryFormat.Plain, file.GetEntry(2).Format);
        Assert.Equal(Entry("one"), file.GetText(0));
    }

    [Fact]
    public void An_empty_file_has_no_entries_and_picks_up_content_later()
    {
        File.WriteAllBytes(_path, []);
        using LogFile file = LogFile.Open(_path);
        Assert.Equal(0, file.Count);
        Assert.Null(file.Encoding);
        Assert.False(file.Refresh());

        Append(_path, Entry("hello") + "\r\n");

        Assert.True(file.Refresh());
        Assert.Equal(["hello"], Messages(file));
    }

    [Theory]
    [InlineData("utf-8", true)]
    [InlineData("utf-8", false)]
    [InlineData("utf-16", true)]
    [InlineData("utf-16", false)]
    [InlineData("utf-16BE", true)]
    [InlineData("utf-16BE", false)]
    public void Detects_the_encoding_with_or_without_a_byte_order_mark(string name, bool withBom)
    {
        Encoding encoding = name switch
        {
            "utf-8" => new UTF8Encoding(withBom),
            "utf-16" => new UnicodeEncoding(bigEndian: false, byteOrderMark: withBom),
            _ => new UnicodeEncoding(bigEndian: true, byteOrderMark: withBom),
        };
        string text = Entry("café ✓") + "\r\n" + Entry("second") + "\r\nplain ü\r\n";
        File.WriteAllBytes(_path, [.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);

        using LogFile file = LogFile.Open(_path);

        Assert.Equal(["café ✓", "second", "plain ü"], Messages(file));
    }

    [Fact]
    public void Text_that_is_not_valid_utf8_falls_back_to_the_ansi_code_page()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding windows1252 = Encoding.GetEncoding(1252);
        string text = Entry("café naïve") + "\r\n" + Entry("plain ascii") + "\r\n";
        File.WriteAllBytes(_path, windows1252.GetBytes(text));

        using LogFile file = LogFile.Open(_path, ansiFallback: windows1252);

        Assert.Equal(["café naïve", "plain ascii"], Messages(file));
    }

    [Fact]
    public void Picks_up_entries_appended_after_opening()
    {
        File.WriteAllText(_path, Entry("one") + "\r\n");
        using LogFile file = LogFile.Open(_path);
        Assert.Equal(1, file.Count);

        Append(_path, Entry("two") + "\r\n" + Entry("three") + "\r\n");

        Assert.True(file.Refresh());
        Assert.Equal(["one", "two", "three"], Messages(file));
        Assert.False(file.Refresh());
    }

    [Fact]
    public void An_entry_written_in_two_parts_is_shown_partially_then_completed_without_duplication()
    {
        File.WriteAllText(_path, Entry("one") + "\r\n<![LOG[half wri");
        using LogFile file = LogFile.Open(_path);

        Assert.Equal(2, file.Count);
        Assert.Equal("half wri", file.GetEntry(1).Message);
        Assert.True(file.GetEntry(1).IsMalformed);

        Append(_path, "tten now]LOG]!>" + Header + "\r\n" + Entry("three") + "\r\n");

        Assert.True(file.Refresh());
        Assert.Equal(["one", "half written now", "three"], Messages(file));
        Assert.False(file.GetEntry(1).IsMalformed);
    }

    [Fact]
    public void A_truncated_file_is_read_again_from_the_start()
    {
        File.WriteAllText(_path, Entry("old one") + "\r\n" + Entry("old two") + "\r\n");
        using LogFile file = LogFile.Open(_path);
        int generation = file.Generation;

        using (var stream = new FileStream(_path, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            stream.Write(Encoding.UTF8.GetBytes(Entry("new") + "\r\n"));
        }

        Assert.True(file.Refresh());
        Assert.Equal(["new"], Messages(file));
        Assert.NotEqual(generation, file.Generation);
    }

    /// <summary>Puts another file in place of the log, moving the old one aside first as sync tools do.</summary>
    private void Replace(string incoming)
    {
        string aside = _path + "." + Guid.NewGuid().ToString("N") + ".old";
        File.Move(_path, aside);
        File.Move(incoming, _path);
        File.Delete(aside);
    }

    [Fact]
    public void Follows_a_file_that_a_sync_tool_replaces_with_a_longer_copy()
    {
        string start = Entry("one") + "\r\n" + Entry("two") + "\r\n";
        File.WriteAllText(_path, start);
        using LogFile file = LogFile.Open(_path);
        int generation = file.Generation;

        // What a sync tool does: write the new version beside the file, then put it in its place.
        string incoming = _path + ".incoming";
        File.WriteAllText(incoming, start + Entry("three") + "\r\n");
        Replace(incoming);

        Assert.True(file.Refresh());
        Assert.Equal(["one", "two", "three"], Messages(file));
        Assert.Equal(generation, file.Generation);

        // And again, to be sure the second replacement is followed as well as the first.
        File.WriteAllText(incoming, start + Entry("three") + "\r\n" + Entry("four") + "\r\n");
        Replace(incoming);

        Assert.True(file.Refresh());
        Assert.Equal(["one", "two", "three", "four"], Messages(file));
        Assert.Equal(generation, file.Generation);
    }

    [Fact]
    public void A_file_replaced_by_different_content_is_read_again_from_the_start()
    {
        File.WriteAllText(_path, Entry("old one") + "\r\n" + Entry("old two") + "\r\n");
        using LogFile file = LogFile.Open(_path);
        int generation = file.Generation;

        string incoming = _path + ".incoming";
        File.WriteAllText(incoming, Entry("a different log") + "\r\n" + Entry("with more") + "\r\n" + Entry("entries than before") + "\r\n");
        Replace(incoming);

        Assert.True(file.Refresh());
        Assert.Equal(["a different log", "with more", "entries than before"], Messages(file));
        Assert.NotEqual(generation, file.Generation);
    }

    [Fact]
    public void Never_holds_the_file_open()
    {
        string content = Entry("one") + "\r\n" + Entry("two") + "\r\n";
        File.WriteAllText(_path, content);
        using LogFile file = LogFile.Open(_path);
        Assert.Equal(["one", "two"], Messages(file));

        // Something that insists on having the file to itself must get it.
        using (var alone = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(content.Length, alone.Length);
        }

        // And a new copy can be put over it in one step, which Windows refuses while any
        // program has the file open. This is how OneDrive updates a synced file.
        string incoming = _path + ".incoming";
        File.WriteAllText(incoming, content + Entry("three") + "\r\n");
        File.Move(incoming, _path, overwrite: true);

        Assert.True(file.Refresh());
        Assert.Equal(["one", "two", "three"], Messages(file));
    }

    [Fact]
    public void Shows_many_rows_from_one_read_of_the_file()
    {
        File.WriteAllText(_path, string.Concat(Enumerable.Range(0, 1000).Select(i => Entry($"entry {i}") + "\r\n")));
        using LogFile file = LogFile.Open(_path);

        // Every entry reads back correctly from wherever it is asked for, in any order.
        foreach (int index in new[] { 0, 999, 500, 501, 436, 63, 64, 300, 0 })
        {
            Assert.Equal($"entry {index}", file.GetEntry(index).Message);
        }
    }

    [Fact]
    public void Carries_on_when_the_log_is_moved_away_and_a_new_one_starts()
    {
        File.WriteAllText(_path, Entry("one") + "\r\n" + Entry("two") + "\r\n");
        using LogFile file = LogFile.Open(_path);
        Assert.Equal(["one", "two"], Messages(file));
        int generation = file.Generation;

        // Logs roll over: the full one is renamed and a new one is started under the old name.
        string renamed = _path + ".old";
        File.Move(_path, renamed);
        try
        {
            Assert.False(file.Refresh());
            Assert.Equal(2, file.Count);
            Assert.Equal("one", file.GetEntry(0).Message);

            File.WriteAllText(_path, Entry("first of the new log") + "\r\n");
            Assert.True(file.Refresh());
            Assert.Equal(["first of the new log"], Messages(file));
            Assert.NotEqual(generation, file.Generation);
        }
        finally
        {
            File.Delete(renamed);
        }
    }

    [Fact]
    public void Indexes_a_large_file_correctly_across_internal_buffer_boundaries()
    {
        const int EntryCount = 60_000;
        using (var writer = new StreamWriter(_path, append: false, new UTF8Encoding(false)))
        {
            for (int i = 0; i < EntryCount; i++)
            {
                // Vary the length and include multi-line entries so boundaries fall everywhere.
                string message = i % 7 == 0
                    ? $"entry {i}\r\n{new string('x', i % 211)}\r\nend {i}"
                    : $"entry {i} {new string('y', i % 97)}";
                writer.Write(Entry(message));
                writer.Write("\r\n");
            }
        }

        Assert.True(new FileInfo(_path).Length > 8 * 1024 * 1024);

        using LogFile file = LogFile.Open(_path);

        Assert.Equal(EntryCount, file.Count);
        foreach (int i in new[] { 0, 1, 6, 7, 4_999, 5_000, 29_999, 30_002, EntryCount - 2, EntryCount - 1 })
        {
            Assert.StartsWith($"entry {i}", file.GetEntry(i).Message);
            Assert.False(file.GetEntry(i).IsMalformed);
        }

        Assert.EndsWith("end 59997", file.GetEntry(59_997).Message);
    }

    [Fact]
    public void Asking_for_an_entry_that_does_not_exist_throws()
    {
        File.WriteAllText(_path, Entry("one") + "\r\n");
        using LogFile file = LogFile.Open(_path);

        Assert.Throws<ArgumentOutOfRangeException>(() => file.GetEntry(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => file.GetEntry(-1));
    }
}

public sealed class LogFileSearchTests : IDisposable
{
    private const string Header = "<time=\"09:15:42.123-060\" date=\"12-05-2026\" component=\"PolicyAgent\" context=\"\" type=\"1\" thread=\"1\" file=\"f:1\">";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"blackglass-trace-test-{Guid.NewGuid():N}.log");

    public void Dispose() => File.Delete(_path);

    private List<int> Find(string text, Encoding? encoding = null)
    {
        encoding ??= new UTF8Encoding(false);
        string content =
            $"<![LOG[Download started for package ABC]LOG]!>{Header}\r\n" +
            $"<![LOG[Failed to resolve\r\nserver name (Error 0x80072EE7)]LOG]!>{Header}\r\n" +
            "plain line mentioning thread and type\r\n" +
            $"<![LOG[Café résumé uploaded]LOG]!>{Header}\r\n" +
            "Legacy style message $$<SMS_EXECUTIVE><01-02-2026 03:04:05.006+000><thread=12 (0xC)>\r\n";
        File.WriteAllBytes(_path, [.. encoding.GetPreamble(), .. encoding.GetBytes(content)]);
        using LogFile file = LogFile.Open(_path);
        var matches = new List<int>();
        file.FindMatches(text, 0, file.Count, matches.Add);
        return matches;
    }

    [Theory]
    [InlineData("download", new[] { 0 })]
    [InlineData("DOWNLOAD STARTED", new[] { 0 })]
    [InlineData("0x80072ee7", new[] { 1 })]
    [InlineData("server name", new[] { 1 })]
    [InlineData("policyagent", new[] { 0, 1, 3 })]
    [InlineData("sms_exec", new[] { 4 })]
    [InlineData("rÉsumÉ", new[] { 3 })]
    [InlineData("nothing like this", new int[0])]
    [InlineData("", new[] { 0, 1, 2, 3, 4 })]
    public void Finds_text_in_messages_and_components_ignoring_case(string text, int[] expected)
    {
        Assert.Equal(expected, Find(text));
        Assert.Equal(expected, Find(text, new UnicodeEncoding(false, true)));
    }

    [Theory]
    [InlineData("thread")]
    [InlineData("type")]
    [InlineData("09:15")]
    [InlineData("LOG")]
    public void Does_not_match_on_the_hidden_structure_of_an_entry(string text)
    {
        Assert.DoesNotContain(0, Find(text));
        Assert.DoesNotContain(1, Find(text));
    }
}

public sealed class LogFileFilterTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"blackglass-trace-test-{Guid.NewGuid():N}.log");

    public void Dispose() => File.Delete(_path);

    private static string Entry(string message, string component, int type, string time) =>
        $"<![LOG[{message}]LOG]!><time=\"{time}.000+000\" date=\"12-05-2026\" component=\"{component}\" context=\"\" type=\"{type}\" thread=\"1\" file=\"\">\r\n";

    private LogFile Open()
    {
        File.WriteAllText(
            _path,
            Entry("Download started", "Content", 1, "09:00:00") +
            Entry("Download failed", "Content", 3, "09:00:01") +
            "plain line with no time\r\n" +
            Entry("Policy slow", "Policy", 2, "09:00:03") +
            "Legacy failed $$<Exec><12-05-2026 09:00:04.500+000><thread=1 (0x1)>\r\n");
        return LogFile.Open(_path);
    }

    private static List<int> Find(LogFile file, LogFilter filter)
    {
        var found = new List<int>();
        file.FindMatches(filter, 0, file.Count, found.Add);
        return found;
    }

    [Fact]
    public void Combines_must_contain_show_and_hide_filters()
    {
        using LogFile file = Open();

        Assert.Equal([0, 1], Find(file, new LogFilter(["download"], [], [])));
        Assert.Equal([1, 4], Find(file, new LogFilter([], ["failed"], [])));
        Assert.Equal([0, 1, 3], Find(file, new LogFilter([], ["content", "policy"], [])));
        Assert.Equal([0, 2, 3], Find(file, new LogFilter([], [], ["failed"])));
        Assert.Equal([1], Find(file, new LogFilter(["failed"], ["content", "policy"], ["legacy"])));
        Assert.Equal([0, 1, 2, 3, 4], Find(file, LogFilter.Empty));
        Assert.Equal([1], Find(file, new LogFilter(["FAILED", "dÖwnload".Replace('Ö', 'o')], [], [])));
    }

    [Fact]
    public void Filters_on_a_named_column()
    {
        using LogFile file = Open();

        // "content" is a component here, and "policy" is both a component and a word in a message.
        Assert.Equal([0, 1], Find(file, Terms(new FilterTerm("CONTENT", FilterField.Component))));
        Assert.Equal([], Find(file, Terms(new FilterTerm("conten", FilterField.Component))));
        Assert.Equal([3], Find(file, Terms(new FilterTerm("policy", FilterField.Message))));
        Assert.Equal([], Find(file, Terms(new FilterTerm("content", FilterField.Message))));
        Assert.Equal([4], Find(file, Terms(new FilterTerm("exec", FilterField.Component))));
        Assert.Equal([0, 1, 3, 4], Find(file, Terms(new FilterTerm("1", FilterField.Thread))));
        Assert.Equal([2, 3, 4], Find(file, new LogFilter([], [], [new FilterTerm("Content", FilterField.Component)])));

        static LogFilter Terms(FilterTerm term) => new([term], [], []);
    }

    [Fact]
    public void Indexes_a_large_file_a_slice_at_a_time()
    {
        File.WriteAllText(_path, string.Concat(Enumerable.Range(0, 20_000).Select(i => Entry($"entry {i} of a long file", "Content", 1, "09:00:00"))) + "<![LOG[half");

        using LogFile file = LogFile.Open(_path, indexBudget: 1024 * 1024);
        Assert.False(file.CaughtUp);
        Assert.InRange(file.Count, 1, 19_999);
        Assert.Equal(file.Count, file.StableCount);

        int passes = 0;
        while (!file.CaughtUp && passes++ < 100)
        {
            file.Refresh(1024 * 1024);
        }

        Assert.True(file.CaughtUp);
        Assert.Equal(20_000, file.StableCount);
        Assert.Equal(20_001, file.Count);
        Assert.Equal(new FileInfo(_path).Length, file.Length);
    }

    [Fact]
    public void Tests_a_single_entry()
    {
        using LogFile file = Open();

        Assert.True(file.IsMatch(LogFilter.Containing("policy"), 3));
        Assert.False(file.IsMatch(LogFilter.Containing("policy"), 0));
    }

    [Fact]
    public void Reads_time_and_severity_without_full_parsing()
    {
        using LogFile file = Open();
        var seen = new List<(int Index, long Ticks, LogSeverity Severity)>();

        file.ReadSummaries(0, file.Count, (i, ticks, severity) => seen.Add((i, ticks, severity)));

        Assert.Equal(5, seen.Count);
        Assert.Equal(new DateTime(2026, 12, 5, 9, 0, 0).Ticks, seen[0].Ticks);
        Assert.Equal(LogSeverity.Error, seen[1].Severity);
        Assert.Equal(0, seen[2].Ticks);
        Assert.Equal(LogSeverity.Warning, seen[3].Severity);
        Assert.Equal(new DateTime(2026, 12, 5, 9, 0, 4, 500).Ticks, seen[4].Ticks);
        for (int i = 0; i < seen.Count; i++)
        {
            LogEntry full = file.GetEntry(i);
            Assert.Equal(full.Timestamp?.Ticks ?? 0, seen[i].Ticks);
            Assert.Equal(full.Severity, seen[i].Severity);
        }
    }
}
