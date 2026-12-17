using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Prompting;
using BetterBanter.Core.Story;
using BetterBanter.Core.World;

namespace BetterBanter.Framework;

/// <summary>
/// Decides who gets a new line, asks for it, checks it, and hands it to the game.
///
/// Lines are prepared ahead of time for the villagers nearest the farmer, so that by the time
/// the farmer walks over and talks, the line is already waiting in the villager's dialogue. If
/// it isn't ready, or anything at all goes wrong, the villager simply says what the game would
/// have had them say. The game's own code shows the line, so friendship, quests and gifts all
/// behave as they always do.
/// </summary>
internal sealed partial class DialogueDirector
{
    private enum SlotState
    {
        /// <summary>Nothing prepared.</summary>
        Idle,

        /// <summary>A request is with the API.</summary>
        Requesting,

        /// <summary>A line has passed the filter and is waiting for a safe moment to be placed.</summary>
        Ready,

        /// <summary>The line is in the villager's dialogue, waiting for the farmer to talk to them.</summary>
        Placed
    }

    /// <summary>One villager's state for the day.</summary>
    private sealed class Slot
    {
        public string Name = "";
        public SlotState State = SlotState.Idle;
        public FilteredLine? Line;
        public string GameText = "";
        public Dialogue? Placed;
        public Dialogue? Replaced;
        public int LinesToday;
        public int RequestsToday;
        public int PreparedTime;
        public string PreparedLocation = "";
        public int QuietUntil;

        /// <summary>The earlier line the prepared line comes back to, if it was asked to pick up a thread.</summary>
        public SaidLine? FollowUp;

        /// <summary>What the season's plan put on the villager's mind for the prepared line, if anything.</summary>
        public StoryCue? Cue;

        /// <summary>
        /// Whether the prepared line is to be taken back because the day's share of lines from
        /// the season's plan has been heard. It is done as soon as dialogue can be touched.
        /// </summary>
        public bool StandDown;

        /// <summary>Counts the requests made for this villager, so a reply to one that was given up on is ignored.</summary>
        public int Serial;
    }

    /// <summary>How many requests may be with the API at once.</summary>
    private const int MaxConcurrentRequests = 3;

    /// <summary>The most requests one villager can cost in a day, counting retries and refreshed lines.</summary>
    private const int MaxRequestsPerVillagerPerDay = 4;

    /// <summary>How many in-game minutes an unheard line stays usable before a fresh one is written.</summary>
    private const int StaleAfterMinutes = 360;

    /// <summary>
    /// How long the API keeps the shared writer's brief cached after a request: an hour with the
    /// long cache, five minutes without, less a margin. Within this window requests can run side
    /// by side and all read the cache; outside it, one request goes first to write the cache so
    /// the others don't each pay full price for the same brief. (An entry can only be read once
    /// the reply that writes it has begun.)
    /// </summary>
    private TimeSpan CacheWarmWindow => this.config.LongPromptCache ? TimeSpan.FromMinutes(55) : TimeSpan.FromSeconds(270);

    /// <summary>Marks in the game's own dialogue text that do more than show words.</summary>
    private static readonly string[] CommandMarks =
    {
        "$q", "$r", "$y", "$t ", "$v ", "$p ", "$1 ", "$action", "%revealtaste", "%item", "["
    };

    private readonly ModConfig config;
    private readonly IMonitor monitor;
    private readonly ILlmClient client;
    private readonly UsageTracker usage;
    private readonly MemoryStore store;
    private readonly CardLibrary cards;
    private readonly GameStateReader reader;
    private readonly OutputFilter filter;
    private readonly Action<Action> runOnMainThread;

    private readonly Dictionary<string, Slot> slots = new(StringComparer.Ordinal);
    private bool standDownsPending;
    private int generation;
    private int inFlight;
    private int requestsToday;
    private int linesShownToday;
    private bool disabled;
    private string disabledReason = "";
    private bool warnedBudget;
    private int consecutiveFailures;
    private DateTime pausedUntilUtc = DateTime.MinValue;
    private DateTime lastReplyUtc = DateTime.MinValue;

    public DialogueDirector(ModConfig config, IMonitor monitor, ILlmClient client, UsageTracker usage, MemoryStore store, CardLibrary cards, GameStateReader reader, OutputFilter filter, Action<Action> runOnMainThread)
    {
        this.config = config;
        this.monitor = monitor;
        this.client = client;
        this.usage = usage;
        this.store = store;
        this.cards = cards;
        this.reader = reader;
        this.filter = filter;
        this.runOnMainThread = runOnMainThread;
    }

