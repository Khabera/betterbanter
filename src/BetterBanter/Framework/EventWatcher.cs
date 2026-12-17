using System.Text.RegularExpressions;
using StardewModdingAPI;
using StardewValley;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Menus;
using StardewValley.Quests;
using BetterBanter.Core.Memory;
using SObject = StardewValley.Object;

namespace BetterBanter.Framework;

/// <summary>
/// Watches the game for the things a villager would remember and writes them into the memory
/// store: first meetings, gifts, conversations, growing closer or apart, dating and marriage,
/// favours done, the cutscenes the farmer shares with them, and changes around town.
///
/// It works by comparing the game's state from one moment to the next, so it needs no patches
/// to the game's code. Notes are written in the villager's own voice, since that is how the
/// writer is shown them.
/// </summary>
internal sealed class EventWatcher
{
    /// <summary>What we last saw of one villager's friendship record.</summary>
    private sealed class Snapshot
    {
        public int Points;
        public int Gifts;
        public bool Talked;
        public FriendshipStatus Status;
        public bool Roommate;
    }

    /// <summary>The longest stretch of a villager's cutscene lines kept in one memory.</summary>
    private const int MaxCutsceneQuoteLength = 320;

    private static readonly Regex DialogueCodes = new(@"\$(neutral|[a-zA-Z]|\d+)\b|[#^@%\[\]{}|<>¦*]", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    private readonly MemoryStore store;
    private readonly IMonitor monitor;
    private readonly Func<string, bool> isTracked;

    private readonly Dictionary<string, Snapshot> known = new(StringComparer.Ordinal);
    private readonly HashSet<Quest> finishedQuests = new();
    private bool hasBaseline;

    private SObject? lastHeld;

    private Event? activeEvent;
    private string activeEventLocation = "";
    private string? lastEventLine;
    private readonly List<KeyValuePair<string, string>> eventLines = new();

    /// <param name="store">Where memories are kept.</param>
    /// <param name="monitor">For the SMAPI log.</param>
    /// <param name="isTracked">Whether a villager, by internal name, is one the mod writes lines for.</param>
    public EventWatcher(MemoryStore store, IMonitor monitor, Func<string, bool> isTracked)
    {
        this.store = store;
        this.monitor = monitor;
        this.isTracked = isTracked;
    }

    /// <summary>Forget what we were watching. Used when a save is closed.</summary>
    public void Reset()
    {
        this.known.Clear();
        this.finishedQuests.Clear();
        this.hasBaseline = false;
        this.lastHeld = null;
        this.activeEvent = null;
        this.activeEventLocation = "";
        this.lastEventLine = null;
        this.eventLines.Clear();
    }

    /// <summary>Take stock of a save that has just been loaded, without treating its history as news.</summary>
    public void OnSaveLoaded()
    {
        this.Reset();
        this.TakeBaseline();

        foreach (Quest quest in Game1.player.questLog)
        {
            if (quest.completed.Value)
                this.finishedQuests.Add(quest);
        }

        // A save that was played before the mod was installed already has a history. Mark what
        // is already true as known, so villagers don't announce year-old changes as news.
        bool firstTimeOnThisSave = this.store.Town.SeenFlags.Count == 0 && this.store.Town.News.Count == 0;
        if (firstTimeOnThisSave)
        {
            foreach (string flag in this.CurrentTownFlags())
                this.store.MarkTownFlagSeen(flag);
        }
    }

    /// <summary>
    /// Start a new day. The game resets gift and conversation counts overnight and lets
    /// friendships fade a little, none of which is an event; a change of status overnight
    /// (a wedding, a divorce going through) is.
    /// </summary>
    public void OnDayStarted()
    {
        if (!this.hasBaseline)
        {
            this.TakeBaseline();
            return;
        }

        foreach (string name in Game1.player.friendshipData.Keys.ToList())
        {
            Friendship friendship = Game1.player.friendshipData[name];
            if (this.known.TryGetValue(name, out Snapshot? before))
                this.CheckStatus(name, before, friendship);
            this.known[name] = Take(friendship);
        }

        this.finishedQuests.RemoveWhere(quest => !Game1.player.questLog.Contains(quest));
        this.WatchTown();
    }

    /// <summary>Look for changes. Called on every game tick while a save is loaded.</summary>
    public void Tick(uint ticks)
    {
        if (!Context.IsWorldReady)
            return;

        if (Game1.player.ActiveObject is SObject held)
            this.lastHeld = held;

        this.WatchCutscene();

        if (ticks % 15 == 0)
            this.WatchFriendships();
        if (ticks % 60 == 0)
            this.WatchQuests();
        if (ticks % 300 == 0)
            this.WatchTown();
    }

    private void TakeBaseline()
    {
        this.known.Clear();
        foreach (string name in Game1.player.friendshipData.Keys.ToList())
            this.known[name] = Take(Game1.player.friendshipData[name]);
        this.hasBaseline = true;
    }

    private static Snapshot Take(Friendship friendship)
    {
        return new Snapshot
        {
            Points = friendship.Points,
            Gifts = friendship.GiftsToday,
            Talked = friendship.TalkedToToday,
            Status = friendship.Status,
            Roommate = friendship.RoommateMarriage
        };
    }

    private void WatchFriendships()
    {
        if (!this.hasBaseline)
        {
            this.TakeBaseline();
            return;
        }

        foreach (string name in Game1.player.friendshipData.Keys.ToList())
        {
            Friendship friendship = Game1.player.friendshipData[name];

            if (!this.known.TryGetValue(name, out Snapshot? before))
            {
                // the game creates the record the first time the farmer speaks to someone
                this.known[name] = Take(friendship);
                if (this.isTracked(name))
                {
                    this.Remember(name, MemoryKind.Met, 4,
                        $"I met {FarmerName()} for the first time ({Where()}, {GameStateReader.PartOfDay(Game1.timeOfDay)}).",
                        Where());
                }
                continue;
            }

            if (this.isTracked(name))
            {
                if (friendship.GiftsToday > before.Gifts)
                    this.RecordGift(name);

                if (friendship.TalkedToToday && !before.Talked)
                {
                    this.Remember(name, MemoryKind.Talk, 1,
                        $"{FarmerName()} stopped to talk with me ({Where()}, {GameStateReader.PartOfDay(Game1.timeOfDay)}).",
                        Where());
                }

                this.CheckHearts(name, before.Points / 250, friendship.Points / 250);
                this.CheckStatus(name, before, friendship);
            }

            before.Points = friendship.Points;
            before.Gifts = friendship.GiftsToday;
            before.Talked = friendship.TalkedToToday;
            before.Status = friendship.Status;
            before.Roommate = friendship.RoommateMarriage;
        }
    }

    private void RecordGift(string name)
    {
        NPC? npc = Game1.getCharacterFromName(name);
        SObject? item = this.lastHeld;
        string itemName = string.IsNullOrWhiteSpace(item?.DisplayName) ? "something" : item!.DisplayName;

        int taste = NPC.gift_taste_neutral;
        if (npc != null && item != null)
        {
            try
            {
                taste = npc.getGiftTasteForThisItem(item);
            }
            catch (Exception)
            {
                // an item the game can't judge is remembered as a plain gift
            }
        }

        string reaction;
        int importance;
        if (taste == NPC.gift_taste_love)
        {
            reaction = "I loved it.";
            importance = 4;
        }
        else if (taste == NPC.gift_taste_like)
        {
            reaction = "I liked it.";
            importance = 3;
        }
        else if (taste == NPC.gift_taste_dislike)
        {
            reaction = "It wasn't really my kind of thing.";
            importance = 3;
        }
        else if (taste == NPC.gift_taste_hate)
        {
            reaction = "I couldn't stand it, honestly.";
            importance = 4;
        }
        else
        {
            reaction = "It was a kind thought.";
            importance = 2;
        }

        bool birthday = npc?.isBirthday() ?? false;
        string opening = birthday ? "On my birthday, " : "";
        if (birthday)
            importance = Math.Min(5, importance + 1);

        this.Remember(name, MemoryKind.Gift, importance,
            $"{opening}{FarmerName()} brought me a gift: {itemName}. {reaction}",
            itemName, "gift", birthday ? "birthday" : "");
    }

    private void CheckHearts(string name, int before, int now)
    {
        if (now == before)
            return;

        string farmer = FarmerName();
        if (now < before)
        {
            this.Remember(name, MemoryKind.HeartChange, 3, $"Something {farmer} did upset me, and I feel more distant from them than I did.");
            return;
        }

        // only the turning points are worth a memory of their own
        string? note = null;
        for (int level = before + 1; level <= now; level++)
        {
            note = level switch
            {
                2 => $"I've started to think of {farmer} as a familiar face around town.",
                4 => $"I think of {farmer} as a friend now.",
                6 => $"{farmer} has become a good friend of mine.",
                8 => $"{farmer} is one of my closest friends now, someone I trust.",
                10 => $"{farmer} is one of the people I'm closest to in the whole valley.",
                _ => note
            };
        }

        if (note != null)
            this.Remember(name, MemoryKind.HeartChange, 4, note);
    }

    private void CheckStatus(string name, Snapshot before, Friendship friendship)
    {
        FriendshipStatus now = friendship.Status;
        if (now == before.Status || !this.isTracked(name))
            return;

        string farmer = FarmerName();
        bool roommate = friendship.RoommateMarriage;
        switch (now)
        {
            case FriendshipStatus.Dating:
                this.Remember(name, MemoryKind.Relationship, 5, $"{farmer} gave me a bouquet. We're seeing each other now.", "bouquet");
                break;

            case FriendshipStatus.Engaged:
                this.Remember(name, MemoryKind.Relationship, 5, roommate
                    ? $"{farmer} asked me to move into the farmhouse as a roommate, and I said yes."
                    : $"{farmer} proposed to me, and I said yes. The wedding is only days away.");
                break;

            case FriendshipStatus.Married:
                this.Remember(name, MemoryKind.Relationship, 5, roommate
                    ? $"I moved into the farmhouse with {farmer}. We're roommates now."
                    : $"{farmer} and I got married. I live at the farm now.", "wedding");
                break;

            case FriendshipStatus.Divorced:
                this.Remember(name, MemoryKind.Relationship, 5, $"{farmer} divorced me. I moved back out of the farmhouse.");
                break;

            case FriendshipStatus.Friendly when before.Status == FriendshipStatus.Divorced:
                // the dark shrine in the witch's hut wipes an ex-spouse's memory of the marriage
                this.store.Forget(name);
                this.monitor.Log($"{name}'s memory of the farmer was wiped along with the game's.", LogLevel.Trace);
                break;

            case FriendshipStatus.Friendly when before.Status == FriendshipStatus.Dating:
                this.Remember(name, MemoryKind.Relationship, 5, $"{farmer} and I broke up.");
                break;
        }
    }

    private void WatchQuests()
    {
        foreach (Quest quest in Game1.player.questLog)
        {
            if (!quest.completed.Value || !this.finishedQuests.Add(quest))
                continue;

            string farmer = FarmerName();
            string? target = null;
            string? text = null;
            string item = "";
            int importance = 3;

            switch (quest)
            {
                case ItemDeliveryQuest delivery:
                    target = delivery.target.Value;
                    item = ItemName(delivery.ItemId.Value);
                    text = $"I'd been asking around for {Described(item)}, and {farmer} was the one who brought it to me.";
                    break;

                case FishingQuest fishing:
                    target = fishing.target.Value;
                    item = ItemName(fishing.ItemId.Value);
                    text = $"{farmer} caught the fish I'd asked for ({Described(item)}).";
                    break;

                case ResourceCollectionQuest collection:
                    target = collection.target.Value;
                    item = ItemName(collection.ItemId.Value);
                    text = $"{farmer} gathered {Described(item)} for me when I needed it.";
                    break;

                case SlayMonsterQuest slaying:
                    target = slaying.target.Value;
                    text = $"{farmer} dealt with the monsters I'd been worried about.";
                    break;

                case LostItemQuest lost:
                    target = lost.npcName.Value;
                    item = ItemName(lost.ItemId.Value);
                    text = $"{farmer} found {Described(item)} that I had lost, and brought it back to me.";
                    importance = 4;
                    break;
            }

            if (text != null && !string.IsNullOrWhiteSpace(target) && this.isTracked(target))
                this.Remember(target, MemoryKind.Quest, importance, text, item);
        }
    }

    private void WatchCutscene()
    {
        Event? current = Game1.CurrentEvent;

        if (current != null && !ReferenceEquals(current, this.activeEvent))
        {
            this.activeEvent = current;
            this.activeEventLocation = Where();
            this.lastEventLine = null;
            this.eventLines.Clear();

            if (current.isFestival)
                this.RecordFestival(current);
        }

        if (current != null && !current.isFestival
            && Game1.activeClickableMenu is DialogueBox box && box.characterDialogue?.speaker != null)
        {
            string? line = null;
            try
            {
                line = box.characterDialogue.getCurrentDialogue();
            }
            catch (Exception)
            {
                // a line we can't read is simply not quoted
            }

            if (!string.IsNullOrWhiteSpace(line) && line != this.lastEventLine)
            {
                this.lastEventLine = line;
                string plain = Spaces.Replace(DialogueCodes.Replace(line, " "), " ").Trim();
                if (plain.Length > 0)
                    this.eventLines.Add(new KeyValuePair<string, string>(box.characterDialogue.speaker.Name, plain));
            }
        }

        if (current == null && this.activeEvent != null)
        {
            Event ended = this.activeEvent;
            this.activeEvent = null;
            if (!ended.isFestival && !ended.isWedding && !ended.isMemory)
                this.RecordCutscene(ended);
            this.eventLines.Clear();
            this.lastEventLine = null;
        }
    }

    private void RecordCutscene(Event ended)
    {
        string id = ended.id ?? "";
        if (id.Length == 0 || id == "-1")
            return;

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (NPC actor in ended.actors)
        {
            if (actor != null && !string.IsNullOrWhiteSpace(actor.Name))
                names.Add(actor.Name);
        }
        foreach (KeyValuePair<string, string> line in this.eventLines)
            names.Add(line.Key);

        string farmer = FarmerName();
        foreach (string name in names)
        {
            if (!this.isTracked(name))
                continue;

            var quote = new System.Text.StringBuilder();
            foreach (KeyValuePair<string, string> line in this.eventLines)
            {
                if (line.Key != name)
                    continue;
                if (quote.Length + line.Value.Length > MaxCutsceneQuoteLength)
                    break;
                if (quote.Length > 0)
                    quote.Append(' ');
                quote.Append(line.Value);
            }

            if (quote.Length == 0 && !Game1.player.friendshipData.ContainsKey(name))
                continue; // someone in the background of a scene, who hasn't even met the farmer

            string text = $"{farmer} was there for something that stayed with me ({this.activeEventLocation}).";
            if (quote.Length > 0)
                text += $" What I said to them: \"{quote}\"";

            this.Remember(name, MemoryKind.Cutscene, quote.Length > 0 ? 4 : 3, text, this.activeEventLocation, "event:" + id);
        }
    }

    private void RecordFestival(Event festival)
    {
        string name = "";
        try
        {
            name = festival.FestivalName ?? "";
        }
        catch (Exception)
        {
            // an unnamed festival is still a festival
        }
        if (string.IsNullOrWhiteSpace(name))
            name = "festival";

        string flag = $"festival:{Game1.year}:{Game1.currentSeason}:{Game1.dayOfMonth}";
        this.store.RememberTownNews(flag, this.NewEvent(MemoryKind.Festival, 2,
            $"{FarmerName()} came to the {name}.", name, "festival"));
    }

    /// <summary>Record changes around the valley the first time they are seen.</summary>
    private void WatchTown()
    {
        Farmer host = Game1.MasterPlayer ?? Game1.player;

        bool restored = false;
        try
        {
            restored = host.hasCompletedCommunityCenter();
        }
        catch (Exception)
        {
            // try again later
        }
        if (restored)
            this.AnnounceTownNews("communityCenterRestored", "The Community Center has been restored, bundle by bundle, and it was the farmer who did it.");

        foreach (GameStateReader.TownFact fact in GameStateReader.TownFacts)
        {
            if (fact.Flags.Any(flag => host.mailReceived.Contains(flag)))
                this.AnnounceTownNews(fact.Flags[0], fact.News);
        }
    }

    private void AnnounceTownNews(string flag, string news)
    {
        if (this.store.Town.SeenFlags.Contains(flag))
            return;

        this.store.RememberTownNews(flag, this.NewEvent(MemoryKind.Note, 3, news, GameStateReader.TownNewsTag(flag)));
        this.monitor.Log($"Town news recorded: {news}", LogLevel.Trace);
    }

    /// <summary>The town flags that are already true, for a save the mod is seeing for the first time.</summary>
    private IEnumerable<string> CurrentTownFlags()
    {
        Farmer host = Game1.MasterPlayer ?? Game1.player;

        bool restored = false;
        try
        {
            restored = host.hasCompletedCommunityCenter();
        }
        catch (Exception)
        {
            // treated as not yet restored
        }
        if (restored)
            yield return "communityCenterRestored";

        foreach (GameStateReader.TownFact fact in GameStateReader.TownFacts)
        {
            if (fact.Flags.Any(flag => host.mailReceived.Contains(flag)))
                yield return fact.Flags[0];
        }
    }

    private void Remember(string name, string kind, int importance, string text, params string[] tags)
    {
        this.store.Remember(name, this.NewEvent(kind, importance, text, tags));
        this.monitor.Log($"{name} will remember: {text}", LogLevel.Trace);
    }

    private MemoryEvent NewEvent(string kind, int importance, string text, params string[] tags)
    {
        return new MemoryEvent
        {
            Day = Game1.Date.TotalDays,
            Date = GameStateReader.DateLabel(),
            Season = Game1.currentSeason ?? "spring",
            DayOfMonth = Game1.dayOfMonth,
            Kind = kind,
            Text = text,
            Importance = importance,
            Tags = tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).ToList()
        };
    }

    private static string FarmerName()
    {
        return string.IsNullOrWhiteSpace(Game1.player.Name) ? "the farmer" : Game1.player.Name;
    }

    private static string Where()
    {
        string place = GameStateReader.DescribeLocation(Game1.currentLocation);
        return string.IsNullOrWhiteSpace(place) ? "around town" : place;
    }

    private static string ItemName(string? itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
            return "";

        try
        {
            ParsedItemData? data = ItemRegistry.GetData(itemId);
            return data?.DisplayName ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>An item's name for the middle of a sentence, or a stand-in when the game couldn't name it.</summary>
    private static string Described(string itemName)
    {
        return string.IsNullOrWhiteSpace(itemName) ? "something" : itemName;
    }
}
