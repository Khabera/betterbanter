namespace BetterBanter.Core.World;

/// <summary>How the game's names for its festivals read inside a sentence.</summary>
public static class FestivalNames
{
    /// <summary>
    /// Put a festival's name the way it would be said in English: "the Egg Festival" and "the
    /// Night Market", but "Spirit's Eve" and "SquidFest". In any other language the name is
    /// left as the game gives it.
    /// </summary>
    /// <param name="name">The name as the game shows it, such as "Egg Festival".</param>
    /// <param name="english">Whether the game is set to English.</param>
    public static string InSentence(string? name, bool english = true)
    {
        string text = (name ?? "").Trim();
        if (text.Length == 0 || !english)
            return text;
        if (text.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
            return text;

        string first = text.Split(' ')[0];
        bool possessive = first.EndsWith("'s", StringComparison.OrdinalIgnoreCase) || first.EndsWith("’s", StringComparison.OrdinalIgnoreCase);
        bool oneWordFest = !text.Contains(' ') && text.EndsWith("fest", StringComparison.OrdinalIgnoreCase);
        return possessive || oneWordFest ? text : "the " + text;
    }
}
