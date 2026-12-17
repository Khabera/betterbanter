using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace BetterBanter.Core.Llm;

/// <summary>Settings for the Claude API backend.</summary>
public sealed class ClaudeOptions
{
    /// <summary>The API key. If empty, the ANTHROPIC_API_KEY environment variable is used.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>The model that writes dialogue.</summary>
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>The model that writes the nightly summaries.</summary>
    public string SummaryModel { get; set; } = "claude-opus-5-5";

    /// <summary>
    /// The model that writes reactions to gifts. These are short and reused, so a small fast
    /// model does. Leave empty to use <see cref="Model"/>.
    /// </summary>
    public string GiftModel { get; set; } = "claude-haiku-5-5";

    /// <summary>
    /// The model that plans a season's currents and looks the plan over at night. Leave empty
    /// to use <see cref="Model"/>.
    /// </summary>
    public string DirectorModel { get; set; } = "claude-opus-5-5";

    /// <summary>
    /// How much the model deliberates: low, medium, high, xhigh or max. This is the main control
    /// over reply time and cost. Leave empty to send no effort setting, for models that reject it.
    /// </summary>
    public string Effort { get; set; } = "low";

    /// <summary>
    /// Whether to let the API re-run a request on its recommended fallback model when a safety
    /// classifier declines it. Without this a declined request simply stops, and the villager
    /// keeps their stock line.
    /// </summary>
    public bool UseRefusalFallback { get; set; } = true;

    /// <summary>
    /// Whether blocks marked <see cref="CacheLife.OneHour"/> are really cached for an hour. When
    /// false they fall back to the API's five-minute cache, which is cheaper to write and is
    /// lost whenever more than five minutes pass between requests.
    /// </summary>
    public bool LongCache { get; set; } = true;

    /// <summary>The API endpoint. Only change this to route requests through a proxy.</summary>
    public string BaseUrl { get; set; } = "https://api.anthropic.com";

    /// <summary>How long to wait for a reply before giving up, in seconds. A request can ask for longer.</summary>
    public int TimeoutSeconds { get; set; } = 25;
}

/// <summary>
/// Calls the Claude Messages API over plain HTTPS.
///
/// The mod runs inside the game's .NET 6 process, where Anthropic's C# SDK and its dependencies
/// can't be loaded reliably, so this talks to the API directly with the HttpClient and JSON
/// support that ship with .NET. The request format follows the Messages API reference:
/// https://platform.claude.com/docs/en/api/messages
/// </summary>
public sealed class ClaudeClient : ILlmClient, IDisposable
{
    /// <summary>The API version this client was written against.</summary>
    public const string ApiVersion = "2026-10-21";

    /// <summary>The beta flag that enables server-side refusal fallbacks.</summary>
    public const string FallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>The most cache breakpoints the API accepts in one request.</summary>
    public const int MaxCacheBreakpoints = 4;

    private readonly ClaudeOptions options;
    private readonly HttpClient http;
    private readonly bool ownsHttp;

    public ClaudeClient(ClaudeOptions options, HttpMessageHandler? handler = null)
    {
        this.options = options;
        this.http = handler != null ? new HttpClient(handler) : new HttpClient();
        this.ownsHttp = true;

        // Each request sets its own time limit, since planning a season takes far longer than
        // writing a line.
        this.http.Timeout = Timeout.InfiniteTimeSpan;
    }

    /// <inheritdoc />
    public bool IsConfigured => !string.IsNullOrWhiteSpace(this.ResolveApiKey());

    /// <inheritdoc />
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        string? apiKey = this.ResolveApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            return new LlmResponse { Outcome = LlmOutcome.AuthError, Error = "No API key is set. Add one to config.json or set the ANTHROPIC_API_KEY environment variable." };

        string model = this.ModelFor(request);
        bool useFallback = this.options.UseRefusalFallback && SupportsRefusalFallback(model);
        string body = this.BuildBody(request, model);

