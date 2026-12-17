using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Characters;
using StardewValley.GameData;
using StardewValley.ItemTypeDefinitions;
using StardewValley.TokenizableStrings;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Story;
using BetterBanter.Core.World;
using SObject = StardewValley.Object;

namespace BetterBanter.Framework;

/// <summary>
/// Reads the live game into the plain snapshots the prompt is built from. Everything here runs
/// on the game's main thread; nothing it returns holds on to a game object.
/// </summary>
internal sealed class GameStateReader
{
    /// <summary>How many sample lines from the game's own dialogue go on a villager's sheet.</summary>
    private const int SampleLineCount = 6;

    /// <summary>How many loved gifts to name on a villager's sheet.</summary>
    private const int LovedGiftCount = 5;

    /// <summary>A standing fact about the valley that is true once a flag is set.</summary>
    /// <param name="Flags">Mail flags, any of which makes the fact true.</param>
    /// <param name="Fact">How the fact reads as background.</param>
    /// <param name="News">How it reads as news on the day it happens.</param>
    internal sealed record TownFact(string[] Flags, string Fact, string News);

    /// <summary>The valley-wide changes villagers would all know about.</summary>
    internal static readonly TownFact[] TownFacts =
    {
        new(new[] { "JojaMember" },
            "The old Community Center has been turned into a Joja warehouse.",
            "Word is the farmer signed up with Joja, and the old Community Center is being turned into a warehouse."),
        new(new[] { "ccVault", "jojaVault" },
            "The bus to the Calico Desert is running again, with Pam at the wheel.",
            "The old bus has been repaired, and Pam is driving it out to the Calico Desert again."),
        new(new[] { "ccBoilerRoom", "jojaBoilerRoom" },
            "The minecarts around the valley work again.",
            "The minecarts around the valley have been fixed."),
        new(new[] { "ccCraftsRoom", "jojaCraftsRoom" },
            "The bridge to the quarry has been rebuilt.",
            "The broken bridge by the mines has been rebuilt, so the quarry can be reached again."),
        new(new[] { "ccMovieTheater", "ccMovieTheaterJoja" },
            "There is a movie theater in town now.",
            "A movie theater has opened in town."),
        new(new[] { "communityUpgradeShortcuts" },
            "New shortcut paths have been opened around town.",
            "New shortcut paths have been opened around town."),
        new(new[] { "willyBoatFixed" },
            "Willy's old boat is seaworthy again and sails out to Ginger Island.",
            "Willy's old boat has been repaired, and he is taking it out to an island south of here."),
        new(new[] { "Island_Resort" },
            "There is a beach resort on Ginger Island that people from town visit.",
            "A beach resort has opened on Ginger Island."),
        new(new[] { "pamHouseUpgrade" },
            "Pam and Penny have moved out of the trailer into a proper house.",
            "Pam and Penny's trailer has been replaced with a proper house."),
        new(new[] { "leoMoved" },
            "Leo, a boy from Ginger Island, now lives in a treehouse near the mountain.",
            "A boy named Leo has moved to the valley from Ginger Island.")
    };

    private readonly Dictionary<string, VillagerFacts> factsCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> sampleCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CharacterCard> genericCards = new(StringComparer.Ordinal);
    private int cacheDay = -1;

    /// <summary>Forget everything cached for the current save.</summary>
    public void Reset()
    {
        this.factsCache.Clear();
        this.sampleCache.Clear();
        this.genericCards.Clear();
        this.cacheDay = -1;
    }

