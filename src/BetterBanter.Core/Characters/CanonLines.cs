using System.Text;
using System.Text.RegularExpressions;

namespace BetterBanter.Core.Characters;

/// <summary>
/// Turns the game's own dialogue sheet for a villager into clean sample lines that show the
/// writer how that villager talks. The lines come from the player's installed game at runtime,
/// so they match the player's language and any dialogue mods, and none of the game's text is
/// shipped with this mod.
/// </summary>
public static class CanonLines
{
    private static readonly string[] Weekdays = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
    private static readonly Regex PortraitCommand = new(@"\$(neutral|[hsulabe]|\d+)\b", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Dialogue keys that aren't everyday conversation and make poor voice samples.</summary>
    private static readonly string[] SkippedKeyParts =
    {
        "divorced", "breakUp", "dumped", "secondChance", "Introduction", "GreenRain", "Resort",
        "AcceptGift", "AcceptBirthdayGift", "RejectItem", "RejectGift", "Reject", "reject",
        "MovieInvitation", "SpouseStardrop", "WipedMemory", "Fair_Judging", "FlowerDance",
        "danceRejection", "MarriageProposal", "engage", "cc_", "joja_", "event_", "Event",
        "Furnace", "accept", "refusal", "quest", "Quest", "eventSeen", "pamHouse", "willyCrabs",
        "elliottGone", "Mail", "mail", "Dating", "Stardrop", "Snoring", "bouquet", "Bouquet",
        "_inlaw_", "_roommate_"
    };

    /// <summary>
    /// Pick sample lines for a villager.
    /// </summary>
    /// <param name="sheet">The villager's dialogue sheet: key to raw dialogue string.</param>
    /// <param name="hearts">The farmer's current heart level with the villager. Lines the game reserves for a closer relationship are left out.</param>
    /// <param name="season">The current season in lower case, used to prefer seasonal lines.</param>
    /// <param name="seed">A value that is stable for the day, so the same samples are chosen all day.</param>
    /// <param name="count">How many samples to return.</param>
    /// <param name="farmerIsMale">Used to resolve lines that differ by the farmer's gender.</param>
    public static List<string> Sample(IReadOnlyDictionary<string, string>? sheet, int hearts, string season, int seed, int count, bool farmerIsMale = true)
    {
        var result = new List<string>();
        if (sheet == null || sheet.Count == 0 || count <= 0)
            return result;

        var candidates = new List<(string Key, string Text, int Weight)>();
        foreach (var pair in sheet.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!IsEverydayKey(pair.Key))
                continue;

            int required = RequiredHearts(pair.Key);
            if (required > hearts)
                continue;

            string? clean = Clean(pair.Value, farmerIsMale);
            if (clean == null)
                continue;

            // prefer lines written for the current season and for the current closeness
            int weight = 1;
            if (pair.Key.StartsWith(season + "_", StringComparison.OrdinalIgnoreCase))
                weight += 2;
            if (required > 0 && hearts - required <= 2)
                weight += 2;

            candidates.Add((pair.Key, clean, weight));
        }

        // weighted pick without replacement, deterministic for the seed
        var random = new Random(seed);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (result.Count < count && candidates.Count > 0)
        {
            int total = candidates.Sum(c => c.Weight);
            int roll = random.Next(total);
            int index = 0;
            for (; index < candidates.Count - 1; index++)
            {
                roll -= candidates[index].Weight;
                if (roll < 0)
                    break;
            }

            var picked = candidates[index];
            candidates.RemoveAt(index);
            if (seen.Add(picked.Text))
                result.Add(picked.Text);
        }

        return result;
    }

    /// <summary>Whether a dialogue key is ordinary day-to-day talk.</summary>
    public static bool IsEverydayKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;
        foreach (string part in SkippedKeyParts)
        {
            if (key.Contains(part, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    /// <summary>
    /// The heart level a dialogue key is written for. The game builds its daily keys as
    /// "[season_]Weekday[hearts][_year]", as in "Mon4" or "summer_Tue8_2", or as
    /// "[season_]dayOfMonth[_year]", as in "fall_12", which carries no heart level.
    /// </summary>
    public static int RequiredHearts(string key)
    {
        foreach (string segment in key.Split('_'))
        {
            foreach (string weekday in Weekdays)
            {
                if (!segment.StartsWith(weekday, StringComparison.Ordinal))
                    continue;

                string digits = segment[weekday.Length..];
                if (digits.Length is > 0 and <= 2 && digits.All(char.IsDigit))
                    return int.Parse(digits);
                return 0;
            }
        }
        return 0;
    }

    /// <summary>
    /// Strip the game's dialogue commands from a raw line, or return null if the line is too
    /// entangled with commands (questions, item grants, random tokens) to serve as a sample.
    /// </summary>
    public static string? Clean(string? raw, bool farmerIsMale = true)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        // lines with branching, conditions, item grants or random word tokens aren't plain speech
        string[] dealBreakers = { "$q", "$r", "$y", "$c", "$d", "$p", "$v", "$t", "$1", "$query", "$action", "${", "%adj", "%noun", "%place", "%name", "%firstnameletter", "%band", "%book", "%revealtaste", "%fork", "[", "||", "{" };
        foreach (string marker in dealBreakers)
        {
            if (raw.Contains(marker, StringComparison.Ordinal))
                return null;
        }

        // gendered variants: "male text^female text"
        string text = raw;
        int caret = text.IndexOf('^');
        if (caret >= 0)
            text = farmerIsMale ? text[..caret] : text[(caret + 1)..];

        var builder = new StringBuilder();
        foreach (string segment in text.Split('#'))
        {
            string part = segment.Trim();
            if (part.Length == 0 || part == "$b" || part == "$e" || part == "$k")
                continue;

            part = PortraitCommand.Replace(part, "");
            if (part.Contains('$'))
                return null; // an unknown command survived; skip the line rather than show junk

            part = part
                .Replace("@", "{farmer}")
                .Replace("%farm", "{farm}")
                .Replace("%spouse", "{spouse}")
                .Replace("%pet", "{pet}")
                .Replace("%kid1", "{child}")
                .Replace("%kid2", "{child}")
                .Replace("%noturn", "")
                .Replace("<", "")   // the game's font draws "<" as a heart
                .Replace("*", "");
            if (part.Contains('%'))
                return null;

            part = part.Trim();
            if (part.Length == 0)
                continue;

            if (builder.Length > 0)
                builder.Append(' ');
            builder.Append(part);
        }

        string clean = Whitespace.Replace(builder.ToString(), " ").Trim();
        if (clean.Length < 12 || clean.Length > 320)
            return null;

        return clean;
    }
}
