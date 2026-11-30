using System;
using System.Drawing;
using KINGRecorder.Capture.ScreenCapture;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Models;
using Xunit;

namespace KINGRecorder.Capture.Tests.ScreenCapture;

public class FrameRegionTests
{
    [Fact]
    public void ComputeSourceRegion_WithoutCrop_IsTheContentArea()
    {
        var region = Direct3D11CaptureEngine.ComputeSourceRegion(1280, 720, 1920, 1080, crop: null);

        Assert.Equal(new Rectangle(0, 0, 1280, 720), region);
    }

    [Fact]
    public void ComputeSourceRegion_ContentLargerThanPoolTexture_IsClampedToTheTexture()
    {
        // A window that grew: the frame still comes from the old, smaller pool texture.
        var region = Direct3D11CaptureEngine.ComputeSourceRegion(2000, 1200, 1920, 1080, crop: null);

        Assert.Equal(new Rectangle(0, 0, 1920, 1080), region);
    }

    [Fact]
    public void ComputeSourceRegion_WithCrop_IsTheCropInsideTheContent()
    {
        var region = Direct3D11CaptureEngine.ComputeSourceRegion(1920, 1080, 1920, 1080, new Rectangle(100, 50, 800, 600));

        Assert.Equal(new Rectangle(100, 50, 800, 600), region);
    }

    [Fact]
    public void ComputeSourceRegion_CropOutsideContent_IsEmpty()
    {
        var region = Direct3D11CaptureEngine.ComputeSourceRegion(640, 480, 1920, 1080, new Rectangle(800, 600, 100, 100));

        Assert.True(region.IsEmpty);
    }

    [Fact]
    public void ResolveCropRegion_FullScreen_HasNoCrop()
    {
        Assert.Null(Direct3D11CaptureEngine.ResolveCropRegion(CreateOptions(CaptureMode.FullScreen, null), 1920, 1080));
    }

    [Fact]
    public void ResolveCropRegion_CustomArea_TranslatesDipsAndClampsToTheDisplay()
    {
        var options = CreateOptions(CaptureMode.CustomArea, new CaptureRegion(1000, 500, 800, 400, 1.5));

        var crop = Direct3D11CaptureEngine.ResolveCropRegion(options, 2560, 1440);

        // 1000*1.5 = 1500, 800*1.5 = 1200 -> clamped at the 2560 px edge.
        Assert.Equal(new Rectangle(1500, 750, 1060, 600), crop);
    }

    [Fact]
    public void ResolveCropRegion_CustomAreaWithoutRegion_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            Direct3D11CaptureEngine.ResolveCropRegion(CreateOptions(CaptureMode.CustomArea, null), 1920, 1080));
    }

    [Fact]
    public void ResolveCropRegion_CustomAreaOffTheDisplay_Throws()
    {
        var options = CreateOptions(CaptureMode.CustomArea, new CaptureRegion(5000, 5000, 100, 100, 1.0));

        Assert.Throws<ArgumentException>(() => Direct3D11CaptureEngine.ResolveCropRegion(options, 1920, 1080));
    }

    private static RecordingOptions CreateOptions(CaptureMode mode, CaptureRegion? region) => new(
        Mode: mode,
        TargetDisplay: null,
        TargetWindow: null,
        CustomRegion: region,
        WebcamSettings: new WebcamOverlaySettings(false, WebcamShape.Circle, CornerPlacement.BottomRight, null, 20, 2, "#D4AF37"),
        CaptureMicrophone: false,
        MicrophoneDeviceId: null,
        MicrophoneVolume: 0.8f,
        CaptureSystemAudio: false,
        SystemAudioVolume: 0.8f,
        Resolution: VideoResolutionPreset.Original,
        FrameRate: VideoFrameRate.Fps30,
        Quality: VideoQuality.High,
        Acceleration: HardwareAccelerationMode.Auto,
        OutputDirectory: "C:\\recordings");
}
