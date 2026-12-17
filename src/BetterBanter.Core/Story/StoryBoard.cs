using System.Text;
using BetterBanter.Core.Text;

namespace BetterBanter.Core.Story;

/// <summary>What came of a line that was written with a cue in front of the writer.</summary>
public sealed class HeardResult
{
    /// <summary>Whether the line actually touched the cue, as far as the mod can tell.</summary>
    public bool Voiced { get; set; }

    /// <summary>
    /// Villagers whose prepared lines carry a cue that is no longer allowed today, now that this
    /// one has been heard. Their lines are taken back so the day's cap holds.
    /// </summary>
    public List<string> StandDown { get; set; } = new();
}

/// <summary>One change the nightly check asks for.</summary>
public sealed class NightlyChange
{
    /// <summary>The id of the current or beat it applies to, such as "c1" or "b2".</summary>
    public string Target { get; set; } = "";

    /// <summary>One of "move", "drop", "reword", "retire" or "add_beat".</summary>
    public string Action { get; set; } = "";

    public string Villager { get; set; } = "";
    public int FromDay { get; set; }
    public int ToDay { get; set; }
    public string Cue { get; set; } = "";
    public List<string> Tags { get; set; } = new();
}

/// <summary>What the nightly check decided.</summary>
public sealed class NightlyDecision
{
    /// <summary>The labels of the lines that really did touch their cue, such as "L1".</summary>
    public List<string> Touched { get; set; } = new();

    /// <summary>Changes to the plan. Usually none.</summary>
    public List<NightlyChange> Changes { get; set; } = new();
}

/// <summary>
/// The season's plan and the rules for using it: which villager carries a cue on which line,
/// how many may on one day, when a current has been brought up and should rest, and how the
/// plan is wound back when an older save is loaded.
///
/// Nothing here writes a line or causes one to be written. A cue only rides along on a line
/// the mod was going to write anyway.
///
/// This class has no dependency on the game and is not thread-safe. The mod only touches it
/// from the game's main thread.
/// </summary>
public sealed class StoryBoard
{
    /// <summary>The days in a season.</summary>
    public const int DaysPerSeason = 28;

    /// <summary>How many past currents are kept for the next plan to look back on.</summary>
    public const int MaxHistory = 8;

    /// <summary>The longest a beat's window may be, in days.</summary>
    public const int MaxBeatWindow = 7;

    /// <summary>How many times the nightly check may move one beat.</summary>
    public const int MaxBeatMoves = 2;

    /// <summary>
    /// For how many in-game minutes a prepared line keeps its current to itself. Villagers who
    /// share a current are often in the same room, and without this each of them would have a
    /// line about it ready, all but one of which would have to be thrown away.
    /// </summary>
    public const int HoldMinutes = 180;

    /// <summary>Words too ordinary to show that a line was about a cue.</summary>
    private static readonly HashSet<string> Bland = new(StringComparer.OrdinalIgnoreCase)
    {
        "new", "sure", "take", "try", "make", "made", "good", "thing", "little", "lot", "week", "lately", "season",
        "still", "keep", "kept", "want", "need", "back", "long", "every", "really", "think", "thought", "know",
        "feel", "mind", "work", "people", "someone", "something", "anyone", "anything", "never", "always", "quite",
        "isn't", "hasn't", "doesn't", "can't", "won't", "he's", "she's", "they're", "quietly", "around", "getting",
        "start", "spring", "summer", "fall", "winter", "town", "valley", "yet", "few", "old", "way", "might", "may"
    };

    /// <summary>A cue on a prepared line, and the minute of the day the line was prepared.</summary>
    private sealed record Held(StoryCue Cue, int Minute);

    /// <summary>Villagers with a prepared line that carries a cue and hasn't been heard yet.</summary>
    private readonly Dictionary<string, Held> reserved = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The plan, the record of what was heard, and the history.</summary>
    public StoryState State { get; private set; } = new();

    /// <summary>The limits in force.</summary>
    public StoryLimits Limits { get; set; } = new();

    /// <summary>This season's plan, or null.</summary>
    public SeasonPlan? Plan => this.State.Plan;

    /// <summary>The season a day falls in, as a count of seasons since the save began.</summary>
    public static int SeasonOf(int day) => Math.Max(0, day) / DaysPerSeason;

    /// <summary>The day of the month a day falls on, 1 to 28.</summary>
    public static int DayOfMonth(int day) => Math.Max(0, day) % DaysPerSeason + 1;

    /// <summary>Forget everything. Used when returning to the title screen.</summary>
    public void Clear()
    {
        this.State = new StoryState();
        this.reserved.Clear();
    }

