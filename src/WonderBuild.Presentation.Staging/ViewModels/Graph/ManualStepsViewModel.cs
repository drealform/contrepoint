using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Segments;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>
/// One line of a Manual change: a step, whether it is the Resume Step, and whether it lies before it.
/// <paramref name="Runs"/> is <paramref name="Text"/> with the model's marks drawn (code, bold); copying keeps the marks. The
/// last of several steps is set apart (<paramref name="IsLast"/>): the prompt asks for a quick check there.
/// </summary>
public sealed record ManualStepLine(
    int Number, string Text, IReadOnlyList<MarkdownRun> Runs, bool IsResumeStep, bool IsPassed, bool IsLast, ICommand ToggleResumeStepCommand);

/// <summary>
/// A Manual change's numbered steps with the user's Resume Step on them, shown where another change shows its code. It
/// only shows: the change (<see cref="MutationVertex"/>) holds the text and the mark.
/// </summary>
public sealed class ManualStepsViewModel : ViewModelBase
{
    /// <summary>As many steps as the prompt allows.</summary>
    public const int MaxOnCard = 8;

    private readonly Action<int> _toggleResumeStep;
    private IReadOnlyList<ManualStepLine> _lines = Array.Empty<ManualStepLine>();
    private string _progressText = string.Empty;

    /// <param name="toggleResumeStep">Hears the number of the step the user picked.</param>
    public ManualStepsViewModel(Action<int> toggleResumeStep)
    {
        _toggleResumeStep = toggleResumeStep ?? throw new ArgumentNullException(nameof(toggleResumeStep));
    }

    public IReadOnlyList<ManualStepLine> Lines
    {
        get => _lines;
        private set
        {
            if (!SetProperty(ref _lines, value)) return;
            OnPropertyChanged(nameof(CardLines));
            OnPropertyChanged(nameof(HiddenOnCardText));
            OnPropertyChanged(nameof(HasHiddenOnCard));
        }
    }

    /// <summary>The steps a card shows: all of them up to <see cref="MaxOnCard"/>, else that many around the marked one, so no
    /// answer of a model makes a card that fills the graph. Inspection Focus shows <see cref="Lines"/>.</summary>
    public IReadOnlyList<ManualStepLine> CardLines
    {
        get
        {
            if (_lines.Count <= MaxOnCard) return _lines;
            int marked = _lines.FirstOrDefault(l => l.IsResumeStep)?.Number ?? 1;
            int first = Math.Clamp(marked - MaxOnCard + 1, 0, _lines.Count - MaxOnCard);
            return _lines.Skip(first).Take(MaxOnCard).ToList();
        }
    }

    /// <summary>"+ 2 more steps in Inspection Focus" under a card that does not show them all; else empty.</summary>
    public string HiddenOnCardText => (_lines.Count - MaxOnCard) switch
    {
        <= 0 => string.Empty,
        1 => "+ 1 more step in Inspection Focus",
        var hidden => $"+ {hidden} more steps in Inspection Focus"
    };

    public bool HasHiddenOnCard => _lines.Count > MaxOnCard;

    /// <summary>"step 3 of 5", for a collapsed card; empty while no step is marked.</summary>
    public string ProgressText
    {
        get => _progressText;
        private set
        {
            if (SetProperty(ref _progressText, value)) OnPropertyChanged(nameof(HasProgress));
        }
    }

    public bool HasProgress => ProgressText.Length > 0;

    /// <summary>Shows the steps of <paramref name="text"/>; a mark on a step the text does not have is not shown.</summary>
    internal void Show(string? text, int? resumeStep)
    {
        var steps = ManualSteps.Parse(text);
        int? marked = resumeStep is { } step && step >= 1 && step <= steps.Count ? step : null;

        Lines = steps.Items.Select((item, index) => LineOf(index + 1, item, marked, isLast: index > 0 && index == steps.Count - 1)).ToList();
        ProgressText = marked is { } at ? $"step {at} of {steps.Count}" : string.Empty;
    }

    private ManualStepLine LineOf(int number, string text, int? marked, bool isLast)
    {
        // "_score" and "*.tscn" stay as written: the reader takes only stars in a pair around words.
        var runs = MarkdownReader.ReadLine(text);
        return new(number, string.Concat(runs.Select(r => r.Text)), runs, number == marked, number < marked, isLast,
            new RelayCommand(() => _toggleResumeStep(number)));
    }
}
