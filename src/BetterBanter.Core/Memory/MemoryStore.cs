using System.Text.Encodings.Web;
using System.Text.Json;

namespace BetterBanter.Core.Memory;

/// <summary>
/// Holds every villager's memory for the loaded save and reads and writes it as one JSON file
/// per villager.
///
/// The game only saves overnight, so a day the player abandons never happened. To stay in step
/// with that, memories are kept in RAM during the day and written to disk only when the game
/// saves. A save always opens on the morning of a day that hasn't been played yet, so on load
/// anything dated on or after that day is dropped. That also keeps a restored backup save
/// consistent with what its villagers should remember.
///
/// This class is not thread-safe. The mod only touches it from the game's main thread.
/// </summary>
public sealed class MemoryStore
{
    /// <summary>How many lines a villager remembers having said.</summary>
    public const int MaxRecentLines = 30;

    /// <summary>How many already-summarized everyday events are kept per villager.</summary>
    public const int MaxRoutineEvents = 30;

    /// <summary>How many turning points are kept per villager.</summary>
    public const int MaxKeyEvents = 40;

    /// <summary>How many town news items are kept.</summary>
    public const int MaxTownNews = 60;

    /// <summary>How many gift reactions are kept for one villager.</summary>
    public const int MaxGiftReactions = 40;

    private const string TownFileName = "_town.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // keep apostrophes and accented letters readable in the files instead of \u escapes
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Dictionary<string, VillagerMemory> villagers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the whole town knows.</summary>
    public TownMemory Town { get; private set; } = new();

    /// <summary>The names of every villager with a memory record.</summary>
    public IEnumerable<string> Names => this.villagers.Keys;

    /// <summary>Get a villager's memory, creating an empty one if needed.</summary>
    public VillagerMemory Get(string name)
    {
        if (!this.villagers.TryGetValue(name, out VillagerMemory? memory))
        {
            memory = new VillagerMemory { Name = name };
            this.villagers[name] = memory;
        }
        return memory;
    }

    /// <summary>Whether a villager has a memory record yet.</summary>
    public bool Has(string name) => this.villagers.ContainsKey(name);

    /// <summary>Record something that happened between a villager and the farmer.</summary>
    public void Remember(string name, MemoryEvent memoryEvent)
    {
        this.Get(name).Events.Add(memoryEvent);
    }

    /// <summary>Record a line the villager said, so it isn't repeated.</summary>
    /// <param name="name">The villager.</param>
    /// <param name="day">The day it was said, as days since the save began.</param>
    /// <param name="text">The words.</param>
    /// <param name="topic">What the line was about, in a few words, or empty.</param>
    /// <param name="isFollowUp">Whether the line came back to something the villager said earlier.</param>
    public SaidLine RememberLine(string name, int day, string text, string topic = "", bool isFollowUp = false)
    {
        VillagerMemory memory = this.Get(name);
        var line = new SaidLine { Day = day, Text = text, Topic = Topics.Clean(topic), IsFollowUp = isFollowUp };
        memory.RecentLines.Add(line);
        if (memory.RecentLines.Count > MaxRecentLines)
            memory.RecentLines.RemoveRange(0, memory.RecentLines.Count - MaxRecentLines);
        return line;
    }

    /// <summary>
    /// Note that a villager has come back to something they said earlier, so that the same
    /// thread isn't picked up a second time.
    /// </summary>
    /// <param name="name">The villager.</param>
    /// <param name="earlier">The line that was followed up.</param>
    /// <param name="day">The day the villager came back to it.</param>
    public void MarkFollowedUp(string name, SaidLine earlier, int day)
    {
        if (!this.villagers.TryGetValue(name, out VillagerMemory? memory))
            return;

        foreach (SaidLine line in memory.RecentLines)
        {
            if (line.Day == earlier.Day && string.Equals(line.Text, earlier.Text, StringComparison.Ordinal))
                line.FollowedUpDay = day;
        }
    }

    /// <summary>
    /// Find the reaction a villager already has for an item, if it can still be used: it must
    /// have been written this season and while the two stood where they stand now.
    /// </summary>
    /// <param name="name">The villager.</param>
    /// <param name="itemId">The game's id for the item.</param>
    /// <param name="itemName">
    /// The item's name as the game shows it. Some items share an id and differ only by name,
    /// such as wine made from different fruit, and a reaction may name what it was written for.
    /// </param>
    /// <param name="birthday">Whether the gift is a birthday present.</param>
    /// <param name="season">The current season.</param>
    /// <param name="year">The current year.</param>
    /// <param name="relationship">Where the villager stands with the farmer now.</param>
    public GiftReaction? FindGiftReaction(string name, string itemId, string itemName, bool birthday, string season, int year, string relationship)
    {
        if (!this.villagers.TryGetValue(name, out VillagerMemory? memory))
            return null;

        return memory.GiftReactions.FirstOrDefault(reaction =>
            IsFor(reaction, itemId, itemName, birthday)
            && IsFrom(reaction, season, year)
            && string.Equals(reaction.Relationship, relationship, StringComparison.OrdinalIgnoreCase)
            && reaction.Boxes.Count > 0);
    }

