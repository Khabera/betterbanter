using StardewModdingAPI;
using StardewValley;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Story;
using BetterBanter.Core.World;

namespace BetterBanter.Framework;

/// <summary>
/// Gives a season a little shape. On the first morning of a season it asks for a plan: one to
/// three low-key things going on in town, each involving a few villagers, and a few small
/// moments tied to particular days. From then on it hands the dialogue director a short cue
/// for the odd line a villager was going to say anyway, and on nights when something bears on
/// the plan it asks whether the plan should change.
///
/// It never causes a line to be written, never touches the game's state, and writes nothing to
/// the save. Everything it knows is in one file beside the villagers' memories. When anything
/// goes wrong the season simply has no plan, and villagers talk as they would without one.
/// </summary>
internal sealed class StoryDirector
{
    /// <summary>Villagers the farmer can't simply walk up to, who are left out until they have met.</summary>
    private static readonly HashSet<string> HardToReach = new(StringComparer.Ordinal) { "Sandy", "Leo", "Dwarf", "Krobus" };

    /// <summary>The most town news shown to the director.</summary>
    private const int MaxNewsItems = 6;

    /// <summary>The longest a memory of today is quoted to the director, in characters.</summary>
    private const int MaxEventLength = 500;

    private readonly ModConfig config;
    private readonly IMonitor monitor;
    private readonly ILlmClient client;
    private readonly UsageTracker usage;
    private readonly MemoryStore store;
    private readonly CardLibrary cards;
    private readonly GameStateReader reader;
    private readonly OutputFilter filter;
    private readonly ReservedArcs reserved;
    private readonly Action<Action> runOnMainThread;
    private readonly Action<int> persist;
    private readonly StoryBoard board = new();

    private int generation;
    private bool planning;
    private bool reviewing;

    /// <summary>One villager a cue can be written for.</summary>
    private sealed record CastEntry(CharacterCard Card, NPC Npc);

    /// <param name="persist">
    /// Writes the story file, if the save on disk already holds the given day. Called when the
    /// plan arrives or changes outside the game's own save.
    /// </param>
    public StoryDirector(ModConfig config, IMonitor monitor, ILlmClient client, UsageTracker usage, MemoryStore store, CardLibrary cards, GameStateReader reader, OutputFilter filter, ReservedArcs reserved, Action<Action> runOnMainThread, Action<int> persist)
    {
        this.config = config;
        this.monitor = monitor;
        this.client = client;
        this.usage = usage;
        this.store = store;
        this.cards = cards;
        this.reader = reader;
        this.filter = filter;
        this.reserved = reserved;
        this.runOnMainThread = runOnMainThread;
        this.persist = persist;
    }

    /// <summary>Whether the director is at work: turned on, and able to reach the API.</summary>
    public bool IsOn => this.config.Enabled && this.config.StoryDirector && this.client.IsConfigured;

    /// <summary>The model the director's requests go to.</summary>
    private string Model => string.IsNullOrWhiteSpace(this.config.DirectorModel) ? this.config.Model : this.config.DirectorModel.Trim();

    /// <summary>Forget everything and ignore replies still on their way. Used when a save is closed.</summary>
    public void Reset()
    {
        this.generation++;
        this.planning = false;
        this.reviewing = false;
        this.board.Clear();
    }

    /// <summary>Take on a save's plan, wound back to the morning the save opens on.</summary>
    public void OnSaveLoaded(string memoryFolder, int today)
    {
        this.Reset();
        this.board.Limits = this.ReadLimits();
        this.board.Load(StoryStore.Load(memoryFolder, message => this.monitor.Log(message, LogLevel.Warn)), today);
    }

    /// <summary>Start a day, and ask for a plan if the season has none.</summary>
    public void OnDayStarted()
    {
        int today = Game1.Date.TotalDays;
        this.board.Limits = this.ReadLimits();
        this.board.BeginDay(today);

        if (this.IsOn && !this.planning && this.HasRoomToPlan() && this.board.WantsPlan(today))
            this.RequestPlan(today);
    }

