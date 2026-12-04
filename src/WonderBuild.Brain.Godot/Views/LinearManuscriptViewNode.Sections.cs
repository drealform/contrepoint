using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using Godot;
using WonderBuild.Brain.Godot.Effects;
using WonderBuild.Brain.Godot.Themes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Brain.Godot.Views;

/// <summary>Builds the manuscript sections (consultation, plan root, defense, alternatives, mutations) and navigation state.</summary>
public partial class LinearManuscriptViewNode
{
    private void RefreshNavigation(LinearManuscriptCoordinator vm)
    {
        _navConsultationBtn.Visible = vm.IsConsultation;
        _navPlanRootBtn.Visible = vm.HasPlan;
        _navDefenseBtn.Visible = vm.HasChallenges;
        _navDefenseBtn.Text = $"Defense ({vm.TotalChallengesCount})";
        _navAlternativesBtn.Visible = vm.HasAlternatives;
        _navAlternativesBtn.Text = $"Alternatives ({vm.Alternatives.Count})";
        _navMutationsBtn.Visible = vm.HasMutations;
        _navMutationsBtn.Text = $"Mutations ({vm.FileGroups.Count} Files)";
    }

    private void BuildConsultationSection(LinearManuscriptCoordinator vm)
    {
        _secConsultation.Visible = vm.IsConsultation;
        if (!vm.IsConsultation || vm.AskVertex == null) return;

        bool isError = vm.AskVertex.IsError;
        string sigil = isError ? "⚠" : vm.AskVertex.IsTaskOutcome ? "☉" : "🕮";
        var titleColor = GodotStyleFactory.ParseHex(isError ? AccentDangerHex : AccentLightHex);
        var borderColor = GodotStyleFactory.ParseHex(isError ? AccentDangerHex : AccentPrimaryHex);

        _secConsultation.AddChild(CreateSectionHeader(
            $"{sigil} {vm.AskVertex.CodexTitle}", titleColor, vm.AskVertex.CodexSubtitle, borderColor, 12));
        _secConsultation.AddChild(WithBottomGap(CreateQuestionBanner(vm.AskVertex.UserPrompt), 16));

        foreach (var seg in vm.ConsultationSegments)
        {
            if (seg is ICodeResponseSegment codeSeg)
            {
                _secConsultation.AddChild(WithBottomGap(CreateConsultationCodeBlock(codeSeg), 14));
            }
            else
            {
                bool segError = isError || seg is ITextResponseSegment { IsError: true };
                _secConsultation.AddChild(WithBottomGap(CreateProseSegment(seg, segError), 12));
            }
        }
    }

