using System;
using System.Collections.Generic;
using System.Linq;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>A staging card an impact chip can fade while hovered (a plan's task card, a task's file card).</summary>
public interface IArchDimmable
{
    /// <summary>True while an impact chip is hovered and this card does not touch its subsystem. View-only, never saved.</summary>
    bool IsArchDimmed { get; set; }
}

/// <summary>
/// A root card with an impact line: "Touches ▣ Core (3) ▣ Ui (1) +1 more". The plan's root names the subsystems its tasks
/// touch; a task's root names the ones its files touch. Hovering a chip fades the cards that do not touch it.
/// </summary>
public interface IArchImpactCard
{
    /// <summary>The whole line as text (the line's tooltip); null while the Architecture DAG is off or nothing maps.</summary>
    string? ArchImpactText { get; }

    bool HasArchImpact { get; }

    /// <summary>One chip per named subsystem; hovering fades the cards that do not touch it, clicking opens the map.</summary>
    IReadOnlyList<ArchImpactChipViewModel> ArchImpactChips { get; }

    /// <summary>The rest of the line after the chips ("+1 more · 1 hint").</summary>
    string? ArchImpactTail { get; }

    bool HasArchImpactTail { get; }

    void SetArchImpact(string? text, IReadOnlyList<ArchImpactChipViewModel>? chips = null, string? tail = null);
}

/// <summary>The values behind <see cref="IArchImpactCard"/>, shared by the root vertices that show the line.</summary>
internal sealed class ArchImpactLineState
{
    public string? Text { get; private set; }
    public IReadOnlyList<ArchImpactChipViewModel> Chips { get; private set; } = Array.Empty<ArchImpactChipViewModel>();
    public string? Tail { get; private set; }

    /// <summary>
    /// Takes the new line; false (old chips kept) when nothing differs. Replaced chips stop fading their cards first.
    /// </summary>
    public bool Set(string? text, IReadOnlyList<ArchImpactChipViewModel>? chips, string? tail)
    {
        chips ??= Array.Empty<ArchImpactChipViewModel>();
        if (string.Equals(Text, text, StringComparison.Ordinal) &&
            string.Equals(Tail, tail, StringComparison.Ordinal) &&
            Chips.Count == chips.Count &&
            Chips.Zip(chips).All(p => p.First.IsSameAs(p.Second)))
        {
            return false;
        }

        foreach (var old in Chips) old.SetHovered(false);
        Text = text;
        Chips = chips;
        Tail = tail;
        return true;
    }

    /// <summary>The property names a change raises, in order.</summary>
    public static readonly string[] PropertyNames =
    {
        nameof(IArchImpactCard.ArchImpactText),
        nameof(IArchImpactCard.HasArchImpact),
        nameof(IArchImpactCard.ArchImpactChips),
        nameof(IArchImpactCard.ArchImpactTail),
        nameof(IArchImpactCard.HasArchImpactTail)
    };
}