    /// <summary>Read the state of the valley around a villager.</summary>
    /// <param name="speaker">The villager who is about to speak.</param>
    /// <param name="town">What the town has seen happen, so fresh news isn't repeated as background.</param>
    public WorldSnapshot ReadWorld(NPC speaker, TownMemory town)
    {
        Farmer player = Game1.player;
        GameLocation? location = speaker.currentLocation ?? Game1.currentLocation;
        int today = Game1.Date.TotalDays;

        int tomorrowDay = Game1.dayOfMonth + 1;
        Season tomorrowSeason = Game1.season;
        if (tomorrowDay > 28)
        {
            tomorrowDay = 1;
            tomorrowSeason = (Season)(((int)tomorrowSeason + 1) % 4);
        }

        var world = new WorldSnapshot
        {
            Day = today,
            Season = Game1.currentSeason ?? "spring",
            DayOfMonth = Game1.dayOfMonth,
            Year = Game1.year,
            Weekday = WeekdayName(Game1.dayOfMonth),
            TimeOfDay = Game1.timeOfDay,
            Weather = DescribeWeather(location),
            WeatherTomorrow = DescribeForecast(),
            FestivalToday = FestivalOn(Game1.dayOfMonth, Game1.season),
            FestivalTomorrow = FestivalOn(tomorrowDay, tomorrowSeason),
            Location = DescribeLocation(location),
            Outdoors = location?.IsOutdoors ?? true,
            FarmerName = player.Name ?? "",
            FarmName = player.farmName.Value ?? "",
            FarmerGender = player.IsMale ? "man" : "woman",
            FarmerSpouse = DescribeSpouse(player),
            FarmerHolding = player.ActiveObject?.DisplayName ?? "",
            Language = LanguageName()
        };

        if (location != null)
        {
            foreach (NPC other in location.characters)
            {
                if (world.OthersPresent.Count >= 5)
                    break;
                if (other == speaker || !other.IsVillager || other.IsInvisible || string.IsNullOrWhiteSpace(other.displayName))
                    continue;
                world.OthersPresent.Add(other.displayName);
            }
        }

        world.TownFacts = this.ReadTownFacts(town, today);
        return world;
    }

    /// <summary>Read where a villager stands with the farmer.</summary>
    /// <param name="npc">The villager.</param>
    /// <param name="linesSaidToday">How many of this mod's lines they have said today.</param>
    public VillagerState ReadVillager(NPC npc, int linesSaidToday)
    {
        Game1.player.friendshipData.TryGetValue(npc.Name, out Friendship? friendship);
        return new VillagerState
        {
            Name = npc.Name,
            Hearts = friendship != null ? friendship.Points / 250 : 0,
            Relationship = DescribeRelationship(friendship),
            HasMet = friendship != null,
            IsBirthdayToday = npc.isBirthday(),
            TalkedToday = friendship?.TalkedToToday ?? false,
            LinesSaidToday = linesSaidToday,
            GiftedToday = (friendship?.GiftsToday ?? 0) > 0
        };
    }

    /// <summary>Read the facts about a villager that come from the game's data.</summary>
    public VillagerFacts ReadFacts(NPC npc)
    {
        this.RefreshCaches();
        if (this.factsCache.TryGetValue(npc.Name, out VillagerFacts? cached))
            return cached;

        var facts = new VillagerFacts
        {
            DisplayName = string.IsNullOrWhiteSpace(npc.displayName) ? npc.Name : npc.displayName,
            Birthday = DescribeBirthday(npc),
            Loves = ReadLovedGifts(npc.Name),
            Romanceable = npc.datable.Value
        };
        this.factsCache[npc.Name] = facts;
        return facts;
    }

    /// <summary>
    /// Pick a few of the villager's own lines from the player's copy of the game, to show the
    /// writer how they talk. The pick is the same all day so the villager's sheet doesn't change.
    /// </summary>
    public List<string> ReadSampleLines(NPC npc, int hearts)
    {
        this.RefreshCaches();
        if (this.sampleCache.TryGetValue(npc.Name, out List<string>? cached))
            return cached;

        List<string> lines;
        try
        {
            Dictionary<string, string>? sheet = npc.Dialogue;
            int seed = unchecked(Game1.Date.TotalDays * 31 + StableHash(npc.Name));
            lines = CanonLines.Sample(sheet, hearts, Game1.currentSeason ?? "spring", seed, SampleLineCount, Game1.player.IsMale);
        }
        catch (Exception)
        {
            lines = new List<string>();
        }

        this.sampleCache[npc.Name] = lines;
        return lines;
    }

