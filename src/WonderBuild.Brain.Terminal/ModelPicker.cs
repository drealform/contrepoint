using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Terminal;

/// <summary>What was chosen in the picker: a profile to use, or a model to add.</summary>
public sealed record ModelPick(string? Profile, QuickAddChoice? Add);

/// <summary>
/// /model: the profiles to choose from, then the quick add's models with a row for the key. It stands in the prompt's
/// place, so a run above it goes on, and what was typed in the prompt is there again afterwards.
/// </summary>
public sealed class ModelPicker
{
    private IReadOnlyList<string> _profiles = [];
    private string? _active;
    private int _selected;
    private QuickAddModel? _adding;
    private string _key = string.Empty;

    public bool IsOpen { get; private set; }

    public bool IsTypingKey => IsOpen && _adding != null;

    public void Open(IEnumerable<string> profiles, string? active)
    {
        _profiles = profiles.ToList();
        _active = active;
        _selected = Math.Max(0, _profiles.ToList().IndexOf(active ?? string.Empty));
        IsOpen = true;
        ForgetKey();
    }

    /// <summary>The rows, and where the cursor stands in them.</summary>
    public (List<string> Rows, int CursorRow, int CursorColumn) Render(int width, int height)
    {
        var rows = new List<string> { Term.Paint(Term.Dim, new string('─', width)) };
        if (_adding is { } model)
        {
            rows.Add(Term.Fit($" {Term.Bold}Add {model.Name}{Term.Reset}  {Term.Paint(Term.Dim, $"{model.ModelName} at {QuickAddModels.EndpointOf(model)}")}", width));
            string start = " API key ❯ ";
            // INVARIANT: the key itself is never drawn: the terminal keeps what was on it.
            string dots = new('•', Math.Min(_key.Length, Math.Max(0, width - Term.Width(start) - 1)));
            rows.Add(Term.Fit($" API key {Term.Accent}❯{Term.Reset} " + (dots.Length > 0 ? dots : Term.Paint(Term.Dim, "paste it here")), width));
            rows.Add(Hints("enter", "add"));
            return (rows, 2, Term.Width(start) + dots.Length);
        }

        rows.Add($" {Term.Bold}Model{Term.Reset}");
        int page = Math.Max(1, height - rows.Count - 2), count = _profiles.Count + QuickAddModels.All.Count;
        int top = Math.Clamp(_selected - page + 1, 0, Math.Max(0, count - page));
        for (int i = top; i < Math.Min(count, top + page); i++)
        {
            string name, what = string.Empty;
            if (i < _profiles.Count) name = $"{(_profiles[i] == _active ? "●" : " ")} {Term.CleanLine(_profiles[i])}";
            else
            {
                var entry = QuickAddModels.All[i - _profiles.Count];
                name = $"{"+ Add " + entry.Name,-16}";
                what = entry.NeedsApiKey ? entry.ModelName : $"{entry.ModelName}, a local server, no key";
            }
            rows.Add(Term.Fit((i == _selected ? $" {Term.Accent}❯ {name}{Term.Reset}" : $"   {name}") + Term.Paint(Term.Dim, what), width));
        }
        rows.Add(Hints("enter", "choose"));
        return (rows, rows.Count - 1, 0);

        string Hints(string key, string what) => Term.Fit($" {ChangeView.Hint(key, what)}   {ChangeView.Hint("esc", "back")}", width);
    }

    /// <summary>The choice the key made, or null; the picker is closed then.</summary>
    public ModelPick? OnKey(TermKey key)
    {
        if (key.Key == ConsoleKey.Escape || (key.Key == ConsoleKey.C && key.Ctrl))
        {
            if (IsTypingKey) ForgetKey();
            else IsOpen = false;
            return null;
        }
        return IsTypingKey ? OnKeyRow(key) : OnList(key);
    }

    private ModelPick? OnList(TermKey key)
    {
        if (key.IsPasted) return null;
        int last = _profiles.Count + QuickAddModels.All.Count - 1;
        switch (key.Key)
        {
            case ConsoleKey.UpArrow or ConsoleKey.K: _selected = Math.Max(0, _selected - 1); return null;
            case ConsoleKey.DownArrow or ConsoleKey.J: _selected = Math.Min(last, _selected + 1); return null;
            case ConsoleKey.Enter when _selected < _profiles.Count: return Close(new ModelPick(_profiles[_selected], null));
            case ConsoleKey.Enter:
                var model = QuickAddModels.All[_selected - _profiles.Count];
                if (!model.NeedsApiKey) return Close(new ModelPick(null, new QuickAddChoice(model, string.Empty)));
                _adding = model;
                return null;
            default: return null;
        }
    }

    private ModelPick? OnKeyRow(TermKey key)
    {
        if (key.Key == ConsoleKey.Enter) return key.IsPasted || _key.Length == 0 ? null : Close(new ModelPick(null, new QuickAddChoice(_adding!, _key)));
        if (key.Key == ConsoleKey.Backspace) _key = _key.Length > 0 ? _key[..^1] : _key;
        else if (key.Key == ConsoleKey.U && key.Ctrl) _key = string.Empty;
        else if (key.Ctrl == key.Alt && !char.IsControl(key.Char) && !char.IsWhiteSpace(key.Char)) _key += key.Char;
        return null;
    }

    private ModelPick Close(ModelPick pick)
    {
        IsOpen = false;
        ForgetKey();
        return pick;
    }

    private void ForgetKey()
    {
        _adding = null;
        _key = string.Empty;
    }
}
