using System.Drawing;
using KINGRecorder.Core.Enums;

namespace KINGRecorder.Core.Models;

public record CaptureRegion(int X, int Y, int Width, int Height, double DpiScale);

public record DisplayInfo(
    string DeviceId,
    string DisplayName,
    int Width,
    int Height,
    int RefreshRateHz,
    double DpiScale,
    bool IsPrimary,
    Rectangle Bounds
);

public record WindowInfo(
    IntPtr Handle,
    string Title,
    string ProcessName,
    Rectangle Bounds,
    bool IsMinimized
);

public record AudioDeviceInfo(
    string Id,
    string Name,
    bool IsDefault,
    bool IsInput
);

public record WebcamOverlaySettings(
    bool IsEnabled,
    WebcamShape Shape,
    CornerPlacement Corner,
    Point? CustomPosition,
    int SizePercent,
    int BorderWidth,
    string BorderColor
)
{
    /// <summary>The camera to use; <c>null</c> selects the first available camera.</summary>
    public string? DeviceId { get; init; }
}

/// <summary>A mouse click in physical screen pixels, stamped with <see cref="Timing.SystemClock"/> time.</summary>
public readonly record struct MouseClick(Point ScreenPosition, TimeSpan Time, bool IsRightButton);

/// <summary>A video capture device.</summary>
public record CameraInfo(string Id, string Name);

public record RecordingOptions(
    CaptureMode Mode,
    DisplayInfo? TargetDisplay,
    WindowInfo? TargetWindow,
    CaptureRegion? CustomRegion,
    WebcamOverlaySettings WebcamSettings,
    bool CaptureMicrophone,
    string? MicrophoneDeviceId,
    float MicrophoneVolume,
    bool CaptureSystemAudio,
    float SystemAudioVolume,
    VideoResolutionPreset Resolution,
    VideoFrameRate FrameRate,
    VideoQuality Quality,
    HardwareAccelerationMode Acceleration,
    string OutputDirectory
)
{
    /// <summary>Whether the mouse cursor is drawn into the recording and screenshots.</summary>
    public bool CaptureCursor { get; init; } = true;

    /// <summary>Seconds counted down before a recording starts (0 starts immediately).</summary>
    public int CountdownSeconds { get; init; } = 3;

    /// <summary>
    /// Experimental zero-copy GPU encoding (frames stay on the GPU). Ignored while the webcam overlay is on.
    /// </summary>
    public bool UseGpuEncoding { get; init; }

    /// <summary>Keeps the KING RECORDER windows out of recordings and screenshots.</summary>
    public bool HideAppFromCapture { get; init; } = true;

    /// <summary>Draws a fading ring at each mouse click in the recording.</summary>
    public bool HighlightClicks { get; init; }

    /// <summary>Global hotkey that starts or stops a recording.</summary>
    public string HotkeyRecord { get; init; } = "Ctrl+Shift+R";

    /// <summary>Global hotkey that pauses or resumes a recording.</summary>
    public string HotkeyPause { get; init; } = "Ctrl+Shift+P";

    /// <summary>Global hotkey that takes a screenshot.</summary>
    public string HotkeyScreenshot { get; init; } = "Ctrl+Shift+S";

    /// <summary>User-interface language code ("en" or "ar").</summary>
    public string Language { get; init; } = "en";
}

public record RecordingItem(
    Guid Id,
    string Title,
    string Filename,
    string FilePath,
    TimeSpan Duration,
    long FileSizeBytes,
    DateTime CreatedAtUtc,
    string Resolution,
    int Fps,
    bool IsScreenshot
);
