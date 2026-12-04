namespace WonderBuild.Presentation.Tests;

// CommandErrors.UnhandledError is process-wide; assembly-wide DisableTestParallelization (TestParallelization.cs)
// already keeps these tests from running alongside others.
public sealed class AsyncRelayCommandErrorTests
{
    [Fact]
    public void Execute_ReportsTheFailure_InsteadOfLettingItEscape_AndReEnablesTheCommand()
    {
        var saved = CommandErrors.UnhandledError;
        Exception? reported = null;
        CommandErrors.UnhandledError = ex => reported = ex;
        try
        {
            var command = new AsyncRelayCommand(() => Task.FromException(new InvalidOperationException("boom")));
            var typed = new AsyncRelayCommand<string>(_ => Task.FromException(new ArgumentException("typed")));

            command.Execute(null);
            Assert.Equal("boom", reported?.Message);
            Assert.True(command.CanExecute(null));

            typed.Execute("x");
            Assert.Equal("typed", reported?.Message);
        }
        finally
        {
            CommandErrors.UnhandledError = saved;
        }
    }

    [Fact]
    public async Task ExecuteAsync_StillThrowsToCallersThatAwaitIt()
    {
        var command = new AsyncRelayCommand(() => Task.FromException(new InvalidOperationException("boom")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync());
    }
}
