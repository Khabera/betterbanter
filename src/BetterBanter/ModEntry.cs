using System.Collections.Concurrent;
using System.Text.Json;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Story;
using BetterBanter.Framework;

namespace BetterBanter;

/// <summary>
/// The mod's entry point. It owns the pieces and connects them to the game's events:
///
///   the event watcher turns what happens in the game into villagers' memories;
///   the dialogue director prepares new lines for nearby villagers and hands them to the game;
///   the nightly summarizer folds each day into what a villager thinks of the farmer;
///   the story director plans a few quiet things going on in town each season;
///   the memory store keeps it all in step with the save file.
///
/// The game only saves overnight, so memories are only written when the game saves. Quitting
/// without sleeping loses the day in both places.
/// </summary>
public sealed class ModEntry : Mod
{
    /// <summary>How many errors in the per-tick work are tolerated before the mod stands down for the session.</summary>
    private const int MaxTickErrors = 5;

    private ModConfig config = new();
    private CardLibrary cards = new();
    private readonly MemoryStore store = new();
    private readonly UsageTracker usage = new();
    private readonly GameStateReader reader = new();
    private readonly ConcurrentQueue<Action> mainThreadWork = new();

    private ClaudeClient client = null!;
    private EventWatcher watcher = null!;
    private DialogueDirector director = null!;
    private NightlySummarizer summarizer = null!;
    private StoryDirector story = null!;

    /// <summary>Whether a save is loaded that the mod is working with.</summary>
    private bool active;

    /// <summary>
    /// Whether TownTalk, this mod under its former name, is also installed and loaded. Two
    /// copies would each ask Claude for the same villagers' lines, so this one stands by.
    /// </summary>
    private bool formerModLoaded;

    /// <summary>Where the loaded save's memory files live.</summary>
    private string memoryFolder = "";

    /// <summary>The day that is ending or has most recently ended, as days since the save began.</summary>
    private int endingDay = -1;

    /// <summary>The last day the game has written to the save file.</summary>
    private int lastSavedDay = -1;

    private int tickErrors;

    /// <inheritdoc />
    public override void Entry(IModHelper helper)
    {
        // Settings and memories live in the mod's folder, and a build under the new name starts
        // in an empty one. Bring them across before anything reads them.
        this.formerModLoaded = helper.ModRegistry.IsLoaded(FormerInstall.FormerUniqueId);
        this.CarryOverFromFormerInstall(helper.DirectoryPath);

        this.config = helper.ReadConfig<ModConfig>();

        string cardFolder = Path.Combine(helper.DirectoryPath, "assets", "cards");
        this.cards = CardLibrary.LoadFolder(cardFolder, message => this.Monitor.Log(message, LogLevel.Warn));

        this.client = new ClaudeClient(new ClaudeOptions
        {
            ApiKey = this.config.ApiKey,
            Model = this.config.Model,
            SummaryModel = this.config.SummaryModel,
            GiftModel = this.config.GiftModel,
            DirectorModel = this.config.DirectorModel,
            Effort = this.config.Effort,
            UseRefusalFallback = this.config.UseRefusalFallback,
            LongCache = this.config.LongPromptCache,
            TimeoutSeconds = Math.Clamp(this.config.RequestTimeoutSeconds, 5, 120)
        });

        var filter = new OutputFilter(this.LoadLoreRules(Path.Combine(helper.DirectoryPath, "assets", "lore.json")));

        this.director = new DialogueDirector(this.config, this.Monitor, this.client, this.usage, this.store, this.cards, this.reader, filter, this.mainThreadWork.Enqueue);
        this.watcher = new EventWatcher(this.store, this.Monitor, this.director.IsTracked);
        this.summarizer = new NightlySummarizer(this.config, this.Monitor, this.client, this.usage, this.store, this.cards, this.reader, this.mainThreadWork.Enqueue, this.SaveVillagerAfterSummary);

        ReservedArcs reserved = ReservedArcs.LoadFile(Path.Combine(helper.DirectoryPath, "assets", "story", "reserved.json"), message => this.Monitor.Log(message, LogLevel.Warn));
        this.story = new StoryDirector(this.config, this.Monitor, this.client, this.usage, this.store, this.cards, this.reader, filter, reserved, this.mainThreadWork.Enqueue, this.SaveStoryAfterChange);
        this.director.Story = this.story;

        helper.Events.GameLoop.GameLaunched += this.OnGameLaunched;
        helper.Events.GameLoop.SaveLoaded += this.OnSaveLoaded;
        helper.Events.GameLoop.DayStarted += this.OnDayStarted;
        helper.Events.GameLoop.DayEnding += this.OnDayEnding;
        helper.Events.GameLoop.Saved += this.OnSaved;
        helper.Events.GameLoop.ReturnedToTitle += this.OnReturnedToTitle;
        helper.Events.GameLoop.UpdateTicked += this.OnUpdateTicked;
        helper.Events.GameLoop.TimeChanged += this.OnTimeChanged;
        helper.Events.Player.Warped += this.OnWarped;

        helper.ConsoleCommands.Add("betterbanter_status", "Shows what BetterBanter is doing, how many requests it has made, and roughly what they cost.", this.OnStatusCommand);
        helper.ConsoleCommands.Add("betterbanter_prompt", "Prints the full prompt BetterBanter would send for a villager right now, without sending it.\n\nUsage: betterbanter_prompt <villager>", this.OnPromptCommand);
        helper.ConsoleCommands.Add("betterbanter_test", "Asks Claude for a line from a villager and prints the reply here, without showing it in the game. Costs one request.\n\nUsage: betterbanter_test <villager>", this.OnTestCommand);
        helper.ConsoleCommands.Add("betterbanter_gift", "Asks Claude how a villager reacts to being handed the item you're holding and prints the reply here. The item isn't given and the reaction isn't kept. Costs one request. Add \"prompt\" to print the prompt instead of sending it.\n\nUsage: betterbanter_gift <villager> [prompt]", this.OnGiftCommand);
        helper.ConsoleCommands.Add("betterbanter_story", "Shows this season's plan: what is quietly going on in town and who has it on their mind. Reading it gives away what villagers may bring up. Add \"prompt\" to print the request a plan is made from without sending it, or \"replan\" to throw the plan away and ask for a new one, which costs one request.\n\nUsage: betterbanter_story [prompt|replan]", this.OnStoryCommand);
        helper.ConsoleCommands.Add("betterbanter_forget", "Wipes what a villager remembers about the farmer. Takes effect in the save the next time the game saves.\n\nUsage: betterbanter_forget <villager>", this.OnForgetCommand);
    }

