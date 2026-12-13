namespace CenterConsole.Core.Models;

/// <summary>Persisted user configuration, round-tripped to %AppData%\CenterConsole\settings.json.</summary>
public sealed class AppSettings
{
    public string? SelectedMicrophoneDeviceId { get; set; }
    public HotkeyBinding MicMuteHotkey { get; set; } = new()
    {
        Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
        VirtualKey = 0x4D, // 'M'
    };
    public bool MuteMicrophoneOnStartup { get; set; }

    public List<string> SelectedCameraDeviceInstanceIds { get; set; } = new();
    public bool CameraBlockAutoApplyOnStartup { get; set; } = true;

    public string? SelectedTargetAppProcessName { get; set; }
    public HotkeyBinding AppVolumeUpHotkey { get; set; } = new()
    {
        Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
        VirtualKey = 0x26, // VK_UP
    };
    public HotkeyBinding AppVolumeDownHotkey { get; set; } = new()
    {
        Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
        VirtualKey = 0x28, // VK_DOWN
    };
    public int AppVolumeStepPercent { get; set; } = 5;

    public bool RunAtStartup { get; set; }

    public bool TarkovMatchNotificationsEnabled { get; set; } = true;
    /// <summary>Tarkov's Logs folder; null means auto-detect from the launcher's install location.</summary>
    public string? TarkovLogsFolder { get; set; }
    public bool TarkovMatchPlaySound { get; set; } = true;

    /// <summary>Master switch for the footstep/gunfire audio processing (Equalizer APO plugin).</summary>
    public bool TarkovAudioEnabled { get; set; } = true;
    public int TarkovAudioBoostDb { get; set; } = 10;
    /// <summary>Loud sounds above -N dBFS get compressed; higher N = gunfire squashed harder.</summary>
    public int TarkovAudioLoudThresholdDb { get; set; } = 18;
    public int TarkovAudioPresenceDb { get; set; } = 3;
    public HotkeyBinding TarkovAudioHotkey { get; set; } = new()
    {
        Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
        VirtualKey = 0x46, // 'F' (footsteps)
    };

    /// <summary>Runs the obs-kit overlay server (node server.cjs) in the background.</summary>
    public bool OverlayServerEnabled { get; set; } = true;
    /// <summary>The obs-kit folder; null means auto-detect.</summary>
    public string? OverlayKitFolder { get; set; }
}
