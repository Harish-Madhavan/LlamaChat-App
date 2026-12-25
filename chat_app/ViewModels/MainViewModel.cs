using LLama.Common;
using LlamaChatApp.Commands;
using LlamaChatApp.Services;
using LlamaChatApp.Services.Agent;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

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
    private readonly IAgentToolExecutor _agentToolExecutor;
    #endregion

    #region Child ViewModels
    public InspectorViewModel Inspector { get; }
    public InferenceSettingsViewModel InferenceSettings { get; }
    public ConversationManagerViewModel ConversationManager { get; }
    #endregion

    #region Private Fields
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _autoSaveCts;
    private readonly object _autoSaveLock = new();
    private long _restoreVersion;
    private string? _lastTokenizedInput;
    private bool _disposed;
    private int _lastTokenCount;
    private bool _lastTokenCountModelLoaded;
    private string _lastTokenCountModelPath = string.Empty;
    private readonly ObservableCollection<ChatMessage> _fallbackMessages = new();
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
        set { _isGenerating = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(IsIdle)); CommandManager.InvalidateRequerySuggested(); }
    }

    public bool IsBusy => IsGenerating || LoadingState != AppLoadingState.Idle;
    public bool IsIdle => IsModelLoaded && !IsBusy;

    private AppLoadingState _loadingState = AppLoadingState.Idle;
    public AppLoadingState LoadingState
    {
        get => _loadingState;
        set { _loadingState = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(IsIdle)); CommandManager.InvalidateRequerySuggested(); }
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

    public ObservableCollection<ChatConversation> Conversations => ConversationManager.Conversations;

    public ChatConversation? CurrentConversation
    {
        get => ConversationManager.CurrentConversation;
        set => ConversationManager.CurrentConversation = value;
    }

    public ObservableCollection<ChatMessage> ChatMessages => CurrentConversation?.Messages ?? _fallbackMessages;

    private string _contextUsageString = "0 / 0";
    public string ContextUsageString
    {
        get => _contextUsageString;
        set { _contextUsageString = value; OnPropertyChanged(); }
    }

    private ContextUsageLevel _contextUsageLevel = ContextUsageLevel.Inactive;
    public ContextUsageLevel ContextUsageLevel
    {
        get => _contextUsageLevel;
        set { _contextUsageLevel = value; OnPropertyChanged(); }
    }

    public string ConversationSearchText
    {
        get => ConversationManager.ConversationSearchText;
        set => ConversationManager.ConversationSearchText = value;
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

                UiThreadHelper.Post(() =>
                {
                    _selectedTemplate = "-- Prompt Library --";
                    OnPropertyChanged(nameof(SelectedTemplate));
                });
            }
        }
    }

    // Layout toggle state (clean default workspace)
    private bool _isSidebarOpen = true;
    public bool IsSidebarOpen
    {
        get => _isSidebarOpen;
        set { _isSidebarOpen = value; OnPropertyChanged(); }
    }

    private bool _isSystemPromptExpanded;
    public bool IsSystemPromptExpanded
    {
        get => _isSystemPromptExpanded;
        set { _isSystemPromptExpanded = value; OnPropertyChanged(); }
    }

    // Agentic coding mode state
    private bool _isAgentModeEnabled;
    public bool IsAgentModeEnabled
    {
        get => _isAgentModeEnabled;
        set
        {
            if (SetProperty(ref _isAgentModeEnabled, value))
            {
                if (IsModelLoaded && CurrentConversation != null)
                {
                    InvalidateCurrentCache();
                    _ = RestoreContextFromConversationAsync(CurrentConversation);
                }
            }
        }
    }

    private string? _agentWorkspacePath;
    public string? AgentWorkspacePath
    {
        get => _agentWorkspacePath;
        set
        {
            if (SetProperty(ref _agentWorkspacePath, value))
            {
                OnPropertyChanged(nameof(AgentWorkspaceName));
                if (IsAgentModeEnabled && IsModelLoaded && CurrentConversation != null)
                {
                    InvalidateCurrentCache();
                    _ = RestoreContextFromConversationAsync(CurrentConversation);
                }
            }
        }
    }

    public string AgentWorkspaceName =>
        string.IsNullOrWhiteSpace(_agentWorkspacePath)
            ? "Select folder..."
            : Path.GetFileName(_agentWorkspacePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    private bool _autoApproveAgentEdits;
    public bool AutoApproveAgentEdits
    {
        get => _autoApproveAgentEdits;
        set => SetProperty(ref _autoApproveAgentEdits, value);
    }

    // Delegated Inspector properties
    public bool ShowInspector { get => Inspector.ShowInspector; set => Inspector.ShowInspector = value; }
    public ObservableCollection<RagSnippet> RetrievedSnippets => Inspector.RetrievedSnippets;
    public bool HasRetrievedSnippets => Inspector.HasRetrievedSnippets;
    public string SelectedInspectorTab { get => Inspector.SelectedInspectorTab; set => Inspector.SelectedInspectorTab = value; }
    public int LifetimeTotalTokens => Inspector.LifetimeTotalTokens;
    public double LifetimeTotalSeconds => Inspector.LifetimeTotalSeconds;
    public double LifetimeAverageTps => Inspector.LifetimeAverageTps;
    public double LifetimeMaxTps => Inspector.LifetimeMaxTps;
    public int LifetimeTotalRuns => Inspector.LifetimeTotalRuns;
    public IReadOnlyList<GenerationMetricEntry> AnalyticsLogs => Inspector.AnalyticsLogs;
    public IEnumerable<GenerationMetricEntry> RecentAnalyticsLogs => Inspector.RecentAnalyticsLogs;

    // Delegated Speech properties
    public IReadOnlyList<string> AvailableVoices => _speechService.AvailableVoices;
    public bool IsDictationAvailable => _speechService.IsDictationAvailable;
    public bool IsDictating => _speechService.IsDictating;

    // Delegated InferenceSettings properties
    public ObservableCollection<string> PromptPresets => InferenceSettings.PromptPresets;
    public string? SelectedPreset { get => InferenceSettings.SelectedPreset; set => InferenceSettings.SelectedPreset = value; }
    public bool IsCustomPresetSelected => InferenceSettings.IsCustomPresetSelected;
    public List<string> InferenceProfiles => InferenceSettings.InferenceProfiles;
    public string SelectedInferenceProfile { get => InferenceSettings.SelectedInferenceProfile; set => InferenceSettings.SelectedInferenceProfile = value; }
    public double Temperature { get => InferenceSettings.Temperature; set => InferenceSettings.Temperature = value; }
    public double TopP { get => InferenceSettings.TopP; set => InferenceSettings.TopP = value; }
    public int MaxTokens { get => InferenceSettings.MaxTokens; set => InferenceSettings.MaxTokens = value; }
    public int GpuLayerCount { get => InferenceSettings.GpuLayerCount; set => InferenceSettings.GpuLayerCount = value; }
    public int ContextSize { get => InferenceSettings.ContextSize; set => InferenceSettings.ContextSize = value; }
    public double RepeatPenalty { get => InferenceSettings.RepeatPenalty; set => InferenceSettings.RepeatPenalty = value; }
    public double PresencePenalty { get => InferenceSettings.PresencePenalty; set => InferenceSettings.PresencePenalty = value; }
    public double FrequencyPenalty { get => InferenceSettings.FrequencyPenalty; set => InferenceSettings.FrequencyPenalty = value; }
    public int TopK { get => InferenceSettings.TopK; set => InferenceSettings.TopK = value; }
    public int Seed { get => InferenceSettings.Seed; set => InferenceSettings.Seed = value; }
    public string SystemPrompt { get => InferenceSettings.SystemPrompt; set => InferenceSettings.SystemPrompt = value; }
    public int RagChunkSize { get => InferenceSettings.RagChunkSize; set => InferenceSettings.RagChunkSize = value; }
    public int RagOverlap { get => InferenceSettings.RagOverlap; set => InferenceSettings.RagOverlap = value; }
    public double SpeechRate { get => InferenceSettings.SpeechRate; set => InferenceSettings.SpeechRate = value; }
    public string? SelectedVoiceName { get => InferenceSettings.SelectedVoiceName; set => InferenceSettings.SelectedVoiceName = value; }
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
    public ICommand AttachPdfCommand { get; }
    public ICommand DeleteDocumentCommand { get; }
    public ICommand UnloadModelCommand { get; }
    public ICommand ReloadModelCommand { get; }
    public ICommand ToggleInspectorCommand => Inspector.ToggleInspectorCommand;
    public ICommand ToggleSidebarCommand { get; }
    public ICommand ToggleSystemPromptCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand ToggleAgentModeCommand { get; }
    public ICommand SelectWorkspaceFolderCommand { get; }
    public ICommand ForkChatCommand { get; }
    public ICommand PurgeCacheCommand { get; }
    public ICommand SpeakMessageCommand { get; }
    public ICommand StopSpeakingCommand { get; }
    public ICommand SaveCustomPresetCommand { get; }
    public ICommand DeleteCustomPresetCommand { get; }
    public ICommand ExportConversationMarkdownCommand { get; }
    public ICommand CopySnippetCommand => Inspector.CopySnippetCommand;
    public ICommand ToggleDictationCommand { get; }
    public ICommand SwitchInspectorTabCommand => Inspector.SwitchInspectorTabCommand;
    public ICommand ResetSettingsCommand { get; }
    public ICommand ClearAnalyticsCommand => Inspector.ClearAnalyticsCommand;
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
        IThemeService themeService,
        IAgentToolExecutor? agentToolExecutor = null)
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
        _agentToolExecutor = agentToolExecutor ?? new AgentToolExecutor();

        Inspector = new InspectorViewModel(_analyticsService, s => StatusMessage = s);
        Inspector.PropertyChanged += OnInspectorPropertyChanged;

        InferenceSettings = new InferenceSettingsViewModel(
            _settingsService,
            _dialogService,
            _speechService,
            _themeService,
            s => StatusMessage = s,
            SaveAppSettingsAsync);
        InferenceSettings.PropertyChanged += OnInferenceSettingsPropertyChanged;

        ConversationManager = new ConversationManagerViewModel(
            _storageService,
            _dialogService,
            () => _llamaService.ModelName,
            s => StatusMessage = s,
            SaveAppSettingsAsync);
        ConversationManager.PropertyChanged += OnConversationManagerPropertyChanged;
        ConversationManager.CurrentConversationChanged += OnCurrentConversationChanged;

        _speechService.SpeechRecognized += OnSpeechRecognized;
        _speechService.DictationStateChanged += OnDictationStateChanged;

        LoadSettingsCommand = new AsyncRelayCommand(async _ => await LoadAppSettingsAsync());
        SaveSettingsCommand = new AsyncRelayCommand(async _ => await SaveAppSettingsAsync());
        LoadModelCommand = new AsyncRelayCommand(async _ => await ExecuteLoadModelAsync(), _ => !IsBusy);
        UnloadModelCommand = new RelayCommand(_ => ExecuteUnloadModel(), _ => IsModelLoaded && !IsBusy);
        ReloadModelCommand = new AsyncRelayCommand(async _ => await ExecuteReloadModelAsync(), _ => !IsBusy);
        SendMessageCommand = new AsyncRelayCommand(async _ => await HandleUserPrompt(), _ => IsIdle && !string.IsNullOrWhiteSpace(UserInputText));
        StopGenerationCommand = new RelayCommand(_ => CancelGeneration(), _ => IsGenerating);
        ClearChatCommand = new RelayCommand(_ => ExecuteClearChat(), _ => IsModelLoaded && IsIdle);
        ExitCommand = new RelayCommand(_ =>
        {
            if (Application.Current?.MainWindow != null)
            {
                Application.Current.MainWindow.Close();
            }
            else
            {
                Dispose();
                Application.Current?.Shutdown();
            }
        });

        NewConversationCommand = new RelayCommand(_ => ConversationManager.CreateNewConversation());
        CloseConversationCommand = new RelayCommand(obj => ConversationManager.CloseConversation(obj as ChatConversation), obj => obj is ChatConversation);
        SelectConversationCommand = new RelayCommand(obj => CurrentConversation = obj as ChatConversation, obj => obj is ChatConversation);
        RenameConversationCommand = new RelayCommand(obj => ConversationManager.RenameConversation(obj as ChatConversation ?? CurrentConversation));
        CloneConversationCommand = new RelayCommand(obj => ConversationManager.CloneConversation(obj as ChatConversation ?? CurrentConversation), _ => IsIdle);
        PurgeCacheCommand = new AsyncRelayCommand(async _ => await PurgeCurrentCacheAsync(), _ => IsIdle && IsModelLoaded);

        SwitchToLightThemeCommand = new RelayCommand(_ => { _themeService.SwitchToLightTheme(); InferenceSettings.Settings.Theme = "Light"; _ = SaveAppSettingsAsync(); });
        SwitchToDarkThemeCommand = new RelayCommand(_ => { _themeService.SwitchToDarkTheme(); InferenceSettings.Settings.Theme = "Dark"; _ = SaveAppSettingsAsync(); });
        ExportConversationCommand = new AsyncRelayCommand(async _ => await ConversationManager.ExportConversationAsync(), _ => CurrentConversation != null);
        ImportConversationCommand = new AsyncRelayCommand(async _ => await ConversationManager.ImportConversationAsync());
        RegenerateResponseCommand = new AsyncRelayCommand(async obj => await RegenerateResponse(obj), _ => IsIdle && IsModelLoaded && ChatMessages.Count > 0);
        MessageEditedCommand = new AsyncRelayCommand(async _ =>
        {
            if (CurrentConversation != null && IsModelLoaded)
            {
                InvalidateCurrentCache();
                await RestoreContextFromConversationAsync(CurrentConversation);
            }
            ScheduleConversationSave();
        }, _ => IsIdle && IsModelLoaded);

        DeleteMessageCommand = new AsyncRelayCommand(async obj =>
        {
            if (obj is ChatMessage msg && ChatMessages.Contains(msg))
            {
                ChatMessages.Remove(msg);
                if (CurrentConversation != null && IsModelLoaded)
                {
                    InvalidateCurrentCache();
                    await RestoreContextFromConversationAsync(CurrentConversation);
                }
                ScheduleConversationSave();
            }
        }, _ => IsIdle);

        CopyMessageCommand = new RelayCommand(obj =>
        {
            if (obj is ChatMessage msg && !string.IsNullOrEmpty(msg.Text))
            {
                try { Clipboard.SetText(msg.Text); } catch { }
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
                ScheduleConversationSave();
                StatusMessage = $"Removed document: {doc.FileName}";
            }
        });

        ForkChatCommand = new RelayCommand(obj => ConversationManager.ForkChat(obj as ChatMessage), obj => obj is ChatMessage && IsIdle);
        SpeakMessageCommand = new RelayCommand(obj => _speechService.Speak(obj as string ?? string.Empty, SpeechRate, SelectedVoiceName), _ => _speechService.IsTtsAvailable);
        StopSpeakingCommand = new RelayCommand(_ => _speechService.StopSpeaking(), _ => _speechService.IsTtsAvailable);
        SaveCustomPresetCommand = new RelayCommand(_ => InferenceSettings.SaveCustomPreset(), _ => IsIdle);
        DeleteCustomPresetCommand = new RelayCommand(_ => InferenceSettings.DeleteCustomPreset(), _ => IsCustomPresetSelected && IsIdle);
        ExportConversationMarkdownCommand = new AsyncRelayCommand(async _ => await ConversationManager.ExportConversationMarkdownAsync(), _ => CurrentConversation != null);

        ToggleDictationCommand = new RelayCommand(_ =>
        {
            _speechService.ToggleDictation();
            OnPropertyChanged(nameof(IsDictating));
            StatusMessage = _speechService.IsDictating ? "Listening... Speak now." : "Dictation stopped.";
        }, _ => IsIdle && IsDictationAvailable);

        ResetSettingsCommand = new RelayCommand(_ => InferenceSettings.ResetToDefaults());

        ToggleSidebarCommand = new RelayCommand(_ => IsSidebarOpen = !IsSidebarOpen);
        ToggleSystemPromptCommand = new RelayCommand(_ => IsSystemPromptExpanded = !IsSystemPromptExpanded);
        ToggleAgentModeCommand = new RelayCommand(_ => IsAgentModeEnabled = !IsAgentModeEnabled);
        SelectWorkspaceFolderCommand = new RelayCommand(_ =>
        {
            var folder = _dialogService.ShowSelectFolderDialog("Select Workspace Folder for Agent Mode");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                AgentWorkspacePath = folder;
                StatusMessage = $"Agent workspace: {AgentWorkspaceName}";
            }
        });
        OpenSettingsCommand = new RelayCommand(_ =>
        {
            if (ShowInspector && SelectedInspectorTab == "Settings")
            {
                ShowInspector = false;
            }
            else
            {
                SelectedInspectorTab = "Settings";
                ShowInspector = true;
            }
        });

        SubscribeAsyncCommandErrors();

        _ = _analyticsService.LoadAnalyticsAsync();

        ConversationManager.EnsureDefaultConversation();
        UpdateContextUsage();
    }

    private void SubscribeAsyncCommandErrors()
    {
        ICommand[] asyncCommands =
        {
            LoadSettingsCommand,
            SaveSettingsCommand,
            LoadModelCommand,
            ReloadModelCommand,
            SendMessageCommand,
            PurgeCacheCommand,
            ExportConversationCommand,
            ImportConversationCommand,
            RegenerateResponseCommand,
            MessageEditedCommand,
            DeleteMessageCommand,
            AttachPdfCommand,
            ExportConversationMarkdownCommand
        };

        foreach (var command in asyncCommands)
        {
            if (command is AsyncRelayCommand arc)
            {
                arc.ExecutionFailed += OnAsyncCommandExecutionFailed;
            }
        }
    }

    private void OnAsyncCommandExecutionFailed(object? sender, Exception ex)
    {
        StatusMessage = $"Operation failed: {ex.Message}";
        _dialogService.ShowErrorDialog($"An unexpected error occurred: {ex.Message}");
    }

    private void OnInspectorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName))
            OnPropertyChanged(e.PropertyName);
    }

    private void OnInferenceSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName))
            OnPropertyChanged(e.PropertyName);
    }

    private void OnConversationManagerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName))
            OnPropertyChanged(e.PropertyName);

        if (e.PropertyName == nameof(ConversationManagerViewModel.CurrentConversation))
        {
            OnPropertyChanged(nameof(ChatMessages));
        }
    }

    private void OnCurrentConversationChanged(object? sender, ChatConversation? conv)
    {
        if (conv != null && IsModelLoaded)
        {
            _ = RestoreContextFromConversationAsync(conv);
        }
        else
        {
            UpdateContextUsage();
        }
    }

    #region Core Methods

    public void ApplyInferenceProfile(string profileName) =>
        InferenceSettings.ApplyInferenceProfile(profileName);

    private string GetEffectiveSystemPrompt()
    {
        string basePrompt = SystemPrompt ?? string.Empty;
        if (IsAgentModeEnabled && !string.IsNullOrWhiteSpace(AgentWorkspacePath))
        {
            return AgentPromptHelper.BuildAgentSystemPrompt(basePrompt, AgentWorkspacePath);
        }
        return basePrompt;
    }

    private async Task PurgeCurrentCacheAsync()
    {
        if (CurrentConversation == null || !_llamaService.IsModelLoaded) return;

        InvalidateCurrentCache();
        try
        {
            string systemPrompt = GetEffectiveSystemPrompt();
            await Task.Run(() => _llamaService.InitializeSession(systemPrompt));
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
            var settings = await _settingsService.LoadSettingsAsync();
            InferenceSettings.ApplySettings(settings);

            var loadedConvs = await _storageService.LoadConversationsAsync();
            if (loadedConvs != null && loadedConvs.Count > 0)
            {
                Conversations.Clear();
                foreach (var c in loadedConvs) Conversations.Add(c);
                CurrentConversation = Conversations.FirstOrDefault();
            }

            _storageService.PruneOldCacheFiles(7);

            if (!string.IsNullOrEmpty(settings.LastModelPath) && File.Exists(settings.LastModelPath))
            {
                await LoadModelAsync(settings.LastModelPath);
            }
            else
            {
                ConversationManager.EnsureDefaultConversation();
                StatusMessage = "Ready";
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load app settings: {ex}");
            ConversationManager.EnsureDefaultConversation();
            StatusMessage = "Started with default settings (saved data could not be loaded)";
        }
        finally
        {
            LoadingState = AppLoadingState.Idle;
        }
    }

    private async Task SaveAppSettingsAsync()
    {
        try
        {
            InferenceSettings.UpdateSettingsFromUI();
            await _settingsService.SaveSettingsAsync(InferenceSettings.Settings);
            await _storageService.SaveConversationsAsync(Conversations);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save settings: {ex.Message}");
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
            InferenceSettings.Settings.LastModelPath = null;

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
        string? path = _llamaService.IsModelLoaded ? _llamaService.ModelPath : InferenceSettings.Settings.LastModelPath;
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

        if (ContextSize < 128)
        {
            _dialogService.ShowErrorDialog("Context Size must be at least 128 tokens.");
            return;
        }
        if (GpuLayerCount < 0)
        {
            _dialogService.ShowErrorDialog("GPU Layer Count cannot be negative.");
            return;
        }
        if (MaxTokens >= ContextSize)
        {
            _dialogService.ShowMessageDialog(
                $"Max Tokens ({MaxTokens}) is greater than or equal to Context Size ({ContextSize}). Consider increasing Context Size or lowering Max Tokens to leave room for conversation history.",
                "Context Budget Warning");
        }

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

            InferenceSettings.Settings.LastModelPath = modelPath;
            ModelName = _llamaService.ModelName;
            _llamaService.InitializeSession(GetEffectiveSystemPrompt());

            IsModelLoaded = true;
            StatusMessage = $"Model ready: {ModelName}";
            UpdateContextUsage();
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to load model: {ex.Message}");
            ChatMessages.Add(new ChatMessage { Author = AppConstants.ROLE_ERROR, Text = string.Format(AppConstants.MESSAGE_LOAD_FAILED, ex.Message) });
            ModelName = "Load Failed";
            InferenceSettings.Settings.LastModelPath = null;
            StatusMessage = "Model load failed";
        }
        finally
        {
            LoadingState = AppLoadingState.Idle;
        }
    }

    private void InvalidateCurrentCache()
    {
        if (CurrentConversation != null)
        {
            _storageService.InvalidateConversationCache(CurrentConversation.Id);
        }
    }

    private async Task ExecuteAttachDocumentAsync()
    {
        if (CurrentConversation == null) return;

        var filename = _dialogService.ShowOpenFileDialog(
            "Supported Documents (*.pdf;*.txt;*.md;*.cs;*.py;*.js;*.ts;*.json;*.csv)|*.pdf;*.txt;*.md;*.cs;*.py;*.js;*.ts;*.json;*.csv|PDF Files (*.pdf)|*.pdf|Text Files (*.txt;*.md)|*.txt;*.md|All Files (*.*)|*.*",
            "Select a Document or Code File to Attach");

        if (string.IsNullOrEmpty(filename)) return;

        LoadingState = AppLoadingState.Generating;
        try
        {
            if (string.Equals(Path.GetExtension(filename), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                await AttachPdfDocumentAsync(filename);
            }
            else
            {
                StatusMessage = $"Reading {Path.GetFileName(filename)}...";
                string text = await _ragService.ExtractDocumentTextAsync(filename);
                await AttachExtractedTextDocument(filename, text, $"{text.Length} chars");
            }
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

    private async Task AttachPdfDocumentAsync(string filename)
    {
        StatusMessage = "Reading PDF page count...";
        int pageCount = await _pdfService.GetPageCountAsync(filename);
        if (pageCount <= 0)
        {
            _dialogService.ShowErrorDialog("Selected file has no pages or is invalid.");
            return;
        }

        var importResult = _dialogService.ShowPdfImportDialog(filename, pageCount);
        if (!importResult.Success)
        {
            StatusMessage = "PDF import cancelled.";
            return;
        }

        StatusMessage = $"Extracting text from PDF (Pages {importResult.StartPage}-{importResult.EndPage})...";
        string text = importResult.ImportAll
            ? await _pdfService.ExtractTextAsync(filename)
            : await _pdfService.ExtractTextAsync(filename, importResult.StartPage, importResult.EndPage);

        string label = importResult.ImportAll ? "All Pages" : $"Pages {importResult.StartPage}-{importResult.EndPage}";
        await AttachExtractedTextDocument(filename, text, label);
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

            await _storageService.SaveDocumentOffloadAsync(doc.Id, text);

            CurrentConversation.AttachedDocuments.Add(doc);

            ChatMessages.Add(new ChatMessage
            {
                Author = AppConstants.ROLE_SYSTEM,
                Text = $"📎 Attached Document: **{doc.FileName}** ({detailsLabel})"
            });
            StatusMessage = $"Document '{doc.FileName}' attached ({detailsLabel}).";
            InvalidateCurrentCache();
            ScheduleConversationSave();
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
        CurrentConversation.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = AppConstants.MESSAGE_CHAT_CLEARED });
        InvalidateCurrentCache();

        try
        {
            _llamaService.InitializeSession(GetEffectiveSystemPrompt());
            ScheduleConversationSave();
            StatusMessage = "Chat cleared";
            UpdateContextUsage();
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
        await HandleUserPrompt(prompt, forceRestoreContext: true);
    }

    private async Task RestoreContextFromConversationAsync(ChatConversation conversation)
    {
        if (!_llamaService.IsModelLoaded) return;

        long version = Interlocked.Increment(ref _restoreVersion);

        try
        {
            string cachePath = _storageService.GetConversationCachePath(conversation.Id);
            string systemPrompt = GetEffectiveSystemPrompt();
            int maxTokens = MaxTokens;
            int fallbackContextSize = ContextSize;

            var messagesSnapshot = conversation.Messages
                .Select(m => (m.Author, m.Text))
                .ToList();

            int estimatedTokens = _llamaService.CountTokens(systemPrompt);
            foreach (var m in messagesSnapshot)
            {
                if (m.Author == AppConstants.ROLE_USER || m.Author == AppConstants.ROLE_ASSISTANT)
                {
                    estimatedTokens += _llamaService.CountTokens(m.Text);
                }
            }

            if (version != Volatile.Read(ref _restoreVersion) || !ReferenceEquals(CurrentConversation, conversation))
                return;

            int limit = _llamaService.IsModelLoaded ? _llamaService.ContextSize : fallbackContextSize;
            if (limit <= 0) limit = AppConstants.DEFAULT_CONTEXT_SIZE;

            var history = GetPrunedHistory(conversation);

            if (estimatedTokens < (limit - maxTokens - 200) &&
                conversation.LastUsedModelPath == _llamaService.ModelPath &&
                !string.IsNullOrEmpty(cachePath) &&
                File.Exists(cachePath) &&
                _storageService.IsCacheManifestValid(conversation.Id, _llamaService.ModelPath, limit, systemPrompt))
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (version != Volatile.Read(ref _restoreVersion)) return;
                        _llamaService.LoadState(cachePath, systemPrompt, history);
                    });

                    if (version != Volatile.Read(ref _restoreVersion) || !ReferenceEquals(CurrentConversation, conversation))
                        return;

                    StatusMessage = "Context restored from KV cache (Instant)";
                    UpdateContextUsage();
                    return;
                }
                catch
                {
                    InvalidateCurrentCache();
                }
            }

            if (version != Volatile.Read(ref _restoreVersion) || !ReferenceEquals(CurrentConversation, conversation))
                return;

            await Task.Run(() =>
            {
                if (version != Volatile.Read(ref _restoreVersion)) return;
                _llamaService.RestoreSession(systemPrompt, history);
            });

            if (version != Volatile.Read(ref _restoreVersion) || !ReferenceEquals(CurrentConversation, conversation))
                return;

            StatusMessage = "Context restored from history (Replayed)";
            UpdateContextUsage();
        }
        catch (Exception ex)
        {
            if (version != Volatile.Read(ref _restoreVersion)) return;
            System.Diagnostics.Debug.WriteLine($"Error restoring context: {ex}");
            StatusMessage = "Context restore error";
        }
    }

    private IEnumerable<(string Author, string Text)> GetPrunedHistory(ChatConversation conversation, int newPromptTokens = 0)
    {
        int limit = _llamaService.IsModelLoaded ? _llamaService.ContextSize : ContextSize;
        return ContextHistoryHelper.PruneHistory(
            conversation,
            SystemPrompt,
            limit,
            MaxTokens,
            newPromptTokens,
            _llamaService.CountTokens);
    }

    public void UpdateContextUsage()
    {
        int limit = _llamaService.IsModelLoaded ? _llamaService.ContextSize : ContextSize;
        if (limit <= 0) limit = AppConstants.DEFAULT_CONTEXT_SIZE;

        if (!_llamaService.IsModelLoaded)
        {
            SetContextUsageUI($"0 / {limit}", ContextUsageLevel.Inactive);
            return;
        }

        int count = ContextHistoryHelper.EstimateTotalTokens(
            CurrentConversation?.Messages,
            SystemPrompt,
            _llamaService.CountTokens);

        SetContextUsageUI($"{count} / {limit}", ContextHistoryHelper.GetUsageLevel(count, limit));
    }

    private void SetContextUsageUI(string text, ContextUsageLevel level) =>
        UiThreadHelper.Run(() =>
        {
            ContextUsageString = text;
            ContextUsageLevel = level;
        });

    private async Task HandleUserPrompt(string? promptOverride = null, bool forceRestoreContext = false)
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

        int limit = _llamaService.IsModelLoaded ? _llamaService.ContextSize : ContextSize;
        int currentUsedTokens = _llamaService.IsModelLoaded
            ? _llamaService.CountTokens(SystemPrompt)
            : (SystemPrompt?.Length ?? 0) / 4;
        int ragCharBudget = RagService.CalculateContextCharBudget(limit, MaxTokens, currentUsedTokens);

        var (contextText, snippets) = await _ragService.RetrieveRelevantContextAsync(
            prompt,
            currentConv.AttachedDocuments,
            RagChunkSize,
            RagOverlap,
            ragCharBudget);

        Inspector.UpdateSnippets(snippets);

        if (!string.IsNullOrEmpty(contextText))
        {
            string expectedSystemText = $"[System Context from Documents]\n{contextText}";
            var existingContextMsgs = ChatMessages
                .Where(ContextHistoryHelper.IsSystemContextMessage)
                .ToList();

            bool contextChanged = existingContextMsgs.Count != 1 ||
                                  !string.Equals(existingContextMsgs[0].Text, expectedSystemText, StringComparison.Ordinal);

            if (contextChanged)
            {
                foreach (var existing in existingContextMsgs)
                {
                    ChatMessages.Remove(existing);
                }

                ChatMessages.Add(new ChatMessage
                {
                    Author = AppConstants.ROLE_SYSTEM,
                    Text = expectedSystemText
                });

                InvalidateCurrentCache();
                await RestoreContextFromConversationAsync(currentConv);
            }
            else if (forceRestoreContext)
            {
                await RestoreContextFromConversationAsync(currentConv);
            }
        }
        else if (forceRestoreContext)
        {
            await RestoreContextFromConversationAsync(currentConv);
        }

        var userMessage = new ChatMessage
        {
            Author = AppConstants.ROLE_USER,
            Text = prompt
        };
        ChatMessages.Add(userMessage);

        var assistantMessage = new ChatMessage
        {
            Author = AppConstants.ROLE_ASSISTANT,
            Text = "▍"
        };
        ChatMessages.Add(assistantMessage);

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var generationCts = _cts;
        TPS = 0;

        bool agentLoopActive = IsAgentModeEnabled && !string.IsNullOrWhiteSpace(AgentWorkspacePath);
        if (IsAgentModeEnabled && string.IsNullOrWhiteSpace(AgentWorkspacePath))
        {
            ChatMessages.Add(new ChatMessage
            {
                Author = AppConstants.ROLE_SYSTEM,
                Text = "Agent Mode is ON, but no workspace folder is selected. Click **Select folder...** above the composer to enable file tools."
            });
        }
        string workspaceSnapshot = AgentWorkspacePath ?? string.Empty;
        int maxSteps = agentLoopActive ? AgentPromptHelper.DefaultMaxSteps : 1;
        string stepPrompt = prompt;
        string? lastCallSignature = null;
        int repeatCallCount = 0;
        var currentAssistantMessage = assistantMessage;

        try
        {
            for (int step = 0; step < maxSteps; step++)
            {
                string stepOutput = string.Empty;
                await Task.Run(async () =>
                {
                    bool isFirstChunk = true;
                    var outputBuilder = new System.Text.StringBuilder();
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
                        AntiPrompts = ChatTemplateHelper.GetAntiPrompts(_llamaService.ModelPath).ToList(),
                        SamplingPipeline = pipeline
                    };

                    var tokenBuffer = new System.Text.StringBuilder();
                    var lastFlushTime = DateTime.UtcNow;
                    GenerationMetrics latestMetrics = default;

                    await foreach (var (text, metrics) in _llamaService.GenerateResponseWithMetricsAsync(stepPrompt, inferenceParams, generationCts.Token))
                    {
                        outputBuilder.Append(text);
                        tokenBuffer.Append(text);
                        latestMetrics = metrics;

                        var now = DateTime.UtcNow;
                        if ((now - lastFlushTime).TotalMilliseconds >= 40 || text.Contains('\n'))
                        {
                            string chunk = tokenBuffer.ToString();
                            tokenBuffer.Clear();
                            lastFlushTime = now;
                            bool replacePlaceholder = isFirstChunk;
                            isFirstChunk = false;

                            UiThreadHelper.Post(() =>
                            {
                                currentAssistantMessage.Text = replacePlaceholder ? chunk : currentAssistantMessage.Text + chunk;
                                currentAssistantMessage.Metrics = latestMetrics;
                                TPS = latestMetrics.TokensPerSecond;
                            });
                        }
                    }

                    if (tokenBuffer.Length > 0 || isFirstChunk)
                    {
                        string remaining = tokenBuffer.ToString();
                        bool replacePlaceholder = isFirstChunk;
                        isFirstChunk = false;
                        UiThreadHelper.Run(() =>
                        {
                            currentAssistantMessage.Text = replacePlaceholder ? remaining : currentAssistantMessage.Text + remaining;
                            currentAssistantMessage.Metrics = latestMetrics;
                            TPS = latestMetrics.TokensPerSecond;
                        });
                    }

                    stepOutput = outputBuilder.ToString();

                    try
                    {
                        string cachePath = _storageService.GetConversationCachePath(currentConv.Id);
                        if (!string.IsNullOrEmpty(cachePath))
                        {
                            _llamaService.SaveState(cachePath);
                            _storageService.SaveCacheManifest(currentConv.Id, _llamaService.ModelPath, _llamaService.ContextSize, GetEffectiveSystemPrompt());
                        }

                        UiThreadHelper.Run(() =>
                        {
                            currentConv.LastUsedModelPath = _llamaService.ModelPath;
                            UpdateContextUsage();
                            _analyticsService.LogGenerationMetric(_llamaService.ModelName, currentAssistantMessage.Metrics.TokenCount, currentAssistantMessage.Metrics.ElapsedTime.TotalSeconds, currentAssistantMessage.Metrics.TokensPerSecond);
                            Inspector.NotifyAnalyticsProperties();
                        });
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to save KV cache: {ex}");
                    }
                });

                if (!agentLoopActive || generationCts.IsCancellationRequested)
                {
                    break;
                }

                var parsed = AgentToolCallParser.Parse(stepOutput);
                if (!parsed.HasCalls && !parsed.HasErrors)
                {
                    break;
                }

                var results = new List<AgentToolResult>();
                foreach (var err in parsed.Errors)
                {
                    results.Add(new AgentToolResult("parser", false, err));
                }

                bool shouldStopAfterRepeat = false;
                foreach (var call in parsed.Calls)
                {
                    string signature = $"{call.ToolName}:{call.Arguments.GetRawText()}";
                    if (string.Equals(signature, lastCallSignature, StringComparison.Ordinal))
                    {
                        repeatCallCount++;
                    }
                    else
                    {
                        lastCallSignature = signature;
                        repeatCallCount = 1;
                    }

                    if (repeatCallCount >= 3)
                    {
                        ChatMessages.Add(new ChatMessage
                        {
                            Author = AppConstants.ROLE_SYSTEM,
                            Text = $"Agent stopped: repeated **{call.ToolName}** with identical arguments 3 times."
                        });
                        shouldStopAfterRepeat = true;
                        break;
                    }

                    StatusMessage = $"Agent running {call.ToolName}...";
                    var result = await _agentToolExecutor.ExecuteAsync(
                        call,
                        workspaceSnapshot,
                        AutoApproveAgentEdits,
                        _dialogService.ShowConfirmationDialog,
                        generationCts.Token);

                    if (repeatCallCount == 2)
                    {
                        result = result with
                        {
                            Output = result.Output + "\n\n[Hint: You just ran this exact call with the same arguments. Use this result to move to the next step or give your final answer.]"
                        };
                    }
                    results.Add(result);

                    string statusIcon = result.Success ? "✓" : "✕";
                    string firstLine = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
                    if (firstLine.Length > 120) firstLine = firstLine[..120] + "...";
                    string detail = string.IsNullOrEmpty(firstLine) ? string.Empty : $" — {firstLine}";
                    ChatMessages.Add(new ChatMessage
                    {
                        Author = AppConstants.ROLE_SYSTEM,
                        Text = $"Agent tool {statusIcon} **{call.ToolName}**{detail}"
                    });
                }

                if (shouldStopAfterRepeat)
                {
                    break;
                }

                if (step + 1 >= maxSteps)
                {
                    ChatMessages.Add(new ChatMessage
                    {
                        Author = AppConstants.ROLE_SYSTEM,
                        Text = $"Agent reached max steps ({maxSteps})."
                    });
                    break;
                }

                stepPrompt = AgentPromptHelper.FormatResultsForNextTurn(results);
                currentAssistantMessage = new ChatMessage
                {
                    Author = AppConstants.ROLE_ASSISTANT,
                    Text = "▍"
                };
                ChatMessages.Add(currentAssistantMessage);
                StatusMessage = $"Agent step {step + 2} of {maxSteps}...";
            }
            StatusMessage = "Ready";
        }
        catch (OperationCanceledException)
        {
            currentAssistantMessage.Text = currentAssistantMessage.Text == "▍"
                ? AppConstants.MESSAGE_GENERATION_STOPPED.TrimStart()
                : currentAssistantMessage.Text + AppConstants.MESSAGE_GENERATION_STOPPED;
            StatusMessage = "Generation stopped";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Inference error: {ex}");
            _dialogService.ShowErrorDialog($"An error occurred: {ex.Message}");
            currentAssistantMessage.Text += string.Format(AppConstants.MESSAGE_GENERATION_ERROR, ex.Message);
            StatusMessage = "Generation error";
        }
        finally
        {
            Interlocked.Exchange(ref _cts, null)?.Dispose();
            IsGenerating = false;
            LoadingState = AppLoadingState.Idle;
            UpdateContextUsage();
            ScheduleConversationSave();
        }
    }

    /// <summary>
    /// Schedules a debounced background save of conversations so crashes or
    /// unexpected process exits do not discard recent chat activity.
    /// </summary>
    public void ScheduleConversationSave(TimeSpan? delay = null)
    {
        if (_disposed) return;

        CancellationTokenSource nextCts;
        lock (_autoSaveLock)
        {
            _autoSaveCts?.Cancel();
            _autoSaveCts?.Dispose();
            nextCts = new CancellationTokenSource();
            _autoSaveCts = nextCts;
        }

        var wait = delay ?? TimeSpan.FromMilliseconds(1500);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(wait, nextCts.Token).ConfigureAwait(false);
                if (!nextCts.IsCancellationRequested && !_disposed)
                {
                    await _storageService.SaveConversationsAsync(Conversations).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Auto-save failed: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Cancels pending debounced saves and asynchronously flushes settings,
    /// conversations, and analytics before window close.
    /// </summary>
    public async Task SaveAllBeforeCloseAsync()
    {
        CancelPendingAutoSave();
        CancelGeneration();

        try
        {
            InferenceSettings.UpdateSettingsFromUI();
            await _settingsService.SaveSettingsAsync(InferenceSettings.Settings).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save settings on close: {ex.Message}");
        }

        try
        {
            await _storageService.SaveConversationsAsync(Conversations).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save conversations on close: {ex.Message}");
        }

        try
        {
            await _analyticsService.SaveAnalyticsAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save analytics on close: {ex.Message}");
        }
    }

    private void CancelPendingAutoSave()
    {
        lock (_autoSaveLock)
        {
            _autoSaveCts?.Cancel();
            _autoSaveCts?.Dispose();
            _autoSaveCts = null;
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

    private void OnDictationStateChanged(object? sender, bool isDictating) =>
        UiThreadHelper.Run(() =>
        {
            OnPropertyChanged(nameof(IsDictating));
            StatusMessage = isDictating ? "Listening... Speak now." : "Dictation stopped.";
        });

    private void OnSpeechRecognized(object? sender, string text) =>
        UiThreadHelper.Run(() =>
        {
            UserInputText = string.IsNullOrWhiteSpace(UserInputText)
                ? text
                : UserInputText.TrimEnd() + " " + text;
        });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelPendingAutoSave();
        _speechService.SpeechRecognized -= OnSpeechRecognized;
        _speechService.DictationStateChanged -= OnDictationStateChanged;
        Inspector.PropertyChanged -= OnInspectorPropertyChanged;
        InferenceSettings.PropertyChanged -= OnInferenceSettingsPropertyChanged;
        ConversationManager.PropertyChanged -= OnConversationManagerPropertyChanged;
        ConversationManager.CurrentConversationChanged -= OnCurrentConversationChanged;
        Interlocked.Increment(ref _restoreVersion);

        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        _llamaService.Dispose();
        _speechService.Dispose();

        GC.SuppressFinalize(this);
    }
    #endregion
}
