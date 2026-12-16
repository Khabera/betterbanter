namespace TownTalk;

/// <summary>
/// The mod's settings. SMAPI writes these to config.json in the mod's folder the first time the
/// game runs with the mod installed.
/// </summary>
public sealed class ModConfig
{
    /// <summary>Turn the mod off without uninstalling it. Villagers go back to the game's own lines.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Your Claude API key. Leave this empty to use the ANTHROPIC_API_KEY environment variable
    /// instead. The key stays on this computer and is only ever sent to the Claude API.
    /// </summary>
    public string ApiKey { get; set; } = "";

    /// <summary>The model that writes villagers' lines.</summary>
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>The model that writes each villager's nightly impression of the farmer.</summary>
    public string SummaryModel { get; set; } = "claude-opus-5-5";

    /// <summary>How much thinking the model does before it writes: low, medium or high. Low is quickest and suits one short line.</summary>
    public string Effort { get; set; } = "low";

    /// <summary>
    /// Let the API hand a request to another Claude model when a safety check declines it,
    /// instead of failing. A declined request otherwise means the villager keeps the game's line.
    /// </summary>
    public bool UseRefusalFallback { get; set; } = true;

    /// <summary>
    /// Keep the shared parts of the prompt (the writer's brief and each villager's card) in the
    /// API's cache for an hour instead of five minutes. Writing to the hour-long cache costs
    /// twice the normal input price instead of 1.25 times, and reading from either costs a
    /// twentieth, so this pays for itself as soon as more than five minutes pass between two
    /// lines, which in this game is most of the time.
    /// </summary>
    public bool LongPromptCache { get; set; } = true;

    /// <summary>How long to wait for a reply before giving up and keeping the game's line.</summary>
    public int RequestTimeoutSeconds { get; set; } = 25;

    /// <summary>
    /// How many new lines one villager can say in a day. The second line is what they say when
    /// you talk to them again. Set this to 1 to roughly halve what the mod spends.
    /// </summary>
    public int MaxLinesPerVillagerPerDay { get; set; } = 2;

    /// <summary>How many of the villagers closest to you have a line prepared at any one time.</summary>
    public int MaxNearbyVillagers { get; set; } = 4;

    /// <summary>How close a villager must be, in tiles, before a line is prepared for them.</summary>
    public int NearbyTiles { get; set; } = 20;

    /// <summary>The most dialogue requests the mod will send in one in-game day. A spending cap.</summary>
    public int MaxRequestsPerDay { get; set; } = 60;

    /// <summary>
    /// How often a villager comes back to something they told you on an earlier day, when there
    /// is something to come back to: 0 is never, 1 is every time. The default is about one line
    /// in four.
    /// </summary>
    public double FollowUpChance { get; set; } = 0.25;

    /// <summary>
    /// Have villagers react in new words when you hand them a gift. A reaction is only written
    /// when the game would accept the gift, and it is kept and said again whenever you bring
    /// that villager the same thing during the rest of the season.
    /// </summary>
    public bool GiftReactions { get; set; } = true;

    /// <summary>
    /// The model that writes reactions to gifts. They are short and reused, so the small, fast
    /// model does. Leave this empty to use the same model as everyday lines.
    /// </summary>
    public string GiftModel { get; set; } = "claude-haiku-5-5";

    /// <summary>The most gift reactions the mod will ask for in one in-game day. Counted apart from MaxRequestsPerDay.</summary>
    public int MaxGiftReactionsPerDay { get; set; } = 30;

    /// <summary>The longest a single dialogue box may run, in characters.</summary>
    public int MaxCharactersPerBox { get; set; } = 220;

    /// <summary>Keep the game's own line for the day and say the new line after it, rather than in its place.</summary>
    public bool KeepGameLines { get; set; } = false;

    /// <summary>Write each villager's impression of the farmer when the day ends. Turning this off saves requests but memory becomes a plain list of events.</summary>
    public bool NightlySummaries { get; set; } = true;

    /// <summary>
    /// Give each season a little shape. At the start of a season the mod asks for a small plan:
    /// one or two things going on in town, each involving a few villagers, and one or two small
    /// moments tied to particular days. Now and then one of those villagers has it on their
    /// mind when they talk. It adds no lines of its own and changes nothing in the game.
    /// </summary>
    public bool StoryDirector { get; set; } = true;

    /// <summary>
    /// The model that plans the season and looks the plan over at night. Planning happens once
    /// a season. Leave this empty to use the same model as everyday lines.
    /// </summary>
    public string DirectorModel { get; set; } = "claude-opus-5-5";

    /// <summary>The most things that can be going on in town in one season. The director may plan fewer, or none.</summary>
    public int MaxCurrentsPerSeason { get; set; } = 2;

    /// <summary>The most small moments tied to particular days in one season. The director may plan fewer, or none.</summary>
    public int MaxBeatsPerSeason { get; set; } = 2;

    /// <summary>The most villagers whose lines may carry something from the season's plan on any one day.</summary>
    public int MaxCueCarriersPerDay { get; set; } = 3;

    /// <summary>
    /// How much weight the season's plan may carry: "stakes" lets one current a season hold a
    /// real worry, a setback or a falling-out that is settled before the season ends, and
    /// "gentle" keeps everything at the scale of an ordinary week.
    /// </summary>
    public string StoryDrama { get; set; } = "stakes";

    /// <summary>
    /// On nights when something bears on the season's plan, ask whether it should change. Most
    /// nights nothing does and no request is made.
    /// </summary>
    public bool NightlyStoryCheck { get; set; } = true;

    /// <summary>
    /// Also write lines for villagers that have no personality card, such as ones added by other
    /// mods. Their voice then comes only from their existing dialogue.
    /// </summary>
    public bool TalkForVillagersWithoutCards { get; set; } = false;

    /// <summary>Write every prompt and reply to the SMAPI log. Useful when tuning cards; noisy otherwise.</summary>
    public bool LogPrompts { get; set; } = false;
}
