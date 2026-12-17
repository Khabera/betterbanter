using BetterBanter.Core.Characters;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Prompting;
using BetterBanter.Core.World;

namespace BetterBanter.Core.Tests;

public class PromptBuilderTests
{
    private static CharacterCard Card(string name = "Abigail")
    {
        return new CharacterCard
        {
            Name = name,
            Role = "Pierre and Caroline's daughter, who lives above the general store.",
            Personality = "Restless and curious.",
            Voice = "Casual and quick, with dry humor.",
            Secrets =
            {
                new Secret { MinHearts = 8, Topic = "a question about her family", Detail = "She has wondered whether Pierre is really her father.", Guard = { "real father" } }
            }
        };
    }

    private static DialogueContext Context(int hearts = 2, Action<DialogueContext>? configure = null)
    {
        var context = new DialogueContext
        {
            Card = Card(),
            Facts = new VillagerFacts { DisplayName = "Abigail", Birthday = "Fall 13", Loves = { "Amethyst", "Pumpkin" } },
            State = new VillagerState { Name = "Abigail", Hearts = hearts },
            World = new WorldSnapshot
            {
                Day = 40, Season = "summer", DayOfMonth = 13, Year = 1, Weekday = "Saturday", TimeOfDay = 1430,
                Weather = "raining", Location = "Pierre's General Store", Outdoors = false,
                FarmerName = "Robin Hale", FarmName = "Tumbledown", FarmerGender = "woman"
            },
            SampleLines = { "Oh, hey {farmer}. Taking a break from work?" }
        };
        configure?.Invoke(context);
        return context;
    }

    [Fact]
    public void The_brief_is_identical_for_every_villager_and_opens_the_prompt()
    {
        LlmRequest first = PromptBuilder.BuildDialogue(Context());
        LlmRequest second = PromptBuilder.BuildDialogue(Context(8, c =>
        {
            c.Card = Card("Sebastian");
            c.Facts = new VillagerFacts { DisplayName = "Sebastian" };
            c.World.Weather = "snowing";
        }));

        Assert.Equal(first.System[0].Text, second.System[0].Text);
        Assert.Same(Brief.Dialogue, first.System[0].Text);
        Assert.True(first.System[0].CacheBreakpoint);
        Assert.Equal("dialogue", first.Purpose);
    }

    [Fact]
    public void Only_the_brief_every_villager_shares_is_cached_and_it_is_kept_for_an_hour()
    {
        LlmRequest request = PromptBuilder.BuildDialogue(Context());

        // one cache entry that every request reads, whoever is speaking; nothing is written to
        // the cache that only one villager could read back
        Assert.Equal(2, request.System.Count);
        Assert.Equal(CacheLife.OneHour, request.System[0].Cache);
        Assert.Equal(CacheLife.None, request.System[1].Cache);
        Assert.StartsWith("CHARACTER SHEET: Abigail", request.System[1].Text);
        Assert.Contains("LINES ABIGAIL SAYS IN THE GAME", request.System[1].Text);
        Assert.Contains("THE MOMENT", request.User);
    }

    [Fact]
    public void A_villager_with_no_lines_to_show_still_sends_a_sheet()
    {
        LlmRequest request = PromptBuilder.BuildDialogue(Context(2, c => c.SampleLines.Clear()));

        Assert.Equal(2, request.System.Count);
        Assert.DoesNotContain("SAYS IN THE GAME", request.System[1].Text);
        Assert.All(request.System, block => Assert.False(string.IsNullOrWhiteSpace(block.Text)));
    }