    /// <summary>
    /// Take on a save's story state, winding back anything dated on or after the day the save
    /// opens on. A save always opens on the morning of a day that hasn't been played yet.
    /// </summary>
    public void Load(StoryState? state, int currentDay)
    {
        this.State = state ?? new StoryState();
        Tidy(this.State);
        this.reserved.Clear();
        this.RollBack(currentDay);
    }

    /// <summary>
    /// Make a state read from disk safe to work with. The file is plain JSON that a person may
    /// have edited, so anything missing is filled in and anything unusable is dropped.
    /// </summary>
    private static void Tidy(StoryState state)
    {
        state.Records = (state.Records ?? new List<CueRecord>()).Where(record => record != null && !string.IsNullOrWhiteSpace(record.Villager)).ToList();
        state.History = (state.History ?? new List<PastCurrent>()).Where(past => past != null).ToList();
        foreach (CueRecord record in state.Records)
        {
            record.CurrentId ??= "";
            record.BeatId ??= "";
            record.Line ??= "";
            record.Topic ??= "";
        }
        foreach (PastCurrent past in state.History)
        {
            past.Title ??= "";
            past.Summary ??= "";
            past.Season ??= "";
            past.Villagers ??= new List<string>();
        }

        SeasonPlan? plan = state.Plan;
        if (plan == null)
            return;

        plan.Season ??= "";
        plan.Currents = (plan.Currents ?? new List<TownCurrent>()).Where(current => current != null && !string.IsNullOrWhiteSpace(current.Id)).ToList();
        plan.Beats = (plan.Beats ?? new List<Beat>()).Where(beat => beat != null && !string.IsNullOrWhiteSpace(beat.Id) && !string.IsNullOrWhiteSpace(beat.Villager) && !string.IsNullOrWhiteSpace(beat.Cue)).ToList();
        foreach (TownCurrent current in plan.Currents)
        {
            current.Title ??= "";
            current.Summary ??= "";
            current.Parts = (current.Parts ?? new List<CurrentPart>()).Where(part => part != null && !string.IsNullOrWhiteSpace(part.Villager)).ToList();
            foreach (CurrentPart part in current.Parts)
            {
                part.Stages = (part.Stages ?? new List<CueStage>()).Where(stage => stage != null && !string.IsNullOrWhiteSpace(stage.Cue)).OrderBy(stage => stage.FromDay).ToList();
                foreach (CueStage stage in part.Stages)
                    stage.Tags = (stage.Tags ?? new List<string>()).Where(tag => !string.IsNullOrWhiteSpace(tag)).ToList();
            }
        }
        foreach (Beat beat in plan.Beats)
        {
            beat.CurrentId ??= "";
            beat.Status = beat.Status is BeatStatus.Voiced or BeatStatus.Dropped ? beat.Status : BeatStatus.Pending;
            beat.Tags = (beat.Tags ?? new List<string>()).Where(tag => !string.IsNullOrWhiteSpace(tag)).ToList();
        }
    }

    /// <summary>A copy of the state as it stood at the end of a day, for writing to disk.</summary>
    /// <param name="throughDay">The last day the save file holds. Nothing heard after it is written.</param>
    public StoryState Snapshot(int throughDay)
    {
        StoryState state = this.State;
        return new StoryState
        {
            Version = state.Version,
            Plan = state.Plan,
            Records = state.Records.Where(record => record.Day <= throughDay).ToList(),
            History = state.History.ToList(),
            AttemptSeason = state.AttemptSeason,
            PlanAttempts = state.PlanAttempts,
            LastAttemptDay = state.LastAttemptDay,
            LastReviewDay = Math.Min(state.LastReviewDay, throughDay)
        };
    }

    /// <summary>
    /// Start a day. A plan left over from an earlier season is filed away, so the new season
    /// starts without one.
    /// </summary>
    /// <param name="today">Today, as days since the save began.</param>
    public void BeginDay(int today)
    {
        this.reserved.Clear();
        int season = SeasonOf(today);

        SeasonPlan? plan = this.State.Plan;
        if (plan != null && plan.SeasonNumber != season)
        {
            if (plan.SeasonNumber < season)
                this.Archive(plan);
            this.State.Plan = null;
        }
        this.State.Records.RemoveAll(record => SeasonOf(record.Day) != season);

        if (this.State.AttemptSeason != season)
        {
            this.State.AttemptSeason = season;
            this.State.PlanAttempts = 0;
            this.State.LastAttemptDay = -1;
        }
    }

    /// <summary>Whether a plan should be asked for this morning.</summary>
    public bool WantsPlan(int today)
    {
        return this.State.Plan == null
            && DayOfMonth(today) <= this.Limits.LastPlanningDay
            && this.State.PlanAttempts < this.Limits.MaxPlanAttempts
            && this.State.LastAttemptDay != today;
    }

