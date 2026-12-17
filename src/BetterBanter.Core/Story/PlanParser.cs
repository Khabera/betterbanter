using System.Text.Json;
using System.Text.RegularExpressions;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Text;

namespace BetterBanter.Core.Story;

/// <summary>
/// What a cue has to pass before it may reach the writer. These are the guardrails that hold
/// whatever the director was told and whatever it sent back.
/// </summary>
public sealed class PlanRules
{
    private readonly Dictionary<string, string> cast = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> guardByVillager = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The limits in force.</summary>
    public StoryLimits Limits { get; set; } = new();

    /// <summary>The filter whose word lists keep the real world and the fourth wall out. Null skips that check.</summary>
    public OutputFilter? Filter { get; set; }

    /// <summary>Words that give away a storyline the game tells itself. No cue for anyone may use them.</summary>
    public List<string> ReservedTerms { get; } = new();

    /// <summary>
    /// The name the player chose for the farmer. A current is never about the farmer. A name
    /// shared with one of the cast is ignored, since it can't be told apart from the villager's.
    /// </summary>
    public List<string> FarmerNames { get; } = new();

    /// <summary>The internal names of the villagers a cue can be written for.</summary>
    public IEnumerable<string> Cast => this.cast.Values.Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Add a villager a cue can be written for.</summary>
    /// <param name="name">The internal name.</param>
    /// <param name="displayName">The name as the game shows it, if different.</param>
    /// <param name="guard">Words that would give away something this villager keeps private.</param>
    public void AddVillager(string name, string? displayName = null, IEnumerable<string>? guard = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        this.cast[name.Trim()] = name.Trim();
        if (!string.IsNullOrWhiteSpace(displayName))
            this.cast.TryAdd(displayName.Trim(), name.Trim());
        if (guard != null)
            this.guardByVillager[name.Trim()] = guard.Where(term => !string.IsNullOrWhiteSpace(term)).ToList();
    }

    /// <summary>The internal name for a villager as the director spelled it, or null if it isn't one of the cast.</summary>
    public string? Resolve(string? name)
    {
        return !string.IsNullOrWhiteSpace(name) && this.cast.TryGetValue(name.Trim(), out string? found) ? found : null;
    }

    /// <summary>The words that would give away something a villager keeps private.</summary>
    public IReadOnlyList<string> GuardFor(string villager)
    {
        return this.guardByVillager.TryGetValue(villager, out List<string>? terms) ? terms : Array.Empty<string>();
    }
}

/// <summary>
/// Reads what the director sends back and holds it to the rules. The reply is asked for as
/// JSON against a schema, but nothing here trusts that: every name, day and cue is checked
/// again, and whatever fails is left out, not repaired.
/// </summary>
public static class PlanParser
{
    /// <summary>
    /// Things that would change the town or somebody's life. A current is texture, so a cue
    /// that reaches for one of these is left out whatever tone was asked for.
    /// </summary>
    private static readonly string[] LifeChanging =
    {
        "died", "dies", "dying", "death", "funeral", "pregnant", "divorce", "divorced", "an affair", "arrested",
        "bankrupt", "moving away", "moves away", "move away", "leaving town", "leave town", "leaves town",
        "closing down", "close down", "closes down", "out of business", "broke up", "breaking up", "break up with",
        "in love with", "falling for", "fallen for", "crush on", "proposed to", "engaged to", "kissed", "hospital",
        "heart attack", "evicted", "fired from", "lost his job", "lost her job", "quit his job", "quit her job"
    };

