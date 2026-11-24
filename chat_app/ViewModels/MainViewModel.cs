using LLama.Common;
using LlamaChatApp.Commands;
using LlamaChatApp.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace LlamaChatApp.ViewModels;

public class MainViewModel : ViewModelBase, IDisposable
{
    #region Injected Services
    private readonly ILLamaService _llamaService;
    private readonly IPdfService _pdfService;
    private readonly IDialogService _dialogService;
    private readonly IRagService _ragService;
    private readonly ISettingsService _settingsService;
    private readonly IConversationStorageService _storageService;
    private readonly IAnalyticsService _analyticsService;
    private readonly ISpeechService _speechService;
    private readonly IThemeService _themeService;
    #endregion

    #region Private Fields
    private CancellationTokenSource? _cts;
    private AppSettings _settings = new AppSettings();
    private string? _lastTokenizedInput;
    private int _lastTokenCount;
    private bool _lastTokenCountModelLoaded;
    private string _lastTokenCountModelPath = string.Empty;
    private bool _showInspector;
    private string? _selectedPreset;
    private string _selectedInspectorTab = "RAG";
    private readonly ObservableCollection<ChatMessage> _fallbackMessages = new ObservableCollection<ChatMessage>();
    private string _selectedInferenceProfile = "Custom";
    #endregion

    #region UI Properties
    private string _modelName = "No Model Loaded";
    public string ModelName
    {
        get => _modelName;
        set { _modelName = value; OnPropertyChanged(); }
    }

