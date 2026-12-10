namespace Blackglass.Trace.Core;

/// <summary>
/// Shortens a file path for showing in a narrow space. The file name is what tells one log from
/// another, so it is kept whole, along with the drive or server the path starts with, and the
/// folders in between are the first thing to go.
/// </summary>
public static class PathShortener
{
    /// <summary>What stands in for the folders that were left out.</summary>
    public const string Ellipsis = "...";

    /// <summary>
    /// The ways the path can be written, longest first: the whole path, then with fewer and
    /// fewer of its folders, ending with the file name alone behind an ellipsis.
    /// </summary>
    public static IEnumerable<string> Candidates(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        yield return path;

        int rootLength = RootLength(path);
        string[] parts = path[rootLength..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            yield break;
        }

        string root = path[..rootLength].TrimEnd('\\');
        string file = parts[^1];
        if (root.Length > 0)
        {
            // Keep the folders nearest the file for as long as they fit.
            for (int kept = parts.Length - 2; kept >= 0; kept--)
            {
                string tail = string.Join('\\', parts[^(kept + 1)..]);
                yield return $@"{root}\{Ellipsis}\{tail}";
            }
        }

        if (root.Length > 0 || parts.Length > 1)
        {
            yield return $@"{Ellipsis}\{file}";
        }
    }

    /// <summary>How much of the path is its drive ("C:\") or its server and share ("\\server\share\").</summary>
    private static int RootLength(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            int server = path.IndexOf('\\', 2);
            if (server < 0)
            {
                return path.Length;
            }

            int share = path.IndexOf('\\', server + 1);
            return share < 0 ? path.Length : share + 1;
        }

        if (path.Length >= 2 && path[1] == ':')
        {
            return path.Length >= 3 && path[2] == '\\' ? 3 : 2;
        }

        return 0;
    }
}