    /// <summary>
    /// Describe the item the farmer is holding as a gift for a villager, or return null when the
    /// game would not take it from the farmer as an ordinary gift right now. The checks follow
    /// the game's own, so a reaction is only prepared when one could actually be shown.
    /// </summary>
    public GiftInfo? ReadGift(NPC npc, SObject item)
    {
        Farmer player = Game1.player;
        string id = item.QualifiedItemId;

        // items the game treats as something other than a gift: a movie ticket, a bouquet, a
        // wilted bouquet, a mermaid's pendant, and whatever asks this villager to move in
        if (id is "(O)809" or "(O)458" or "(O)277" or "(O)460")
            return null;
        if (item.HasContextTag(ItemContextTagManager.SanitizeContextTag("propose_roommate_" + npc.Name)))
            return null;

        player.friendshipData.TryGetValue(npc.Name, out Friendship? friendship);
        var opportunity = new GiftOpportunity
        {
            VillagerTakesGifts = npc.CanReceiveGifts() && Game1.NPCGiftTastes.ContainsKey(npc.Name),
            ItemCanBeGifted = item.canBeGivenAsGift() && !ItemContextTagManager.HasBaseTag(id, "not_giftable"),
            HasMet = friendship != null,
            Divorced = friendship?.IsDivorced() ?? false,
            GiftsToday = friendship?.GiftsToday ?? 0,
            GiftsThisWeek = friendship?.GiftsThisWeek ?? 0,
            IsSpouse = player.spouse == npc.Name,
            IsBirthday = npc.isBirthday(),
            IgnoresLimits = id == "(O)StardropTea"
        };
        if (!GiftRules.IsPossible(opportunity))
            return null;

        // moments when the game answers a gift with something other than the villager's words
        if (Game1.IsGreenRainingHere() && Game1.year == 1 && !npc.isMarried())
            return null;
        if (!player.canUnderstandDwarves && npc.SpeaksDwarvish())
            return null;
        if (npc.Name == "Krobus" && Game1.shortDayNameFromDayOfSeason(Game1.dayOfMonth) == "Fri")
            return null;

        Dictionary<string, string>? sheet = npc.Dialogue;
        if (sheet != null)
        {
            foreach (string topic in player.activeDialogueEvents.Keys)
            {
                if (topic.Contains("dumped") && sheet.ContainsKey(topic))
                    return null;
            }
            if (HasLineFor(sheet, "RejectItem_", item))
                return null;
        }

        return this.DescribeGift(npc, item);
    }

