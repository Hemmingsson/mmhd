using System.Text.RegularExpressions;

namespace MusicHoarder.Api.Metadata;

internal sealed partial record ReleaseFilenameSuggestion(string Label, string CatalogNumber)
{
    // Require all three credits, a label-like suffix and a bracketed alphanumeric catalog code.
    // This is weak evidence presented for review, never input to an automatic release match.
    [GeneratedRegex(@"^(?<label>[^\[\]]{1,100} (?:Records|Recordings|Music|Disques))\s+[-–—]\s+(?<artist>.+?)\s+[-–—]\s+.+?\s+\[(?<catalog>[A-Z]{2,12}[- ]?\d{2,8}[A-Z]?)\]$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    internal static ReleaseFilenameSuggestion? From(string fileName)
    {
        var match = Pattern().Match(Path.GetFileNameWithoutExtension(fileName));
        return match.Success ? new(match.Groups["label"].Value.Trim(), match.Groups["catalog"].Value) : null;
    }
}