    /// <summary>
    /// The season's plan, which now and then gives a line something to be about. Null leaves
    /// every line as it would be without one.
    /// </summary>
    public StoryDirector? Story { get; set; }

    /// <summary>Whether the mod writes lines for a villager, by internal name.</summary>
    public bool IsTracked(string name)
    {
        return this.config.TalkForVillagersWithoutCards || this.cards.TryGet(name, out _);
    }

    /// <summary>Drop everything in progress. Used when a save is opened or closed.</summary>
    public void Reset()
    {
        this.generation++;
        this.slots.Clear();
        this.standDownsPending = false;
        this.requestsToday = 0;
        this.linesShownToday = 0;
        this.warnedBudget = false;
        this.consecutiveFailures = 0;
        this.pausedUntilUtc = DateTime.MinValue;
        this.ResetGifts();
    }

    /// <summary>Start a new day with a clean slate. The game has rebuilt every villager's dialogue overnight.</summary>
    public void OnDayStarted()
    {
        this.Reset();
    }

    /// <summary>The day is over. Replies still on their way are for a day that no longer exists.</summary>
    public void OnDayEnding()
    {
        this.generation++;
        this.slots.Clear();
        this.standDownsPending = false;
        this.RemovePlacedGifts();
    }

    /// <summary>Called on every game tick while a save is loaded.</summary>
    public void Tick(uint ticks)
    {
        if (!Context.IsWorldReady)
            return;

        // notice the moment one of our lines comes up on screen
        if (Game1.activeClickableMenu is DialogueBox box && box.characterDialogue != null)
        {
            Slot? shown = null;
            foreach (Slot slot in this.slots.Values)
            {
                if (slot.Placed != null && ReferenceEquals(slot.Placed, box.characterDialogue))
                {
                    shown = slot;
                    break;
                }
            }

            if (shown != null)
                this.OnLineShown(shown);
        }

        if (this.standDownsPending && CanTouchDialogue())
            this.TakeBackStoodDown();

        this.NoticeGiftReaction();

        if (ticks % 30 == 0)
            this.Maintain();
        if (ticks % 15 == 0)
            this.ConsiderGifts(ticks);
    }

    /// <summary>
    /// Look at who is near the farmer and prepare lines for those who have none. Called when the
    /// farmer changes location, as the clock moves, and whenever a request finishes.
    /// </summary>
    public void Consider()
    {
        if (!this.CanWork())
            return;

        GameLocation? location = Game1.currentLocation;
        if (location == null)
            return;

        Vector2 farmerTile = Game1.player.Tile;
        var nearby = new List<KeyValuePair<NPC, float>>();
        foreach (NPC npc in location.characters)
        {
            if (!this.IsCandidate(npc))
                continue;
            float distance = Vector2.Distance(npc.Tile, farmerTile);
            if (distance <= this.config.NearbyTiles)
                nearby.Add(new KeyValuePair<NPC, float>(npc, distance));
        }

        foreach (KeyValuePair<NPC, float> pair in nearby.OrderBy(p => p.Value).Take(Math.Max(1, this.config.MaxNearbyVillagers)))
        {
            NPC npc = pair.Key;
            Slot slot = this.GetSlot(npc.Name);
            this.DropIfStale(slot, npc);

            if (slot.State != SlotState.Idle || !this.MayRequest(slot))
                continue;
            if (!this.HasCapacity())
                break;

            this.StartRequest(slot, npc, retryReason: "");
        }
    }

    /// <summary>Build the prompt for a villager as it would be sent right now, for inspection.</summary>
    public string PreviewPrompt(NPC npc)
    {
        if (!this.TryGetCard(npc, out CharacterCard card))
            return $"There is no personality card for '{npc.Name}'.";

        Slot slot = this.GetSlot(npc.Name);
        DialogueContext context = this.BuildContext(npc, card, slot, "");
        context.FollowUp = this.PickFollowUp(npc, slot, context.State);
        context.Cue = this.Story?.CueFor(npc.Name, context.State, context.World, context.FollowUp, hold: false);
        LlmRequest request = PromptBuilder.BuildDialogue(context);
        return string.Join("\n\n----------\n\n", request.System.Select(block => block.Text.TrimEnd()).Append(request.User));
    }

