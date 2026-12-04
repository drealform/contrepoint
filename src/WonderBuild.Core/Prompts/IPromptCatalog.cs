using System;

namespace WonderBuild.Core.Prompts;

/// <summary>The LLM instruction prompts, read from the user's prompt files (defaults ship in the bin folder).</summary>
public interface IPromptCatalog
{
    /// <summary>True once a set of prompts has been applied.</summary>
    bool IsLoaded { get; }

    /// <summary>The prompt text as written, placeholders included. Throws when nothing is loaded yet or the id is not defined.</summary>
    string Get(string id);

    /// <summary>The prompt with its declared placeholders filled in; every declared placeholder must be given, nothing else.</summary>
    string Format(string id, params (string Name, string Value)[] values);

    /// <summary>Raised after a set of prompts has been applied.</summary>
    event EventHandler? Reloaded;
}
