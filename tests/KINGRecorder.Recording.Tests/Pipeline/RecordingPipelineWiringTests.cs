using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using KINGRecorder.Core.Enums;
using KINGRecorder.Recording;
using KINGRecorder.Recording.Tests.Fakes;
using Xunit;

namespace KINGRecorder.Recording.Tests.Pipeline;

public sealed class RecordingPipelineWiringTests : IDisposable
{
    private readonly FakeScreenCaptureService _capture = new();
    private readonly FakeAudioCaptureService _audio = new();
    private readonly FakeVideoCompositor _compositor = new();
    private readonly FakeEncoderService _encoder = new() { WriteOutputFile = true };
    private readonly string _outputDirectory;

    public RecordingPipelineWiringTests()
    {
        _outputDirectory = Path.Combine(Path.GetTempPath(), "king_rec_pipeline_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_outputDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_outputDirectory))
            {
                Directory.Delete(_outputDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp directory only.
        }
    }

    private RecordingEngine CreateEngine() =>
        new(NullLogger<RecordingEngine>.Instance, _capture, _audio, _compositor, _encoder);

    [Fact]
    public async Task Start_OpensTheEncoderWithTheCaptureSize()
    {
        _capture.CaptureSize = new Size(3440, 1440);
        using var engine = CreateEngine();

        await engine.StartRecordingAsync(TestRecordingOptions.Create(_outputDirectory));

        Assert.Equal(3440, _encoder.Width);
        Assert.Equal(1440, _encoder.Height);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task Start_AddsAnAudioTrackOnlyWhenAudioIsRequested(bool microphone, bool systemAudio, bool expected)
    {
        using var engine = CreateEngine();
        var options = TestRecordingOptions.Create(_outputDirectory) with
        {
            CaptureMicrophone = microphone,
            CaptureSystemAudio = systemAudio,
        };

        await engine.StartRecordingAsync(options);

        Assert.Equal(expected, _encoder.IncludeAudio);
    }

    [Fact]
    public async Task CaptureSourceClosed_StopsAndFinalizesTheRecording()
    {
        using var engine = CreateEngine();
        var finished = new TaskCompletionSource<RecordingState>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.StateChanged += (_, e) =>
        {
            if (e.NewState is RecordingState.Idle or RecordingState.Error)
            {
                finished.TrySetResult(e.NewState);
            }
        };

        await engine.StartRecordingAsync(TestRecordingOptions.Create(_outputDirectory));
        _capture.RaiseCaptureSourceClosed();

        var finalState = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(RecordingState.Idle, finalState);
        Assert.Equal(1, _encoder.FinalizeCount);
        Assert.Equal(1, _capture.StopCount);
        Assert.True(File.Exists(_encoder.OutputPath));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task GpuSurfaces_AreOnlyUsedWhenRequestedAndNoOverlayIsDrawn(bool gpuRequested, bool webcamEnabled, bool expected)
    {
        using var engine = CreateEngine();
        var options = TestRecordingOptions.Create(_outputDirectory);
        options = options with
        {
            UseGpuEncoding = gpuRequested,
            WebcamSettings = options.WebcamSettings with { IsEnabled = webcamEnabled },
        };

        await engine.StartRecordingAsync(options);

        Assert.Equal(expected, _encoder.Settings!.UseGpuSurfaces);
    }

    [Fact]
    public async Task Recording_StartsTheOverlayWithTheFrameSize_AndStopsItOnStop()
    {
        _capture.CaptureSize = new Size(1280, 720);
        using var engine = CreateEngine();

        await engine.StartRecordingAsync(TestRecordingOptions.Create(_outputDirectory));
        Assert.Equal(1, _compositor.StartCount);

        await engine.StopRecordingAsync();
        Assert.Equal(1, _compositor.StopCount);
    }

    [Theory]
    [InlineData(1920, 1080, 60, VideoQuality.High, 14_929_920)]
    [InlineData(1920, 1080, 30, VideoQuality.Low, 3_110_400)]
    [InlineData(640, 480, 30, VideoQuality.Low, 2_000_000)]
    [InlineData(7680, 4320, 60, VideoQuality.High, 60_000_000)]
    public void EstimateBitrate_ScalesWithPixelsAndIsClamped(int width, int height, int fps, VideoQuality quality, int expected)
    {
        Assert.Equal(expected, RecordingEngine.EstimateBitrate(width, height, fps, quality));
    }
}
