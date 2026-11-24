// Commands/RelayCommand.cs
using System;
using System.Windows.Input;

namespace LlamaChatApp.Commands;

public class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Predicate<object?>? _canExecute;

    public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    /// <summary>Raised when the wrapped action throws. Lets hosts log or surface UI errors.</summary>
    public event EventHandler<Exception>? ExecutionFailed;

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute == null || _canExecute(parameter);

    public void Execute(object? parameter)
    {
        try
        {
            _execute(parameter);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RelayCommand error: {ex}");
            try { ExecutionFailed?.Invoke(this, ex); } catch { }
            if (ExecutionFailed == null) throw;
        }
    }
}