    private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
    {
        this.Monitor.Log($"Loaded personality cards for {this.cards.Count} villagers.", LogLevel.Info);

        if (this.formerModLoaded)
            this.Monitor.Log(FormerModWarning, LogLevel.Warn);
        else if (!this.config.Enabled)
            this.Monitor.Log("BetterBanter is turned off in config.json.", LogLevel.Info);
        else if (!this.client.IsConfigured)
            this.Monitor.Log("No Claude API key is set, so villagers will keep the game's own lines. Put your key in this mod's config.json (ApiKey) or in the ANTHROPIC_API_KEY environment variable, then restart the game.", LogLevel.Warn);
    }

    /// <summary>What the player is told while both this mod and its former self are installed.</summary>
    private const string FormerModWarning =
        "TownTalk, which is this mod under its old name, is still installed. BetterBanter is standing by so villagers aren't asked for the same lines twice. "
        + "Your settings and the villagers' memories have been copied into BetterBanter's folder. Close the game, delete the TownTalk folder from Mods, and start again.";

    /// <summary>
    /// Copy the player's settings and villagers' memories from the folder the mod used when it
    /// was called TownTalk. Nothing there is changed, and a failure only means starting fresh.
    /// </summary>
    private void CarryOverFromFormerInstall(string modFolder)
    {
        try
        {
            string? former = FormerInstall.FindBeside(modFolder);
            if (former == null)
                return;

            // while the old copy is still running it is the one writing memories, so its files win
            CarryOverResult result = FormerInstall.CarryOver(former, modFolder, refresh: this.formerModLoaded);
            if (result.Any)
            {
                var copied = new List<string>();
                if (result.Settings)
                    copied.Add("your settings");
                if (result.MemoryFiles > 0)
                    copied.Add($"{result.MemoryFiles} file(s) of villagers' memories");
                this.Monitor.Log($"This mod used to be called TownTalk. Copied {string.Join(" and ", copied)} from '{former}'. Nothing in that folder was changed.", LogLevel.Info);
            }
            foreach (string problem in result.Problems)
                this.Monitor.Log($"While bringing things over from TownTalk, {problem}", LogLevel.Warn);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Couldn't bring settings and memories over from TownTalk: {ex.Message}", LogLevel.Warn);
        }
    }

