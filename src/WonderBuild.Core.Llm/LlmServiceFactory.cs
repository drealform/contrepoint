using System;
using System.ClientModel;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Providers;

namespace WonderBuild.Core.Llm;

public sealed class LlmServiceFactory
{
    private readonly ConcurrentDictionary<string, ILlmClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly UserSettingsManager _settings;

    /// <param name="settings">Where profiles and stored API keys come from: the app's one settings object.</param>
    public LlmServiceFactory(UserSettingsManager settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }
    private string _activeProfileName = string.Empty;

    public ILlmClient? Current => 
        !string.IsNullOrEmpty(_activeProfileName) && _clients.TryGetValue(_activeProfileName, out var client)
            ? client
            : _clients.Values.FirstOrDefault();

    public void RegisterProvider(ModelProviderConfig config)
    {
        try
        {
            var client = CreateClientInstance(config);
            _clients[config.ProfileName] = client;

            if (string.IsNullOrEmpty(_activeProfileName))
            {
                _activeProfileName = config.ProfileName;
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Skipping agent profile '{ProfileName}'", config.ProfileName);
        }
    }

    public ILlmClient? CreateClientForProfile(ModelProviderConfig profile)
    {
        // 1. If already initialized and cached, return it directly
        if (_clients.TryGetValue(profile.ProfileName, out var existingClient))
        {
            return existingClient;
        }

        // 2. Otherwise resolve the key (secret store, then environment variable) if empty and instantiate. A stored key
        //    that cannot be read gives a client that reports why on every call; it is not cached, so the next call
        //    tries the keyring again.
        string resolvedKey;
        try
        {
            resolvedKey = string.IsNullOrWhiteSpace(profile.ApiKey)
                ? _settings.GetProfileApiKey(profile.ProfileName)
                : profile.ApiKey;
        }
        catch (WonderBuild.Core.Configuration.Secrets.SecretStoreException ex)
        {
            return new UnreadableKeyClient(profile, ex.Message);
        }

        var effectiveConfig = profile with { ApiKey = resolvedKey };
        var newClient = CreateClientInstance(effectiveConfig);

        // Cache for subsequent requests
        _clients[profile.ProfileName] = newClient;
        return newClient;
    }

    /// <summary>
    /// Creates a fresh <see cref="ILlmClient"/> directly from <paramref name="profile"/> without reading from or
    /// mutating the cached profile table, so unsaved draft edits (API key, endpoint, model, request flags) take effect.
    /// </summary>
    public ILlmClient CreateUncachedClientForProfile(ModelProviderConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        string resolvedKey;
        try
        {
            resolvedKey = string.IsNullOrWhiteSpace(profile.ApiKey)
                ? _settings.GetProfileApiKey(profile.ProfileName)
                : profile.ApiKey;
        }
        catch (WonderBuild.Core.Configuration.Secrets.SecretStoreException ex)
        {
            return new UnreadableKeyClient(profile, ex.Message);
        }

        var effectiveConfig = profile with { ApiKey = resolvedKey };
        return CreateClientInstance(effectiveConfig);
    }

    public static string ResolveEndpoint(ModelProviderConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.BaseUrl)) return config.BaseUrl;
        return config.ProviderId.ToLowerInvariant() switch
        {
            "ollama" => "http://localhost:11434/v1",
            "deepseek" => "https://api.deepseek.com/v1",
            "gemini" => "https://generativelanguage.googleapis.com/v1beta/models",
            "gemini-openai" => "https://generativelanguage.googleapis.com/v1beta/openai/",
            "kimi" => "https://api.moonshot.ai/v1",
            "glm" => "https://open.bigmodel.cn/api/paas/v4",
            ClaudeClient.Provider or "claude" => "https://api.anthropic.com",
            _ => "https://api.openai.com/v1"
        };
    }

    private static ILlmClient CreateClientInstance(ModelProviderConfig config)
    {
        return config.ProviderId.ToLowerInvariant() switch
        {
            "gemini" => new GeminiClient(config),
            ClaudeClient.Provider or "claude" => new ClaudeClient(config),
            "gemini-openai" => CreateOpenAiExtensionClient(config with
            {
                BaseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? "https://generativelanguage.googleapis.com/v1beta/openai/" : config.BaseUrl
            }),
            "ollama" => CreateOpenAiExtensionClient(config with
            { 
                BaseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? "http://localhost:11434/v1" : config.BaseUrl
            }),
            "deepseek" => CreateOpenAiExtensionClient(config with 
            { 
                BaseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? "https://api.deepseek.com/v1" : config.BaseUrl
            }),
            "glm" => CreateOpenAiExtensionClient(config with
            {
                BaseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? "https://open.bigmodel.cn/api/paas/v4/" : config.BaseUrl
            }),
            "kimi" => CreateOpenAiExtensionClient(config with
            {
                BaseUrl = string.IsNullOrWhiteSpace(config.BaseUrl) ? "https://api.moonshot.ai/v1" : config.BaseUrl
            }),
            _ => CreateOpenAiExtensionClient(config)
        };
    }

    private static ExtensionAiChatClientAdapter CreateOpenAiExtensionClient(ModelProviderConfig config)
    {
        var apiKey = string.IsNullOrWhiteSpace(config.ApiKey) ? "ollama-local" : config.ApiKey;

        var options = new OpenAIClientOptions
        {
            RetryPolicy = new System.ClientModel.Primitives.ClientRetryPolicy(maxRetries: 0),
            NetworkTimeout = TimeSpan.FromMinutes(3)
        };
        options.AddPolicy(new OpenAiPromptCachePolicy(), System.ClientModel.Primitives.PipelinePosition.PerCall);
        var usageLimitsPolicy = new ProviderUsageLimitsPolicy();
        options.AddPolicy(usageLimitsPolicy, System.ClientModel.Primitives.PipelinePosition.PerCall);

        if (!string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            options.Endpoint = new Uri(config.BaseUrl.TrimEnd('/') + "/");
        }

        var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey), options);
        bool responses = config.UsesOpenAiResponses;
