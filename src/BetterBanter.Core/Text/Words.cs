using System.Text;

namespace BetterBanter.Core.Text;

/// <summary>Small text helpers shared by memory retrieval and the repetition check.</summary>
public static class Words
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "but", "not", "you", "your", "yours", "are", "was", "were", "has", "have", "had",
        "with", "that", "this", "these", "those", "from", "they", "them", "their", "she", "her", "hers", "him",
        "his", "its", "our", "out", "into", "onto", "about", "over", "under", "again", "then", "than", "when",
        "what", "which", "who", "whom", "why", "how", "all", "any", "some", "one", "two", "got", "get", "gave",
        "give", "just", "been", "being", "will", "would", "could", "should", "can", "did", "does", "doing",
        "too", "very", "also", "there", "here", "today", "day", "days", "ago", "farmer", "said", "say", "went",
        "came", "come", "going", "like", "liked", "more", "most", "much", "many", "now", "off", "only", "own",
        "same", "such", "until", "while", "year", "time", "it's", "i'm", "don't", "that's", "i've", "you're"
    };

    /// <summary>Split text into lower-case words, dropping punctuation.</summary>
    public static List<string> Tokenize(string? text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(text))
            return tokens;

        var current = new StringBuilder();
        foreach (char raw in text)
        {
            char c = char.ToLowerInvariant(raw);
            if (char.IsLetterOrDigit(c) || c == '\'')
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString().Trim('\''));
                current.Clear();
            }
        }
        if (current.Length > 0)
            tokens.Add(current.ToString().Trim('\''));

        tokens.RemoveAll(t => t.Length == 0);
        return tokens;
    }

    /// <summary>The meaningful words in a text: at least three letters and not a stop word.</summary>
    public static HashSet<string> Keywords(string? text)
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in Tokenize(text))
        {
            // "Pierre's" is about Pierre
            string token = raw.EndsWith("'s", StringComparison.Ordinal) ? raw[..^2] : raw;
            if (token.Length >= 3 && !StopWords.Contains(token))
                keywords.Add(Stem(token));
        }
        return keywords;
    }

    /// <summary>The meaningful words across several texts.</summary>
    public static HashSet<string> Keywords(IEnumerable<string?> texts)
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? text in texts)
            keywords.UnionWith(Keywords(text));
        return keywords;
    }

    /// <summary>
    /// How alike two lines are, from 0 (nothing shared) to 1 (same words), by overlap of their
    /// word sets.
    /// </summary>
    public static double Similarity(string? a, string? b)
    {
        var first = new HashSet<string>(Tokenize(a), StringComparer.OrdinalIgnoreCase);
        var second = new HashSet<string>(Tokenize(b), StringComparer.OrdinalIgnoreCase);
        if (first.Count == 0 || second.Count == 0)
            return 0;

        int shared = first.Count(second.Contains);
        int union = first.Count + second.Count - shared;
        return union == 0 ? 0 : (double)shared / union;
    }

    /// <summary>Whether two lines open with the same few words.</summary>
    public static bool SameOpening(string? a, string? b, int words = 5)
    {
        List<string> first = Tokenize(a);
        List<string> second = Tokenize(b);
        if (first.Count < words || second.Count < words)
            return false;
        for (int i = 0; i < words; i++)
        {
            if (!string.Equals(first[i], second[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    /// <summary>A very light stemmer, so "amethysts" matches "amethyst" and "fishing" matches "fish".</summary>
    private static string Stem(string word)
    {
        if (word.Length > 5 && word.EndsWith("ing", StringComparison.Ordinal))
            return word[..^3];
        if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal))
            return word[..^3] + "y";
        if (word.Length > 3 && word.EndsWith("s", StringComparison.Ordinal) && !word.EndsWith("ss", StringComparison.Ordinal))
            return word[..^1];
        return word;
    }
}