        using var message = new HttpRequestMessage(HttpMethod.Post, this.options.BaseUrl.TrimEnd('/') + "/v1/messages");
        message.Headers.Add("x-api-key", apiKey);
        message.Headers.Add("anthropic-version", ApiVersion);
        if (useFallback)
            message.Headers.Add("anthropic-beta", FallbackBeta);
        message.Content = new StringContent(body, Encoding.UTF8);
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        int seconds = this.TimeoutFor(request);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));

        try
        {
            using HttpResponseMessage response = await this.http.SendAsync(message, limit.Token).ConfigureAwait(false);
            string payload = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return ParseError(response, payload);

            return ParseSuccess(payload);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new LlmResponse { Outcome = LlmOutcome.Unavailable, Error = $"The request timed out after {seconds} seconds." };
        }
        catch (OperationCanceledException)
        {
            return new LlmResponse { Outcome = LlmOutcome.Unavailable, Error = "The request was cancelled." };
        }
        catch (HttpRequestException ex)
        {
            return new LlmResponse { Outcome = LlmOutcome.Unavailable, Error = "Couldn't reach the API: " + ex.Message };
        }
        catch (JsonException ex)
        {
            return new LlmResponse { Outcome = LlmOutcome.Unavailable, Error = "The API sent a reply that couldn't be read: " + ex.Message };
        }
    }

    /// <summary>The model a request will be sent to.</summary>
    public string ModelFor(LlmRequest request)
    {
        return request.Purpose switch
        {
            "summary" => this.options.SummaryModel,
            "gift" when !string.IsNullOrWhiteSpace(this.options.GiftModel) => this.options.GiftModel.Trim(),
            "plan" or "review" when !string.IsNullOrWhiteSpace(this.options.DirectorModel) => this.options.DirectorModel.Trim(),
            _ => this.options.Model
        };
    }

    /// <summary>How long a request is given before the client stops waiting, in seconds.</summary>
    public int TimeoutFor(LlmRequest request)
    {
        return Math.Max(5, request.TimeoutSeconds > 0 ? request.TimeoutSeconds : this.options.TimeoutSeconds);
    }

    /// <summary>
    /// Whether the API offers a server-side refusal fallback for a model. Sending the setting to
    /// a model without one is rejected, so it is only sent where it is documented to work.
    /// </summary>
    public static bool SupportsRefusalFallback(string model)
    {
        string[] supported = { "claude-opus-5", "claude-sonnet-5-5", "claude-fable-5-1", "claude-fable-5-2" };
        return supported.Any(prefix => model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Build the JSON request body. Public so tests can check its exact shape.</summary>
    public string BuildBody(LlmRequest request, string model)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("model", model);
            json.WriteNumber("max_tokens", request.MaxTokens);

            // Effort is the one control over how much the model deliberates. Sampling settings
            // such as temperature are not sent: current models reject them. A request can set
            // its own effort, and an empty global setting still means none is sent, for models
            // that reject it.
            bool sendEffort = !string.IsNullOrWhiteSpace(this.options.Effort);
            string effort = string.IsNullOrWhiteSpace(request.Effort) ? this.options.Effort : request.Effort;
            bool sendSchema = !string.IsNullOrWhiteSpace(request.JsonSchema);
            if (sendEffort || sendSchema)
            {
                json.WriteStartObject("output_config");
                if (sendEffort)
                    json.WriteString("effort", effort.Trim().ToLowerInvariant());
                if (sendSchema)
                {
                    json.WriteStartObject("format");
                    json.WriteString("type", "json_schema");
                    json.WritePropertyName("schema");
                    json.WriteRawValue(request.JsonSchema);
                    json.WriteEndObject();
                }
                json.WriteEndObject();
            }

            if (this.options.UseRefusalFallback && SupportsRefusalFallback(model))
                json.WriteString("fallbacks", "default");

            // System blocks go most stable first. A cache breakpoint caches everything up to and
            // including its block, so it only belongs on text that never changes. The API takes
            // at most four breakpoints and wants longer-lived ones ahead of shorter-lived ones;
            // a block that would break either rule is sent as the request allows, so a mistake
            // in how a prompt is put together costs a little caching and never a failed request.
            int breakpoints = 0;
            bool shortSeen = false;
            json.WriteStartArray("system");
            foreach (SystemBlock block in request.System)
            {
                if (string.IsNullOrEmpty(block.Text))
                    continue; // the API rejects an empty text block

                json.WriteStartObject();
                json.WriteString("type", "text");
                json.WriteString("text", block.Text);
                if (block.CacheBreakpoint && breakpoints < MaxCacheBreakpoints)
                {
                    bool hour = block.Cache == CacheLife.OneHour && this.options.LongCache && !shortSeen;
                    json.WriteStartObject("cache_control");
                    json.WriteString("type", "ephemeral");
                    if (hour)
                        json.WriteString("ttl", "1h");
                    json.WriteEndObject();
                    shortSeen |= !hour;
                    breakpoints++;
                }
                json.WriteEndObject();
            }
            json.WriteEndArray();

            json.WriteStartArray("messages");
            json.WriteStartObject();
            json.WriteString("role", "user");
            json.WriteString("content", request.User);
            json.WriteEndObject();
            json.WriteEndArray();

            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Read a successful (HTTP 200) reply. Public so tests can feed it sample payloads.</summary>
    public static LlmResponse ParseSuccess(string payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;

        var result = new LlmResponse
        {
            Model = GetString(root, "model"),
            Usage = ParseUsage(root)
        };

        // Read content by block type, never by position: a reply can open with thinking blocks.
        var text = new StringBuilder();
        if (root.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement block in content.EnumerateArray())
            {
                if (GetString(block, "type") == "text")
                    text.Append(GetString(block, "text"));
            }
        }
        result.Text = text.ToString().Trim();

        string stopReason = GetString(root, "stop_reason");
        switch (stopReason)
        {
            case "refusal":
                result.Outcome = LlmOutcome.Refused;
                result.Error = "The model declined to write this line.";
                if (root.TryGetProperty("stop_details", out JsonElement details) && details.ValueKind == JsonValueKind.Object)
                {
                    string category = GetString(details, "category");
                    if (category.Length > 0)
                        result.Error += " Category: " + category + ".";
                }
                break;

            case "max_tokens":
                result.Outcome = LlmOutcome.Truncated;
                result.Error = "The reply was cut off by the token cap.";
                break;

            default:
                result.Outcome = result.Text.Length > 0 ? LlmOutcome.Ok : LlmOutcome.Refused;
                if (result.Text.Length == 0)
                    result.Error = "The reply had no text in it.";
                break;
        }

        return result;
    }

    /// <summary>Map an error reply onto an outcome the caller can act on.</summary>
    private static LlmResponse ParseError(HttpResponseMessage response, string payload)
    {
        string detail = "";
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
                detail = GetString(error, "message");
        }
        catch (JsonException)
        {
            // not JSON; fall through with the status code alone
        }

        int status = (int)response.StatusCode;
        var result = new LlmResponse
        {
            Error = $"The API answered {status}" + (detail.Length > 0 ? ": " + detail : ".")
        };

        if (response.Headers.RetryAfter?.Delta is TimeSpan delta)
            result.RetryAfter = delta;

        result.Outcome = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => LlmOutcome.AuthError,
            HttpStatusCode.TooManyRequests => LlmOutcome.RateLimited,
            HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.RequestEntityTooLarge => LlmOutcome.BadRequest,
            _ => status == 529 ? LlmOutcome.RateLimited : status >= 500 ? LlmOutcome.Unavailable : LlmOutcome.BadRequest
        };
        return result;
    }

    private static LlmUsage ParseUsage(JsonElement root)
    {
        var usage = new LlmUsage();
        if (!root.TryGetProperty("usage", out JsonElement element) || element.ValueKind != JsonValueKind.Object)
            return usage;

        usage.InputTokens = GetLong(element, "input_tokens");
        usage.OutputTokens = GetLong(element, "output_tokens");
        usage.CacheWriteTokens = GetLong(element, "cache_creation_input_tokens");
        usage.CacheReadTokens = GetLong(element, "cache_read_input_tokens");

        // the split of what was written by lifetime; an hour-long write costs more
        if (element.TryGetProperty("cache_creation", out JsonElement written) && written.ValueKind == JsonValueKind.Object)
            usage.CacheWriteHourTokens = Math.Min(usage.CacheWriteTokens, GetLong(written, "ephemeral_1h_input_tokens"));
        return usage;
    }

    private static string GetString(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
    }

    private static long GetLong(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            ? number
            : 0;
    }

    private string? ResolveApiKey()
    {
        if (!string.IsNullOrWhiteSpace(this.options.ApiKey))
            return this.options.ApiKey.Trim();
        return Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")?.Trim();
    }

    public void Dispose()
    {
        if (this.ownsHttp)
            this.http.Dispose();
    }
}
