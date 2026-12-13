using System.Diagnostics;
using CenterConsole.Core.Interop;

namespace CenterConsole.Core.Services;

public enum OverlayServerState { Stopped, Starting, Running, Waiting, Failed }

public interface IOverlayServerService : IDisposable
{
    OverlayServerState State { get; }
    string StatusText { get; }

    /// <summary>Raised on a worker thread whenever State or StatusText changes.</summary>
    event EventHandler? StatusChanged;

    /// <summary>Runs server.cjs from <paramref name="kitFolder"/>, or stops it when null.</summary>
    void Start(string? kitFolder);
    void Restart();
}

/// <summary>
/// Hosts the obs-kit overlay server (node server.cjs) as a hidden child process, replacing the
/// console window start.cmd keeps open. The child is restarted if it crashes and is tied to a
/// kill-on-close job, so it always exits with CenterConsole.
/// </summary>
public sealed class OverlayServerService : IOverlayServerService
{
    public const string StudioUrl = "http://127.0.0.1:17876";
    public const string ServerScript = "server.cjs";

    private static readonly TimeSpan StableUptime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PortBusyRetry = TimeSpan.FromSeconds(5);
    private const int MaxQuickFailures = 5;

    private readonly object _gate = new();
    private readonly KillOnCloseJob _job = new();
    private readonly string? _nodePath;
    private Process? _process;
    private Timer? _retryTimer;
    private string? _folder;
    private int _generation;
    private int _startToken;
    private int _quickFailures;
    private DateTime _startedUtc;
    private bool _portBusy;
    private string _lastOutput = string.Empty;
    private bool _disposed;

    public OverlayServerService() : this(FindNode())
    {
    }

    public OverlayServerService(string? nodePath)
    {
        _nodePath = nodePath;
    }

    public OverlayServerState State { get; private set; } = OverlayServerState.Stopped;
    public string StatusText { get; private set; } = "Stopped";
    public event EventHandler? StatusChanged;

    // Lock rule: never call into a Process (Kill, WaitForExit, Dispose) while holding _gate. .NET raises
    // Exited while holding the Process's own lock, and OnExited takes _gate, so that order deadlocks.
    public void Start(string? kitFolder)
    {
        Process? old;
        int token;
        lock (_gate)
        {
            if (_disposed)
                return;
            _folder = kitFolder;
            _quickFailures = 0;
            token = ++_startToken;
            old = Detach();
        }

        Kill(old); // the port must be free before the replacement starts

        lock (_gate)
        {
            if (_disposed || token != _startToken)
                return; // a newer Start/Dispose already took over
            if (kitFolder is null)
                SetStatus(OverlayServerState.Stopped, "Stopped");
            else
                Launch();
        }
    }

    public void Restart() => Start(_folder);

