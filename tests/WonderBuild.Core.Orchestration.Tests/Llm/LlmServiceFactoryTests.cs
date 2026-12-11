using System;
using WonderBuild.Core.Llm;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

public sealed class LlmServiceFactoryTests
{
    [Theory]
    [InlineData("Gemini", "https://generativelanguage.googleapis.com/v1beta/models")]
    [InlineData("custom-unknown", "https://api.openai.com/v1")]
    public void ResolveEndpoint_DefaultProviderMappings_ResolvesExpectedUrl(string providerId, string expectedUrl)
    {
        var config = new ModelProviderConfig
        {
            ProviderId = providerId,
            ModelName = "test-model"
        };

        var endpoint = LlmServiceFactory.ResolveEndpoint(config);
        Assert.Equal(expectedUrl, endpoint);
    }

    [Fact]
    public void ResolveEndpoint_CustomBaseUrlSpecified_TakesPrecedenceOverProviderId()
    {
        var config = new ModelProviderConfig
        {
            ProviderId = "deepseek",
            BaseUrl = "https://my-proxy.company.internal/v1"
        };

        var endpoint = LlmServiceFactory.ResolveEndpoint(config);
        Assert.Equal("https://my-proxy.company.internal/v1", endpoint);
    }

    [Fact]
    public void SetActiveProfile_UnregisteredProfile_ThrowsArgumentException()
    {
        var factory = new LlmServiceFactory(TestSettings.NewManager());

        var ex = Assert.Throws<ArgumentException>(() => factory.SetActiveProfile("NonExistentProfile"));
        Assert.Contains("NonExistentProfile", ex.Message);
    }
}
