using System;
using System.Collections.Generic;
using System.IO;

namespace LlamaChatApp.Services;

/// <summary>
/// Infers model-appropriate anti-prompts (stop tokens) from a GGUF filename/path
/// so instruction-tuned models stop cleanly without runaway user turns.
/// </summary>
public static class ChatTemplateHelper
{
    public sealed record TemplateProfile(string Name, IReadOnlyList<string> AntiPrompts);

    private static readonly TemplateProfile DefaultProfile = new(
        "Default",
        AppConstants.ANTI_PROMPTS);

    private static readonly TemplateProfile Llama3Profile = new(
        "Llama-3",
        new[] { "<|eot_id|>", "<|end_of_text|>", "<|start_header_id|>user", "User:", "\nUser" });

    private static readonly TemplateProfile GemmaProfile = new(
        "Gemma",
        new[] { "<end_of_turn>", "<start_of_turn>user", "User:", "\nUser" });

    private static readonly TemplateProfile ChatMlProfile = new(
        "ChatML",
        new[] { "<|im_end|>", "<|im_start|>user", "User:", "\nUser" });

    private static readonly TemplateProfile MistralProfile = new(
        "Mistral",
        new[] { "</s>", "[INST]", "User:", "\nUser" });

    private static readonly TemplateProfile PhiProfile = new(
        "Phi",
        new[] { "<|end|>", "<|user|>", "User:", "\nUser" });

    public static TemplateProfile DetectProfile(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) return DefaultProfile;

        string name = Path.GetFileName(modelPath).ToLowerInvariant();
        if (name.Contains("gemma")) return GemmaProfile;
        if (name.Contains("llama-3") || name.Contains("llama3") || name.Contains("llama_3")) return Llama3Profile;
        if (name.Contains("qwen") || name.Contains("deepseek") || name.Contains("chatml") || name.Contains("yi-")) return ChatMlProfile;
        if (name.Contains("mistral") || name.Contains("mixtral")) return MistralProfile;
        if (name.Contains("phi-3") || name.Contains("phi3") || name.Contains("phi-4") || name.Contains("phi4")) return PhiProfile;

        return DefaultProfile;
    }

    public static IReadOnlyList<string> GetAntiPrompts(string? modelPath) =>
        DetectProfile(modelPath).AntiPrompts;
}
