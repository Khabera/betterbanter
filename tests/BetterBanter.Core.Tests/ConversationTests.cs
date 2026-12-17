using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Prompting;
using BetterBanter.Core.World;

namespace BetterBanter.Core.Tests;

public class TopicTests
{
    [Theory]
    [InlineData("  the frogs by the lake.  ", "the frogs by the lake")]
    [InlineData("**Dad's inventory day**", "Dad's inventory day")]
    [InlineData("\"missing the city\"", "missing the city")]
    [InlineData("a new song\nfor the band", "a new song for the band")]
    [InlineData("nothing", "")]
    [InlineData("Nothing in particular.", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void The_writers_note_is_tidied_into_a_plain_phrase(string? raw, string expected)
    {
        Assert.Equal(expected, Topics.Clean(raw));
    }

    [Fact]
    public void A_long_note_is_cut_at_a_word()
    {
        string clean = Topics.Clean("the trouble with keeping the saloon's cellar dry through a wet spring when nobody will lend a hand with the barrels");

        Assert.True(clean.Length <= Topics.MaxLength);
        Assert.EndsWith("when", clean.Split(' ')[^1].Length > 0 ? clean[^4..] : clean);
        Assert.DoesNotContain("  ", clean);
    }

    [Theory]
    [InlineData("the frogs by the lake", "frogs at the lake", true)]
    [InlineData("Dad's inventory day", "dad doing inventory", true)]
    [InlineData("the rain", "The rain.", true)]
    [InlineData("Pierre's prices", "Pierre's prices at the store", true)]
    [InlineData("the rain", "the roof leaking in the rain", false)]
    [InlineData("the frogs by the lake", "band practice", false)]
    [InlineData("Pierre", "Pierre's prices", false)]
    [InlineData("", "the rain", false)]
    public void Two_notes_name_the_same_subject_when_their_meaningful_words_overlap(string a, string b, bool same)
    {
        Assert.Equal(same, Topics.Same(a, b));
        Assert.Equal(same, Topics.Same(b, a));
    }

    [Fact]
    public void Recent_subjects_come_most_recent_first_and_each_only_once()
    {
        var memory = new VillagerMemory();
        memory.RecentLines.Add(new SaidLine { Day = 2, Text = "a", Topic = "something from last season" });
        memory.RecentLines.Add(new SaidLine { Day = 30, Text = "b", Topic = "the frogs by the lake" });
        memory.RecentLines.Add(new SaidLine { Day = 33, Text = "c", Topic = "" });
        memory.RecentLines.Add(new SaidLine { Day = 36, Text = "d", Topic = "band practice" });
        memory.RecentLines.Add(new SaidLine { Day = 39, Text = "e", Topic = "frogs at the lake" });

        List<SaidLine> recent = Topics.Recent(memory, today: 40);

        Assert.Equal(new[] { "frogs at the lake", "band practice" }, recent.Select(line => line.Topic));
        Assert.Equal(39, recent[0].Day);
    }

    [Fact]
    public void Only_so_many_subjects_are_listed()
    {
        var memory = new VillagerMemory();
        string[] subjects = { "apples", "boots", "carp", "drums", "eels", "ferns", "geodes", "hops", "iron", "jam", "kale", "leeks", "melons", "nets", "ore" };
        for (int i = 0; i < subjects.Length; i++)
            memory.RecentLines.Add(new SaidLine { Day = 20 + i, Text = "line " + i, Topic = subjects[i] });

        List<SaidLine> recent = Topics.Recent(memory, today: 40);

        Assert.Equal(Topics.ListedCount, recent.Count);
        Assert.Equal("ore", recent[0].Topic);
    }
}

public class FollowUpTests
{
    private static VillagerMemory Memory(params SaidLine[] lines)
    {
        var memory = new VillagerMemory { Name = "Sam" };
        memory.RecentLines.AddRange(lines);
        return memory;
    }

    private static SaidLine Line(int day, string topic = "Vincent and the amp cables", bool isFollowUp = false, int followedUpDay = -1)
    {
        return new SaidLine { Day = day, Text = $"said on day {day}", Topic = topic, IsFollowUp = isFollowUp, FollowedUpDay = followedUpDay };
    }

    [Fact]
    public void A_thread_is_open_when_it_has_a_subject_is_from_an_earlier_day_and_has_not_been_picked_up()
    {
        Assert.True(FollowUps.IsOpen(Line(38), today: 40));
        Assert.True(FollowUps.IsOpen(Line(40 - FollowUps.MaxAgeDays), today: 40));

        Assert.False(FollowUps.IsOpen(Line(40), today: 40));                         // said today
        Assert.False(FollowUps.IsOpen(Line(40 - FollowUps.MaxAgeDays - 1), today: 40)); // too long ago
        Assert.False(FollowUps.IsOpen(Line(38, topic: ""), today: 40));              // nothing to come back to
        Assert.False(FollowUps.IsOpen(Line(38, followedUpDay: 39), today: 40));      // already picked up
        Assert.False(FollowUps.IsOpen(Line(38, isFollowUp: true), today: 40));       // was itself a follow-up
    }

    [Fact]
    public void Nothing_is_picked_when_there_is_nothing_open_or_the_chance_is_zero()
    {
        Assert.Null(FollowUps.Pick(Memory(), today: 40, chance: 1, seed: 1));
        Assert.Null(FollowUps.Pick(Memory(Line(40), Line(38, topic: "")), today: 40, chance: 1, seed: 1));
        Assert.Null(FollowUps.Pick(Memory(Line(38)), today: 40, chance: 0, seed: 1));
    }

    [Fact]
    public void With_certainty_an_open_thread_is_always_picked()
    {
        VillagerMemory memory = Memory(Line(30), Line(36, "band practice"), Line(39, "the new skateboard"), Line(40, "said today"));

        for (int seed = 0; seed < 50; seed++)
        {
            SaidLine? picked = FollowUps.Pick(memory, today: 40, chance: 1, seed);
            Assert.NotNull(picked);
            Assert.True(FollowUps.IsOpen(picked!, 40));
        }
    }

    [Fact]
    public void The_same_seed_makes_the_same_choice_so_a_second_attempt_does_not_change_course()
    {
        VillagerMemory memory = Memory(Line(30), Line(36, "band practice"), Line(39, "the new skateboard"));

        for (int seed = 0; seed < 20; seed++)
            Assert.Same(FollowUps.Pick(memory, 40, 0.5, seed), FollowUps.Pick(memory, 40, 0.5, seed));
    }

    [Fact]
    public void Follow_ups_happen_about_as_often_as_asked()
    {
        VillagerMemory memory = Memory(Line(38));

        int picked = Enumerable.Range(0, 2000).Count(seed => FollowUps.Pick(memory, 40, 0.25, seed) != null);

        Assert.InRange(picked, 400, 600);
    }

    [Fact]
    public void Something_from_yesterday_is_likelier_than_something_from_a_fortnight_ago()
    {
        VillagerMemory memory = Memory(Line(27, "an old thread"), Line(39, "a fresh thread"));

        int fresh = Enumerable.Range(0, 1000).Count(seed => FollowUps.Pick(memory, 40, 1, seed)!.Topic == "a fresh thread");

        Assert.InRange(fresh, 800, 990);
    }
}

public class ConversationPromptTests
{
    private static DialogueContext Context(Action<DialogueContext>? configure = null)
    {
        var context = new DialogueContext
        {
            Card = new CharacterCard { Name = "Sam", Role = "Jodi's older son, who plays guitar.", Voice = "Easygoing and upbeat." },
            Facts = new VillagerFacts { DisplayName = "Sam" },
            State = new VillagerState { Name = "Sam", Hearts = 4 },
            World = new WorldSnapshot
            {
                Day = 40, Season = "summer", DayOfMonth = 13, Year = 1, Weekday = "Saturday", TimeOfDay = 1430,
                Weather = "raining", Location = "Pelican Town", Outdoors = true, OthersPresent = { "Vincent" },
                FarmerName = "Rowan", FarmName = "Tumbledown", FarmerHolding = "Parsnip"
            }
        };
        configure?.Invoke(context);
        return context;
    }

    private static string Section(string scene, string heading)
    {
        int start = scene.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, $"no section '{heading}'");
        int end = scene.IndexOf("\n\n", start, StringComparison.Ordinal);
        return end < 0 ? scene[start..] : scene[start..end];
    }

    [Fact]
    public void The_moment_is_labelled_as_background()
    {
        string moment = Section(PromptBuilder.RenderScene(Context()), "THE MOMENT");

        Assert.Contains("Background. The line must not contradict it and needn't mention any of it.", moment);
        Assert.Contains("Weather: raining", moment);
        Assert.Contains("Also here: Vincent.", moment);
        Assert.Contains("The farmer is carrying Parsnip.", moment);
    }

    [Fact]
    public void Memory_is_labelled_as_background_too()
    {
        string scene = PromptBuilder.RenderScene(Context(c => c.Memory.Summary = "Rowan is all right."));

        Assert.Contains("WHAT SAM REMEMBERS\nBackground as well. Most lines touch none of it.\n", scene);
    }

    [Fact]
    public void An_ordinary_day_has_nothing_marked_as_worth_a_mention()
    {
        Assert.DoesNotContain("WORTH A MENTION TODAY", PromptBuilder.RenderScene(Context()));
    }

    [Fact]
    public void What_is_out_of_the_ordinary_is_set_apart_from_the_background()
    {
        string scene = PromptBuilder.RenderScene(Context(c =>
        {
            c.State.IsBirthdayToday = true;
            c.State.GiftedToday = true;
            c.World.FestivalTomorrow = "the Luau";
        }));

        string notable = Section(scene, "WORTH A MENTION TODAY");
        Assert.Contains("so Sam may well bring one up. One at most.", notable);
        Assert.Contains("- Today is Sam's birthday.", notable);
        Assert.Contains("- Tomorrow is the Luau.", notable);
        Assert.Contains("- The farmer gave Sam something earlier today.", notable);

        string moment = Section(scene, "THE MOMENT");
        Assert.DoesNotContain("birthday", moment);
        Assert.DoesNotContain("Luau", moment);
        Assert.True(scene.IndexOf("THE MOMENT", StringComparison.Ordinal) < scene.IndexOf("WORTH A MENTION TODAY", StringComparison.Ordinal));
        Assert.True(scene.IndexOf("WORTH A MENTION TODAY", StringComparison.Ordinal) < scene.IndexOf("SAM AND THE FARMER", StringComparison.Ordinal));
    }

    [Fact]
    public void A_festival_today_is_worth_a_mention()
    {
        string scene = PromptBuilder.RenderScene(Context(c => c.World.FestivalToday = "the Egg Festival"));

        Assert.Contains("- Today is the Egg Festival.", Section(scene, "WORTH A MENTION TODAY"));
    }

    [Fact]
    public void A_festival_that_runs_for_several_days_is_not_announced_twice()
    {
        string midway = PromptBuilder.RenderScene(Context(c =>
        {
            c.World.FestivalToday = "the Night Market";
            c.World.FestivalTomorrow = "the Night Market";
        }));
        string eve = PromptBuilder.RenderScene(Context(c => c.World.FestivalTomorrow = "the Desert Festival"));

        Assert.Contains("- Today is the Night Market.", Section(midway, "WORTH A MENTION TODAY"));
        Assert.DoesNotContain("Tomorrow is", midway);
        Assert.Contains("- Tomorrow is the Desert Festival.", Section(eve, "WORTH A MENTION TODAY"));
    }

    [Theory]
    [InlineData("Egg Festival", "the Egg Festival")]
    [InlineData("Luau", "the Luau")]
    [InlineData("Desert Festival", "the Desert Festival")]
    [InlineData("Trout Derby", "the Trout Derby")]
    [InlineData("Night Market", "the Night Market")]
    [InlineData("Feast of the Winter Star", "the Feast of the Winter Star")]
    [InlineData("Spirit's Eve", "Spirit's Eve")]
    [InlineData("SquidFest", "SquidFest")]
    [InlineData("the Flower Dance", "the Flower Dance")]
    [InlineData("  ", "")]
    public void Festival_names_read_the_way_they_are_said(string name, string expected)
    {
        Assert.Equal(expected, FestivalNames.InSentence(name));
    }

    [Fact]
    public void Festival_names_in_other_languages_are_left_as_the_game_gives_them()
    {
        Assert.Equal("Eierfest", FestivalNames.InSentence("Eierfest", english: false));
    }

    [Fact]
    public void The_brief_names_every_festival_on_the_calendar()
    {
        // the Desert Festival, the Trout Derby and SquidFest arrived with Stardew Valley 1.6
        foreach (string festival in new[]
                 {
                     "the Egg Festival", "the Desert Festival", "the Flower Dance", "the Luau", "the Trout Derby",
                     "the Dance of the Moonlight Jellies", "the Stardew Valley Fair", "Spirit's Eve", "the Festival of Ice",
                     "SquidFest", "the Night Market", "the Feast of the Winter Star"
                 })
        {
            Assert.Contains(festival, Brief.Dialogue);
        }
    }

    [Fact]
    public void What_was_said_and_the_subjects_raised_are_listed_so_neither_comes_round_again()
    {
        string scene = PromptBuilder.RenderScene(Context(c =>
        {
            c.Memory.RecentLines.Add(new SaidLine { Day = 36, Text = "Vincent got into my amp cables again.", Topic = "Vincent and the amp cables" });
            c.Memory.RecentLines.Add(new SaidLine { Day = 39, Text = "Band practice ran late. Mom was not thrilled.", Topic = "band practice running late" });
        }));

        string said = Section(scene, "WHAT SAM HAS ALREADY SAID TO THE FARMER");
        Assert.Contains("- Never repeat or rephrase these:", said);
        Assert.Contains("  - 4 days ago: \"Vincent got into my amp cables again.\"", said);
        Assert.Contains("  - yesterday: \"Band practice ran late. Mom was not thrilled.\"", said);
        Assert.Contains("- Subjects already raised, most recent first. Choose something that isn't among them: band practice running late (yesterday); Vincent and the amp cables (4 days ago).", said);
        Assert.DoesNotContain("PICK UP A THREAD", scene);
    }

    [Fact]
    public void Nothing_is_listed_before_the_villager_has_said_anything()
    {
        Assert.DoesNotContain("HAS ALREADY SAID", PromptBuilder.RenderScene(Context()));
    }

    [Fact]
    public void Lines_from_before_subjects_were_kept_are_still_listed()
    {
        string scene = PromptBuilder.RenderScene(Context(c => c.Memory.RecentLines.Add(new SaidLine { Day = 39, Text = "Band practice ran late." })));

        Assert.Contains("\"Band practice ran late.\"", scene);
        Assert.DoesNotContain("Subjects already raised", scene);
    }

    [Fact]
    public void Only_the_last_few_lines_are_quoted_but_older_subjects_are_still_named()
    {
        string scene = PromptBuilder.RenderScene(Context(c =>
        {
            string[] subjects = { "apples", "boots", "carp", "drums", "eels", "ferns", "geodes", "hops" };
            for (int i = 0; i < subjects.Length; i++)
                c.Memory.RecentLines.Add(new SaidLine { Day = 30 + i, Text = $"A line about {subjects[i]}.", Topic = subjects[i] });
        }));

        Assert.DoesNotContain("\"A line about apples.\"", scene);
        Assert.DoesNotContain("\"A line about boots.\"", scene);
        Assert.Contains("\"A line about carp.\"", scene);
        Assert.Contains("boots (last week); apples (last week).", scene);
    }

    [Fact]
    public void A_thread_to_pick_up_is_quoted_and_its_subject_is_taken_off_the_list_to_avoid()
    {
        string scene = PromptBuilder.RenderScene(Context(c =>
        {
            var earlier = new SaidLine { Day = 36, Text = "Vincent got into my amp cables again.", Topic = "Vincent and the amp cables" };
            c.Memory.RecentLines.Add(earlier);
            c.Memory.RecentLines.Add(new SaidLine { Day = 39, Text = "Band practice ran late.", Topic = "band practice running late" });
            c.FollowUp = earlier;
        }));

        string thread = Section(scene, "PICK UP A THREAD");
        Assert.Contains("- 4 days ago Sam said to the farmer: \"Vincent got into my amp cables again.\"", thread);
        Assert.Contains("- That was about: Vincent and the amp cables.", thread);
        Assert.Contains("This time Sam comes back to it", thread);

        string said = Section(scene, "WHAT SAM HAS ALREADY SAID TO THE FARMER");
        Assert.Contains("Choose something that isn't among them: band practice running late (yesterday).", said);
        Assert.Contains("\"Vincent got into my amp cables again.\"", said); // still not to be reworded

        Assert.True(scene.IndexOf("PICK UP A THREAD", StringComparison.Ordinal) > scene.IndexOf("HAS ALREADY SAID", StringComparison.Ordinal));
        Assert.EndsWith("Write what Sam says now.", scene);
    }

    [Fact]
    public void The_brief_says_that_what_it_is_told_is_background()
    {
        Assert.Contains("Nearly all of it is background.", Brief.Dialogue);
        Assert.Contains("So most good lines use nothing from the scene and nothing from memory.", Brief.Dialogue);
        Assert.Contains("A line holds one detail from the scene or one from memory, never both, and usually neither.", Brief.Dialogue);
        Assert.DoesNotContain("Choose one thing from the moment and let the line be about that.", Brief.Dialogue);
    }

    [Fact]
    public void The_brief_uses_the_same_headings_the_scene_does()
    {
        string scene = PromptBuilder.RenderScene(Context(c =>
        {
            var earlier = new SaidLine { Day = 36, Text = "Vincent got into my amp cables again.", Topic = "Vincent and the amp cables" };
            c.Memory.RecentLines.Add(earlier);
            c.FollowUp = earlier;
            c.State.IsBirthdayToday = true;
        }));

        Assert.Contains("PICK UP A THREAD", Brief.Dialogue);
        Assert.Contains("PICK UP A THREAD", scene);
        Assert.Contains("worth a mention today", Brief.Dialogue);
        Assert.Contains("WORTH A MENTION TODAY", scene);
        Assert.Contains("Keeps private", Brief.Dialogue);
    }

    [Fact]
    public void The_brief_asks_for_a_note_on_what_the_line_is_about()
    {
        Assert.Contains("mood: neutral\nabout: a few words for the subject\nThe words the villager says.", Brief.Dialogue);
        Assert.Contains("the player never sees it", Brief.Dialogue);
    }

    [Fact]
    public void A_gift_reaction_is_not_asked_to_avoid_subjects_or_pick_up_threads()
    {
        DialogueContext context = Context(c =>
        {
            var earlier = new SaidLine { Day = 36, Text = "Vincent got into my amp cables again.", Topic = "Vincent and the amp cables" };
            c.Memory.RecentLines.Add(earlier);
            c.FollowUp = earlier;
        });

        string scene = PromptBuilder.RenderGiftScene(context, new GiftInfo { Name = "Pizza", Taste = GiftTaste.Love });

        Assert.Contains("\"Vincent got into my amp cables again.\"", scene);
        Assert.DoesNotContain("Subjects already raised", scene);
        Assert.DoesNotContain("PICK UP A THREAD", scene);
    }
}

public class ConversationFilterTests
{
    private static readonly OutputFilter Filter = new();

