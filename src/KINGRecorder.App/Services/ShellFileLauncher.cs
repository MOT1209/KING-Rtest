using System.Diagnostics;
using System.IO;
using KINGRecorder.Presentation.Services;

namespace KINGRecorder.App.Services;

/// <summary>Opens files with their default application and selects them in File Explorer.</summary>
public sealed class ShellFileLauncher : IFileLauncher
{
    public void Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The file no longer exists.", path);
        }

        using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public void OpenFolder(string directory)
    {
        Directory.CreateDirectory(directory);
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
    }

    public void ShowInFolder(string path)
    {
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }
}
