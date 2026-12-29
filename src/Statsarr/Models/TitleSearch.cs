using System.Globalization;
using System.Text;

namespace Statsarr.Models;

/// <summary>Finds titles by their words, in any order and without accents or punctuation: "uncharted 2022" finds "Uncharted (2022)".</summary>
public static class TitleSearch
{
    /// <summary>The text in small letters, with one space between words.</summary>
    public static string Plain(string? text)
    {
        var plain = new StringBuilder();
        foreach (var c in (text ?? "").Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c)) plain.Append(char.ToLowerInvariant(c));
            // "Ocean's" is one word. An accent belongs to the letter before it.
            else if (c is not ('\'' or '’') && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
        }
        return plain.ToString().TrimEnd();
    }

    /// <param name="plain">What <see cref="Plain"/> gives for a title.</param>
    public static bool Fits(string plain, string? search) => Plain(search).Split(' ').All(plain.Contains);

    /// <summary>How much two titles look alike, from 0 to 1.</summary>
    public static double Likeness(string? a, string? b)
    {
        HashSet<string> left = [.. Plain(a).Split(' ', StringSplitOptions.RemoveEmptyEntries)], right = [.. Plain(b).Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        return left.Count + right.Count == 0 ? 0 : 2.0 * left.Count(right.Contains) / (left.Count + right.Count);
    }

    /// <summary>What fits the search. Without one, everything by name, with the titles that look most like <paramref name="guess"/> first.</summary>
    /// <param name="titles">The names an item goes by. The first ones that fit are the most likely.</param>
    /// <param name="alsoFits">Adds a little for what a name can't say, such as the right year.</param>
    public static IEnumerable<T> Find<T>(IEnumerable<T> items, string? search, string? guess, Func<T, string> text, Func<T, string?[]> titles, Func<T, bool>? alsoFits = null)
    {
        if (!string.IsNullOrWhiteSpace(search)) items = items.Where(i => Fits(Plain(text(i)), search));
        if (string.IsNullOrWhiteSpace(guess)) return items.OrderBy(text, StringComparer.CurrentCultureIgnoreCase);
        return items.OrderByDescending(i =>
        {
            var likeness = titles(i).Max(t => Likeness(t, guess));
            return likeness < 0.5 ? 0 : likeness + (alsoFits?.Invoke(i) == true ? 0.5 : 0);
        }).ThenBy(text, StringComparer.CurrentCultureIgnoreCase);
    }
}