    /// <summary>Ask for a line for a villager and write the result to the log without showing it in the game.</summary>
    public void RunTest(NPC npc)
    {
        if (!this.client.IsConfigured)
        {
            this.monitor.Log("No API key is set, so there is nothing to test. See the README for where it goes.", LogLevel.Warn);
            return;
        }
        if (!this.TryGetCard(npc, out CharacterCard card))
        {
            this.monitor.Log($"There is no personality card for '{npc.Name}'.", LogLevel.Warn);
            return;
        }

        Slot slot = this.GetSlot(npc.Name);
        DialogueContext context = this.BuildContext(npc, card, slot, "");
        context.FollowUp = this.PickFollowUp(npc, slot, context.State);
        context.Cue = this.Story?.CueFor(npc.Name, context.State, context.World, context.FollowUp, hold: false);
        LlmRequest request = PromptBuilder.BuildDialogue(context);
        FilterContext filterContext = this.BuildFilterContext(npc, card, context.State, context.FollowUp, forEverydayLine: true, carriedTopic: context.Cue?.EarlierTopic ?? "");
        string name = npc.Name;
        string model = this.config.Model;
        this.monitor.Log($"Asking {model} for a line from {name}...", LogLevel.Info);

        Task.Run(async () =>
        {
            LlmResponse response = await this.Send(request).ConfigureAwait(false);
            this.runOnMainThread(() =>
            {
                this.usage.Record(response, model);
                if (!response.IsOk)
                {
                    this.monitor.Log($"The request did not succeed ({response.Outcome}): {response.Error}", LogLevel.Warn);
                    return;
                }

                FilterResult result = this.filter.Check(response.Text, filterContext);
                this.monitor.Log($"Reply from {response.Model}:\n{response.Text.Trim()}", LogLevel.Info);
                this.monitor.Log($"Tokens: {response.Usage.Describe()} Run the test again and the brief, most of the input, should be read from the cache.", LogLevel.Info);
                this.monitor.Log(result.Accepted && result.Line != null
                    ? $"The filter accepted it. In the game {name} would say: {DialogueFormatter.ToGameString(result.Line, this.reader.PortraitCount(npc))}"
                    : $"The filter set it aside: {result.Reason}", LogLevel.Info);
            });
        });
    }

    /// <summary>A few lines on what the director is doing, for the status command.</summary>
    public string Describe()
    {
        var lines = new List<string>();
        if (!this.config.Enabled)
            lines.Add("The mod is turned off in config.json.");
        else if (!this.client.IsConfigured)
            lines.Add("No API key is set, so villagers are using the game's own lines.");
        else if (this.disabled)
            lines.Add($"Stopped for this session: {this.disabledReason}");
        else if (DateTime.UtcNow < this.pausedUntilUtc)
            lines.Add($"Paused for another {(int)(this.pausedUntilUtc - DateTime.UtcNow).TotalSeconds} seconds after failed requests.");
        else
            lines.Add("Running.");

        lines.Add($"Today: {this.linesShownToday} new lines heard, {this.requestsToday} of {this.config.MaxRequestsPerDay} dialogue requests used, {this.inFlight} in progress.");

        var waiting = this.slots.Values.Where(slot => slot.State is SlotState.Ready or SlotState.Placed).Select(slot => slot.Name).OrderBy(name => name).ToList();
        if (waiting.Count > 0)
            lines.Add($"Lines waiting to be heard: {string.Join(", ", waiting)}.");

        lines.Add(this.DescribeGifts());

        return string.Join("\n", lines);
    }

