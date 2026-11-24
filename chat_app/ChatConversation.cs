using LlamaChatApp.ViewModels;
using System;
using System.Collections.ObjectModel;

namespace LlamaChatApp;

public class ChatConversation : ViewModelBase
{
    private string _title = string.Empty;
    private string? _lastUsedModelPath;
    private string _id = Guid.NewGuid().ToString("N");

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string? LastUsedModelPath
    {
        get => _lastUsedModelPath;
        set => SetProperty(ref _lastUsedModelPath, value);
    }

    public ObservableCollection<ChatMessage> Messages { get; } = new ObservableCollection<ChatMessage>();
    public ObservableCollection<AttachedDocument> AttachedDocuments { get; } = new ObservableCollection<AttachedDocument>();
}
