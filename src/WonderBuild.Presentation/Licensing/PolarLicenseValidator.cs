using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Licensing;

/// <summary>What a key check found.</summary>
public enum LicenseCheck
{
    /// <summary>Polar knows the key and it is granted.</summary>
    Valid,

    /// <summary>Polar does not know the key, or it is revoked, disabled or expired.</summary>
    Invalid,

    /// <summary>No answer to go by (no network, a timeout, a server error): try again later, never treat it as invalid.</summary>
    Unreachable
}

/// <summary>Checks a licence key.</summary>
public interface ILicenseValidator
{
    Task<LicenseCheck> ValidateAsync(string key, CancellationToken ct = default);
}

/// <summary>
/// Checks a key with Polar's customer-portal validate endpoint, which needs no token and is meant for public clients
/// such as a desktop app: only the key and the organization's (public) ID are sent. INVARIANT: the answer carries the
/// buyer's email and IDs; only its status is read, and nothing of it is logged or kept.
/// </summary>
public sealed class PolarLicenseValidator : ILicenseValidator
{
    /// <summary>Contrepoint's Polar organization (public; production).</summary>
    public const string OrganizationId = "6b070a34-44aa-4298-a4b3-d784751736c3";

    public const string ValidateUrl = "https://api.polar.sh/v1/customer-portal/license-keys/validate";

    /// <summary>Where a key is bought (pay what you want, $0 included).</summary>
    public const string CheckoutUrl = "https://buy.polar.sh/polar_cl_ecjNdHuwB8xQfGNEJE8IGMU13VnGLVgFcljbz1uUxXI";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http;
    private readonly string _url;
    private readonly string _organizationId;

    public PolarLicenseValidator(HttpClient? http = null, string url = ValidateUrl, string organizationId = OrganizationId)
    {
        _http = http ?? new HttpClient { Timeout = Timeout };
        _url = url;
        _organizationId = organizationId;
    }

    public async Task<LicenseCheck> ValidateAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        try
        {
            using var response = await _http.PostAsJsonAsync(_url, new { key, organization_id = _organizationId }, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity) return LicenseCheck.Invalid;
            if (!response.IsSuccessStatusCode) return LicenseCheck.Unreachable;

            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            // An answer without a text status is not one Polar documents: try again later, the key is not judged by it.
            if (body.RootElement.ValueKind != JsonValueKind.Object
                || !body.RootElement.TryGetProperty("status", out var status)
                || status.ValueKind != JsonValueKind.String)
            {
                return LicenseCheck.Unreachable;
            }
            return string.Equals(status.GetString(), "granted", StringComparison.OrdinalIgnoreCase)
                ? LicenseCheck.Valid
                : LicenseCheck.Invalid;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return LicenseCheck.Unreachable; // the client's timeout
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return LicenseCheck.Unreachable;
        }
    }
}
