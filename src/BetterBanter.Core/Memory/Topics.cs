using BetterBanter.Core.Text;

namespace BetterBanter.Core.Memory;

/// <summary>
/// The subjects a villager has raised with the farmer. Each line the writer sends back carries a
/// few words naming what it was about. Those are kept with the line, shown to the writer the next
/// time so the villager moves on to something else, and used to pick an earlier thread to come
/// back to.
/// </summary>
public static class Topics
{
    /// <summary>The longest a subject is kept, in characters.</summary>
    public const int MaxLength = 80;

    /// <summary>How far back the subjects shown to the writer go, in days.</summary>
    public const int ListedDays = 28;

    /// <summary>How many subjects are shown to the writer.</summary>
    public const int ListedCount = 12;

    /// <summary>
    /// For how many days a subject is off limits outright. A draft that comes back to one inside
    /// this window is set aside, unless the villager was asked to pick that thread up.
    /// </summary>
    public const int RestDays = 7;

    /// <summary>Tidy the writer's note on what a line was about into a short plain phrase.</summary>
    public static string Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        string text = raw.Replace('\r', ' ').Replace('\n', ' ').Replace("*", "").Replace("#", "").Replace("\"", "").Trim();
        text = string.Join(" ", text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        text = text.Trim(' ', '.', ',', ';', ':', '-', '\'', '(', ')', '[', ']');
        if (text.Length > MaxLength)
        {
            int cut = text.LastIndexOf(' ', MaxLength);
            text = (cut > MaxLength / 2 ? text[..cut] : text[..MaxLength]).TrimEnd(' ', ',', ';', ':', '-');
        }

        // "nothing", "none" and the like mean the writer had no subject to name
        return text.ToLowerInvariant() is "nothing" or "none" or "n/a" or "na" or "nothing in particular" or "nothing much" ? "" : text;
    }

    /// <summary>Whether two notes name the same subject, going by the words that carry meaning.</summary>
    public static bool Same(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;

        HashSet<string> first = Words.Keywords(a);
        HashSet<string> second = Words.Keywords(b);
        if (first.Count == 0 || second.Count == 0)
            return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        int shared = first.Count(second.Contains);
        int union = first.Count + second.Count - shared;
        return (double)shared / union >= 0.6;
    }

    /// <summary>
    /// The subjects a villager has raised lately, most recent first, each listed once with the
    /// day it last came up.
    /// </summary>
    /// <param name="memory">The villager's memory.</param>
    /// <param name="today">Today, as days since the save began.</param>
    /// <param name="withinDays">How far back to look.</param>
    /// <param name="max">The most subjects to return.</param>
    public static List<SaidLine> Recent(VillagerMemory memory, int today, int withinDays = ListedDays, int max = ListedCount)
    {
        var recent = new List<SaidLine>();
        for (int i = memory.RecentLines.Count - 1; i >= 0 && recent.Count < max; i--)
        {
            SaidLine line = memory.RecentLines[i];
            if (string.IsNullOrWhiteSpace(line.Topic) || today - line.Day > withinDays)
                continue;
            if (recent.Any(listed => Same(listed.Topic, line.Topic)))
                continue;
            recent.Add(line);
        }
        return recent;
    }
}

/// <summary>
/// Decides when a villager comes back to something they said on an earlier day, and to what.
/// The choice is made here and not left to the writer, so that it happens at a steady rate and
/// each thread is picked up once.
/// </summary>
public static class FollowUps
{
    /// <summary>How old a line can be, in days, and still be come back to.</summary>
    public const int MaxAgeDays = 14;

    /// <summary>Whether a line is one the villager could still come back to.</summary>
    public static bool IsOpen(SaidLine line, int today)
    {
        return !string.IsNullOrWhiteSpace(line.Topic)
            && !line.IsFollowUp
            && line.FollowedUpDay < 0
            && line.Day < today
            && today - line.Day <= MaxAgeDays;
    }

    /// <summary>
    /// Choose the earlier line a villager comes back to this time, or null when this is an
    /// ordinary line.
    /// </summary>
    /// <param name="memory">The villager's memory.</param>
    /// <param name="today">Today, as days since the save began.</param>
    /// <param name="chance">How often to follow up when there is something to come back to, from 0 to 1.</param>
    /// <param name="seed">A value that is the same each time this same line is asked for, so a second attempt makes the same choice.</param>
    public static SaidLine? Pick(VillagerMemory memory, int today, double chance, int seed)
    {
        if (chance <= 0)
            return null;

        List<SaidLine> open = memory.RecentLines.Where(line => IsOpen(line, today)).ToList();
        if (open.Count == 0)
            return null;

        var random = new Random(seed);
        if (random.NextDouble() >= chance)
            return null;

        // something from the last day or two is likelier than something from a fortnight ago
        int Weight(SaidLine line) => MaxAgeDays + 1 - (today - line.Day);
        int roll = random.Next(open.Sum(Weight));
        foreach (SaidLine line in open)
        {
            roll -= Weight(line);
            if (roll < 0)
                return line;
        }
        return open[^1];
    }
}
