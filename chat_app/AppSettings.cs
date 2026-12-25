namespace LlamaChatApp;

public class AppSettings
{
    public string? LastModelPath { get; set; }
    public double Temperature { get; set; } = AppConstants.DEFAULT_TEMPERATURE;
    public double TopP { get; set; } = AppConstants.DEFAULT_TOP_P;
    public int MaxTokens { get; set; } = AppConstants.DEFAULT_MAX_TOKENS;
    public int GpuLayerCount { get; set; } = AppConstants.DEFAULT_GPU_LAYERS;
    public int ContextSize { get; set; } = AppConstants.DEFAULT_CONTEXT_SIZE;
    public string SystemPrompt { get; set; } = AppConstants.DEFAULT_SYSTEM_PROMPT;
    public double RepeatPenalty { get; set; } = AppConstants.DEFAULT_REPEAT_PENALTY;
    public double PresencePenalty { get; set; } = 0.0;
    public double FrequencyPenalty { get; set; } = 0.0;
    public int TopK { get; set; } = 40;
    public int Seed { get; set; } = -1;
    public int RagChunkSize { get; set; } = 150;
    public int RagOverlap { get; set; } = 20;
    public double SpeechRate { get; set; } = 0;
    public string? SelectedVoiceName { get; set; }
    public string Theme { get; set; } = "Dark";
    public System.Collections.Generic.Dictionary<string, string> CustomSystemPrompts { get; set; } = new System.Collections.Generic.Dictionary<string, string>();

    /// <summary>
    /// Clamps every setting to its valid range so hand-edited or stale JSON can
    /// never produce invalid ModelParams / InferenceParams downstream.
    /// Safe to call on every load and before every save.
    /// </summary>
    public void ValidateAndNormalize()
    {
        Temperature = ClampDouble(Temperature, 0.0, 2.0, AppConstants.DEFAULT_TEMPERATURE);
        TopP = ClampDouble(TopP, 0.0, 1.0, AppConstants.DEFAULT_TOP_P);
        MaxTokens = ClampInt(1, MaxTokens, AppConstants.DEFAULT_MAX_TOKENS);
        GpuLayerCount = ClampInt(0, GpuLayerCount, AppConstants.DEFAULT_GPU_LAYERS);
        ContextSize = ClampInt(128, ContextSize, AppConstants.DEFAULT_CONTEXT_SIZE);
        RepeatPenalty = ClampDouble(RepeatPenalty, 1.0, 2.0, AppConstants.DEFAULT_REPEAT_PENALTY);
        PresencePenalty = ClampDouble(PresencePenalty, -2.0, 2.0, 0.0);
        FrequencyPenalty = ClampDouble(FrequencyPenalty, -2.0, 2.0, 0.0);
        TopK = ClampInt(1, TopK, 40);
        if (Seed < -1) Seed = -1;
        RagChunkSize = ClampInt(10, RagChunkSize, 150);
        // Overlap must stay strictly below chunk size (see RagService.ChunkText).
        if (RagOverlap < 0) RagOverlap = 0;
        if (RagOverlap >= RagChunkSize) RagOverlap = RagChunkSize - 1;
        SpeechRate = ClampDouble(SpeechRate, -10.0, 10.0, 0.0);

        if (string.IsNullOrWhiteSpace(SystemPrompt))
            SystemPrompt = AppConstants.DEFAULT_SYSTEM_PROMPT;
        if (!Theme.Equals("Light", System.StringComparison.OrdinalIgnoreCase) &&
            !Theme.Equals("Dark", System.StringComparison.OrdinalIgnoreCase))
            Theme = "Dark";
        CustomSystemPrompts ??= new System.Collections.Generic.Dictionary<string, string>();
    }

    private static int ClampInt(int min, int value, int fallback) =>
        value < min || value > 1_000_000 ? fallback : value;

    private static double ClampDouble(double value, double min, double max, double fallback) =>
        double.IsNaN(value) || double.IsInfinity(value) ? fallback : System.Math.Clamp(value, min, max);
}