#pragma warning disable OPENAI001 // The Responses client is marked experimental in this SDK version.
        IChatClient extensionChatClient = responses
            ? openAiClient.GetResponsesClient().AsIChatClient(config.ModelName)
            : openAiClient.GetChatClient(config.ModelName).AsIChatClient();
#pragma warning restore OPENAI001

        return new ExtensionAiChatClientAdapter(
            providerId: config.ProviderId,
            defaultModel: config.ModelName,
            innerClient: extensionChatClient,
            contextWindow: config.ContextWindow,
            useStrictJsonSchema: config.UseStrictJsonSchema,
            passReasoningEffort: config.PassReasoningEffort,
            usageLimitsSource: () => usageLimitsPolicy.Latest,
            explicitCacheBreakpoints: UsesOpenAiCacheBreakpoints(config),
            useResponsesApi: responses);
    }

    /// <summary>
    /// OpenAI's own API with a cache setting on: Brain's cache markers are sent as
    /// <c>prompt_cache_breakpoint</c>. Never for other OpenAI-compatible endpoints (local gateways, proxies, other
    /// providers), which may reject the field, nor for proxy-chat profiles.
    /// </summary>
    public static bool UsesOpenAiCacheBreakpoints(ModelProviderConfig config) =>
        string.Equals(config.ProviderId, "openai", StringComparison.OrdinalIgnoreCase)
        && !config.KeepProxyChats
        && (config.CacheDiscoveryOutline || config.CacheRunContext)
        && IsOpenAiApi(config.BaseUrl);

    internal static bool IsOpenAiApi(string? baseUrl) => ModelProviderConfig.IsOpenAiHost(baseUrl);

    public Task InitializeFromSettingsAsync()
    {
        var settingsMgr = _settings;
        // Current is the one in-memory settings object the app edits and saves. Re-reading the file here would swap in
        // a new object and silently drop any edit made to the old one meanwhile (startup runs this in the background).
        var settings = settingsMgr.Current;

        _clients.Clear();

        foreach (var profile in settings.AgentProfiles)
        {
            string apiKey;
            try
            {
                apiKey = settingsMgr.GetProfileApiKey(profile.ProfileName);
            }
            catch (WonderBuild.Core.Configuration.Secrets.SecretStoreException ex)
            {
                // The profile stays selectable and says why it cannot run, rather than quietly using another key.
                Serilog.Log.Warning("[Secrets] The stored key of profile {Profile} cannot be read: {Reason}", profile.ProfileName, ex.Message);
                _clients[profile.ProfileName] = new UnreadableKeyClient(profile, ex.Message);
                if (string.IsNullOrEmpty(_activeProfileName)) _activeProfileName = profile.ProfileName;
                continue;
            }
            RegisterProvider(profile with { ApiKey = apiKey });
        }

        if (!string.IsNullOrEmpty(settings.ActiveProfileName) && _clients.ContainsKey(settings.ActiveProfileName))
        {
            _activeProfileName = settings.ActiveProfileName;
        }
        else if (settings.AgentProfiles.Count > 0)
        {
            _activeProfileName = settings.AgentProfiles[0].ProfileName;
        }

        return Task.CompletedTask;
    }

    public void SetActiveProfile(string profileName)
    {
        if (!_clients.ContainsKey(profileName))
        {
            throw new ArgumentException($"Profile '{profileName}' has not been registered.", nameof(profileName));
        }
        _activeProfileName = profileName;
    }
}