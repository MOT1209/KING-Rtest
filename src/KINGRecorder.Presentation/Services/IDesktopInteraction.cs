using System.Threading.Tasks;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Presentation.Services;

/// <summary>Lets the user drag a rectangle on a frozen image of a display.</summary>
public interface IAreaSelector
{
    /// <summary>Returns the selected area in DIPs of <paramref name="display"/> (primary when null), or null when cancelled.</summary>
    Task<CaptureRegion?> SelectAsync(DisplayInfo? display);
}

/// <summary>The system folder picker.</summary>
public interface IFolderPicker
{
    /// <summary>Returns the chosen folder, or null when cancelled.</summary>
    Task<string?> PickFolderAsync();
}
