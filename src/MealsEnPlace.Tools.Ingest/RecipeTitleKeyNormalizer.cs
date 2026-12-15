using System.Text;

namespace MealsEnPlace.Tools.Ingest;

/// <summary>
/// Computes a grouping key for a recipe title so that titles differing only by a
/// person's name, a hype word, case, punctuation or a trailing plural share one key (MEP-074).
/// The key is never displayed. The goal is consistency, not correct English.
/// </summary>
internal static class RecipeTitleKeyNormalizer
{
    private const string OldFashionedFirst = "old";
    private const string OldFashionedSecond = "fashioned";

    private static readonly HashSet<string> FillerWords = new(StringComparer.Ordinal)
    {
        "amazing", "aunt", "auntie", "best", "classic", "dad", "delicious", "easy", "ever", "famous",
        "favorite", "favourite", "grandfather", "grandma", "grandmother", "grandpa", "granny", "homemade",
        "mama", "mom", "mother", "mr", "mrs", "miss", "my", "nana", "nanny", "our", "papa", "perfect",
        "the", "ultimate", "uncle", "yummy"
    };

    private static readonly HashSet<string> ProtectedPossessives = new(StringComparer.Ordinal)
    {
        "baker's", "confectioner's", "devil's", "farmer's", "hunter's", "patrick's", "shepherd's",
        "tso's", "valentine's"
    };

    /// <summary>
    /// Returns the title key, or an empty string when the title is null, blank or has no usable characters.
    /// </summary>
    /// <param name="title">The raw recipe title.</param>
    public static string Compute(string? title)
    {
        var normalized = NormalizeCharacters(title);
        if (normalized.Count == 0)
        {
            return string.Empty;
        }

        if (normalized[^1] == "recipe")
        {
            normalized.RemoveAt(normalized.Count - 1);
        }

        var tokens = new List<string>(normalized);
        StripLeadingNoise(tokens);

        // A title that is only noise keeps its step 2 form.
        if (tokens.Count == 0)
        {
            tokens = normalized;
        }

        if (tokens.Count == 0)
        {
            return string.Empty;
        }

        tokens[^1] = Singularize(tokens[^1]);
        return string.Join(' ', tokens);
    }

    private static List<string> NormalizeCharacters(string? title)
    {
        var builder = new StringBuilder();
        foreach (var character in (title ?? string.Empty).ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character) || character == '\'' || character == ' ')
            {
                builder.Append(character);
            }
            else if (character == '’')
            {
                builder.Append('\'');
            }
            else if (character == '&')
            {
                builder.Append(" and ");
            }
            else if (char.IsWhiteSpace(character) || character == '-')
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static string Singularize(string token)
    {
        if (token.EndsWith("oes", StringComparison.Ordinal))
        {
            return token[..^2];
        }

        if (token.Length >= 4
            && token.EndsWith('s')
            && !token.EndsWith("ss", StringComparison.Ordinal)
            && !token.EndsWith("us", StringComparison.Ordinal)
            && !token.EndsWith("is", StringComparison.Ordinal))
        {
            return token[..^1];
        }

        return token;
    }

    private static void StripLeadingNoise(List<string> tokens)
    {
        while (tokens.Count > 0)
        {
            if (tokens.Count >= 2 && tokens[0] == OldFashionedFirst && tokens[1] == OldFashionedSecond)
            {
                tokens.RemoveRange(0, 2);
            }
            else if (FillerWords.Contains(tokens[0])
                || (tokens[0].EndsWith("'s", StringComparison.Ordinal) && !ProtectedPossessives.Contains(tokens[0])))
            {
                tokens.RemoveAt(0);
            }
            else
            {
                return;
            }
        }
    }
}