    [Fact]
    public void Every_request_is_the_same_bytes_up_to_the_end_of_the_brief()
    {
        // The cache matches on the exact bytes that come before its mark. Everything up to the
        // end of the brief must therefore come out identical whoever is speaking and whatever
        // the moment, or requests pay to write the cache and never read it.
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k" });
        string first = client.BuildBody(PromptBuilder.BuildDialogue(Context()), "claude-opus-5-5");
        string later = client.BuildBody(PromptBuilder.BuildDialogue(Context(6, c =>
        {
            c.World.TimeOfDay = 1910;
            c.World.Weather = "clear and sunny";
            c.World.Location = "The Stardrop Saloon";
            c.State.TalkedToday = true;
            c.State.LinesSaidToday = 1;
            c.Memory.Events.Add(new MemoryEvent { Day = 39, Text = "Robin Hale brought me a gift: Amethyst. I loved it.", Importance = 4 });
            c.RetryReason = "it ran too long";
        })), "claude-opus-5-5");
        string other = client.BuildBody(PromptBuilder.BuildDialogue(Context(2, c =>
        {
            c.Card = Card("Sebastian");
            c.Facts = new VillagerFacts { DisplayName = "Sebastian" };
        })), "claude-opus-5-5");
        string gift = client.BuildBody(PromptBuilder.BuildGiftReaction(Context(), new GiftInfo { ItemId = "(O)66", Name = "Amethyst", Taste = GiftTaste.Love }), "claude-opus-5-5");

        int briefEnds = first.IndexOf("CHARACTER SHEET", StringComparison.Ordinal);
        Assert.True(briefEnds > 0);
        Assert.Contains("\"cache_control\":{\"type\":\"ephemeral\",\"ttl\":\"1h\"}", first[..briefEnds]);
        Assert.NotEqual(first, later);
        Assert.Equal(first[..briefEnds], later[..briefEnds]);
        Assert.Equal(first[..briefEnds], other[..briefEnds]);
        Assert.Equal(first[..briefEnds], gift[..briefEnds]);

        // and the mark on the brief is the only one in the request
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(first, "\"cache_control\"").Count);
    }

    [Fact]
    public void Every_request_keeps_to_the_apis_rules_for_cache_marks()
    {
        DialogueContext context = Context();
        var requests = new[]
        {
            PromptBuilder.BuildDialogue(context),
            PromptBuilder.BuildGiftReaction(context, new GiftInfo { ItemId = "(O)66", Name = "Amethyst", Taste = GiftTaste.Love }),
            PromptBuilder.BuildSummary(context.Card, context.Facts, context.Memory, new List<MemoryEvent>(), "Robin Hale", 40)
        };

        foreach (LlmRequest request in requests)
        {
            // at most four marks, and a longer-lived block never follows a shorter-lived one
            Assert.InRange(request.System.Count(block => block.CacheBreakpoint), 1, ClaudeClient.MaxCacheBreakpoints);
            bool shortSeen = false;
            foreach (SystemBlock block in request.System.Where(block => block.CacheBreakpoint))
            {
                Assert.False(shortSeen && block.Cache == CacheLife.OneHour, "an hour-long block follows a five-minute one");
                shortSeen |= block.Cache == CacheLife.FiveMinutes;
            }
        }
    }

    [Fact]
    public void The_brief_never_carries_anything_from_the_request()
    {
        LlmRequest request = PromptBuilder.BuildDialogue(Context());

        Assert.DoesNotContain("Abigail", request.System[0].Text);
        Assert.DoesNotContain("Robin Hale", request.System[0].Text);
        Assert.DoesNotContain("\r", request.System[0].Text);
    }

    [Fact]
    public void The_character_sheet_does_not_change_with_the_moment()
    {
        string morning = PromptBuilder.BuildDialogue(Context()).System[1].Text;
        string evening = PromptBuilder.BuildDialogue(Context(2, c =>
        {
            c.World.TimeOfDay = 2010;
            c.World.Weather = "clear and sunny";
            c.State.TalkedToday = true;
            c.Memory.Events.Add(new MemoryEvent { Day = 39, Text = "Robin Hale brought me a gift: Amethyst. I loved it.", Importance = 4 });
        })).System[1].Text;

        Assert.Equal(morning, evening);
        Assert.Contains("CHARACTER SHEET: Abigail", morning);
        Assert.Contains("Favorite things: Amethyst, Pumpkin", morning);
        Assert.Contains("Taking a break from work?", morning);
        Assert.Equal(morning, PromptBuilder.RenderCharacterSheet(Card(), Context().Facts, Context().SampleLines));
    }

    [Fact]
    public void A_secret_the_villager_still_keeps_is_named_but_never_told()
    {
        LlmRequest request = PromptBuilder.BuildDialogue(Context(hearts: 3));
        string everything = string.Join("\n", request.System.Select(b => b.Text)) + "\n" + request.User;

        Assert.DoesNotContain("really her father", everything);
        Assert.Contains("Keeps private for now", request.User);
        Assert.Contains("a question about her family", request.User);
    }

    [Fact]
    public void A_secret_is_shared_once_the_villager_trusts_the_farmer()
    {
        string scene = PromptBuilder.BuildDialogue(Context(hearts: 8)).User;

        Assert.Contains("She has wondered whether Pierre is really her father.", scene);
        Assert.DoesNotContain("Keeps private for now", scene);
    }

    [Fact]
    public void A_partner_is_trusted_whatever_the_heart_count()
    {
        string scene = PromptBuilder.BuildDialogue(Context(4, c => c.State.Relationship = RelationshipStatus.Dating)).User;

        Assert.Contains("really her father", scene);
        Assert.Contains("They are dating", scene);
    }

    [Fact]
    public void The_scene_describes_the_moment_in_words()
    {
        string scene = PromptBuilder.BuildDialogue(Context()).User;

        Assert.Contains("Saturday, Summer 13, year 1", scene);
        Assert.Contains("in the afternoon", scene);
        Assert.Contains("Weather: raining", scene);
        Assert.Contains("at Pierre's General Store, indoors", scene);
        Assert.Contains("The farmer is Robin Hale, a woman, who runs Tumbledown Farm.", scene);
        Assert.Contains("They haven't spoken yet today.", scene);
        Assert.EndsWith("Write what Abigail says now.", scene);
    }

    [Fact]
    public void Closeness_is_described_without_numbers()
    {
        string scene = PromptBuilder.BuildDialogue(Context(hearts: 6)).User;

        Assert.Contains("They are good friends.", scene);
        Assert.DoesNotContain("6 hearts", scene);
        Assert.DoesNotContain("heart level", scene);
    }

    [Fact]
    public void Coming_back_for_a_second_line_changes_the_ask()
    {
        string scene = PromptBuilder.BuildDialogue(Context(2, c => c.State.LinesSaidToday = 1)).User;

        Assert.Contains("has come back", scene);
        Assert.Contains("No greeting this time", scene);
    }

    [Fact]
    public void Memory_appears_as_an_impression_moments_and_lines_not_to_repeat()
    {
        string scene = PromptBuilder.BuildDialogue(Context(2, c =>
        {
            c.Memory.Summary = "Robin is new but keeps showing up with good rocks.";
            c.Memory.Events.Add(new MemoryEvent { Day = 39, Text = "Robin Hale brought me a gift: Amethyst. I loved it.", Importance = 4 });
            c.Memory.RecentLines.Add(new SaidLine { Day = 39, Text = "You found this in the mines? Okay, I'm impressed." });
            c.Town.News.Add(new MemoryEvent { Day = 38, Text = "The old bus has been repaired.", Importance = 3 });
            c.Town.News.Add(new MemoryEvent { Day = 2, Text = "Stale news from the spring.", Importance = 3 });
        })).User;

        Assert.Contains("Overall impression of the farmer: Robin is new but keeps showing up with good rocks.", scene);
        Assert.Contains("yesterday: Robin Hale brought me a gift: Amethyst. I loved it.", scene);
        Assert.Contains("Never repeat or rephrase these", scene);
        Assert.Contains("\"You found this in the mines? Okay, I'm impressed.\"", scene);
        Assert.Contains("2 days ago: The old bus has been repaired.", scene);
        Assert.DoesNotContain("Stale news", scene);
    }

    [Fact]
    public void A_retry_tells_the_writer_what_was_wrong_with_the_last_draft()
    {
        string scene = PromptBuilder.BuildDialogue(Context(2, c => c.RetryReason = "it mentioned something from the real world (\"Christmas\").")).User;

        Assert.Contains("An earlier draft was set aside because it mentioned something from the real world (\"Christmas\"). Write a different line", scene);
    }

    [Fact]
    public void Another_language_is_asked_for_only_when_the_game_is_not_in_english()
    {
        Assert.DoesNotContain("Write the dialogue in", PromptBuilder.BuildDialogue(Context()).User);

        string scene = PromptBuilder.BuildDialogue(Context(2, c => c.World.Language = "German")).User;
        Assert.Contains("Write the dialogue in German", scene);
    }

    [Fact]
    public void The_partner_line_is_left_out_when_the_villager_is_the_partner()
    {
        string toSpouse = PromptBuilder.BuildDialogue(Context(10, c =>
        {
            c.World.FarmerSpouse = "Abigail";
            c.State.Relationship = RelationshipStatus.Married;
        })).User;
        string toOther = PromptBuilder.BuildDialogue(Context(2, c => c.World.FarmerSpouse = "Leah")).User;

        Assert.DoesNotContain("The farmer's partner is", toSpouse);
        Assert.Contains("The farmer's partner is Leah", toOther);
    }

    [Fact]
    public void The_nightly_summary_request_lists_what_happened_since()
    {
        var memory = new VillagerMemory { Name = "Abigail", Summary = "Robin seems all right." };
        memory.RecentLines.Add(new SaidLine { Day = 40, Text = "Rain again. Great." });
        var fresh = new List<MemoryEvent>
        {
            new() { Day = 40, Text = "Robin Hale stopped to talk with me.", Importance = 1 },
            new() { Day = 39, Text = "Robin Hale brought me a gift: Amethyst. I loved it.", Importance = 4 }
        };

        LlmRequest request = PromptBuilder.BuildSummary(Card(), new VillagerFacts { DisplayName = "Abigail" }, memory, fresh, "Robin Hale", today: 40);

        Assert.Equal("summary", request.Purpose);
        Assert.Same(Brief.Summary, request.System[0].Text);
        Assert.Contains("Robin seems all right.", request.User);
        Assert.Contains("- yesterday: Robin Hale brought me a gift", request.User);
        Assert.Contains("- earlier today: Robin Hale stopped to talk with me.", request.User);
        Assert.Contains("\"Rain again. Great.\"", request.User);
        Assert.True(request.User.IndexOf("yesterday", StringComparison.Ordinal) < request.User.IndexOf("earlier today", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(600, "6:00 AM, early in the morning")]
    [InlineData(1200, "12:00 PM, around midday")]
    [InlineData(1430, "2:30 PM, in the afternoon")]
    [InlineData(2350, "11:50 PM, late at night")]
    [InlineData(2500, "1:00 AM, in the middle of the night")]
    public void The_clock_reads_naturally(int time, string expected)
    {
        Assert.Equal(expected, PromptBuilder.DescribeTime(time));
    }
}

public class CanonLinesTests
{
    [Theory]
    [InlineData("Mon", 0)]
    [InlineData("Mon4", 4)]
    [InlineData("summer_Tue8_2", 8)]
    [InlineData("fall_Fri10", 10)]
    [InlineData("fall_12", 0)]
    [InlineData("spring_1_2", 0)]
    public void Reads_the_heart_level_a_key_is_written_for(string key, int expected)
    {
        Assert.Equal(expected, CanonLines.RequiredHearts(key));
    }

    [Theory]
    [InlineData("Mon4", true)]
    [InlineData("summer_Sat", true)]
    [InlineData("divorced", false)]
    [InlineData("Introduction", false)]
    [InlineData("Mon_inlaw_Abigail", false)]
    [InlineData("Resort_Bar", false)]
    [InlineData("AcceptGift_(O)66", false)]
    [InlineData("", false)]
    public void Tells_everyday_talk_from_special_occasions(string key, bool expected)
    {
        Assert.Equal(expected, CanonLines.IsEverydayKey(key));
    }

    [Fact]
    public void Cleans_portraits_breaks_and_the_farmers_name()
    {
        Assert.Equal("Oh, hi {farmer}. Nice day for it. See you around.", CanonLines.Clean("Oh, hi @.$h#$b#Nice day for it.#$e#See you around.$s"));
    }

    [Fact]
    public void Picks_the_right_half_of_a_gendered_line()
    {
        const string raw = "Good to see you, mister farmer.^Good to see you, miss farmer.";

        Assert.Equal("Good to see you, mister farmer.", CanonLines.Clean(raw, farmerIsMale: true));
        Assert.Equal("Good to see you, miss farmer.", CanonLines.Clean(raw, farmerIsMale: false));
    }

    [Theory]
    [InlineData("$q 10 11#Do you like it here?#$r 10 5 yes#Yes#$r 11 0 no#No")]
    [InlineData("I was reading %book last night and couldn't stop.")]
    [InlineData("Take this, I made too many. [194]")]
    [InlineData("Hi.")]
    [InlineData(null)]
    public void Skips_lines_that_are_not_plain_speech(string? raw)
    {
        Assert.Null(CanonLines.Clean(raw));
    }

    [Fact]
    public void Samples_only_what_the_farmer_could_have_heard()
    {
        var sheet = new Dictionary<string, string>
        {
            ["Mon"] = "Mondays are slow around here, you know.",
            ["Tue2"] = "I guess we know each other a little by now.",
            ["Wed8"] = "I trust you with things I don't tell anyone else.",
            ["divorced"] = "I have nothing to say to you. Leave me alone.",
            ["Thu"] = "$q 1 2#A question the sampler should skip?#$r 1 0 a#Yes"
        };

        List<string> lines = CanonLines.Sample(sheet, hearts: 2, season: "summer", seed: 7, count: 6);

        Assert.Equal(2, lines.Count);
        Assert.Contains("Mondays are slow around here, you know.", lines);
        Assert.Contains("I guess we know each other a little by now.", lines);
    }

    [Fact]
    public void The_same_seed_gives_the_same_samples()
    {
        var sheet = Enumerable.Range(0, 30).ToDictionary(i => $"spring_{i + 1}", i => $"This is everyday line number {i}, nothing special.");

        List<string> first = CanonLines.Sample(sheet, 4, "spring", seed: 123, count: 6);
        List<string> again = CanonLines.Sample(sheet, 4, "spring", seed: 123, count: 6);
        List<string> other = CanonLines.Sample(sheet, 4, "spring", seed: 124, count: 6);

        Assert.Equal(6, first.Count);
        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void An_empty_sheet_gives_no_samples()
    {
        Assert.Empty(CanonLines.Sample(null, 4, "spring", 1, 6));
        Assert.Empty(CanonLines.Sample(new Dictionary<string, string>(), 4, "spring", 1, 6));
    }
}

public class CardLibraryTests
{
    private static string ShippedCardFolder()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "BetterBanter.sln")))
            folder = folder.Parent;
        Assert.True(folder != null, "Couldn't find the repository root from the test output folder.");
        return Path.Combine(folder!.FullName, "src", "BetterBanter", "assets", "cards");
    }

    private static readonly string[] ExpectedVillagers =
    {
        "Abigail", "Alex", "Caroline", "Clint", "Demetrius", "Dwarf", "Elliott", "Emily", "Evelyn", "George", "Gus", "Haley",
        "Harvey", "Jas", "Jodi", "Kent", "Krobus", "Leah", "Leo", "Lewis", "Linus", "Marnie", "Maru", "Pam", "Penny", "Pierre",
        "Robin", "Sam", "Sandy", "Sebastian", "Shane", "Vincent", "Willy", "Wizard"
    };

    [Fact]
    public void Every_villager_has_a_card_that_loads_cleanly()
    {
        var errors = new List<string>();
        CardLibrary library = CardLibrary.LoadFolder(ShippedCardFolder(), errors.Add);

        Assert.Empty(errors);
        Assert.Equal(ExpectedVillagers, library.Names.ToArray());
    }

    [Fact]
    public void Every_card_is_filled_in()
    {
        CardLibrary library = CardLibrary.LoadFolder(ShippedCardFolder());

        foreach (string name in library.Names)
        {
            Assert.True(library.TryGet(name, out CharacterCard card));
            Assert.False(string.IsNullOrWhiteSpace(card.Role), $"{name} has no role");
            Assert.False(string.IsNullOrWhiteSpace(card.Personality), $"{name} has no personality");
            Assert.False(string.IsNullOrWhiteSpace(card.Voice), $"{name} has no voice");
            Assert.False(string.IsNullOrWhiteSpace(card.Closeness.Early), $"{name} has no early closeness note");
            Assert.NotEmpty(card.Life);
            Assert.NotEmpty(card.Never);
            Assert.InRange(card.FromYear, 1, 2);

            foreach (Secret secret in card.Secrets)
            {
                Assert.InRange(secret.MinHearts, 1, 14);
                Assert.False(string.IsNullOrWhiteSpace(secret.Topic), $"{name} has a secret with no topic");
                Assert.False(string.IsNullOrWhiteSpace(secret.Detail), $"{name} has a secret with no detail");
                // guard words are optional: some secrets are a feeling with no word that gives them away
                Assert.All(secret.Guard, term => Assert.True(term.Trim().Length >= 2, $"{name} guards a term too short to match safely: '{term}'"));
            }
        }
    }

    [Fact]
    public void A_locked_secrets_topic_never_contains_its_own_guarded_words()
    {
        // The topic is shown to the writer while the secret is locked; a guarded word in it
        // would invite the very line the filter then has to throw away.
        CardLibrary library = CardLibrary.LoadFolder(ShippedCardFolder());

        foreach (string name in library.Names)
        {
            library.TryGet(name, out CharacterCard card);
            foreach (Secret secret in card.Secrets)
            {
                foreach (string term in secret.Guard)
                    Assert.False(secret.Topic.Contains(term, StringComparison.OrdinalIgnoreCase), $"{name}: the topic \"{secret.Topic}\" contains the guarded term \"{term}\"");
            }
        }
    }

    [Fact]
    public void Names_are_matched_without_regard_to_case_and_later_cards_replace_earlier_ones()
    {
        var library = new CardLibrary();
        library.AddFromJson("[{ \"name\": \"Abigail\", \"voice\": \"first\" }]");
        library.AddFromJson("[{ \"name\": \"Abigail\", \"voice\": \"second\" }, { \"name\": \"\", \"voice\": \"nameless\" }, ]");

        Assert.Equal(1, library.Count);
        Assert.True(library.TryGet("abigail", out CharacterCard card));
        Assert.Equal("second", card.Voice);
        Assert.False(library.TryGet("Nobody", out _));
    }
}