    /// <summary>Note that a plan has been asked for, so a failure isn't retried until tomorrow.</summary>
    public void NoteAttempt(int today)
    {
        this.State.AttemptSeason = SeasonOf(today);
        this.State.PlanAttempts++;
        this.State.LastAttemptDay = today;
    }

    /// <summary>Take on a new plan for the season.</summary>
    public void Adopt(SeasonPlan plan)
    {
        this.State.Plan = plan;
        this.State.Records.Clear();
        this.reserved.Clear();
    }

    /// <summary>Throw the season's plan away so a new one can be asked for.</summary>
    public void Discard()
    {
        this.State.Plan = null;
        this.State.Records.Clear();
        this.State.PlanAttempts = 0;
        this.State.LastAttemptDay = -1;
        this.reserved.Clear();
    }

    /// <summary>The villagers who have a part in a running current or a beat still to come.</summary>
    public List<string> Involved()
    {
        var names = new List<string>();
        SeasonPlan? plan = this.State.Plan;
        if (plan == null)
            return names;

        void Add(string name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                names.Add(name);
        }

        foreach (TownCurrent current in plan.Currents.Where(c => c.IsRunning()))
        {
            foreach (CurrentPart part in current.Parts)
                Add(part.Villager);
        }
        foreach (Beat beat in plan.Beats.Where(b => b.Status == BeatStatus.Pending))
            Add(beat.Villager);
        return names;
    }

    /// <summary>
    /// The cue a villager's next line would carry, without holding a place for it. Used to
    /// preview a prompt.
    /// </summary>
    /// <param name="name">The villager's internal name.</param>
    /// <param name="today">Today, as days since the save began.</param>
    /// <param name="minute">The time of day, in minutes since midnight.</param>
    public StoryCue? Peek(string name, int today, int minute = 0)
    {
        SeasonPlan? plan = this.State.Plan;
        if (plan == null || plan.SeasonNumber != SeasonOf(today) || this.Limits.MaxCarriersPerDay <= 0)
            return null;

        // the same line being prepared again, after a retry or a change of place
        if (this.reserved.TryGetValue(name, out Held? held))
            return this.Allowed(held.Cue, today) ? held.Cue : null;

        // one cue line a day from any one villager
        if (this.State.Records.Any(record => record.Day == today && !record.FollowUp && Same(record.Villager, name)))
            return null;

        int dayOfMonth = DayOfMonth(today);
        StoryCue? cue = this.BeatCue(plan, name, dayOfMonth) ?? this.StandingCue(plan, name, dayOfMonth, today);
        if (cue == null || !this.Allowed(cue, today))
            return null;

        // someone else has a line about the same current ready and waiting: one voice at a time
        bool spokenFor = cue.CurrentId.Length > 0 && this.reserved.Any(pair =>
            !Same(pair.Key, name) && pair.Value.Cue.CurrentId == cue.CurrentId && minute - pair.Value.Minute < HoldMinutes);
        return spokenFor ? null : cue;
    }

    /// <summary>
    /// The cue a villager's next line carries, if any, holding a place for it until the line is
    /// heard or the day ends.
    /// </summary>
    /// <param name="name">The villager's internal name.</param>
    /// <param name="today">Today, as days since the save began.</param>
    /// <param name="minute">The time of day, in minutes since midnight.</param>
    public StoryCue? Take(string name, int today, int minute = 0)
    {
        StoryCue? cue = this.Peek(name, today, minute);
        if (cue != null)
            this.reserved[name] = new Held(cue, minute);
        return cue;
    }

    /// <summary>
    /// When a villager is picking an earlier line back up and that line was about a current,
    /// the cue that says where the matter stands now, so the writer doesn't invent an outcome
    /// the plan will contradict next week.
    /// </summary>
    /// <param name="name">The villager's internal name.</param>
    /// <param name="lineDay">The day the earlier line was said.</param>
    /// <param name="lineText">The earlier line.</param>
    /// <param name="today">Today, as days since the save began.</param>
    public StoryCue? ForFollowUp(string name, int lineDay, string lineText, int today)
    {
        SeasonPlan? plan = this.State.Plan;
        if (plan == null || plan.SeasonNumber != SeasonOf(today))
            return null;

        CueRecord? record = this.State.Records.LastOrDefault(r =>
            r.Day == lineDay && r.Voiced && r.CurrentId.Length > 0 && Same(r.Villager, name)
            && string.Equals(r.Line, lineText, StringComparison.Ordinal));
        if (record == null)
            return null;

        TownCurrent? current = plan.Currents.FirstOrDefault(c => c.Id == record.CurrentId && c.IsRunning());
        CurrentPart? part = current?.Parts.FirstOrDefault(p => Same(p.Villager, name));
        if (current == null || part == null)
            return null;

        int index = StageOn(part, DayOfMonth(today));
        if (index < 0)
            return null;

        CueStage stage = part.Stages[index];
        return new StoryCue
        {
            Villager = part.Villager,
            Text = stage.Cue,
            CurrentId = current.Id,
            Stage = index,
            Tags = stage.Tags.ToList(),
            EarlierTopic = record.Topic,
            ForFollowUp = true
        };
    }

