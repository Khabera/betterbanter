using BetterBanter.Core.Characters;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Prompting;
using BetterBanter.Core.World;

namespace BetterBanter.Core.Tests;

public class GiftRulesTests
{
    private static GiftOpportunity Opportunity(Action<GiftOpportunity>? configure = null)
    {
        var opportunity = new GiftOpportunity { VillagerTakesGifts = true, ItemCanBeGifted = true, HasMet = true };
        configure?.Invoke(opportunity);
        return opportunity;
    }

    [Fact]
    public void A_first_gift_of_the_day_and_week_is_possible()
    {
        Assert.True(GiftRules.IsPossible(Opportunity()));
        Assert.True(GiftRules.IsPossible(Opportunity(o => o.GiftsThisWeek = 1)));
    }

    [Fact]
    public void Nothing_is_possible_once_todays_gift_has_been_given()
    {
        Assert.False(GiftRules.IsPossible(Opportunity(o => { o.GiftsToday = 1; o.GiftsThisWeek = 1; })));
        Assert.False(GiftRules.IsPossible(Opportunity(o => { o.GiftsToday = 1; o.GiftsThisWeek = 1; o.IsSpouse = true; })));
        Assert.False(GiftRules.IsPossible(Opportunity(o => { o.GiftsToday = 1; o.GiftsThisWeek = 1; o.IsBirthday = true; })));
    }

    [Fact]
    public void Nothing_is_possible_once_the_weeks_two_gifts_have_been_given()
    {
        Assert.False(GiftRules.IsPossible(Opportunity(o => o.GiftsThisWeek = 2)));
    }

    [Fact]
    public void A_spouse_and_a_birthday_are_not_held_to_the_weekly_limit()
    {
        Assert.True(GiftRules.IsPossible(Opportunity(o => { o.GiftsThisWeek = 2; o.IsSpouse = true; })));
        Assert.True(GiftRules.IsPossible(Opportunity(o => { o.GiftsThisWeek = 2; o.IsBirthday = true; })));
    }

    [Fact]
    public void An_item_the_game_exempts_gets_past_both_limits()
    {
        Assert.True(GiftRules.IsPossible(Opportunity(o => { o.GiftsToday = 1; o.GiftsThisWeek = 2; o.IgnoresLimits = true; })));
    }

    [Fact]
    public void Nothing_is_possible_for_a_stranger_an_ex_or_something_that_is_not_a_gift()
    {
        Assert.False(GiftRules.IsPossible(Opportunity(o => o.HasMet = false)));
        Assert.False(GiftRules.IsPossible(Opportunity(o => o.Divorced = true)));
        Assert.False(GiftRules.IsPossible(Opportunity(o => o.ItemCanBeGifted = false)));
        Assert.False(GiftRules.IsPossible(Opportunity(o => o.VillagerTakesGifts = false)));
        Assert.False(GiftRules.IsPossible(Opportunity(o => { o.Divorced = true; o.IgnoresLimits = true; })));
    }
}

public class GiftPromptTests
{
    private static DialogueContext Context(Action<DialogueContext>? configure = null)
    {
        var context = new DialogueContext
        {
            Card = new CharacterCard
            {
                Name = "Abigail",
                Role = "Pierre and Caroline's daughter, who lives above the general store.",
                Voice = "Casual and quick, with dry humor.",
                Secrets = { new Secret { MinHearts = 8, Topic = "a question about her family", Detail = "She has wondered whether Pierre is really her father." } }
            },
            Facts = new VillagerFacts { DisplayName = "Abigail", Birthday = "Fall 13", Loves = { "Amethyst", "Pumpkin" } },
            State = new VillagerState { Name = "Abigail", Hearts = 4 },
            World = new WorldSnapshot
            {
                Day = 40, Season = "summer", DayOfMonth = 13, Year = 1, Weekday = "Saturday", TimeOfDay = 1430,
                Weather = "raining", Location = "Pierre's General Store", OthersPresent = { "Pierre" },
                FarmerName = "Rowan Hale", FarmName = "Tumbledown", FarmerGender = "woman"
            },
            SampleLines = { "Oh, hey {farmer}. Taking a break from work?" }
        };
        context.Memory.Summary = "Rowan is all right. Brings good rocks.";
        context.Memory.Events.Add(new MemoryEvent { Day = 38, Text = "Rowan brought me a gift: Quartz. I liked it.", Importance = 2 });
        context.Memory.RecentLines.Add(new SaidLine { Day = 39, Text = "Dad's doing inventory again." });
        configure?.Invoke(context);
        return context;
    }

