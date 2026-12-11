using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Llm;

namespace WonderBuild.Presentation.ViewModels.Settings;

/// <summary>
/// One Quick add entry: everything a profile needs except the key. <see cref="BaseUrl"/> empty means the provider's own
/// endpoint (<c>LlmServiceFactory.ResolveEndpoint</c>); <see cref="PresetName"/> is a <see cref="ProviderPresets"/> entry.
/// </summary>
public sealed record QuickAddModel(
    string Name,
    string ProviderId,
    string BaseUrl,
    string ModelName,
    string PresetName,
    int ContextWindow = QuickAddModels.ApiContextWindow,
    bool NeedsApiKey = true)
{
    public override string ToString() => Name;
}

/// <summary>What the Quick add dialog was closed with: the entry and the key typed for it (empty when it needs none).</summary>
public sealed record QuickAddChoice(QuickAddModel Model, string ApiKey);

/// <summary>
/// The models Quick add offers, each with the quick model recommended for everyday tasks (docs/manual.md). The profile
/// it makes is an ordinary one: every value stays editable in Settings.
/// </summary>
public static class QuickAddModels
{
    public const int ApiContextWindow = 500_000;
    public const int LocalContextWindow = 256_000;
    public const int MaxOutputTokens = 100_000;

    public static IReadOnlyList<QuickAddModel> All { get; } = new[]
    {
        new QuickAddModel("Gemini", "gemini", string.Empty, "gemini-4-hydrogen", "Gemini API"),
        new QuickAddModel("ChatGPT", "openai", string.Empty, "gpt-6-luna", "OpenAI API"),
        new QuickAddModel("Claude", "anthropic", string.Empty, "claude-haiku-5-5", "Claude API"),
        new QuickAddModel("Muse", "openai", "https://" + ProviderPresets.MetaHost + "/v1", "muse-ember-1.1", "Meta Model API"),
        // A local OpenAI-compatible server (llama.cpp): no key, and no kept chats, which only the Contrepoint proxy has.
        new QuickAddModel("Qwen", "openai", "http://127.0.0.1:8080/v1", "qwen4-35b", "Local proxy",
            ContextWindow: LocalContextWindow, NeedsApiKey: false)
    };

    /// <summary>Where the entry's requests go, for the dialog's note.</summary>
    public static string EndpointOf(QuickAddModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return LlmServiceFactory.ResolveEndpoint(new ModelProviderConfig { ProviderId = model.ProviderId, BaseUrl = model.BaseUrl });
    }

    /// <summary>The entry's name, or the name with the first number from 2 that no profile in <paramref name="taken"/> has.</summary>
    public static string UniqueProfileName(QuickAddModel model, IEnumerable<string> taken)
    {
        ArgumentNullException.ThrowIfNull(model);
        var names = new HashSet<string>(taken ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(model.Name)) return model.Name;

        int number = 2;
        while (names.Contains($"{model.Name} {number}")) number++;
        return $"{model.Name} {number}";
    }

    /// <summary>
    /// The profile for <paramref name="model"/> under a name no profile in <paramref name="takenNames"/> has, with its
    /// preset's flags. The key is carried on the item only, as for every profile (it is never part of the config).
    /// </summary>
    public static AgentProfileItemViewModel CreateProfile(QuickAddModel model, string apiKey, IEnumerable<string> takenNames)
    {
        ArgumentNullException.ThrowIfNull(model);
        var preset = ProviderPresets.FindPreset(model.PresetName)
            ?? throw new InvalidOperationException($"Quick add entry '{model.Name}' names the unknown preset '{model.PresetName}'.");

        var item = new AgentProfileItemViewModel(new ModelProviderConfig
        {
            ProfileName = UniqueProfileName(model, takenNames),
            ProviderId = model.ProviderId,
            ModelName = model.ModelName,
            BaseUrl = model.BaseUrl,
            ContextWindow = model.ContextWindow,
            MaxOutputTokens = MaxOutputTokens,
            Temperature = 0.2
        });
        ProviderPresets.Apply(item, preset);
        item.ApiKey = model.NeedsApiKey ? (apiKey ?? string.Empty).Trim() : string.Empty;
        return item;
    }
}
