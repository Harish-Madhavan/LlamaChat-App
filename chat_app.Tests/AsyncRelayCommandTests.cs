using LlamaChatApp.Commands;
using System;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class AsyncRelayCommandTests
{
    [Fact]
    public async Task Execute_RunsAsyncActionSuccessfully()
    {
        bool executed = false;
        var command = new AsyncRelayCommand(async _ =>
        {
            await Task.Delay(10);
            executed = true;
        });

        command.Execute(null);

        // Wait briefly for execution
        await Task.Delay(50);
        Assert.True(executed);
    }

    [Fact]
    public async Task Execute_PreventsReentrantExecutionWhileRunning()
    {
        int executions = 0;
        var tcs = new TaskCompletionSource<bool>();

        var command = new AsyncRelayCommand(async _ =>
        {
            executions++;
            await tcs.Task;
        });

        Assert.True(command.CanExecute(null));

        command.Execute(null);

        // While running, CanExecute should be false
        Assert.False(command.CanExecute(null));

        // Re-entrant call should be blocked
        command.Execute(null);
        Assert.Equal(1, executions);

        // Complete the initial task
        tcs.SetResult(true);
        await Task.Delay(30);

        Assert.True(command.CanExecute(null));
        Assert.Equal(1, executions);
    }

    [Fact]
    public void CanExecute_RespectsCustomPredicate()
    {
        var command = new AsyncRelayCommand(_ => Task.CompletedTask, param => param is string s && s == "valid");

        Assert.False(command.CanExecute(null));
        Assert.False(command.CanExecute("invalid"));
        Assert.True(command.CanExecute("valid"));
    }
}
