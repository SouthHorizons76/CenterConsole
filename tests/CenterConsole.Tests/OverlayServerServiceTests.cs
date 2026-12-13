using System.Diagnostics;
using CenterConsole.Core.Services;

namespace CenterConsole.Tests;

/// <summary>Runs real node.exe against stand-in server.cjs scripts. Passes trivially without Node.</summary>
public sealed class OverlayServerServiceTests : IDisposable
{
    private readonly string _kit = Path.Combine(Path.GetTempPath(), "CenterConsoleOverlay_" + Guid.NewGuid());
    private readonly string? _node = OverlayServerService.FindNode();
    private readonly OverlayServerService _service;

    public OverlayServerServiceTests()
    {
        Directory.CreateDirectory(_kit);
        _service = new OverlayServerService(_node);
    }

    public void Dispose()
    {
        _service.Dispose();
        for (int i = 0; i < 20; i++)
        {
            try { Directory.Delete(_kit, recursive: true); return; }
            catch (IOException) { Thread.Sleep(100); }
        }
    }

    private void WriteServer(string js) => File.WriteAllText(Path.Combine(_kit, OverlayServerService.ServerScript), js);

    private static bool WaitFor(Func<bool> condition, int timeoutMs = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(50);
        }
        return condition();
    }

    [Fact]
    public void MissingScript_Fails()
    {
        _service.Start(_kit);
        Assert.Equal(OverlayServerState.Failed, _service.State);
    }

    [Fact]
    public void Null_Stops()
    {
        _service.Start(null);
        Assert.Equal(OverlayServerState.Stopped, _service.State);
    }

    [Fact]
    public void NodeIsFound()
    {
        Assert.NotNull(_node); // the other tests silently pass without it
    }

    [Fact]
    public void Banner_MarksRunning_AndStopKillsProcess()
    {
        if (_node is null) return;
        string pidFile = Path.Combine(_kit, "pid.txt");
        WriteServer("require('fs').writeFileSync('pid.txt', String(process.pid)); console.log('listening'); setInterval(() => {}, 1000)");

        _service.Start(_kit);
        Assert.True(WaitFor(() => _service.State == OverlayServerState.Running), _service.StatusText);
        int pid = int.Parse(File.ReadAllText(pidFile));
        Assert.True(IsAlive(pid));

        _service.Start(null);
        Assert.Equal(OverlayServerState.Stopped, _service.State);
        Assert.True(WaitFor(() => !IsAlive(pid), 3000), "node child still running after Stop");
    }

    [Fact]
    public void PortInUse_Waits()
    {
        if (_node is null) return;
        WriteServer("console.error('Error: listen EADDRINUSE: address already in use 127.0.0.1:17876'); process.exit(1)");

        _service.Start(_kit);
        Assert.True(WaitFor(() => _service.State == OverlayServerState.Waiting), _service.StatusText);
    }

    [Fact]
    public void Crash_SchedulesRestart_WithReason()
    {
        if (_node is null) return;
        WriteServer("console.error('Error: boom'); process.exit(3)");

        _service.Start(_kit);
        Assert.True(WaitFor(() => _service.StatusText.Contains("Restarting")), _service.StatusText);
        Assert.Contains("boom", _service.StatusText);
    }

    private static bool IsAlive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; }
        catch (ArgumentException) { return false; }
    }
}
