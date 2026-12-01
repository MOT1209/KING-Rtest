namespace KINGRecorder.Presentation.Services;

/// <summary>Produces small preview images for library items.</summary>
public interface IThumbnailService
{
    /// <summary>Returns the path of a cached thumbnail image for <paramref name="filePath"/>, or null when none can be made.</summary>
    System.Threading.Tasks.Task<string?> GetThumbnailPathAsync(string filePath);
}

/// <summary>Opens files with the user's default application and reveals them in File Explorer.</summary>
public interface IFileLauncher
{
    void Open(string path);

    void ShowInFolder(string path);

    void OpenFolder(string directory);
}
