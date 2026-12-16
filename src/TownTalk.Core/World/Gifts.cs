namespace TownTalk.Core.World;

/// <summary>How much a villager likes being given an item.</summary>
public static class GiftTaste
{
    public const string Love = "love";
    public const string Like = "like";
    public const string Neutral = "neutral";
    public const string Dislike = "dislike";
    public const string Hate = "hate";
}

/// <summary>The item the farmer is handing over, as the writer needs to know it.</summary>
public sealed class GiftInfo
{
    /// <summary>The game's id for the item, such as "(O)260". Reactions are kept per item.</summary>
    public string ItemId { get; set; } = "";

    /// <summary>The item's name as the game shows it.</summary>
    public string Name { get; set; } = "";

    /// <summary>The game's one-line description of the item, or empty.</summary>
    public string Description { get; set; } = "";

    /// <summary>The kind of thing it is, such as "Vegetable" or "Mineral", or empty.</summary>
    public string Category { get; set; } = "";

    /// <summary>One of <see cref="GiftTaste"/>.</summary>
    public string Taste { get; set; } = GiftTaste.Neutral;

    /// <summary>
    /// What the game itself would have the villager say for a gift they feel this way about,
    /// cleaned of its markup, or empty. It shows the writer how strongly this villager reacts.
    /// </summary>
    public string StockLine { get; set; } = "";
}

/// <summary>
/// The facts that decide whether the game would accept a gift from the farmer right now. The
/// mod fills this in from the game; the decision itself is plain logic so it can be tested.
/// </summary>
public sealed class GiftOpportunity
{
    /// <summary>Whether this villager takes gifts at all.</summary>
    public bool VillagerTakesGifts { get; set; }

    /// <summary>Whether the item is something that can be given as an ordinary gift.</summary>
    public bool ItemCanBeGifted { get; set; }

    /// <summary>Whether the farmer and the villager have met.</summary>
    public bool HasMet { get; set; }

    /// <summary>Whether they are divorced. A divorced villager refuses gifts.</summary>
    public bool Divorced { get; set; }

    /// <summary>Gifts the farmer has already given this villager today.</summary>
    public int GiftsToday { get; set; }

    /// <summary>Gifts the farmer has already given this villager this week.</summary>
    public int GiftsThisWeek { get; set; }

    /// <summary>Whether the villager is the farmer's spouse or roommate, who has no weekly limit.</summary>
    public bool IsSpouse { get; set; }

    /// <summary>Whether today is the villager's birthday, when the weekly limit doesn't apply.</summary>
    public bool IsBirthday { get; set; }

    /// <summary>Whether the item is one the game exempts from both limits (Stardrop Tea).</summary>
    public bool IgnoresLimits { get; set; }
}

/// <summary>The game's rules for when a villager will take a gift.</summary>
public static class GiftRules
{
    /// <summary>How many gifts a villager takes in a day.</summary>
    public const int PerDay = 1;

    /// <summary>How many gifts a villager takes in a week.</summary>
    public const int PerWeek = 2;

    /// <summary>
    /// Whether the game would accept the gift. A reaction is only worth preparing when it would:
    /// once today's gift or the week's two have been given, nothing is written.
    /// </summary>
    public static bool IsPossible(GiftOpportunity opportunity)
    {
        if (!opportunity.VillagerTakesGifts || !opportunity.ItemCanBeGifted || !opportunity.HasMet || opportunity.Divorced)
            return false;
        if (opportunity.IgnoresLimits)
            return true;
        if (opportunity.GiftsToday >= PerDay)
            return false;

        return opportunity.GiftsThisWeek < PerWeek || opportunity.IsSpouse || opportunity.IsBirthday;
    }
}
