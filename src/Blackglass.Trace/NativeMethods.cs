using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Blackglass.Trace;

internal static class NativeMethods
{
    /// <summary>
    /// Brings a window in front of whatever the user launched us from. Windows only lets the
    /// foreground application hand the foreground on, which the second launch has just done.
    /// </summary>
    public static void BringToFront(Window window)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (!SetForegroundWindow(handle))
        {
            // Refused, so at least put the window on top where it can be seen.
            bool topmost = window.Topmost;
            window.Topmost = true;
            window.Topmost = topmost;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