    [Fact]
    public void The_note_on_what_a_line_is_about_is_read_and_kept_out_of_the_dialogue()
    {
        FilterResult result = Filter.Check("mood: happy\nabout: the new skateboard ramp\nSebastian helped me build a ramp behind the house. It mostly holds.", new FilterContext());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal("the new skateboard ramp", result.Line!.Topic);
        Assert.Equal(Mood.Happy, result.Line.Mood);
        Assert.Equal("Sebastian helped me build a ramp behind the house. It mostly holds.", Assert.Single(result.Line.Boxes));
    }

    [Theory]
    [InlineData("about: band practice\nmood: neutral\nWe finally got through the whole set without stopping.")]
    [InlineData("mood: neutral\nAbout = band practice.\nWe finally got through the whole set without stopping.")]
    [InlineData("mood: neutral\n**about:** band practice\n\nWe finally got through the whole set without stopping.")]
    [InlineData("mood: neutral\nWe finally got through the whole set without stopping.\nabout: band practice")]
    public void The_note_is_found_wherever_the_writer_puts_it(string draft)
    {
        FilterResult result = Filter.Check(draft, new FilterContext());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal("band practice", result.Line!.Topic);
        Assert.Equal("We finally got through the whole set without stopping.", Assert.Single(result.Line.Boxes));
    }