    private static GiftInfo Amethyst(string taste = GiftTaste.Love)
    {
        return new GiftInfo { ItemId = "(O)66", Name = "Amethyst", Description = "A purple variant of quartz.", Category = "Mineral", Taste = taste, StockLine = "I seriously love this! You're the best, {farmer}!" };
    }

    [Fact]
    public void A_gift_request_shares_the_cached_brief_and_the_character_sheet()
    {
        DialogueContext context = Context();
        LlmRequest gift = PromptBuilder.BuildGiftReaction(context, Amethyst());
        LlmRequest line = PromptBuilder.BuildDialogue(context);

        Assert.Equal("gift", gift.Purpose);
        Assert.Same(Brief.Dialogue, gift.System[0].Text);
        Assert.True(gift.System[0].CacheBreakpoint);

        // block for block the same as an everyday line, so on a shared model either reads the brief the other cached
        Assert.Equal(line.System.Select(block => block.Text), gift.System.Select(block => block.Text));
        Assert.Equal(line.System.Select(block => block.Cache), gift.System.Select(block => block.Cache));
    }

    [Fact]
    public void The_scene_says_what_was_given_and_how_they_feel_about_it()
    {
        string scene = PromptBuilder.RenderGiftScene(Context(), Amethyst());

        Assert.Contains("The farmer has just handed Abigail a gift: Amethyst (mineral).", scene);
        Assert.Contains("What it is: A purple variant of quartz.", scene);
        Assert.Contains("Loves it.", scene);
        Assert.Contains("I seriously love this!", scene);
        Assert.Contains("The season is summer, year 1.", scene);
        Assert.Contains("They are friendly and chat when they cross paths.", scene);
        Assert.Contains("Rowan is all right. Brings good rocks.", scene);
        Assert.Contains("Write what Abigail says on being handed the Amethyst.", scene);
    }

    [Theory]
    [InlineData(GiftTaste.Love, "Loves it.")]
    [InlineData(GiftTaste.Like, "Likes it.")]
    [InlineData(GiftTaste.Neutral, "No strong feelings either way.")]
    [InlineData(GiftTaste.Dislike, "Doesn't like it")]
    [InlineData(GiftTaste.Hate, "Can't stand it")]
    [InlineData("something else", "No strong feelings either way.")]
    public void Each_taste_is_described_in_words(string taste, string expected)
    {
        Assert.Contains(expected, PromptBuilder.RenderGiftScene(Context(), Amethyst(taste)));
    }

    [Fact]
    public void A_line_that_will_be_reused_is_given_nothing_that_belongs_to_one_day()
    {
        string scene = PromptBuilder.RenderGiftScene(Context(), Amethyst());

        Assert.DoesNotContain("Saturday", scene);
        Assert.DoesNotContain("2:30", scene);
        Assert.DoesNotContain("raining", scene);
        Assert.DoesNotContain("General Store", scene);
        Assert.DoesNotContain("Pierre", scene);
        Assert.DoesNotContain("Quartz", scene); // remembered moments would date the line
        Assert.DoesNotContain("THE MOMENT", scene);
        Assert.Contains("whenever the farmer brings the same thing again this season", scene);
    }

    [Fact]
    public void Lines_already_said_are_listed_so_the_reaction_does_not_echo_them()
    {
        string scene = PromptBuilder.RenderGiftScene(Context(), Amethyst());

        Assert.Contains("Already said to the farmer. Never repeat or rephrase these:", scene);
        Assert.Contains("\"Dad's doing inventory again.\"", scene);
    }

    [Fact]
    public void A_birthday_present_is_named_as_one()
    {
        string scene = PromptBuilder.RenderGiftScene(Context(c => c.State.IsBirthdayToday = true), Amethyst());

        Assert.Contains("Today is Abigail's birthday, and this is a birthday present.", scene);
    }

