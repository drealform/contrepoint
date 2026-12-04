using WonderBuild.Core.Llm.Transport;

namespace WonderBuild.Core.Tests.Llm;

public sealed class LlmProviderRequestExceptionTests
{
    [Theory]
    [InlineData("[{\"error\": {\"code\": 400, \"message\": \"Please pass a valid API key\", \"status\": \"INVALID_ARGUMENT\"}}]", "Please pass a valid API key")]
    [InlineData("{\"error\": {\"message\": \"Incorrect API key provided\", \"type\": \"invalid_request_error\"}}", "Incorrect API key provided")]
    [InlineData("{\"error\": \"model not found\"}", "model not found")]
    [InlineData("{\"message\": \"rate limited\"}", "rate limited")]
    public void ExtractProviderMessage_ReadsObjectAndArrayPayloads(string body, string expected)
    {
        Assert.Equal(expected, LlmProviderRequestException.ExtractProviderMessage(body));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<html>Bad Gateway</html>")]
    [InlineData("[]")]
    [InlineData("{\"error\": {\"code\": 500}}")]
    public void ExtractProviderMessage_ReturnsNullForUnrecognizedPayloads(string? body)
    {
        Assert.Null(LlmProviderRequestException.ExtractProviderMessage(body));
    }

    [Fact]
    public void FromHttpResponse_UsesTheGoogleErrorMessage()
    {
        const string body = "{\"error\": {\"code\": 400, \"message\": \"API key not valid. Please pass a valid API key.\", \"status\": \"INVALID_ARGUMENT\"}}";

        var error = LlmProviderRequestException.FromHttpResponse(400, "Bad Request", body);

        Assert.Contains("400", error.Message);
        Assert.EndsWith("API key not valid. Please pass a valid API key.", error.Message);
        Assert.Equal(400, error.StatusCode);
        Assert.Equal(body, error.RawBody);
    }

    [Fact]
    public void Message_FallsBackToTheFirstLineOfTheSdkError()
    {
        var inner = new InvalidOperationException("Service request failed.\r\nStatus: 502 (Bad Gateway)\r\n");

        var error = new LlmProviderRequestException(502, null, "<html/>", inner);

        Assert.Contains("502", error.Message);
        Assert.EndsWith("Service request failed.", error.Message);
        Assert.DoesNotContain("Bad Gateway", error.Message);
    }
}
