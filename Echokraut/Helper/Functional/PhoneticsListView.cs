using System;
using System.Collections.Generic;
using System.Linq;
using Echokraut.DataClasses;

namespace Echokraut.Helper.Functional;

internal static class PhoneticsListView
{
    // Explicit comparer so the order does not depend on the current culture.
    public static List<PhoneticCorrection> Filter(IEnumerable<PhoneticCorrection> all, string? original, string? corrected)
    {
        var orig = original?.Trim() ?? "";
        var corr = corrected?.Trim() ?? "";
        return all
            .Where(c => orig.Length == 0 || c.OriginalText.Contains(orig, StringComparison.OrdinalIgnoreCase))
            .Where(c => corr.Length == 0 || c.CorrectedText.Contains(corr, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.OriginalText, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
