using WonderBuild.Hands.Host.Editing;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>The check of a saved paste: its time limit, and that it completes only the change it was checked for.</summary>
public sealed class MutationTrackerTests : IDisposable
{
    private const string Text = "export function total(items: number[]): number {\n  let sum = 0;\n  return sum;\n}\n";
    private static readonly CoreLocator Locator = new();
    private static readonly TextRange Highlight = new(new TextPosition(2, 2), new TextPosition(2, 13)); // "return sum;"

    private readonly FakeEditorHost _editor = new();
    private readonly List<(string Method, object? Payload)> _notes = new();
    private readonly MutationTracker _tracker;
    private readonly TimeSpan _limit = MutationTracker.SavedPasteCheckLimit;

    public MutationTrackerTests()
    {
        _tracker = new MutationTracker(_editor, Locator, (m, p) => { lock (_notes) _notes.Add((m, p)); }, _ => { });
    }

    public void Dispose()
    {
        MutationTracker.SavedPasteCheckLimit = _limit;
        _tracker.Dispose();
        _editor.Dispose();
    }

    private ArmedChange Change(string id, string path) =>
        new(id, path, MutationTraits.Of("ReplaceBlock"), "return sum * 2;", "return sum;", null, null, 0, "return sum;", 1);

    private List<string> States()
    {
        lock (_notes)
        {
            return _notes.Where(n => n.Method == MutationTracker.StatusChanged)
                .Select(n => (string)n.Payload!.GetType().GetProperty("state")!.GetValue(n.Payload)!).ToList();
        }
    }

    [Fact]
    public async Task A_check_that_takes_too_long_lets_the_paste_count_and_frees_the_queue()
    {
        MutationTracker.SavedPasteCheckLimit = TimeSpan.FromMilliseconds(200);
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        _tracker.Arm(Change("t1", path), Highlight, async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct); // a language server that never answers
            return null;
        });

        _editor.UserEdit(path, Highlight, "return sum * 2;");
        _editor.UserSave(path);
        var waited = _tracker.WhenIdleAsync();

        Assert.Same(waited, await Task.WhenAny(waited, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task A_save_checked_for_one_change_does_not_complete_a_change_armed_meanwhile()
    {
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        var checkStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tracker.Arm(Change("old", path), Highlight, async (_, ct) =>
        {
            checkStarted.TrySetResult();
            await release.Task.WaitAsync(ct);
            return null;
        });
        _editor.UserEdit(path, Highlight, "return sum * 2;");
        _editor.UserSave(path);
        await checkStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        _tracker.Arm(Change("new", path), Highlight); // the user armed another change while the save was checked
        release.TrySetResult();
        await _tracker.WhenIdleAsync();

        Assert.Empty(States());
        Assert.Equal("new", _tracker.Current?.MutationId);
    }
}
