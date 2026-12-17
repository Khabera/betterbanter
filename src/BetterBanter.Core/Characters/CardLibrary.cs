using System.Text.Json;

namespace BetterBanter.Core.Characters;

/// <summary>
/// The set of personality cards, loaded from every <c>*.json</c> file in a folder. Each file
/// holds a JSON array of cards, so villagers can be grouped however is convenient and a card
/// for a modded villager can be added by dropping in another file.
/// </summary>
public sealed class CardLibrary
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly Dictionary<string, CharacterCard> cards = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The number of cards loaded.</summary>
    public int Count => this.cards.Count;

    /// <summary>The names of every villager with a card.</summary>
    public IEnumerable<string> Names => this.cards.Keys.OrderBy(n => n, StringComparer.Ordinal);

    /// <summary>Load every card file in a folder. Later files override earlier ones for the same villager.</summary>
    /// <param name="folder">The folder to read.</param>
    /// <param name="onError">Called with a message for each file that can't be read. That file is skipped.</param>
    public static CardLibrary LoadFolder(string folder, Action<string>? onError = null)
    {
        var library = new CardLibrary();
        if (!Directory.Exists(folder))
        {
            onError?.Invoke($"The card folder '{folder}' doesn't exist.");
            return library;
        }

        foreach (string path in Directory.GetFiles(folder, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            try
            {
                library.AddFromJson(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                onError?.Invoke($"Couldn't read card file '{Path.GetFileName(path)}': {ex.Message}");
            }
        }
        return library;
    }

    /// <summary>Add the cards in a JSON array.</summary>
    public void AddFromJson(string json)
    {
        List<CharacterCard>? loaded = JsonSerializer.Deserialize<List<CharacterCard>>(json, JsonOptions);
        if (loaded == null)
            return;

        foreach (CharacterCard card in loaded)
            this.Add(card);
    }

    /// <summary>Add or replace one card.</summary>
    public void Add(CharacterCard card)
    {
        if (!string.IsNullOrWhiteSpace(card.Name))
            this.cards[card.Name.Trim()] = card;
    }

    /// <summary>Get a villager's card.</summary>
    public bool TryGet(string name, out CharacterCard card)
    {
        if (this.cards.TryGetValue(name, out CharacterCard? found))
        {
            card = found;
            return true;
        }
        card = new CharacterCard();
        return false;
    }

    /// <summary>
    /// A bare-bones card for a villager nobody has written one for, such as one added by another
    /// mod. The game's own sample lines then carry the voice.
    /// </summary>
    public static CharacterCard Generic(string name, string description)
    {
        return new CharacterCard
        {
            Name = name,
            Role = description,
            Voice = "Follow the sample lines closely. They are the only guide to how this villager talks."
        };
    }
}
