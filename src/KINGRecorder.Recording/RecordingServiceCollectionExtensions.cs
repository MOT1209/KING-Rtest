using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Recording.Stubs;

namespace KINGRecorder.Recording;

/// <summary>
/// Composition-root helper for the recording layer. Kept free of WinUI types so it can be exercised by tests.
/// </summary>
public static class RecordingServiceCollectionExtensions
{
    /// <summary>
    /// Registers the recording engine together with the explicit "unavailable" pipeline implementations.
    /// Those stubs throw <see cref="NotSupportedException"/> on use; they never fabricate recordings.
    /// </summary>
    public static IServiceCollection AddKingRecorderRecording(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The capture layer registers the real camera; the fallback only applies when it is absent.
        services.TryAddSingleton<IWebcamService, UnavailableWebcamService>();
        services.TryAddSingleton<IMouseClickSource, NoMouseClickSource>();
        services.TryAddSingleton<IWindowBoundsProvider, NoWindowBoundsProvider>();
        services.TryAddSingleton<IVideoCompositor, OverlayCompositor>();
        services.TryAddSingleton<MediaFoundationEncoderService>();
        services.TryAddSingleton<IEncoderService>(static provider => provider.GetRequiredService<MediaFoundationEncoderService>());
        services.TryAddSingleton<IMediaEditor, Editing.MediaFoundationEditor>();
        services.TryAddSingleton<RecordingEngine>();
        services.TryAddSingleton<IRecordingEngine>(static provider => provider.GetRequiredService<RecordingEngine>());

        return services;
    }
}
