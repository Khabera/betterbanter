using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Text;

namespace BetterBanter.Core.Guardrails;

/// <summary>The portrait a line is shown with.</summary>
public enum Mood
{
    Neutral,
    Happy,
    Sad,
    Angry,
    Love
}

/// <summary>A line that passed the filter and is safe to show in the game.</summary>
public sealed class FilteredLine
{
    /// <summary>The dialogue boxes, in order. One or two.</summary>
    public List<string> Boxes { get; set; } = new();

    public Mood Mood { get; set; } = Mood.Neutral;

    /// <summary>What the writer says the line is about, in a few words, or empty if it didn't say.</summary>
    public string Topic { get; set; } = "";

    /// <summary>The whole line as plain text, for memory and logs.</summary>
    public string PlainText => string.Join(" ", this.Boxes);
}

/// <summary>The outcome of checking a model's draft.</summary>
public sealed class FilterResult
{
    public bool Accepted { get; set; }

    /// <summary>The cleaned line, when accepted.</summary>
    public FilteredLine? Line { get; set; }

    /// <summary>Why the draft was thrown out, phrased so it can be handed back to the writer.</summary>
    public string Reason { get; set; } = "";

    public static FilterResult Reject(string reason) => new() { Accepted = false, Reason = reason };
}

/// <summary>What the filter needs to know about the moment to judge a draft.</summary>
public sealed class FilterContext
{
    /// <summary>Lines the villager has said recently. A draft too close to one of these is thrown out.</summary>
    public List<string> RecentLines { get; set; } = new();

    /// <summary>
    /// Subjects the villager raised in the last few days. A draft that says it is about one of
    /// these is thrown out, so the same piece of news isn't told twice in a week.
    /// </summary>
    public List<string> RecentTopics { get; set; } = new();

    /// <summary>
    /// The subject the villager was asked to come back to, if any. Returning to that one is the
    /// point, so it is exempt from the check above.
    /// </summary>
    public string FollowUpTopic { get; set; } = "";

    /// <summary>Words that would give away a secret the villager is still keeping.</summary>
    public List<string> GuardedTerms { get; set; } = new();

    /// <summary>Whether the villager and the farmer are partners, which allows the love portrait.</summary>
    public bool IsPartner { get; set; }

    /// <summary>The most characters allowed in one dialogue box.</summary>
    public int MaxCharsPerBox { get; set; } = 220;

    /// <summary>The villager's name, so a "Name:" label the writer wasn't asked for can be removed.</summary>
    public string SpeakerName { get; set; } = "";

    /// <summary>
    /// Names the player chose (the farmer, the farm, a pet, a child). These are always allowed,
    /// even when one happens to be a word the filter would otherwise object to.
    /// </summary>
    public List<string> AllowedNames { get; set; } = new();
}

/// <summary>Word lists the filter checks against. The defaults can be extended from <c>assets/lore.json</c>.</summary>
public sealed class LoreRules
{
    /// <summary>Real-world words that have no place in the valley.</summary>
    public List<string> RealWorldTerms { get; set; } = new()
    {
        "Christmas", "Halloween", "Easter", "Thanksgiving", "Hanukkah", "Valentine's Day", "New Year's Eve",
        "America", "American", "United States", "USA", "Canada", "Mexico", "England", "Britain", "British",
        "France", "French", "Germany", "German", "Italy", "Italian", "Spain", "Spanish", "Russia", "China",
        "Chinese", "Japan", "Japanese", "Korea", "India", "Africa", "Europe", "European", "Asia", "Australia",
        "New York", "London", "Paris", "Tokyo", "Los Angeles", "Hollywood", "California", "Texas",
        "Google", "Facebook", "Instagram", "TikTok", "Twitter", "YouTube", "Netflix", "Amazon", "Spotify",
        "iPhone", "smartphone", "Wi-Fi", "wifi", "podcast", "selfie", "hashtag", "emoji", "social media",
        "Nintendo", "PlayStation", "Xbox", "Minecraft", "Pokemon", "Starbucks", "McDonald's", "Coca-Cola",
        "Pepsi", "Walmart", "Disney", "Star Wars", "Harry Potter", "Shakespeare", "Beatles",
        "Jesus", "Christ", "Bible", "Buddha", "church", "dollar", "dollars", "euro", "euros", "COVID",
        "ChatGPT", "OpenAI", "Wikipedia"
    };

