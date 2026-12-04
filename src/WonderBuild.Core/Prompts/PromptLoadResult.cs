using System.Collections.Generic;

namespace WonderBuild.Core.Prompts;

/// <summary>Something wrong in a prompt file. <see cref="Id"/> is empty when the problem is the file itself.</summary>
public sealed record PromptProblem(string Id, string FileName, string Message);

/// <summary>The prompts read from a folder: the valid texts by id, and what is wrong with the rest.</summary>
public sealed class PromptLoadResult
{
    internal PromptLoadResult(
        string folder, IReadOnlyDictionary<string, string> texts, IReadOnlyList<PromptProblem> problems, IReadOnlyList<PromptProblem> warnings)
    {
        Folder = folder;
        Texts = texts;
        Problems = problems;
        Warnings = warnings;
    }

    public string Folder { get; }

    public IReadOnlyList<PromptProblem> Problems { get; }

    public bool HasProblems => Problems.Count > 0;

    /// <summary>Harmless findings that do not block loading, such as an id this version of the app does not use.</summary>
    public IReadOnlyList<PromptProblem> Warnings { get; }

    /// <summary>Prompt files this load copied from the defaults because the user's folder did not have them.</summary>
    public IReadOnlyList<string> AddedFiles { get; internal set; } = [];

    /// <summary>The valid prompts by id; a faulty or missing id is absent.</summary>
    internal IReadOnlyDictionary<string, string> Texts { get; }
}
