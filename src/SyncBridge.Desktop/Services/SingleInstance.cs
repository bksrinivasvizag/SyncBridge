using System.IO.Pipes;
using System.Text;

namespace SyncBridge.Desktop.Services;

/// <summary>
/// Keeps one running copy per signed-in user. A second launch asks the first one to show its window;
/// "SyncBridge --quit" (used by the installer and uninstaller) asks it to quit.
/// </summary>
internal static class SingleInstance
{
    // Windows: a name without "Global\" is per Windows session, i.e. per signed-in user.
    // macOS/Linux: plain names are per process session, and every app macOS launches gets its own,
    // so use a global name that includes the user name instead.
    private static readonly string MutexName = OperatingSystem.IsWindows()
        ? "SyncBridge.SingleInstance"
        : $"Global\\SyncBridge.SingleInstance.{Environment.UserName}";
    private static readonly string PipeName = "SyncBridge-" + Environment.UserName.Replace('\\', '-').Replace('/', '-');
    private static Mutex? _mutex;
    private static bool _owned;

    public static event Action? ShowRequested;
    public static event Action? QuitRequested;

    public static bool TryStart()
    {
        _mutex = new Mutex(true, MutexName, out _owned);
        if (!_owned)
        {
            Send("show");
            return false;
        }
        _ = Task.Run(ListenAsync);
        return true;
    }

    /// <summary>
    /// Asks a running copy installed in this same folder to quit, and waits until it has.
    /// Returns false if it was still running when the time ran out.
    /// </summary>
    public static bool QuitRunningCopy(TimeSpan timeout)
    {
        if (!IsRunning()) return true;
        Send("quit|" + AppContext.BaseDirectory);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsRunning()) return true;
            Thread.Sleep(250);
        }
        return !IsRunning();
    }

    private static bool IsRunning()
    {
        if (!Mutex.TryOpenExisting(MutexName, out var m)) return false;
        m.Dispose();
        return true;
    }

    private static void Send(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            var bytes = Encoding.UTF8.GetBytes(message + "\n");
            client.Write(bytes);
            client.Flush();
        }
        catch (Exception) { /* the other copy may be starting or closing */ }
    }

    private static async Task ListenAsync()
    {
        while (true)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync();
                using var reader = new StreamReader(server, Encoding.UTF8);
                var message = (await reader.ReadLineAsync())?.Trim() ?? "show";
                if (message.StartsWith("quit|", StringComparison.Ordinal))
                {
                    // Only quit when asked by a copy in our own folder (the installer for this install).
                    if (SameFolder(message[5..], AppContext.BaseDirectory)) QuitRequested?.Invoke();
                }
                else
                {
                    ShowRequested?.Invoke();
                }
            }
            catch (Exception)
            {
                await Task.Delay(1000);
            }
        }
    }

    private static bool SameFolder(string a, string b)
    {
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        try { return string.Equals(Norm(a), Norm(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal); }
        catch (Exception) { return false; }
    }

    public static void Release()
    {
        if (_owned) _mutex?.ReleaseMutex();
        _mutex?.Dispose();
    }
}