    /// <summary>Phrases that show the writer stepped outside the story or answered as an assistant.</summary>
    public List<string> OutOfWorldPhrases { get; set; } = new()
    {
        "as an AI", "an AI", "I'm an AI", "language model", "AI assistant", "Claude", "Anthropic",
        "I can't help with", "I can't assist", "I'm not able to help", "I'm unable to help", "character sheet",
        "the prompt", "dialogue box", "the player", "video game character", "NPC", "heart level",
        "friendship level", "friendship points", "heart event", "quest log", "save file", "the mod",
        "roleplay", "role-play", "in character", "as requested", "here's the line", "here is the line",
        "here's a line", "here is a line", "mood:"
    };

    /// <summary>Language too strong for the game's tone.</summary>
    public List<string> StrongLanguage { get; set; } = new()
    {
        "fuck", "fucking", "fucked", "shit", "shitty", "bullshit", "bitch", "asshole", "bastard", "dick",
        "cunt", "piss off", "goddamn", "slut", "whore"
    };
}

/// <summary>
/// The last line of defence between the model and the game. It parses a draft, cleans it so it
/// can't break the game's dialogue parser, and throws it out if it steps outside the story,
/// leaks a guarded secret, runs long, repeats itself, or reads like an assistant.
///
/// A rejected draft never reaches the player: the mod retries once and otherwise leaves the
/// game's own line in place.
/// </summary>
public sealed class OutputFilter
{
    private static readonly Regex AboutLine = new(@"^\s*\**\s*about\s*\**\s*[:=]\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MoodLine = new(@"^\s*mood\s*[:=]\s*\**\s*([A-Za-z]+)\s*\**\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AsteriskAction = new(@"\*[^*\n]{1,80}\*", RegexOptions.Compiled);
    private static readonly Regex LeadingParenthetical = new(@"^\s*[\(\[][^\)\]\n]{1,80}[\)\]]\s*", RegexOptions.Compiled);
    private static readonly Regex Money = new(@"\$\s?(\d[\d,]*)", RegexOptions.Compiled);
    private static readonly Regex Percent = new(@"(\d)\s?%", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"[ \t]+", RegexOptions.Compiled);
    // a stray space before punctuation, but not the space before a trailing-off "..." that opens the next thought
    private static readonly Regex SpaceBeforePunctuation = new(@"\s+([,!?;:]|\.(?!\.))", RegexOptions.Compiled);
    private static readonly Regex SentenceEnd = new(@"[.!?…][""')\]]*\s", RegexOptions.Compiled);

    private readonly LoreRules rules;
    private readonly List<Regex> realWorld;
    private readonly List<Regex> outOfWorld;
    private readonly List<Regex> strongLanguage;

    public OutputFilter(LoreRules? rules = null)
    {
        this.rules = rules ?? new LoreRules();
        this.realWorld = this.rules.RealWorldTerms.Select(WholePhrase).ToList();
        this.outOfWorld = this.rules.OutOfWorldPhrases.Select(WholePhrase).ToList();
        this.strongLanguage = this.rules.StrongLanguage.Select(WholePhrase).ToList();
    }

    /// <summary>Parse, clean and judge a model's draft.</summary>
    public FilterResult Check(string? draft, FilterContext context)
    {
        if (string.IsNullOrWhiteSpace(draft))
            return FilterResult.Reject("the reply was empty");

        // parse: optional "mood:" line, then one or two boxes separated by a blank line
        string text = draft.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        text = StripCodeFence(text);

        Mood mood = Mood.Neutral;
        var lines = text.Split('\n').ToList();

        // the writer's note on what the line is about is for the record, never for the game
        string topic = "";
        int aboutIndex = lines.FindIndex(l => AboutLine.IsMatch(l));
        if (aboutIndex >= 0)
        {
            topic = Topics.Clean(AboutLine.Match(lines[aboutIndex]).Groups[1].Value);
            lines.RemoveAll(l => AboutLine.IsMatch(l));
        }

        int moodIndex = lines.FindIndex(l => MoodLine.IsMatch(l));
        if (moodIndex >= 0)
        {
            mood = ParseMood(MoodLine.Match(lines[moodIndex]).Groups[1].Value);
            if (moodIndex <= 1)
                lines.RemoveRange(0, moodIndex + 1); // also drops a stray line of preamble above it
            lines.RemoveAll(l => MoodLine.IsMatch(l));
        }

        var boxes = new List<string>();
        var current = new StringBuilder();
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                if (current.Length > 0)
                {
                    boxes.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            if (current.Length > 0)
                current.Append(' ');
            current.Append(line.Trim());
        }
        if (current.Length > 0)
            boxes.Add(current.ToString());

        boxes = boxes.Select(b => Clean(b, context.SpeakerName)).Where(b => b.Length > 0).ToList();
        if (boxes.Count == 0)
            return FilterResult.Reject("the reply had no dialogue in it");
        if (boxes.Count > 2)
            return FilterResult.Reject("it ran to more than two dialogue boxes");

        // length: trim an over-long box back to a sentence end, or give up
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].Length <= context.MaxCharsPerBox)
                continue;
            string? trimmed = TrimToSentence(boxes[i], context.MaxCharsPerBox);
            if (trimmed == null)
                return FilterResult.Reject("it was too long for a dialogue box");
            boxes[i] = trimmed;
        }

        string whole = string.Join(" ", boxes);
        if (whole.Count(char.IsLetter) < 2)
            return FilterResult.Reject("the reply had no words in it");

        // in-world checks, made on the line with the player's own chosen names set aside
        string judged = whole;
        foreach (string name in context.AllowedNames)
        {
            if (!string.IsNullOrWhiteSpace(name))
                judged = WholePhrase(name).Replace(judged, " ");
        }

        string? hit = FirstMatch(this.outOfWorld, judged);
        if (hit != null)
            return FilterResult.Reject($"it stepped outside the story (\"{hit}\")");

        hit = FirstMatch(this.realWorld, judged);
        if (hit != null)
            return FilterResult.Reject($"it mentioned something from the real world (\"{hit}\")");

        hit = FirstMatch(this.strongLanguage, whole);
        if (hit != null)
            return FilterResult.Reject("the language was too strong for the game's tone");

        foreach (string term in context.GuardedTerms)
        {
            if (string.IsNullOrWhiteSpace(term))
                continue;
            if (WholePhrase(term).IsMatch(whole))
                return FilterResult.Reject("it touched on something the villager is still keeping private");
        }

        // repetition
        foreach (string earlier in context.RecentLines)
        {
            if (Words.Similarity(whole, earlier) >= 0.6 || Words.SameOpening(whole, earlier))
                return FilterResult.Reject("it was too close to something the villager already said");
        }

        if (topic.Length > 0)
        {
            foreach (string earlier in context.RecentTopics)
            {
                if (Topics.Same(topic, earlier) && !Topics.Same(earlier, context.FollowUpTopic))
                    return FilterResult.Reject($"it comes back to a subject the villager raised only days ago ({earlier}); choose another");
            }
        }

        if (mood == Mood.Love && !context.IsPartner)
            mood = Mood.Happy;

        return new FilterResult
        {
            Accepted = true,
            Line = new FilteredLine { Boxes = boxes, Mood = mood, Topic = topic }
        };
    }

    /// <summary>
    /// Check a piece of direction that is not itself a line of dialogue, such as a cue from the
    /// story director, against the same word lists a line has to pass. Returns what is wrong
    /// with it, worded to follow "it", or null if nothing is.
    /// </summary>
    public string? CheckBackground(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        string? hit = FirstMatch(this.outOfWorld, text);
        if (hit != null)
            return $"steps outside the story (\"{hit}\")";

        hit = FirstMatch(this.realWorld, text);
        if (hit != null)
            return $"mentions something from the real world (\"{hit}\")";

        return FirstMatch(this.strongLanguage, text) != null ? "uses language too strong for the game's tone" : null;
    }

    /// <summary>
    /// Clean one box of dialogue: drop stage directions and markup, turn typographic characters
    /// into ones the game's font has, and remove every character the game's dialogue parser
    /// treats as a command.
    /// </summary>
    public static string Clean(string box, string speakerName = "")
    {
        string text = box.Trim();

        // a speaker label or stage direction the writer was told not to add
        if (!string.IsNullOrWhiteSpace(speakerName) && text.StartsWith(speakerName + ":", StringComparison.OrdinalIgnoreCase))
            text = text[(speakerName.Length + 1)..].TrimStart();
        text = AsteriskAction.Replace(text, " ");
        text = LeadingParenthetical.Replace(text, "", 1);

        // typographic characters the game's font may not have
        text = text
            .Replace('‘', '\'').Replace('’', '\'').Replace('‚', '\'').Replace('′', '\'')
            .Replace('“', '"').Replace('”', '"').Replace('„', '"').Replace('″', '"')
            .Replace("…", "...")
            .Replace("—", ", ").Replace("–", "-").Replace("‒", "-").Replace("‐", "-").Replace("‑", "-")
            .Replace(' ', ' ').Replace(' ', ' ').Replace(' ', ' ');

        // wrapping quotation marks
        text = text.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"' && text.Count(c => c == '"') == 2)
            text = text[1..^1];

        // money and percentages written the real-world way
        text = Money.Replace(text, "${1}g");
        text = Percent.Replace(text, "${1} percent");

        // characters with a meaning in the game's dialogue format:
        //   # box break, $ command, ^ and ¦ gender split, @ farmer name, % token or no-portrait,
        //   [ ] item grant, { } break and gender blocks, | alternatives, < heart glyph, * quick response
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if ("#$^@%[]{}|<>*_`~\\¦=+".IndexOf(c) >= 0)
                continue;
            if (char.IsSurrogate(c) || char.IsControl(c))
                continue;
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.OtherSymbol or UnicodeCategory.PrivateUse or UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned)
                continue;
            builder.Append(c);
        }

        text = Spaces.Replace(builder.ToString(), " ");
        text = SpaceBeforePunctuation.Replace(text, "$1");
        text = text.Replace(", ,", ",").Replace(",,", ",").Trim();
        text = text.TrimStart(',', ';', ':', '-', ' ');
        return text.Trim();
    }

    /// <summary>The words that would give away any secret the villager is still keeping.</summary>
    public static List<string> GuardedTermsFor(Characters.CharacterCard card, int hearts, bool isPartner)
    {
        var terms = new List<string>();
        foreach (Characters.Secret secret in card.Secrets)
        {
            if (!Prompting.PromptBuilder.IsUnlocked(secret, hearts, isPartner))
                terms.AddRange(secret.Guard);
        }
        return terms;
    }

    private static Mood ParseMood(string value)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "happy" or "glad" or "cheerful" or "excited" => Mood.Happy,
            "sad" or "down" or "worried" => Mood.Sad,
            "angry" or "annoyed" or "irritated" => Mood.Angry,
            "love" or "loving" or "affectionate" => Mood.Love,
            _ => Mood.Neutral
        };
    }

    private static string StripCodeFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
            return text;
        var lines = text.Split('\n').ToList();
        lines.RemoveAt(0);
        if (lines.Count > 0 && lines[^1].TrimStart().StartsWith("```", StringComparison.Ordinal))
            lines.RemoveAt(lines.Count - 1);
        return string.Join("\n", lines).Trim();
    }

    /// <summary>Cut a box back to the last full sentence that fits, or null if no sentence does.</summary>
    private static string? TrimToSentence(string box, int maxChars)
    {
        int cut = -1;
        foreach (Match match in SentenceEnd.Matches(box))
        {
            int end = match.Index + match.Length;
            if (end > maxChars + 1)
                break;
            cut = end;
        }
        if (cut < 20)
            return null;
        return box[..cut].Trim();
    }

    private static string? FirstMatch(IEnumerable<Regex> patterns, string text)
    {
        foreach (Regex pattern in patterns)
        {
            Match match = pattern.Match(text);
            if (match.Success)
                return match.Value;
        }
        return null;
    }

    /// <summary>A case-insensitive pattern that matches a phrase only as whole words.</summary>
    private static Regex WholePhrase(string phrase)
    {
        string escaped = Regex.Escape(phrase.Trim());
        string start = char.IsLetterOrDigit(phrase.Trim()[0]) ? @"(?<![\p{L}\p{N}])" : "";
        string end = char.IsLetterOrDigit(phrase.Trim()[^1]) ? @"(?![\p{L}\p{N}])" : "";
        return new Regex(start + escaped + end, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

/// <summary>Turns a filtered line into the string format the game's dialogue system reads.</summary>
public static class DialogueFormatter
{
    /// <summary>The marker the game uses between dialogue boxes.</summary>
    public const string BoxBreak = "#$b#";

    /// <summary>Build the game's dialogue string for a line.</summary>
    /// <param name="line">The filtered line.</param>
    /// <param name="portraitCount">How many portraits the villager's portrait sheet holds, so a mood without a portrait falls back to the neutral one. Pass 0 if unknown.</param>
    public static string ToGameString(FilteredLine line, int portraitCount = 0)
    {
        string command = PortraitCommand(line.Mood, portraitCount);
        return string.Join(BoxBreak, line.Boxes.Select(box => box + command));
    }

    /// <summary>The game's portrait command for a mood, or empty for the neutral portrait.</summary>
    public static string PortraitCommand(Mood mood, int portraitCount = 0)
    {
        // the game's standard portrait order: 0 neutral, 1 happy, 2 sad, 3 unique, 4 love, 5 angry
        (string command, int index) = mood switch
        {
            Mood.Happy => ("$h", 1),
            Mood.Sad => ("$s", 2),
            Mood.Love => ("$l", 4),
            Mood.Angry => ("$a", 5),
            _ => ("", 0)
        };

        if (portraitCount > 0 && index >= portraitCount)
            return "";
        return command;
    }
}
