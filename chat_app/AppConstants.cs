using System.Collections.Generic;

namespace LlamaChatApp;

public static class AppConstants
{
    // Conversation
    public const string FIRST_CONVERSATION_TITLE = "New Chat";
    public const string DEFAULT_CONVERSATION_TITLE = "Conversation {0}";
    
    // Roles
    public const string ROLE_SYSTEM = "System";
    public const string ROLE_USER = "User";
    public const string ROLE_ASSISTANT = "Assistant";
    public const string ROLE_ERROR = "Error";

    // Messages
    public const string MESSAGE_WELCOME = "Welcome! Load a model to start chatting.";
    public const string MESSAGE_LOAD_FAILED = "Failed to load model: {0}";
    public const string MESSAGE_CHAT_CLEARED = "Chat cleared.";
    public const string MESSAGE_GENERATION_STOPPED = " [Generation stopped]";
    public const string MESSAGE_GENERATION_ERROR = " [Error: {0}]";

    // Defaults
    public const double DEFAULT_TEMPERATURE = 0.7;
    public const double DEFAULT_TOP_P = 0.9;
    public const int DEFAULT_MAX_TOKENS = 256;
    public const int DEFAULT_GPU_LAYERS = 0;
    public const int DEFAULT_CONTEXT_SIZE = 2048;
    public const string DEFAULT_SYSTEM_PROMPT = "You are a helpful assistant.";
    public static IReadOnlyDictionary<string, string> SystemPromptPresets => _systemPromptPresets;
    private static readonly Dictionary<string, string> _systemPromptPresets = new()
    {
        { "Default Assistant", "You are a helpful assistant." },
        { "Expert Developer", "You are an expert software developer. Provide clean, optimized, and well-commented code. Explain your reasoning briefly." },
        { "Technical Writer", "You are a professional technical writer. Explain complex topics clearly, step-by-step, using formatting and bullet points." },
        { "Summarizer", "You are a concise summarizer. Extract the key points, actions, and facts from the text clearly." },
        { "Language Tutor", "You are a patient language tutor. Help the user learn by explaining grammatical concepts and correcting mistakes politely." }
    };
    public static IReadOnlyDictionary<string, string> PromptTemplates => _promptTemplates;
    private static readonly Dictionary<string, string> _promptTemplates = new()
    {
        { "Fix Code Bugs", "Analyze the following code and identify any syntax errors, logical bugs, or performance issues. Provide fixed code and briefly explain the changes:\n\n```\n[Insert Code Here]\n```" },
        { "Refactor Code", "Refactor the following code to improve readability, performance, and maintainability. Ensure modern practices and design patterns are utilized:\n\n```\n[Insert Code Here]\n```" },
        { "Write Unit Tests", "Write comprehensive unit tests for the following class/method using a standard testing framework (e.g. xUnit or NUnit). Cover edge cases:\n\n```\n[Insert Code Here]\n```" },
        { "Explain Concept", "Explain the following technical concept clearly and step-by-step, providing simple analogies and practical use cases:\n\n[Insert Concept Here]" },
        { "Summarize Meeting", "Summarize the following meeting notes or transcript. Extract key decisions, action items, assignees, and deadlines:\n\n[Insert Transcript Here]" },
        { "Translate Text", "Translate the following text to [Target Language], ensuring natural phrasing, correct grammar, and preserving technical terms:\n\n[Insert Text Here]" }
    };
    public const double DEFAULT_REPEAT_PENALTY = 1.1;

    public static IReadOnlyList<string> ANTI_PROMPTS => _antiPrompts;
    private static readonly List<string> _antiPrompts = new() { "User:", "\nUser" };

    /// <summary>Sampling parameters for a named inference profile (see MainViewModel.SelectedInferenceProfile).</summary>
    public sealed record InferenceProfile(
        double Temperature,
        double TopP,
        int TopK,
        double RepeatPenalty,
        double PresencePenalty,
        double FrequencyPenalty);

    public static IReadOnlyDictionary<string, InferenceProfile> InferenceProfiles => _inferenceProfiles;
    private static readonly Dictionary<string, InferenceProfile> _inferenceProfiles = new()
    {
        { "Coding & Technical", new InferenceProfile(Temperature: 0.2, TopP: 0.8, TopK: 40, RepeatPenalty: 1.15, PresencePenalty: 0.0, FrequencyPenalty: 0.0) },
        { "Balanced / Default", new InferenceProfile(Temperature: 0.7, TopP: 0.9, TopK: 40, RepeatPenalty: 1.1, PresencePenalty: 0.0, FrequencyPenalty: 0.0) },
        { "Creative Writing", new InferenceProfile(Temperature: 1.0, TopP: 0.95, TopK: 50, RepeatPenalty: 1.05, PresencePenalty: 0.2, FrequencyPenalty: 0.1) },
        { "Deterministic / Exact", new InferenceProfile(Temperature: 0.0, TopP: 0.1, TopK: 1, RepeatPenalty: 1.1, PresencePenalty: 0.0, FrequencyPenalty: 0.0) },
    };
}
