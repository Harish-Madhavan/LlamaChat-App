using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace LlamaChatApp.Services.Agent;

public sealed record AgentToolCall(string ToolName, JsonElement Arguments, string RawBlock)
{
    public bool IsMutating =>
        string.Equals(ToolName, "write_file", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ToolName, "edit_file", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ToolName, "edit_files", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ToolName, "create_directory", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ToolName, "delete_file", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ToolName, "move_file", StringComparison.OrdinalIgnoreCase);

    public string? GetString(string propertyName)
    {
        if (Arguments.ValueKind == JsonValueKind.Object &&
            Arguments.TryGetProperty(propertyName, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }
        return null;
    }

    public int? GetInt(string propertyName)
    {
        if (Arguments.ValueKind == JsonValueKind.Object &&
            Arguments.TryGetProperty(propertyName, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out int intVal))
        {
            return intVal;
        }
        return null;
    }

    public List<string> GetStringArray(string propertyName)
    {
        var list = new List<string>();
        if (Arguments.ValueKind == JsonValueKind.Object &&
            Arguments.TryGetProperty(propertyName, out var value) &&
            value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                }
            }
        }
        return list;
    }
}

public sealed record AgentToolResult(string ToolName, bool Success, string Output)
{
    public string FormatForModel()
    {
        string status = Success ? "ok" : "error";
        return $"<tool_result tool=\"{ToolName}\" status=\"{status}\">\n{Output}\n</tool_result>";
    }
}

public static class AgentPromptHelper
{
    public const int DefaultMaxSteps = 10;

    private static readonly HashSet<string> SnapshotIgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules", ".dart_tool", "dist", "build"
    };

    public static string BuildWorkspaceSnapshot(string workspaceRoot, int maxFiles = 35)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return string.Empty;
        }

        string normalized = Path.GetFullPath(workspaceRoot);
        var files = new List<string>();
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((normalized, 0));

        while (pending.Count > 0 && files.Count < maxFiles)
        {
            var (dir, depth) = pending.Pop();
            if (depth <= 2)
            {
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                    {
                        if (!SnapshotIgnoredDirs.Contains(Path.GetFileName(sub)))
                        {
                            pending.Push((sub, depth + 1));
                        }
                    }
                }
                catch { }
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    if (files.Count >= maxFiles) break;
                    files.Add(Path.GetRelativePath(normalized, file).Replace('\\', '/'));
                }
            }
            catch { }
        }

        if (files.Count == 0) return string.Empty;
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join(", ", files);
    }

    public static string BuildAgentSystemPrompt(string baseSystemPrompt, string workspaceRoot)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(baseSystemPrompt))
        {
            sb.AppendLine(baseSystemPrompt.Trim());
            sb.AppendLine();
        }

        sb.AppendLine($"You have local coding agent tools scoped strictly to workspace: {workspaceRoot}");
        string snapshot = BuildWorkspaceSnapshot(workspaceRoot);
        if (!string.IsNullOrEmpty(snapshot))
        {
            sb.AppendLine($"Workspace files: {snapshot}");
        }
        sb.AppendLine("To invoke a tool, output a <tool_call> block containing valid JSON (no extra text inside the tag):");
        sb.AppendLine("<tool_call>");
        sb.AppendLine("{\"tool\": \"<tool_name>\", ...arguments}");
        sb.AppendLine("</tool_call>");
        sb.AppendLine();
        sb.AppendLine("Available tools:");
        sb.AppendLine("- inspect_folder: {\"tool\":\"inspect_folder\",\"path\":\".\",\"max_depth\":3}");
        sb.AppendLine("- list_files: {\"tool\":\"list_files\",\"path\":\".\",\"pattern\":\"*\"}");
        sb.AppendLine("- file_info: {\"tool\":\"file_info\",\"path\":\"relative/path\"}");
        sb.AppendLine("- read_file: {\"tool\":\"read_file\",\"path\":\"relative/path\",\"start_line\":1,\"end_line\":200}");
        sb.AppendLine("- read_files: {\"tool\":\"read_files\",\"paths\":[\"file1\",\"file2\"],\"max_lines_per_file\":120}");
        sb.AppendLine("- search_text: {\"tool\":\"search_text\",\"query\":\"text to find\",\"pattern\":\"*\"}");
        sb.AppendLine("- write_file: {\"tool\":\"write_file\",\"path\":\"relative/path\",\"content\":\"full contents\"}");
        sb.AppendLine("- edit_file: {\"tool\":\"edit_file\",\"path\":\"relative/path\",\"old_text\":\"exact old text\",\"new_text\":\"new text\"}");
        sb.AppendLine("- edit_files: {\"tool\":\"edit_files\",\"edits\":[{\"path\":\"relative/path\",\"old_text\":\"old\",\"new_text\":\"new\"}]}");
        sb.AppendLine("- create_directory: {\"tool\":\"create_directory\",\"path\":\"relative/folder\"}");
        sb.AppendLine("- move_file: {\"tool\":\"move_file\",\"source\":\"old_path\",\"destination\":\"new_path\"}");
        sb.AppendLine("- delete_file: {\"tool\":\"delete_file\",\"path\":\"relative/path\"}");
        sb.AppendLine();
        sb.AppendLine("Rules:");
        sb.AppendLine("1. Start with inspect_folder or list_files (pattern \"*\") to find the exact files in the workspace.");
        sb.AppendLine("2. Emit one <tool_call> block with BOTH opening <tool_call> and closing </tool_call> tags, then wait for <tool_result>.");
        sb.AppendLine("3. When the task is complete, respond normally WITHOUT any <tool_call> block.");
        return sb.ToString().TrimEnd();
    }

    public static string FormatResultsForNextTurn(IReadOnlyList<AgentToolResult> results)
    {
        var sb = new StringBuilder();
        foreach (var result in results)
        {
            sb.AppendLine(result.FormatForModel());
        }
        sb.AppendLine("Continue with the task using these tool results. Call another tool if needed, or provide your final answer.");
        return sb.ToString();
    }
}