    private void BuildPlanRootSection(LinearManuscriptCoordinator vm)
    {
        bool visible = vm.HasPlan && vm.RootVertex != null;
        _secPlanRoot.Visible = visible;
        if (!visible) return;

        _secPlanRoot.AddChild(CreateSectionHeader(
            "☉ SOVEREIGN PLAN ROOT",
            GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex),
            "Architectural Notes & Scope",
            BrassMuted(),
            12));
        // An empty plan (stopped before the model answered) says so instead of showing an empty notes card.
        _secPlanRoot.AddChild(vm.IsEmptyPlan
            ? CreateProseCard(LinearManuscriptCoordinator.EmptyPlanText, _palette.MutedTextHex)
            : CreateProseCard(vm.RootVertex!.ArchitecturalNotes, _palette.PrimaryAccentHex));
        if (vm.RootVertex.Revision is { } revision) _secPlanRoot.AddChild(CreateRevisionRow(vm.RootVertex, revision));
    }

    /// <summary>
    /// The change set's revision note and Revise, as on its graph card: offered while the change set has changes left
    /// to apply, closed behind "Revise…" until opened (or a challenge is pushed back). Typing never rebuilds the Codex.
    /// </summary>
    private Control CreateRevisionRow(ChangeSetRootVertex root, ChangeSetRevisionNote revision)
    {
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };

        var open = CreatePlanTaskButton("Revise…", () =>
        {
            if (revision.OpenCommand.CanExecute(null)) revision.OpenCommand.Execute(null);
        });
        open.TooltipText = "Run this task again with a note on what should change";
        open.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        box.AddChild(open);

        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", 6);
        var note = new LineEdit
        {
            Text = revision.Note,
            PlaceholderText = "Note for a revision: what should change in this change set",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        LineEdit.TextChangedEventHandler onNote = text => revision.Note = text;
        note.TextChanged += onNote;
        row.AddChild(note);

        var revise = CreatePlanTaskButton("Revise", () =>
        {
            if (revision.ReviseCommand.CanExecute(null)) revision.ReviseCommand.Execute(null);
        });
        revise.TooltipText = "Run this task again with the note. Its changes not applied yet are replaced by the new ones.";
        revise.Disabled = !revision.CanRevise;
        row.AddChild(revise);

        var close = CreatePlanTaskButton("✕", () =>
        {
            if (revision.CloseCommand.CanExecute(null)) revision.CloseCommand.Execute(null);
        });
        close.TooltipText = "Close (the note is kept)";
        row.AddChild(close);
        box.AddChild(row);

        void Sync()
        {
            box.Visible = root.OffersRevision;
            open.Visible = !revision.IsOpen;
            row.Visible = revision.IsOpen;
        }

        Sync();

        void OnRevisionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!GodotObject.IsInstanceValid(note) || !GodotObject.IsInstanceValid(revise)) return;
            if (e.PropertyName == nameof(ChangeSetRevisionNote.CanRevise)) revise.Disabled = !revision.CanRevise;
            if (e.PropertyName == nameof(ChangeSetRevisionNote.Note) && note.Text != revision.Note)
            {
                note.Text = revision.Note;
                note.CaretColumn = note.Text.Length;
            }

            if (e.PropertyName == nameof(ChangeSetRevisionNote.IsOpen))
            {
                Sync();
                if (revision.IsOpen && IsVisibleInTree()) note.CallDeferred(Control.MethodName.GrabFocus);
            }
        }

        void OnRootChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // Raised wherever the change set's completion is evaluated: the row follows on the main thread.
            if (e.PropertyName != nameof(ChangeSetRootVertex.OffersRevision)) return;
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(box)) Sync();
            }).CallDeferred();
        }

        revision.PropertyChanged += OnRevisionChanged;
        root.PropertyChanged += OnRootChanged;
        _contentTeardowns.Add(() =>
        {
            revision.PropertyChanged -= OnRevisionChanged;
            root.PropertyChanged -= OnRootChanged;
            if (GodotObject.IsInstanceValid(note)) note.TextChanged -= onNote;
        });
        return WithBottomGap(box, 4);
    }

    private void BuildDefenseSection(LinearManuscriptCoordinator vm)
    {
        _secDefense.Visible = vm.HasChallenges;
        if (!vm.HasChallenges) return;

        _secDefense.AddChild(CreateSectionHeader(
            "⚔ PROACTIVE DEFENSE HUB",
            GodotStyleFactory.ParseHex(DefenseHubHeaderHex),
            "Architectural Hazards & Bidirectional Sparring",
            GodotStyleFactory.ParseHex(DefenseHubBorderHex),
            12));

        foreach (var ch in vm.VisibleChallenges)
        {
            _secDefense.AddChild(CreateChallengeRowCard(ch));
        }

        if (!vm.HasCollapsedChallenges) return;

        _secDefense.AddChild(CreateToggleMinorChallengesButton(vm));

        if (!vm.IsCollapsedChallengesExpanded) return;

        foreach (var minor in vm.CollapsedChallenges)
        {
            var card = CreateChallengeRowCard(minor);
            card.Modulate = new Color(1f, 1f, 1f, 0.85f);
            _secDefense.AddChild(card);
        }
    }

    private Control CreateToggleMinorChallengesButton(LinearManuscriptCoordinator vm)
    {
        var toggleBtn = new Button
        {
            Text = vm.ToggleCollapsedChallengesButtonText,
            CustomMinimumSize = new Vector2(0, 24),
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
            FocusMode = FocusModeEnum.None
        };
        ApplyPrimaryDarkButton(toggleBtn, 11);

        void OnToggleMinor()
        {
            if (vm.ToggleCollapsedChallengesCommand.CanExecute(null))
            {
                vm.ToggleCollapsedChallengesCommand.Execute(null);
            }
        }

        toggleBtn.Pressed += OnToggleMinor;
        var juice = GodotVfxHelper.AttachButtonJuice(toggleBtn);
        _contentTeardowns.Add(() =>
        {
            juice.Invoke();
            if (GodotObject.IsInstanceValid(toggleBtn))
            {
                toggleBtn.Pressed -= OnToggleMinor;
            }
        });

        var wrapper = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        wrapper.AddThemeConstantOverride("margin_top", 4);
        wrapper.AddThemeConstantOverride("margin_bottom", 0);
        wrapper.AddChild(toggleBtn);
        return wrapper;
    }

    private void BuildAlternativesSection(LinearManuscriptCoordinator vm)
    {
        _secAlternatives.Visible = vm.HasAlternatives;
        if (!vm.HasAlternatives) return;

        _secAlternatives.AddChild(CreateSectionHeader(
            "☿ ARCHITECTURAL ALTERNATIVES & BRANCH PROPOSALS",
            GodotStyleFactory.ParseHex(AlternativesHubHeaderHex),
            "Sequential Branch Specifications & File Mutations",
            GodotStyleFactory.ParseHex(AlternativesHubBorderHex),
            16));

        foreach (var altSec in vm.AlternativeSections)
        {
            var block = new VBoxContainer();
            block.AddThemeConstantOverride("separation", 14);
            block.AddChild(CreateAlternativeBanner(altSec.Alternative));

            var nested = new MarginContainer();
            nested.AddThemeConstantOverride("margin_left", 16);
            var nestedBody = new VBoxContainer();
            nestedBody.AddThemeConstantOverride("separation", 18);
            foreach (var fg in altSec.FileGroups)
            {
                nestedBody.AddChild(CreateFileGroupSection(fg));
            }
            nested.AddChild(nestedBody);
            block.AddChild(nested);

            _secAlternatives.AddChild(WithBottomGap(block, 32));
        }
    }

    private void BuildMutationsSection(LinearManuscriptCoordinator vm)
    {
        bool visible = vm.HasMutations && !vm.HasAlternatives;
        _secMutations.Visible = visible;
        if (!visible) return;

        var brassBright = GodotStyleFactory.ParseHex(_palette.PrimaryAccentHex);
        _secMutations.AddChild(CreateSectionHeader(
            "CURATED MUTATIONS BY FILE", brassBright, "Topological Execution Order", brassBright, 16));

        foreach (var fg in vm.FileGroups)
        {
            _secMutations.AddChild(WithBottomGap(CreateFileGroupSection(fg), 20));
        }
    }
}
