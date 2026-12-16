namespace TownTalk.Core.Llm;

/// <summary>One block of the system prompt.</summary>
public sealed class SystemBlock
{
    public SystemBlock(string text, bool cacheBreakpoint = false)
    {
        this.Text = text;
        this.CacheBreakpoint = cacheBreakpoint;
    }

    public string Text { get; }

    /// <summary>
    /// Whether to ask the API to cache the prompt up to the end of this block. Only set this on
    /// text that is identical across requests.
    /// </summary>
    public bool CacheBreakpoint { get; }
}

/// <summary>A request to a language model, independent of which backend serves it.</summary>
public sealed class LlmRequest
{
    /// <summary>
    /// What the request is for: "dialogue", "gift", "summary", or "plan" and "review" for the
    /// story director. It decides which model is used.
    /// </summary>
    public string Purpose { get; set; } = "dialogue";

    /// <summary>System prompt blocks, most stable first.</summary>
    public List<SystemBlock> System { get; set; } = new();

    /// <summary>The user turn: everything specific to this request.</summary>
    public string User { get; set; } = "";

    /// <summary>The cap on tokens the model may produce, including any thinking.</summary>
    public int MaxTokens { get; set; } = 3000;

    /// <summary>How much the model deliberates on this request. Empty uses the client's setting.</summary>
    public string Effort { get; set; } = "";

    /// <summary>
    /// A JSON schema the reply must follow, as JSON text. Empty asks for plain text. The API
    /// then sends back JSON that parses and matches the schema, unless the reply is declined or
    /// cut off by the token cap.
    /// </summary>
    public string JsonSchema { get; set; } = "";

    /// <summary>How long to wait for this reply, in seconds. Zero uses the client's setting.</summary>
    public int TimeoutSeconds { get; set; }
}

/// <summary>How a request ended.</summary>
public enum LlmOutcome
{
    /// <summary>The model answered.</summary>
    Ok,

    /// <summary>The model or a safety classifier declined to answer.</summary>
    Refused,

    /// <summary>The answer was cut off by the token cap.</summary>
    Truncated,

    /// <summary>The API key is missing, wrong or not allowed to use the model. Retrying won't help.</summary>
    AuthError,

    /// <summary>The request itself was rejected. Retrying the same request won't help.</summary>
    BadRequest,

    /// <summary>Rate limited or overloaded. Worth trying again later.</summary>
    RateLimited,

    /// <summary>A server error, network failure or timeout. Worth trying again later.</summary>
    Unavailable
}

/// <summary>Token counts for one request, as the API reports them.</summary>
public sealed class LlmUsage
{
    /// <summary>Input tokens billed at the full rate.</summary>
    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    /// <summary>Input tokens written to the prompt cache.</summary>
    public long CacheWriteTokens { get; set; }

    /// <summary>Input tokens read from the prompt cache.</summary>
    public long CacheReadTokens { get; set; }
}

/// <summary>The result of a request to a language model.</summary>
public sealed class LlmResponse
{
    public LlmOutcome Outcome { get; set; }

    /// <summary>The model's text, when <see cref="Outcome"/> is <see cref="LlmOutcome.Ok"/> or <see cref="LlmOutcome.Truncated"/>.</summary>
    public string Text { get; set; } = "";

    /// <summary>A human-readable reason when the request didn't succeed.</summary>
    public string Error { get; set; } = "";

    /// <summary>The model that actually answered, as reported by the API.</summary>
    public string Model { get; set; } = "";

    public LlmUsage Usage { get; set; } = new();

    /// <summary>How long the API asked us to wait before trying again, if it said.</summary>
    public TimeSpan? RetryAfter { get; set; }

    public bool IsOk => this.Outcome == LlmOutcome.Ok;
}

/// <summary>
/// A language model backend. The mod talks to models only through this interface, so another
/// backend (a local model, say) can be added without touching the rest of the mod.
/// </summary>
public interface ILlmClient
{
    /// <summary>Whether the client has what it needs (such as an API key) to make requests.</summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Send a request. Implementations never throw for API or network failures; they report
    /// them through <see cref="LlmResponse.Outcome"/>.
    /// </summary>
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken);
}
