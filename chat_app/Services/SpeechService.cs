using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;

namespace LlamaChatApp.Services;

public partial class SpeechService : ISpeechService
{
    private readonly ILogger<SpeechService> _logger;
    private readonly SpeechSynthesizer? _synthesizer;
    private readonly SpeechRecognitionEngine? _speechRecognizer;
    private readonly List<string> _availableVoices = new List<string>();
    private readonly object _synthLock = new();
    private bool _isDictating;
    private bool _disposed;

    public bool IsTtsAvailable => _synthesizer != null;
    public bool IsDictationAvailable { get; private set; }
    public bool IsDictating => _isDictating;
    public IReadOnlyList<string> AvailableVoices => _availableVoices;

    public event EventHandler<string>? SpeechRecognized;
    public event EventHandler<bool>? DictationStateChanged;

    public SpeechService(ILogger<SpeechService> logger)
    {
        _logger = logger;

        try
        {
            _synthesizer = new SpeechSynthesizer();
            var voices = _synthesizer.GetInstalledVoices();
            foreach (var v in voices)
            {
                if (v.Enabled && !string.IsNullOrEmpty(v.VoiceInfo.Name))
                {
                    _availableVoices.Add(v.VoiceInfo.Name);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize SpeechSynthesizer");
        }

        try
        {
            _speechRecognizer = new SpeechRecognitionEngine();
            _speechRecognizer.LoadGrammar(new DictationGrammar());
            _speechRecognizer.SpeechRecognized += OnRecognizerSpeechRecognized;
            _speechRecognizer.SetInputToDefaultAudioDevice();
            IsDictationAvailable = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize SpeechRecognitionEngine");
            IsDictationAvailable = false;
        }
    }

    private void OnRecognizerSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (e.Result != null && !string.IsNullOrWhiteSpace(e.Result.Text))
        {
            SpeechRecognized?.Invoke(this, e.Result.Text);
        }
    }

    public void Speak(string text, double rate = 0, string? voiceName = null)
    {
        if (_disposed || _synthesizer == null || string.IsNullOrWhiteSpace(text)) return;
        try
        {
            string cleanText = CleanMarkdownForTts(text);
            if (string.IsNullOrWhiteSpace(cleanText)) return;

            int clampedRate = (int)Math.Round(Math.Clamp(rate, -10, 10));
            lock (_synthLock)
            {
                _synthesizer.SpeakAsyncCancelAll();
                _synthesizer.Rate = clampedRate;

                if (!string.IsNullOrEmpty(voiceName))
                {
                    _synthesizer.SelectVoice(voiceName);
                }

                _synthesizer.SpeakAsync(cleanText);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to speak text");
        }
    }

    public void StopSpeaking()
    {
        if (_disposed || _synthesizer == null) return;
        try
        {
            lock (_synthLock)
            {
                _synthesizer.SpeakAsyncCancelAll();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while stopping speech");
        }
    }

    public void ToggleDictation()
    {
        if (_disposed || _speechRecognizer == null || !IsDictationAvailable) return;
        bool previous = _isDictating;
        try
        {
            if (!_isDictating)
            {
                _speechRecognizer.RecognizeAsync(RecognizeMode.Multiple);
                _isDictating = true;
            }
            else
            {
                _speechRecognizer.RecognizeAsyncStop();
                _isDictating = false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to toggle dictation");
            _isDictating = false;
        }

        if (_isDictating != previous)
        {
            DictationStateChanged?.Invoke(this, _isDictating);
        }
    }

    public void SetVoice(string? voiceName)
    {
        if (!_disposed && _synthesizer != null && !string.IsNullOrEmpty(voiceName))
        {
            try
            {
                lock (_synthLock)
                {
                    _synthesizer.SelectVoice(voiceName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to set voice {VoiceName}", voiceName);
            }
        }
    }

    public void SetRate(double rate)
    {
        if (!_disposed && _synthesizer != null)
        {
            try
            {
                int clampedRate = (int)Math.Round(Math.Clamp(rate, -10, 10));
                lock (_synthLock)
                {
                    _synthesizer.Rate = clampedRate;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to set rate {Rate}", rate);
            }
        }
    }

    public static string CleanMarkdownForTts(string markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return string.Empty;

        var sb = new StringBuilder();
        var lines = markdown.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        bool inCodeBlock = false;

        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("```"))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }

            if (!inCodeBlock)
            {
                sb.AppendLine(HeadingPrefixRegex().Replace(line, ""));
            }
        }

        string cleanText = sb.ToString();
        cleanText = MarkdownLinkRegex().Replace(cleanText, "$1");
        cleanText = InlineCodeRegex().Replace(cleanText, "$1");
        cleanText = BoldItalicRegex().Replace(cleanText, "$1");
        cleanText = StrikethroughRegex().Replace(cleanText, "$1");

        return cleanText.Trim();
    }

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+")]
    private static partial Regex HeadingPrefixRegex();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCodeRegex();

    // Only strip paired emphasis delimiters at word boundaries so snake_case and 2 * 3 remain intact.
    [GeneratedRegex(@"(?<!\w)(?:\*\*|__|[*_])(.+?)(?:\*\*|__|[*_])(?!\w)")]
    private static partial Regex BoldItalicRegex();

    [GeneratedRegex(@"~~(.+?)~~")]
    private static partial Regex StrikethroughRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLinkRegex();
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_synthesizer != null)
            {
                lock (_synthLock)
                {
                    _synthesizer.SpeakAsyncCancelAll();
                    _synthesizer.Dispose();
                }
            }
        }
        catch { }

        try
        {
            if (_speechRecognizer != null)
            {
                _speechRecognizer.SpeechRecognized -= OnRecognizerSpeechRecognized;
                _speechRecognizer.RecognizeAsyncStop();
                _speechRecognizer.Dispose();
            }
        }
        catch { }

        GC.SuppressFinalize(this);
    }
}
