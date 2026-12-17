using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Prompting;
using BetterBanter.Core.World;
using SObject = StardewValley.Object;

namespace BetterBanter.Framework;

/// <summary>
/// The part of the director that has villagers react in new words when handed a gift.
///
/// When the game accepts a gift it looks in the villager's own dialogue for a line written for
/// that item, under a key such as "AcceptGift_(O)66", before it falls back to the villager's
/// stock reaction. So a reaction is prepared while the farmer stands nearby holding something,
/// and put under that key. The game then shows it itself, at the moment of the gift, with the
/// friendship change and everything else exactly as it always is. A line the game or another
/// mod wrote for the item is never replaced.
///
/// Three things keep this cheap. A reaction is only prepared when the game would take the gift,
/// which rules out anyone who has had today's gift or the week's two. Each reaction is kept in
/// the villager's memory and said again for the rest of the season. And the request goes to a
/// small model of its own.
/// </summary>
internal sealed partial class DialogueDirector
{
    /// <summary>A reaction that is sitting in a villager's dialogue, waiting for the gift.</summary>
    private sealed class PlacedGift
    {
        public string Key = "";
        public string ItemId = "";
        public string ItemName = "";
        public string Relationship = "";
        public string GameText = "";
        public string PlainText = "";
    }

    /// <summary>A request for a reaction that is with the API.</summary>
    private sealed class GiftJob
    {
        public string Id = "";
        public string Villager = "";
        public string Key = "";
        public GiftInfo Gift = new();
        public bool Birthday;
        public string Relationship = "";
        public string Season = "";
        public int Year;
        public int Day;
        public int Generation;
        public bool IsRetry;
        public string Model = "";
        public FilterContext FilterContext = new();
    }

    /// <summary>How close the farmer must be, in tiles, for a reaction to be prepared.</summary>
    private const int GiftTiles = 10;

    /// <summary>How many of the nearest villagers have a reaction prepared.</summary>
    private const int MaxGiftVillagers = 2;

    /// <summary>How many requests for reactions may be with the API at once.</summary>
    private const int MaxConcurrentGiftRequests = 2;

    /// <summary>
    /// How long the farmer must have held an item before it counts, in ticks (60 a second).
    /// Scrolling across the toolbar passes over items that were never going to be given.
    /// </summary>
    private const uint HeldTicks = 30;

    private readonly Dictionary<string, Dictionary<string, PlacedGift>> placedGifts = new(StringComparer.Ordinal);
    private readonly HashSet<string> giftRequests = new(StringComparer.Ordinal);
    private readonly HashSet<string> giftsGivenUp = new(StringComparer.Ordinal);
    private string heldGiftId = "";
    private string heldGiftName = "";
    private uint heldSince;
    private int giftsInFlight;
    private int giftRequestsToday;
    private int giftReactionsHeardToday;
    private int giftFailures;
    private bool giftsDisabled;
    private string giftsDisabledReason = "";
    private bool warnedGiftBudget;
    private DateTime giftsPausedUntilUtc = DateTime.MinValue;
    private Dialogue? lastGiftDialogue;

    /// <summary>Build the prompt for a villager's reaction to what the farmer is holding, for inspection.</summary>
    public string PreviewGiftPrompt(NPC npc)
    {
        if (!this.TryGetCard(npc, out CharacterCard card))
            return $"There is no personality card for '{npc.Name}'.";
        if (Game1.player.ActiveObject is not SObject held)
            return "Hold the item you'd give, then run the command again.";

        LlmRequest request = PromptBuilder.BuildGiftReaction(this.BuildContext(npc, card, this.GetSlot(npc.Name), ""), this.reader.DescribeGift(npc, held));
        return string.Join("\n\n----------\n\n", request.System.Select(block => block.Text.TrimEnd()).Append(request.User));
    }

    /// <summary>
    /// Ask for a villager's reaction to what the farmer is holding and write it to the log. The
    /// item isn't given, and the reaction isn't kept.
    /// </summary>
    public void RunGiftTest(NPC npc)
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
        if (Game1.player.ActiveObject is not SObject held)
        {
            this.monitor.Log("Hold the item you'd give, then run the command again.", LogLevel.Info);
            return;
        }

