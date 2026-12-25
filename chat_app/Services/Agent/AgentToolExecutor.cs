using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LlamaChatApp.Services.Agent;

/// <summary>
/// Executes local coding tools strictly inside a user-selected workspace folder.
/// All paths are canonicalized and checked against the workspace root to prevent
/// directory traversal, and mutating tools require explicit confirmation unless auto-approved.
/// </summary>
public sealed class AgentToolExecutor : IAgentToolExecutor
{
    private const int MaxListedFiles = 150;
    private const int MaxReadChars = 12_000;
    private const int MaxSearchMatches = 60;
    private const long MaxSearchFileBytes = 512 * 1024;

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules", ".dart_tool", "dist", "build"
    };

    public async Task<AgentToolResult> ExecuteAsync(
        AgentToolCall call,
        string workspaceRoot,
        bool autoApproveEdits,
        Func<string, string, bool>? confirmAction = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return new AgentToolResult(call.ToolName, false, "No valid workspace folder is selected.");
        }

        string normalizedRoot = Path.GetFullPath(workspaceRoot);
        if (!normalizedRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            normalizedRoot += Path.DirectorySeparatorChar;
        }

        try
        {
            return call.ToolName.ToLowerInvariant() switch
            {
                "inspect_folder" => await Task.Run(() => InspectFolder(normalizedRoot, call, cancellationToken), cancellationToken).ConfigureAwait(false),
                "list_files" => await Task.Run(() => ListFiles(normalizedRoot, call, cancellationToken), cancellationToken).ConfigureAwait(false),
                "file_info" => await Task.Run(() => GetFileInfo(normalizedRoot, call), cancellationToken).ConfigureAwait(false),
                "read_file" => await ReadFileAsync(normalizedRoot, call, cancellationToken).ConfigureAwait(false),
                "read_files" => await ReadFilesAsync(normalizedRoot, call, cancellationToken).ConfigureAwait(false),
                "search_text" => await Task.Run(() => SearchText(normalizedRoot, call, cancellationToken), cancellationToken).ConfigureAwait(false),
                "write_file" => await WriteFileAsync(normalizedRoot, call, autoApproveEdits, confirmAction).ConfigureAwait(false),
                "edit_file" => await EditFileAsync(normalizedRoot, call, autoApproveEdits, confirmAction).ConfigureAwait(false),
                "edit_files" => await EditFilesAsync(normalizedRoot, call, autoApproveEdits, confirmAction).ConfigureAwait(false),
                "create_directory" => await Task.Run(() => CreateDirectory(normalizedRoot, call, autoApproveEdits, confirmAction), cancellationToken).ConfigureAwait(false),
                "move_file" => await Task.Run(() => MoveFile(normalizedRoot, call, autoApproveEdits, confirmAction), cancellationToken).ConfigureAwait(false),
                "delete_file" => await Task.Run(() => DeleteFile(normalizedRoot, call, autoApproveEdits, confirmAction), cancellationToken).ConfigureAwait(false),
                _ => new AgentToolResult(call.ToolName, false, $"Unknown tool '{call.ToolName}'. Allowed: inspect_folder, list_files, file_info, read_file, read_files, search_text, write_file, edit_file, edit_files, create_directory, move_file, delete_file.")
            };
        }
        catch (UnauthorizedAccessException ex)
        {
            return new AgentToolResult(call.ToolName, false, $"Access denied: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AgentToolResult(call.ToolName, false, ex.Message);
        }
    }

    private static string ResolveSafePath(string normalizedRoot, string? relativeOrPath)
    {
        string target = string.IsNullOrWhiteSpace(relativeOrPath) ? "." : relativeOrPath.Trim();
        string combined = Path.IsPathRooted(target)
            ? Path.GetFullPath(target)
            : Path.GetFullPath(Path.Combine(normalizedRoot, target));

        string rootWithoutSep = normalizedRoot.TrimEnd(Path.DirectorySeparatorChar);
        bool isRootItself = string.Equals(combined, rootWithoutSep, StringComparison.OrdinalIgnoreCase);
        bool isInside = combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);

        if (!isRootItself && !isInside)
        {
            throw new UnauthorizedAccessException($"Path '{relativeOrPath}' escapes the workspace root.");
        }
        return combined;
    }

    private static IEnumerable<string> EnumerateWorkspaceFiles(string rootDir, string searchDir, string pattern)
    {
        var pending = new Stack<string>();
        pending.Push(searchDir);

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var dir in subDirs)
            {
                string dirName = Path.GetFileName(dir);
                if (!IgnoredDirectories.Contains(dirName))
                {
                    pending.Push(dir);
                }
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current, pattern);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }
        }
    }

    private static AgentToolResult InspectFolder(string normalizedRoot, AgentToolCall call, CancellationToken ct)
    {
        string targetDir = ResolveSafePath(normalizedRoot, call.GetString("path"));
        if (!Directory.Exists(targetDir))
        {
            return new AgentToolResult(call.ToolName, false, $"Directory not found: {call.GetString("path") ?? "."}");
        }

        int maxDepth = Math.Clamp(call.GetInt("max_depth") ?? 3, 1, 6);
        int fileCount = 0;
        int dirCount = 0;
        bool truncated = false;
        var extCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var tree = new StringBuilder();
        string rootLabel = Path.GetRelativePath(normalizedRoot, targetDir).Replace('\\', '/');
        tree.AppendLine($"{(rootLabel == "." ? Path.GetFileName(normalizedRoot.TrimEnd(Path.DirectorySeparatorChar)) : rootLabel)}/");

        void Walk(string dir, string indent, int depth)
        {
            if (truncated) return;
            ct.ThrowIfCancellationRequested();

            List<string> dirs;
            List<string> files;
            try
            {
                dirs = Directory.EnumerateDirectories(dir)
                    .Where(d => !IgnoredDirectories.Contains(Path.GetFileName(d)))
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                files = Directory.EnumerateFiles(dir)
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                return;
            }

            foreach (var d in dirs)
            {
                if (tree.Length > MaxReadChars) { truncated = true; return; }
                dirCount++;
                tree.AppendLine($"{indent}📁 {Path.GetFileName(d)}/");
                if (depth < maxDepth)
                {
                    Walk(d, indent + "  ", depth + 1);
                }
            }

            foreach (var f in files)
            {
                if (tree.Length > MaxReadChars || fileCount >= MaxListedFiles) { truncated = true; return; }
                fileCount++;
                string ext = Path.GetExtension(f);
                if (string.IsNullOrEmpty(ext)) ext = "(no ext)";
                extCounts[ext] = extCounts.TryGetValue(ext, out int c) ? c + 1 : 1;
                long size = 0;
                try { size = new FileInfo(f).Length; } catch { }
                tree.AppendLine($"{indent}{Path.GetFileName(f)} ({FormatSize(size)})");
            }
        }

        Walk(targetDir, "  ", 1);

        var summary = new StringBuilder();
        summary.Append($"Summary: {fileCount} files, {dirCount} folders");
        if (extCounts.Count > 0)
        {
            var topExts = extCounts.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key}:{kv.Value}");
            summary.Append($" ({string.Join(", ", topExts)})");
        }
        if (truncated) summary.Append(" [truncated]");
        summary.AppendLine();
        summary.Append(tree.ToString().TrimEnd());

        return new AgentToolResult(call.ToolName, true, summary.ToString());
    }

    private static AgentToolResult GetFileInfo(string normalizedRoot, AgentToolCall call)
    {
        string? relPath = call.GetString("path");
        if (string.IsNullOrWhiteSpace(relPath))
        {
            return new AgentToolResult(call.ToolName, false, "Missing required argument 'path'.");
        }

        string fullPath = ResolveSafePath(normalizedRoot, relPath);
        string display = Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/');

        if (Directory.Exists(fullPath))
        {
            var info = new DirectoryInfo(fullPath);
            int entries = 0;
            try { entries = Directory.EnumerateFileSystemEntries(fullPath).Count(); } catch { }
            return new AgentToolResult(call.ToolName, true, $"Directory: {display}\nEntries: {entries}\nModified (UTC): {info.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss}");
        }

        if (!File.Exists(fullPath))
        {
            return new AgentToolResult(call.ToolName, false, $"Path not found: {display}");
        }

        var fileInfo = new FileInfo(fullPath);
        string lineInfo = string.Empty;
        if (fileInfo.Length <= MaxSearchFileBytes)
        {
            try { lineInfo = $"\nLines: {File.ReadLines(fullPath).Count()}"; } catch { }
        }
        return new AgentToolResult(call.ToolName, true,
            $"File: {display}\nSize: {FormatSize(fileInfo.Length)} ({fileInfo.Length} bytes){lineInfo}\nExtension: {fileInfo.Extension}\nModified (UTC): {fileInfo.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss}");
    }

    private static async Task<AgentToolResult> ReadFilesAsync(string normalizedRoot, AgentToolCall call, CancellationToken ct)
    {
        var paths = call.GetStringArray("paths");
        if (paths.Count == 0)
        {
            return new AgentToolResult(call.ToolName, false, "Missing required array argument 'paths'.");
        }

        int maxLinesPerFile = Math.Clamp(call.GetInt("max_lines_per_file") ?? 120, 1, 500);
        var sb = new StringBuilder();
        int readCount = 0;

        foreach (var relPath in paths.Take(10))
        {
            ct.ThrowIfCancellationRequested();
            if (sb.Length >= MaxReadChars)
            {
                sb.AppendLine("... (batch output truncated)");
                break;
            }

            try
            {
                string fullPath = ResolveSafePath(normalizedRoot, relPath);
                string display = Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/');
                if (!File.Exists(fullPath))
                {
                    sb.AppendLine($"=== {display} (NOT FOUND) ===");
                    continue;
                }

                string[] lines = await File.ReadAllLinesAsync(fullPath, ct).ConfigureAwait(false);
                int take = Math.Min(lines.Length, maxLinesPerFile);
                sb.AppendLine($"=== {display} (showing {take} of {lines.Length} lines) ===");
                for (int i = 0; i < take; i++)
                {
                    string entry = $"{i + 1}: {lines[i]}";
                    if (sb.Length + entry.Length > MaxReadChars)
                    {
                        sb.AppendLine("... (truncated)");
                        break;
                    }
                    sb.AppendLine(entry);
                }
                sb.AppendLine();
                readCount++;
            }
            catch (UnauthorizedAccessException ex)
            {
                sb.AppendLine($"=== {relPath} (ACCESS DENIED: {ex.Message}) ===");
            }
        }

        return new AgentToolResult(call.ToolName, readCount > 0, sb.ToString().TrimEnd());
    }

    private static async Task<AgentToolResult> EditFilesAsync(
        string normalizedRoot,
        AgentToolCall call,
        bool autoApprove,
        Func<string, string, bool>? confirmAction)
    {
        if (call.Arguments.ValueKind != JsonValueKind.Object ||
            !call.Arguments.TryGetProperty("edits", out var editsProp) ||
            editsProp.ValueKind != JsonValueKind.Array)
        {
            return new AgentToolResult(call.ToolName, false, "Missing required array argument 'edits'.");
        }

        var plan = new List<(string DisplayPath, string FullPath, string OldText, string NewText)>();
        foreach (var item in editsProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string? path = item.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            string? oldText = item.TryGetProperty("old_text", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
            string? newText = item.TryGetProperty("new_text", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(oldText) || newText == null)
            {
                return new AgentToolResult(call.ToolName, false, "Each edit item requires string properties 'path', 'old_text', and 'new_text'.");
            }

            string fullPath = ResolveSafePath(normalizedRoot, path);
            string display = Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/');
            if (!File.Exists(fullPath))
            {
                return new AgentToolResult(call.ToolName, false, $"File not found: {display}");
            }
            plan.Add((display, fullPath, oldText, newText));
        }

        if (plan.Count == 0)
        {
            return new AgentToolResult(call.ToolName, false, "No valid edits supplied.");
        }

        if (!autoApprove)
        {
            string fileSummary = string.Join(", ", plan.Select(e => e.DisplayPath).Distinct());
            bool approved = confirmAction?.Invoke(
                $"Allow the agent to apply {plan.Count} edit(s) across: {fileSummary}?",
                "Approve Agent Batch Edit") ?? false;
            if (!approved)
            {
                return new AgentToolResult(call.ToolName, false, "Batch edit rejected by the user.");
            }
        }

        var applied = new List<string>();
        var errors = new List<string>();
        foreach (var edit in plan)
        {
            string existing = await File.ReadAllTextAsync(edit.FullPath).ConfigureAwait(false);
            int idx = existing.IndexOf(edit.OldText, StringComparison.Ordinal);
            if (idx < 0)
            {
                errors.Add($"{edit.DisplayPath}: old_text not found");
                continue;
            }
            string updated = existing.Substring(0, idx) + edit.NewText + existing.Substring(idx + edit.OldText.Length);
            await AtomicFileHelper.WriteAllTextAtomicAsync(edit.FullPath, updated).ConfigureAwait(false);
            applied.Add(edit.DisplayPath);
        }

        var msg = $"Applied {applied.Count}/{plan.Count} edit(s): {string.Join(", ", applied)}.";
        if (errors.Count > 0) msg += "\nErrors: " + string.Join("; ", errors);
        return new AgentToolResult(call.ToolName, applied.Count > 0 && errors.Count == 0, msg);
    }

    private static AgentToolResult CreateDirectory(
        string normalizedRoot,
        AgentToolCall call,
        bool autoApprove,
        Func<string, string, bool>? confirmAction)
    {
        string? relPath = call.GetString("path");
        if (string.IsNullOrWhiteSpace(relPath))
        {
            return new AgentToolResult(call.ToolName, false, "Missing required argument 'path'.");
        }

        string fullPath = ResolveSafePath(normalizedRoot, relPath);
        string display = Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/');
        if (!autoApprove)
        {
            bool approved = confirmAction?.Invoke($"Allow the agent to create folder '{display}'?", "Approve Create Folder") ?? false;
            if (!approved) return new AgentToolResult(call.ToolName, false, $"Create folder '{display}' rejected by the user.");
        }

        Directory.CreateDirectory(fullPath);
        return new AgentToolResult(call.ToolName, true, $"Created directory '{display}'.");
    }

    private static AgentToolResult MoveFile(
        string normalizedRoot,
        AgentToolCall call,
        bool autoApprove,
        Func<string, string, bool>? confirmAction)
    {
        string? srcRel = call.GetString("source");
        string? dstRel = call.GetString("destination");
        if (string.IsNullOrWhiteSpace(srcRel) || string.IsNullOrWhiteSpace(dstRel))
        {
            return new AgentToolResult(call.ToolName, false, "Missing required arguments 'source' and 'destination'.");
        }

        string srcFull = ResolveSafePath(normalizedRoot, srcRel);
        string dstFull = ResolveSafePath(normalizedRoot, dstRel);
        if (!File.Exists(srcFull))
        {
            return new AgentToolResult(call.ToolName, false, $"Source file not found: {srcRel}");
        }

        string srcDisp = Path.GetRelativePath(normalizedRoot, srcFull).Replace('\\', '/');
        string dstDisp = Path.GetRelativePath(normalizedRoot, dstFull).Replace('\\', '/');
        if (!autoApprove)
        {
            bool approved = confirmAction?.Invoke($"Allow the agent to move '{srcDisp}' -> '{dstDisp}'?", "Approve Move File") ?? false;
            if (!approved) return new AgentToolResult(call.ToolName, false, $"Move '{srcDisp}' rejected by the user.");
        }

        string? dstDir = Path.GetDirectoryName(dstFull);
        if (!string.IsNullOrEmpty(dstDir)) Directory.CreateDirectory(dstDir);
        File.Move(srcFull, dstFull, overwrite: false);
        return new AgentToolResult(call.ToolName, true, $"Moved '{srcDisp}' -> '{dstDisp}'.");
    }

    private static AgentToolResult DeleteFile(
        string normalizedRoot,
        AgentToolCall call,
        bool autoApprove,
        Func<string, string, bool>? confirmAction)
    {
        string? relPath = call.GetString("path");
        if (string.IsNullOrWhiteSpace(relPath))
        {
            return new AgentToolResult(call.ToolName, false, "Missing required argument 'path'.");
        }

        string fullPath = ResolveSafePath(normalizedRoot, relPath);
        string display = Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/');
        if (!File.Exists(fullPath))
        {
            return new AgentToolResult(call.ToolName, false, $"File not found: {display}");
        }

        if (!autoApprove)
        {
            bool approved = confirmAction?.Invoke($"Allow the agent to DELETE '{display}'?", "Approve Delete File") ?? false;
            if (!approved) return new AgentToolResult(call.ToolName, false, $"Delete '{display}' rejected by the user.");
        }

        File.Delete(fullPath);
        return new AgentToolResult(call.ToolName, true, $"Deleted '{display}'.");
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private static AgentToolResult ListFiles(string normalizedRoot, AgentToolCall call, CancellationToken ct)
    {
        string targetDir = ResolveSafePath(normalizedRoot, call.GetString("path"));
        if (!Directory.Exists(targetDir))
        {
            return new AgentToolResult(call.ToolName, false, $"Directory not found: {call.GetString("path") ?? "."}");
        }

        string? pattern = call.GetString("pattern");
        if (string.IsNullOrWhiteSpace(pattern)) pattern = "*";

        var files = new List<string>();
        bool truncated = false;
        foreach (var file in EnumerateWorkspaceFiles(normalizedRoot, targetDir, pattern))
        {
            ct.ThrowIfCancellationRequested();
            if (files.Count >= MaxListedFiles)
            {
                truncated = true;
                break;
            }
            files.Add(Path.GetRelativePath(normalizedRoot, file).Replace('\\', '/'));
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        foreach (var f in files) sb.AppendLine(f);
        if (truncated) sb.AppendLine($"... (truncated at {MaxListedFiles} files)");
        if (files.Count == 0) sb.AppendLine("(no matching files)");

        return new AgentToolResult(call.ToolName, true, sb.ToString().TrimEnd());
    }

    private static async Task<AgentToolResult> ReadFileAsync(string normalizedRoot, AgentToolCall call, CancellationToken ct)
    {
        string? relPath = call.GetString("path");
        if (string.IsNullOrWhiteSpace(relPath))
        {
            return new AgentToolResult(call.ToolName, false, "Missing required argument 'path'.");
        }

        string fullPath = ResolveSafePath(normalizedRoot, relPath);
        if (!File.Exists(fullPath))
        {
            return new AgentToolResult(call.ToolName, false, $"File not found: {relPath}");
        }

        string[] lines = await File.ReadAllLinesAsync(fullPath, ct).ConfigureAwait(false);
        int start = Math.Max(1, call.GetInt("start_line") ?? 1);
        int end = Math.Min(lines.Length, call.GetInt("end_line") ?? lines.Length);

        var sb = new StringBuilder();
        sb.AppendLine($"File: {Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/')} (lines {start}-{end} of {lines.Length})");
        for (int i = start; i <= end; i++)
        {
            string entry = $"{i}: {lines[i - 1]}";
            if (sb.Length + entry.Length > MaxReadChars)
            {
                sb.AppendLine("... (truncated; pass start_line/end_line to read more)");
                break;
            }
            sb.AppendLine(entry);
        }

        return new AgentToolResult(call.ToolName, true, sb.ToString().TrimEnd());
    }

    private static AgentToolResult SearchText(string normalizedRoot, AgentToolCall call, CancellationToken ct)
    {
        string? query = call.GetString("query");
        if (string.IsNullOrWhiteSpace(query))
        {
            return new AgentToolResult(call.ToolName, false, "Missing required argument 'query'.");
        }

        string? pattern = call.GetString("pattern");
        if (string.IsNullOrWhiteSpace(pattern)) pattern = "*";

        var matches = new List<string>();
        foreach (var file in EnumerateWorkspaceFiles(normalizedRoot, normalizedRoot, pattern))
        {
            ct.ThrowIfCancellationRequested();
            if (matches.Count >= MaxSearchMatches) break;

            try
            {
                if (new FileInfo(file).Length > MaxSearchFileBytes) continue;
                string[] lines = File.ReadAllLines(file);
                string rel = Path.GetRelativePath(normalizedRoot, file).Replace('\\', '/');
                for (int i = 0; i < lines.Length && matches.Count < MaxSearchMatches; i++)
                {
                    if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        string snippet = lines[i].Trim();
                        if (snippet.Length > 160) snippet = snippet[..160] + "...";
                        matches.Add($"{rel}:{i + 1}: {snippet}");
                    }
                }
            }
            catch { }
        }

        if (matches.Count == 0)
        {
            return new AgentToolResult(call.ToolName, true, $"No matches found for '{query}'.");
        }

        var sb = new StringBuilder();
        foreach (var m in matches) sb.AppendLine(m);
        if (matches.Count >= MaxSearchMatches) sb.AppendLine($"... (truncated at {MaxSearchMatches} matches)");
        return new AgentToolResult(call.ToolName, true, sb.ToString().TrimEnd());
    }

    private static async Task<AgentToolResult> WriteFileAsync(
        string normalizedRoot,
        AgentToolCall call,
        bool autoApprove,
        Func<string, string, bool>? confirmAction)
    {
        string? relPath = call.GetString("path");
        string? content = call.GetString("content");
        if (string.IsNullOrWhiteSpace(relPath) || content == null)
        {
            return new AgentToolResult(call.ToolName, false, "Missing required arguments 'path' and 'content'.");
        }

        string fullPath = ResolveSafePath(normalizedRoot, relPath);
        string displayPath = Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/');

        if (!autoApprove)
        {
            bool approved = confirmAction?.Invoke(
                $"Allow the agent to write '{displayPath}' ({content.Length} chars)?",
                "Approve Agent File Write") ?? false;
            if (!approved)
            {
                return new AgentToolResult(call.ToolName, false, $"Write to '{displayPath}' was rejected by the user.");
            }
        }

        await AtomicFileHelper.WriteAllTextAtomicAsync(fullPath, content).ConfigureAwait(false);
        return new AgentToolResult(call.ToolName, true, $"Wrote '{displayPath}' ({content.Length} chars).");
    }

    private static async Task<AgentToolResult> EditFileAsync(
        string normalizedRoot,
        AgentToolCall call,
        bool autoApprove,
        Func<string, string, bool>? confirmAction)
    {
        string? relPath = call.GetString("path");
        string? oldText = call.GetString("old_text");
        string? newText = call.GetString("new_text");
        if (string.IsNullOrWhiteSpace(relPath) || string.IsNullOrEmpty(oldText) || newText == null)
        {
            return new AgentToolResult(call.ToolName, false, "Missing required arguments 'path', 'old_text', and 'new_text'.");
        }

        string fullPath = ResolveSafePath(normalizedRoot, relPath);
        string displayPath = Path.GetRelativePath(normalizedRoot, fullPath).Replace('\\', '/');
        if (!File.Exists(fullPath))
        {
            return new AgentToolResult(call.ToolName, false, $"File not found: {displayPath}");
        }

        string existing = await File.ReadAllTextAsync(fullPath).ConfigureAwait(false);
        int idx = existing.IndexOf(oldText, StringComparison.Ordinal);
        if (idx < 0)
        {
            return new AgentToolResult(call.ToolName, false, $"Target old_text not found in '{displayPath}'. Read the file first and copy exact text.");
        }

        if (!autoApprove)
        {
            bool approved = confirmAction?.Invoke(
                $"Allow the agent to edit '{displayPath}' (replacing {oldText.Length} chars with {newText.Length} chars)?",
                "Approve Agent File Edit") ?? false;
            if (!approved)
            {
                return new AgentToolResult(call.ToolName, false, $"Edit to '{displayPath}' was rejected by the user.");
            }
        }

        string updated = existing.Substring(0, idx) + newText + existing.Substring(idx + oldText.Length);
        await AtomicFileHelper.WriteAllTextAtomicAsync(fullPath, updated).ConfigureAwait(false);
        return new AgentToolResult(call.ToolName, true, $"Edited '{displayPath}' successfully.");
    }
}
