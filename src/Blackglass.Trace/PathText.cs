using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Blackglass.Trace.Core;

namespace Blackglass.Trace;

/// <summary>
/// Shows a file path on one line. When there is not room for all of it, folders are left out
/// of the middle so the file name can still be read.
/// </summary>
internal sealed class PathText : FrameworkElement
{
    private string _path = string.Empty;
    private FormattedText? _text;

    public string Path
    {
        get => _path;
        set
        {
            _path = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _text = null;
        foreach (string candidate in PathShortener.Candidates(_path))
        {
            _text = Format(candidate);
            if (_text.WidthIncludingTrailingWhitespace <= availableSize.Width)
            {
                break;
            }
        }

        if (_text is null)
        {
            return default;
        }

        // Even the file name alone is too long: let it be cut short at the end.
        if (_text.WidthIncludingTrailingWhitespace > availableSize.Width)
        {
            _text.MaxTextWidth = Math.Max(1, availableSize.Width);
            _text.MaxLineCount = 1;
            _text.Trimming = TextTrimming.CharacterEllipsis;
        }

        return new Size(Math.Min(availableSize.Width, Math.Ceiling(_text.WidthIncludingTrailingWhitespace)), Math.Ceiling(_text.Height));
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_text is not null)
        {
            _text.SetForegroundBrush(TextElement.GetForeground(this));
            drawingContext.DrawText(_text, default);
        }
    }

    private FormattedText Format(string text) => new(
        text,
        CultureInfo.CurrentUICulture,
        FlowDirection,
        new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this), TextElement.GetFontWeight(this), TextElement.GetFontStretch(this)),
        TextElement.GetFontSize(this),
        TextElement.GetForeground(this),
        VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
