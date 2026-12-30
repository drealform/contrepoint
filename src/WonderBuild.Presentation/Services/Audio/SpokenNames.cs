using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WonderBuild.Presentation.Services.Audio;

/// <summary>
/// Writes the dots inside names the way they are said in English: "flow.py" is "flow dot P-Y". Phonon takes such a dot for
/// the end of a sentence and pauses for up to half a second (measured with version 0.10.2).
/// </summary>
public static partial class SpokenNames
{
    // A name with dots inside (settings.json, .config.json), or a word after a leading dot (.gitignore, Call().Result).
    [GeneratedRegex(@"(?<![\w.])\.?\w+(?:\.\w+)+|(?<![\w.])\.\p{L}\w*")]
    private static partial Regex DottedName();

    // "py", "cs", "html": without a vowel an extension is spelled out.
    [GeneratedRegex("^[b-df-hj-np-tv-z]{2,4}$")]
    private static partial Regex SpelledExtension();

    public static string InEnglish(string text) => DottedName().Replace(text, match =>
    {
        bool leadingDot = match.Value[0] == '.';
        var parts = match.Value.TrimStart('.').Split('.');
        if (!leadingDot && parts.All(part => part.Length == 1)) return match.Value; // e.g, U.S

        var spoken = new StringBuilder();
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0 || leadingDot)
            {
                bool inNumber = char.IsDigit(parts[i][0]); // 1.1.2, net10.0
                bool startsWord = i == 0 && (match.Index == 0 || char.IsWhiteSpace(text[match.Index - 1]));
                spoken.Append(inNumber ? "." : startsWord ? "dot " : " dot ");
            }
            bool isExtension = i == parts.Length - 1 && SpelledExtension().IsMatch(parts[i]);
            spoken.Append(isExtension ? string.Join('-', parts[i].ToUpperInvariant().ToCharArray()) : parts[i]);
        }
        return spoken.ToString();
    });
}