        GiftInfo gift = this.reader.DescribeGift(npc, held);
        DialogueContext context = this.BuildContext(npc, card, this.GetSlot(npc.Name), "");
        LlmRequest request = PromptBuilder.BuildGiftReaction(context, gift);
        FilterContext filterContext = this.BuildFilterContext(npc, card, context.State);
        string name = npc.Name;
        string model = this.GiftModel();
        this.monitor.Log($"Asking {model} how {name} reacts to {gift.Name} ({gift.Taste})...", LogLevel.Info);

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
                this.monitor.Log($"Tokens: {response.Usage.Describe()}", LogLevel.Info);
                this.monitor.Log(result.Accepted && result.Line != null
                    ? $"The filter accepted it. In the game {name} would say: {DialogueFormatter.ToGameString(result.Line, this.reader.PortraitCount(npc))}"
                    : $"The filter set it aside: {result.Reason}", LogLevel.Info);
            });
        });
    }

    /// <summary>The model that writes reactions to gifts.</summary>
    private string GiftModel()
    {
        return string.IsNullOrWhiteSpace(this.config.GiftModel) ? this.config.Model : this.config.GiftModel.Trim();
    }

    /// <summary>One line on gift reactions, for the status command.</summary>
    private string DescribeGifts()
    {
        if (!this.config.GiftReactions)
            return "Gift reactions are turned off in config.json.";
        if (this.giftsDisabled)
            return $"Gift reactions are stopped for this session: {this.giftsDisabledReason}";

        return $"Gift reactions today: {this.giftReactionsHeardToday} heard, {this.giftRequestsToday} of {this.config.MaxGiftReactionsPerDay} requests used ({this.GiftModel()}).";
    }

    /// <summary>Forget everything in progress. The reactions already written stay in the villagers' memory.</summary>
    private void ResetGifts()
    {
        this.RemovePlacedGifts();
        this.giftRequests.Clear();
        this.giftsGivenUp.Clear();
        this.heldGiftId = "";
        this.heldGiftName = "";
        this.giftRequestsToday = 0;
        this.giftReactionsHeardToday = 0;
        this.giftFailures = 0;
        this.warnedGiftBudget = false;
        this.giftsPausedUntilUtc = DateTime.MinValue;
        this.lastGiftDialogue = null;
    }

    /// <summary>
    /// Take our reactions back out of the villagers' dialogue. The game rebuilds that dialogue
    /// each morning anyway; this makes sure a line written for one day or season can't outlive it.
    /// </summary>
    private void RemovePlacedGifts()
    {
        if (Context.IsWorldReady)
        {
            foreach (KeyValuePair<string, Dictionary<string, PlacedGift>> villager in this.placedGifts)
            {
                try
                {
                    Dictionary<string, string>? sheet = Game1.getCharacterFromName(villager.Key)?.Dialogue;
                    if (sheet == null)
                        continue;

                    foreach (PlacedGift placed in villager.Value.Values)
                        RemoveFromSheet(sheet, placed);
                }
                catch (Exception)
                {
                    // the villager is gone or their dialogue can't be read; there is nothing to tidy
                }
            }
        }

        this.placedGifts.Clear();
    }

    /// <summary>Notice the moment one of our reactions comes up on screen: the gift has been given.</summary>
    private void NoticeGiftReaction()
    {
        if (this.placedGifts.Count == 0)
            return;
        if (Game1.activeClickableMenu is not DialogueBox box || box.characterDialogue is not Dialogue shown || ReferenceEquals(shown, this.lastGiftDialogue))
            return;

        string? speaker = shown.speaker?.Name;
        string? shownKey = shown.TranslationKey;
        if (speaker == null || shownKey == null || !this.placedGifts.TryGetValue(speaker, out Dictionary<string, PlacedGift>? placedForSpeaker))
            return;

        foreach (PlacedGift placed in placedForSpeaker.Values)
        {
            if (!shownKey.EndsWith(":" + placed.Key, StringComparison.Ordinal))
                continue;

            this.lastGiftDialogue = shown;
            this.giftReactionsHeardToday++;
            this.monitor.Log($"{speaker}, handed {placed.ItemName}, said: {placed.PlainText}", LogLevel.Trace);

            // The same reaction is said each time the item is given, so it is only noted once
            // among the things the villager has said lately.
            VillagerMemory memory = this.store.Get(speaker);
            if (!memory.RecentLines.Any(line => string.Equals(line.Text, placed.PlainText, StringComparison.Ordinal)))
                this.store.RememberLine(speaker, Game1.Date.TotalDays, placed.PlainText);
            return;
        }
    }

    /// <summary>
    /// Look at what the farmer is holding and who is close by, and make sure a reaction is in
    /// place for each villager the item could be given to.
    /// </summary>
    private void ConsiderGifts(uint ticks)
    {
        if (!this.config.GiftReactions || this.giftsDisabled || !this.IsRunning() || !CanTouchDialogue())
            return;

        SObject? held = Game1.player.ActiveObject;
        string id = held?.QualifiedItemId ?? "";
        string itemName = held?.DisplayName ?? "";
        if (id != this.heldGiftId || itemName != this.heldGiftName)
        {
            this.heldGiftId = id;
            this.heldGiftName = itemName;
            this.heldSince = ticks;
            this.RemoveReactionsForOtherItems(id, itemName);
            return;
        }
        if (held == null || ticks - this.heldSince < HeldTicks)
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
            if (distance <= GiftTiles)
                nearby.Add(new KeyValuePair<NPC, float>(npc, distance));
        }

        foreach (KeyValuePair<NPC, float> pair in nearby.OrderBy(p => p.Value).Take(MaxGiftVillagers))
        {
            try
            {
                this.PrepareGift(pair.Key, held);
            }
            catch (Exception ex)
            {
                // whatever went wrong, the villager still has the game's own reaction
                this.monitor.Log($"Couldn't prepare {pair.Key.Name}'s reaction to {itemName}: {ex.Message}", LogLevel.Trace);
                this.giftsGivenUp.Add(GiftJobId(pair.Key.Name, GameStateReader.GiftKey(held, pair.Key.isBirthday()), itemName));
            }
        }
    }

    /// <summary>Make sure one villager has a reaction in place for the item the farmer is holding, if a gift is possible.</summary>
    private void PrepareGift(NPC npc, SObject held)
    {
        // the first limit: nothing is prepared unless the game would take this gift right now
        GiftInfo? gift = this.reader.ReadGift(npc, held);
        if (gift == null)
            return;

        Dictionary<string, string>? sheet = npc.Dialogue;
        if (sheet == null)
            return;

        bool birthday = npc.isBirthday();
        string key = GameStateReader.GiftKey(held, birthday);
        string relationship = this.reader.ReadVillager(npc, 0).Relationship;
        Dictionary<string, PlacedGift> placedForVillager = this.GetPlacedGifts(npc.Name);

        if (placedForVillager.TryGetValue(key, out PlacedGift? placed))
        {
            bool stillFits = placed.ItemName == gift.Name && placed.Relationship == relationship;
            bool stillOurs = !sheet.TryGetValue(key, out string? current) || current == placed.GameText;
            if (stillFits && stillOurs)
            {
                sheet[key] = placed.GameText; // back in place if the game rebuilt the dialogue
                return;
            }

            RemoveFromSheet(sheet, placed);
            placedForVillager.Remove(key);
        }

        // a line the game or another mod wrote for this item, or for this kind of item, stays
        if (GameStateReader.HasLineFor(sheet, GameStateReader.GiftKeyPrefix(birthday), held, gift.Taste))
            return;

        // the second limit: a reaction written earlier this season is said again
        string season = Game1.currentSeason ?? "spring";
        GiftReaction? known = this.store.FindGiftReaction(npc.Name, gift.ItemId, gift.Name, birthday, season, Game1.year, relationship);
        if (known != null)
        {
            this.PlaceGift(npc, sheet, key, known);
            return;
        }

        string id = GiftJobId(npc.Name, key, gift.Name);
        if (this.giftRequests.Contains(id) || this.giftsGivenUp.Contains(id))
            return;
        if (this.giftsInFlight >= MaxConcurrentGiftRequests || DateTime.UtcNow < this.giftsPausedUntilUtc)
            return;
        if (this.giftRequestsToday >= this.config.MaxGiftReactionsPerDay)
        {
            if (!this.warnedGiftBudget)
            {
                this.warnedGiftBudget = true;
                this.monitor.Log($"Today's limit of {this.config.MaxGiftReactionsPerDay} new gift reactions has been reached. Villagers will use reactions already written, or the game's own, until tomorrow. The limit is MaxGiftReactionsPerDay in config.json.", LogLevel.Info);
            }
            return;
        }

        this.StartGiftRequest(npc, new GiftJob
        {
            Id = id,
            Villager = npc.Name,
            Key = key,
            Gift = gift,
            Birthday = birthday,
            Relationship = relationship,
            Season = season,
            Year = Game1.year,
            Day = Game1.Date.TotalDays,
            Generation = this.generation,
            Model = this.GiftModel()
        }, retryReason: "");
    }

    private void StartGiftRequest(NPC npc, GiftJob job, string retryReason)
    {
        if (!this.TryGetCard(npc, out CharacterCard card))
            return;

        LlmRequest request;
        try
        {
            DialogueContext context = this.BuildContext(npc, card, this.GetSlot(npc.Name), retryReason);
            request = PromptBuilder.BuildGiftReaction(context, job.Gift);
            job.FilterContext = this.BuildFilterContext(npc, card, context.State);
        }
        catch (Exception ex)
        {
            this.monitor.Log($"Couldn't put together a prompt for {npc.Name}'s reaction to {job.Gift.Name}, so they keep the game's: {ex.Message}", LogLevel.Trace);
            this.giftsGivenUp.Add(job.Id);
            return;
        }

        job.IsRetry = retryReason.Length > 0;
        this.giftRequests.Add(job.Id);
        this.giftRequestsToday++;
        this.giftsInFlight++;

        if (this.config.LogPrompts)
            this.monitor.Log($"Gift prompt for {npc.Name}:\n{PromptBuilder.DescribeVillagerBlocks(request)}\n\n{request.User}", LogLevel.Debug);

        Task.Run(async () =>
        {
            LlmResponse response = await this.Send(request).ConfigureAwait(false);
            this.runOnMainThread(() => this.OnGiftResponse(job, response));
        });
    }

    private void OnGiftResponse(GiftJob job, LlmResponse response)
    {
        this.giftsInFlight = Math.Max(0, this.giftsInFlight - 1);
        this.giftRequests.Remove(job.Id);
        this.usage.Record(response, job.Model);

        if (response.Outcome is LlmOutcome.Ok or LlmOutcome.Truncated or LlmOutcome.Refused)
            this.giftFailures = 0;

        if (job.Generation != this.generation || !Context.IsWorldReady)
            return; // the day ended, or the save was closed, while the request was out

        if (this.config.LogPrompts && !string.IsNullOrWhiteSpace(response.Text))
            this.monitor.Log($"Gift reply for {job.Villager} ({response.Outcome}, {response.Model}):\n{response.Text.Trim()}", LogLevel.Debug);

        NPC? npc = Game1.getCharacterFromName(job.Villager);
        switch (response.Outcome)
        {
            case LlmOutcome.Ok:
            {
                FilterResult result = this.filter.Check(response.Text, job.FilterContext);
                if (!result.Accepted || result.Line == null)
                {
                    this.monitor.Log($"A draft of {job.Villager}'s reaction to {job.Gift.Name} was set aside: {result.Reason}", LogLevel.Trace);
                    this.RetryGiftOrGiveUp(job, npc, result.Reason);
                    break;
                }

                // kept even if the farmer has already handed the gift over or walked away: the
                // next time they bring it, the reaction is there without another request
                var reaction = new GiftReaction
                {
                    ItemId = job.Gift.ItemId,
                    ItemName = job.Gift.Name,
                    Birthday = job.Birthday,
                    Season = job.Season,
                    Year = job.Year,
                    Relationship = job.Relationship,
                    Mood = result.Line.Mood.ToString().ToLowerInvariant(),
                    Boxes = result.Line.Boxes.ToList()
                };
                this.store.RememberGiftReaction(job.Villager, reaction);

                if (npc != null && this.GiftStillFits(npc, job))
                {
                    Dictionary<string, string>? sheet = npc.Dialogue;
                    if (sheet != null && !sheet.ContainsKey(job.Key))
                        this.PlaceGift(npc, sheet, job.Key, reaction);
                }
                break;
            }

            case LlmOutcome.Truncated:
                this.RetryGiftOrGiveUp(job, npc, "it ran too long; keep it to one short dialogue box");
                break;

            case LlmOutcome.Refused:
                this.giftsGivenUp.Add(job.Id);
                break;

            case LlmOutcome.AuthError:
                this.Disable($"The Claude API did not accept the API key ({response.Error}). Check ApiKey in config.json, then restart the game.");
                break;

            case LlmOutcome.BadRequest:
                // most likely the gift model's name; everyday lines use another model and carry on
                this.giftsDisabled = true;
                this.giftsDisabledReason = $"the Claude API rejected a request ({response.Error}). Check GiftModel in config.json, then restart the game.";
                this.monitor.Log($"Gift reactions are stopped for this session: {this.giftsDisabledReason} Villagers will use the game's own reactions until then. Everything else carries on.", LogLevel.Warn);
                break;

            case LlmOutcome.RateLimited:
                this.giftsPausedUntilUtc = DateTime.UtcNow + (response.RetryAfter ?? TimeSpan.FromSeconds(60));
                break;

            default:
                this.giftFailures++;
                this.monitor.Log($"A request for {job.Villager}'s reaction to {job.Gift.Name} failed: {response.Error}", LogLevel.Trace);
                if (this.giftFailures >= 3)
                    this.giftsPausedUntilUtc = DateTime.UtcNow + TimeSpan.FromMinutes(Math.Min(10, 2 * Math.Pow(2, this.giftFailures - 3)));
                break;
        }
    }

    private void RetryGiftOrGiveUp(GiftJob job, NPC? npc, string reason)
    {
        bool mayRetry = !job.IsRetry
            && npc != null
            && this.config.GiftReactions
            && !this.giftsDisabled
            && this.IsRunning()
            && this.giftRequestsToday < this.config.MaxGiftReactionsPerDay
            && this.GiftStillFits(npc, job);

        if (mayRetry)
            this.StartGiftRequest(npc!, job, string.IsNullOrWhiteSpace(reason) ? "it did not read like something the villager would say" : reason);
        else
            this.giftsGivenUp.Add(job.Id);
    }

    /// <summary>Whether a reaction that was asked for a moment ago still describes the villager and the day.</summary>
    private bool GiftStillFits(NPC npc, GiftJob job)
    {
        if (job.Day != Game1.Date.TotalDays || npc.isBirthday() != job.Birthday)
            return false;
        if (this.reader.ReadVillager(npc, 0).Relationship != job.Relationship)
            return false;

        // the farmer has since picked up something that shares this item's id but not its name
        return this.heldGiftId != job.Gift.ItemId || this.heldGiftName == job.Gift.Name;
    }

    /// <summary>Put a reaction where the game will look for it when the gift is given.</summary>
    private void PlaceGift(NPC npc, Dictionary<string, string> sheet, string key, GiftReaction reaction)
    {
        var line = new FilteredLine
        {
            Boxes = reaction.Boxes.ToList(),
            Mood = Enum.TryParse(reaction.Mood, ignoreCase: true, out Mood mood) ? mood : Mood.Neutral
        };
        var placed = new PlacedGift
        {
            Key = key,
            ItemId = reaction.ItemId,
            ItemName = reaction.ItemName,
            Relationship = reaction.Relationship,
            GameText = DialogueFormatter.ToGameString(line, this.reader.PortraitCount(npc)),
            PlainText = line.PlainText
        };

        sheet[key] = placed.GameText;
        this.GetPlacedGifts(npc.Name)[key] = placed;
    }

    /// <summary>
    /// Some items share an id and differ only by name, such as wine made from different fruit,
    /// and the game keys its reactions by id. When the farmer switches to another item with the
    /// same id, the reaction written for the first must not be said for the second.
    /// </summary>
    private void RemoveReactionsForOtherItems(string heldId, string heldName)
    {
        if (heldId.Length == 0 || this.placedGifts.Count == 0)
            return;

        foreach (KeyValuePair<string, Dictionary<string, PlacedGift>> villager in this.placedGifts)
        {
            List<PlacedGift> stale = villager.Value.Values.Where(placed => placed.ItemId == heldId && placed.ItemName != heldName).ToList();
            if (stale.Count == 0)
                continue;

            Dictionary<string, string>? sheet = null;
            try
            {
                sheet = Game1.getCharacterFromName(villager.Key)?.Dialogue;
            }
            catch (Exception)
            {
                // nothing to tidy if their dialogue can't be read
            }

            foreach (PlacedGift placed in stale)
            {
                if (sheet != null)
                    RemoveFromSheet(sheet, placed);
                villager.Value.Remove(placed.Key);
            }
        }
    }

    private Dictionary<string, PlacedGift> GetPlacedGifts(string name)
    {
        if (!this.placedGifts.TryGetValue(name, out Dictionary<string, PlacedGift>? placed))
        {
            placed = new Dictionary<string, PlacedGift>(StringComparer.Ordinal);
            this.placedGifts[name] = placed;
        }
        return placed;
    }

    /// <summary>Take one of our reactions out of a villager's dialogue, unless something else has since been put under its key.</summary>
    private static void RemoveFromSheet(Dictionary<string, string> sheet, PlacedGift placed)
    {
        if (sheet.TryGetValue(placed.Key, out string? current) && current == placed.GameText)
            sheet.Remove(placed.Key);
    }

    private static string GiftJobId(string villager, string key, string itemName)
    {
        return villager + "|" + key + "|" + itemName;
    }
}