    /// <summary>Describe an item as a gift for a villager, whether or not the game would take it right now.</summary>
    public GiftInfo DescribeGift(NPC npc, SObject item)
    {
        string taste = npc.getGiftTasteForThisItem(item) switch
        {
            0 or 7 => GiftTaste.Love,
            2 => GiftTaste.Like,
            4 => GiftTaste.Dislike,
            6 => GiftTaste.Hate,
            _ => GiftTaste.Neutral
        };

        string description = "";
        string category = "";
        try
        {
            description = ItemRegistry.GetData(item.QualifiedItemId)?.Description ?? "";
            category = item.getCategoryName() ?? "";
        }
        catch (Exception)
        {
            // the name and the taste are enough to write from
        }

        return new GiftInfo
        {
            ItemId = item.QualifiedItemId,
            Name = item.DisplayName ?? item.Name ?? "",
            Description = string.Join(" ", description.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)),
            Category = category.Trim(),
            Taste = taste,
            StockLine = ReadStockGiftLine(npc, taste)
        };
    }

    /// <summary>The dialogue key the game looks up first for a villager's reaction to an item.</summary>
    public static string GiftKey(SObject item, bool birthday)
    {
        return GiftKeyPrefix(birthday) + item.QualifiedItemId;
    }

    /// <summary>The start of the dialogue keys the game looks up for a reaction to a gift.</summary>
    public static string GiftKeyPrefix(bool birthday)
    {
        return GiftKeys.Prefix(birthday);
    }

    /// <summary>
    /// Whether a villager's dialogue has a line written for this item in particular, or for one
    /// of the kinds of thing it is, under keys that start with the prefix.
    /// </summary>
    /// <param name="sheet">The villager's dialogue.</param>
    /// <param name="prefix">The start of the keys, such as "AcceptGift_".</param>
    /// <param name="item">The item in question.</param>
    /// <param name="taste">
    /// How the villager feels about the item, for keys that are also split by taste (gift
    /// reactions since Stardew Valley 1.6.9, such as "AcceptGift_Positive_book_item"). Leave it
    /// out for keys that are not.
    /// </param>
    public static bool HasLineFor(Dictionary<string, string> sheet, string prefix, SObject item, string? taste = null)
    {
        foreach (string key in GiftKeys.ForItem(prefix, item.QualifiedItemId, item.GetContextTags(), taste))
        {
            if (sheet.ContainsKey(key))
                return true;
        }
        return false;
    }

    /// <summary>
    /// What the game itself has a villager say for a gift they feel this way about: their own
    /// line for the taste where the game has one (as most villagers do for birthday presents
    /// since Stardew Valley 1.6.9), and otherwise the reaction kept with their gift tastes.
    /// </summary>
    private static string ReadStockGiftLine(NPC npc, string taste)
    {
        try
        {
            Dictionary<string, string>? sheet = npc.Dialogue;
            if (sheet != null)
            {
                foreach (string key in GiftKeys.ForTaste(GiftKeys.Prefix(npc.isBirthday()), taste))
                {
                    if (!sheet.TryGetValue(key, out string? own) || string.IsNullOrWhiteSpace(own))
                        continue;
                    string? cleaned = CanonLines.Clean(own, Game1.player.IsMale);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                        return cleaned;
                    break; // the game would say this one, and it can't be shown as plain words
                }
            }

            if (!Game1.NPCGiftTastes.TryGetValue(npc.Name, out string? raw) || string.IsNullOrWhiteSpace(raw))
                return "";

            // the entry reads "love text/love ids/like text/like ids/dislike text/.../neutral text/..."
            int index = taste switch
            {
                GiftTaste.Love => 0,
                GiftTaste.Like => 2,
                GiftTaste.Dislike => 4,
                GiftTaste.Hate => 6,
                _ => 8
            };
            string[] fields = raw.Split('/');
            return index < fields.Length ? CanonLines.Clean(fields[index], Game1.player.IsMale) ?? "" : "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// A number that is the same every time the same line is asked for: this save, this
    /// villager, this day, and how many lines they have said so far today. Choices that hang on
    /// chance use it so that a second attempt at a line makes the same choice as the first.
    /// </summary>
    public static int LineSeed(NPC npc, int linesSaidToday)
    {
        unchecked
        {
            int save = (int)(Game1.uniqueIDForThisGame % int.MaxValue);
            return (save * 397) ^ StableHash(npc.Name) ^ (Game1.Date.TotalDays * 7919) ^ (linesSaidToday * 104729);
        }
    }

    /// <summary>The names the player chose for themselves and theirs, which a villager may always say.</summary>
    public List<string> ReadPlayerNames()
    {
        var names = new List<string>();
        void Add(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name))
                names.Add(name.Trim());
        }

        Farmer player = Game1.player;
        Add(player.Name);
        Add(player.farmName.Value);
        try
        {
            foreach (Child child in player.getChildren())
                Add(child.displayName);
            if (player.hasPet())
                Add(player.getPetDisplayName());
        }
        catch (Exception)
        {
            // the farmer's own name is the one that matters
        }

        return names;
    }

    /// <summary>A stand-in card for a villager nobody has written a card for.</summary>
    public CharacterCard GenericCard(NPC npc)
    {
        if (this.genericCards.TryGetValue(npc.Name, out CharacterCard? card))
            return card;

        string name = string.IsNullOrWhiteSpace(npc.displayName) ? npc.Name : npc.displayName;
        string age = npc.Age switch
        {
            NPC.teen => "a teenager",
            NPC.child => "a child",
            _ => "an adult"
        };
        var traits = new List<string>();
        if (npc.Manners == NPC.polite)
            traits.Add("polite");
        else if (npc.Manners == NPC.rude)
            traits.Add("blunt");
        if (npc.SocialAnxiety == NPC.shy)
            traits.Add("shy");
        else if (npc.SocialAnxiety == NPC.outgoing)
            traits.Add("outgoing");
        if (npc.Optimism == NPC.positive)
            traits.Add("upbeat");
        else if (npc.Optimism == NPC.negative)
            traits.Add("a little gloomy");

        string description = $"{name} is {age} who lives in or near Pelican Town.";
        if (traits.Count > 0)
            description += $" By temperament: {string.Join(", ", traits)}.";

        card = CardLibrary.Generic(npc.Name, description);
        this.genericCards[npc.Name] = card;
        return card;
    }

    /// <summary>How many portraits a villager's portrait sheet holds, or 0 if it can't be read.</summary>
    public int PortraitCount(NPC npc)
    {
        try
        {
            Texture2D? portrait = npc.Portrait;
            if (portrait == null)
                return 0;
            return (portrait.Width / 64) * (portrait.Height / 64);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>The in-game date as it appears in memory files, such as "Summer 12, Year 1".</summary>
    public static string DateLabel()
    {
        string season = Game1.currentSeason ?? "spring";
        return $"{char.ToUpperInvariant(season[0])}{season[1..]} {Game1.dayOfMonth}, Year {Game1.year}";
    }

    /// <summary>A location's name as a villager would say it.</summary>
    public static string DescribeLocation(GameLocation? location)
    {
        if (location == null)
            return "";

        try
        {
            string? name = location.DisplayName;
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch (Exception)
        {
            // fall through to the internal name
        }

        return location.NameOrUniqueName ?? "";
    }

    /// <summary>A part of the day in words, for memory notes.</summary>
    public static string PartOfDay(int timeOfDay)
    {
        return timeOfDay switch
        {
            < 1200 => "in the morning",
            < 1700 => "in the afternoon",
            < 2100 => "in the evening",
            _ => "late at night"
        };
    }

    /// <summary>The standing facts about the valley, leaving out anything that is still fresh news.</summary>
    /// <summary>
    /// The festivals in what is left of the season, for a plan that looks ahead. A festival that
    /// runs for several days is listed once, on its first day.
    /// </summary>
    /// <param name="fromDay">The first day of the month to look at.</param>
    public List<CalendarDay> ReadCalendar(int fromDay)
    {
        var calendar = new List<CalendarDay>();
        string running = "";
        for (int day = Math.Max(1, fromDay); day <= 28; day++)
        {
            string festival = FestivalOn(day, Game1.season);
            if (festival.Length == 0)
            {
                running = "";
                continue;
            }

            if (festival == running)
            {
                calendar[^1].What = running + " (through day " + day + ")";
                continue;
            }

            running = festival;
            calendar.Add(new CalendarDay { Day = day, What = festival });
        }
        return calendar;
    }

    /// <summary>The day of the current season a villager's birthday falls on, or 0 if it is in another season.</summary>
    public static int BirthdayThisSeason(NPC npc)
    {
        return npc.Birthday_Day > 0 && string.Equals(npc.Birthday_Season, Game1.currentSeason, StringComparison.OrdinalIgnoreCase)
            ? npc.Birthday_Day
            : 0;
    }

    /// <summary>The villager the farmer is married or engaged to, by the name the game shows, or empty.</summary>
    public static string ReadSpouseName()
    {
        return DescribeSpouse(Game1.player);
    }

    /// <summary>Standing facts about the valley, leaving out what is still fresh enough to count as news.</summary>
    public List<string> ReadTownFacts(TownMemory town)
    {
        return this.ReadTownFacts(town, Game1.Date.TotalDays);
    }

    private List<string> ReadTownFacts(TownMemory town, int today)
    {
        var facts = new List<string>();
        Farmer host = Game1.MasterPlayer ?? Game1.player;

        bool restored = false;
        try
        {
            restored = host.hasCompletedCommunityCenter();
        }
        catch (Exception)
        {
            // leave it out if the game can't tell us
        }
        if (restored && !IsFreshNews(town, "communityCenterRestored", today))
            facts.Add("The Community Center has been restored and the town uses it again.");

        foreach (TownFact fact in TownFacts)
        {
            if (!fact.Flags.Any(flag => host.mailReceived.Contains(flag)))
                continue;
            if (IsFreshNews(town, fact.Flags[0], today))
                continue;
            facts.Add(fact.Fact);
        }

        if (Game1.year >= 2)
            facts.Add("Kent, Jodi's husband, is home from the war.");

        try
        {
            List<Child> children = Game1.player.getChildren();
            if (children.Count == 1)
                facts.Add($"The farmer has a child, {children[0].displayName}.");
            else if (children.Count > 1)
                facts.Add($"The farmer has children: {string.Join(" and ", children.Select(child => child.displayName))}.");

            if (Game1.player.hasPet())
            {
                string petName = Game1.player.getPetDisplayName();
                if (!string.IsNullOrWhiteSpace(petName))
                    facts.Add($"The farmer has a pet named {petName}.");
            }
        }
        catch (Exception)
        {
            // household details are a nicety, not a requirement
        }

        return facts;
    }

    /// <summary>Whether a town flag was recorded as news within the last season.</summary>
    private static bool IsFreshNews(TownMemory town, string flag, int today)
    {
        string tag = TownNewsTag(flag);
        return town.News.Any(news => today - news.Day <= 28 && news.Tags.Contains(tag));
    }

    /// <summary>The tag that marks a piece of town news as coming from a flag.</summary>
    public static string TownNewsTag(string flag)
    {
        return "flag:" + flag;
    }

    private static string DescribeWeather(GameLocation? location)
    {
        if (Game1.IsGreenRainingHere(location))
            return "an eerie green rain is falling";
        if (Game1.IsLightningHere(location))
            return "a thunderstorm";
        if (Game1.IsRainingHere(location))
            return "raining";
        if (Game1.IsSnowingHere(location))
            return "snowing";
        if (Game1.IsDebrisWeatherHere(location))
        {
            return Game1.season switch
            {
                Season.Spring => "breezy, with petals in the air",
                Season.Fall => "windy, with leaves blowing about",
                _ => "windy"
            };
        }

        return Game1.season == Season.Winter ? "clear and cold" : "clear and sunny";
    }

    private static string DescribeForecast()
    {
        string tomorrow = Game1.weatherForTomorrow ?? "";
        return tomorrow switch
        {
            Game1.weather_rain => "rain",
            Game1.weather_lightning => "a thunderstorm",
            Game1.weather_snow => "snow",
            Game1.weather_debris => "wind",
            _ => ""
        };
    }

    /// <summary>The festival on a given day, or an empty string.</summary>
    private static string FestivalOn(int day, Season season)
    {
        bool english = LocalizedContentManager.CurrentLanguageCode == LocalizedContentManager.LanguageCode.en;
        try
        {
            if (Utility.isFestivalDay(day, season))
            {
                Dictionary<string, string> dates = DataLoader.Festivals_FestivalDates(Game1.content);
                if (dates.TryGetValue($"{Utility.getSeasonKey(season)}{day}", out string? name) && !string.IsNullOrWhiteSpace(name))
                    return FestivalNames.InSentence(name, english);
            }

            if (Utility.TryGetPassiveFestivalDataForDay(day, season, null, out string id, out PassiveFestivalData data) && data != null)
            {
                // The Night Market and the Desert Festival carry their own names. The Trout Derby
                // and SquidFest have none in their data, and the game's calendar names them itself.
                string name = data.ShowOnCalendar ? TokenParser.ParseText(data.DisplayName) ?? "" : "";
                if (string.IsNullOrWhiteSpace(name) && (id is "TroutDerby" or "SquidFest"))
                    name = Game1.content.LoadString("Strings\\1_6_Strings:" + id) ?? "";
                if (!string.IsNullOrWhiteSpace(name))
                    return FestivalNames.InSentence(name, english);
            }
        }
        catch (Exception)
        {
            // a festival we can't name is better left unmentioned
        }

        return "";
    }

    private static string DescribeSpouse(Farmer player)
    {
        if (string.IsNullOrEmpty(player.spouse) || player.hasCurrentOrPendingRoommate())
            return "";
        if (!player.isMarriedOrRoommates() && !player.isEngaged())
            return "";

        NPC? spouse = Game1.getCharacterFromName(player.spouse);
        return spouse?.displayName ?? player.spouse;
    }

    private static string DescribeRelationship(Friendship? friendship)
    {
        if (friendship == null)
            return RelationshipStatus.Friendly;
        if (friendship.IsDivorced())
            return RelationshipStatus.Divorced;
        if (friendship.IsMarried())
            return friendship.RoommateMarriage ? RelationshipStatus.Roommate : RelationshipStatus.Married;
        if (friendship.IsEngaged())
            return friendship.RoommateMarriage ? RelationshipStatus.Friendly : RelationshipStatus.Engaged;
        if (friendship.IsDating())
            return RelationshipStatus.Dating;
        return RelationshipStatus.Friendly;
    }

    private static string DescribeBirthday(NPC npc)
    {
        string? season = npc.Birthday_Season;
        if (string.IsNullOrWhiteSpace(season) || npc.Birthday_Day <= 0)
            return "";
        return $"{char.ToUpperInvariant(season[0])}{season[1..]} {npc.Birthday_Day}";
    }

    private static List<string> ReadLovedGifts(string npcName)
    {
        var loves = new List<string>();
        try
        {
            Dictionary<string, string> tastes = DataLoader.NpcGiftTastes(Game1.content);
            if (!tastes.TryGetValue(npcName, out string? raw) || string.IsNullOrWhiteSpace(raw))
                return loves;

            // the entry reads "love text/love ids/like text/like ids/..."
            string[] fields = raw.Split('/');
            if (fields.Length < 2)
                return loves;

            foreach (string id in fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (loves.Count >= LovedGiftCount)
                    break;
                if (id.StartsWith('-'))
                    continue; // a whole category, not one item

                ParsedItemData? item = ItemRegistry.GetData(id);
                if (item != null && !string.IsNullOrWhiteSpace(item.DisplayName) && !loves.Contains(item.DisplayName))
                    loves.Add(item.DisplayName);
            }
        }
        catch (Exception)
        {
            // gift tastes are a nicety, not a requirement
        }

        return loves;
    }

    private static string WeekdayName(int dayOfMonth)
    {
        return (dayOfMonth % 7) switch
        {
            1 => "Monday",
            2 => "Tuesday",
            3 => "Wednesday",
            4 => "Thursday",
            5 => "Friday",
            6 => "Saturday",
            _ => "Sunday"
        };
    }

    private static string LanguageName()
    {
        return LocalizedContentManager.CurrentLanguageCode switch
        {
            LocalizedContentManager.LanguageCode.en => "English",
            LocalizedContentManager.LanguageCode.ja => "Japanese",
            LocalizedContentManager.LanguageCode.ru => "Russian",
            LocalizedContentManager.LanguageCode.zh => "Simplified Chinese",
            LocalizedContentManager.LanguageCode.pt => "Brazilian Portuguese",
            LocalizedContentManager.LanguageCode.es => "Spanish",
            LocalizedContentManager.LanguageCode.de => "German",
            LocalizedContentManager.LanguageCode.th => "Thai",
            LocalizedContentManager.LanguageCode.fr => "French",
            LocalizedContentManager.LanguageCode.ko => "Korean",
            LocalizedContentManager.LanguageCode.it => "Italian",
            LocalizedContentManager.LanguageCode.tr => "Turkish",
            LocalizedContentManager.LanguageCode.hu => "Hungarian",
            _ => "English"
        };
    }

    /// <summary>Drop the per-day caches when the day changes.</summary>
    private void RefreshCaches()
    {
        int today = Game1.Date.TotalDays;
        if (today == this.cacheDay)
            return;

        this.cacheDay = today;
        this.factsCache.Clear();
        this.sampleCache.Clear();
    }

    /// <summary>A hash that is the same on every run, unlike <see cref="string.GetHashCode()"/>.</summary>
    private static int StableHash(string text)
    {
        unchecked
        {
            int hash = 17;
            foreach (char c in text)
                hash = hash * 31 + c;
            return hash;
        }
    }
}