    /// <summary>Let go of the place held for a villager's cue. Used when their line will not be heard after all.</summary>
    public void Release(string name)
    {
        this.reserved.Remove(name);
    }

    /// <summary>
    /// Record that the farmer heard a line that was written with a cue, and work out whether
    /// the line touched it.
    /// </summary>
    /// <param name="cue">The cue the writer was shown.</param>
    /// <param name="line">What the villager said.</param>
    /// <param name="topic">What the writer said the line was about.</param>
    /// <param name="today">Today, as days since the save began.</param>
    public HeardResult Heard(StoryCue cue, string line, string topic, int today)
    {
        bool voiced = Touches(cue, line, topic);
        this.State.Records.Add(new CueRecord
        {
            Day = today,
            Villager = cue.Villager,
            CurrentId = cue.CurrentId,
            BeatId = cue.BeatId,
            Stage = cue.Stage,
            Line = line,
            Topic = topic,
            Voiced = voiced,
            FollowUp = cue.ForFollowUp
        });

        if (!cue.ForFollowUp)
            this.reserved.Remove(cue.Villager);
        if (voiced)
            this.MarkVoiced(cue.Villager, cue.CurrentId, cue.BeatId, cue.Stage, today);

        var result = new HeardResult { Voiced = voiced };
        foreach (KeyValuePair<string, Held> waiting in this.reserved.ToList())
        {
            if (this.Allowed(waiting.Value.Cue, today))
                continue;
            this.reserved.Remove(waiting.Key);
            result.StandDown.Add(waiting.Key);
        }
        return result;
    }

    /// <summary>
    /// Close a day. Beats whose days have passed without the farmer running into them fade
    /// away. Returns the ids of the beats that lapsed tonight.
    /// </summary>
    public List<string> EndDay(int today)
    {
        this.reserved.Clear();
        var lapsed = new List<string>();
        SeasonPlan? plan = this.State.Plan;
        if (plan == null || plan.SeasonNumber != SeasonOf(today))
            return lapsed;

        int dayOfMonth = DayOfMonth(today);
        foreach (Beat beat in plan.Beats)
        {
            if (beat.Status != BeatStatus.Pending || beat.ToDay > dayOfMonth)
                continue;
            beat.Status = BeatStatus.Dropped;
            beat.StatusDay = today;
            lapsed.Add(beat.Id);
        }
        return lapsed;
    }

    /// <summary>
    /// Whether tonight is worth a look by the director. Most nights are not: nothing was heard
    /// and nothing happened that bears on the plan.
    /// </summary>
    /// <param name="today">The day that is ending.</param>
    /// <param name="eventful">Whether something happened today that bears on the plan, such as a cutscene with a villager who is in it.</param>
    public bool ShouldReview(int today, bool eventful)
    {
        SeasonPlan? plan = this.State.Plan;
        if (plan == null || plan.SeasonNumber != SeasonOf(today) || DayOfMonth(today) >= DaysPerSeason)
            return false;

        bool beatMovedToday = plan.Beats.Any(beat => beat.StatusDay == today);
        bool anythingLeft = plan.Currents.Any(c => c.IsRunning()) || plan.Beats.Any(b => b.Status == BeatStatus.Pending) || beatMovedToday;
        if (!anythingLeft)
            return false;
        if (eventful || beatMovedToday)
            return true;

        List<CueRecord> unseen = this.State.Records.Where(record => !record.Reviewed && record.Voiced).ToList();
        return unseen.Count(record => record.Day == today) >= 2 || unseen.Count >= 3;
    }

    /// <summary>The lines a nightly check should look at: those no check has seen, most recent last.</summary>
    public List<CueRecord> LinesToReview(int max = 8)
    {
        List<CueRecord> unseen = this.State.Records.Where(record => !record.Reviewed).ToList();
        return unseen.Skip(Math.Max(0, unseen.Count - max)).ToList();
    }