    /// <summary>
    /// The cue a villager's next line carries, if any. Most lines carry none: the plan involves
    /// few villagers, each brings their part up once and then rests, and only a few may carry
    /// one on any day.
    /// </summary>
    /// <param name="name">The villager's internal name.</param>
    /// <param name="state">Where they stand with the farmer.</param>
    /// <param name="world">The moment.</param>
    /// <param name="followUp">The earlier line this one comes back to, if any.</param>
    /// <param name="hold">Whether a line is really being written, so a place is held for the cue. False for a preview.</param>
    public StoryCue? CueFor(string name, VillagerState state, WorldSnapshot world, SaidLine? followUp, bool hold)
    {
        if (!this.IsOn)
            return null;

        // A villager picking an earlier thread up says nothing new about the season, with one
        // exception: if that thread was a current, they are told where it stands now.
        if (followUp != null)
            return this.board.ForFollowUp(name, followUp.Day, followUp.Text, world.Day);

        // their birthday and the town's festivals are theirs to talk about
        if (state.IsBirthdayToday || !string.IsNullOrWhiteSpace(world.FestivalToday))
            return null;

        int minute = world.TimeOfDay / 100 * 60 + world.TimeOfDay % 100;
        return hold ? this.board.Take(name, world.Day, minute) : this.board.Peek(name, world.Day, minute);
    }

    /// <summary>A line that was being written with a cue will not be heard after all.</summary>
    public void Release(string name)
    {
        this.board.Release(name);
    }

    /// <summary>
    /// The farmer has heard a line that was written with a cue. Returns the villagers whose
    /// waiting lines carry a cue that is no longer allowed today and should be taken back.
    /// </summary>
    public List<string> Heard(StoryCue cue, string line, string topic)
    {
        HeardResult result = this.board.Heard(cue, line, topic, Game1.Date.TotalDays);
        string source = cue.IsBeat ? "beat " + cue.BeatId : "current " + cue.CurrentId;
        this.monitor.Log($"{cue.Villager}'s line carried a cue from {source} and {(result.Voiced ? "brought it up" : "left it out")}.", LogLevel.Trace);
        return result.StandDown;
    }

    /// <summary>Close a day, and ask whether the plan should change if anything bears on it.</summary>
    /// <param name="today">The day that is ending.</param>
    public void OnDayEnding(int today)
    {
        List<string> lapsed = this.board.EndDay(today);
        if (lapsed.Count > 0)
            this.monitor.Log($"A beat's days passed without the farmer running into it ({string.Join(", ", lapsed)}), so it fades.", LogLevel.Trace);

        SeasonPlan? plan = this.board.Plan;
        if (plan == null || !this.IsOn || !this.config.NightlyStoryCheck || this.reviewing)
            return;

        List<ReviewEvent> events = this.ReadTodaysEvents(today);
        if (!this.board.ShouldReview(today, events.Count > 0))
            return;

        this.RequestReview(plan, today, events);
    }

    /// <summary>Write the story file as it stood at the end of a day.</summary>
    public void Save(string memoryFolder, int throughDay)
    {
        StoryStore.Save(memoryFolder, this.board.Snapshot(throughDay));
    }

    /// <summary>The plan in plain words, for the console.</summary>
    public string Describe()
    {
        if (!this.config.StoryDirector)
            return "The story director is turned off (StoryDirector in config.json).";
        if (!this.IsOn)
            return "The story director is standing by, since the mod has no API key or is turned off.";

        string text = this.board.Describe(Game1.Date.TotalDays);
        if (this.planning)
            text += "\nA plan for this season has been asked for and hasn't arrived yet.";
        if (this.reviewing)
            text += "\nLast night's check of the plan hasn't come back yet.";
        return text;
    }

    /// <summary>One line on the director, for the status command.</summary>
    public string DescribeBriefly()
    {
        if (!this.config.StoryDirector)
            return "Story director: turned off.";
        if (!this.IsOn)
            return "Story director: standing by.";

        SeasonPlan? plan = this.board.Plan;
        if (plan == null)
            return this.planning ? "Story director: this season's plan is being made." : "Story director: no plan for this season.";

        int heard = this.board.State.Records.Count(record => record.Voiced);
        return $"Story director: {plan.Currents.Count} current(s) and {plan.Beats.Count} beat(s) this season, heard {heard} time(s) so far. Type betterbanter_story to read the plan.";
    }

