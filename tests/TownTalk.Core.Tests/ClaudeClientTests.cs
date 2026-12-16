using System.Net;
using System.Text;
using System.Text.Json;
using TownTalk.Core.Llm;

namespace TownTalk.Core.Tests;

public class ClaudeClientTests
{
    /// <summary>Answers every request with a canned reply and keeps what was sent.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> respond;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            this.respond = respond;
        }

        public HttpRequestMessage? LastRequest { get; private set; }
        public string LastBody { get; private set; } = "";
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.Calls++;
            this.LastRequest = request;
            this.LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
            return this.respond(request);
        }
    }

    private const string OkPayload = """
        {
          "id": "msg_1", "type": "message", "role": "assistant", "model": "claude-opus-5-5",
          "content": [
            { "type": "thinking", "thinking": "", "signature": "abc" },
            { "type": "text", "text": "mood: happy\nThe melons came in early." }
          ],
          "stop_reason": "end_turn",
          "usage": { "input_tokens": 400, "output_tokens": 60, "cache_creation_input_tokens": 0, "cache_read_input_tokens": 1200 }
        }
        """;

    private static LlmRequest Request(string purpose = "dialogue")
    {
        return new LlmRequest
        {
            Purpose = purpose,
            System = { new SystemBlock("the brief", cacheBreakpoint: true), new SystemBlock("the sheet") },
            User = "the scene",
            MaxTokens = 3000
        };
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
    {
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static ClaudeClient Client(FakeHandler handler, Action<ClaudeOptions>? configure = null)
    {
        var options = new ClaudeOptions { ApiKey = "test-key" };
        configure?.Invoke(options);
        return new ClaudeClient(options, handler);
    }

    [Fact]
    public void The_request_body_has_the_shape_the_api_expects()
    {
        using var client = Client(new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload)));

        using JsonDocument body = JsonDocument.Parse(client.BuildBody(Request(), "claude-opus-5-5"));
        JsonElement root = body.RootElement;

        Assert.Equal("claude-opus-5-5", root.GetProperty("model").GetString());
        Assert.Equal(3000, root.GetProperty("max_tokens").GetInt32());
        Assert.Equal("low", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("default", root.GetProperty("fallbacks").GetString());

        JsonElement system = root.GetProperty("system");
        Assert.Equal(2, system.GetArrayLength());
        Assert.Equal("the brief", system[0].GetProperty("text").GetString());
        Assert.Equal("ephemeral", system[0].GetProperty("cache_control").GetProperty("type").GetString());
        Assert.False(system[1].TryGetProperty("cache_control", out _));

        JsonElement messages = root.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        Assert.Equal("the scene", messages[0].GetProperty("content").GetString());
    }

    [Fact]
    public void Settings_current_models_reject_are_never_sent()
    {
        using var client = Client(new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload)));

        using JsonDocument body = JsonDocument.Parse(client.BuildBody(Request(), "claude-opus-5-5"));

        foreach (string name in new[] { "temperature", "top_p", "top_k", "thinking", "budget_tokens" })
            Assert.False(body.RootElement.TryGetProperty(name, out _), $"'{name}' should not be in the request");
    }

    [Theory]
    [InlineData("claude-opus-5-5", true)]
    [InlineData("claude-sonnet-5-5", true)]
    [InlineData("claude-fable-5-2", true)]
    [InlineData("claude-haiku-5-5", false)]
    [InlineData("claude-sonnet-5", false)]
    public void The_refusal_fallback_is_only_sent_to_models_that_offer_it(string model, bool expected)
    {
        using var client = Client(new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload)));

        using JsonDocument body = JsonDocument.Parse(client.BuildBody(Request(), model));

        Assert.Equal(expected, ClaudeClient.SupportsRefusalFallback(model));
        Assert.Equal(expected, body.RootElement.TryGetProperty("fallbacks", out _));
    }

    [Fact]
    public async Task The_refusal_fallback_can_be_turned_off()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload));
        using var client = Client(handler, o => o.UseRefusalFallback = false);

        LlmResponse response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.IsOk);
        Assert.DoesNotContain("fallbacks", handler.LastBody);
        Assert.False(handler.LastRequest!.Headers.Contains("anthropic-beta"));
    }

    [Fact]
    public async Task A_request_carries_the_key_the_version_and_the_beta_header()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload));
        using var client = Client(handler);

        LlmResponse response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.True(response.IsOk);
        Assert.Equal("mood: happy\nThe melons came in early.", response.Text);
        HttpRequestMessage sent = handler.LastRequest!;
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://api.anthropic.com/v1/messages", sent.RequestUri!.ToString());
        Assert.Equal("test-key", sent.Headers.GetValues("x-api-key").Single());
        Assert.Equal(ClaudeClient.ApiVersion, sent.Headers.GetValues("anthropic-version").Single());
        Assert.Equal(ClaudeClient.FallbackBeta, sent.Headers.GetValues("anthropic-beta").Single());
        Assert.Equal("application/json", sent.Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Gift_reactions_go_to_the_gift_model_and_everything_else_stays_put()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload));
        using var client = Client(handler);

        await client.CompleteAsync(Request("gift"), CancellationToken.None);
        using (JsonDocument gift = JsonDocument.Parse(handler.LastBody))
        {
            Assert.Equal("claude-haiku-5-5", gift.RootElement.GetProperty("model").GetString());
            Assert.False(gift.RootElement.TryGetProperty("fallbacks", out _)); // Haiku has no server-side fallback
        }
        Assert.False(handler.LastRequest!.Headers.Contains("anthropic-beta"));

        await client.CompleteAsync(Request("dialogue"), CancellationToken.None);
        using (JsonDocument line = JsonDocument.Parse(handler.LastBody))
            Assert.Equal("claude-opus-5-5", line.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task An_empty_gift_model_falls_back_to_the_dialogue_model()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload));
        using var client = Client(handler, o => o.GiftModel = " ");

        await client.CompleteAsync(Request("gift"), CancellationToken.None);

        using JsonDocument body = JsonDocument.Parse(handler.LastBody);
        Assert.Equal("claude-opus-5-5", body.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task Summaries_go_to_the_summary_model()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload));
        using var client = Client(handler, o => o.SummaryModel = "claude-haiku-5-5");

        await client.CompleteAsync(Request("summary"), CancellationToken.None);

        using JsonDocument body = JsonDocument.Parse(handler.LastBody);
        Assert.Equal("claude-haiku-5-5", body.RootElement.GetProperty("model").GetString());
        Assert.False(handler.LastRequest!.Headers.Contains("anthropic-beta"));
    }

    [Fact]
    public void Text_is_read_by_block_type_and_usage_is_kept()
    {
        LlmResponse response = ClaudeClient.ParseSuccess(OkPayload);

        Assert.Equal(LlmOutcome.Ok, response.Outcome);
        Assert.Equal("mood: happy\nThe melons came in early.", response.Text);
        Assert.Equal("claude-opus-5-5", response.Model);
        Assert.Equal(400, response.Usage.InputTokens);
        Assert.Equal(60, response.Usage.OutputTokens);
        Assert.Equal(1200, response.Usage.CacheReadTokens);
        Assert.Equal(0, response.Usage.CacheWriteTokens);
    }

    [Fact]
    public void A_refusal_is_reported_with_its_category()
    {
        const string payload = """
            { "model": "claude-opus-5-5", "content": [], "stop_reason": "refusal", "stop_details": { "category": "cyber" }, "usage": { "input_tokens": 10, "output_tokens": 0 } }
            """;

        LlmResponse response = ClaudeClient.ParseSuccess(payload);

        Assert.Equal(LlmOutcome.Refused, response.Outcome);
        Assert.Contains("cyber", response.Error);
        Assert.False(response.IsOk);
    }

    [Fact]
    public void A_reply_cut_off_by_the_token_cap_is_reported_as_truncated()
    {
        const string payload = """
            { "model": "claude-opus-5-5", "content": [ { "type": "text", "text": "mood: happy\nThe mel" } ], "stop_reason": "max_tokens", "usage": { "input_tokens": 10, "output_tokens": 3000 } }
            """;

        Assert.Equal(LlmOutcome.Truncated, ClaudeClient.ParseSuccess(payload).Outcome);
    }

    [Fact]
    public void A_reply_with_only_thinking_in_it_is_not_treated_as_a_line()
    {
        const string payload = """
            { "model": "claude-opus-5-5", "content": [ { "type": "thinking", "thinking": "" } ], "stop_reason": "end_turn", "usage": { "input_tokens": 10, "output_tokens": 50 } }
            """;

        LlmResponse response = ClaudeClient.ParseSuccess(payload);

        Assert.False(response.IsOk);
        Assert.Equal("", response.Text);
    }

    [Theory]
    [InlineData(401, LlmOutcome.AuthError)]
    [InlineData(403, LlmOutcome.AuthError)]
    [InlineData(400, LlmOutcome.BadRequest)]
    [InlineData(404, LlmOutcome.BadRequest)]
    [InlineData(413, LlmOutcome.BadRequest)]
    [InlineData(429, LlmOutcome.RateLimited)]
    [InlineData(529, LlmOutcome.RateLimited)]
    [InlineData(500, LlmOutcome.Unavailable)]
    [InlineData(503, LlmOutcome.Unavailable)]
    public async Task Errors_are_sorted_into_what_the_mod_should_do_about_them(int status, LlmOutcome expected)
    {
        var handler = new FakeHandler(_ => Json((HttpStatusCode)status, """{ "type": "error", "error": { "type": "some_error", "message": "the reason" } }"""));
        using var client = Client(handler);

        LlmResponse response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(expected, response.Outcome);
        Assert.Contains(status.ToString(), response.Error);
        Assert.Contains("the reason", response.Error);
    }

    [Fact]
    public async Task A_rate_limit_passes_on_how_long_to_wait()
    {
        var handler = new FakeHandler(_ =>
        {
            HttpResponseMessage reply = Json(HttpStatusCode.TooManyRequests, "{}");
            reply.Headers.TryAddWithoutValidation("retry-after", "17");
            return reply;
        });
        using var client = Client(handler);

        LlmResponse response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(LlmOutcome.RateLimited, response.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(17), response.RetryAfter);
    }

    [Fact]
    public async Task A_network_failure_is_an_ordinary_outcome_not_an_exception()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("no route to host"));
        using var client = Client(handler);

        LlmResponse response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(LlmOutcome.Unavailable, response.Outcome);
        Assert.Contains("no route to host", response.Error);
    }

    [Fact]
    public async Task A_reply_that_is_not_json_is_an_ordinary_outcome_not_an_exception()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, "<html>gateway</html>"));
        using var client = Client(handler);

        LlmResponse response = await client.CompleteAsync(Request(), CancellationToken.None);

        Assert.Equal(LlmOutcome.Unavailable, response.Outcome);
    }

    [Fact]
    public async Task Nothing_is_sent_without_a_key()
    {
        string? saved = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        try
        {
            var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, OkPayload));
            using var client = Client(handler, o => o.ApiKey = "  ");

            Assert.False(client.IsConfigured);
            LlmResponse response = await client.CompleteAsync(Request(), CancellationToken.None);

            Assert.Equal(LlmOutcome.AuthError, response.Outcome);
            Assert.Equal(0, handler.Calls);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", saved);
        }
    }
}