    /// <summary>
    /// Apply what the nightly check decided. Everything it asks for is checked again here, so a
    /// bad answer can't put anything into the plan that a seasonal plan couldn't.
    /// </summary>
    /// <param name="decision">The decision.</param>
    /// <param name="shown">The lines the check was shown, in the order they were labelled L1, L2 and so on.</param>
    /// <param name="today">The day that has just ended.</param>
    /// <param name="rules">The rules a cue must pass.</param>
    /// <returns>A plain description of each change made or refused, for the log.</returns>
    public List<string> Apply(NightlyDecision decision, IReadOnlyList<CueRecord> shown, int today, PlanRules rules)
    {
        var notes = new List<string>();
        SeasonPlan? plan = this.State.Plan;
        if (plan == null || plan.SeasonNumber != SeasonOf(today))
            return notes;

        // which lines really touched their cue
        var touched = new HashSet<string>(decision.Touched.Select(label => label.Trim()), StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < shown.Count; i++)
        {
            CueRecord record = shown[i];
            bool judged = touched.Contains("L" + (i + 1));
            if (judged != record.Voiced)
            {
                record.Voiced = judged;
                if (judged)
                    this.MarkVoiced(record.Villager, record.CurrentId, record.BeatId, record.Stage, record.Day);
                else
                    this.Unmark(plan, record, today);
                notes.Add($"{record.Villager}'s line on day {DayOfMonth(record.Day)} was judged {(judged ? "to have touched its cue" : "not to have touched its cue")}.");
            }
            record.Reviewed = true;
        }
        this.State.LastReviewDay = today;

        int tomorrow = DayOfMonth(today) + 1;
        if (tomorrow > DaysPerSeason)
            return notes;

        int made = 0;
        foreach (NightlyChange change in decision.Changes)
        {
            if (made >= this.Limits.MaxNightlyChanges)
            {
                notes.Add("Further changes were ignored: a nightly check may make " + this.Limits.MaxNightlyChanges + " at most.");
                break;
            }

            string? note = this.ApplyChange(plan, change, today, tomorrow, rules, out bool applied);
            if (note != null)
                notes.Add(note);
            if (applied)
                made++;
        }
        return notes;
    }

    /// <summary>Mark every line as looked at, for a night when the check could not be made.</summary>
    public void MarkReviewed(int today)
    {
        foreach (CueRecord record in this.State.Records)
            record.Reviewed = true;
        this.State.LastReviewDay = today;
    }

    /// <summary>Whether a line touched a cue: it uses one of the cue's tags, or enough of its distinctive words.</summary>
    public static bool Touches(StoryCue cue, string? line, string? topic)
    {
        HashSet<string> said = Words.Keywords(new[] { line, topic });
        if (said.Count == 0)
            return false;

        foreach (string tag in cue.Tags)
        {
            HashSet<string> tagWords = Words.Keywords(tag);
            if (tagWords.Count > 0 && tagWords.All(said.Contains))
                return true;
        }

        HashSet<string> cueWords = Words.Keywords(cue.Text);
        cueWords.ExceptWith(Words.Keywords(cue.Villager));
        cueWords.RemoveWhere(Bland.Contains);
        int shared = cueWords.Count(said.Contains);
        return shared >= (cue.Tags.Count > 0 ? 3 : 2);
    }

    /// <summary>The plan in plain words, for the log and the console.</summary>
    public string Describe(int today)
    {
        SeasonPlan? plan = this.State.Plan;
        if (plan == null)
        {
            return this.State.PlanAttempts >= this.Limits.MaxPlanAttempts
                ? "No plan could be made for this season, so it is a quiet one."
                : "No plan has been made for this season yet.";
        }

        var text = new StringBuilder();
        string season = plan.Season.Length > 0 ? char.ToUpperInvariant(plan.Season[0]) + plan.Season[1..] : "This season";
        text.Append(season).Append(", year ").Append(plan.Year).Append(": ");
        if (plan.Currents.Count == 0 && plan.Beats.Count == 0)
        {
            text.Append("a quiet season. The director chose to plan nothing.");
            return text.ToString();
        }

        text.Append(plan.Currents.Count).Append(plan.Currents.Count == 1 ? " current, " : " currents, ")
            .Append(plan.Beats.Count).Append(plan.Beats.Count == 1 ? " beat." : " beats.");

        int dayOfMonth = DayOfMonth(today);
        foreach (TownCurrent current in plan.Currents)
        {
            text.Append("\n\n[").Append(current.Id).Append("] ").Append(current.Title);
            if (!current.IsRunning())
                text.Append(" (ended early on day ").Append(DayOfMonth(current.RetiredDay)).Append(')');
            text.Append('\n').Append(current.Summary);
            foreach (CurrentPart part in current.Parts)
            {
                int now = StageOn(part, dayOfMonth);
                for (int i = 0; i < part.Stages.Count; i++)
                {
                    CueStage stage = part.Stages[i];
                    text.Append("\n  ").Append(part.Villager).Append(", from day ").Append(stage.FromDay).Append(": ").Append(stage.Cue);
                    if (stage.VoicedDay >= 0)
                        text.Append(" (brought up on day ").Append(DayOfMonth(stage.VoicedDay)).Append(')');
                    else if (i == now && current.IsRunning())
                        text.Append(" (on their mind now)");
                }
            }
        }

        foreach (Beat beat in plan.Beats)
        {
            text.Append("\n\n[").Append(beat.Id).Append("] ").Append(beat.Villager).Append(", days ").Append(beat.FromDay).Append(" to ").Append(beat.ToDay);
            if (beat.CurrentId.Length > 0)
                text.Append(", part of ").Append(beat.CurrentId);
            text.Append(", ").Append(beat.Status).Append(": ").Append(beat.Cue);
        }

        int heard = this.State.Records.Count(record => record.Voiced);
        text.Append("\n\nSo far this season the farmer has heard a current or beat come up ").Append(heard).Append(heard == 1 ? " time." : " times.");
        return text.ToString();
    }