    private static readonly Regex ScriptedLine = new("[\"“][^\"”]{25,}[\"”]", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly List<Regex> LifeChangingPatterns = LifeChanging.Select(phrase => WholePhrase(phrase)).ToList();

    /// <summary>Read a seasonal plan.</summary>
    /// <param name="text">The director's reply.</param>
    /// <param name="rules">What the plan has to pass.</param>
    /// <param name="today">The day the plan is made on, as days since the save began.</param>
    /// <param name="season">The season's name.</param>
    /// <param name="year">The year.</param>
    /// <param name="notes">Filled with a plain note on everything that was left out and why.</param>
    /// <returns>The plan, or null if the reply couldn't be read at all.</returns>
    public static SeasonPlan? ParsePlan(string? text, PlanRules rules, int today, string season, int year, out List<string> notes)
    {
        notes = new List<string>();
        JsonDocument? document = ReadJson(text);
        if (document == null)
            return null;

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            StoryLimits limits = rules.Limits;
            int firstDay = StoryBoard.DayOfMonth(today);
            var plan = new SeasonPlan
            {
                SeasonNumber = StoryBoard.SeasonOf(today),
                Season = season,
                Year = year,
                PlannedDay = today
            };
            var involved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var idByPosition = new Dictionary<int, string>();

            int position = 0;
            foreach (JsonElement item in Items(root, "currents"))
            {
                position++;
                if (plan.Currents.Count >= limits.MaxCurrents)
                {
                    notes.Add("A current was left out: the season may hold " + limits.MaxCurrents + " at most.");
                    continue;
                }

                TownCurrent? current = ReadCurrent(item, rules, firstDay, involved, notes);
                if (current == null)
                    continue;

                current.Id = "c" + (plan.Currents.Count + 1);
                idByPosition[position] = current.Id;
                plan.Currents.Add(current);
                foreach (CurrentPart part in current.Parts)
                    involved.Add(part.Villager);
            }

            foreach (JsonElement item in Items(root, "beats"))
            {
                if (plan.Beats.Count >= limits.MaxBeats)
                {
                    notes.Add("A beat was left out: the season may hold " + limits.MaxBeats + " at most.");
                    continue;
                }

                Beat? beat = ReadBeat(item, rules, firstDay, idByPosition, involved, notes);
                if (beat == null)
                    continue;

                beat.Id = "b" + (plan.Beats.Count + 1);
                plan.Beats.Add(beat);
                involved.Add(beat.Villager);
            }

            return plan;
        }
    }