    /// <summary>The request for a plan as it would be sent right now, for inspection.</summary>
    public string PreviewPlanPrompt()
    {
        int today = Game1.Date.TotalDays;
        List<CastEntry> cast = this.ReadCast(today);
        LlmRequest request = StoryPrompts.BuildPlan(this.BuildPlanContext(cast, today));
        return string.Join("\n\n----------\n\n", request.System.Select(block => block.Text.TrimEnd()).Append(request.User));
    }

    /// <summary>Throw this season's plan away and ask for a new one.</summary>
    public void Replan()
    {
        if (!this.IsOn)
        {
            this.monitor.Log(this.Describe(), LogLevel.Info);
            return;
        }
        if (this.planning)
        {
            this.monitor.Log("A plan is already being made. Give it a minute.", LogLevel.Info);
            return;
        }
        if (!this.HasRoomToPlan())
        {
            this.monitor.Log("MaxCurrentsPerSeason and MaxBeatsPerSeason are both 0 in config.json, so there is nothing to plan.", LogLevel.Info);
            return;
        }

        this.board.Discard();
        this.RequestPlan(Game1.Date.TotalDays);
    }

    private bool HasRoomToPlan()
    {
        return this.board.Limits.MaxCurrents > 0 || this.board.Limits.MaxBeats > 0;
    }

    private StoryLimits ReadLimits()
    {
        return new StoryLimits
        {
            MaxCurrents = Math.Clamp(this.config.MaxCurrentsPerSeason, 0, 5),
            MaxBeats = Math.Clamp(this.config.MaxBeatsPerSeason, 0, 8),
            MaxCarriersPerDay = Math.Clamp(this.config.MaxCueCarriersPerDay, 0, 6),
            Drama = StoryDrama.Parse(this.config.StoryDrama)
        };
    }

    private void RequestPlan(int today)
    {
        List<CastEntry> cast = this.ReadCast(today);
        if (cast.Count == 0)
            return; // nobody to plan for yet; tomorrow morning looks again

        this.board.NoteAttempt(today);

        LlmRequest request = StoryPrompts.BuildPlan(this.BuildPlanContext(cast, today));
        PlanRules rules = this.BuildRules(cast);
        string season = Game1.currentSeason ?? "spring";
        int year = Game1.year;
        string model = this.Model;
        int generation = this.generation;

        if (this.config.LogPrompts)
            this.monitor.Log($"Request for the season's plan:\n{request.User}", LogLevel.Debug);
        this.monitor.Log($"Asking {model} what is quietly going on in town this {season}. This is one request, and nothing in the game waits on it.", LogLevel.Info);

        this.planning = true;
        Task.Run(async () =>
        {
            LlmResponse response = await this.Send(request).ConfigureAwait(false);
            this.runOnMainThread(() => this.OnPlan(response, generation, today, season, year, rules, model));
        });
    }

    private void OnPlan(LlmResponse response, int generation, int today, string season, int year, PlanRules rules, string model)
    {
        this.usage.Record(response, model);
        if (generation != this.generation)
            return; // the save was closed while the request was out

        this.planning = false;
        if (!Context.IsWorldReady || this.board.Plan != null || StoryBoard.SeasonOf(Game1.Date.TotalDays) != StoryBoard.SeasonOf(today))
            return;

        if (this.config.LogPrompts && !string.IsNullOrWhiteSpace(response.Text))
            this.monitor.Log($"Reply with the season's plan ({response.Outcome}, {response.Model}):\n{response.Text.Trim()}", LogLevel.Debug);

        var notes = new List<string>();
        SeasonPlan? plan = null;
        if (response.IsOk)
            plan = PlanParser.ParsePlan(response.Text, rules, today, season, year, out notes);
        if (plan == null)
        {
            string why = response.IsOk ? "the reply couldn't be read" : $"{response.Outcome}: {response.Error}";
            bool again = this.board.WantsPlan(today + 1);
            string next = again ? "Tomorrow morning will try again." : "This will be a quiet season, with villagers talking as they always do.";
            LogLevel level = response.Outcome == LlmOutcome.BadRequest ? LogLevel.Warn : LogLevel.Info;
            string hint = response.Outcome == LlmOutcome.BadRequest ? " Check DirectorModel in config.json." : "";
            this.monitor.Log($"The season's plan couldn't be made ({why}).{hint} {next}", level);
            return;
        }

        // the notes say what the director asked for that the rules left out, and why
        this.board.Adopt(plan);
        foreach (string note in notes)
            this.monitor.Log("Left out of the season's plan: " + note, LogLevel.Trace);

        this.monitor.Log(plan.Currents.Count == 0 && plan.Beats.Count == 0
            ? "The director planned a quiet season: nothing in particular is going on in town."
            : $"This season has {Count(plan.Currents.Count, "current")} and {Count(plan.Beats.Count, "beat")}. Type betterbanter_story to read the plan, which gives away what villagers may bring up.", LogLevel.Info);

        // The plan cost a request, so keep it even if the day is never saved.
        this.persist(today - 1);
    }

