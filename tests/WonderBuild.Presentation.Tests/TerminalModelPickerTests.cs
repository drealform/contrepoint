using System.Text.RegularExpressions;
using WonderBuild.Brain.Terminal;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>The terminal's /model: choose a profile, or add one of the quick add's models.</summary>
public sealed class TerminalModelPickerTests
{
    private readonly ModelPicker _picker = new();

    private ModelPick? Press(ConsoleKey key, char c = '\0', bool ctrl = false, bool pasted = false) =>
        _picker.OnKey(new TermKey(new ConsoleKeyInfo(c, key, false, false, ctrl), pasted));

    private void Paste(string text)
    {
        foreach (char c in text) Press(c == '\r' ? ConsoleKey.Enter : ConsoleKey.NoName, c, pasted: true);
    }

    private string Shown(int height = 20) =>
        Regex.Replace(string.Join("\n", _picker.Render(80, height).Rows), "\x1b\\[[0-9;]*m", string.Empty);

    [Fact]
    public void Enter_uses_the_selected_profile_and_the_active_one_is_selected_first()
    {
        _picker.Open(["Claude", "Local"], "Local");
        Assert.Contains("❯ ● Local", Shown());

        Press(ConsoleKey.UpArrow);
        var pick = Press(ConsoleKey.Enter);

        Assert.Equal("Claude", pick!.Profile);
        Assert.Null(pick.Add);
        Assert.False(_picker.IsOpen);
    }

    [Fact]
    public void A_model_is_added_with_its_key_which_is_never_shown()
    {
        _picker.Open([], null);
        Assert.Contains("❯ + Add Gemini", Shown());
        Press(ConsoleKey.Enter);
        Assert.True(_picker.IsTypingKey);
        Assert.Null(Press(ConsoleKey.Enter)); // no key yet
        Assert.True(_picker.IsTypingKey);

        Paste(" sk-Secret1\r");
        Assert.DoesNotContain("Secret", Shown());
        Assert.Contains("❯ ••••••••••", Shown());
        var pick = Press(ConsoleKey.Enter);

        Assert.Equal(("Gemini", "sk-Secret1"), (pick!.Add!.Model.Name, pick.Add.ApiKey));
        Assert.False(_picker.IsOpen);
    }

    [Fact]
    public void Escape_forgets_the_key_then_closes_and_a_local_model_asks_for_none()
    {
        _picker.Open([], null);
        Press(ConsoleKey.Enter);
        Paste("sk-1");
        Press(ConsoleKey.Escape);
        Assert.True(_picker.IsOpen);
        Press(ConsoleKey.Enter);
        Assert.Contains("paste it here", Shown());
        Press(ConsoleKey.Escape);

        for (int i = 0; i < 9; i++) Press(ConsoleKey.DownArrow);
        var pick = Press(ConsoleKey.Enter);
        Assert.Equal(("Qwen", string.Empty), (pick!.Add!.Model.Name, pick.Add.ApiKey));

        _picker.Open([], null);
        Press(ConsoleKey.Escape);
        Assert.False(_picker.IsOpen);
    }

    [Fact]
    public void A_low_window_scrolls_the_list_to_the_selected_row()
    {
        _picker.Open(["A", "B", "C", "D"], "A");
        for (int i = 0; i < 9; i++) Press(ConsoleKey.DownArrow);

        Assert.True(_picker.Render(80, 6).Rows.Count <= 6);
        Assert.Contains("❯ + Add Qwen", Shown(height: 6));
    }
}
