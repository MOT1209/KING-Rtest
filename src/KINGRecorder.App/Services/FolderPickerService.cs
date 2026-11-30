using System;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using KINGRecorder.Presentation.Services;

namespace KINGRecorder.App.Services;

/// <summary>The system folder picker, owned by the main window (required for unpackaged apps).</summary>
public sealed class FolderPickerService : IFolderPicker
{
    private readonly WindowHost _host;

    public FolderPickerService(WindowHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _host.MainHandle);

        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }
}