    private void RequestReview(SeasonPlan plan, int today, List<ReviewEvent> events)
    {
        List<CastEntry> cast = this.ReadCast(today);
        List<string> involved = this.board.Involved();
        List<CueRecord> shown = this.board.LinesToReview();

        var context = new ReviewContext
        {
            Season = plan.Season,
            Year = plan.Year,
            Today = today,
            Plan = plan,
            Lines = shown,
            Events = events,
            Calendar = this.reader.ReadCalendar(StoryBoard.DayOfMonth(today) + 1),
            Cast = cast.Where(entry => involved.Contains(entry.Card.Name, StringComparer.OrdinalIgnoreCase)).Select(entry => this.ToMember(entry, today)).ToList(),
            Limits = this.board.Limits
        };

        LlmRequest request = StoryPrompts.BuildReview(context);
        PlanRules rules = this.BuildRules(cast);
        string model = this.Model;
        int generation = this.generation;

        if (this.config.LogPrompts)
            this.monitor.Log($"Request for tonight's look at the season's plan:\n{request.User}", LogLevel.Debug);
        this.monitor.Log("Asking whether the season's plan should change after today.", LogLevel.Trace);

        this.reviewing = true;
        Task.Run(async () =>
        {
            LlmResponse response = await this.Send(request).ConfigureAwait(false);
            this.runOnMainThread(() => this.OnReview(response, generation, plan, today, shown, rules, model));
        });
    }

