using LlamaChatApp.Commands;
using System;
using Xunit;

namespace LlamaChatApp.Tests;

public class RelayCommandTests
{
    [Fact]
    public void Execute_NotifiesExecutionFailed_AndSwallows_WhenSubscribed()
    {
        var expected = new InvalidOperationException("boom");
        Exception? observed = null;
        var command = new RelayCommand(_ => throw expected);
        command.ExecutionFailed += (_, ex) => observed = ex;

        command.Execute(null);

        Assert.Same(expected, observed);
    }

    [Fact]
    public void Execute_Rethrows_WhenNoSubscriber()
    {
        var command = new RelayCommand(_ => throw new InvalidOperationException("boom"));

        Assert.Throws<InvalidOperationException>(() => command.Execute(null));
    }

    [Fact]
    public void Execute_RunsAction_WhenCanExecute()
    {
        bool ran = false;
        var command = new RelayCommand(_ => ran = true, _ => true);

        command.Execute(null);

        Assert.True(ran);
    }
}
