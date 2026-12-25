using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

/// <summary>
/// Crash-safe file writes and corrupt-file backup helpers.
/// Writes to a temp file in the same directory, then atomically replaces the target
/// to prevent truncated JSON when the app exits mid-save or two saves race.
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

    public static void WriteAllTextAtomic(string path, string contents)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, contents);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public static void BackupCorruptFile(string path, ILogger? logger = null)
    {
        try
        {
            if (!File.Exists(path)) return;
            string backupPath = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Move(path, backupPath);
            logger?.LogWarning("Backed up unreadable file to {BackupPath}", backupPath);
        }
        catch (Exception backupEx)
        {
            logger?.LogWarning(backupEx, "Failed to back up corrupt file at {Path}", path);
        }
    }
}