public class UsageTrackerTests
{
    [Fact]
    public void Adds_up_requests_and_prices_them_at_list_rates()
    {
        var tracker = new UsageTracker();
        var response = new LlmResponse
        {
            Outcome = LlmOutcome.Ok,
            Model = "claude-opus-5-5",
            Usage = new LlmUsage { InputTokens = 1_000_000, OutputTokens = 100_000, CacheReadTokens = 1_000_000 }
        };

        tracker.Record(response, "claude-opus-5-5");
        tracker.Record(new LlmResponse { Outcome = LlmOutcome.Unavailable, Error = "down" }, "claude-opus-5-5");

        // $4 per million input, $20 per million output, $0.20 per million cached input
        string report = tracker.Describe();
        Assert.Equal(2, tracker.Requests);
        Assert.Contains("2 requests this session (1 failed)", report);
        Assert.Contains("about $6.200", report);
        Assert.Contains("50% came from the prompt cache", report);
    }

    [Fact]
    public void Says_so_when_a_models_price_is_not_known()
    {
        var tracker = new UsageTracker();
        tracker.Record(new LlmResponse { Outcome = LlmOutcome.Ok, Model = "some-future-model", Usage = new LlmUsage { InputTokens = 10, OutputTokens = 10 } }, "some-future-model");

        Assert.Contains("no known price", tracker.Describe());
    }
}