    /// <summary>
    /// Keep a newly written reaction. It takes the place of an earlier one for the same item,
    /// and reactions left over from other seasons are dropped, since they can't be used again.
    /// </summary>
    public void RememberGiftReaction(string name, GiftReaction reaction)
    {
        VillagerMemory memory = this.Get(name);
        memory.GiftReactions.RemoveAll(old => IsFor(old, reaction.ItemId, reaction.ItemName, reaction.Birthday) || !IsFrom(old, reaction.Season, reaction.Year));
        memory.GiftReactions.Add(reaction);
        if (memory.GiftReactions.Count > MaxGiftReactions)
            memory.GiftReactions.RemoveRange(0, memory.GiftReactions.Count - MaxGiftReactions);
    }

    /// <summary>
    /// Record a piece of town news once. Returns false if this flag was already recorded.
    /// </summary>
    public bool RememberTownNews(string flag, MemoryEvent news)
    {
        if (this.Town.SeenFlags.Contains(flag))
            return false;

        this.Town.SeenFlags.Add(flag);
        this.Town.News.Add(news);
        if (this.Town.News.Count > MaxTownNews)
            this.Town.News.RemoveRange(0, this.Town.News.Count - MaxTownNews);
        return true;
    }

    /// <summary>Mark a town flag as seen without announcing it, for things that were already true when the mod was installed.</summary>
    public void MarkTownFlagSeen(string flag)
    {
        if (!this.Town.SeenFlags.Contains(flag))
            this.Town.SeenFlags.Add(flag);
    }

    /// <summary>The events a villager's nightly summary hasn't covered yet, up to and including a day.</summary>
    public List<MemoryEvent> GetUnsummarized(string name, int throughDay)
    {
        return this.Get(name).Events
            .Where(e => !e.Summarized && e.Day <= throughDay)
            .ToList();
    }

    /// <summary>Store a new nightly summary and mark the events it covers.</summary>
    public void ApplySummary(string name, string summary, int throughDay)
    {
        VillagerMemory memory = this.Get(name);
        memory.Summary = summary.Trim();
        memory.SummaryThroughDay = Math.Max(memory.SummaryThroughDay, throughDay);
        foreach (MemoryEvent memoryEvent in memory.Events)
        {
            if (memoryEvent.Day <= throughDay)
                memoryEvent.Summarized = true;
        }
        Prune(memory);
    }

    /// <summary>
    /// Drop old everyday events once the summary has absorbed them. Turning points
    /// (importance 4 and up) and anything not yet summarized are kept.
    /// </summary>
    public static void Prune(VillagerMemory memory)
    {
        var routine = memory.Events.Where(e => e.Summarized && e.Importance < 4).ToList();
        var key = memory.Events.Where(e => e.Summarized && e.Importance >= 4).ToList();

        var drop = new HashSet<MemoryEvent>();
        if (routine.Count > MaxRoutineEvents)
            drop.UnionWith(routine.Take(routine.Count - MaxRoutineEvents));
        if (key.Count > MaxKeyEvents)
            drop.UnionWith(key.Take(key.Count - MaxKeyEvents));

        if (drop.Count > 0)
            memory.Events.RemoveAll(drop.Contains);
    }

    /// <summary>
    /// Wipe one villager's memory of the farmer, keeping the record so the empty state is saved.
    /// </summary>
    public void Forget(string name)
    {
        VillagerMemory memory = this.Get(name);
        memory.Summary = "";
        memory.SummaryThroughDay = -1;
        memory.Events.Clear();
        memory.RecentLines.Clear();
        memory.GiftReactions.Clear();
    }

    /// <summary>Forget everything. Used when returning to the title screen.</summary>
    public void Clear()
    {
        this.villagers.Clear();
        this.Town = new TownMemory();
    }

