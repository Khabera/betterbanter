namespace BetterBanter.Core.Characters;

/// <summary>
/// A villager's personality card: everything the writer needs to know about who this person is
/// and how they talk. Cards are written by hand from the game's canon and live in
/// <c>assets/cards/*.json</c>. Facts the game already knows (birthday, favorite gifts, sample
/// dialogue) are read from the game at runtime instead of being repeated here.
/// </summary>
public sealed class CharacterCard
{
    /// <summary>The villager's internal name, exactly as the game spells it (for example "Abigail").</summary>
    public string Name { get; set; } = "";

    /// <summary>Who they are, in a sentence or two.</summary>
    public string Role { get; set; } = "";

    /// <summary>Their temperament and what drives them.</summary>
    public string Personality { get; set; } = "";

    /// <summary>How they talk: rhythm, vocabulary, habits. The game's own lines carry most of this.</summary>
    public string Voice { get; set; } = "";

    /// <summary>Home, family, work and routine.</summary>
    public List<string> Life { get; set; } = new();

    /// <summary>What they care about and bring up unprompted.</summary>
    public List<string> Interests { get; set; } = new();

    /// <summary>Other villagers and how this one relates to them. Key is the other villager's name.</summary>
    public Dictionary<string, string> People { get; set; } = new();

    /// <summary>How they act toward the farmer at each stage of the relationship.</summary>
    public ClosenessNotes Closeness { get; set; } = new();

    /// <summary>Things this villager would not say or do.</summary>
    public List<string> Never { get; set; } = new();

    /// <summary>Things they keep to themselves until the farmer has earned enough trust.</summary>
    public List<Secret> Secrets { get; set; } = new();

    /// <summary>
    /// The first in-game year this villager is around to talk to. Kent, for example, is away
    /// until year 2. Defaults to 1.
    /// </summary>
    public int FromYear { get; set; } = 1;
}

/// <summary>Notes on how a villager treats the farmer as the relationship deepens.</summary>
public sealed class ClosenessNotes
{
    /// <summary>0 to 2 hearts.</summary>
    public string Early { get; set; } = "";

    /// <summary>3 to 6 hearts.</summary>
    public string Friend { get; set; } = "";

    /// <summary>7 hearts and above.</summary>
    public string Close { get; set; } = "";

    /// <summary>Dating, engaged or married. Empty for villagers who can't be romanced.</summary>
    public string Partner { get; set; } = "";
}

/// <summary>Something a villager won't talk about until a given heart level.</summary>
public sealed class Secret
{
    /// <summary>The heart level at which the villager will talk about this.</summary>
    public int MinHearts { get; set; }

    /// <summary>A short label, shown to the writer while the secret is still locked so it knows what to steer around.</summary>
    public string Topic { get; set; } = "";

    /// <summary>The full detail, shown to the writer only once unlocked.</summary>
    public string Detail { get; set; } = "";

    /// <summary>
    /// Words that give the secret away. While the secret is locked, a generated line containing
    /// any of these is thrown out. Leave empty when no word reliably signals a leak.
    /// </summary>
    public List<string> Guard { get; set; } = new();
}

/// <summary>Facts about a villager that the mod reads from the game's own data at runtime.</summary>
public sealed class VillagerFacts
{
    public string DisplayName { get; set; } = "";

    /// <summary>For example "Fall 13". Empty if the villager has no birthday.</summary>
    public string Birthday { get; set; } = "";

    /// <summary>Display names of a few items the villager loves, from the game's gift taste data.</summary>
    public List<string> Loves { get; set; } = new();

    /// <summary>Whether the farmer could ever date or marry this villager.</summary>
    public bool Romanceable { get; set; }
}
