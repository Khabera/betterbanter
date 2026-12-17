using System.Text.Json;

namespace BetterBanter.Core.Story;

/// <summary>The storylines the game tells itself about one villager, which the director must leave alone.</summary>
public sealed class ReservedArc
{
    /// <summary>The villager's internal name.</summary>
    public string Name { get; set; } = "";

    /// <summary>The subjects that are the game's to tell, each as a short phrase the director is shown.</summary>
    public List<string> Topics { get; set; } = new();

    /// <summary>
    /// Words that reliably give one of those subjects away. A cue for anyone that uses one is
    /// left out. Keep this to phrases with no innocent use.
    /// </summary>
    public List<string> Guard { get; set; } = new();
}

/// <summary>
/// What is off limits to the story director: the storylines Stardew Valley moves forward
/// through its own cutscenes as the farmer grows close to people. A current must never start,
/// advance, settle or contradict one of them.
///
/// The list lives in <c>assets/story/reserved.json</c>, written by hand from the game's canon
/// in this project's own words, in the same spirit as the personality cards. An entry for a
/// villager added by another mod is one more object in that file.
/// </summary>
public sealed class ReservedArcs
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>The name of the entry that holds what is off limits whoever the cue is for.</summary>
    public const string Everyone = "Everyone";

    private readonly Dictionary<string, ReservedArc> arcs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The subjects that are off limits whoever the cue is for.</summary>
    public IReadOnlyList<string> ForEveryone => this.TopicsFor(Everyone);

    /// <summary>How many villagers have an entry.</summary>
    public int Count => this.arcs.Count;

    /// <summary>Every giveaway word across all villagers.</summary>
    public IEnumerable<string> AllGuardTerms => this.arcs.Values.SelectMany(arc => arc.Guard).Where(term => !string.IsNullOrWhiteSpace(term));

    /// <summary>Load the list from a file. A missing or unreadable file leaves the list empty.</summary>
    /// <param name="path">The file to read.</param>
    /// <param name="onError">Called with a message if the file can't be read.</param>
    public static ReservedArcs LoadFile(string path, Action<string>? onError = null)
    {
        var reserved = new ReservedArcs();
        if (!File.Exists(path))
        {
            onError?.Invoke($"The list of storylines the director must leave alone ('{path}') is missing.");
            return reserved;
        }

        try
        {
            reserved.AddFromJson(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            onError?.Invoke($"Couldn't read '{Path.GetFileName(path)}': {ex.Message}");
        }
        return reserved;
    }

    /// <summary>Add the entries in a JSON array.</summary>
    public void AddFromJson(string json)
    {
        List<ReservedArc>? loaded = JsonSerializer.Deserialize<List<ReservedArc>>(json, JsonOptions);
        if (loaded == null)
            return;

        foreach (ReservedArc arc in loaded)
        {
            if (!string.IsNullOrWhiteSpace(arc.Name))
                this.arcs[arc.Name.Trim()] = arc;
        }
    }

    /// <summary>The subjects that are the game's to tell about a villager.</summary>
    public IReadOnlyList<string> TopicsFor(string name)
    {
        return this.arcs.TryGetValue(name, out ReservedArc? arc) ? arc.Topics : Array.Empty<string>();
    }
}
