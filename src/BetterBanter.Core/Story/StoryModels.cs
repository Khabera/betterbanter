namespace BetterBanter.Core.Story;

/// <summary>
/// One stretch of a current as one villager lives it. A current moves along by stages: what is
/// on the villager's mind in the first week is not what is on it in the third.
/// </summary>
public sealed class CueStage
{
    /// <summary>The day of the month this stage starts on, 1 to 28.</summary>
    public int FromDay { get; set; } = 1;

    /// <summary>What is on the villager's mind, as a line of direction for the writer. Never words to say.</summary>
    public string Cue { get; set; } = "";

    /// <summary>A few plain words a line about this would be likely to use. They are how the mod tells that it came up.</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>The day the villager brought this stage up with the farmer, as days since the save began, or -1.</summary>
    public int VoicedDay { get; set; } = -1;
}

/// <summary>One villager's part in a current.</summary>
public sealed class CurrentPart
{
    /// <summary>The villager's internal name.</summary>
    public string Villager { get; set; } = "";

    /// <summary>Their stages, earliest first.</summary>
    public List<CueStage> Stages { get; set; } = new();
}

/// <summary>
/// A current: something going on in town this season that a few villagers have on their
/// minds. Most are low-key, with no climax and no need of an ending. Under the "stakes" tone
/// one a season may carry more weight, and that one is planned to settle before the season ends.
/// </summary>
public sealed class TownCurrent
{
    /// <summary>A short id that is unique within the season, such as "c1".</summary>
    public string Id { get; set; } = "";

    /// <summary>A few words naming it, for the plan file and the log.</summary>
    public string Title { get; set; } = "";

    /// <summary>What is going on, for the director's own later reference.</summary>
    public string Summary { get; set; } = "";

    /// <summary>The villagers involved.</summary>
    public List<CurrentPart> Parts { get; set; } = new();

    /// <summary>The day it was ended early, as days since the save began, or -1 while it runs.</summary>
    public int RetiredDay { get; set; } = -1;

    /// <summary>Whether the current is still running.</summary>
    public bool IsRunning() => this.RetiredDay < 0;
}

/// <summary>Where a beat stands.</summary>
public static class BeatStatus
{
    /// <summary>Waiting for its days, or for the farmer to run into the villager during them.</summary>
    public const string Pending = "pending";

    /// <summary>The villager brought it up.</summary>
    public const string Voiced = "voiced";

    /// <summary>Its days passed without the farmer running into it, or the director let it go.</summary>
    public const string Dropped = "dropped";
}

/// <summary>
/// A beat: one small moment that belongs to a few particular days. It is optional in every
/// sense. If the farmer isn't near the villager on those days, it never happened.
/// </summary>
public sealed class Beat
{
    /// <summary>A short id that is unique within the season, such as "b2".</summary>
    public string Id { get; set; } = "";

    /// <summary>The current it belongs to, or empty for a moment that stands alone.</summary>
    public string CurrentId { get; set; } = "";

    /// <summary>The villager's internal name.</summary>
    public string Villager { get; set; } = "";

    /// <summary>The first day of the month it can come up on.</summary>
    public int FromDay { get; set; } = 1;

    /// <summary>The last day of the month it can come up on.</summary>
    public int ToDay { get; set; } = 28;

    /// <summary>The moment, as a line of direction for the writer.</summary>
    public string Cue { get; set; } = "";

    /// <summary>A few plain words a line about this would be likely to use.</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>One of <see cref="BeatStatus"/>.</summary>
    public string Status { get; set; } = BeatStatus.Pending;

    /// <summary>The day the status last changed, as days since the save began, or -1.</summary>
    public int StatusDay { get; set; } = -1;

    /// <summary>How many times the nightly check has moved it to later days.</summary>
    public int Moves { get; set; }
}

/// <summary>A line the farmer heard that was written with a cue in front of the writer.</summary>
public sealed class CueRecord
{
    /// <summary>The day it was heard, as days since the save began.</summary>
    public int Day { get; set; }

    public string Villager { get; set; } = "";

    /// <summary>The current the cue came from, or empty.</summary>
    public string CurrentId { get; set; } = "";

    /// <summary>The beat the cue came from, or empty.</summary>
    public string BeatId { get; set; } = "";

    /// <summary>Which of the villager's stages the cue was, counting from 0, or -1 for a beat.</summary>
    public int Stage { get; set; } = -1;

    /// <summary>What the villager said.</summary>
    public string Line { get; set; } = "";

    /// <summary>What the writer said the line was about.</summary>
    public string Topic { get; set; } = "";

    /// <summary>Whether the line actually touched the cue, as far as the mod can tell.</summary>
    public bool Voiced { get; set; }

    /// <summary>Whether the line was the villager coming back to an earlier line about the same current.</summary>
    public bool FollowUp { get; set; }

    /// <summary>Whether a nightly check has looked at this line yet.</summary>
    public bool Reviewed { get; set; }
}

/// <summary>What the director planned for one season.</summary>
public sealed class SeasonPlan
{
    /// <summary>The season as a count of seasons since the save began (spring of year 1 is 0).</summary>
    public int SeasonNumber { get; set; }

    /// <summary>"spring", "summer", "fall" or "winter", so the file stays readable.</summary>
    public string Season { get; set; } = "";

    public int Year { get; set; } = 1;

    /// <summary>The day the plan was made, as days since the save began.</summary>
    public int PlannedDay { get; set; }