    /// <summary>Read a nightly decision, or null if the reply couldn't be read.</summary>
    public static NightlyDecision? ParseNightly(string? text)
    {
        JsonDocument? document = ReadJson(text);
        if (document == null)
            return null;

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var decision = new NightlyDecision();
            foreach (JsonElement label in Items(root, "touched"))
            {
                if (label.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(label.GetString()))
                    decision.Touched.Add(label.GetString()!.Trim());
            }

            foreach (JsonElement item in Items(root, "changes"))
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                decision.Changes.Add(new NightlyChange
                {
                    Target = Text(item, "target"),
                    Action = Text(item, "action"),
                    Villager = Text(item, "villager"),
                    FromDay = Number(item, "from_day"),
                    ToDay = Number(item, "to_day"),
                    Cue = Text(item, "cue"),
                    Tags = Items(item, "tags").Where(tag => tag.ValueKind == JsonValueKind.String).Select(tag => tag.GetString() ?? "").ToList()
                });
            }
            return decision;
        }
    }

    /// <summary>
    /// Check one cue. Returns what is wrong with it, worded to follow "it" or "the cue", or
    /// null if it may be used.
    /// </summary>
    /// <param name="cue">The cue, already cleaned.</param>
    /// <param name="rules">The rules.</param>
    /// <param name="villager">The villager it is for, whose own private matters it must also keep clear of. Empty to skip that.</param>
    public static string? CheckCue(string cue, PlanRules rules, string villager = "")
    {
        if (string.IsNullOrWhiteSpace(cue))
            return "was empty";

        // typographic quotes would slip past word lists written with plain ones
        cue = cue.Replace('\u2019', '\'').Replace('\u2018', '\'');

        string? world = rules.Filter?.CheckBackground(cue);
        if (world != null)
            return world;

        foreach (string term in rules.ReservedTerms)
        {
            if (!string.IsNullOrWhiteSpace(term) && WholePhrase(term).IsMatch(cue))
                return "touches a storyline the game tells itself";
        }

        if (villager.Length > 0)
        {
            foreach (string term in rules.GuardFor(villager))
            {
                if (WholePhrase(term).IsMatch(cue))
                    return "touches something " + villager + " keeps private";
            }
        }

        if (WholePhrase("the farmer").IsMatch(cue) || WholePhrase("farmer's").IsMatch(cue))
            return "involves the farmer";
        foreach (string name in rules.FarmerNames)
        {
            // matched as written, so a farmer called Rose doesn't rule out every rose in town
            if (!string.IsNullOrWhiteSpace(name) && name.Trim().Length >= 3 && rules.Resolve(name) == null && WholePhrase(name, ignoreCase: false).IsMatch(cue))
                return "involves the farmer";
        }

        foreach (Regex pattern in LifeChangingPatterns)
        {
            if (pattern.IsMatch(cue))
                return "reaches for something that would change the town or someone's life";
        }

        if (ScriptedLine.IsMatch(cue))
            return "scripts words for the villager to say";

        return null;
    }

    /// <summary>Tidy a cue into one plain paragraph no longer than the limit, cut back to a sentence end if need be.</summary>
    public static string CleanCue(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        string text = raw.Replace("*", "").Replace("#", "").Replace("`", "");
        text = Spaces.Replace(text, " ").Trim().TrimStart('-', ' ');
        if (text.Length <= maxLength)
            return text;

        int cut = text.LastIndexOfAny(new[] { '.', '!', '?' }, maxLength - 1);
        if (cut >= maxLength / 2)
            return text[..(cut + 1)];

        cut = text.LastIndexOf(' ', maxLength - 1);
        return (cut > 0 ? text[..cut] : text[..maxLength]).TrimEnd(',', ';', ':', ' ') + ".";
    }

    /// <summary>Tidy the director's tags: a few short plain words each, with the ones too ordinary to mean anything left out.</summary>
    public static List<string> CleanTags(IEnumerable<string>? raw)
    {
        var tags = new List<string>();
        if (raw == null)
            return tags;

        foreach (string item in raw)
        {
            if (tags.Count >= 5)
                break;
            string tag = Spaces.Replace(item ?? "", " ").Trim().Trim('.', ',', ';', ':', '"', '\'').ToLowerInvariant();
            if (tag.Length == 0 || tag.Length > 30 || tag.Split(' ').Length > 3)
                continue;
            if (Words.Keywords(tag).Count == 0 || tags.Contains(tag))
                continue;
            tags.Add(tag);
        }
        return tags;
    }

    private static TownCurrent? ReadCurrent(JsonElement item, PlanRules rules, int firstDay, HashSet<string> involved, List<string> notes)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;

        StoryLimits limits = rules.Limits;
        string title = CleanCue(Text(item, "title"), 80).TrimEnd('.');
        string summary = CleanCue(Text(item, "summary"), 400);
        string label = title.Length > 0 ? "\"" + title + "\"" : "A current";
        if (title.Length == 0 && summary.Length == 0)
            return null;

        string premise = title + ". " + summary;
        string? problem = CheckCue(premise, rules);
        if (problem != null)
        {
            notes.Add($"{label} was left out: it {problem}.");
            return null;
        }

        var current = new TownCurrent { Title = title, Summary = summary };
        foreach (JsonElement member in Items(item, "villagers"))
        {
            if (member.ValueKind != JsonValueKind.Object)
                continue;

            string asWritten = Text(member, "name");
            string? villager = rules.Resolve(asWritten);
            if (villager == null)
            {
                notes.Add($"{label}: '{asWritten}' was left out, since a cue can't be written for them.");
                continue;
            }
            if (involved.Contains(villager) || current.Parts.Any(part => part.Villager == villager))
            {
                notes.Add($"{label}: {villager} was left out, since they already have a part this season.");
                continue;
            }
            if (current.Parts.Count >= limits.MaxVillagersPerCurrent || involved.Count + current.Parts.Count >= limits.MaxInvolved)
            {
                notes.Add($"{label}: {villager} was left out to keep the plan small.");
                continue;
            }

            // the premise must also keep clear of what this villager holds private
            foreach (string term in rules.GuardFor(villager))
            {
                if (WholePhrase(term).IsMatch(premise))
                {
                    notes.Add($"{label} was left out: it touches something {villager} keeps private.");
                    return null;
                }
            }

            var stages = new List<CueStage>();
            foreach (JsonElement entry in Items(member, "stages"))
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    continue;

                string cue = CleanCue(Text(entry, "cue"), limits.MaxCueLength);
                problem = CheckCue(cue, rules, villager);
                if (problem != null)
                {
                    notes.Add($"{label}: a cue for {villager} was left out, since it {problem}.");
                    continue;
                }

                int fromDay = Math.Clamp(Number(entry, "from_day"), firstDay, StoryBoard.DaysPerSeason);
                stages.RemoveAll(stage => stage.FromDay == fromDay);
                stages.Add(new CueStage { FromDay = fromDay, Cue = cue, Tags = CleanTags(Strings(entry, "tags")) });
            }

            if (stages.Count == 0)
                continue;
            stages.Sort((a, b) => a.FromDay.CompareTo(b.FromDay));
            if (stages.Count > limits.MaxStages)
                stages.RemoveRange(limits.MaxStages, stages.Count - limits.MaxStages);
            current.Parts.Add(new CurrentPart { Villager = villager, Stages = stages });
        }

        if (current.Parts.Count == 0)
        {
            notes.Add($"{label} was left out: nobody in it had a usable cue.");
            return null;
        }
        return current;
    }

    private static Beat? ReadBeat(JsonElement item, PlanRules rules, int firstDay, Dictionary<int, string> idByPosition, HashSet<string> involved, List<string> notes)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;

        StoryLimits limits = rules.Limits;
        string asWritten = Text(item, "villager");
        string? villager = rules.Resolve(asWritten);
        if (villager == null)
        {
            notes.Add($"A beat for '{asWritten}' was left out, since a cue can't be written for them.");
            return null;
        }

        string currentId = "";
        int position = Number(item, "current");
        if (position > 0)
        {
            if (!idByPosition.TryGetValue(position, out string? found))
            {
                notes.Add($"A beat for {villager} was left out: the current it belonged to isn't in the plan.");
                return null;
            }
            currentId = found;
        }

        if (!involved.Contains(villager) && involved.Count >= limits.MaxInvolved)
        {
            notes.Add($"A beat for {villager} was left out to keep the plan small.");
            return null;
        }

        string cue = CleanCue(Text(item, "cue"), limits.MaxCueLength);
        string? problem = CheckCue(cue, rules, villager);
        if (problem != null)
        {
            notes.Add($"A beat for {villager} was left out, since it {problem}.");
            return null;
        }

        (int from, int to) = StoryBoard.ClampWindow(Number(item, "from_day"), Number(item, "to_day"), firstDay);
        return new Beat
        {
            CurrentId = currentId,
            Villager = villager,
            FromDay = from,
            ToDay = to,
            Cue = cue,
            Tags = CleanTags(Strings(item, "tags"))
        };
    }

    /// <summary>Find the JSON object in a reply, allowing for a code fence or a stray sentence around it.</summary>
    private static JsonDocument? ReadJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            return null;

        try
        {
            return JsonDocument.Parse(text[start..(end + 1)], new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().ToList();
        return Array.Empty<JsonElement>();
    }

    private static IEnumerable<string> Strings(JsonElement parent, string name)
    {
        return Items(parent, name).Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? "");
    }

    private static string Text(JsonElement parent, string name)
    {
        return parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }

    private static int Number(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
            return (int)Math.Round(number);
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out int parsed))
            return parsed;
        return 0;
    }

    /// <summary>A case-insensitive pattern that matches a phrase only as whole words.</summary>
    private static Regex WholePhrase(string phrase, bool ignoreCase = true)
    {
        string trimmed = phrase.Trim();
        string start = char.IsLetterOrDigit(trimmed[0]) ? @"(?<![\p{L}\p{N}])" : "";
        string end = char.IsLetterOrDigit(trimmed[^1]) ? @"(?![\p{L}\p{N}])" : "";
        return new Regex(start + Regex.Escape(trimmed) + end, (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant);
    }
}