    [Fact]
    public void Secrets_are_still_fenced_off()
    {
        string locked = PromptBuilder.RenderGiftScene(Context(), Amethyst());
        string open = PromptBuilder.RenderGiftScene(Context(c => c.State.Hearts = 8), Amethyst());

        Assert.Contains("Keeps private for now", locked);
        Assert.DoesNotContain("really her father", locked);
        Assert.Contains("really her father", open);
    }

    [Fact]
    public void A_second_attempt_carries_the_reason_and_another_language_is_asked_for()
    {
        string scene = PromptBuilder.RenderGiftScene(Context(c =>
        {
            c.RetryReason = "it mentioned the weather.";
            c.World.Language = "German";
        }), Amethyst());

        Assert.Contains("An earlier draft was set aside because it mentioned the weather. Write a different line", scene);
        Assert.Contains("Write the dialogue in German", scene);
    }

    [Fact]
    public void A_gift_with_few_details_still_reads_cleanly()
    {
        string scene = PromptBuilder.RenderGiftScene(Context(), new GiftInfo { Name = "Parsnip", Taste = GiftTaste.Neutral });

        Assert.Contains("a gift: Parsnip.\n", scene);
        Assert.DoesNotContain("What it is", scene);
        Assert.DoesNotContain("stock line", scene);
    }
}

