using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LlamaChatApp.Services.Agent;

public sealed record AgentParseResult(IReadOnlyList<AgentToolCall> Calls, IReadOnlyList<string> Errors)
{
    public bool HasCalls => Calls.Count > 0;
    public bool HasErrors => Errors.Count > 0;
}

/// <summary>
/// Parses XML-delimited &lt;tool_call&gt;{...}&lt;/tool_call&gt; blocks emitted by local GGUF models.
/// Works consistently across Gemma, Llama-3, Qwen, Mistral, and Phi without API-level function calling.
/// </summary>
public static partial class AgentToolCallParser
{
    private static readonly JsonDocumentOptions LenientJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly HashSet<string> KnownTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "inspect_folder", "list_files", "file_info", "read_file", "read_files",
        "search_text", "write_file", "edit_file", "edit_files",
        "create_directory", "move_file", "delete_file"
    };

    [GeneratedRegex(@"<tool_call>\s*(.*?)\s*</tool_call>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ToolCallBlockRegex();

    // Small local models (e.g. Gemma) sometimes drop the opening <tool_call> tag and emit only {...}</tool_call>.
    [GeneratedRegex(@"(\{.*?\})\s*</tool_call>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ClosingTagOnlyRegex();

    [GeneratedRegex(@"^```(?:json)?\s*(.*?)\s*```$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex CodeFenceRegex();

    public static AgentParseResult Parse(string? assistantResponse)
    {
        var calls = new List<AgentToolCall>();
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(assistantResponse))
        {
            return new AgentParseResult(calls, errors);
        }

        // 1. Standard <tool_call>...</tool_call> blocks
        foreach (Match match in ToolCallBlockRegex().Matches(assistantResponse))
        {
            TryParseJsonObject(match.Groups[1].Value, match.Value, requireKnownTool: false, calls, errors);
        }

        // 2. Fallback: {...}</tool_call> when model dropped the opening tag
        if (calls.Count == 0 && errors.Count == 0)
        {
            foreach (Match match in ClosingTagOnlyRegex().Matches(assistantResponse))
            {
                TryParseJsonObject(match.Groups[1].Value, match.Value, requireKnownTool: true, calls, errors);
            }
        }

        // 3. Fallback: embedded or standalone bare JSON tool call (e.g. prose + {"tool":"inspect_folder",...})
        if (calls.Count == 0 && errors.Count == 0)
        {
            foreach (var candidate in ExtractBalancedJsonObjects(assistantResponse))
            {
                TryParseJsonObject(candidate, candidate, requireKnownTool: true, calls, errors);
                if (calls.Count > 0) break;
            }
        }

        return new AgentParseResult(calls, errors);
    }

    private static IEnumerable<string> ExtractBalancedJsonObjects(string text)
    {
        int depth = 0;
        int start = -1;
        bool inString = false;
        bool escaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escaped) { escaped = false; continue; }
                if (c == '\\') { escaped = true; continue; }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '"') { inString = true; continue; }
            if (c == '{')
            {
                if (depth == 0) start = i;
                depth++;
            }
            else if (c == '}' && depth > 0)
            {
                depth--;
                if (depth == 0 && start >= 0)
                {
                    yield return text.Substring(start, i - start + 1);
                    start = -1;
                }
            }
        }
    }

    private static string StripCodeFence(string text)
    {
        var fenceMatch = CodeFenceRegex().Match(text.Trim());
        return fenceMatch.Success ? fenceMatch.Groups[1].Value.Trim() : text.Trim();
    }

    private static void TryParseJsonObject(
        string rawInner,
        string rawBlock,
        bool requireKnownTool,
        List<AgentToolCall> calls,
        List<string> errors)
    {
        string json = StripCodeFence(rawInner);
        try
        {
            using var doc = JsonDocument.Parse(json, LenientJsonOptions);
            var root = doc.RootElement.Clone();
            if (root.ValueKind != JsonValueKind.Object)
            {
                if (!requireKnownTool) errors.Add("Tool call JSON must be an object.");
                return;
            }

            string? toolName = null;
            if (root.TryGetProperty("tool", out var toolProp) && toolProp.ValueKind == JsonValueKind.String)
            {
                toolName = toolProp.GetString();
            }
            else if (root.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
            {
                toolName = nameProp.GetString();
            }

            if (string.IsNullOrWhiteSpace(toolName))
            {
                if (!requireKnownTool) errors.Add("Tool call is missing required string property 'tool'.");
                return;
            }

            string trimmedName = toolName.Trim();
            if (requireKnownTool && !KnownTools.Contains(trimmedName))
            {
                return;
            }

            calls.Add(new AgentToolCall(trimmedName, root, rawBlock));
        }
        catch (JsonException ex)
        {
            if (!requireKnownTool) errors.Add($"Malformed tool call JSON: {ex.Message}");
        }
    }
}
