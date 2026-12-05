using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Blackglass.Trace.Core;

/// <summary>Works out how a log file's bytes should be read as text.</summary>
public static class LogEncoding
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UnicodeEncoding Utf16LittleEndian = new(bigEndian: false, byteOrderMark: false);
    private static readonly UnicodeEncoding Utf16BigEndian = new(bigEndian: true, byteOrderMark: false);

    /// <summary>
    /// Detects the encoding from the first bytes of a file. Returns the encoding and the number
    /// of leading byte-order-mark bytes to skip.
    /// </summary>
    public static (Encoding Encoding, int PreambleLength) Detect(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
        {
            return (Utf8NoBom, 3);
        }

        if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xFE)
        {
            return (Utf16LittleEndian, 2);
        }

        if (head.Length >= 2 && head[0] == 0xFE && head[1] == 0xFF)
        {
            return (Utf16BigEndian, 2);
        }

        // UTF-16 without a byte order mark: mostly-ASCII text has a zero in every other byte.
        int pairs = head.Length / 2;
        if (pairs >= 8)
        {
            int evenZeros = 0;
            int oddZeros = 0;
            for (int i = 0; i < pairs; i++)
            {
                if (head[i * 2] == 0)
                {
                    evenZeros++;
                }

                if (head[(i * 2) + 1] == 0)
                {
                    oddZeros++;
                }
            }

            if (oddZeros * 10 >= pairs * 7 && evenZeros * 10 <= pairs)
            {
                return (Utf16LittleEndian, 0);
            }

            if (evenZeros * 10 >= pairs * 7 && oddZeros * 10 <= pairs)
            {
                return (Utf16BigEndian, 0);
            }
        }

        return (Utf8NoBom, 0);
    }

    internal static bool IsUtf16(Encoding encoding) => encoding.CodePage is 1200 or 1201;

    internal static bool IsBigEndian(Encoding encoding) => encoding.CodePage == 1201;
}

/// <summary>
/// Decodes the bytes of a single entry. Files without a byte order mark are read as UTF-8, and
/// any entry that is not valid UTF-8 falls back to the legacy ANSI code page, so logs written by
/// older tools still show accented and box-drawing characters correctly.
/// </summary>
public sealed class LogTextDecoder
{
    private static readonly Lazy<Encoding> SystemAnsi = new(ResolveSystemAnsi);

    private readonly Encoding _encoding;
    private readonly Encoding _fallback;
    private readonly bool _utf16;

    public LogTextDecoder(Encoding encoding, Encoding? ansiFallback = null)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        _encoding = encoding;
        _utf16 = LogEncoding.IsUtf16(encoding);
        _fallback = ansiFallback ?? SystemAnsi.Value;
    }

    public Encoding Encoding => _encoding;

    public string Decode(ReadOnlySpan<byte> bytes)
    {
        if (_utf16)
        {
            return _encoding.GetString(bytes);
        }

        return Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : _fallback.GetString(bytes);
    }

    private static Encoding ResolveSystemAnsi()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            int codePage = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
            if (codePage is 0 or 65001)
            {
                codePage = 1252;
            }

            return Encoding.GetEncoding(codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }
}
