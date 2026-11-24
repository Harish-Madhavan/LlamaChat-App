using System;

namespace LlamaChatApp;

public class GenerationMetricEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string ModelName { get; set; } = string.Empty;
    public int TokenCount { get; set; }
    public double ElapsedSeconds { get; set; }
    public double TokensPerSecond { get; set; }
}
