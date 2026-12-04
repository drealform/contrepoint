using System;
using System.Collections.Generic;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using Xunit;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// Invariants of the nodes a change touches reach code generation (pinned or not), and a pinned subsystem without a
/// Level 1 map scopes the run by its folders.
/// </summary>
public class ArchRunScopeTouchAndFolderTests
{
    private static readonly ArchStepNode RunStep = new(
        "step:run", "sub:core", "Run", "Runs the engine.",
        Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", "h") },
        InvariantNote: "Never block the UI thread");

    private static WorkspaceArchitectureRecord Record(string? coreNote = "Core stays UI-free", string? uiNote = null, bool coreMapped = true) =>
        new("ws-touch", null,
            new[]
            {
                new ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core", InvariantNote: coreNote,
                    Level1Graph: coreMapped ? new ArchLevel1Graph("sub:core", new[] { RunStep }, Array.Empty<ArchStepEdge>()) : null),
                new ArchSubsystemNode("sub:ui", "Ui", "Shell", new[] { "src/Ui/**" }, "src/Ui", InvariantNote: uiNote),
                new ArchSubsystemNode("sub:data", "Data", "Storage", new[] { "src/Data/**" }, "src/Data")
            },
            Array.Empty<ArchSubsystemEdge>());

    [Fact]
    public void A_change_in_an_unpinned_subsystem_brings_its_invariant_and_its_steps()
    {
        string? text = ArchRunScopeBuilder.CodeGenTextForChanges(null, Record(), symbolMap: null, new[] { "src/Core/Engine.cs" });

        Assert.NotNull(text);
        Assert.Contains("- Core ▸ Run: Never block the UI thread", text);
        Assert.Contains("- Core: Core stays UI-free", text);
        Assert.DoesNotContain("- Ui", text);
    }

    [Fact]
    public void A_new_file_maps_to_the_subsystem_that_owns_its_folder()
    {
        string? text = ArchRunScopeBuilder.CodeGenTextForChanges(null, Record(uiNote: "Bindings only"), symbolMap: null, new[] { "src/Ui/NewPanel.cs" });

        Assert.Equal("=== INVARIANTS OF THE PARTS THESE CHANGES TOUCH (keep these too) ===\n- Ui: Bindings only", text);
    }

    [Fact]
    public void Nothing_touched_with_a_note_leaves_the_pinned_text_as_it_was()
    {
        const string pinned = "=== PINNED ARCHITECTURAL INVARIANTS (the changes must keep these) ===\n- Forbidden dependency: Core → Ui";

        Assert.Same(pinned, ArchRunScopeBuilder.CodeGenTextForChanges(pinned, Record(), symbolMap: null, new[] { "src/Data/Repo.cs" }));
        Assert.Null(ArchRunScopeBuilder.CodeGenTextForChanges(null, Record(coreNote: null, coreMapped: false), symbolMap: null, new[] { "src/Core/Engine.cs" }));
        Assert.Null(ArchRunScopeBuilder.CodeGenTextForChanges(null, architecture: null, symbolMap: null, new[] { "src/Core/Engine.cs" }));
    }

    [Fact]
    public void A_pinned_invariant_is_not_repeated_in_the_touched_part()
    {
        var record = Record();
        var scope = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(record, new[] { "sub:core" }, ArchNodeScopeMode.Seeded), symbolMap: null);

        string? text = ArchRunScopeBuilder.CodeGenTextForChanges(scope!.CodeGenScopeText, record, symbolMap: null, new[] { "src/Core/Engine.cs" });

        Assert.Single(text!.Split('\n'), l => l.Contains("Core stays UI-free"));
        Assert.Contains("- Core ▸ Run: Never block the UI thread", text); // the step was not pinned, so it is added
    }

    [Fact]
    public void A_scoped_run_names_the_subsystems_it_leaves_out()
    {
        string? Text(params string[] pins) =>
            ArchRunScopeBuilder.Resolve(new ArchScopeSelection(Record(), pins, ArchNodeScopeMode.Seeded), symbolMap: null)?.ArchitecturalScopeText;

        Assert.Contains("Outside this scope (not loaded): Core, Data. If the task needs one of them, say so in a challenge", Text("sub:ui"));
        Assert.Contains("Outside this scope (not loaded): Ui, Data.", Text("step:run"));   // a pinned step keeps its subsystem in scope
        Assert.DoesNotContain("Outside this scope", Text("sub:core", "sub:ui", "sub:data"));
    }

    [Fact]
    public void Pinning_an_unmapped_subsystem_scopes_the_run_by_its_folders()
    {
        var selection = new ArchScopeSelection(Record(coreMapped: false), new[] { "sub:ui" }, ArchNodeScopeMode.Seeded);

        var (patterns, names) = ArchRunScopeBuilder.FolderScopeFor(selection, folderPatterns: null, Array.Empty<string>());

        Assert.Equal(new[] { "src/Ui/**" }, patterns);
        Assert.Equal(new[] { "▣ Ui" }, names);
    }

    [Fact]
    public void Mixed_pins_join_every_pinned_folder_and_the_selected_folder_scopes()
    {
        var selection = new ArchScopeSelection(Record(), new[] { "sub:ui", "step:run" }, ArchNodeScopeMode.Seeded);

        var (patterns, names) = ArchRunScopeBuilder.FolderScopeFor(selection, new[] { "tools/**" }, new[] { "Tools" });

        Assert.Equal(new[] { "tools/**", "src/Core/**", "src/Ui/**" }, patterns);
        Assert.Equal(new[] { "Tools", "▣ Core", "▣ Ui" }, names);
    }

    [Fact]
    public void A_workspace_root_project_never_widens_or_narrows_the_folder_scope()
    {
        var record = Record() with
        {
            Subsystems = Record().Subsystems
                .Append(new ArchSubsystemNode("sub:root", "Root", "s", new[] { "**" }, "."))
                .Append(new ArchSubsystemNode("sub:blank", "Blank", "s", new[] { "  ", ".\\**" }, "x"))
                .ToList()
        };
        var userScope = new[] { "tools/**" };
        var names = new[] { "Tools" };

        var root = ArchRunScopeBuilder.FolderScopeFor(new ArchScopeSelection(record, new[] { "sub:root", "sub:blank" }, ArchNodeScopeMode.Seeded), userScope, names);
        Assert.Same(userScope, root.Patterns);       // "**" would have opened the whole repository
        Assert.Same(names, root.Names);
        Assert.Empty(ArchRunScopeBuilder.PinnedFolderPatterns(new ArchScopeSelection(record, new[] { "sub:root" }, ArchNodeScopeMode.Seeded)));

        var mixed = ArchRunScopeBuilder.FolderScopeFor(new ArchScopeSelection(record, new[] { "sub:root", "sub:ui" }, ArchNodeScopeMode.Seeded), null, Array.Empty<string>());
        Assert.Equal(new[] { "src/Ui/**" }, mixed.Patterns);
        Assert.Equal(new[] { "▣ Ui" }, mixed.Names);
    }

    [Fact]
    public void A_pinned_steps_files_join_a_folder_scope_that_does_not_cover_them()
    {
        // A step of a workspace-root project ("**" narrows nothing), and a Core step anchored outside src/Core.
        var rootStep = new ArchStepNode("step:main", "sub:root", "Main", "Starts.", Anchors: new[] { new ArchAnchor("app/Main.cs", "Main", "method", "h") });
        var strayStep = new ArchStepNode("step:stray", "sub:core", "Stray", "s",
            Anchors: new[] { new ArchAnchor("shared/Util.cs", "Util", "class", "h"), new ArchAnchor("src/Core/Engine.cs", "Engine", "class", "h") });
        var record = Record() with
        {
            Subsystems = Record().Subsystems
                .Select(s => s.Id == "sub:core" ? s with { Level1Graph = new ArchLevel1Graph("sub:core", new[] { RunStep, strayStep }, Array.Empty<ArchStepEdge>()) } : s)
                .Append(new ArchSubsystemNode("sub:root", "Root", "s", new[] { "**" }, ".",
                    Level1Graph: new ArchLevel1Graph("sub:root", new[] { rootStep }, Array.Empty<ArchStepEdge>())))
                .ToList()
        };
        var tools = new[] { "tools/**" };

        var root = ArchRunScopeBuilder.FolderScopeFor(new ArchScopeSelection(record, new[] { "step:main" }, ArchNodeScopeMode.Seeded), tools, new[] { "Tools" });
        Assert.Equal(new[] { "tools/**", "app/Main.cs" }, root.Patterns);
        Assert.Equal(new[] { "Tools" }, root.Names);

        // Only the file no folder covers is added; src/Core/Engine.cs is under the pinned project's folder.
        var stray = ArchRunScopeBuilder.FolderScopeFor(new ArchScopeSelection(record, new[] { "step:stray" }, ArchNodeScopeMode.Seeded), tools, new[] { "Tools" });
        Assert.Equal(new[] { "tools/**", "src/Core/**", "shared/Util.cs" }, stray.Patterns);

        // The whole workspace already sees every file: nothing to add.
        Assert.Null(ArchRunScopeBuilder.FolderScopeFor(new ArchScopeSelection(record, new[] { "step:main" }, ArchNodeScopeMode.Seeded), null, Array.Empty<string>()).Patterns);
    }

    [Fact]
    public void A_touched_invariant_is_kept_when_only_a_longer_label_with_the_same_note_is_pinned()
    {
        const string note = "Stays UI-free\nand never blocks";
        var record = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core", InvariantNote: note),
            new ArchSubsystemNode("sub:orch", "Core.Orchestration", "s", new[] { "src/Orch/**" }, "src/Orch", InvariantNote: note)
        }, Array.Empty<ArchSubsystemEdge>());
        var pinned = ArchRunScopeBuilder.Resolve(new ArchScopeSelection(record, new[] { "sub:orch" }, ArchNodeScopeMode.Seeded), symbolMap: null)!.CodeGenScopeText;

        string? text = ArchRunScopeBuilder.CodeGenTextForChanges(pinned, record, symbolMap: null, new[] { "src/Core/A.cs", "src/Orch/B.cs" });

        Assert.Contains($"- Core: {note}", text);                                    // not mistaken for Core.Orchestration's line
        Assert.Single(text!.Split("- Core.Orchestration", StringSplitOptions.None).Skip(1)); // the pinned one is not repeated
    }

    [Fact]
    public void A_mapped_pin_scopes_the_run_by_its_folders_too_and_names_its_steps_files()
    {
        IReadOnlyList<string>? folders = null;
        var names = Array.Empty<string>();
        var selection = new ArchScopeSelection(Record(), new[] { "sub:core" }, ArchNodeScopeMode.Seeded);

        var mapped = ArchRunScopeBuilder.FolderScopeFor(selection, folders, names);
        var none = ArchRunScopeBuilder.FolderScopeFor(null, folders, names);

        Assert.Equal(new[] { "src/Core/**" }, mapped.Patterns);
        Assert.Equal(new[] { "▣ Core" }, mapped.Names);
        Assert.Null(none.Patterns);
        Assert.Contains("    - Run: src/Core/Engine.cs", ArchRunScopeBuilder.Resolve(selection, symbolMap: null)!.ArchitecturalScopeText);
    }

    [Fact]
    public void A_focused_step_seeds_its_anchors_and_keeps_its_subsystem_out_of_the_outside_line()
    {
        var scope = ArchRunScopeBuilder.Resolve(
            new ArchScopeSelection(Record(), Array.Empty<string>(), ArchNodeScopeMode.Seeded, FocusNodeIds: new[] { "step:run" }), symbolMap: null);

        Assert.NotNull(scope);
        Assert.Equal(new[] { "src/Core/Engine.cs" }, scope!.SeededFilePaths);
        Assert.Contains("[Step (Step)] Core ▸ Run", scope.ArchitecturalScopeText);
        Assert.Contains("Outside this scope (not loaded): Ui, Data.", scope.ArchitecturalScopeText);
    }

    [Fact]
    public void A_focused_subsystem_counts_as_in_scope_like_a_pin()
    {
        var scope = ArchRunScopeBuilder.Resolve(
            new ArchScopeSelection(Record(), new[] { "sub:ui" }, ArchNodeScopeMode.Seeded, FocusNodeIds: new[] { "sub:data", "sub:ui" }), symbolMap: null);

        Assert.Contains("Outside this scope (not loaded): Core.", scope!.ArchitecturalScopeText);
        Assert.Equal(new[] { "sub:ui", "sub:data" }, scope.SelectedNodeIds);   // pins and focus combine without duplicates
    }

    [Fact]
    public void A_focused_unmapped_subsystem_narrows_the_folder_scope_like_a_pin()
    {
        var selection = new ArchScopeSelection(Record(coreMapped: false), Array.Empty<string>(), ArchNodeScopeMode.Seeded, FocusNodeIds: new[] { "sub:ui" });

        var (patterns, names) = ArchRunScopeBuilder.FolderScopeFor(selection, folderPatterns: null, Array.Empty<string>());

        Assert.Equal(new[] { "src/Ui/**" }, patterns);
        Assert.Equal(new[] { "▣ Ui" }, names);
        Assert.Equal(new[] { "src/Ui/**" }, ArchRunScopeBuilder.PinnedFolderPatterns(selection));
    }
}