    [Fact]
    public void A_line_without_a_note_is_still_a_line()
    {
        FilterResult result = Filter.Check("mood: neutral\nWe finally got through the whole set without stopping.", new FilterContext { RecentTopics = { "band practice" } });

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal("", result.Line!.Topic);
    }

    [Fact]
    public void A_two_box_line_keeps_both_boxes_with_a_note_above_them()
    {
        FilterResult result = Filter.Check("mood: sad\nabout: Dad being away\nMom still sets a place for Dad.\n\nShe thinks we don't notice.", new FilterContext());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(2, result.Line!.Boxes.Count);
        Assert.Equal("Dad being away", result.Line.Topic);
    }

    [Fact]
    public void A_draft_that_comes_back_to_a_subject_from_the_last_few_days_is_set_aside()
    {
        var context = new FilterContext { RecentTopics = { "the frogs by the lake", "band practice" } };

        FilterResult result = Filter.Check("mood: neutral\nabout: frogs at the lake\nThose frogs are at it again. I swear they take turns.", context);

        Assert.False(result.Accepted);
        Assert.Contains("comes back to a subject the villager raised only days ago (the frogs by the lake)", result.Reason);
    }

    [Fact]
    public void A_new_subject_is_fine()
    {
        var context = new FilterContext { RecentTopics = { "the frogs by the lake", "band practice" } };

        FilterResult result = Filter.Check("mood: neutral\nabout: the new skateboard ramp\nThe ramp behind the house mostly holds.", context);

        Assert.True(result.Accepted, result.Reason);
    }

    [Fact]
    public void Coming_back_to_a_subject_is_the_point_when_the_villager_was_asked_to()
    {
        var context = new FilterContext { RecentTopics = { "the frogs by the lake", "band practice" }, FollowUpTopic = "the frogs by the lake" };

        FilterResult followUp = Filter.Check("mood: happy\nabout: the frogs at the lake\nThe frogs have gone quiet. I almost miss them.", context);
        FilterResult other = Filter.Check("mood: neutral\nabout: band practice\nWe got through the whole set for once.", context);

        Assert.True(followUp.Accepted, followUp.Reason);
        Assert.False(other.Accepted);
    }
}
