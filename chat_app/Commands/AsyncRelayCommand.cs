using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace LlamaChatApp.Commands;

public class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _execute;
    private readonly Predicate<object?>? _canExecute;
    private bool _isExecuting;

    public bool IsExecuting
    {
        get => _isExecuting;
        private set
        {
            if (_isExecuting != value)
            {
                _isExecuting = value;
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public AsyncRelayCommand(Func<object?, Task> execute, Predicate<object?>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    /// <summary>Raised when the wrapped async work faults. UI layers can subscribe to surface errors.</summary>
    public event EventHandler<Exception>? ExecutionFailed;

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter)
    {
        return !_isExecuting && (_canExecute == null || _canExecute(parameter));
    }

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;

        var syncContext = SynchronizationContext.Current;
        IsExecuting = true;
        Exception? failure = null;
        try
        {
            await _execute(parameter).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AsyncRelayCommand error: {ex}");
            failure = ex;
        }
        finally
        {
            PostToContext(syncContext, () =>
            {
                // Reset executing state before notifying listeners so retry handlers see CanExecute == true.
                IsExecuting = false;
                if (failure != null)
                {
                    try { ExecutionFailed?.Invoke(this, failure); } catch { }
                }
            });
        }
    }

    /// <summary>Awaitable variant for tests and programmatic callers that need error propagation.</summary>
    public async Task ExecuteAsync(object? parameter)
    {
        if (!CanExecute(parameter)) return;

        var syncContext = SynchronizationContext.Current;
        IsExecuting = true;
        try
        {
            await _execute(parameter).ConfigureAwait(false);
        }
        finally
        {
            PostToContext(syncContext, () => IsExecuting = false);
        }
    }

    private static void PostToContext(SynchronizationContext? syncContext, Action action)
    {
        if (syncContext == null || ReferenceEquals(syncContext, SynchronizationContext.Current))
        {
            action();
        }
        else
        {
            syncContext.Post(_ => action(), null);
        }
    }
}