    /// <summary>The season's currents. An empty list is a quiet season, which is a fine plan.</summary>
    public List<TownCurrent> Currents { get; set; } = new();

    /// <summary>The season's beats.</summary>
    public List<Beat> Beats { get; set; } = new();
}

/// <summary>A current from an earlier season, kept so the next plan doesn't tread the same ground.</summary>
public sealed class PastCurrent
{
    public int SeasonNumber { get; set; }
    public string Season { get; set; } = "";
    public int Year { get; set; } = 1;
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<string> Villagers { get; set; } = new();

    /// <summary>How many times the farmer heard a villager bring it up.</summary>
    public int TimesVoiced { get; set; }
}

/// <summary>Everything the director keeps for one save.</summary>
public sealed class StoryState
{
    /// <summary>File format version, in case the shape changes later.</summary>
    public int Version { get; set; } = 1;

    /// <summary>This season's plan, or null if none has been made.</summary>
    public SeasonPlan? Plan { get; set; }

    /// <summary>This season's lines that were written with a cue, oldest first.</summary>
    public List<CueRecord> Records { get; set; } = new();

    /// <summary>Currents from the last few seasons, oldest first.</summary>
    public List<PastCurrent> History { get; set; } = new();

    /// <summary>The season the planning attempts below were made for.</summary>
    public int AttemptSeason { get; set; } = -1;

    /// <summary>How many times a plan has been asked for this season without one arriving.</summary>
    public int PlanAttempts { get; set; }

    /// <summary>The day a plan was last asked for, or -1.</summary>
    public int LastAttemptDay { get; set; } = -1;

    /// <summary>The last day a nightly check looked at the plan, or -1.</summary>
    public int LastReviewDay { get; set; } = -1;
}

/// <summary>
/// The cue handed to the writer for one line: what has been on the villager's mind lately.
/// It only shapes what a line the mod was writing anyway is about. It never causes a line.
/// </summary>
public sealed class StoryCue
{
    public string Villager { get; set; } = "";

    /// <summary>The direction for the writer.</summary>
    public string Text { get; set; } = "";

    public string CurrentId { get; set; } = "";

    /// <summary>The beat this cue is, or empty when it is a current's standing cue.</summary>
    public string BeatId { get; set; } = "";

    /// <summary>Which of the villager's stages this is, or -1 for a beat.</summary>
    public int Stage { get; set; } = -1;

    public List<string> Tags { get; set; } = new();

    /// <summary>
    /// A subject the villager has already raised that this cue moves on from. Coming back to it
    /// is the point, so it is taken off the list of subjects to avoid.
    /// </summary>
    public string EarlierTopic { get; set; } = "";

    /// <summary>
    /// Whether the cue rides along with a thread the villager is picking back up, to say where
    /// the matter stands now. Such a line doesn't count toward the day's cap.
    /// </summary>
    public bool ForFollowUp { get; set; }

    public bool IsBeat => this.BeatId.Length > 0;
}

/// <summary>The director's limits, taken from the mod's settings.</summary>
public sealed class StoryLimits
{
    /// <summary>The most currents in a season.</summary>
    public int MaxCurrents { get; set; } = 2;

    /// <summary>The most beats in a season.</summary>
    public int MaxBeats { get; set; } = 2;

    /// <summary>The most villagers in one current.</summary>
    public int MaxVillagersPerCurrent { get; set; } = 3;

    /// <summary>The most stages one villager has in a current.</summary>
    public int MaxStages { get; set; } = 3;

    /// <summary>The most villagers whose line carries a cue on one day.</summary>
    public int MaxCarriersPerDay { get; set; } = 3;

    /// <summary>How many days a villager goes without a cue after a line of theirs carried one.</summary>
    public int RestDays { get; set; } = 2;

    /// <summary>The last day of a season on which a plan is still worth making.</summary>
    public int LastPlanningDay { get; set; } = 21;

    /// <summary>How many mornings a failed plan is asked for again before the season is left quiet.</summary>
    public int MaxPlanAttempts { get; set; } = 3;

    /// <summary>The longest a cue may run, in characters.</summary>
    public int MaxCueLength { get; set; } = 280;

    /// <summary>The most changes one nightly check may make.</summary>
    public int MaxNightlyChanges { get; set; } = 3;

    /// <summary>How much weight a current may carry: "gentle" or "stakes".</summary>
    public string Drama { get; set; } = StoryDrama.Default;

    /// <summary>The most villagers involved in a season's plan altogether.</summary>
    public int MaxInvolved => Math.Max(1, this.MaxCurrents) * 2;
}

/// <summary>How much weight a current may carry.</summary>
public static class StoryDrama
{
    /// <summary>Everyday texture only: moods, small projects, mild friction, things to look forward to.</summary>
    public const string Gentle = "gentle";

    /// <summary>One current may carry a real worry, a setback or a falling-out, as long as it settles within the season.</summary>
    public const string Stakes = "stakes";

    /// <summary>The tone a season is planned in when the setting doesn't say.</summary>
    public const string Default = Stakes;

    /// <summary>Read a setting. Anything that is neither tone is read as the default.</summary>
    public static string Parse(string? value)
    {
        string setting = value?.Trim() ?? "";
        if (string.Equals(setting, Gentle, StringComparison.OrdinalIgnoreCase))
            return Gentle;
        if (string.Equals(setting, Stakes, StringComparison.OrdinalIgnoreCase))
            return Stakes;
        return Default;
    }
}
