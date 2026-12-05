using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Blackglass.Trace;

/// <summary>
/// Keeps one window per signed-in user. A second launch, for example from double-clicking a log
/// file, hands its file to the window that is already open and exits, so the file opens there
/// as a new tab instead of in another window.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    /// <summary>
    /// Returns the instance if this is the first copy running. Otherwise passes
    /// <paramref name="paths"/> to the first copy and returns null.
    /// </summary>
    public static SingleInstance? Claim(IReadOnlyList<string> paths, out bool handedOver)
    {
        handedOver = false;
        string id;
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            id = $"{identity.User?.Value}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        }
        catch (System.Security.SecurityException)
        {
            id = Environment.UserName;
        }

        string pipeName = $"BlackglassTrace.{id}";
        var mutex = new Mutex(initiallyOwned: true, $"Local\\BlackglassTrace.{id}", out bool first);
        if (first)
        {
            return new SingleInstance(mutex, pipeName);
        }

        mutex.Dispose();
        try
        {
            _ = AllowSetForegroundWindow(-1);
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(3000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            foreach (string path in paths)
            {
                // A relative path means something different to the window that is already open.
                writer.WriteLine(FullPath(path));
            }

            writer.Flush();
            handedOver = true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // The first copy is not answering. Better to open a second window than nothing.
        }

        return null;
    }

    private static string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return path;
        }
    }

    /// <summary>Starts listening for files handed over by later launches.</summary>
    public void Listen(Action<string[]> onFiles)
    {
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        _pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string text = await reader.ReadToEndAsync(_stop.Token).ConfigureAwait(false);
                    onFiles(text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    // A caller went away mid-message. Carry on listening.
                }
            }
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
        _stop.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
