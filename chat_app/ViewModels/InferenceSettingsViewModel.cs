using LlamaChatApp.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace LlamaChatApp.ViewModels;

public sealed class InferenceSettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly ISpeechService _speechService;
    private readonly IThemeService _themeService;
    private readonly Action<string> _setStatus;
    private readonly Func<Task> _saveAllAsync;

    private static readonly Dictionary<string, string> _builtinPromptNameByText =
        AppConstants.SystemPromptPresets.ToDictionary(kvp => kvp.Value, kvp => kvp.Key);

    private AppSettings _settings = new();
    private string? _selectedPreset;
    private string _selectedInferenceProfile = "Custom";
    private double _temperature;
    private double _topP;
    private int _maxTokens;
    private int _gpuLayerCount;
    private int _contextSize;
    private double _repeatPenalty;
    private double _presencePenalty;
    private double _frequencyPenalty;
    private int _topK;
    private int _seed;
    private string _systemPrompt = string.Empty;
    private int _ragChunkSize;
    private int _ragOverlap;
    private double _speechRate;
    private string? _selectedVoiceName;

    public AppSettings Settings => _settings;

    public ObservableCollection<string> PromptPresets { get; } = new();
    public List<string> InferenceProfiles { get; } = new List<string> { "Custom" }.Concat(AppConstants.InferenceProfiles.Keys).ToList();

    public string? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (_selectedPreset != value)
            {
                _selectedPreset = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCustomPresetSelected));

                if (_selectedPreset != null)
                {
                    if (AppConstants.SystemPromptPresets.TryGetValue(_selectedPreset, out var prompt))
                    {
                        SystemPrompt = prompt;
                    }
                    else if (_settings.CustomSystemPrompts.TryGetValue(_selectedPreset, out var customPrompt))
                    {
                        SystemPrompt = customPrompt;
                    }
                }
            }
        }
    }

    public bool IsCustomPresetSelected => SelectedPreset != null && _settings.CustomSystemPrompts.ContainsKey(SelectedPreset);

    public string SelectedInferenceProfile
    {
        get => _selectedInferenceProfile;
        set
        {
            if (_selectedInferenceProfile != value)
            {
                _selectedInferenceProfile = value;
                OnPropertyChanged();
                ApplyInferenceProfile(value);
            }
        }
    }

    public double Temperature { get => _temperature; set => SetProperty(ref _temperature, value); }
    public double TopP { get => _topP; set => SetProperty(ref _topP, value); }
    public int MaxTokens { get => _maxTokens; set => SetProperty(ref _maxTokens, value); }
    public int GpuLayerCount { get => _gpuLayerCount; set => SetProperty(ref _gpuLayerCount, value); }
    public int ContextSize { get => _contextSize; set => SetProperty(ref _contextSize, value); }
    public double RepeatPenalty { get => _repeatPenalty; set => SetProperty(ref _repeatPenalty, value); }
    public double PresencePenalty { get => _presencePenalty; set => SetProperty(ref _presencePenalty, value); }
    public double FrequencyPenalty { get => _frequencyPenalty; set => SetProperty(ref _frequencyPenalty, value); }
    public int TopK { get => _topK; set => SetProperty(ref _topK, value); }
    public int Seed { get => _seed; set => SetProperty(ref _seed, value); }

    public string SystemPrompt
    {
        get => _systemPrompt;
        set
        {
            if (_systemPrompt != value)
            {
                _systemPrompt = value;
                OnPropertyChanged();

                string? matchedPreset = null;
                if (value != null && _builtinPromptNameByText.TryGetValue(value, out var builtinName))
                {
                    matchedPreset = builtinName;
                }
                else
                {
                    matchedPreset = _settings.CustomSystemPrompts.FirstOrDefault(kvp => kvp.Value == value).Key;
                }

                if (matchedPreset != null)
                {
                    if (_selectedPreset != matchedPreset)
                    {
                        _selectedPreset = matchedPreset;
                        OnPropertyChanged(nameof(SelectedPreset));
                        OnPropertyChanged(nameof(IsCustomPresetSelected));
                    }
                }
                else if (_selectedPreset != null)
                {
                    _selectedPreset = null;
                    OnPropertyChanged(nameof(SelectedPreset));
                    OnPropertyChanged(nameof(IsCustomPresetSelected));
                }
            }
        }
    }

    public int RagChunkSize { get => _ragChunkSize; set => SetProperty(ref _ragChunkSize, value); }
    public int RagOverlap { get => _ragOverlap; set => SetProperty(ref _ragOverlap, value); }

    public double SpeechRate
    {
        get => _speechRate;
        set
        {
            if (SetProperty(ref _speechRate, value))
            {
                _speechService.SetRate(value);
            }
        }
    }

    public string? SelectedVoiceName
    {
        get => _selectedVoiceName;
        set
        {
            if (SetProperty(ref _selectedVoiceName, value))
            {
                _speechService.SetVoice(value);
            }
        }
    }

    public InferenceSettingsViewModel(
        ISettingsService settingsService,
        IDialogService dialogService,
        ISpeechService speechService,
        IThemeService themeService,
        Action<string> setStatus,
        Func<Task> saveAllAsync)
    {
        _settingsService = settingsService;
        _dialogService = dialogService;
        _speechService = speechService;
        _themeService = themeService;
        _setStatus = setStatus;
        _saveAllAsync = saveAllAsync;
    }

    public void ApplyInferenceProfile(string profileName)
    {
        if (!AppConstants.InferenceProfiles.TryGetValue(profileName, out var profile))
        {
            return;
        }

        Temperature = profile.Temperature;
        TopP = profile.TopP;
        TopK = profile.TopK;
        RepeatPenalty = profile.RepeatPenalty;
        PresencePenalty = profile.PresencePenalty;
        FrequencyPenalty = profile.FrequencyPenalty;
        string displayName = profileName == "Deterministic / Exact" ? "Deterministic" : profileName;
        _setStatus($"Applied '{displayName}' profile");
    }

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        Temperature = settings.Temperature;
        TopP = settings.TopP;
        MaxTokens = settings.MaxTokens;
        GpuLayerCount = settings.GpuLayerCount;
        ContextSize = settings.ContextSize;

        RebuildPromptPresets();

        SystemPrompt = settings.SystemPrompt;
        RepeatPenalty = settings.RepeatPenalty;
        PresencePenalty = settings.PresencePenalty;
        FrequencyPenalty = settings.FrequencyPenalty;
        TopK = settings.TopK;
        Seed = settings.Seed;
        RagChunkSize = settings.RagChunkSize;
        RagOverlap = settings.RagOverlap;
        SpeechRate = settings.SpeechRate;
        SelectedVoiceName = settings.SelectedVoiceName;

        if (string.IsNullOrEmpty(SelectedVoiceName) && _speechService.AvailableVoices.Count > 0)
        {
            SelectedVoiceName = _speechService.AvailableVoices.FirstOrDefault();
        }

        if (!string.IsNullOrEmpty(settings.Theme))
        {
            _themeService.ApplyTheme(settings.Theme);
        }
    }

    public void UpdateSettingsFromUI()
    {
        _settings.Temperature = Temperature;
        _settings.TopP = TopP;
        _settings.MaxTokens = MaxTokens;
        _settings.GpuLayerCount = GpuLayerCount;
        _settings.ContextSize = ContextSize;
        _settings.SystemPrompt = SystemPrompt;
        _settings.RepeatPenalty = RepeatPenalty;
        _settings.PresencePenalty = PresencePenalty;
        _settings.FrequencyPenalty = FrequencyPenalty;
        _settings.TopK = TopK;
        _settings.Seed = Seed;
        _settings.RagChunkSize = RagChunkSize;
        _settings.RagOverlap = RagOverlap;
        _settings.SpeechRate = SpeechRate;
        _settings.SelectedVoiceName = SelectedVoiceName;
        _settings.Theme = _themeService.CurrentTheme;
    }

    public void RebuildPromptPresets()
    {
        var previousSelection = SelectedPreset;
        PromptPresets.Clear();
        foreach (var preset in AppConstants.SystemPromptPresets.Keys)
        {
            PromptPresets.Add(preset);
        }
        if (_settings.CustomSystemPrompts != null)
        {
            foreach (var preset in _settings.CustomSystemPrompts.Keys)
            {
                PromptPresets.Add(preset);
            }
        }

        if (previousSelection != null && PromptPresets.Contains(previousSelection))
        {
            SelectedPreset = previousSelection;
        }
    }

    public void SaveCustomPreset()
    {
        if (string.IsNullOrWhiteSpace(SystemPrompt))
        {
            _dialogService.ShowErrorDialog("Cannot save an empty system prompt.");
            return;
        }

        string? presetName = _dialogService.ShowPromptInputDialog("Save System Prompt Preset", "Enter preset name:");
        if (string.IsNullOrEmpty(presetName)) return;

        if (AppConstants.SystemPromptPresets.ContainsKey(presetName))
        {
            _dialogService.ShowErrorDialog($"'{presetName}' is a read-only default preset and cannot be overwritten.");
            return;
        }

        if (_settingsService.AddCustomPreset(presetName, SystemPrompt))
        {
            _ = _saveAllAsync();
            RebuildPromptPresets();
            SelectedPreset = presetName;
            _setStatus($"Saved preset '{presetName}'.");
        }
    }

    public void DeleteCustomPreset()
    {
        if (string.IsNullOrEmpty(SelectedPreset)) return;

        if (AppConstants.SystemPromptPresets.ContainsKey(SelectedPreset))
        {
            _dialogService.ShowErrorDialog("Default presets cannot be deleted.");
            return;
        }

        var name = SelectedPreset;
        if (_settingsService.DeleteCustomPreset(name))
        {
            _ = _saveAllAsync();
            RebuildPromptPresets();
            SelectedPreset = null;
            _setStatus($"Deleted preset '{name}'.");
        }
    }

    public void ResetToDefaults()
    {
        _settings = _settingsService.ResetToDefaults(_settings);
        ApplySettings(_settings);
        _ = _saveAllAsync();
        _setStatus("Settings reset to defaults");
    }
}