    /// <summary>Whether the mod may write lines for this villager at all today.</summary>
    private bool IsCandidate(NPC npc)
    {
        if (npc == null || !npc.IsVillager || npc.IsInvisible || npc.isSleeping.Value || npc.EventActor || npc.SimpleNonVillagerNPC)
            return false;
        if (!this.TryGetCard(npc, out CharacterCard card) || card.FromYear > Game1.year)
            return false;

        // The first meeting belongs to the game's own introduction.
        if (!Game1.player.friendshipData.ContainsKey(npc.Name))
            return false;

        // The dwarf speaks no language the farmer knows until the translation guide is found,
        // and Krobus keeps silent on Fridays.
        if (npc.Name == "Dwarf" && !Game1.player.canUnderstandDwarves)
            return false;
        if (npc.Name == "Krobus" && Game1.shortDayNameFromDayOfSeason(Game1.dayOfMonth) == "Fri")
            return false;

        try
        {
            return npc.CanSocialize;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool TryGetCard(NPC npc, out CharacterCard card)
    {
        if (this.cards.TryGet(npc.Name, out card))
            return true;
        if (!this.config.TalkForVillagersWithoutCards)
            return false;

        card = this.reader.GenericCard(npc);
        return true;
    }

    /// <summary>Whether the mod is in a state to ask for anything at all right now.</summary>
    private bool IsRunning()
    {
        if (!this.config.Enabled || this.disabled || !Context.IsWorldReady)
            return false;

        if (!this.client.IsConfigured)
            return false; // the mod says so once when the game starts

        return !Game1.eventUp && !Game1.isFestival() && DateTime.UtcNow >= this.pausedUntilUtc;
    }

    /// <summary>Whether a new everyday line may be asked for.</summary>
    private bool CanWork()
    {
        if (!this.IsRunning())
            return false;

        if (this.requestsToday >= this.config.MaxRequestsPerDay)
        {
            if (!this.warnedBudget)
            {
                this.warnedBudget = true;
                this.monitor.Log($"Today's limit of {this.config.MaxRequestsPerDay} dialogue requests has been reached. Villagers will use the game's own lines until tomorrow. The limit is MaxRequestsPerDay in config.json.", LogLevel.Info);
            }
            return false;
        }

        return true;
    }

    private bool MayRequest(Slot slot)
    {
        return slot.LinesToday < this.config.MaxLinesPerVillagerPerDay
            && slot.RequestsToday < MaxRequestsPerVillagerPerDay
            && Game1.timeOfDay >= slot.QuietUntil;
    }

    private bool HasCapacity()
    {
        bool cacheIsWarm = DateTime.UtcNow - this.lastReplyUtc < CacheWarmWindow;
        return this.inFlight < (cacheIsWarm ? MaxConcurrentRequests : 1);
    }

    private Slot GetSlot(string name)
    {
        if (!this.slots.TryGetValue(name, out Slot? slot))
        {
            slot = new Slot { Name = name };
            this.slots[name] = slot;
        }
        return slot;
    }

    private DialogueContext BuildContext(NPC npc, CharacterCard card, Slot slot, string retryReason)
    {
        VillagerState state = this.reader.ReadVillager(npc, slot.LinesToday);
        return new DialogueContext
        {
            Card = card,
            Facts = this.reader.ReadFacts(npc),
            State = state,
            World = this.reader.ReadWorld(npc, this.store.Town),
            Memory = this.store.Get(npc.Name),
            Town = this.store.Town,
            SampleLines = this.reader.ReadSampleLines(npc, state.Hearts),
            RetryReason = retryReason
        };
    }

    /// <summary>
    /// Decide whether this line comes back to something the villager said on an earlier day.
    /// The choice is the same each time the same line is asked for, so a second attempt doesn't
    /// change course.
    /// </summary>
    private SaidLine? PickFollowUp(NPC npc, Slot slot, VillagerState state)
    {
        if (state.IsBirthdayToday)
            return null; // they have their own day to talk about

        double chance = Math.Clamp(this.config.FollowUpChance, 0, 1);
        return FollowUps.Pick(this.store.Get(npc.Name), Game1.Date.TotalDays, chance, GameStateReader.LineSeed(npc, slot.LinesToday));
    }

    /// <param name="npc">The villager.</param>
    /// <param name="card">Their card.</param>
    /// <param name="state">Where they stand with the farmer.</param>
    /// <param name="followUp">The earlier line this one was asked to come back to, if any.</param>
    /// <param name="forEverydayLine">
    /// Whether the draft is an everyday line, which must stay off subjects raised in the last
    /// few days. A reaction to a gift is about the gift whatever was said before.
    /// </param>
    /// <param name="carriedTopic">
    /// The subject under which the villager last brought up something the season's plan now
    /// moves along, if any. Coming back to that one is the point, as with a thread picked up.
    /// </param>
    private FilterContext BuildFilterContext(NPC npc, CharacterCard card, VillagerState state, SaidLine? followUp = null, bool forEverydayLine = false, string carriedTopic = "")
    {
        bool isPartner = state.Relationship is RelationshipStatus.Dating or RelationshipStatus.Engaged or RelationshipStatus.Married;
        VillagerMemory memory = this.store.Get(npc.Name);
        int today = Game1.Date.TotalDays;
        return new FilterContext
        {
            RecentTopics = forEverydayLine
                ? memory.RecentLines.Where(line => line.Topic.Length > 0 && today - line.Day <= Topics.RestDays).Select(line => line.Topic).ToList()
                : new List<string>(),
            FollowUpTopic = followUp?.Topic ?? carriedTopic,
            RecentLines = memory.RecentLines.Select(line => line.Text).ToList(),
            GuardedTerms = OutputFilter.GuardedTermsFor(card, state.Hearts, isPartner),
            IsPartner = isPartner,
            MaxCharsPerBox = this.config.MaxCharactersPerBox,
            SpeakerName = string.IsNullOrWhiteSpace(npc.displayName) ? npc.Name : npc.displayName,
            AllowedNames = this.reader.ReadPlayerNames()
        };
    }

    private void StartRequest(Slot slot, NPC npc, string retryReason)
    {
        if (!this.TryGetCard(npc, out CharacterCard card))
            return;

        DialogueContext context;
        LlmRequest request;
        FilterContext filterContext;
        try
        {
            context = this.BuildContext(npc, card, slot, retryReason);
            context.FollowUp = this.PickFollowUp(npc, slot, context.State);
            context.Cue = this.Story?.CueFor(npc.Name, context.State, context.World, context.FollowUp, hold: true);
            request = PromptBuilder.BuildDialogue(context);
            filterContext = this.BuildFilterContext(npc, card, context.State, context.FollowUp, forEverydayLine: true, carriedTopic: context.Cue?.EarlierTopic ?? "");
        }
        catch (Exception ex)
        {
            this.monitor.Log($"Couldn't put together a prompt for {npc.Name}, so they keep the game's line: {ex.Message}", LogLevel.Trace);
            this.GiveUp(slot);
            return;
        }

        slot.State = SlotState.Requesting;
        slot.FollowUp = context.FollowUp;
        slot.Cue = context.Cue;
        slot.StandDown = false;
        slot.Serial++;
        slot.RequestsToday++;
        slot.PreparedTime = Game1.timeOfDay;
        slot.PreparedLocation = Game1.currentLocation?.NameOrUniqueName ?? "";
        this.requestsToday++;
        this.inFlight++;

        if (this.config.LogPrompts)
            this.monitor.Log($"Prompt for {npc.Name}:\n{PromptBuilder.DescribeVillagerBlocks(request)}\n\n{request.User}", LogLevel.Debug);

        string name = npc.Name;
        string model = this.config.Model;
        int generation = this.generation;
        int serial = slot.Serial;
        bool isRetry = retryReason.Length > 0;

        Task.Run(async () =>
        {
            LlmResponse response = await this.Send(request).ConfigureAwait(false);
            this.runOnMainThread(() => this.OnResponse(name, generation, serial, response, filterContext, isRetry, model));
        });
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

    private void OnResponse(string name, int generation, int serial, LlmResponse response, FilterContext filterContext, bool isRetry, string model)
    {
        this.inFlight = Math.Max(0, this.inFlight - 1);
        this.usage.Record(response, model);
        if (response.Usage.TotalInputTokens > 0)
            this.monitor.Log($"Line for {name}: {response.Usage.Describe()}", this.config.LogPrompts ? LogLevel.Debug : LogLevel.Trace);

        if (response.Outcome is LlmOutcome.Ok or LlmOutcome.Truncated or LlmOutcome.Refused)
        {
            this.lastReplyUtc = DateTime.UtcNow;
            this.consecutiveFailures = 0;
        }

        if (generation != this.generation || !Context.IsWorldReady)
            return; // the day ended, or the save was closed, while the request was out

        Slot slot = this.GetSlot(name);
        if (slot.State != SlotState.Requesting || slot.Serial != serial)
            return; // this request was given up on while it was out

        if (this.config.LogPrompts && !string.IsNullOrWhiteSpace(response.Text))
            this.monitor.Log($"Reply for {name} ({response.Outcome}, {response.Model}):\n{response.Text.Trim()}", LogLevel.Debug);

        NPC? npc = Game1.getCharacterFromName(name);
        switch (response.Outcome)
        {
            case LlmOutcome.Ok:
            {
                FilterResult result = this.filter.Check(response.Text, filterContext);
                if (result.Accepted && result.Line != null && npc != null)
                {
                    slot.Line = result.Line;
                    slot.GameText = DialogueFormatter.ToGameString(result.Line, this.reader.PortraitCount(npc));
                    slot.State = SlotState.Ready;
                    this.TryPlace(slot, npc);
                }
                else
                {
                    this.monitor.Log($"A draft for {name} was set aside: {result.Reason}", LogLevel.Trace);
                    this.RetryOrGiveUp(slot, npc, isRetry, result.Reason);
                }
                break;
            }

            case LlmOutcome.Truncated:
                this.monitor.Log($"A reply for {name} was cut off before it finished.", LogLevel.Trace);
                this.RetryOrGiveUp(slot, npc, isRetry, "it ran too long; keep it to one or two short dialogue boxes");
                break;

            case LlmOutcome.Refused:
                this.monitor.Log($"The model declined to write a line for {name}. They keep the game's line.", LogLevel.Trace);
                this.GiveUp(slot);
                break;

            case LlmOutcome.AuthError:
                slot.State = SlotState.Idle;
                this.DropCue(slot);
                this.Disable($"The Claude API did not accept the API key ({response.Error}). Check ApiKey in config.json, then restart the game.");
                break;

            case LlmOutcome.BadRequest:
                slot.State = SlotState.Idle;
                this.DropCue(slot);
                this.Disable($"The Claude API rejected the request ({response.Error}). Check the Model and Effort settings in config.json, then restart the game.");
                break;

            case LlmOutcome.RateLimited:
                slot.State = SlotState.Idle;
                this.DropCue(slot);
                this.Pause(response.RetryAfter ?? TimeSpan.FromSeconds(60), "the API asked us to slow down");
                break;

            default:
                slot.State = SlotState.Idle;
                this.DropCue(slot);
                this.consecutiveFailures++;
                this.monitor.Log($"A request for {name} failed: {response.Error}", LogLevel.Trace);
                if (this.consecutiveFailures >= 3)
                {
                    double minutes = Math.Min(10, 2 * Math.Pow(2, this.consecutiveFailures - 3));
                    this.Pause(TimeSpan.FromMinutes(minutes), "several requests in a row failed");
                }
                break;
        }

        this.Consider();
    }

    private void RetryOrGiveUp(Slot slot, NPC? npc, bool wasRetry, string reason)
    {
        slot.State = SlotState.Idle;
        if (!wasRetry && npc != null && this.CanWork() && this.MayRequest(slot) && this.IsCandidate(npc))
            this.StartRequest(slot, npc, string.IsNullOrWhiteSpace(reason) ? "it did not read like something the villager would say" : reason);
        else
            this.GiveUp(slot);
    }

    /// <summary>Stop trying for this villager for a couple of in-game hours. They keep the game's line.</summary>
    private void GiveUp(Slot slot)
    {
        slot.State = SlotState.Idle;
        slot.Line = null;
        slot.GameText = "";
        slot.Placed = null;
        slot.Replaced = null;
        slot.FollowUp = null;
        this.DropCue(slot);
        slot.QuietUntil = Game1.timeOfDay + 200;
    }

    /// <summary>The slot's line will not be heard, so whatever it carried from the season's plan is free again.</summary>
    private void DropCue(Slot slot)
    {
        slot.Cue = null;
        slot.StandDown = false;
        this.Story?.Release(slot.Name);
    }

    /// <summary>
    /// The day's share of lines from the season's plan has been heard, and this villager has
    /// another one waiting. It is taken back so the limit holds, and an ordinary line is
    /// written in its place the next time the farmer is near.
    /// </summary>
    private void StandDown(string name)
    {
        if (!this.slots.TryGetValue(name, out Slot? slot) || slot.Cue == null)
            return;

        switch (slot.State)
        {
            case SlotState.Requesting:
                // the reply on its way was written with the cue, and is ignored when it lands
                slot.Serial++;
                slot.State = SlotState.Idle;
                slot.Cue = null;
                break;

            case SlotState.Ready:
            case SlotState.Placed:
                // a dialogue box is open right now, so the line comes out once it has closed
                slot.StandDown = true;
                this.standDownsPending = true;
                break;
        }
    }

    private void TakeBackStoodDown()
    {
        bool waiting = false;
        foreach (Slot slot in this.slots.Values)
        {
            if (!slot.StandDown)
                continue;

            NPC? npc = Game1.getCharacterFromName(slot.Name);
            if (npc == null || slot.State is SlotState.Idle or SlotState.Requesting)
                slot.StandDown = false;
            else if (!this.Withdraw(slot, npc))
                waiting = true;
        }
        this.standDownsPending = waiting;
    }

    private void Disable(string reason)
    {
        if (this.disabled)
            return;

        this.disabled = true;
        this.disabledReason = reason;
        this.monitor.Log($"{reason} Villagers will use the game's own lines until then.", LogLevel.Warn);
    }

    private void Pause(TimeSpan duration, string why)
    {
        this.pausedUntilUtc = DateTime.UtcNow + duration;
        this.monitor.Log($"Pausing new lines for {(int)duration.TotalSeconds} seconds because {why}. Villagers use the game's own lines meanwhile.", LogLevel.Debug);
    }

    /// <summary>Keep prepared lines in place: put waiting lines into dialogue, and notice when the game has cleared one out.</summary>
    private void Maintain()
    {
        if (!CanTouchDialogue())
            return;

        foreach (Slot slot in this.slots.Values)
        {
            if (slot.State != SlotState.Ready && slot.State != SlotState.Placed)
                continue;

            NPC? npc = Game1.getCharacterFromName(slot.Name);
            if (npc == null)
                continue;

            if (slot.State == SlotState.Placed && (slot.Placed == null || !npc.CurrentDialogue.Contains(slot.Placed)))
            {
                // the game rebuilt this villager's dialogue (a conversation topic, an event);
                // the line hasn't been heard, so it goes back to waiting
                slot.Placed = null;
                slot.Replaced = null;
                slot.State = SlotState.Ready;
            }

            if (slot.State == SlotState.Ready)
                this.TryPlace(slot, npc);
        }
    }

    /// <summary>Whether it is safe to rearrange a villager's dialogue right now.</summary>
    private static bool CanTouchDialogue()
    {
        return Game1.activeClickableMenu == null && !Game1.dialogueUp && !Game1.eventUp;
    }

    /// <summary>Put a waiting line into the villager's dialogue, if this is a moment when that can be done cleanly.</summary>
    private bool TryPlace(Slot slot, NPC npc)
    {
        if (slot.State != SlotState.Ready || slot.Line == null || !CanTouchDialogue() || npc.TemporaryDialogue != null)
            return false;

        try
        {
            if (npc.Name == Game1.player.spouse && Game1.player.isMarriedOrRoommates())
            {
                // A spouse's morning line carries the day's chores and gifts, and the kiss is only
                // offered while they have nothing left to say. Let both happen first.
                if (npc.shouldSayMarriageDialogue.Value && npc.currentMarriageDialogue.Count > 0)
                    return false;
                if (Game1.player.getFriendshipHeartLevelForNPC(npc.Name) > 9 && !npc.hasBeenKissedToday.Value && Game1.timeOfDay < 2200)
                    return false;
            }

            Stack<Dialogue> stack = npc.CurrentDialogue;
            List<Dialogue> order = stack.ToList(); // first is what the villager would say next

            var ours = new Dialogue(npc, null, slot.GameText);
            Dialogue? replaced = null;

            int index = order.FindIndex(line => this.IsEverydayLine(npc, line));
            if (index >= 0)
            {
                if (this.config.KeepGameLines)
                {
                    order.Insert(index + 1, ours);
                }
                else
                {
                    replaced = order[index];
                    order[index] = ours;
                }
            }
            else if (order.All(IsPassingRemark))
            {
                // nothing of the game's is waiting, so this becomes the next thing they say
                order.Add(ours);
            }
            else
            {
                // something the game wants said first (a question, a quest, a gift hint); wait for it
                return false;
            }

            stack.Clear();
            for (int i = order.Count - 1; i >= 0; i--)
                stack.Push(order[i]);

            slot.Placed = ours;
            slot.Replaced = replaced;
            slot.State = SlotState.Placed;
            return true;
        }
        catch (Exception ex)
        {
            this.monitor.Log($"Couldn't place a line for {npc.Name}, so they keep the game's line: {ex.Message}", LogLevel.Trace);
            this.GiveUp(slot);
            return false;
        }
    }

    /// <summary>Take a prepared line back out, restoring the game's line if one was replaced.</summary>
    private bool Withdraw(Slot slot, NPC npc)
    {
        if (slot.State == SlotState.Placed && slot.Placed != null)
        {
            if (!CanTouchDialogue())
                return false;

            try
            {
                Stack<Dialogue> stack = npc.CurrentDialogue;
                List<Dialogue> order = stack.ToList();
                int index = order.IndexOf(slot.Placed);
                if (index >= 0)
                {
                    if (slot.Replaced != null)
                        order[index] = slot.Replaced;
                    else
                        order.RemoveAt(index);

                    stack.Clear();
                    for (int i = order.Count - 1; i >= 0; i--)
                        stack.Push(order[i]);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        slot.State = SlotState.Idle;
        slot.Line = null;
        slot.GameText = "";
        slot.Placed = null;
        slot.Replaced = null;
        slot.FollowUp = null;
        this.DropCue(slot);
        return true;
    }

    /// <summary>
    /// A line written for one place or part of the day shouldn't be said in another. If the
    /// farmer meets the villager again somewhere else, or much later, drop the unheard line so a
    /// fresh one is written.
    /// </summary>
    private void DropIfStale(Slot slot, NPC npc)
    {
        if (slot.State != SlotState.Ready && slot.State != SlotState.Placed)
            return;

        string here = Game1.currentLocation?.NameOrUniqueName ?? "";
        bool moved = !string.Equals(slot.PreparedLocation, here, StringComparison.Ordinal);
        bool later = Utility.CalculateMinutesBetweenTimes(slot.PreparedTime, Game1.timeOfDay) >= StaleAfterMinutes;
        if (!moved && !later)
            return;

        if (slot.RequestsToday >= MaxRequestsPerVillagerPerDay)
            return; // nothing better can be written today, so the old line stands

        this.Withdraw(slot, npc);
    }

    /// <summary>One of our lines has just come up on screen: the villager has said it.</summary>
    private void OnLineShown(Slot slot)
    {
        if (slot.Line != null)
        {
            // kept with what it was about, so the villager stays off the subject for a while
            // and can come back to it on another day
            int today = Game1.Date.TotalDays;
            this.store.RememberLine(slot.Name, today, slot.Line.PlainText, slot.Line.Topic, isFollowUp: slot.FollowUp != null);
            if (slot.FollowUp != null)
                this.store.MarkFollowedUp(slot.Name, slot.FollowUp, today);

            string about = slot.Line.Topic.Length > 0 ? $" (about: {slot.Line.Topic}{(slot.FollowUp != null ? ", picking up an earlier thread" : "")})" : "";
            this.monitor.Log($"{slot.Name} said: {slot.Line.PlainText}{about}", LogLevel.Trace);

            // a line written with something from the season's plan in view counts toward the
            // day's few, whether or not the villager brought it up
            if (slot.Cue != null && this.Story != null)
            {
                foreach (string name in this.Story.Heard(slot.Cue, slot.Line.PlainText, slot.Line.Topic))
                    this.StandDown(name);
            }
        }

        slot.LinesToday++;
        this.linesShownToday++;

        // the game takes the line out of the villager's dialogue itself when the box closes
        slot.State = SlotState.Idle;
        slot.Line = null;
        slot.GameText = "";
        slot.Placed = null;
        slot.Replaced = null;
        slot.FollowUp = null;
        slot.Cue = null;
        slot.StandDown = false;

        // while the farmer reads, start on what the villager says if spoken to again
        this.Consider();
    }

    /// <summary>
    /// Whether a line in a villager's dialogue is one of the game's ordinary lines for the day,
    /// the kind that only shows words. Anything that asks a question, hands over an item, moves a
    /// quest along or reveals a gift taste is left exactly as it is.
    /// </summary>
    private bool IsEverydayLine(NPC npc, Dialogue line)
    {
        if (line.removeOnNextMove || line.temporaryDialogueKey != null || line.currentDialogueIndex != 0)
            return false;
        if (line.onFinish != null || line.answerQuestionBehavior != null)
            return false;

        string? key = line.TranslationKey?.Replace('/', '\\');
        const string dialogueFolder = @"Characters\Dialogue\";
        if (key == null || !key.StartsWith(dialogueFolder, StringComparison.OrdinalIgnoreCase))
            return false;

        int colon = key.LastIndexOf(':');
        if (colon < 0 || colon == key.Length - 1)
            return false;
        string asset = key[..colon];
        string entry = key[(colon + 1)..];

        if (asset.Contains("MarriageDialogue", StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (DialogueLine part in line.dialogues)
        {
            if (part.SideEffects != null || (part.Text != null && part.Text.Contains('[')))
                return false;
        }

        var answers = line.getNPCResponseOptions();
        if (answers != null && answers.Count > 0)
            return false;

        string? raw = null;
        try
        {
            if (asset.EndsWith(@"\rainy", StringComparison.OrdinalIgnoreCase))
            {
                Game1.content.Load<Dictionary<string, string>>(asset).TryGetValue(entry, out raw);
            }
            else if (CanonLines.IsEverydayKey(entry))
            {
                Dictionary<string, string>? sheet = npc.Dialogue;
                sheet?.TryGetValue(entry, out raw);
            }
        }
        catch (Exception)
        {
            raw = null;
        }

        if (raw == null)
            return false; // if we can't see what the line does, leave it alone

        foreach (string mark in CommandMarks)
        {
            if (raw.Contains(mark, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    /// <summary>A remark the game attaches to a place, which it clears away itself when the villager moves on.</summary>
    private static bool IsPassingRemark(Dialogue line)
    {
        return line.removeOnNextMove || line.temporaryDialogueKey != null;
    }
}
