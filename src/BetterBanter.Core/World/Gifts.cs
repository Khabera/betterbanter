namespace BetterBanter.Core.World;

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

/// <summary>
/// The dialogue keys the game looks through for a villager's reaction to a gift, in the game's
/// own order. Since Stardew Valley 1.6.9 a line can be written for a taste as well as for an
/// item or a kind of item, such as "AcceptGift_Positive_book_item".
/// </summary>
public static class GiftKeys
{
    /// <summary>The start of the keys for a gift on an ordinary day.</summary>
    public const string Accept = "AcceptGift_";

    /// <summary>The start of the keys for a gift on the villager's birthday.</summary>
    public const string AcceptBirthday = "AcceptBirthdayGift_";

    /// <summary>The start of the keys the game looks up for a reaction to a gift.</summary>
    public static string Prefix(bool birthday)
    {
        return birthday ? AcceptBirthday : Accept;
    }

    /// <summary>
    /// The words the game puts in a key for a taste: the exact one first, then the broad one it
    /// falls back to. A gift the villager has no feelings about falls back to the pleased line.
    /// </summary>
    public static string[] TasteWords(string taste)
    {
        return taste switch
        {
            GiftTaste.Love => new[] { "Loved", "Positive" },
            GiftTaste.Like => new[] { "Liked", "Positive" },
            GiftTaste.Dislike => new[] { "Disliked", "Negative" },
            GiftTaste.Hate => new[] { "Hated", "Negative" },
            _ => new[] { "Neutral", "Positive" }
        };
    }

    /// <summary>
    /// The keys under which a line may be written for this item in particular, or for one of the
    /// kinds of thing it is. A villager who has one of these has something of their own to say
    /// about the gift.
    /// </summary>
    /// <param name="prefix">One of <see cref="Accept"/> or <see cref="AcceptBirthday"/>, or another prefix that takes no taste.</param>
    /// <param name="qualifiedItemId">The item's id, such as "(O)74".</param>
    /// <param name="contextTags">The item's context tags, such as "book_item".</param>
    /// <param name="taste">One of <see cref="GiftTaste"/>, or null for keys that are not split by taste.</param>
    public static IEnumerable<string> ForItem(string prefix, string qualifiedItemId, IEnumerable<string> contextTags, string? taste = null)
    {
        yield return prefix + qualifiedItemId;

        List<string> tags = contextTags.Where(tag => !string.IsNullOrWhiteSpace(tag)).ToList();
        if (taste != null)
        {
            string[] words = TasteWords(taste);
            foreach (string tag in tags)
            {
                foreach (string word in words)
                    yield return prefix + word + "_" + tag;
            }
        }

        foreach (string tag in tags)
            yield return prefix + tag;
    }

    /// <summary>
    /// The keys for what a villager says about any gift they feel this way about, when nothing
    /// is written for the item itself.
    /// </summary>
    public static IEnumerable<string> ForTaste(string prefix, string taste)
    {
        foreach (string word in TasteWords(taste))
            yield return prefix + word;

        yield return prefix.TrimEnd('_');
    }
}
