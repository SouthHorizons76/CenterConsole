using System.Diagnostics;
using System.Windows;
using CenterConsole.Core.Models;
using CenterConsole.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CenterConsole.App.ViewModels;

public sealed partial class OverlayViewModel : ObservableObject
{
    private readonly IOverlayServerService _server;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;

    [ObservableProperty]
    private bool enabled;

    /// <summary>The folder actually used (saved override, else auto-detected), or null.</summary>
    [ObservableProperty]
    private string? effectiveKitFolder;

    [ObservableProperty]
    private string statusText = "Stopped";

    [ObservableProperty]
    private bool isRunning;

    public OverlayViewModel(IOverlayServerService server, AppSettings settings, Action saveSettings)
    {
        _server = server;
        _settings = settings;
        _saveSettings = saveSettings;
        enabled = settings.OverlayServerEnabled;

        // The service reports from worker threads; bindings must update on the UI thread.
        _server.StatusChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => SyncStatus());
        Apply();
    }

    public string FolderText => EffectiveKitFolder is null
        ? "obs-kit folder not found. Use Browse to select it."
        : EffectiveKitFolder;

    partial void OnEffectiveKitFolderChanged(string? value) => OnPropertyChanged(nameof(FolderText));

    partial void OnEnabledChanged(bool value)
    {
        _settings.OverlayServerEnabled = value;
        _saveSettings();
        Apply();
    }

    public void SetKitFolder(string? folder)
    {
        _settings.OverlayKitFolder = string.IsNullOrWhiteSpace(folder) ? null : folder;
        _saveSettings();
        Apply();
    }

    public void Restart() => Apply();

    public void OpenStudio()
    {
        // explorer.exe hands the URL to the shell, so the browser opens un-elevated even though
        // CenterConsole runs as administrator.
        Process.Start(new ProcessStartInfo("explorer.exe", OverlayServerService.StudioUrl) { UseShellExecute = false });
    }

    private void Apply()
    {
        string? saved = _settings.OverlayKitFolder;
        EffectiveKitFolder = OverlayServerService.IsKitFolder(saved)
            ? saved
            : OverlayServerService.TryDetectKitFolder();

        if (!Enabled)
            _server.Start(null);
        else if (EffectiveKitFolder is null)
        {
            _server.Start(null);
            StatusText = "Choose your obs-kit folder to start the server.";
            IsRunning = false;
            return;
        }
        else
            _server.Start(EffectiveKitFolder);

        SyncStatus();
    }

    private void SyncStatus()
    {
        if (Enabled && EffectiveKitFolder is null)
            return;
        StatusText = _server.StatusText;
        IsRunning = _server.State == OverlayServerState.Running;
    }
}