    /// <summary>
    /// Load a save's memories from a folder, dropping anything dated on or after the save's current day.
    /// </summary>
    /// <param name="folder">The folder holding this save's memory files.</param>
    /// <param name="currentDay">The day the loaded save opens on (days since the save began). Nothing on this day has happened yet.</param>
    /// <param name="onError">Called with a message when a file can't be read. The file is skipped.</param>
    public void Load(string folder, int currentDay, Action<string>? onError = null)
    {
        this.Clear();
        if (!Directory.Exists(folder))
            return;

        foreach (string path in Directory.GetFiles(folder, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            string fileName = Path.GetFileName(path);
            try
            {
                string json = File.ReadAllText(path);
                if (fileName.Equals(TownFileName, StringComparison.OrdinalIgnoreCase))
                {
                    TownMemory? town = JsonSerializer.Deserialize<TownMemory>(json, JsonOptions);
                    if (town != null)
                    {
                        town.News.RemoveAll(e => e.Day >= currentDay);
                        this.Town = town;
                    }
                    continue;
                }

                VillagerMemory? memory = JsonSerializer.Deserialize<VillagerMemory>(json, JsonOptions);
                if (memory == null || string.IsNullOrWhiteSpace(memory.Name))
                    continue;

                RollBack(memory, currentDay);
                this.villagers[memory.Name] = memory;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                onError?.Invoke($"Couldn't read memory file '{fileName}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Write every villager's memory to a folder, leaving out anything dated after
    /// <paramref name="throughDay"/> so that a day in progress is never written.
    /// </summary>
    public void Save(string folder, int throughDay)
    {
        Directory.CreateDirectory(folder);
        foreach (VillagerMemory memory in this.villagers.Values)
            WriteVillager(folder, memory, throughDay);

        var town = new TownMemory
        {
            Version = this.Town.Version,
            News = this.Town.News.Where(e => e.Day <= throughDay).ToList(),
            SeenFlags = this.Town.SeenFlags.ToList()
        };
        WriteAtomically(Path.Combine(folder, TownFileName), JsonSerializer.Serialize(town, JsonOptions));
    }

    /// <summary>Write one villager's memory, leaving out anything dated after <paramref name="throughDay"/>.</summary>
    public void SaveVillager(string folder, string name, int throughDay)
    {
        if (!this.villagers.TryGetValue(name, out VillagerMemory? memory))
            return;
        Directory.CreateDirectory(folder);
        WriteVillager(folder, memory, throughDay);
    }

    /// <summary>A file-system-safe file name for a villager.</summary>
    public static string FileNameFor(string villagerName)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = new(villagerName.Select(c => invalid.Contains(c) || c == '.' ? '_' : c).ToArray());
        return safe + ".json";
    }

    private static bool IsFor(GiftReaction reaction, string itemId, string itemName, bool birthday)
    {
        return reaction.Birthday == birthday
            && string.Equals(reaction.ItemId, itemId, StringComparison.Ordinal)
            && string.Equals(reaction.ItemName, itemName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFrom(GiftReaction reaction, string season, int year)
    {
        return reaction.Year == year && string.Equals(reaction.Season, season, StringComparison.OrdinalIgnoreCase);
    }

    private static void RollBack(VillagerMemory memory, int currentDay)
    {
        memory.Events.RemoveAll(e => e.Day >= currentDay);
        memory.RecentLines.RemoveAll(l => l.Day >= currentDay);
        foreach (SaidLine line in memory.RecentLines)
        {
            // the conversation that came back to this line hasn't happened in this save
            if (line.FollowedUpDay >= currentDay)
                line.FollowedUpDay = -1;
        }
        if (memory.SummaryThroughDay >= currentDay)
        {
            // The summary describes days this save hasn't reached. The text can't be un-written,
            // so wind the marker back; the next nightly pass rewrites it from what remains.
            memory.SummaryThroughDay = currentDay - 1;
        }
    }

    private static void WriteVillager(string folder, VillagerMemory memory, int throughDay)
    {
        var snapshot = new VillagerMemory
        {
            Version = memory.Version,
            Name = memory.Name,
            Summary = memory.Summary,
            SummaryThroughDay = Math.Min(memory.SummaryThroughDay, throughDay),
            Events = memory.Events.Where(e => e.Day <= throughDay).ToList(),
            RecentLines = memory.RecentLines.Where(l => l.Day <= throughDay).ToList(),

            // A reaction isn't a memory of a day, only a line kept for reuse, and the season and
            // standing it was written for are checked each time it is used. It is safe to keep
            // whichever day it came from.
            GiftReactions = memory.GiftReactions.ToList()
        };
        WriteAtomically(Path.Combine(folder, FileNameFor(memory.Name)), JsonSerializer.Serialize(snapshot, JsonOptions));
    }

    /// <summary>Write to a temporary file and swap it in, so a crash mid-write can't corrupt a memory file.</summary>
    private static void WriteAtomically(string path, string contents)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, contents);
        File.Move(temp, path, overwrite: true);
    }
}