public sealed class GiftReactionMemoryTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "betterbanter-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(this.folder))
            Directory.Delete(this.folder, recursive: true);
    }

    private static GiftReaction Reaction(string itemId = "(O)66", string season = "summer", int year = 1, bool birthday = false, string relationship = RelationshipStatus.Friendly, string text = "You found this in the mines? Okay, I'm impressed.")
    {
        return new GiftReaction { ItemId = itemId, ItemName = "Amethyst", Birthday = birthday, Season = season, Year = year, Relationship = relationship, Mood = "happy", Boxes = { text } };
    }

    [Fact]
    public void A_reaction_is_found_again_for_the_same_item_in_the_same_season()
    {
        var store = new MemoryStore();
        store.RememberGiftReaction("Abigail", Reaction());

        GiftReaction? found = store.FindGiftReaction("Abigail", "(O)66", "Amethyst", birthday: false, "Summer", 1, RelationshipStatus.Friendly);

        Assert.NotNull(found);
        Assert.Equal("happy", found!.Mood);
        Assert.Equal("You found this in the mines? Okay, I'm impressed.", Assert.Single(found.Boxes));
    }

    [Fact]
    public void A_reaction_is_not_used_for_another_item_villager_season_or_year()
    {
        var store = new MemoryStore();
        store.RememberGiftReaction("Abigail", Reaction());

        Assert.Null(store.FindGiftReaction("Abigail", "(O)276", "Amethyst", false, "summer", 1, RelationshipStatus.Friendly));
        Assert.Null(store.FindGiftReaction("Sebastian", "(O)66", "Amethyst", false, "summer", 1, RelationshipStatus.Friendly));
        Assert.Null(store.FindGiftReaction("Abigail", "(O)66", "Amethyst", false, "fall", 1, RelationshipStatus.Friendly));
        Assert.Null(store.FindGiftReaction("Abigail", "(O)66", "Amethyst", false, "summer", 2, RelationshipStatus.Friendly));
    }

    [Fact]
    public void Items_that_share_an_id_but_not_a_name_each_get_their_own_reaction()
    {
        var store = new MemoryStore();
        store.RememberGiftReaction("Leah", new GiftReaction { ItemId = "(O)348", ItemName = "Blueberry Wine", Season = "summer", Year = 1, Relationship = RelationshipStatus.Friendly, Boxes = { "Blueberry. Good year for them." } });
        store.RememberGiftReaction("Leah", new GiftReaction { ItemId = "(O)348", ItemName = "Starfruit Wine", Season = "summer", Year = 1, Relationship = RelationshipStatus.Friendly, Boxes = { "Starfruit? You're spoiling me." } });

        Assert.Equal("Blueberry. Good year for them.", store.FindGiftReaction("Leah", "(O)348", "Blueberry Wine", false, "summer", 1, RelationshipStatus.Friendly)!.Boxes[0]);
        Assert.Equal("Starfruit? You're spoiling me.", store.FindGiftReaction("Leah", "(O)348", "starfruit wine", false, "summer", 1, RelationshipStatus.Friendly)!.Boxes[0]);
        Assert.Null(store.FindGiftReaction("Leah", "(O)348", "Melon Wine", false, "summer", 1, RelationshipStatus.Friendly));
    }

    [Fact]
    public void A_birthday_reaction_and_an_everyday_one_are_kept_apart()
    {
        var store = new MemoryStore();
        store.RememberGiftReaction("Abigail", Reaction(text: "Nice."));
        store.RememberGiftReaction("Abigail", Reaction(birthday: true, text: "You remembered!"));

        Assert.Equal("Nice.", store.FindGiftReaction("Abigail", "(O)66", "Amethyst", false, "summer", 1, RelationshipStatus.Friendly)!.Boxes[0]);
        Assert.Equal("You remembered!", store.FindGiftReaction("Abigail", "(O)66", "Amethyst", true, "summer", 1, RelationshipStatus.Friendly)!.Boxes[0]);
    }

    [Fact]
    public void A_reaction_written_before_they_were_a_couple_is_not_reused_after()
    {
        var store = new MemoryStore();
        store.RememberGiftReaction("Abigail", Reaction());

        Assert.Null(store.FindGiftReaction("Abigail", "(O)66", "Amethyst", false, "summer", 1, RelationshipStatus.Dating));

        store.RememberGiftReaction("Abigail", Reaction(relationship: RelationshipStatus.Dating, text: "For me? Come here."));

        Assert.Equal("For me? Come here.", store.FindGiftReaction("Abigail", "(O)66", "Amethyst", false, "summer", 1, RelationshipStatus.Dating)!.Boxes[0]);
        Assert.Single(store.Get("Abigail").GiftReactions);
    }

    [Fact]
    public void A_new_season_clears_out_the_old_seasons_reactions()
    {
        var store = new MemoryStore();
        store.RememberGiftReaction("Abigail", Reaction("(O)66"));
        store.RememberGiftReaction("Abigail", Reaction("(O)276"));
        store.RememberGiftReaction("Abigail", Reaction("(O)84", season: "fall"));

        GiftReaction kept = Assert.Single(store.Get("Abigail").GiftReactions);
        Assert.Equal("(O)84", kept.ItemId);
    }

    [Fact]
    public void Only_so_many_reactions_are_kept_for_one_villager()
    {
        var store = new MemoryStore();
        for (int i = 0; i < MemoryStore.MaxGiftReactions + 5; i++)
            store.RememberGiftReaction("Abigail", Reaction($"(O){i}"));

        List<GiftReaction> kept = store.Get("Abigail").GiftReactions;
        Assert.Equal(MemoryStore.MaxGiftReactions, kept.Count);
        Assert.Equal("(O)5", kept[0].ItemId);
    }

    [Fact]
    public void Reactions_are_saved_with_the_villager_and_forgotten_with_them()
    {
        var store = new MemoryStore();
        store.RememberGiftReaction("Abigail", Reaction());
        store.Save(this.folder, throughDay: 40);

        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 41);
        GiftReaction? found = loaded.FindGiftReaction("Abigail", "(O)66", "Amethyst", false, "summer", 1, RelationshipStatus.Friendly);

        Assert.NotNull(found);
        Assert.Equal("Amethyst", found!.ItemName);

        loaded.Forget("Abigail");
        Assert.Null(loaded.FindGiftReaction("Abigail", "(O)66", "Amethyst", false, "summer", 1, RelationshipStatus.Friendly));
    }

    [Fact]
    public void A_memory_file_from_before_gift_reactions_still_loads()
    {
        var store = new MemoryStore();
        store.RememberLine("Abigail", 3, "Hey.");
        store.Save(this.folder, throughDay: 3);

        string file = Directory.GetFiles(this.folder, "*.json").Single(path => Path.GetFileName(path).StartsWith("Abigail", StringComparison.OrdinalIgnoreCase));
        string json = File.ReadAllText(file);
        Assert.Contains("GiftReactions", json);
        File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(json, @",\s*""GiftReactions"":\s*\[\s*\]", ""));
        Assert.DoesNotContain("GiftReactions", File.ReadAllText(file));

        var loaded = new MemoryStore();
        var errors = new List<string>();
        loaded.Load(this.folder, currentDay: 4, errors.Add);

        Assert.Empty(errors);
        Assert.Empty(loaded.Get("Abigail").GiftReactions);
        Assert.Single(loaded.Get("Abigail").RecentLines);
    }
}

