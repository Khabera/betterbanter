namespace BetterBanter.Core.World;

/// <summary>
/// The state of the valley at the moment a line is requested. The mod fills this in on the
/// game's main thread from live game data; everything here is plain text and numbers so the
/// prompt can be built and tested without the game.
/// </summary>
public sealed class WorldSnapshot
{
    /// <summary>Days since the save began (spring 1 of year 1 is day 0).</summary>
    public int Day { get; set; }

    /// <summary>"spring", "summer", "fall" or "winter".</summary>
    public string Season { get; set; } = "spring";

    /// <summary>Day of the month, 1 to 28.</summary>
    public int DayOfMonth { get; set; } = 1;

    public int Year { get; set; } = 1;

    /// <summary>"Monday" to "Sunday".</summary>
    public string Weekday { get; set; } = "Monday";

    /// <summary>The game clock, such as 1430 for 2:30 PM.</summary>
    public int TimeOfDay { get; set; } = 600;

    /// <summary>"sunny", "rainy", "stormy", "snowy", "windy" or "green rain".</summary>
    public string Weather { get; set; } = "sunny";

    /// <summary>Tomorrow's weather in the same words, or empty if unknown.</summary>
    public string WeatherTomorrow { get; set; } = "";

    /// <summary>The festival being held today, or empty.</summary>
    public string FestivalToday { get; set; } = "";

    /// <summary>The festival being held tomorrow, or empty.</summary>
    public string FestivalTomorrow { get; set; } = "";

    /// <summary>The name of the place where the conversation happens, as the game shows it.</summary>
    public string Location { get; set; } = "";

    /// <summary>Whether that place is outdoors, so weather is felt directly.</summary>
    public bool Outdoors { get; set; }

    /// <summary>Other villagers in the same place.</summary>
    public List<string> OthersPresent { get; set; } = new();

    public string FarmerName { get; set; } = "";

    public string FarmName { get; set; } = "";

    /// <summary>"man", "woman" or empty when the game doesn't say.</summary>
    public string FarmerGender { get; set; } = "";

    /// <summary>The villager the farmer is married or engaged to, or empty.</summary>
    public string FarmerSpouse { get; set; } = "";

    /// <summary>What the farmer is holding, if it's something that could be handed over. Empty otherwise.</summary>
    public string FarmerHolding { get; set; } = "";

    /// <summary>Standing facts about the town, such as "The community center has been restored."</summary>
    public List<string> TownFacts { get; set; } = new();

    /// <summary>The language the game is set to, in English, such as "English" or "German".</summary>
    public string Language { get; set; } = "English";
}

/// <summary>Where one villager stands with the farmer right now.</summary>
public sealed class VillagerState
{
    /// <summary>The villager's internal name.</summary>
    public string Name { get; set; } = "";

    /// <summary>The farmer's heart level with the villager.</summary>
    public int Hearts { get; set; }

    /// <summary>One of <see cref="RelationshipStatus"/>.</summary>
    public string Relationship { get; set; } = RelationshipStatus.Friendly;

    /// <summary>Whether the villager and the farmer have met at all.</summary>
    public bool HasMet { get; set; } = true;

    public bool IsBirthdayToday { get; set; }

    /// <summary>Whether the farmer has already spoken with the villager today.</summary>
    public bool TalkedToday { get; set; }

    /// <summary>How many lines from this mod the villager has already said today.</summary>
    public int LinesSaidToday { get; set; }

    /// <summary>Whether the farmer has given the villager a gift today.</summary>
    public bool GiftedToday { get; set; }
}

/// <summary>The relationship states the game tracks.</summary>
public static class RelationshipStatus
{
    public const string Friendly = "friendly";
    public const string Dating = "dating";
    public const string Engaged = "engaged";
    public const string Married = "married";
    public const string Roommate = "roommate";
    public const string Divorced = "divorced";
}
