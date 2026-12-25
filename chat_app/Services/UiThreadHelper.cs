using System;
using System.Windows;

namespace LlamaChatApp.Services;

/// <summary>
/// Centralizes marshaling actions onto the WPF UI dispatcher while remaining
/// safe in headless unit tests where Application.Current is null.
/// </summary>
internal static class UiThreadHelper
{
    public static void Run(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }

    public static void Post(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null)
        {
            dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }
}
