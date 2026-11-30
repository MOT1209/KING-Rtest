namespace KINGRecorder.Presentation.Services;

/// <summary>Opens files with the user's default application and reveals them in File Explorer.</summary>
public interface IFileLauncher
{
    void Open(string path);

    void ShowInFolder(string path);

    void OpenFolder(string directory);
}
