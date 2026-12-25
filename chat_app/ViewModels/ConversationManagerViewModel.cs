using LlamaChatApp.Services;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;

namespace LlamaChatApp.ViewModels;

public sealed class ConversationManagerViewModel : ViewModelBase
{
    private readonly IConversationStorageService _storageService;
    private readonly IDialogService _dialogService;
    private readonly Func<string> _getModelName;
    private readonly Action<string> _setStatus;
    private readonly Func<Task> _saveAllAsync;

    private ChatConversation? _currentConversation;
    private string _conversationSearchText = string.Empty;

    public ObservableCollection<ChatConversation> Conversations { get; } = new();

    public ChatConversation? CurrentConversation
    {
        get => _currentConversation;
        set
        {
            if (_currentConversation != value)
            {
                _currentConversation = value;
                OnPropertyChanged();
                CommandManager.InvalidateRequerySuggested();
                CurrentConversationChanged?.Invoke(this, value);
            }
        }
    }

    public string ConversationSearchText
    {
        get => _conversationSearchText;
        set
        {
            if (_conversationSearchText != value)
            {
                _conversationSearchText = value;
                OnPropertyChanged();
                CollectionViewSource.GetDefaultView(Conversations)?.Refresh();
            }
        }
    }

    public event EventHandler<ChatConversation?>? CurrentConversationChanged;

    public ConversationManagerViewModel(
        IConversationStorageService storageService,
        IDialogService dialogService,
        Func<string> getModelName,
        Action<string> setStatus,
        Func<Task> saveAllAsync)
    {
        _storageService = storageService;
        _dialogService = dialogService;
        _getModelName = getModelName;
        _setStatus = setStatus;
        _saveAllAsync = saveAllAsync;

        var view = CollectionViewSource.GetDefaultView(Conversations);
        if (view != null)
        {
            view.Filter = FilterConversations;
        }
    }

    public void EnsureDefaultConversation()
    {
        if (Conversations.Count == 0)
        {
            var conv = new ChatConversation { Title = AppConstants.FIRST_CONVERSATION_TITLE };
            conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = AppConstants.MESSAGE_WELCOME });
            Conversations.Add(conv);
            CurrentConversation = conv;
        }
        else if (CurrentConversation == null)
        {
            CurrentConversation = Conversations[0];
        }
    }

    public void CreateNewConversation()
    {
        var conv = new ChatConversation { Title = string.Format(AppConstants.DEFAULT_CONVERSATION_TITLE, Conversations.Count + 1) };
        Conversations.Add(conv);
        CurrentConversation = conv;
    }

    public void RenameConversation(ChatConversation? conv)
    {
        if (conv == null) return;
        string? newTitle = _dialogService.ShowPromptInputDialog("Rename Conversation", "Enter new conversation title:");
        if (!string.IsNullOrWhiteSpace(newTitle))
        {
            conv.Title = newTitle.Trim();
            _ = _saveAllAsync();
            _setStatus($"Conversation renamed to '{conv.Title}'.");
        }
    }

    public void CloseConversation(ChatConversation? conv)
    {
        if (conv == null || !Conversations.Contains(conv)) return;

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

    public void CloneConversation(ChatConversation? sourceConv)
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
        _ = _saveAllAsync();
        _setStatus($"Duplicated chat '{sourceConv.Title}'.");
    }

    public void ForkChat(ChatMessage? targetMsg)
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
        _setStatus($"Forked conversation up to message {index + 1}.");
    }

    public async Task ExportConversationAsync()
    {
        if (CurrentConversation == null) return;
        var filename = _dialogService.ShowSaveFileDialog("JSON Files (*.json)|*.json", "Export Conversation");
        if (string.IsNullOrEmpty(filename)) return;

        try
        {
            await _storageService.ExportConversationJsonAsync(CurrentConversation, filename);
            _setStatus("Conversation exported");
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to export: {ex.Message}");
        }
    }

    public async Task ImportConversationAsync()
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
                _setStatus("Conversation imported");
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to import: {ex.Message}");
        }
    }

    public async Task ExportConversationMarkdownAsync()
    {
        if (CurrentConversation == null) return;
        var filename = _dialogService.ShowSaveFileDialog("Markdown Files (*.md)|*.md", "Export Conversation to Markdown");
        if (string.IsNullOrEmpty(filename)) return;

        try
        {
            await _storageService.ExportConversationMarkdownAsync(CurrentConversation, _getModelName(), filename);
            _setStatus("Conversation exported to Markdown");
        }
        catch (Exception ex)
        {
            _dialogService.ShowErrorDialog($"Failed to export: {ex.Message}");
        }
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
            Timestamp = msg.Timestamp,
            Text = msg.Text
        };
        if (msg.HasMetrics)
        {
            clone.Metrics = msg.Metrics;
        }
        return clone;
    }

    private AttachedDocument CloneAttachedDocumentWithOffload(AttachedDocument doc)
    {
        var newDoc = new AttachedDocument
        {
            FileName = doc.FileName,
            FullPath = doc.FullPath,
            FileSize = doc.FileSize,
            AttachedAt = doc.AttachedAt,
            ExtractedText = doc.ExtractedText
        };

        // Always clone by document ID: loaded conversations have [JsonIgnore] ExtractedText
        // empty until queried, so skipping when ExtractedText is empty breaks clones/forks.
        _storageService.CloneDocumentOffload(
            doc.Id,
            newDoc.Id,
            string.IsNullOrEmpty(doc.ExtractedText) ? null : doc.ExtractedText);

        return newDoc;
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
}