    /// <summary>The stage of a part that is in force on a day of the month, or -1 if the part hasn't started.</summary>
    public static int StageOn(CurrentPart part, int dayOfMonth)
    {
        int index = -1;
        for (int i = 0; i < part.Stages.Count; i++)
        {
            if (part.Stages[i].FromDay <= dayOfMonth)
                index = i;
        }
        return index;
    }

    private StoryCue? BeatCue(SeasonPlan plan, string name, int dayOfMonth)
    {
        foreach (Beat beat in plan.Beats)
        {
            if (beat.Status != BeatStatus.Pending || !Same(beat.Villager, name) || dayOfMonth < beat.FromDay || dayOfMonth > beat.ToDay)
                continue;
            if (beat.CurrentId.Length > 0 && !plan.Currents.Any(c => c.Id == beat.CurrentId && c.IsRunning()))
                continue;

            return new StoryCue
            {
                Villager = beat.Villager,
                Text = beat.Cue,
                CurrentId = beat.CurrentId,
                BeatId = beat.Id,
                Tags = beat.Tags.ToList(),
                EarlierTopic = this.EarlierTopic(name, beat.CurrentId)
            };
        }
        return null;
    }

    private StoryCue? StandingCue(SeasonPlan plan, string name, int dayOfMonth, int today)
    {
        // a villager whose line carried a cue in the last few days is left alone for now
        if (this.State.Records.Any(record => !record.FollowUp && Same(record.Villager, name) && record.Day < today && record.Day >= today - this.Limits.RestDays))
            return null;

        foreach (TownCurrent current in plan.Currents)
        {
            if (!current.IsRunning())
                continue;
            CurrentPart? part = current.Parts.FirstOrDefault(p => Same(p.Villager, name));
            if (part == null)
                continue;

            int index = StageOn(part, dayOfMonth);
            if (index < 0 || part.Stages[index].VoicedDay >= 0)
                continue; // not started yet, or already brought up: it rests until the next stage

            CueStage stage = part.Stages[index];
            return new StoryCue
            {
                Villager = part.Villager,
                Text = stage.Cue,
                CurrentId = current.Id,
                Stage = index,
                Tags = stage.Tags.ToList(),
                EarlierTopic = this.EarlierTopic(name, current.Id)
            };
        }
        return null;
    }

    /// <summary>The subject under which a villager last brought a current up, if they have.</summary>
    private string EarlierTopic(string name, string currentId)
    {
        if (currentId.Length == 0)
            return "";
        CueRecord? earlier = this.State.Records.LastOrDefault(record =>
            record.Voiced && record.CurrentId == currentId && record.Topic.Length > 0 && Same(record.Villager, name));
        return earlier?.Topic ?? "";
    }

    /// <summary>
    /// Whether a cue may still be heard today: the day's cap on villagers hasn't been reached,
    /// and nobody else has already brought the same current up today.
    /// </summary>
    private bool Allowed(StoryCue cue, int today)
    {
        if (cue.ForFollowUp)
            return true;

        List<CueRecord> todays = this.State.Records.Where(record => record.Day == today && !record.FollowUp).ToList();
        if (todays.Select(record => record.Villager).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= this.Limits.MaxCarriersPerDay)
            return false;
        if (cue.CurrentId.Length > 0 && todays.Any(record => record.CurrentId == cue.CurrentId))
            return false;
        return true;
    }

    private void MarkVoiced(string villager, string currentId, string beatId, int stageIndex, int day)
    {
        SeasonPlan? plan = this.State.Plan;
        if (plan == null)
            return;

        if (beatId.Length > 0)
        {
            Beat? beat = plan.Beats.FirstOrDefault(b => b.Id == beatId);
            if (beat != null && beat.Status != BeatStatus.Voiced)
            {
                beat.Status = BeatStatus.Voiced;
                beat.StatusDay = day;
            }
            return;
        }

        CurrentPart? part = plan.Currents.FirstOrDefault(c => c.Id == currentId)?.Parts.FirstOrDefault(p => Same(p.Villager, villager));
        if (part != null && stageIndex >= 0 && stageIndex < part.Stages.Count && part.Stages[stageIndex].VoicedDay < 0)
            part.Stages[stageIndex].VoicedDay = day;
    }

