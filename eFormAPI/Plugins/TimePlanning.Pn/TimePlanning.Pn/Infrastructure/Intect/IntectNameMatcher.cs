#nullable enable
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TimePlanning.Pn.Infrastructure.Intect;

public sealed record IntectNameMatch(int? UserEmploymentId, bool Ambiguous);

/// <summary>
/// Suggests the INTECT employment for a worker by name. Only a unique match among the active
/// employments is suggested; two or more with the same normalised name are ambiguous.
/// </summary>
public static class IntectNameMatcher
{
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// Compose (NFC), lower case, æ→ae ø→oe å→aa, strip diacritics, trim and collapse whitespace.
    /// </summary>
    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        // Composed first: a decomposed "å" (a + combining ring) would otherwise miss the
        // replacement below and lose its ring as a diacritic, "Ågård" becoming "agard".
        var lower = name.Normalize(NormalizationForm.FormC).ToLowerInvariant()
            .Replace("æ", "ae")
            .Replace("ø", "oe")
            .Replace("å", "aa");

        var builder = new StringBuilder(lower.Length);
        foreach (var c in lower.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return Whitespace.Replace(builder.ToString().Normalize(NormalizationForm.FormC), " ").Trim();
    }

    public static IntectNameMatch Match(string? workerName, IEnumerable<IntectEmployment> employments)
    {
        var key = Normalize(workerName);
        if (key.Length == 0)
        {
            return new IntectNameMatch(null, false);
        }

        var hits = employments
            .Where(e => e.IsActive && Normalize(e.FullName) == key)
            .Select(e => e.UserEmploymentId)
            .Distinct()
            .Take(2)
            .ToList();

        return hits.Count switch
        {
            1 => new IntectNameMatch(hits[0], false),
            0 => new IntectNameMatch(null, false),
            _ => new IntectNameMatch(null, true)
        };
    }
}
