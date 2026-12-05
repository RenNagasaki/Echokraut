using System;
using System.Collections.Generic;

namespace Echokraut.Helper.Functional;

/// <summary>
/// Splits a long text into pieces small enough for one word-wrapped <c>TextNode</c> each: ATK stops rendering a
/// single MultiLine text node at roughly 500 px height (see <c>NativeChangelogWindow</c>).
/// </summary>
internal static class TextViewChunks
{
    public static IReadOnlyList<string> Split(string? text, int maxChars)
    {
        if (maxChars < 1) throw new ArgumentOutOfRangeException(nameof(maxChars), maxChars, "must be at least 1");
        if (string.IsNullOrEmpty(text)) return [""];

        var chunks = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            SplitLine(line, maxChars, chunks);
        return chunks;
    }

    private static void SplitLine(string line, int maxChars, List<string> chunks)
    {
        var pos = 0;
        while (line.Length - pos > maxChars)
        {
            var space = line.LastIndexOf(' ', pos + maxChars, maxChars + 1);
            if (space > pos)
            {
                chunks.Add(line[pos..space]);
                pos = space + 1;
                continue;
            }

            var cut = pos + maxChars;
            if (char.IsHighSurrogate(line[cut - 1]) && char.IsLowSurrogate(line[cut]))
                cut = cut - 1 > pos ? cut - 1 : cut + 1;
            chunks.Add(line[pos..cut]);
            pos = cut;
        }
        chunks.Add(line[pos..]);
    }
}