    private bool _isModelLoaded;
    public bool IsModelLoaded
    {
        get => _isModelLoaded;
        set { _isModelLoaded = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsIdle)); CommandManager.InvalidateRequerySuggested(); }
    }

    private bool _isGenerating;
    public bool IsGenerating
    {
        get => _isGenerating;
        set { _isGenerating = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsIdle)); CommandManager.InvalidateRequerySuggested(); }
    }

    public bool IsIdle => IsModelLoaded && !IsGenerating;

    private AppLoadingState _loadingState = AppLoadingState.Idle;
    public AppLoadingState LoadingState
    {
        get => _loadingState;
        set { _loadingState = value; OnPropertyChanged(); }
    }

    private string _statusMessage = string.Empty;
    public string StatusMessage
    {
        get => _statusMessage;
        set { _statusMessage = value; OnPropertyChanged(); }
    }

    private double _tps;
    public double TPS
    {
        get => _tps;
        set { _tps = value; OnPropertyChanged(); }
    }

    private string _userInputText = string.Empty;
    public string UserInputText
    {
        get => _userInputText;
        set
        {
            if (_userInputText != value)
            {
                _userInputText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(UserInputTokenCount));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public int UserInputTokenCount
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_userInputText)) return 0;
            // The binding re-evaluates this getter far more often than the text
            // changes; cache the last result to avoid a native tokenize per query.
            // The model identity is part of the key: estimates made while
            // unloaded (or under a different model) must never go stale.
            bool loaded = _llamaService.IsModelLoaded;
            string modelPath = loaded ? _llamaService.ModelPath : string.Empty;
            if (_userInputText.Equals(_lastTokenizedInput, StringComparison.Ordinal) &&
                loaded == _lastTokenCountModelLoaded &&
                string.Equals(modelPath, _lastTokenCountModelPath, StringComparison.Ordinal))
            {
                return _lastTokenCount;
            }
            int count = loaded
                ? _llamaService.CountTokens(_userInputText)
                : _userInputText.Length / 4;
            _lastTokenizedInput = _userInputText;
            _lastTokenCount = count;
            _lastTokenCountModelLoaded = loaded;
            _lastTokenCountModelPath = modelPath;
            return count;
        }
    }

    public ObservableCollection<ChatConversation> Conversations { get; } = new ObservableCollection<ChatConversation>();

    private ChatConversation? _currentConversation;
    public ChatConversation? CurrentConversation
    {
        get => _currentConversation;
        set
        {
            if (_currentConversation != value)
            {
                _currentConversation = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ChatMessages));
                CommandManager.InvalidateRequerySuggested();

                if (_currentConversation != null && IsModelLoaded)
                {
                    RestoreContextFromConversation(_currentConversation);
                    UpdateContextUsage();
                }
            }
        }
    }

    public ObservableCollection<ChatMessage> ChatMessages => CurrentConversation?.Messages ?? _fallbackMessages;

    private string _contextUsageString = "0 / 0";
    public string ContextUsageString
    {
        get => _contextUsageString;
        set { _contextUsageString = value; OnPropertyChanged(); }
    }

    private Brush _contextUsageBrush = Brushes.Gray;
    public Brush ContextUsageBrush
    {
        get => _contextUsageBrush;
        set { _contextUsageBrush = value; OnPropertyChanged(); }
    }

    private string _conversationSearchText = string.Empty;
    public string ConversationSearchText
    {
        get => _conversationSearchText;
        set
        {
            if (_conversationSearchText != value)
            {
                _conversationSearchText = value;
                OnPropertyChanged();
                System.Windows.Data.CollectionViewSource.GetDefaultView(Conversations).Refresh();
            }
        }
    }

    public List<string> TemplateNames { get; } = new List<string> { "-- Prompt Library --" }.Concat(AppConstants.PromptTemplates.Keys).ToList();

    private string _selectedTemplate = "-- Prompt Library --";
    public string SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (_selectedTemplate != value)
            {
                _selectedTemplate = value;
                OnPropertyChanged();

                if (_selectedTemplate != null && _selectedTemplate != "-- Prompt Library --" && AppConstants.PromptTemplates.TryGetValue(_selectedTemplate, out var templateText))
                {
                    if (string.IsNullOrWhiteSpace(UserInputText))
                    {
                        UserInputText = templateText;
                    }
                    else
                    {
                        UserInputText += Environment.NewLine + Environment.NewLine + templateText;
                    }
                }

                Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                {
                    _selectedTemplate = "-- Prompt Library --";
                    OnPropertyChanged(nameof(SelectedTemplate));
                }));
            }
        }
    }

    public bool ShowInspector
    {
        get => _showInspector;
        set { _showInspector = value; OnPropertyChanged(); }
    }

    public ObservableCollection<RagSnippet> RetrievedSnippets { get; } = new ObservableCollection<RagSnippet>();
    public bool HasRetrievedSnippets => RetrievedSnippets.Count > 0;

    public ObservableCollection<string> PromptPresets { get; } = new ObservableCollection<string>();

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

    public List<string> InferenceProfiles { get; } = new List<string> { "Custom" }.Concat(AppConstants.InferenceProfiles.Keys).ToList();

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

    public IReadOnlyList<string> AvailableVoices => _speechService.AvailableVoices;
    public bool IsDictationAvailable => _speechService.IsDictationAvailable;
    public bool IsDictating => _speechService.IsDictating;

    public string SelectedInspectorTab
    {
        get => _selectedInspectorTab;
        set { _selectedInspectorTab = value; OnPropertyChanged(); }
    }

    public int LifetimeTotalTokens => _analyticsService.LifetimeTotalTokens;
    public double LifetimeTotalSeconds => _analyticsService.LifetimeTotalSeconds;
    public double LifetimeAverageTps => _analyticsService.LifetimeAverageTps;
    public double LifetimeMaxTps => _analyticsService.LifetimeMaxTps;
    public int LifetimeTotalRuns => _analyticsService.LifetimeTotalRuns;
    public IReadOnlyList<GenerationMetricEntry> AnalyticsLogs => _analyticsService.AnalyticsLogs;
    public IEnumerable<GenerationMetricEntry> RecentAnalyticsLogs => _analyticsService.RecentAnalyticsLogs;
    #endregion

    #region Settings Properties
    private double _temperature;
    public double Temperature { get => _temperature; set { _temperature = value; OnPropertyChanged(); } }

    private double _topP;
    public double TopP { get => _topP; set { _topP = value; OnPropertyChanged(); } }

    private int _maxTokens;
    public int MaxTokens { get => _maxTokens; set { _maxTokens = value; OnPropertyChanged(); } }

    private int _gpuLayerCount;
    public int GpuLayerCount { get => _gpuLayerCount; set { _gpuLayerCount = value; OnPropertyChanged(); } }

    private int _contextSize;
    public int ContextSize { get => _contextSize; set { _contextSize = value; OnPropertyChanged(); } }

    private double _repeatPenalty;
    public double RepeatPenalty { get => _repeatPenalty; set { _repeatPenalty = value; OnPropertyChanged(); } }

    private double _presencePenalty;
    public double PresencePenalty { get => _presencePenalty; set { _presencePenalty = value; OnPropertyChanged(); } }

    private double _frequencyPenalty;
    public double FrequencyPenalty { get => _frequencyPenalty; set { _frequencyPenalty = value; OnPropertyChanged(); } }

    private int _topK;
    public int TopK { get => _topK; set { _topK = value; OnPropertyChanged(); } }

    private int _seed;
    public int Seed { get => _seed; set { _seed = value; OnPropertyChanged(); } }

    private string _systemPrompt = string.Empty;

    /// <summary>Built-in prompt text → preset name, built once (built-ins never change at runtime).</summary>
    private static readonly Dictionary<string, string> _builtinPromptNameByText =
        AppConstants.SystemPromptPresets.ToDictionary(kvp => kvp.Value, kvp => kvp.Key);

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
                    // Custom presets are user-editable at runtime, so scan them live.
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
                else
                {
                    if (_selectedPreset != null)
                    {
                        _selectedPreset = null;
                        OnPropertyChanged(nameof(SelectedPreset));
                        OnPropertyChanged(nameof(IsCustomPresetSelected));
                    }
                }
            }
        }
    }

    private int _ragChunkSize;
    public int RagChunkSize { get => _ragChunkSize; set { _ragChunkSize = value; OnPropertyChanged(); } }

    private int _ragOverlap;
    public int RagOverlap { get => _ragOverlap; set { _ragOverlap = value; OnPropertyChanged(); } }

    private double _speechRate;
    public double SpeechRate
    {
        get => _speechRate;
        set
        {
            _speechRate = value;
            OnPropertyChanged();
            _speechService.SetRate(value);
        }
    }

    private string? _selectedVoiceName;
    public string? SelectedVoiceName
    {
        get => _selectedVoiceName;
        set
        {
            _selectedVoiceName = value;
            OnPropertyChanged();
            _speechService.SetVoice(value);
        }
    }
    #endregion

    #region Commands
    public ICommand LoadSettingsCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand LoadModelCommand { get; }
    public ICommand SendMessageCommand { get; }
    public ICommand StopGenerationCommand { get; }
    public ICommand ClearChatCommand { get; }
    public ICommand ExitCommand { get; }

    public ICommand NewConversationCommand { get; }
    public ICommand CloseConversationCommand { get; }
    public ICommand RenameConversationCommand { get; }
    public ICommand CloneConversationCommand { get; }
    public ICommand SelectConversationCommand { get; }
    public ICommand SwitchToLightThemeCommand { get; }
    public ICommand SwitchToDarkThemeCommand { get; }
    public ICommand ExportConversationCommand { get; }
    public ICommand ImportConversationCommand { get; }
    public ICommand RegenerateResponseCommand { get; }
    public ICommand MessageEditedCommand { get; }
    public ICommand DeleteMessageCommand { get; }
    public ICommand CopyMessageCommand { get; }
    public ICommand CopyCodeCommand { get; }
    public ICommand AttachPdfCommand { get; }
    public ICommand DeleteDocumentCommand { get; }
    public ICommand UnloadModelCommand { get; }
    public ICommand ReloadModelCommand { get; }
    public ICommand ToggleInspectorCommand { get; }
    public ICommand ForkChatCommand { get; }
    public ICommand PurgeCacheCommand { get; }
    public ICommand SpeakMessageCommand { get; }
    public ICommand StopSpeakingCommand { get; }
    public ICommand SaveCustomPresetCommand { get; }
    public ICommand DeleteCustomPresetCommand { get; }
    public ICommand ExportConversationMarkdownCommand { get; }
    public ICommand CopySnippetCommand { get; }
    public ICommand ToggleDictationCommand { get; }
    public ICommand SwitchInspectorTabCommand { get; }
    public ICommand ResetSettingsCommand { get; }
    public ICommand ClearAnalyticsCommand { get; }
    #endregion

    public MainViewModel(
        ILLamaService llamaService,
        IPdfService pdfService,
        IDialogService dialogService,
        IRagService ragService,
        ISettingsService settingsService,
        IConversationStorageService storageService,
        IAnalyticsService analyticsService,
        ISpeechService speechService,
        IThemeService themeService)
    {
        _llamaService = llamaService;
        _pdfService = pdfService;
        _dialogService = dialogService;
        _ragService = ragService;
        _settingsService = settingsService;
        _storageService = storageService;
        _analyticsService = analyticsService;
        _speechService = speechService;
        _themeService = themeService;

        _speechService.SpeechRecognized += OnSpeechRecognized;

        LoadSettingsCommand = new AsyncRelayCommand(async _ => await LoadAppSettingsAsync());
        SaveSettingsCommand = new AsyncRelayCommand(async _ => await SaveAppSettingsAsync());
        LoadModelCommand = new AsyncRelayCommand(async _ => await ExecuteLoadModelAsync(), _ => !IsGenerating);
        UnloadModelCommand = new RelayCommand(_ => ExecuteUnloadModel(), _ => IsModelLoaded && !IsGenerating);
        ReloadModelCommand = new AsyncRelayCommand(async _ => await ExecuteReloadModelAsync(), _ => !IsGenerating);
        SendMessageCommand = new AsyncRelayCommand(async _ => await HandleUserPrompt(), _ => IsIdle && !string.IsNullOrWhiteSpace(UserInputText));
        StopGenerationCommand = new RelayCommand(_ => CancelGeneration(), _ => IsGenerating);
        ClearChatCommand = new RelayCommand(_ => ExecuteClearChat(), _ => IsModelLoaded && IsIdle);
        ExitCommand = new RelayCommand(_ => { Dispose(); Application.Current?.Shutdown(); });

        NewConversationCommand = new RelayCommand(_ => CreateNewConversation());
        CloseConversationCommand = new RelayCommand(obj => CloseConversation(obj as ChatConversation), obj => obj is ChatConversation);
        SelectConversationCommand = new RelayCommand(obj => CurrentConversation = obj as ChatConversation, obj => obj is ChatConversation);
        RenameConversationCommand = new RelayCommand(obj => RenameConversation(obj as ChatConversation ?? CurrentConversation));
        CloneConversationCommand = new RelayCommand(obj => CloneConversation(obj as ChatConversation ?? CurrentConversation), _ => IsIdle);
        PurgeCacheCommand = new RelayCommand(_ => PurgeCurrentCache(), _ => IsIdle && IsModelLoaded);

        SwitchToLightThemeCommand = new RelayCommand(_ => { _themeService.SwitchToLightTheme(); _settings.Theme = "Light"; _ = SaveAppSettingsAsync(); });
        SwitchToDarkThemeCommand = new RelayCommand(_ => { _themeService.SwitchToDarkTheme(); _settings.Theme = "Dark"; _ = SaveAppSettingsAsync(); });
        ExportConversationCommand = new AsyncRelayCommand(async _ => await ExportConversationAsync(), _ => CurrentConversation != null);
        ImportConversationCommand = new AsyncRelayCommand(async _ => await ImportConversationAsync());
        RegenerateResponseCommand = new AsyncRelayCommand(async obj => await RegenerateResponse(obj), _ => IsIdle && IsModelLoaded && ChatMessages.Count > 0);
        MessageEditedCommand = new RelayCommand(_ =>
        {
            if (CurrentConversation != null && IsModelLoaded)
            {
                InvalidateCurrentCache();
                RestoreContextFromConversation(CurrentConversation);
            }
        }, _ => IsIdle && IsModelLoaded);

        DeleteMessageCommand = new RelayCommand(obj =>
        {
            if (obj is ChatMessage msg && ChatMessages.Contains(msg))
            {
                ChatMessages.Remove(msg);
                if (CurrentConversation != null && IsModelLoaded)
                {
                    InvalidateCurrentCache();
                    RestoreContextFromConversation(CurrentConversation);
                }
            }
        }, _ => IsIdle);

        CopyMessageCommand = new RelayCommand(obj =>
        {
            if (obj is ChatMessage msg && !string.IsNullOrEmpty(msg.Text))
            {
                try { Clipboard.SetText(msg.Text); } catch { }
            }
        });

        CopyCodeCommand = new RelayCommand(obj =>
        {
            if (obj is string code && !string.IsNullOrEmpty(code))
            {
                try
                {
                    Clipboard.SetText(code);
                    StatusMessage = "Code copied to clipboard";
                }
                catch { }
            }
        });

        AttachPdfCommand = new AsyncRelayCommand(async _ => await ExecuteAttachDocumentAsync(), _ => IsIdle);

        DeleteDocumentCommand = new RelayCommand(obj =>
        {
            if (obj is AttachedDocument doc && CurrentConversation != null && CurrentConversation.AttachedDocuments.Contains(doc))
            {
                CurrentConversation.AttachedDocuments.Remove(doc);
                InvalidateCurrentCache();
                _storageService.DeleteDocumentOffload(doc.Id);
                StatusMessage = $"Removed document: {doc.FileName}";
            }
        });

        ToggleInspectorCommand = new RelayCommand(_ => ShowInspector = !ShowInspector);
        ForkChatCommand = new RelayCommand(obj => ForkChat(obj as ChatMessage), obj => obj is ChatMessage && IsIdle);
        SpeakMessageCommand = new RelayCommand(obj => _speechService.Speak(obj as string ?? string.Empty, SpeechRate, SelectedVoiceName), _ => _speechService.IsTtsAvailable);
        StopSpeakingCommand = new RelayCommand(_ => _speechService.StopSpeaking(), _ => _speechService.IsTtsAvailable);
        SaveCustomPresetCommand = new RelayCommand(_ => SaveCustomPreset(), _ => IsIdle);
        DeleteCustomPresetCommand = new RelayCommand(_ => DeleteCustomPreset(), _ => IsCustomPresetSelected && IsIdle);
        ExportConversationMarkdownCommand = new AsyncRelayCommand(async _ => await ExportConversationMarkdownAsync(), _ => CurrentConversation != null);
        CopySnippetCommand = new RelayCommand(obj =>
        {
            if (obj is string text && !string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                    StatusMessage = "Snippet copied to clipboard";
                }
                catch { }
            }
        });

        ToggleDictationCommand = new RelayCommand(_ =>
        {
            _speechService.ToggleDictation();
            OnPropertyChanged(nameof(IsDictating));
            StatusMessage = _speechService.IsDictating ? "Listening... Speak now." : "Dictation stopped.";
        }, _ => IsIdle && IsDictationAvailable);

        SwitchInspectorTabCommand = new RelayCommand(tab => SelectedInspectorTab = tab as string ?? "RAG");
        ResetSettingsCommand = new RelayCommand(_ => ResetSettingsToDefault());
        ClearAnalyticsCommand = new RelayCommand(_ => ClearAnalyticsLogs());

        _ = _analyticsService.LoadAnalyticsAsync();

        var conversationsView = System.Windows.Data.CollectionViewSource.GetDefaultView(Conversations);
        if (conversationsView != null)
        {
            conversationsView.Filter = FilterConversations;
        }

        var conv = new ChatConversation { Title = AppConstants.FIRST_CONVERSATION_TITLE };
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = AppConstants.MESSAGE_WELCOME, AuthorBrush = Brushes.DarkSlateGray });
        Conversations.Add(conv);
        CurrentConversation = conv;
        UpdateContextUsage();
    }

    #region Core Methods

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
        StatusMessage = $"Applied '{displayName}' profile";
    }

    private void CloneConversation(ChatConversation? sourceConv)
    {
        if (sourceConv == null) return;

        var cloned = new ChatConversation
        {
            Title = $"{sourceConv.Title} (Copy)",
            LastUsedModelPath = sourceConv.LastUsedModelPath
        };

        foreach (var msg in sourceConv.Messages)
        {
            cloned.Messages.Add(CloneMessage(msg));
        }

        foreach (var doc in sourceConv.AttachedDocuments)
        {
            cloned.AttachedDocuments.Add(CloneAttachedDocumentWithOffload(doc));
        }

        Conversations.Add(cloned);
        CurrentConversation = cloned;
        _ = SaveAppSettingsAsync();
        StatusMessage = $"Duplicated chat '{sourceConv.Title}'.";
    }

    /// <summary>
    /// Copies a message for clone/fork. Metrics are only transferred when the
    /// source actually has them: ChatMessage.Metrics' setter forces
    /// HasMetrics=true, so unconditional assignment would fabricate metrics on
    /// plain user/system messages.
    /// </summary>
    private static ChatMessage CloneMessage(ChatMessage msg)
    {
        var clone = new ChatMessage
        {
            Author = msg.Author,
            AuthorBrush = msg.AuthorBrush,
            BubbleBackground = msg.BubbleBackground,
            Alignment = msg.Alignment,
            Timestamp = msg.Timestamp,
            Text = msg.Text
        };
        if (msg.HasMetrics)
        {
            clone.Metrics = msg.Metrics;
        }
        return clone;
    }

    /// <summary>
    /// Copies an attached document for clone/fork: fresh Id, same metadata and
    /// in-memory text, plus a copy of the offloaded text file so RAG keeps
    /// working after restart. Falls back to in-memory text when the file copy fails.
    /// </summary>
    private static AttachedDocument CloneAttachedDocumentWithOffload(AttachedDocument doc)
    {
        var newDoc = new AttachedDocument
        {
            FileName = doc.FileName,
            FullPath = doc.FullPath,
            FileSize = doc.FileSize,
            AttachedAt = doc.AttachedAt,
            ExtractedText = doc.ExtractedText
        };

        if (!string.IsNullOrEmpty(doc.ExtractedText))
        {
            try
            {
                string sourcePath = Path.Combine("Data", "Documents", $"{doc.Id}.txt");
                if (File.Exists(sourcePath))
                {
                    string destPath = Path.Combine("Data", "Documents", $"{newDoc.Id}.txt");
                    string? destDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                    File.Copy(sourcePath, destPath, overwrite: true);
                }
                else
                {
                    string destPath = Path.Combine("Data", "Documents", $"{newDoc.Id}.txt");
                    string? destDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                    File.WriteAllText(destPath, doc.ExtractedText);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to copy offloaded document: {ex.Message}");
            }
        }

        return newDoc;
    }

    private void PurgeCurrentCache()
    {
        if (CurrentConversation == null || !_llamaService.IsModelLoaded) return;

        InvalidateCurrentCache();
        try
        {
            _llamaService.InitializeSession(SystemPrompt);
            UpdateContextUsage();
            StatusMessage = "Session KV cache purged successfully.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Cache purge error: {ex.Message}";
        }
    }

    private async Task LoadAppSettingsAsync()
    {
        LoadingState = AppLoadingState.LoadingSettings;
        StatusMessage = "Loading settings...";

        try
        {
            _settings = await _settingsService.LoadSettingsAsync();
            ApplySettings(_settings);

            var loadedConvs = await _storageService.LoadConversationsAsync();
            if (loadedConvs != null && loadedConvs.Count > 0)
            {
                Conversations.Clear();
                foreach (var c in loadedConvs) Conversations.Add(c);
                CurrentConversation = Conversations.FirstOrDefault();
            }

            _storageService.PruneOldCacheFiles(7);

            if (!string.IsNullOrEmpty(_settings.LastModelPath) && File.Exists(_settings.LastModelPath))
            {
                await LoadModelAsync(_settings.LastModelPath);
            }
            else
            {
                EnsureDefaultConversation();
                StatusMessage = "Ready";
            }
        }
        catch (Exception ex)
        {
            // Startup must never leave the app without a usable conversation,
            // even if settings/conversation loading throws unexpectedly.
            System.Diagnostics.Debug.WriteLine($"Failed to load app settings: {ex}");
            EnsureDefaultConversation();
            StatusMessage = "Started with default settings (saved data could not be loaded)";
        }
        finally
        {
            LoadingState = AppLoadingState.Idle;
        }
    }

    private void ApplySettings(AppSettings settings)
    {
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

        if (string.IsNullOrEmpty(SelectedVoiceName) && AvailableVoices.Count > 0)
        {
            SelectedVoiceName = AvailableVoices.FirstOrDefault();
        }

        if (!string.IsNullOrEmpty(settings.Theme))
        {
            _themeService.ApplyTheme(settings.Theme);
        }
    }

    private async Task SaveAppSettingsAsync()
    {
        try
        {
            UpdateSettingsFromUI();
            await _settingsService.SaveSettingsAsync(_settings);
            await _storageService.SaveConversationsAsync(Conversations);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save settings: {ex.Message}");
        }
    }

    private void UpdateSettingsFromUI()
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

    private void EnsureDefaultConversation()
    {
        if (Conversations.Count == 0)
        {
            var conv = new ChatConversation { Title = AppConstants.FIRST_CONVERSATION_TITLE };
            conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = AppConstants.MESSAGE_WELCOME, AuthorBrush = Brushes.DarkSlateGray });
            Conversations.Add(conv);
            CurrentConversation = conv;
        }
        else if (CurrentConversation == null && Conversations.Count > 0)
        {
            CurrentConversation = Conversations[0];
        }
    }

    private async Task ExecuteLoadModelAsync()
    {
        var modelPath = _dialogService.ShowOpenFileDialog("GGUF Model Files (*.gguf)|*.gguf|All files (*.*)|*.*", "Select a Llama Model File");
        if (!string.IsNullOrEmpty(modelPath))
        {
            await LoadModelAsync(modelPath);
        }
    }

    private void ExecuteUnloadModel()
    {
        try
        {
            _llamaService.UnloadModel();
            IsModelLoaded = false;
            ModelName = "No Model Loaded";
            _settings.LastModelPath = null;

            StatusMessage = "Model unloaded";
            UpdateContextUsage();
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to unload model: {ex.Message}");
            StatusMessage = "Model unload failed";
        }
    }

    private async Task ExecuteReloadModelAsync()
    {
        string? path = _llamaService.IsModelLoaded ? _llamaService.ModelPath : _settings.LastModelPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _dialogService.ShowErrorDialog("No loaded or previously selected model to reload.");
            return;
        }

        await LoadModelAsync(path);
    }

    private async Task LoadModelAsync(string modelPath)
    {
        if (string.IsNullOrEmpty(modelPath)) return;

        if (ContextSize < 0)
        {
            _dialogService.ShowErrorDialog("Context Size cannot be negative.");
            return;
        }
        if (GpuLayerCount < 0)
        {
            _dialogService.ShowErrorDialog("GPU Layer Count cannot be negative.");
            return;
        }

        IsGenerating = true;
        IsModelLoaded = false;
        LoadingState = AppLoadingState.LoadingModel;
        StatusMessage = "Loading model...";

        try
        {
            var parameters = new ModelParams(modelPath)
            {
                ContextSize = (uint)ContextSize,
                GpuLayerCount = GpuLayerCount
            };

            await _llamaService.LoadModelAsync(modelPath, parameters);

            _settings.LastModelPath = modelPath;
            ModelName = _llamaService.ModelName;
            _llamaService.InitializeSession(SystemPrompt);

            IsModelLoaded = true;
            StatusMessage = $"Model ready: {ModelName}";
            UpdateContextUsage();
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to load model: {ex.Message}");
            ChatMessages.Add(new ChatMessage { Author = AppConstants.ROLE_ERROR, Text = string.Format(AppConstants.MESSAGE_LOAD_FAILED, ex.Message), AuthorBrush = Brushes.Red });
            ModelName = "Load Failed";
            _settings.LastModelPath = null;
            StatusMessage = "Model load failed";
        }
        finally
        {
            IsGenerating = false;
            LoadingState = AppLoadingState.Idle;
        }
    }

    private void CreateNewConversation()
    {
        var conv = new ChatConversation { Title = string.Format(AppConstants.DEFAULT_CONVERSATION_TITLE, Conversations.Count + 1) };
        Conversations.Add(conv);
        CurrentConversation = conv;
    }

    private void RenameConversation(ChatConversation? conv)
    {
        if (conv == null) return;
        string? newTitle = _dialogService.ShowPromptInputDialog("Rename Conversation", "Enter new conversation title:");
        if (!string.IsNullOrWhiteSpace(newTitle))
        {
            conv.Title = newTitle.Trim();
            _ = SaveAppSettingsAsync();
            StatusMessage = $"Conversation renamed to '{conv.Title}'.";
        }
    }

    private void CloseConversation(ChatConversation? conv)
    {
        if (conv == null) return;
        if (Conversations.Contains(conv))
        {
            foreach (var doc in conv.AttachedDocuments)
            {
                _storageService.DeleteDocumentOffload(doc.Id);
            }

            _storageService.InvalidateConversationCache(conv.Id);
            Conversations.Remove(conv);
            if (CurrentConversation == conv)
            {
                CurrentConversation = Conversations.Count > 0 ? Conversations[0] : null;
            }
        }
    }

    private void InvalidateCurrentCache()
    {
        if (CurrentConversation != null)
        {
            _storageService.InvalidateConversationCache(CurrentConversation.Id);
        }
    }

    private void ForkChat(ChatMessage? targetMsg)
    {
        if (targetMsg == null || CurrentConversation == null) return;

        int index = CurrentConversation.Messages.IndexOf(targetMsg);
        if (index < 0) return;

        var newConv = new ChatConversation
        {
            Title = $"{CurrentConversation.Title} (Fork)",
            LastUsedModelPath = CurrentConversation.LastUsedModelPath
        };

        for (int i = 0; i <= index; i++)
        {
            newConv.Messages.Add(CloneMessage(CurrentConversation.Messages[i]));
        }

        foreach (var doc in CurrentConversation.AttachedDocuments)
        {
            newConv.AttachedDocuments.Add(CloneAttachedDocumentWithOffload(doc));
        }

        Conversations.Add(newConv);
        CurrentConversation = newConv;
        _ = _storageService.SaveConversationsAsync(Conversations);
        StatusMessage = $"Forked conversation up to message {index + 1}.";
    }

    private async Task ExecuteAttachDocumentAsync()
    {
        if (CurrentConversation == null) return;

        var filename = _dialogService.ShowOpenFileDialog(
            "Supported Documents (*.pdf;*.txt;*.md;*.cs;*.py;*.js;*.ts;*.json;*.csv)|*.pdf;*.txt;*.md;*.cs;*.py;*.js;*.ts;*.json;*.csv|PDF Files (*.pdf)|*.pdf|Text Files (*.txt;*.md)|*.txt;*.md|All Files (*.*)|*.*", 
            "Select a Document or Code File to Attach");

        if (string.IsNullOrEmpty(filename)) return;

        string ext = Path.GetExtension(filename).ToLowerInvariant();

        if (ext == ".pdf")
        {
            LoadingState = AppLoadingState.Generating;
            StatusMessage = "Reading PDF page count...";
            int pageCount;
            try
            {
                pageCount = await _pdfService.GetPageCountAsync(filename);
            }
            catch (Exception ex)
            {
                _dialogService.ShowErrorDialog($"Failed to read PDF page count: {ex.Message}");
                LoadingState = AppLoadingState.Idle;
                return;
            }

            if (pageCount <= 0)
            {
                _dialogService.ShowErrorDialog("Selected file has no pages or is invalid.");
                LoadingState = AppLoadingState.Idle;
                return;
            }

            var importResult = _dialogService.ShowPdfImportDialog(filename, pageCount);
            if (!importResult.Success)
            {
                StatusMessage = "PDF import cancelled.";
                LoadingState = AppLoadingState.Idle;
                return;
            }

            LoadingState = AppLoadingState.Generating;
            StatusMessage = $"Extracting text from PDF (Pages {importResult.StartPage}-{importResult.EndPage})...";
            try
            {
                string text = importResult.ImportAll
                    ? await _pdfService.ExtractTextAsync(filename)
                    : await _pdfService.ExtractTextAsync(filename, importResult.StartPage, importResult.EndPage);

                await AttachExtractedTextDocument(filename, text, importResult.ImportAll ? "All Pages" : $"Pages {importResult.StartPage}-{importResult.EndPage}");
            }
            catch (Exception ex)
            {
                _dialogService.ShowErrorDialog($"Failed to read PDF: {ex.Message}");
                StatusMessage = "PDF read failed.";
            }
            finally
            {
                LoadingState = AppLoadingState.Idle;
            }
        }
        else
        {
            LoadingState = AppLoadingState.Generating;
            StatusMessage = $"Reading {Path.GetFileName(filename)}...";
            try
            {
                string text = await _ragService.ExtractDocumentTextAsync(filename);
                await AttachExtractedTextDocument(filename, text, $"{text.Length} chars");
            }
            catch (Exception ex)
            {
                _dialogService.ShowErrorDialog($"Failed to read file: {ex.Message}");
                StatusMessage = "File read failed.";
            }
            finally
            {
                LoadingState = AppLoadingState.Idle;
            }
        }
    }

    private async Task AttachExtractedTextDocument(string filename, string text, string detailsLabel)
    {
        if (CurrentConversation == null) return;

        if (!string.IsNullOrWhiteSpace(text))
        {
            var doc = new AttachedDocument
            {
                FileName = Path.GetFileName(filename),
                FullPath = filename,
                ExtractedText = text,
                FileSize = new FileInfo(filename).Length
            };

            try
            {
                string docDir = Path.Combine("Data", "Documents");
                Directory.CreateDirectory(docDir);
                string docPath = Path.Combine(docDir, $"{doc.Id}.txt");
                await AtomicFileHelper.WriteAllTextAtomicAsync(docPath, text).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to offload document text: {ex.Message}");
            }

            CurrentConversation.AttachedDocuments.Add(doc);

            var msg = new ChatMessage
            {
                Author = AppConstants.ROLE_SYSTEM,
                Text = $"📎 Attached Document: **{doc.FileName}** ({detailsLabel})",
                AuthorBrush = Brushes.DarkSlateGray
            };
            ChatMessages.Add(msg);
            StatusMessage = $"Document '{doc.FileName}' attached ({detailsLabel}).";
            InvalidateCurrentCache();
        }
        else
        {
            StatusMessage = "Document was empty or could not be read.";
        }
    }

    private void ExecuteClearChat()
    {
        if (CurrentConversation == null) return;

        CurrentConversation.Messages.Clear();
        CurrentConversation.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = AppConstants.MESSAGE_CHAT_CLEARED, AuthorBrush = Brushes.DarkSlateGray });
        InvalidateCurrentCache();

        try
        {
            _llamaService.InitializeSession(SystemPrompt);
            StatusMessage = "Chat cleared";
        }
        catch (Exception ex)
        {
            StatusMessage = "Error clearing chat";
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private async Task RegenerateResponse(object? parameter = null)
    {
        if (CurrentConversation == null) return;

        ChatMessage? targetMessage = parameter as ChatMessage ?? ChatMessages.LastOrDefault();
        if (targetMessage == null) return;

        string prompt;

        if (targetMessage.Author == AppConstants.ROLE_ASSISTANT)
        {
            int index = ChatMessages.IndexOf(targetMessage);
            if (index <= 0) return;

            var userMsg = ChatMessages[index - 1];
            if (userMsg.Author != AppConstants.ROLE_USER) return;

            prompt = userMsg.Text;
            while (ChatMessages.Count > index) ChatMessages.RemoveAt(ChatMessages.Count - 1);
            ChatMessages.Remove(userMsg);
        }
        else if (targetMessage.Author == AppConstants.ROLE_USER)
        {
            int index = ChatMessages.IndexOf(targetMessage);
            if (index == -1) return;

            prompt = targetMessage.Text;
            while (ChatMessages.Count > index + 1) ChatMessages.RemoveAt(ChatMessages.Count - 1);
            ChatMessages.Remove(targetMessage);
        }
        else return;

        InvalidateCurrentCache();
        RestoreContextFromConversation(CurrentConversation);
        await HandleUserPrompt(prompt);
    }

    private void RestoreContextFromConversation(ChatConversation conversation)
    {
        if (!_llamaService.IsModelLoaded) return;

        try
        {
            string cachePath = Path.Combine("Data", "Cache", $"{conversation.Id}.bin");

            int estimatedTokens = _llamaService.CountTokens(SystemPrompt);
            foreach (var m in conversation.Messages)
            {
                if (m.Author == AppConstants.ROLE_USER || m.Author == AppConstants.ROLE_ASSISTANT)
                {
                    estimatedTokens += _llamaService.CountTokens(m.Text);
                }
            }

            int limit = _llamaService.IsModelLoaded ? _llamaService.ContextSize : ContextSize;
            if (limit <= 0) limit = AppConstants.DEFAULT_CONTEXT_SIZE;

            if (estimatedTokens < (limit - MaxTokens - 200) &&
                conversation.LastUsedModelPath == _llamaService.ModelPath &&
                File.Exists(cachePath))
            {
                try
                {
                    var cachedHistory = GetPrunedHistory(conversation);
                    _llamaService.LoadState(cachePath, SystemPrompt, cachedHistory);
                    StatusMessage = "Context restored from KV cache (Instant)";
                    UpdateContextUsage();
                    return;
                }
                catch
                {
                    InvalidateCurrentCache();
                }
            }

            var history = GetPrunedHistory(conversation);
            _llamaService.RestoreSession(SystemPrompt, history);
            StatusMessage = "Context restored from history (Replayed)";
            UpdateContextUsage();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error restoring context: {ex}");
            StatusMessage = "Context restore error";
        }
    }

    private IEnumerable<(string Author, string Text)> GetPrunedHistory(ChatConversation conversation, int newPromptTokens = 0)
    {
        var history = new List<(string Author, string Text)>();
        if (conversation == null) return history;

        int limit = _llamaService.IsModelLoaded ? _llamaService.ContextSize : ContextSize;
        if (limit <= 0) limit = AppConstants.DEFAULT_CONTEXT_SIZE;

        int systemPromptTokens = _llamaService.CountTokens(SystemPrompt);
        int maxAllowedTokens = limit - MaxTokens - 200;
        if (maxAllowedTokens < 150) maxAllowedTokens = 150;

        int currentTotal = systemPromptTokens + newPromptTokens;

        var lastRagContextMsg = conversation.Messages
            .LastOrDefault(m => m.Author == AppConstants.ROLE_SYSTEM && m.Text.StartsWith("[System Context", StringComparison.OrdinalIgnoreCase));

        var messages = conversation.Messages
            .Where(m => m.Author == AppConstants.ROLE_USER ||
                        m.Author == AppConstants.ROLE_ASSISTANT ||
                        m == lastRagContextMsg)
            .ToList();

        for (int i = messages.Count - 1; i >= 0; i--)
        {
            var m = messages[i];
            int tokens = _llamaService.CountTokens(m.Text);
            if (currentTotal + tokens > maxAllowedTokens)
            {
                break;
            }
            history.Insert(0, (m.Author, m.Text));
            currentTotal += tokens;
        }

        return history;
    }

    public void UpdateContextUsage()
    {
        int limit = _llamaService.IsModelLoaded ? _llamaService.ContextSize : ContextSize;
        if (limit <= 0) limit = AppConstants.DEFAULT_CONTEXT_SIZE;

        if (!_llamaService.IsModelLoaded)
        {
            SetContextUsageUI($"0 / {limit}", Brushes.Gray);
            return;
        }

        int count = _llamaService.CountTokens(SystemPrompt);
        if (CurrentConversation != null)
        {
            foreach (var m in CurrentConversation.Messages)
            {
                if (m.Author == AppConstants.ROLE_USER ||
                    m.Author == AppConstants.ROLE_ASSISTANT ||
                    (m.Author == AppConstants.ROLE_SYSTEM && m.Text.StartsWith("[System Context", StringComparison.OrdinalIgnoreCase)))
                {
                    count += _llamaService.CountTokens(m.Text);
                }
            }
        }

        string usageText = $"{count} / {limit}";
        SolidColorBrush usageBrush = count > limit * 0.9
            ? new SolidColorBrush(Color.FromRgb(220, 53, 69))
            : count > limit * 0.7
                ? new SolidColorBrush(Color.FromRgb(253, 126, 20))
                : new SolidColorBrush(Color.FromRgb(40, 167, 69));

        usageBrush.Freeze();
        SetContextUsageUI(usageText, usageBrush);
    }

    private void SetContextUsageUI(string text, Brush brush)
    {
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                ContextUsageString = text;
                ContextUsageBrush = brush;
            });
        }
        else
        {
            ContextUsageString = text;
            ContextUsageBrush = brush;
        }
    }

    private async Task HandleUserPrompt(string? promptOverride = null)
    {
        var prompt = promptOverride ?? UserInputText;
        if (string.IsNullOrWhiteSpace(prompt)) return;

        var currentConv = CurrentConversation;
        if (currentConv == null) return;

        if (currentConv.Title == AppConstants.FIRST_CONVERSATION_TITLE ||
            currentConv.Title.StartsWith("Conversation ", StringComparison.OrdinalIgnoreCase))
        {
            string cleanPrompt = prompt.Trim().Replace('\r', ' ').Replace('\n', ' ');
            currentConv.Title = cleanPrompt.Length > 25 ? cleanPrompt.Substring(0, 22).Trim() + "..." : cleanPrompt;
        }

        // Only consume the input box when it is the prompt source; a
        // regenerate replays an earlier message and must preserve any draft.
        if (promptOverride == null)
        {
            UserInputText = string.Empty;
        }
        IsGenerating = true;
        LoadingState = AppLoadingState.Generating;
        StatusMessage = "Retrieving context and generating...";

        // RAG retrieval
        var (contextText, snippets) = await _ragService.RetrieveRelevantContextAsync(
            prompt,
            currentConv.AttachedDocuments,
            RagChunkSize,
            RagOverlap);

        RetrievedSnippets.Clear();
        foreach (var s in snippets) RetrievedSnippets.Add(s);
        OnPropertyChanged(nameof(HasRetrievedSnippets));

        if (!string.IsNullOrEmpty(contextText))
        {
            // Drop stale injected context so the visible transcript, token
            // accounting, and replayed history never accumulate duplicates.
            for (int i = ChatMessages.Count - 1; i >= 0; i--)
            {
                var existing = ChatMessages[i];
                if (existing.Author == AppConstants.ROLE_SYSTEM &&
                    existing.Text.StartsWith("[System Context", StringComparison.OrdinalIgnoreCase))
                {
                    ChatMessages.RemoveAt(i);
                }
            }

            var contextMessage = new ChatMessage
            {
                Author = AppConstants.ROLE_SYSTEM,
                Text = $"[System Context from Documents]\n{contextText}",
                AuthorBrush = Brushes.Gray
            };

            ChatMessages.Add(contextMessage);
            InvalidateCurrentCache();
            RestoreContextFromConversation(currentConv);
        }

        var userMessage = new ChatMessage
        {
            Author = AppConstants.ROLE_USER,
            Text = prompt,
            Alignment = HorizontalAlignment.Right,
            AuthorBrush = Brushes.DodgerBlue,
            BubbleBackground = new SolidColorBrush(Color.FromRgb(AppConstants.Colors.USER_R, AppConstants.Colors.USER_G, AppConstants.Colors.USER_B))
        };
        ChatMessages.Add(userMessage);

        var assistantMessage = new ChatMessage
        {
            Author = AppConstants.ROLE_ASSISTANT,
            Text = "▍",
            Alignment = HorizontalAlignment.Left,
            AuthorBrush = Brushes.DarkGreen,
            BubbleBackground = new SolidColorBrush(Color.FromRgb(AppConstants.Colors.ASSISTANT_R, AppConstants.Colors.ASSISTANT_G, AppConstants.Colors.ASSISTANT_B))
        };
        ChatMessages.Add(assistantMessage);

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var generationCts = _cts;
        bool firstToken = true;
        TPS = 0;

        try
        {
            await Task.Run(async () =>
            {
                var pipeline = new LLama.Sampling.DefaultSamplingPipeline
                {
                    Temperature = (float)Temperature,
                    TopP = (float)TopP,
                    TopK = TopK,
                    RepeatPenalty = (float)RepeatPenalty,
                    PresencePenalty = (float)PresencePenalty,
                    FrequencyPenalty = (float)FrequencyPenalty,
                    Seed = Seed >= 0 ? (uint)Seed : 0xFFFFFFFF
                };

                var inferenceParams = new LLama.Common.InferenceParams
                {
                    MaxTokens = MaxTokens,
                    AntiPrompts = AppConstants.ANTI_PROMPTS.ToList(),
                    SamplingPipeline = pipeline
                };

                var tokenBuffer = new System.Text.StringBuilder();
                var lastFlushTime = DateTime.UtcNow;
                GenerationMetrics latestMetrics = default;

                await foreach (var (text, metrics) in _llamaService.GenerateResponseWithMetricsAsync(prompt, inferenceParams, generationCts.Token))
                {
                    tokenBuffer.Append(text);
                    latestMetrics = metrics;

                    // Flush buffer every 40ms or when punctuation/newline arrives for smooth 60fps streaming
                    var now = DateTime.UtcNow;
                    if ((now - lastFlushTime).TotalMilliseconds >= 40 || text.Contains('\n'))
                    {
                        string chunk = tokenBuffer.ToString();
                        tokenBuffer.Clear();
                        lastFlushTime = now;

                        Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                        {
                            if (firstToken)
                            {
                                assistantMessage.Text = "";
                                firstToken = false;
                            }
                            assistantMessage.Text += chunk;
                            assistantMessage.Metrics = latestMetrics;
                            TPS = latestMetrics.TokensPerSecond;
                        }));
                    }
                }

                // Final flush
                if (tokenBuffer.Length > 0 || firstToken)
                {
                    string remaining = tokenBuffer.ToString();
                    Application.Current?.Dispatcher?.Invoke(() =>
                    {
                        if (firstToken)
                        {
                            assistantMessage.Text = "";
                            firstToken = false;
                        }
                        assistantMessage.Text += remaining;
                        assistantMessage.Metrics = latestMetrics;
                        TPS = latestMetrics.TokensPerSecond;
                    });
                }

                try
                {
                    string cacheDir = Path.Combine("Data", "Cache");
                    Directory.CreateDirectory(cacheDir);
                    string cachePath = Path.Combine(cacheDir, $"{currentConv.Id}.bin");
                    _llamaService.SaveState(cachePath);

                    Application.Current?.Dispatcher?.Invoke(() =>
                    {
                        currentConv.LastUsedModelPath = _llamaService.ModelPath;
                        UpdateContextUsage();
                        _analyticsService.LogGenerationMetric(_llamaService.ModelName, assistantMessage.Metrics.TokenCount, assistantMessage.Metrics.ElapsedTime.TotalSeconds, assistantMessage.Metrics.TokensPerSecond);
                        NotifyAnalyticsProperties();
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to save KV cache: {ex}");
                }
            });
            StatusMessage = "Ready";
        }
        catch (OperationCanceledException)
        {
            assistantMessage.Text += AppConstants.MESSAGE_GENERATION_STOPPED;
            StatusMessage = "Generation stopped";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Inference error: {ex}");
            _dialogService.ShowErrorDialog($"An error occurred: {ex.Message}");
            assistantMessage.Text += string.Format(AppConstants.MESSAGE_GENERATION_ERROR, ex.Message);
            StatusMessage = "Generation error";
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _cts, null)?.Dispose();
            IsGenerating = false;
            LoadingState = AppLoadingState.Idle;
            UpdateContextUsage();
        }
    }

    private void CancelGeneration()
    {
        var cts = _cts;
        if (cts == null) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnSpeechRecognized(object? sender, string text)
    {
        Application.Current?.Dispatcher?.Invoke(() =>
        {
            if (string.IsNullOrWhiteSpace(UserInputText))
            {
                UserInputText = text;
            }
            else
            {
                UserInputText = UserInputText.TrimEnd() + " " + text;
            }
        });
    }

    private void RebuildPromptPresets()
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

    private void SaveCustomPreset()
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
            _ = SaveAppSettingsAsync();
            RebuildPromptPresets();
            SelectedPreset = presetName;
            StatusMessage = $"Saved preset '{presetName}'.";
        }
    }

    private void DeleteCustomPreset()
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
            _ = SaveAppSettingsAsync();
            RebuildPromptPresets();
            SelectedPreset = null;
            StatusMessage = $"Deleted preset '{name}'.";
        }
    }

    private async Task ExportConversationAsync()
    {
        if (CurrentConversation == null) return;
        var filename = _dialogService.ShowSaveFileDialog("JSON Files (*.json)|*.json", "Export Conversation");
        if (string.IsNullOrEmpty(filename)) return;

        try
        {
            await _storageService.ExportConversationJsonAsync(CurrentConversation, filename);
            StatusMessage = "Conversation exported";
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to export: {ex.Message}");
        }
    }

    private async Task ImportConversationAsync()
    {
        var filename = _dialogService.ShowOpenFileDialog("JSON Files (*.json)|*.json", "Import Conversation");
        if (string.IsNullOrEmpty(filename)) return;

        try
        {
            var conv = await _storageService.ImportConversationJsonAsync(filename);
            if (conv != null)
            {
                Conversations.Add(conv);
                CurrentConversation = conv;
                StatusMessage = "Conversation imported";
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to import: {ex.Message}");
        }
    }

    private async Task ExportConversationMarkdownAsync()
    {
        if (CurrentConversation == null) return;
        var filename = _dialogService.ShowSaveFileDialog("Markdown Files (*.md)|*.md", "Export Conversation to Markdown");
        if (string.IsNullOrEmpty(filename)) return;

        try
        {
            await _storageService.ExportConversationMarkdownAsync(CurrentConversation, _llamaService.ModelName, filename);
            StatusMessage = "Conversation exported to Markdown";
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to export: {ex.Message}");
        }
    }

    private void ResetSettingsToDefault()
    {
        _settings = _settingsService.ResetToDefaults(_settings);
        ApplySettings(_settings);
        _ = SaveAppSettingsAsync();
        StatusMessage = "Settings reset to defaults";
    }

    private void ClearAnalyticsLogs()
    {
        _analyticsService.ClearLogs();
        NotifyAnalyticsProperties();
        StatusMessage = "Performance statistics cleared";
    }

    private void NotifyAnalyticsProperties()
    {
        OnPropertyChanged(nameof(AnalyticsLogs));
        OnPropertyChanged(nameof(RecentAnalyticsLogs));
        OnPropertyChanged(nameof(LifetimeTotalTokens));
        OnPropertyChanged(nameof(LifetimeTotalSeconds));
        OnPropertyChanged(nameof(LifetimeAverageTps));
        OnPropertyChanged(nameof(LifetimeMaxTps));
        OnPropertyChanged(nameof(LifetimeTotalRuns));
    }

    private bool FilterConversations(object item)
    {
        if (item is not ChatConversation conv) return false;
        if (string.IsNullOrWhiteSpace(_conversationSearchText)) return true;

        string search = _conversationSearchText.Trim();
        if (conv.Title != null && conv.Title.Contains(search, StringComparison.OrdinalIgnoreCase)) return true;
        if (conv.Messages != null && conv.Messages.Any(m => m.Text != null && m.Text.Contains(search, StringComparison.OrdinalIgnoreCase))) return true;

        return false;
    }

    public void Dispose()
    {
        _speechService.SpeechRecognized -= OnSpeechRecognized;

        var cts = System.Threading.Interlocked.Exchange(ref _cts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        _llamaService.Dispose();
        _speechService.Dispose();

        // Shutdown path: block briefly so the final saves land on disk instead
        // of being abandoned as fire-and-forget tasks during process exit.
        try
        {
            var saveTask = _storageService.SaveConversationsAsync(Conversations);
            if (!saveTask.Wait(TimeSpan.FromSeconds(3)))
            {
                System.Diagnostics.Debug.WriteLine("Timed out saving conversations on dispose.");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save conversations on dispose: {ex.Message}");
        }
        try
        {
            var analyticsTask = _analyticsService.SaveAnalyticsAsync();
            if (!analyticsTask.Wait(TimeSpan.FromSeconds(2)))
            {
                System.Diagnostics.Debug.WriteLine("Timed out saving analytics on dispose.");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save analytics on dispose: {ex.Message}");
        }
        GC.SuppressFinalize(this);
    }
    #endregion
}