public class GiftKeyTests
{
    private static readonly string[] BookTags = { "book_item", "category_books" };

    [Fact]
    public void The_item_itself_comes_first_then_taste_and_kind_then_kind_alone()
    {
        List<string> keys = GiftKeys.ForItem(GiftKeys.Accept, "(O)Book_Void", BookTags, GiftTaste.Hate).ToList();

        Assert.Equal(new[]
        {
            "AcceptGift_(O)Book_Void",
            "AcceptGift_Hated_book_item",
            "AcceptGift_Negative_book_item",
            "AcceptGift_Hated_category_books",
            "AcceptGift_Negative_category_books",
            "AcceptGift_book_item",
            "AcceptGift_category_books"
        }, keys);
    }

    [Theory]
    [InlineData(GiftTaste.Love, "Loved", "Positive")]
    [InlineData(GiftTaste.Like, "Liked", "Positive")]
    [InlineData(GiftTaste.Neutral, "Neutral", "Positive")]
    [InlineData(GiftTaste.Dislike, "Disliked", "Negative")]
    [InlineData(GiftTaste.Hate, "Hated", "Negative")]
    public void Each_taste_has_its_own_word_and_a_broad_one_to_fall_back_on(string taste, string exact, string broad)
    {
        Assert.Equal(new[] { exact, broad }, GiftKeys.TasteWords(taste));
    }

    [Fact]
    public void A_line_written_for_a_taste_and_a_kind_of_item_is_found_only_for_that_taste()
    {
        // Alex has a line of his own for being handed a book he doesn't care for
        var sheet = new Dictionary<string, string> { ["AcceptGift_Negative_book_item"] = "A book? Uh... thanks, I guess." };

        Assert.Contains(GiftKeys.ForItem(GiftKeys.Accept, "(O)Book_Void", BookTags, GiftTaste.Dislike), sheet.ContainsKey);
        Assert.Contains(GiftKeys.ForItem(GiftKeys.Accept, "(O)Book_Void", BookTags, GiftTaste.Hate), sheet.ContainsKey);
        Assert.DoesNotContain(GiftKeys.ForItem(GiftKeys.Accept, "(O)Book_Void", BookTags, GiftTaste.Love), sheet.ContainsKey);
        Assert.DoesNotContain(GiftKeys.ForItem(GiftKeys.AcceptBirthday, "(O)Book_Void", BookTags, GiftTaste.Dislike), sheet.ContainsKey);
    }

    [Fact]
    public void Keys_that_are_not_split_by_taste_leave_the_taste_out()
    {
        List<string> keys = GiftKeys.ForItem("RejectItem_", "(O)74", new[] { "item_prismatic_shard" }).ToList();

        Assert.Equal(new[] { "RejectItem_(O)74", "RejectItem_item_prismatic_shard" }, keys);
    }

    [Fact]
    public void The_general_line_for_a_taste_is_looked_for_before_the_one_for_any_gift()
    {
        Assert.Equal(
            new[] { "AcceptBirthdayGift_Loved", "AcceptBirthdayGift_Positive", "AcceptBirthdayGift" },
            GiftKeys.ForTaste(GiftKeys.Prefix(birthday: true), GiftTaste.Love).ToList());
        Assert.Equal(
            new[] { "AcceptGift_Disliked", "AcceptGift_Negative", "AcceptGift" },
            GiftKeys.ForTaste(GiftKeys.Prefix(birthday: false), GiftTaste.Dislike).ToList());
    }
}
