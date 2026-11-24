using System;
using System.IO;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

/// <summary>
/// Crash-safe file writes: write to a temp file in the same directory,
/// then atomically replace the target. Prevents truncated JSON when the
/// app exits mid-save or two saves race.
/// </summary>
internal static class AtomicFileHelper
{
    public static async Task WriteAllTextAtomicAsync(string path, string contents)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, contents).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }
}
