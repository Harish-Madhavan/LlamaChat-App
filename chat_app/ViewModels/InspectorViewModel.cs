using LlamaChatApp.Commands;
using LlamaChatApp.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

namespace LlamaChatApp.ViewModels;

public sealed class InspectorViewModel : ViewModelBase
{
    private readonly IAnalyticsService _analyticsService;
    private readonly Action<string> _setStatus;
    private bool _showInspector;
    private string _selectedInspectorTab = "RAG";

    public bool ShowInspector
    {
        get => _showInspector;
        set => SetProperty(ref _showInspector, value);
    }

    public string SelectedInspectorTab
    {
        get => _selectedInspectorTab;
        set => SetProperty(ref _selectedInspectorTab, value);
    }

    public ObservableCollection<RagSnippet> RetrievedSnippets { get; } = new();
    public bool HasRetrievedSnippets => RetrievedSnippets.Count > 0;

    public int LifetimeTotalTokens => _analyticsService.LifetimeTotalTokens;
    public double LifetimeTotalSeconds => _analyticsService.LifetimeTotalSeconds;
    public double LifetimeAverageTps => _analyticsService.LifetimeAverageTps;
    public double LifetimeMaxTps => _analyticsService.LifetimeMaxTps;
    public int LifetimeTotalRuns => _analyticsService.LifetimeTotalRuns;
    public IReadOnlyList<GenerationMetricEntry> AnalyticsLogs => _analyticsService.AnalyticsLogs;
    public IEnumerable<GenerationMetricEntry> RecentAnalyticsLogs => _analyticsService.RecentAnalyticsLogs;

    public ICommand ToggleInspectorCommand { get; }
    public ICommand SwitchInspectorTabCommand { get; }
    public ICommand CopySnippetCommand { get; }
    public ICommand ClearAnalyticsCommand { get; }

    public InspectorViewModel(IAnalyticsService analyticsService, Action<string> setStatus)
    {
        _analyticsService = analyticsService;
        _setStatus = setStatus;

        ToggleInspectorCommand = new RelayCommand(_ => ShowInspector = !ShowInspector);
        SwitchInspectorTabCommand = new RelayCommand(tab => SelectedInspectorTab = tab as string ?? "RAG");
        CopySnippetCommand = new RelayCommand(obj =>
        {
            if (obj is string text && !string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                    _setStatus("Snippet copied to clipboard");
                }
                catch { }
            }
        });
        ClearAnalyticsCommand = new RelayCommand(_ => ClearAnalyticsLogs());
    }

    public void UpdateSnippets(IEnumerable<RagSnippet> snippets)
    {
        RetrievedSnippets.Clear();
        foreach (var s in snippets) RetrievedSnippets.Add(s);
        OnPropertyChanged(nameof(HasRetrievedSnippets));
    }

    public void ClearAnalyticsLogs()
    {
        _analyticsService.ClearLogs();
        NotifyAnalyticsProperties();
        _setStatus("Performance statistics cleared");
    }

    public void NotifyAnalyticsProperties()
    {
        OnPropertyChanged(nameof(AnalyticsLogs));
        OnPropertyChanged(nameof(RecentAnalyticsLogs));
        OnPropertyChanged(nameof(LifetimeTotalTokens));
        OnPropertyChanged(nameof(LifetimeTotalSeconds));
        OnPropertyChanged(nameof(LifetimeAverageTps));
        OnPropertyChanged(nameof(LifetimeMaxTps));
        OnPropertyChanged(nameof(LifetimeTotalRuns));
    }
}
