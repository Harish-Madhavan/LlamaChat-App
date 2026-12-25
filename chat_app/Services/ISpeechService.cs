using System;
using System.Collections.Generic;

namespace LlamaChatApp.Services;

public interface ISpeechService : IDisposable
{
    bool IsTtsAvailable { get; }
    bool IsDictationAvailable { get; }
    bool IsDictating { get; }
    IReadOnlyList<string> AvailableVoices { get; }

    event EventHandler<string>? SpeechRecognized;
    event EventHandler<bool>? DictationStateChanged;

    void Speak(string text, double rate = 0, string? voiceName = null);
    void StopSpeaking();
    void ToggleDictation();
    void SetVoice(string? voiceName);
    void SetRate(double rate);
}