    private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
    {
        this.active = false;
        this.tickErrors = 0;

        if (this.formerModLoaded)
        {
            this.Monitor.Log(FormerModWarning, LogLevel.Warn);
            return;
        }

        if (!Context.IsMainPlayer)
        {
            this.Monitor.Log("BetterBanter only runs for the player hosting the farm, so it is standing by in this session.", LogLevel.Info);
            return;
        }

        string? saveName = Constants.SaveFolderName;
        if (string.IsNullOrWhiteSpace(saveName))
        {
            this.Monitor.Log("Couldn't tell which save is loaded, so BetterBanter is standing by in this session.", LogLevel.Warn);
            return;
        }

        int today = Game1.Date.TotalDays;
        this.memoryFolder = Path.Combine(this.Helper.DirectoryPath, "memories", saveName);
        this.store.Load(this.memoryFolder, today, message => this.Monitor.Log(message, LogLevel.Warn));
        this.lastSavedDay = today - 1;
        this.endingDay = -1;

        this.reader.Reset();
        this.director.Reset();
        this.summarizer.Reset();
        this.story.OnSaveLoaded(this.memoryFolder, today);
        this.watcher.OnSaveLoaded();
        this.active = true;
    }

    private void OnDayStarted(object? sender, DayStartedEventArgs e)
    {
        if (!this.active)
            return;

        this.Guard(() =>
        {
            this.director.OnDayStarted();
            this.watcher.OnDayStarted();
            this.story.OnDayStarted();
            this.director.Consider();
        });
    }

    private void OnDayEnding(object? sender, DayEndingEventArgs e)
    {
        if (!this.active)
            return;

        // The game moves the calendar on before it writes the save, so note which day is ending
        // now; that is the day the memory files will be written through.
        this.endingDay = Game1.Date.TotalDays;
        this.Guard(() =>
        {
            this.director.OnDayEnding();
            this.story.OnDayEnding(this.endingDay);
            this.summarizer.Start(this.endingDay);
        });
        this.Monitor.Log(this.usage.Describe(), LogLevel.Trace);
    }

    private void OnSaved(object? sender, SavedEventArgs e)
    {
        if (!this.active || this.endingDay < 0)
            return;

        try
        {
            this.store.Save(this.memoryFolder, this.endingDay);
            this.lastSavedDay = this.endingDay;
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Couldn't write villagers' memories to '{this.memoryFolder}': {ex.Message}", LogLevel.Error);
        }

        try
        {
            this.story.Save(this.memoryFolder, this.endingDay);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Couldn't write the season's plan to '{this.memoryFolder}': {ex.Message}", LogLevel.Warn);
        }
    }

    private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
    {
        this.active = false;
        this.endingDay = -1;
        this.lastSavedDay = -1;
        this.memoryFolder = "";

        this.director.Reset();
        this.summarizer.Reset();
        this.story.Reset();
        this.watcher.Reset();
        this.reader.Reset();
        this.store.Clear();
    }

    private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
    {
        // replies from the API come back on other threads and are handled here, on the game's own
        while (this.mainThreadWork.TryDequeue(out Action? work))
            this.Guard(work);

        if (!this.active || !Context.IsWorldReady)
            return;

        this.Guard(() =>
        {
            this.watcher.Tick(e.Ticks);
            this.director.Tick(e.Ticks);
        });
    }

    private void OnTimeChanged(object? sender, TimeChangedEventArgs e)
    {
        if (this.active)
            this.Guard(this.director.Consider);
    }

    private void OnWarped(object? sender, WarpedEventArgs e)
    {
        if (this.active && e.IsLocalPlayer)
            this.Guard(this.director.Consider);
    }

    /// <summary>
    /// A villager's impression can arrive after the night's save has been written. It only
    /// describes days the save already holds, so it is safe to write straight away.
    /// </summary>
    private void SaveVillagerAfterSummary(string name)
    {
        if (!this.active || this.lastSavedDay < this.endingDay || this.memoryFolder.Length == 0)
            return; // tonight's save hasn't been written yet, and will carry it

        try
        {
            this.store.SaveVillager(this.memoryFolder, name, this.lastSavedDay);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Couldn't write {name}'s memory file: {ex.Message}", LogLevel.Warn);
        }
    }

    /// <summary>
    /// The season's plan can arrive or change when the game isn't saving: a new plan in the
    /// morning, or a nightly look that comes back after the night's save. It is written straight
    /// away if the save on disk already holds the day it belongs to. What the farmer heard
    /// after that day is left out, and the plan is wound back to the save's morning on loading.
    /// </summary>
    /// <param name="day">The day the save must already hold for the file to be written now.</param>
    private void SaveStoryAfterChange(int day)
    {
        if (!this.active || this.memoryFolder.Length == 0 || this.lastSavedDay < day)
            return; // the night's save hasn't been written yet, and will carry it

        try
        {
            this.story.Save(this.memoryFolder, this.lastSavedDay);
        }
        catch (Exception ex)
        {
            this.Monitor.Log($"Couldn't write the season's plan: {ex.Message}", LogLevel.Warn);
        }
    }

