namespace LlamaChatApp.ViewModels;

public class RagSnippet
{
    public string SourceFileName { get; set; } = string.Empty;
    public string? LocationLabel { get; set; }
    public string Text { get; set; } = string.Empty;
    public double Score { get; set; }
}