    /// <summary>Undo a "brought up" mark the mod made on its own, when the nightly check disagrees.</summary>
    private void Unmark(SeasonPlan plan, CueRecord record, int today)
    {
        if (record.BeatId.Length > 0)
        {
            Beat? beat = plan.Beats.FirstOrDefault(b => b.Id == record.BeatId);
            if (beat != null && beat.Status == BeatStatus.Voiced && beat.StatusDay == record.Day)
            {
                bool stillOpen = beat.ToDay > DayOfMonth(today);
                beat.Status = stillOpen ? BeatStatus.Pending : BeatStatus.Dropped;
                beat.StatusDay = stillOpen ? -1 : today;
            }
            return;
        }

        CurrentPart? part = plan.Currents.FirstOrDefault(c => c.Id == record.CurrentId)?.Parts.FirstOrDefault(p => Same(p.Villager, record.Villager));
        if (part != null && record.Stage >= 0 && record.Stage < part.Stages.Count && part.Stages[record.Stage].VoicedDay == record.Day)
            part.Stages[record.Stage].VoicedDay = -1;
    }

    private string? ApplyChange(SeasonPlan plan, NightlyChange change, int today, int tomorrow, PlanRules rules, out bool applied)
    {
        applied = false;
        string target = change.Target.Trim();
        string action = change.Action.Trim().ToLowerInvariant();
        Beat? beat = plan.Beats.FirstOrDefault(b => string.Equals(b.Id, target, StringComparison.OrdinalIgnoreCase));
        TownCurrent? current = plan.Currents.FirstOrDefault(c => string.Equals(c.Id, target, StringComparison.OrdinalIgnoreCase));

        switch (action)
        {
            case "drop":
                if (beat == null || beat.Status != BeatStatus.Pending)
                    return null;
                beat.Status = BeatStatus.Dropped;
                beat.StatusDay = today;
                applied = true;
                return $"Beat {beat.Id} ({beat.Villager}) was let go.";

            case "move":
            {
                bool lapsedTonight = beat != null && beat.Status == BeatStatus.Dropped && beat.StatusDay == today;
                if (beat == null || (beat.Status != BeatStatus.Pending && !lapsedTonight))
                    return null;
                if (beat.Moves >= MaxBeatMoves)
                    return $"Beat {beat.Id} was not moved again: it has been moved {MaxBeatMoves} times already.";

                (int from, int to) = ClampWindow(change.FromDay, change.ToDay, tomorrow);
                string cue = PlanParser.CleanCue(change.Cue, this.Limits.MaxCueLength);
                if (cue.Length > 0)
                {
                    string? problem = PlanParser.CheckCue(cue, rules, beat.Villager);
                    if (problem != null)
                        return $"Beat {beat.Id} was not moved: the new wording {problem}.";
                    beat.Cue = cue;
                    beat.Tags = PlanParser.CleanTags(change.Tags);
                }

                beat.FromDay = from;
                beat.ToDay = to;
                beat.Status = BeatStatus.Pending;
                beat.StatusDay = -1;
                beat.Moves++;
                applied = true;
                return $"Beat {beat.Id} ({beat.Villager}) was moved to days {from} to {to}.";
            }

            case "retire":
                if (current == null || !current.IsRunning())
                    return null;
                current.RetiredDay = today;
                foreach (Beat tied in plan.Beats.Where(b => b.CurrentId == current.Id && b.Status == BeatStatus.Pending))
                {
                    tied.Status = BeatStatus.Dropped;
                    tied.StatusDay = today;
                }
                applied = true;
                return $"Current {current.Id} ({current.Title}) was ended early.";

            case "reword":
            {
                string cue = PlanParser.CleanCue(change.Cue, this.Limits.MaxCueLength);
                if (cue.Length == 0)
                    return null;
                string forWhom = beat?.Villager ?? rules.Resolve(change.Villager) ?? "";
                string? problem = PlanParser.CheckCue(cue, rules, forWhom);
                if (problem != null)
                    return $"A new wording for {target} was refused: it {problem}.";

                if (beat != null && beat.Status == BeatStatus.Pending)
                {
                    beat.Cue = cue;
                    beat.Tags = PlanParser.CleanTags(change.Tags);
                    applied = true;
                    return $"Beat {beat.Id} ({beat.Villager}) was reworded.";
                }

                CurrentPart? part = current != null && current.IsRunning()
                    ? current.Parts.FirstOrDefault(p => Same(p.Villager, change.Villager))
                    : null;
                if (current == null || part == null)
                    return null;

                // a new stage from tomorrow; what was planned for later still follows it
                part.Stages.RemoveAll(stage => stage.FromDay == tomorrow);
                part.Stages.Add(new CueStage { FromDay = tomorrow, Cue = cue, Tags = PlanParser.CleanTags(change.Tags) });
                part.Stages.Sort((a, b) => a.FromDay.CompareTo(b.FromDay));
                applied = true;
                return $"{part.Villager}'s part in {current.Id} moves on from day {tomorrow}.";
            }

            case "add_beat":
            {
                if (plan.Beats.Count(b => b.Status != BeatStatus.Dropped) >= this.Limits.MaxBeats)
                    return "A new beat was refused: the season already has as many as it may.";
                if (current != null && !current.IsRunning())
                    return null;

                string? villager = rules.Resolve(change.Villager);
                if (villager == null)
                    return $"A new beat was refused: '{change.Villager}' isn't someone a cue can be written for.";

                List<string> involved = this.Involved();
                if (!involved.Contains(villager, StringComparer.OrdinalIgnoreCase) && involved.Count >= this.Limits.MaxInvolved)
                    return "A new beat was refused: it would draw in more villagers than the season may involve.";

                string cue = PlanParser.CleanCue(change.Cue, this.Limits.MaxCueLength);
                string? problem = cue.Length == 0 ? "was empty" : PlanParser.CheckCue(cue, rules, villager);
                if (problem != null)
                    return $"A new beat for {villager} was refused: it {problem}.";

                (int from, int to) = ClampWindow(change.FromDay, change.ToDay, tomorrow);
                int number = plan.Beats.Count + 1;
                while (plan.Beats.Any(b => b.Id == "b" + number))
                    number++;

                plan.Beats.Add(new Beat
                {
                    Id = "b" + number,
                    CurrentId = current?.Id ?? "",
                    Villager = villager,
                    FromDay = from,
                    ToDay = to,
                    Cue = cue,
                    Tags = PlanParser.CleanTags(change.Tags)
                });
                applied = true;
                return $"A beat was added for {villager} on days {from} to {to}.";
            }

            default:
                return null;
        }
    }