    /// <summary>
    /// Run a piece of the mod's work so that a fault in it can never take the game down with
    /// it. After a few faults the mod stands down and villagers use the game's own lines.
    /// </summary>
    private void Guard(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            this.tickErrors++;
            this.Monitor.Log($"BetterBanter hit a problem and skipped a step: {ex}", this.tickErrors == 1 ? LogLevel.Error : LogLevel.Trace);
            if (this.tickErrors >= MaxTickErrors && this.active)
            {
                this.active = false;
                this.Monitor.Log("BetterBanter has run into repeated problems and is standing down until the game is restarted. Villagers will use the game's own lines. Please share the SMAPI log so this can be fixed.", LogLevel.Error);
            }
        }
    }

    /// <summary>Read the optional word lists that override the built-in guardrails.</summary>
    private LoreRules? LoadLoreRules(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };
            return JsonSerializer.Deserialize<LoreRules>(File.ReadAllText(path), options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            this.Monitor.Log($"Couldn't read assets/lore.json, so the built-in guardrail word lists are in use: {ex.Message}", LogLevel.Warn);
            return null;
        }
    }

    private void OnStatusCommand(string command, string[] args)
    {
        if (this.formerModLoaded)
            this.Monitor.Log(FormerModWarning, LogLevel.Warn);
        this.Monitor.Log($"{this.cards.Count} personality cards loaded. Dialogue model: {this.config.Model}. Summary model: {this.config.SummaryModel}. Gift model: {(string.IsNullOrWhiteSpace(this.config.GiftModel) ? this.config.Model : this.config.GiftModel.Trim())}.", LogLevel.Info);
        this.Monitor.Log(this.director.Describe(), LogLevel.Info);
        if (this.active)
            this.Monitor.Log(this.story.DescribeBriefly(), LogLevel.Info);
        this.Monitor.Log(this.usage.Describe(), LogLevel.Info);
        if (this.active)
            this.Monitor.Log($"Memories for this save are kept in: {this.memoryFolder}", LogLevel.Info);
    }

    private void OnPromptCommand(string command, string[] args)
    {
        NPC? npc = this.FindVillager(args);
        if (npc != null)
            this.Monitor.Log("\n" + this.director.PreviewPrompt(npc), LogLevel.Info);
    }

    private void OnTestCommand(string command, string[] args)
    {
        NPC? npc = this.FindVillager(args);
        if (npc != null)
            this.director.RunTest(npc);
    }

    private void OnGiftCommand(string command, string[] args)
    {
        bool promptOnly = args.Length > 1 && args[^1].Equals("prompt", StringComparison.OrdinalIgnoreCase);
        NPC? npc = this.FindVillager(promptOnly ? args[..^1] : args);
        if (npc == null)
            return;

        if (promptOnly)
            this.Monitor.Log("\n" + this.director.PreviewGiftPrompt(npc), LogLevel.Info);
        else
            this.director.RunGiftTest(npc);
    }

    private void OnStoryCommand(string command, string[] args)
    {
        if (!this.active || !Context.IsWorldReady)
        {
            this.Monitor.Log(this.formerModLoaded ? FormerModWarning : "Load a save first.", this.formerModLoaded ? LogLevel.Warn : LogLevel.Info);
            return;
        }

        string what = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "";
        switch (what)
        {
            case "prompt":
                this.Monitor.Log("\n" + this.story.PreviewPlanPrompt(), LogLevel.Info);
                break;

            case "replan":
                this.story.Replan();
                break;

            default:
                this.Monitor.Log("\n" + this.story.Describe(), LogLevel.Info);
                break;
        }
    }

    private void OnForgetCommand(string command, string[] args)
    {
        NPC? npc = this.FindVillager(args);
        if (npc == null)
            return;

        this.store.Forget(npc.Name);
        this.Monitor.Log($"{npc.displayName} no longer remembers anything about the farmer. Their memory file is rewritten the next time the game saves.", LogLevel.Info);
    }

    /// <summary>Find the villager named in a console command, explaining in the console if that isn't possible.</summary>
    private NPC? FindVillager(string[] args)
    {
        if (!this.active || !Context.IsWorldReady)
        {
            this.Monitor.Log(this.formerModLoaded ? FormerModWarning : "Load a save first.", this.formerModLoaded ? LogLevel.Warn : LogLevel.Info);
            return null;
        }
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            this.Monitor.Log("Name a villager, for example: Abigail", LogLevel.Info);
            return null;
        }

        string wanted = string.Join(" ", args).Trim();
        NPC? npc = Game1.getCharacterFromName(wanted);
        if (npc == null)
        {
            string? match = this.cards.Names.FirstOrDefault(name => name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                npc = Game1.getCharacterFromName(match);
        }

        if (npc == null)
            this.Monitor.Log($"There is no villager called '{wanted}' in this save right now.", LogLevel.Info);
        return npc;
    }
}
