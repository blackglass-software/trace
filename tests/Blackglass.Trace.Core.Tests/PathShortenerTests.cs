using Blackglass.Trace.Core;

namespace Blackglass.Trace.Core.Tests;

public class PathShortenerTests
{
    [Fact]
    public void Starts_with_the_whole_path()
    {
        Assert.Equal(@"C:\Logs\app.log", PathShortener.Candidates(@"C:\Logs\app.log").First());
    }

    [Fact]
    public void Drops_folders_from_the_middle_keeping_the_drive_and_the_file()
    {
        string[] expected =
        [
            @"C:\One\Two\Three\app.log",
            @"C:\...\Two\Three\app.log",
            @"C:\...\Three\app.log",
            @"C:\...\app.log",
            @"...\app.log",
        ];

        Assert.Equal(expected, PathShortener.Candidates(@"C:\One\Two\Three\app.log"));
    }

    [Fact]
    public void Keeps_the_server_and_share_of_a_network_path()
    {
        string[] expected =
        [
            @"\\server\share\Users\Logs\app.log",
            @"\\server\share\...\Logs\app.log",
            @"\\server\share\...\app.log",
            @"...\app.log",
        ];

        Assert.Equal(expected, PathShortener.Candidates(@"\\server\share\Users\Logs\app.log"));
    }

    [Fact]
    public void A_file_straight_under_the_drive_only_loses_the_drive()
    {
        Assert.Equal([@"C:\app.log", @"...\app.log"], PathShortener.Candidates(@"C:\app.log"));
    }

    [Fact]
    public void A_bare_file_name_is_left_alone()
    {
        Assert.Equal(["app.log"], PathShortener.Candidates("app.log"));
    }

    [Theory]
    [InlineData(@"\\server")]
    [InlineData(@"\\server\share")]
    [InlineData(@"C:\")]
    [InlineData("")]
    public void A_path_with_no_file_is_left_alone(string path)
    {
        Assert.Equal([path], PathShortener.Candidates(path));
    }

    [Fact]
    public void Every_shortened_form_ends_with_the_file_name_and_gets_no_longer()
    {
        const string Path = @"\\host.example\c$\Users\someone\Library\Tools\Logs\Tool-PC-01-someone-20260101.log";
        string[] all = [.. PathShortener.Candidates(Path)];

        Assert.All(all, c => Assert.EndsWith(@"\Tool-PC-01-someone-20260101.log", c, StringComparison.Ordinal));
        for (int i = 2; i < all.Length; i++)
        {
            Assert.True(all[i].Length < all[i - 1].Length);
        }
    }
}