    /// <summary>Looks for obs-kit in the usual places; null when it isn't found.</summary>
    public static string? TryDetectKitFolder()
    {
        string[] candidates =
        {
            @"C:\Projects\obs-kit",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "obs-kit"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "obs-kit"),
        };
        return candidates.FirstOrDefault(IsKitFolder);
    }

    public static bool IsKitFolder(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, ServerScript));

    /// <summary>node.exe from PATH, else the default installer location.</summary>
    public static string? FindNode()
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (path is not null)
        {
            foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim('"'), "node.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                    // Malformed PATH entry.
                }
            }
        }

        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        return File.Exists(fallback) ? fallback : null;
    }

    // Callers hold _gate.
    private void Launch()
    {
        _retryTimer?.Dispose();
        _retryTimer = null;

        if (_disposed || _folder is null)
            return;

        if (!IsKitFolder(_folder))
        {
            SetStatus(OverlayServerState.Failed, $"{ServerScript} not found in {_folder}.");
            return;
        }

        if (_nodePath is null)
        {
            SetStatus(OverlayServerState.Failed, "Node.js not found. Install it from nodejs.org, then click Restart.");
            return;
        }

        var startInfo = new ProcessStartInfo(_nodePath)
        {
            WorkingDirectory = _folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(ServerScript);
        startInfo.ArgumentList.Add("--quiet"); // don't open the studio in a browser on every start

        int generation = ++_generation;
        _portBusy = false;
        _lastOutput = string.Empty;

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => OnOutput(generation, e.Data, isError: false);
        process.ErrorDataReceived += (_, e) => OnOutput(generation, e.Data, isError: true);
        process.Exited += (_, _) => OnExited(generation);

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            process.Dispose();
            SetStatus(OverlayServerState.Failed, "Could not start node: " + ex.Message);
            return;
        }

        _job.Assign(process.Handle);
        try
        {
            // CenterConsole's tray icon puts it in Efficiency Mode (Idle priority class), which children
            // inherit. The server should keep up while a game saturates the CPU.
            process.PriorityClass = ProcessPriorityClass.Normal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Exited already; OnExited handles it.
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _process = process;
        _startedUtc = DateTime.UtcNow;
        SetStatus(OverlayServerState.Starting, "Starting...");
    }

    private void OnOutput(int generation, string? line, bool isError)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        lock (_gate)
        {
            if (generation != _generation)
                return;

            if (line.Contains("EADDRINUSE", StringComparison.Ordinal))
                _portBusy = true;

            if (isError)
            {
                // Keep the most informative stderr line ("Error: ..."), not the stack frames after it.
                if (!line.TrimStart().StartsWith("at ", StringComparison.Ordinal))
                    _lastOutput = line.Trim();
            }
            else if (State == OverlayServerState.Starting)
            {
                // server.cjs prints its banner once it's listening.
                SetStatus(OverlayServerState.Running, $"Running at {StudioUrl}");
            }
        }
    }

    private void OnExited(int generation)
    {
        Process? exited;
        lock (_gate)
        {
            if (generation != _generation || _disposed)
                return;
            exited = _process;
            _process = null;
        }

        int exitCode = SafeExitCode(exited);
        exited?.Dispose();

        lock (_gate)
        {
            if (generation != _generation || _disposed)
                return;

            if (_portBusy)
            {
                // Most likely start.cmd is still open. Keep trying, so closing it hands the port over.
                SetStatus(OverlayServerState.Waiting,
                    "Port 17876 is in use, probably by a start.cmd window. CenterConsole takes over once it's closed.");
                ScheduleRetry(PortBusyRetry);
                return;
            }

            _quickFailures = DateTime.UtcNow - _startedUtc > StableUptime ? 1 : _quickFailures + 1;
            string reason = _lastOutput.Length > 0 ? _lastOutput : $"exit code {exitCode}";

            if (_quickFailures >= MaxQuickFailures)
            {
                SetStatus(OverlayServerState.Failed, $"Server keeps stopping ({reason}). Fix it, then click Restart.");
                return;
            }

            var delay = TimeSpan.FromSeconds(Math.Min(30, 2 << (_quickFailures - 1)));
            SetStatus(OverlayServerState.Starting, $"Server stopped ({reason}). Restarting in {delay.TotalSeconds:0} s...");
            ScheduleRetry(delay);
        }
    }

    private void ScheduleRetry(TimeSpan delay)
    {
        int generation = _generation;
        _retryTimer?.Dispose();
        _retryTimer = new Timer(_ =>
        {
            lock (_gate)
            {
                if (generation == _generation)
                    Launch();
            }
        }, null, delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Under _gate: invalidates callbacks for the current process and hands it to the caller.</summary>
    private Process? Detach()
    {
        _generation++; // stale Exited/output/timer callbacks see a newer generation and do nothing
        _retryTimer?.Dispose();
        _retryTimer = null;
        var process = _process;
        _process = null;
        return process;
    }

    /// <summary>Outside _gate only.</summary>
    private static void Kill(Process? process)
    {
        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Exiting at the same moment.
        }

        process.Dispose();
    }

    private static int SafeExitCode(Process? process)
    {
        try
        {
            return process?.ExitCode ?? -1;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private void SetStatus(OverlayServerState state, string text)
    {
        State = state;
        StatusText = text;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Process? old;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            old = Detach();
        }
        Kill(old);
        _job.Dispose();
    }
}
