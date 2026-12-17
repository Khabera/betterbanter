using StardewModdingAPI;
using StardewValley;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Prompting;

namespace BetterBanter.Framework;

/// <summary>
/// When a day ends, rewrites each villager's overall impression of the farmer to take in what
/// happened since the last one. The impression is what lets a villager carry a sense of the
/// farmer across seasons without the prompt growing with every event.
/// </summary>
internal sealed class NightlySummarizer
{
    /// <summary>The most impressions rewritten in one night, most eventful villagers first.</summary>
    private const int MaxPerNight = 12;

    /// <summary>The longest impression kept, in characters.</summary>
    private const int MaxSummaryLength = 1200;

    private readonly ModConfig config;
    private readonly IMonitor monitor;
    private readonly ILlmClient client;
    private readonly UsageTracker usage;
    private readonly MemoryStore store;
    private readonly CardLibrary cards;
    private readonly GameStateReader reader;
    private readonly Action<Action> runOnMainThread;
    private readonly Action<string> saveVillager;

    private int generation;

    /// <param name="saveVillager">Writes one villager's memory file, if the day's save has already been written.</param>
    public NightlySummarizer(ModConfig config, IMonitor monitor, ILlmClient client, UsageTracker usage, MemoryStore store, CardLibrary cards, GameStateReader reader, Action<Action> runOnMainThread, Action<string> saveVillager)
    {
        this.config = config;
        this.monitor = monitor;
        this.client = client;
        this.usage = usage;
        this.store = store;
        this.cards = cards;
        this.reader = reader;
        this.runOnMainThread = runOnMainThread;
        this.saveVillager = saveVillager;
    }

    /// <summary>Ignore any replies still on their way. Used when a save is opened or closed.</summary>
    public void Reset()
    {
        this.generation++;
    }

    /// <summary>Whether a villager has enough new to think about for their impression to be worth rewriting.</summary>
    public static bool ShouldSummarize(IReadOnlyCollection<MemoryEvent> fresh, int today)
    {
        if (fresh.Count == 0)
            return false;

        return fresh.Count >= 3
            || fresh.Any(e => e.Importance >= 3)
            || fresh.Sum(e => e.Importance) >= 4
            || today - fresh.Min(e => e.Day) >= 3;
    }

    /// <summary>Start rewriting impressions for the day that is ending. Called on the game's main thread.</summary>
    /// <param name="endingDay">The day that is ending, as days since the save began.</param>
    public void Start(int endingDay)
    {
        if (!this.config.Enabled || !this.config.NightlySummaries || !this.client.IsConfigured)
            return;

        string farmerName = string.IsNullOrWhiteSpace(Game1.player.Name) ? "the farmer" : Game1.player.Name;
        var jobs = new List<KeyValuePair<string, LlmRequest>>();
        var weights = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (string name in this.store.Names.ToList())
        {
            List<MemoryEvent> fresh = this.store.GetUnsummarized(name, endingDay);
            if (!ShouldSummarize(fresh, endingDay))
                continue;

            NPC? npc = Game1.getCharacterFromName(name);
            CharacterCard? card;
            if (!this.cards.TryGet(name, out card))
            {
                if (!this.config.TalkForVillagersWithoutCards || npc == null)
                    continue;
                card = this.reader.GenericCard(npc);
            }

            VillagerFacts facts = npc != null ? this.reader.ReadFacts(npc) : new VillagerFacts { DisplayName = name };
            jobs.Add(new KeyValuePair<string, LlmRequest>(name, PromptBuilder.BuildSummary(card, facts, this.store.Get(name), fresh, farmerName, endingDay)));
            weights[name] = fresh.Sum(e => e.Importance);
        }

        if (jobs.Count == 0)
            return;

        jobs = jobs.OrderByDescending(job => weights[job.Key]).Take(MaxPerNight).ToList();
        this.monitor.Log($"Rewriting {jobs.Count} villager impression(s) for the day that just ended.", LogLevel.Trace);

        int generation = this.generation;
        string model = this.config.SummaryModel;
        Task.Run(async () =>
        {
            // one after another: the night is long, and this keeps the load on the API light
            foreach (KeyValuePair<string, LlmRequest> job in jobs)
            {
                LlmResponse response;
                try
                {
                    response = await this.client.CompleteAsync(job.Value, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    response = new LlmResponse { Outcome = LlmOutcome.Unavailable, Error = ex.Message };
                }

                string name = job.Key;
                this.runOnMainThread(() => this.Apply(name, response, endingDay, generation, model));

                if (response.Outcome is LlmOutcome.AuthError or LlmOutcome.BadRequest or LlmOutcome.RateLimited)
                    break; // the rest would fail the same way; tomorrow night picks them up
            }
        });
    }

    private void Apply(string name, LlmResponse response, int endingDay, int generation, string model)
    {
        this.usage.Record(response, model);
        if (generation != this.generation)
            return; // the save was closed while the request was out

        if (!response.IsOk)
        {
            this.monitor.Log($"{name}'s impression wasn't rewritten tonight ({response.Outcome}: {response.Error}). The events are kept and tomorrow night will try again.", LogLevel.Trace);
            return;
        }

        string summary = Clean(response.Text);
        if (summary.Length == 0)
            return;

        if (this.config.LogPrompts)
            this.monitor.Log($"{name}'s impression of the farmer is now:\n{summary}", LogLevel.Debug);

        this.store.ApplySummary(name, summary, endingDay);
        this.saveVillager(name);
    }

    /// <summary>Tidy an impression before it is stored.</summary>
    internal static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        string summary = string.Join(" ", text.Replace("*", "").Replace("#", "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim())).Trim();
        if (summary.Length > MaxSummaryLength)
        {
            int cut = summary.LastIndexOf('.', MaxSummaryLength - 1);
            summary = cut > MaxSummaryLength / 2 ? summary[..(cut + 1)] : summary[..MaxSummaryLength];
        }
        return summary;
    }
}
