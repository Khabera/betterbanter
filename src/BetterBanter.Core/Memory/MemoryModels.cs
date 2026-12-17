namespace BetterBanter.Core.Memory;

/// <summary>The kinds of thing a villager can remember.</summary>
public static class MemoryKind
{
    public const string Met = "met";
    public const string Talk = "talk";
    public const string Gift = "gift";
    public const string HeartChange = "hearts";
    public const string Relationship = "relationship";
    public const string Cutscene = "cutscene";
    public const string Quest = "quest";
    public const string Festival = "festival";
    public const string Note = "note";
}

/// <summary>One thing that happened between a villager and the farmer.</summary>
public sealed class MemoryEvent
{
    /// <summary>Days since the save began (spring 1 of year 1 is day 0). Used for ordering, ageing and rollback.</summary>
    public int Day { get; set; }

    /// <summary>The in-game date, such as "Summer 12, Year 1", for the villager file to stay readable.</summary>
    public string Date { get; set; } = "";

    /// <summary>The season in lower case, used to spot anniversaries.</summary>
    public string Season { get; set; } = "";

    /// <summary>Day of the month, 1 to 28.</summary>
    public int DayOfMonth { get; set; }

    /// <summary>One of <see cref="MemoryKind"/>.</summary>
    public string Kind { get; set; } = MemoryKind.Note;

    /// <summary>What happened, written from the villager's point of view.</summary>
    public string Text { get; set; } = "";

    /// <summary>1 (trivial) to 5 (a turning point). Turning points are kept for good.</summary>
    public int Importance { get; set; } = 2;

    /// <summary>Words that should bring this memory to mind: item names, places, people, festivals.</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>Whether the nightly summary has already folded this event in.</summary>
    public bool Summarized { get; set; }
}

/// <summary>A line the villager has already said to the farmer.</summary>
public sealed class SaidLine
{
    public int Day { get; set; }
    public string Text { get; set; } = "";

    /// <summary>
    /// What the line was about, in a few words the writer supplied, or empty if unknown. It is
    /// how a villager stays off a subject they have already raised, and how they come back to one.
    /// </summary>
    public string Topic { get; set; } = "";

    /// <summary>Whether this line was itself the villager coming back to something said earlier.</summary>
    public bool IsFollowUp { get; set; }

    /// <summary>The day the villager came back to this line, or -1 if they haven't.</summary>
    public int FollowedUpDay { get; set; } = -1;
}

/// <summary>
/// What a villager says on being handed one particular item. It is written once and said again
/// whenever the farmer brings the same thing during the rest of that season.
/// </summary>
public sealed class GiftReaction
{
    /// <summary>The game's id for the item, such as "(O)260".</summary>
    public string ItemId { get; set; } = "";

    /// <summary>The item's name, so the memory file stays readable.</summary>
    public string ItemName { get; set; } = "";

    /// <summary>Whether this is what they say when the item is a birthday present.</summary>
    public bool Birthday { get; set; }

    /// <summary>The season it was written in, in lower case. It is only reused within that season.</summary>
    public string Season { get; set; } = "";

    /// <summary>The year it was written in.</summary>
    public int Year { get; set; }

    /// <summary>
    /// Where the villager stood with the farmer when it was written, such as "friendly" or
    /// "married". Once that changes the reaction no longer fits and a new one is written.
    /// </summary>
    public string Relationship { get; set; } = "";

    /// <summary>The portrait to show: neutral, happy, sad, angry or love.</summary>
    public string Mood { get; set; } = "neutral";

    /// <summary>The words, one entry per dialogue box.</summary>
    public List<string> Boxes { get; set; } = new();
}

/// <summary>Everything one villager remembers about the farmer in one save.</summary>
public sealed class VillagerMemory
{
    /// <summary>File format version, in case the shape changes later.</summary>
    public int Version { get; set; } = 1;

    public string Name { get; set; } = "";

    /// <summary>The villager's running impression of the farmer, rewritten each night.</summary>
    public string Summary { get; set; } = "";

    /// <summary>The last day whose events are reflected in <see cref="Summary"/>.</summary>
    public int SummaryThroughDay { get; set; } = -1;

    /// <summary>Remembered events, oldest first.</summary>
    public List<MemoryEvent> Events { get; set; } = new();

    /// <summary>The most recent lines the villager has said, oldest first.</summary>
    public List<SaidLine> RecentLines { get; set; } = new();

    /// <summary>Reactions to gifts written this season, kept so they can be said again.</summary>
    public List<GiftReaction> GiftReactions { get; set; } = new();
}

/// <summary>Things the whole town knows: the farmer's milestones and changes around the valley.</summary>
public sealed class TownMemory
{
    public int Version { get; set; } = 1;

    /// <summary>Town news, oldest first.</summary>
    public List<MemoryEvent> News { get; set; } = new();

    /// <summary>Internal flags for news already recorded, so nothing is announced twice.</summary>
    public List<string> SeenFlags { get; set; } = new();
}
