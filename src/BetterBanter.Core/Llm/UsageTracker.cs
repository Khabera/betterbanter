using System.Globalization;

namespace BetterBanter.Core.Llm;

/// <summary>
/// Adds up token use and estimates what it cost, so the player can see what the mod is spending.
/// Thread-safe: replies arrive on background threads.
/// </summary>
public sealed class UsageTracker
{
    /// <summary>
    /// List prices in US dollars per million tokens: input, output, cache write (5 minute),
    /// cache write (1 hour), cache read.
    /// These were current when the mod was written and are only used for the estimate shown to
    /// the player. Check https://platform.claude.com/docs/en/about-claude/pricing for today's prices.
    /// </summary>
    private static readonly Dictionary<string, (double Input, double Output, double CacheWrite, double CacheWriteHour, double CacheRead)> Prices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["claude-opus-5-5"] = (4.00, 20.00, 5.00, 8.00, 0.20),
        ["claude-sonnet-5-5"] = (2.00, 10.00, 2.50, 4.00, 0.10),
        ["claude-haiku-5-5"] = (0.10, 0.50, 0.125, 0.20, 0.01)
    };

    private readonly object gate = new();
    private long requests;
    private long failures;
    private long inputTokens;
    private long outputTokens;
    private long cacheWriteTokens;
    private long cacheReadTokens;
    private double estimatedCost;
    private bool costKnown = true;

    /// <summary>Record one finished request.</summary>
    public void Record(LlmResponse response, string requestedModel)
    {
        lock (this.gate)
        {
            this.requests++;
            if (!response.IsOk)
                this.failures++;

            LlmUsage usage = response.Usage;
            this.inputTokens += usage.InputTokens;
            this.outputTokens += usage.OutputTokens;
            this.cacheWriteTokens += usage.CacheWriteTokens;
            this.cacheReadTokens += usage.CacheReadTokens;

            string model = string.IsNullOrWhiteSpace(response.Model) ? requestedModel : response.Model;
            if (TryGetPrice(model, out var price))
            {
                this.estimatedCost +=
                    usage.InputTokens * price.Input / 1_000_000 +
                    usage.OutputTokens * price.Output / 1_000_000 +
                    (usage.CacheWriteTokens - usage.CacheWriteHourTokens) * price.CacheWrite / 1_000_000 +
                    usage.CacheWriteHourTokens * price.CacheWriteHour / 1_000_000 +
                    usage.CacheReadTokens * price.CacheRead / 1_000_000;
            }
            else if (usage.InputTokens + usage.OutputTokens > 0)
            {
                this.costKnown = false;
            }
        }
    }

    /// <summary>The number of requests recorded so far.</summary>
    public long Requests
    {
        get { lock (this.gate) return this.requests; }
    }

    /// <summary>A one-paragraph report for the SMAPI console.</summary>
    public string Describe()
    {
        lock (this.gate)
        {
            long totalInput = this.inputTokens + this.cacheWriteTokens + this.cacheReadTokens;
            string cached = totalInput > 0
                ? (100.0 * this.cacheReadTokens / totalInput).ToString("0", CultureInfo.InvariantCulture) + "%"
                : "0%";
            string cost = this.costKnown
                ? "about $" + this.estimatedCost.ToString("0.000", CultureInfo.InvariantCulture)
                : "at least $" + this.estimatedCost.ToString("0.000", CultureInfo.InvariantCulture) + " (some requests used a model with no known price)";

            return $"{this.requests} requests this session ({this.failures} failed). "
                + $"Input tokens: {totalInput:N0}, of which {cached} came from the prompt cache and {this.cacheWriteTokens:N0} were written to it. "
                + $"Output tokens: {this.outputTokens:N0}. Estimated cost: {cost} at list prices.";
        }
    }

    private static bool TryGetPrice(string model, out (double Input, double Output, double CacheWrite, double CacheWriteHour, double CacheRead) price)
    {
        if (Prices.TryGetValue(model, out price))
            return true;

        // a dated or suffixed variant of a known model
        foreach (var pair in Prices)
        {
            if (model.StartsWith(pair.Key, StringComparison.OrdinalIgnoreCase))
            {
                price = pair.Value;
                return true;
            }
        }
        price = default;
        return false;
    }
}