    /// <summary>Fit a window of days into what is left of the season, starting no earlier than a given day.</summary>
    internal static (int From, int To) ClampWindow(int fromDay, int toDay, int earliest)
    {
        int from = Math.Clamp(fromDay, Math.Min(earliest, DaysPerSeason), DaysPerSeason);
        int to = Math.Clamp(toDay, from, DaysPerSeason);
        to = Math.Max(to, Math.Min(from + 2, DaysPerSeason));        // a single day is too easy to miss
        to = Math.Min(to, from + MaxBeatWindow - 1);
        return (from, to);
    }

    private void Archive(SeasonPlan plan)
    {
        foreach (TownCurrent current in plan.Currents)
        {
            this.State.History.Add(new PastCurrent
            {
                SeasonNumber = plan.SeasonNumber,
                Season = plan.Season,
                Year = plan.Year,
                Title = current.Title,
                Summary = current.Summary,
                Villagers = current.Parts.Select(part => part.Villager).ToList(),
                TimesVoiced = this.State.Records.Count(record => record.Voiced && record.CurrentId == current.Id)
            });
        }
        if (this.State.History.Count > MaxHistory)
            this.State.History.RemoveRange(0, this.State.History.Count - MaxHistory);
    }

    /// <summary>
    /// Wind the state back to the morning of a day. The plan itself can't be un-written, and
    /// needn't be: what is undone is the record of what the farmer has heard.
    /// </summary>
    private void RollBack(int currentDay)
    {
        StoryState state = this.State;
        int season = SeasonOf(currentDay);

        state.Records.RemoveAll(record => record.Day >= currentDay);
        state.History.RemoveAll(past => past.SeasonNumber >= season);
        if (state.LastReviewDay >= currentDay)
            state.LastReviewDay = currentDay - 1;
        if (state.LastAttemptDay >= currentDay)
        {
            state.LastAttemptDay = -1;
            state.PlanAttempts = 0;
        }

        SeasonPlan? plan = state.Plan;
        if (plan == null)
            return;
        if (plan.SeasonNumber > season)
        {
            // a plan for a season this save hasn't reached
            state.Plan = null;
            return;
        }

        foreach (TownCurrent current in plan.Currents)
        {
            if (current.RetiredDay >= currentDay)
                current.RetiredDay = -1;
            foreach (CueStage stage in current.Parts.SelectMany(part => part.Stages))
            {
                if (stage.VoicedDay >= currentDay)
                    stage.VoicedDay = -1;
            }
        }
        foreach (Beat beat in plan.Beats)
        {
            if (beat.StatusDay >= currentDay)
            {
                beat.Status = BeatStatus.Pending;
                beat.StatusDay = -1;
            }
        }
    }

    private static bool Same(string a, string b)
    {
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
