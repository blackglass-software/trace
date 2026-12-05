using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Blackglass.Trace;

/// <summary>
/// A thin map of the whole log, drawn beside the scroll bar, with a mark wherever there is a
/// warning or an error. Clicking it jumps to that part of the log.
/// </summary>
internal sealed class SeverityStrip : FrameworkElement
{
    private byte[] _buckets = [];

    /// <summary>Raised with a position between 0 and 1 when the strip is clicked.</summary>
    public event Action<double>? Jump;

    public void Show(byte[] buckets)
    {
        if (!ReferenceEquals(buckets, _buckets))
        {
            _buckets = buckets;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        drawingContext.DrawRectangle((Brush)FindResource("Surface"), null, new Rect(0, 0, ActualWidth, ActualHeight));

        int count = _buckets.Length;
        if (count == 0 || ActualHeight <= 0)
        {
            return;
        }

        var warning = (Brush)FindResource("WarningIcon");
        var error = (Brush)FindResource("ErrorIcon");
        double height = ActualHeight / count;
        for (int i = 0; i < count; i++)
        {
            byte severity = _buckets[i];
            if (severity != 0)
            {
                // Never thinner than a pixel and a half, so a lone error in a huge log still shows.
                drawingContext.DrawRectangle(
                    severity >= 2 ? error : warning,
                    null,
                    new Rect(2, i * height, ActualWidth - 4, Math.Max(height, 1.5)));
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (ActualHeight > 0)
        {
            Jump?.Invoke(Math.Clamp(e.GetPosition(this).Y / ActualHeight, 0, 1));
        }
    }
}