    private void OnReview(LlmResponse response, int generation, SeasonPlan plan, int today, List<CueRecord> shown, PlanRules rules, string model)
    {
        this.usage.Record(response, model);
        if (generation != this.generation)
            return; // the save was closed while the request was out

        this.reviewing = false;
        if (!ReferenceEquals(plan, this.board.Plan))
            return; // the plan was replaced or the season turned in the meantime

        if (this.config.LogPrompts && !string.IsNullOrWhiteSpace(response.Text))
            this.monitor.Log($"Reply on the season's plan ({response.Outcome}, {response.Model}):\n{response.Text.Trim()}", LogLevel.Debug);

        NightlyDecision? decision = response.IsOk ? PlanParser.ParseNightly(response.Text) : null;
        if (decision == null)
        {
            this.monitor.Log($"The season's plan wasn't looked over tonight ({(response.IsOk ? "the reply couldn't be read" : response.Outcome + ": " + response.Error)}). It stands as it is.", LogLevel.Trace);

            // a reply that was declined, cut off or unreadable would be again, so don't re-ask about the same lines
            if (response.IsOk || response.Outcome is LlmOutcome.Refused or LlmOutcome.Truncated or LlmOutcome.BadRequest)
            {
                this.board.MarkReviewed(today);
                this.persist(today);
            }
            return;
        }

        List<string> notes = this.board.Apply(decision, shown, today, rules);
        this.monitor.Log(notes.Count == 0
            ? "The director looked the season's plan over and left it as it is."
            : "The director looked the season's plan over:\n  " + string.Join("\n  ", notes), LogLevel.Trace);
        this.persist(today);
    }

    /// <summary>Send a request, turning anything unexpected into an ordinary failure.</summary>
    private async Task<LlmResponse> Send(LlmRequest request)
    {
        try
        {
            return await this.client.CompleteAsync(request, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new LlmResponse { Outcome = LlmOutcome.Unavailable, Error = ex.Message };
        }
    }

    /// <summary>The villagers a cue can be written for this season.</summary>
    private List<CastEntry> ReadCast(int today)
    {
        var cast = new List<CastEntry>();
        Farmer player = Game1.player;
        bool firstSeason = StoryBoard.SeasonOf(today) == 0;
        bool hasPartner = !string.IsNullOrEmpty(player.spouse) && (player.isMarriedOrRoommates() || player.isEngaged());

        foreach (string name in this.cards.Names.OrderBy(name => name, StringComparer.Ordinal))
        {
            if (!this.cards.TryGet(name, out CharacterCard card) || card.FromYear > Game1.year)
                continue;

            NPC? npc = Game1.getCharacterFromName(name);
            if (npc == null || !npc.IsVillager)
                continue;

            // A current nobody hears is wasted. After the first season, someone the farmer has
            // still not met is left out; in the first, only those who can't be walked up to.
            bool met = player.friendshipData.ContainsKey(name);
            if (!met && (!firstSeason || HardToReach.Contains(name)))
                continue;
            if (name == "Dwarf" && !player.canUnderstandDwarves)
                continue;

            // a partner lives at the farm and talks from the game's marriage lines
            if (hasPartner && name == player.spouse)
                continue;

            cast.Add(new CastEntry(card, npc));
        }
        return cast;
    }

    private CastMember ToMember(CastEntry entry, int today)
    {
        string name = entry.Card.Name;
        VillagerMemory? memory = this.store.Has(name) ? this.store.Get(name) : null;
        return StoryCast.Member(entry.Card, this.reader.ReadVillager(entry.Npc, 0), memory, today, GameStateReader.BirthdayThisSeason(entry.Npc), this.reserved);
    }

    private PlanContext BuildPlanContext(List<CastEntry> cast, int today)
    {
        TownMemory town = this.store.Town;
        List<string> news = town.News
            .Where(item => item.Kind == MemoryKind.Note && item.Day <= today && today - item.Day <= StoryBoard.DaysPerSeason)
            .Select(item => item.Text)
            .ToList();

        return new PlanContext
        {
            Season = Game1.currentSeason ?? "spring",
            Year = Game1.year,
            DayOfMonth = Game1.dayOfMonth,
            Calendar = this.reader.ReadCalendar(Game1.dayOfMonth),
            TownFacts = this.reader.ReadTownFacts(town),
            RecentNews = news.Skip(Math.Max(0, news.Count - MaxNewsItems)).ToList(),
            FarmerName = Game1.player.Name ?? "",
            FarmName = Game1.player.farmName.Value ?? "",
            FarmerSpouse = GameStateReader.ReadSpouseName(),
            HandsOff = this.reserved.ForEveryone.ToList(),
            Cast = cast.Select(entry => this.ToMember(entry, today)).ToList(),
            History = this.board.State.History.ToList(),
            Limits = this.board.Limits
        };
    }

    private PlanRules BuildRules(List<CastEntry> cast)
    {
        return StoryCast.Rules(
            cast.Select(entry => new KeyValuePair<CharacterCard, string>(entry.Card, entry.Npc.displayName ?? entry.Card.Name)),
            this.board.Limits,
            this.filter,
            this.reserved,
            Game1.player.Name);
    }

    /// <summary>
    /// What happened today that bears on the plan: a scene or a change of standing between the
    /// farmer and someone in it, or a change to the town. These are what can overtake a cue.
    /// </summary>
    private List<ReviewEvent> ReadTodaysEvents(int today)
    {
        var events = new List<ReviewEvent>();
        foreach (string name in this.board.Involved())
        {
            if (!this.store.Has(name))
                continue;

            foreach (MemoryEvent memoryEvent in this.store.Get(name).Events)
            {
                if (memoryEvent.Day == today && memoryEvent.Kind is MemoryKind.Cutscene or MemoryKind.Relationship)
                    events.Add(new ReviewEvent { Villager = name, Text = Shorten(memoryEvent.Text) });
            }
        }

        foreach (MemoryEvent news in this.store.Town.News)
        {
            if (news.Day == today && news.Kind == MemoryKind.Note)
                events.Add(new ReviewEvent { Text = Shorten(news.Text) });
        }
        return events;
    }

    private static string Shorten(string text)
    {
        string trimmed = text.Trim();
        return trimmed.Length <= MaxEventLength ? trimmed : trimmed[..MaxEventLength].TrimEnd() + "...";
    }

    private static string Count(int number, string noun)
    {
        return number == 1 ? "1 " + noun : number + " " + noun + "s";
    }
}
