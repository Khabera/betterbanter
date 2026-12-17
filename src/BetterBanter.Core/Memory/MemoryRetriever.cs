using BetterBanter.Core.Text;

namespace BetterBanter.Core.Memory;

/// <summary>
/// Picks the handful of memories worth showing the writer for one line of dialogue.
///
/// A villager's running summary carries the long view. This picks the specific moments: what
/// happened most recently, what mattered most, what today's scene would bring to mind (the same
/// item, place, festival or person), and what happened on this date in an earlier year.
/// Scoring is by plain keyword overlap, which costs nothing and runs offline.
/// </summary>
public static class MemoryRetriever
{
    /// <summary>Pick the most relevant memories, returned oldest first.</summary>
    /// <param name="events">The villager's remembered events.</param>
    /// <param name="sceneKeywords">Meaningful words from the current scene (see <see cref="Words.Keywords(string?)"/>).</param>
    /// <param name="today">Today as days since the save began.</param>
    /// <param name="season">The current season in lower case.</param>
    /// <param name="dayOfMonth">The current day of the month.</param>
    /// <param name="limit">The most memories to return.</param>
    public static List<MemoryEvent> Select(IReadOnlyList<MemoryEvent> events, ISet<string> sceneKeywords, int today, string season, int dayOfMonth, int limit)
    {
        if (events.Count == 0 || limit <= 0)
            return new List<MemoryEvent>();

        var scored = new List<(MemoryEvent Event, double Score)>(events.Count);
        foreach (MemoryEvent memoryEvent in events)
            scored.Add((memoryEvent, Score(memoryEvent, sceneKeywords, today, season, dayOfMonth)));

        return scored
            .OrderByDescending(s => s.Score)
            .ThenByDescending(s => s.Event.Day)
            .Take(limit)
            .Select(s => s.Event)
            .OrderBy(e => e.Day)
            .ToList();
    }

    /// <summary>How strongly a memory should surface right now.</summary>
    public static double Score(MemoryEvent memoryEvent, ISet<string> sceneKeywords, int today, string season, int dayOfMonth)
    {
        int age = Math.Max(0, today - memoryEvent.Day);

        // what mattered
        double score = memoryEvent.Importance;

        // what's fresh: strong for the last few days, fading over a couple of weeks
        score += 4.0 * Math.Exp(-age / 5.0);

        // what the scene brings to mind
        if (sceneKeywords.Count > 0)
        {
            HashSet<string> own = Words.Keywords(memoryEvent.Tags.Append(memoryEvent.Text));
            int shared = own.Count(sceneKeywords.Contains);
            score += Math.Min(shared, 3) * 2.0;
        }

        // this day in an earlier year
        if (age >= 100 && memoryEvent.DayOfMonth == dayOfMonth && string.Equals(memoryEvent.Season, season, StringComparison.OrdinalIgnoreCase))
            score += 4.0;

        // details the nightly summary already carries matter a little less
        if (memoryEvent.Summarized && memoryEvent.Importance < 4)
            score -= 0.5;

        return score;
    }

    /// <summary>Describe how long ago something happened, the way a person would say it.</summary>
    public static string Ago(int today, int day)
    {
        int age = today - day;
        if (age <= 0)
            return "earlier today";
        if (age == 1)
            return "yesterday";
        if (age < 7)
            return $"{age} days ago";
        if (age < 14)
            return "last week";
        if (age < 28)
            return "a couple of weeks ago";
        if (age < 56)
            return "last season";
        if (age < 112)
            return "a couple of seasons ago";
        if (age < 168)
            return "about a year ago";
        return "more than a year ago";
    }
}
