using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Core.Configuration;

/// <summary>
/// <see cref="Keyring"/> is the account for new writes. <see cref="Stored"/> is the previous keyring account and
/// the environment variable Settings names: the profile name in capitals with every character other than A–Z, 0–9 and _
/// replaced by _, plus _API_KEY ("Claude Opus" → CLAUDE_OPUS_API_KEY). <see cref="Legacy"/> is the raw profile name plus
/// _API_KEY: older saves stored the key under both, so it is still read (and moved to <see cref="Keyring"/>), and it
/// still works as an environment variable.
/// INVARIANT: Settings and every client lookup use these names, so the variable Settings shows is the one that is read.
/// </summary>
public static class ProfileApiKeyNames
{
    private static readonly Regex _otherCharacters = new(@"[^a-zA-Z0-9_]", RegexOptions.Compiled);

    public static string Keyring(string profileName)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        return "CONTREPOINT_PROFILE_V2_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileName)));
    }

    public static string Stored(string profileName)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        return _otherCharacters.Replace(profileName, "_").ToUpperInvariant() + "_API_KEY";
    }

    public static string Legacy(string profileName)
    {
        ArgumentNullException.ThrowIfNull(profileName);
        return profileName + "_API_KEY";
    }

    /// <summary>The previous account names, in lookup order.</summary>
    public static string[] For(string profileName) => [Stored(profileName), Legacy(profileName)];
}
