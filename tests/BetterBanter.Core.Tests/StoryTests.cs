using System.Net;
using System.Text;
using System.Text.Json;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Llm;
using BetterBanter.Core.Memory;
using BetterBanter.Core.Prompting;
using BetterBanter.Core.Story;
using BetterBanter.Core.World;

namespace BetterBanter.Core.Tests;

/// <summary>A small fall plan and the rules it is held to, shared by the story tests.</summary>
internal static class StoryFixture
{
    /// <summary>Fall of year 1 is the third season of a save.</summary>
    public const int Fall = 2;

    /// <summary>A day of that fall, as days since the save began.</summary>
    public static int Day(int dayOfMonth) => Fall * StoryBoard.DaysPerSeason + dayOfMonth - 1;

    public const string StewLine = "That stew still isn't right. Too much pepper, I think.";
    public const string StewTopic = "the pumpkin stew";
    public const string OffLine = "Rain again. My knees knew before the sky did.";
    public const string OffTopic = "the weather";

    public static SeasonPlan Plan()
    {
        return new SeasonPlan
        {
            SeasonNumber = Fall,
            Season = "fall",
            Year = 1,
            PlannedDay = Day(1),
            Currents =
            {
                new TownCurrent
                {
                    Id = "c1",
                    Title = "A stew for the fall menu",
                    Summary = "Gus is working out a pumpkin stew for the saloon, and Emily keeps being handed a spoon.",
                    Parts =
                    {
                        new CurrentPart
                        {
                            Villager = "Gus",
                            Stages =
                            {
                                new CueStage { FromDay = 1, Cue = "Has been trying out a pumpkin stew for the saloon's fall menu and can't get the seasoning right.", Tags = { "stew", "seasoning" } },
                                new CueStage { FromDay = 15, Cue = "The pumpkin stew is on the menu at last, and he is quietly pleased with how it is going down.", Tags = { "stew", "menu" } }
                            }
                        },
                        new CurrentPart
                        {
                            Villager = "Emily",
                            Stages =
                            {
                                new CueStage { FromDay = 3, Cue = "Has been Gus's taster for a pumpkin stew all week and is running out of kind things to say about nutmeg.", Tags = { "stew", "nutmeg" } }
                            }
                        }
                    }
                },
                new TownCurrent
                {
                    Id = "c2",
                    Title = "Nets before winter",
                    Summary = "Willy is mending his nets ahead of the cold.",
                    Parts =
                    {
                        new CurrentPart
                        {
                            Villager = "Willy",
                            Stages =
                            {
                                new CueStage { FromDay = 1, Cue = "Has been mending the old nets one by one in the evenings and finding it oddly restful.", Tags = { "nets", "mending" } }
                            }
                        }
                    }
                }
            },
            Beats =
            {
                new Beat { Id = "b1", CurrentId = "c2", Villager = "Willy", FromDay = 8, ToDay = 11, Cue = "Lost a whole evening's mending to a seagull that got into the net shed.", Tags = { "seagull" } },
                new Beat { Id = "b2", Villager = "Robin", FromDay = 5, ToDay = 8, Cue = "Has a splinter under a thumbnail that is making her clumsy and cross with herself.", Tags = { "splinter" } }
            }
        };
    }

    public static StoryBoard Board(Action<StoryLimits>? configure = null, SeasonPlan? plan = null)
    {
        var limits = new StoryLimits();
        configure?.Invoke(limits);

        var board = new StoryBoard { Limits = limits };
        board.Load(new StoryState { Plan = plan ?? Plan() }, Day(1));
        board.BeginDay(Day(1));
        return board;
    }

    public static PlanRules Rules(Action<PlanRules>? configure = null)
    {
        var rules = new PlanRules { Filter = new OutputFilter() };
        foreach (string name in new[] { "Gus", "Emily", "Willy", "Robin", "Leah", "Alex" })
            rules.AddVillager(name);
        rules.AddVillager("Clint", guard: new[] { "Emily" });
        rules.AddVillager("Wizard", "Rasmodius");
        rules.ReservedTerms.AddRange(new[] { "art show", "Pam's tab" });
        rules.FarmerNames.Add("Rowan");
        configure?.Invoke(rules);
        return rules;
    }

    /// <summary>Have a villager say a line that was written with their cue for the day.</summary>
    public static HeardResult Say(StoryBoard board, string name, int day, string line, string topic)
    {
        StoryCue? cue = board.Take(name, day);
        Assert.NotNull(cue);
        return board.Heard(cue!, line, topic, day);
    }

    public static string RepositoryFile(params string[] parts)
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "BetterBanter.sln")))
            folder = folder.Parent;
        Assert.NotNull(folder);
        return Path.Combine(new[] { folder!.FullName }.Concat(parts).ToArray());
    }
}

public class StoryBoardTests
{
    private static int Day(int dayOfMonth) => StoryFixture.Day(dayOfMonth);

    [Fact]
    public void Only_the_villagers_in_the_plan_are_given_a_cue_and_only_once_their_part_has_begun()
    {
        StoryBoard board = StoryFixture.Board();

        StoryCue? gus = board.Peek("Gus", Day(1));
        Assert.NotNull(gus);
        Assert.Contains("pumpkin stew", gus!.Text);
        Assert.Equal("c1", gus.CurrentId);
        Assert.Equal(0, gus.Stage);
        Assert.False(gus.IsBeat);

        Assert.Null(board.Peek("Abigail", Day(1)));
        Assert.Null(board.Peek("Emily", Day(2)));
        Assert.NotNull(board.Peek("Emily", Day(3)));
        Assert.Equal(new[] { "Gus", "Emily", "Willy", "Robin" }, board.Involved());
    }

    [Fact]
    public void Nothing_is_handed_out_without_a_plan_or_for_another_season()
    {
        var empty = new StoryBoard();
        empty.Load(null, Day(1));
        Assert.Null(empty.Peek("Gus", Day(1)));

        StoryBoard board = StoryFixture.Board();
        Assert.Null(board.Peek("Gus", Day(1) + StoryBoard.DaysPerSeason));

        StoryBoard silenced = StoryFixture.Board(limits => limits.MaxCarriersPerDay = 0);
        Assert.Null(silenced.Peek("Gus", Day(1)));
    }

    [Fact]
    public void Once_brought_up_a_part_rests_until_its_next_stage()
    {
        StoryBoard board = StoryFixture.Board();

        HeardResult heard = StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);
        Assert.True(heard.Voiced);
        Assert.Equal(Day(2), board.Plan!.Currents[0].Parts[0].Stages[0].VoicedDay);

        Assert.Null(board.Peek("Gus", Day(2)));
        Assert.Null(board.Peek("Gus", Day(6)));
        Assert.Null(board.Peek("Gus", Day(14)));

        // the second stage, with a note of how the subject was put last time
        StoryCue? later = board.Peek("Gus", Day(15));
        Assert.NotNull(later);
        Assert.Equal(1, later!.Stage);
        Assert.Contains("on the menu at last", later.Text);
        Assert.Equal(StoryFixture.StewTopic, later.EarlierTopic);
    }

    [Fact]
    public void A_cue_the_villager_left_out_comes_back_after_a_few_days_rest()
    {
        StoryBoard board = StoryFixture.Board();

        HeardResult heard = StoryFixture.Say(board, "Gus", Day(2), StoryFixture.OffLine, StoryFixture.OffTopic);
        Assert.False(heard.Voiced);
        Assert.Equal(-1, board.Plan!.Currents[0].Parts[0].Stages[0].VoicedDay);

        Assert.Null(board.Peek("Gus", Day(2))); // one line with a cue a day from any one villager
        Assert.Null(board.Peek("Gus", Day(3)));
        Assert.Null(board.Peek("Gus", Day(4)));
        Assert.NotNull(board.Peek("Gus", Day(5)));
    }

    [Fact]
    public void No_more_than_the_days_few_villagers_carry_a_cue()
    {
        StoryBoard board = StoryFixture.Board(limits => limits.MaxCarriersPerDay = 2);
        board.BeginDay(Day(6));

        // three lines are prepared, since nobody knows yet which the farmer will hear
        StoryCue? gus = board.Take("Gus", Day(6));
        StoryCue? willy = board.Take("Willy", Day(6));
        StoryCue? robin = board.Take("Robin", Day(6));
        Assert.NotNull(gus);
        Assert.NotNull(willy);
        Assert.NotNull(robin);
        Assert.True(robin!.IsBeat);

        Assert.Empty(board.Heard(gus!, StoryFixture.OffLine, StoryFixture.OffTopic, Day(6)).StandDown);

        // the second line heard fills the day, whether or not either brought its cue up,
        // and the third is taken back
        HeardResult second = board.Heard(willy!, "Mended two nets last night. Good for the nerves.", "mending nets", Day(6));
        Assert.Equal(new[] { "Robin" }, second.StandDown);
        Assert.Null(board.Peek("Robin", Day(6)));
        Assert.Null(board.Take("Emily", Day(6)));

        board.BeginDay(Day(7));
        Assert.NotNull(board.Peek("Robin", Day(7)));
    }

    [Fact]
    public void Villagers_who_share_a_current_dont_both_have_a_line_about_it_waiting()
    {
        StoryBoard board = StoryFixture.Board();
        board.BeginDay(Day(4));

        StoryCue? gus = board.Take("Gus", Day(4), minute: 600);
        Assert.NotNull(gus);
        Assert.Null(board.Take("Emily", Day(4), minute: 660));

        // the same villager asking again, for a second draft, keeps the cue
        Assert.Same(gus, board.Take("Gus", Day(4), minute: 630));

        // a line nobody came to hear stops holding the current after a few hours
        StoryCue? emily = board.Take("Emily", Day(4), minute: 630 + StoryBoard.HoldMinutes);
        Assert.NotNull(emily);

        // and when one of the two is heard, the other is taken back: once a day is enough
        HeardResult heard = board.Heard(gus!, StoryFixture.StewLine, StoryFixture.StewTopic, Day(4));
        Assert.Equal(new[] { "Emily" }, heard.StandDown);
        Assert.Null(board.Peek("Emily", Day(4), minute: 900));
        Assert.NotNull(board.Peek("Emily", Day(5)));
    }

    [Fact]
    public void Letting_go_of_a_line_frees_its_current_for_someone_else()
    {
        StoryBoard board = StoryFixture.Board();
        board.BeginDay(Day(4));

        Assert.NotNull(board.Take("Gus", Day(4)));
        Assert.Null(board.Peek("Emily", Day(4)));

        board.Release("Gus");
        Assert.NotNull(board.Peek("Emily", Day(4)));
    }

    [Fact]
    public void A_beat_takes_the_place_of_the_standing_cue_on_its_days_and_fades_if_missed()
    {
        StoryBoard board = StoryFixture.Board();

        Assert.False(board.Peek("Willy", Day(7))!.IsBeat);
        StoryCue? beat = board.Peek("Willy", Day(8));
        Assert.True(beat!.IsBeat);
        Assert.Equal("b1", beat.BeatId);
        Assert.Equal("c2", beat.CurrentId);
        Assert.Contains("seagull", beat.Text);

        Assert.Empty(board.EndDay(Day(7)));
        Assert.Equal(new[] { "b2" }, board.EndDay(Day(8)));
        Assert.Equal(BeatStatus.Dropped, board.Plan!.Beats[1].Status);
        Assert.Null(board.Peek("Robin", Day(8)));

        Assert.Equal(new[] { "b1" }, board.EndDay(Day(11)));
        Assert.False(board.Peek("Willy", Day(12))!.IsBeat);
    }

    [Fact]
    public void A_beat_that_was_heard_is_not_offered_again()
    {
        StoryBoard board = StoryFixture.Board();
        board.BeginDay(Day(8));

        HeardResult heard = StoryFixture.Say(board, "Willy", Day(8), "A seagull got into the net shed last night. Don't ask.", "a seagull in the net shed");
        Assert.True(heard.Voiced);
        Assert.Equal(BeatStatus.Voiced, board.Plan!.Beats[0].Status);
        Assert.Equal(Day(8), board.Plan.Beats[0].StatusDay);

        Assert.Null(board.Peek("Willy", Day(9)));

        // back to the standing cue once he has had a rest, picking up from the seagull
        StoryCue? standing = board.Peek("Willy", Day(11));
        Assert.NotNull(standing);
        Assert.False(standing!.IsBeat);
        Assert.Equal("a seagull in the net shed", standing.EarlierTopic);

        // when its days are over it is not counted among the beats nobody ran into
        Assert.Equal(new[] { "b2" }, board.EndDay(Day(11)));
        Assert.Equal(BeatStatus.Voiced, board.Plan.Beats[0].Status);
    }

    [Fact]
    public void Picking_up_a_thread_about_a_current_brings_where_it_stands_now()
    {
        StoryBoard board = StoryFixture.Board(limits => limits.MaxCarriersPerDay = 1);
        StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);
        board.BeginDay(Day(16));

        Assert.Null(board.ForFollowUp("Gus", Day(2), "Some other line altogether.", Day(16)));
        Assert.Null(board.ForFollowUp("Emily", Day(2), StoryFixture.StewLine, Day(16)));

        StoryCue? cue = board.ForFollowUp("Gus", Day(2), StoryFixture.StewLine, Day(16));
        Assert.NotNull(cue);
        Assert.True(cue!.ForFollowUp);
        Assert.Equal(1, cue.Stage);
        Assert.Contains("on the menu at last", cue.Text);
        Assert.Equal(StoryFixture.StewTopic, cue.EarlierTopic);

        // it rides on a line that was being written anyway, so it doesn't use up the day
        HeardResult heard = board.Heard(cue, "The stew made the menu after all. Folks keep asking for seconds.", "the stew on the menu", Day(16));
        Assert.True(heard.Voiced);
        Assert.NotNull(board.Peek("Willy", Day(16)));

        // and it counts as the second stage having come up
        Assert.Null(board.Peek("Gus", Day(20)));
    }

    [Fact]
    public void A_new_season_files_the_old_plan_away_and_asks_for_another()
    {
        StoryBoard board = StoryFixture.Board();
        StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);
        Assert.False(board.WantsPlan(Day(3)));

        int winter = Day(1) + StoryBoard.DaysPerSeason;
        board.BeginDay(winter);

        Assert.Null(board.Plan);
        Assert.Empty(board.State.Records);
        Assert.Equal(2, board.State.History.Count);
        PastCurrent stew = board.State.History[0];
        Assert.Equal("A stew for the fall menu", stew.Title);
        Assert.Equal("fall", stew.Season);
        Assert.Equal(new[] { "Gus", "Emily" }, stew.Villagers);
        Assert.Equal(1, stew.TimesVoiced);
        Assert.Equal(0, board.State.History[1].TimesVoiced);

        // one try a morning, three in a season, and none once the season is mostly over
        Assert.True(board.WantsPlan(winter));
        board.NoteAttempt(winter);
        Assert.False(board.WantsPlan(winter));
        Assert.True(board.WantsPlan(winter + 1));
        board.NoteAttempt(winter + 1);
        board.NoteAttempt(winter + 2);
        Assert.False(board.WantsPlan(winter + 3));

        board.BeginDay(winter + StoryBoard.DaysPerSeason);
        Assert.True(board.WantsPlan(winter + StoryBoard.DaysPerSeason));

        var late = new StoryBoard();
        late.Load(null, winter + 20);
        late.BeginDay(winter + 20);
        Assert.True(late.WantsPlan(winter + 20));  // day 21
        Assert.False(late.WantsPlan(winter + 21)); // day 22
    }

    [Fact]
    public void History_keeps_only_the_most_recent_currents()
    {
        StoryBoard board = StoryFixture.Board();
        for (int season = StoryFixture.Fall + 1; season < StoryFixture.Fall + 8; season++)
        {
            board.BeginDay(season * StoryBoard.DaysPerSeason);
            SeasonPlan plan = StoryFixture.Plan();
            plan.SeasonNumber = season;
            board.Adopt(plan);
        }

        Assert.Equal(StoryBoard.MaxHistory, board.State.History.Count);
    }

    [Fact]
    public void Loading_an_older_save_winds_back_what_was_heard_but_keeps_the_plan()
    {
        StoryBoard board = StoryFixture.Board();
        StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);
        board.BeginDay(Day(8));
        StoryFixture.Say(board, "Willy", Day(8), "A seagull got into the net shed last night.", "a seagull in the net shed");
        board.EndDay(Day(8));
        board.State.LastReviewDay = Day(8);

        string folder = Path.Combine(Path.GetTempPath(), "betterbanter-story-" + Guid.NewGuid().ToString("N"));
        try
        {
            StoryStore.Save(folder, board.Snapshot(Day(8)));
            Assert.True(File.Exists(Path.Combine(folder, "story", "season.json")));

            // the save is from the morning of day 5
            var earlier = new StoryBoard();
            earlier.Load(StoryStore.Load(folder), Day(5));

            Assert.NotNull(earlier.Plan);
            Assert.Single(earlier.State.Records);
            Assert.Equal(Day(2), earlier.State.Records[0].Day);
            Assert.Equal(Day(2), earlier.Plan!.Currents[0].Parts[0].Stages[0].VoicedDay);
            Assert.Equal(BeatStatus.Pending, earlier.Plan.Beats[0].Status);
            Assert.Equal(BeatStatus.Pending, earlier.Plan.Beats[1].Status);
            Assert.Equal(-1, earlier.Plan.Beats[0].StatusDay);
            Assert.Equal(Day(4), earlier.State.LastReviewDay);
            Assert.Null(earlier.Peek("Gus", Day(5)));
            Assert.NotNull(earlier.Peek("Robin", Day(5)));

            // a save from before the season the plan was made for has no use for it
            var before = new StoryBoard();
            before.Load(StoryStore.Load(folder), Day(1) - 3);
            Assert.Null(before.Plan);
            Assert.Empty(before.State.Records);

            // villagers' memory files live in the same folder and are read without tripping over it
            var memories = new MemoryStore();
            var errors = new List<string>();
            memories.Load(folder, Day(5), errors.Add);
            Assert.Empty(errors);
            Assert.Empty(memories.Names);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_snapshot_leaves_out_what_was_heard_after_the_saved_day()
    {
        StoryBoard board = StoryFixture.Board();
        StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);
        StoryFixture.Say(board, "Willy", Day(3), "Two nets mended last night.", "mending nets");
        board.State.LastReviewDay = Day(3);

        StoryState saved = board.Snapshot(Day(2));
        Assert.Single(saved.Records);
        Assert.Equal("Gus", saved.Records[0].Villager);
        Assert.Equal(Day(2), saved.LastReviewDay);
        Assert.Equal(2, board.State.Records.Count);
    }

    [Fact]
    public void A_missing_or_broken_story_file_starts_afresh()
    {
        string folder = Path.Combine(Path.GetTempPath(), "betterbanter-story-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Null(StoryStore.Load(folder));

            Directory.CreateDirectory(Path.Combine(folder, StoryStore.FolderName));
            File.WriteAllText(StoryStore.PathIn(folder), "{ not json");
            var errors = new List<string>();
            Assert.Null(StoryStore.Load(folder, errors.Add));
            Assert.Single(errors);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_story_file_someone_has_edited_by_hand_is_made_safe_to_use()
    {
        const string edited = """
            {
              "Plan": {
                "SeasonNumber": 2, "Season": "fall", "Year": 1,
                "Currents": [
                  null,
                  { "Id": "c1", "Title": "Nets before winter", "Parts": [
                    { "Villager": "Willy", "Stages": [
                      { "FromDay": 9, "Cue": "Has nearly finished the nets." },
                      { "FromDay": 1, "Cue": "Has been mending the old nets in the evenings.", "Tags": null },
                      { "FromDay": 5, "Cue": "" }
                    ] },
                    { "Villager": "", "Stages": null }
                  ] }
                ],
                "Beats": [ { "Id": "b1", "Villager": "Robin", "Cue": "Has a splinter.", "FromDay": 1, "ToDay": 4, "Status": "who knows", "Tags": null }, { "Id": "b2" } ]
              },
              "Records": null,
              "History": [ null ]
            }
            """;
        StoryState? state = JsonSerializer.Deserialize<StoryState>(edited);

        var board = new StoryBoard();
        board.Load(state, Day(1));

        Assert.Equal(new[] { 1, 9 }, board.Plan!.Currents.Single().Parts.Single().Stages.Select(stage => stage.FromDay));
        Assert.Equal(BeatStatus.Pending, board.Plan.Beats.Single().Status);
        Assert.Empty(board.State.Records);
        Assert.Empty(board.State.History);
        Assert.Contains("mending", board.Peek("Willy", Day(2))!.Text);
        Assert.True(board.Peek("Robin", Day(2))!.IsBeat);
        Assert.NotNull(board.Describe(Day(2)));
    }

    [Fact]
    public void Most_nights_are_not_worth_a_look()
    {
        StoryBoard board = StoryFixture.Board();

        Assert.False(board.ShouldReview(Day(2), eventful: false));
        Assert.True(board.ShouldReview(Day(2), eventful: true));
        Assert.False(board.ShouldReview(Day(28), eventful: true)); // nothing is left to change

        // one line heard is not enough to go on
        StoryFixture.Say(board, "Gus", Day(3), StoryFixture.StewLine, StoryFixture.StewTopic);
        Assert.False(board.ShouldReview(Day(3), eventful: false));

        // two in a day is
        StoryFixture.Say(board, "Willy", Day(3), "Two nets mended last night.", "mending nets");
        Assert.True(board.ShouldReview(Day(3), eventful: false));

        // once looked at, they don't count again
        board.MarkReviewed(Day(3));
        Assert.False(board.ShouldReview(Day(4), eventful: false));
        Assert.Empty(board.LinesToReview());

        // a beat that lapsed tonight might be worth moving
        board.EndDay(Day(8));
        Assert.True(board.ShouldReview(Day(8), eventful: false));
    }

    [Fact]
    public void Lines_heard_add_up_over_several_days_until_there_is_enough_to_look_at()
    {
        StoryBoard board = StoryFixture.Board();
        StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);
        StoryFixture.Say(board, "Willy", Day(3), "Two nets mended last night.", "mending nets");
        Assert.False(board.ShouldReview(Day(3), eventful: false));

        StoryFixture.Say(board, "Emily", Day(4), "If I taste one more spoonful of nutmeg stew I may turn orange.", "tasting the stew");
        Assert.True(board.ShouldReview(Day(4), eventful: false));
        Assert.Equal(3, board.LinesToReview().Count);
    }

    [Fact]
    public void The_nightly_check_can_overrule_the_mods_guess_about_a_line()
    {
        StoryBoard board = StoryFixture.Board();
        PlanRules rules = StoryFixture.Rules();

        // the mod thought Gus left it out; the check says the line was about it after all
        StoryFixture.Say(board, "Gus", Day(2), "Something in the kitchen won't come right, and it's keeping me up.", "trouble in the kitchen");
        // and it thought Willy brought his up, when the word was a coincidence
        StoryFixture.Say(board, "Willy", Day(2), "Kids these days think fish come in nets from the shop.", "kids and fishing");

        List<CueRecord> shown = board.LinesToReview();
        Assert.False(shown[0].Voiced);
        Assert.True(shown[1].Voiced);

        List<string> notes = board.Apply(new NightlyDecision { Touched = { "L1" } }, shown, Day(2), rules);

        Assert.Equal(2, notes.Count);
        Assert.True(shown[0].Voiced);
        Assert.False(shown[1].Voiced);
        Assert.Equal(Day(2), board.Plan!.Currents[0].Parts[0].Stages[0].VoicedDay);
        Assert.Equal(-1, board.Plan.Currents[1].Parts[0].Stages[0].VoicedDay);
        Assert.All(shown, record => Assert.True(record.Reviewed));
        Assert.Equal(Day(2), board.State.LastReviewDay);

        // so Gus rests and Willy's part is still to come
        Assert.Null(board.Peek("Gus", Day(6)));
        Assert.NotNull(board.Peek("Willy", Day(6)));
    }

    [Fact]
    public void A_missed_beat_can_be_moved_but_not_for_ever()
    {
        StoryBoard board = StoryFixture.Board();
        PlanRules rules = StoryFixture.Rules();
        board.EndDay(Day(8));
        Beat splinter = board.Plan!.Beats[1];
        Assert.Equal(BeatStatus.Dropped, splinter.Status);

        var move = new NightlyDecision { Changes = { new NightlyChange { Target = "b2", Action = "move", FromDay = 10, ToDay = 12 } } };
        List<string> notes = board.Apply(move, Array.Empty<CueRecord>(), Day(8), rules);

        Assert.Single(notes);
        Assert.Equal(BeatStatus.Pending, splinter.Status);
        Assert.Equal(10, splinter.FromDay);
        Assert.Equal(12, splinter.ToDay);
        Assert.Equal(1, splinter.Moves);
        Assert.NotNull(board.Peek("Robin", Day(10)));

        // a window that starts in the past is pulled forward to tomorrow, and kept a few days wide
        move.Changes[0].FromDay = 2;
        move.Changes[0].ToDay = 2;
        board.Apply(move, Array.Empty<CueRecord>(), Day(12), rules);
        Assert.Equal(13, splinter.FromDay);
        Assert.Equal(15, splinter.ToDay);

        notes = board.Apply(move, Array.Empty<CueRecord>(), Day(15), rules);
        Assert.Contains("not moved again", notes.Single());
        Assert.Equal(2, splinter.Moves);
    }

    [Fact]
    public void The_nightly_check_can_drop_a_beat_retire_a_current_and_move_a_part_along()
    {
        StoryBoard board = StoryFixture.Board();
        PlanRules rules = StoryFixture.Rules();

        var decision = new NightlyDecision
        {
            Changes =
            {
                new NightlyChange { Target = "b2", Action = "drop" },
                new NightlyChange { Target = "c2", Action = "retire" },
                new NightlyChange { Target = "c1", Action = "reword", Villager = "Gus", Cue = "Has given up on nutmeg and gone back to his mother's way with pumpkin, which is working.", Tags = { "Nutmeg", "pumpkin" } }
            }
        };
        List<string> notes = board.Apply(decision, Array.Empty<CueRecord>(), Day(4), rules);

        Assert.Equal(3, notes.Count);
        Assert.Equal(BeatStatus.Dropped, board.Plan!.Beats[1].Status);

        // retiring a current takes its waiting beats with it
        Assert.False(board.Plan.Currents[1].IsRunning());
        Assert.Equal(BeatStatus.Dropped, board.Plan.Beats[0].Status);
        Assert.Null(board.Peek("Willy", Day(9)));
        Assert.Equal(new[] { "Gus", "Emily" }, board.Involved());

        // the new wording takes over tomorrow, and what was planned for later still follows
        List<CueStage> stages = board.Plan.Currents[0].Parts[0].Stages;
        Assert.Equal(new[] { 1, 5, 15 }, stages.Select(stage => stage.FromDay));
        Assert.Equal(new[] { "nutmeg", "pumpkin" }, stages[1].Tags);
        Assert.Contains("seasoning", board.Peek("Gus", Day(4))!.Text);
        Assert.Contains("mother's way", board.Peek("Gus", Day(5))!.Text);
    }

    [Fact]
    public void Whatever_the_nightly_check_writes_is_held_to_the_same_rules_as_the_plan()
    {
        StoryBoard board = StoryFixture.Board(limits => limits.MaxBeats = 3);
        PlanRules rules = StoryFixture.Rules();

        var decision = new NightlyDecision
        {
            Changes =
            {
                new NightlyChange { Target = "c1", Action = "reword", Villager = "Gus", Cue = "Is planning an art show at the saloon to go with the new menu." },
                new NightlyChange { Target = "c1", Action = "add_beat", Villager = "Marlon", FromDay = 9, ToDay = 11, Cue = "Dropped by for the stew." },
                new NightlyChange { Target = "c1", Action = "add_beat", Villager = "Emily", FromDay = 9, ToDay = 11, Cue = "Hopes the farmer will bring Gus a pumpkin for the stew." },
                new NightlyChange { Target = "c9", Action = "retire" },
                new NightlyChange { Target = "b1", Action = "explode" }
            }
        };
        List<string> notes = board.Apply(decision, Array.Empty<CueRecord>(), Day(4), rules);

        Assert.Equal(3, notes.Count);
        Assert.All(notes, note => Assert.Contains("refused", note));
        Assert.Equal(2, board.Plan!.Beats.Count);
        Assert.Equal(2, board.Plan.Currents[0].Parts[0].Stages.Count);

        // a good one goes in, and then the season is full
        var add = new NightlyDecision
        {
            Changes =
            {
                new NightlyChange { Target = "c1", Action = "add_beat", Villager = "Emily", FromDay = 9, ToDay = 10, Cue = "Dreamed about nutmeg last night and woke up laughing.", Tags = { "dream", "nutmeg" } },
                new NightlyChange { Target = "", Action = "add_beat", Villager = "Robin", FromDay = 12, ToDay = 14, Cue = "Found her good chisel at last, in the first place she looked." }
            }
        };
        notes = board.Apply(add, Array.Empty<CueRecord>(), Day(4), rules);

        Assert.Equal(3, board.Plan.Beats.Count);
        Beat added = board.Plan.Beats[2];
        Assert.Equal("b3", added.Id);
        Assert.Equal("c1", added.CurrentId);
        Assert.Equal("Emily", added.Villager);
        Assert.Equal((9, 11), (added.FromDay, added.ToDay));
        Assert.Contains("already has as many", notes[1]);
    }

    [Fact]
    public void A_nightly_check_makes_only_a_few_changes()
    {
        StoryBoard board = StoryFixture.Board(limits => limits.MaxNightlyChanges = 1);

        var decision = new NightlyDecision
        {
            Changes =
            {
                new NightlyChange { Target = "b2", Action = "drop" },
                new NightlyChange { Target = "b1", Action = "drop" }
            }
        };
        List<string> notes = board.Apply(decision, Array.Empty<CueRecord>(), Day(4), StoryFixture.Rules());

        Assert.Equal(BeatStatus.Dropped, board.Plan!.Beats[1].Status);
        Assert.Equal(BeatStatus.Pending, board.Plan.Beats[0].Status);
        Assert.Contains("ignored", notes.Last());
    }

    [Theory]
    [InlineData("That stew still isn't right.", "", true)]                              // a tag
    [InlineData("Nothing much.", "getting the seasoning right", true)]                  // a tag, in the writer's note
    [InlineData("The fall menu at the saloon is giving me fits. Pumpkins everywhere.", "", true)] // enough of the cue's own words
    [InlineData("Pumpkins are in at Pierre's.", "pumpkins", false)]                     // one shared word is a coincidence
    [InlineData("Rain again.", "the weather", false)]
    [InlineData("", "", false)]
    public void A_line_touches_a_cue_when_it_uses_a_tag_or_enough_of_its_words(string line, string topic, bool expected)
    {
        var cue = new StoryCue
        {
            Villager = "Gus",
            Text = "Has been trying out a pumpkin stew for the saloon's fall menu and can't get the seasoning right.",
            Tags = { "stew", "seasoning" }
        };

        Assert.Equal(expected, StoryBoard.Touches(cue, line, topic));
    }

    [Fact]
    public void A_tag_of_two_words_needs_both()
    {
        var cue = new StoryCue { Villager = "Willy", Text = "Lost an evening to a bird.", Tags = { "net shed" } };

        Assert.True(StoryBoard.Touches(cue, "Something got into the net shed.", ""));
        Assert.False(StoryBoard.Touches(cue, "The shed roof needs doing.", ""));
    }

    [Fact]
    public void The_plan_can_be_read_back_in_plain_words()
    {
        StoryBoard board = StoryFixture.Board();
        StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);

        string text = board.Describe(Day(3));

        Assert.StartsWith("Fall, year 1: 2 currents, 2 beats.", text);
        Assert.Contains("[c1] A stew for the fall menu", text);
        Assert.Contains("(brought up on day 2)", text);
        Assert.Contains("Emily, from day 3:", text);
        Assert.Contains("(on their mind now)", text);
        Assert.Contains("[b1] Willy, days 8 to 11, part of c2, pending:", text);
        Assert.Contains("come up 1 time.", text);

        var none = new StoryBoard();
        Assert.Contains("No plan has been made", none.Describe(Day(1)));

        var quiet = new StoryBoard();
        quiet.Adopt(new SeasonPlan { SeasonNumber = StoryFixture.Fall, Season = "fall", Year = 1 });
        Assert.Contains("a quiet season", quiet.Describe(Day(1)));
    }
}

public class PlanParserTests
{
    private static int Day(int dayOfMonth) => StoryFixture.Day(dayOfMonth);

    private const string GoodPlan = """
        {
          "currents": [
            {
              "title": "A stew for the fall menu.",
              "summary": "Gus is working out a pumpkin stew for the saloon.",
              "villagers": [
                { "name": "Gus", "stages": [
                  { "from_day": 15, "cue": "The stew is on the menu at last.", "tags": ["stew"] },
                  { "from_day": 1, "cue": "Has been trying out a **pumpkin stew**\nand can't get the seasoning right.", "tags": ["Stew", "seasoning.", "the", "a tag that goes on for far too many words"] }
                ] },
                { "name": "emily", "stages": [ { "from_day": 3, "cue": "Has been Gus's taster all week.", "tags": ["taster"] } ] }
              ]
            }
          ],
          "beats": [
            { "current": 1, "villager": "Gus", "from_day": 9, "to_day": 9, "cue": "Burned a whole pot last night and is still airing out the kitchen.", "tags": ["burned"] },
            { "current": 0, "villager": "Rasmodius", "from_day": 20, "to_day": 40, "cue": "Has been kept awake by an owl that has taken to the tower roof.", "tags": ["owl"] }
          ]
        }
        """;

    [Fact]
    public void A_plan_is_read_tidied_and_given_ids()
    {
        SeasonPlan? plan = PlanParser.ParsePlan(GoodPlan, StoryFixture.Rules(), Day(1), "fall", 1, out List<string> notes);

        Assert.NotNull(plan);
        Assert.Empty(notes);
        Assert.Equal(StoryFixture.Fall, plan!.SeasonNumber);
        Assert.Equal("fall", plan.Season);
        Assert.Equal(Day(1), plan.PlannedDay);

        TownCurrent current = Assert.Single(plan.Currents);
        Assert.Equal("c1", current.Id);
        Assert.Equal("A stew for the fall menu", current.Title);
        Assert.Equal(new[] { "Gus", "Emily" }, current.Parts.Select(part => part.Villager));

        // stages in order of day, with the markup and line break gone and the tags tidied
        List<CueStage> stages = current.Parts[0].Stages;
        Assert.Equal(new[] { 1, 15 }, stages.Select(stage => stage.FromDay));
        Assert.Equal("Has been trying out a pumpkin stew and can't get the seasoning right.", stages[0].Cue);
        Assert.Equal(new[] { "stew", "seasoning" }, stages[0].Tags);

        Assert.Equal(2, plan.Beats.Count);
        Beat burned = plan.Beats[0];
        Assert.Equal(("b1", "c1", "Gus"), (burned.Id, burned.CurrentId, burned.Villager));
        Assert.Equal((9, 11), (burned.FromDay, burned.ToDay)); // a single day is too easy to miss

        // a villager is known by the name the game shows too, and a window is kept to a week
        Beat owl = plan.Beats[1];
        Assert.Equal(("b2", "", "Wizard"), (owl.Id, owl.CurrentId, owl.Villager));
        Assert.Equal((20, 26), (owl.FromDay, owl.ToDay));
    }

    [Fact]
    public void A_plan_made_partway_through_a_season_starts_no_earlier_than_that_day()
    {
        SeasonPlan? plan = PlanParser.ParsePlan(GoodPlan, StoryFixture.Rules(), Day(12), "fall", 1, out _);

        Assert.Equal(new[] { 12, 15 }, plan!.Currents[0].Parts[0].Stages.Select(stage => stage.FromDay));
        Assert.Equal(12, plan.Currents[0].Parts[1].Stages[0].FromDay);
        Assert.Equal((12, 14), (plan.Beats[0].FromDay, plan.Beats[0].ToDay));
    }

    [Fact]
    public void An_empty_plan_is_a_quiet_season_and_not_a_failure()
    {
        SeasonPlan? plan = PlanParser.ParsePlan("{\"currents\": [], \"beats\": []}", StoryFixture.Rules(), Day(1), "fall", 1, out List<string> notes);

        Assert.NotNull(plan);
        Assert.Empty(plan!.Currents);
        Assert.Empty(plan.Beats);
        Assert.Empty(notes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I'd be glad to plan the season, but first a question.")]
    [InlineData("{ \"currents\": [ ")]
    [InlineData("[1, 2, 3]")]
    public void A_reply_that_isnt_a_plan_gives_nothing(string? reply)
    {
        Assert.Null(PlanParser.ParsePlan(reply, StoryFixture.Rules(), Day(1), "fall", 1, out _));
        Assert.Null(PlanParser.ParseNightly(reply));
    }

    [Fact]
    public void A_plan_wrapped_in_a_code_fence_is_still_read()
    {
        SeasonPlan? plan = PlanParser.ParsePlan("Here is the plan:\n```json\n" + GoodPlan + "\n```", StoryFixture.Rules(), Day(1), "fall", 1, out _);

        Assert.Single(plan!.Currents);
    }

    [Fact]
    public void A_plan_is_cut_down_to_the_limits_whatever_was_sent()
    {
        const string greedy = """
            {
              "currents": [
                { "title": "One", "summary": "First.", "villagers": [
                  { "name": "Gus", "stages": [ { "from_day": 1, "cue": "Has been polishing the bar until it squeaks.", "tags": ["polish"] } ] },
                  { "name": "Emily", "stages": [ { "from_day": 1, "cue": "Keeps finding sequins behind the bar.", "tags": ["sequins"] } ] },
                  { "name": "Willy", "stages": [ { "from_day": 1, "cue": "Has taken to a new stool at the bar.", "tags": ["stool"] } ] }
                ] },
                { "title": "Two", "summary": "Second.", "villagers": [
                  { "name": "Gus", "stages": [ { "from_day": 1, "cue": "Has a second thing on his mind.", "tags": ["second"] } ] },
                  { "name": "Marlon", "stages": [ { "from_day": 1, "cue": "Sharpening swords.", "tags": ["swords"] } ] },
                  { "name": "Robin", "stages": [
                    { "from_day": 1, "cue": "Is seasoning a stack of oak for the winter.", "tags": ["oak"] },
                    { "from_day": 8, "cue": "The oak has started to split.", "tags": ["oak"] },
                    { "from_day": 15, "cue": "Has restacked the oak under cover.", "tags": ["oak"] },
                    { "from_day": 22, "cue": "The oak is finally dry.", "tags": ["oak"] }
                  ] }
                ] },
                { "title": "Three", "summary": "Third.", "villagers": [
                  { "name": "Leah", "stages": [ { "from_day": 1, "cue": "Has been collecting driftwood by the river.", "tags": ["driftwood"] } ] }
                ] }
              ],
              "beats": [
                { "current": 3, "villager": "Leah", "from_day": 5, "to_day": 8, "cue": "Found a piece of driftwood shaped like a heron.", "tags": ["heron"] },
                { "current": 0, "villager": "Alex", "from_day": 5, "to_day": 8, "cue": "Pulled something in his shoulder.", "tags": ["shoulder"] },
                { "current": 0, "villager": "Robin", "from_day": 5, "to_day": 8, "cue": "Dropped a plank on her foot.", "tags": ["plank"] }
              ]
            }
            """;
        PlanRules rules = StoryFixture.Rules(r => r.Limits = new StoryLimits { MaxCurrents = 2, MaxBeats = 4, MaxVillagersPerCurrent = 2 });

        SeasonPlan? plan = PlanParser.ParsePlan(greedy, rules, Day(1), "fall", 1, out List<string> notes);

        // two currents, two villagers in each, four villagers in all, three stages at most
        Assert.Equal(2, plan!.Currents.Count);
        Assert.Equal(new[] { "Gus", "Emily" }, plan.Currents[0].Parts.Select(part => part.Villager));
        Assert.Equal(new[] { "Robin" }, plan.Currents[1].Parts.Select(part => part.Villager));
        Assert.Equal(new[] { 1, 8, 15 }, plan.Currents[1].Parts[0].Stages.Select(stage => stage.FromDay));

        // the beat for the current that was left out goes with it; one more villager fits, and
        // someone already in the plan can always have a beat
        Assert.Equal(new[] { "Alex", "Robin" }, plan.Beats.Select(beat => beat.Villager));

        Assert.Contains(notes, note => note.Contains("Willy was left out to keep the plan small"));
        Assert.Contains(notes, note => note.Contains("Gus was left out, since they already have a part"));
        Assert.Contains(notes, note => note.Contains("'Marlon' was left out"));
        Assert.Contains(notes, note => note.Contains("A current was left out: the season may hold 2"));
        Assert.Contains(notes, note => note.Contains("the current it belonged to isn't in the plan"));
    }

    [Fact]
    public void A_current_built_on_something_off_limits_is_left_out_whole()
    {
        const string plan = """
            {
              "currents": [
                { "title": "Leah's art show", "summary": "Leah is getting ready to show her sculptures in the square.", "villagers": [
                  { "name": "Leah", "stages": [ { "from_day": 1, "cue": "Is choosing which pieces to put out.", "tags": ["pieces"] } ] }
                ] },
                { "title": "A long face at the forge", "summary": "Clint is mooning over Emily again.", "villagers": [
                  { "name": "Clint", "stages": [ { "from_day": 1, "cue": "Has been distracted at the anvil.", "tags": ["anvil"] } ] }
                ] },
                { "title": "Quiet evenings", "summary": "Gus has taken up whittling.", "villagers": [
                  { "name": "Gus", "stages": [
                    { "from_day": 1, "cue": "Has been whittling behind the bar on slow nights.", "tags": ["whittling"] },
                    { "from_day": 10, "cue": "Wants the farmer to bring him some hardwood.", "tags": ["hardwood"] }
                  ] },
                  { "name": "Willy", "stages": [ { "from_day": 1, "cue": "Says \"that Gus could carve a whole fleet if he put his mind to it\" to anyone who asks.", "tags": ["carve"] } ] }
                ] }
              ],
              "beats": []
            }
            """;

        SeasonPlan? read = PlanParser.ParsePlan(plan, StoryFixture.Rules(), Day(1), "fall", 1, out List<string> notes);

        // only the whittling survives, with the stage that ropes the farmer in and the part
        // that scripts a line both gone
        TownCurrent current = Assert.Single(read!.Currents);
        Assert.Equal("Quiet evenings", current.Title);
        CurrentPart part = Assert.Single(current.Parts);
        Assert.Equal("Gus", part.Villager);
        Assert.Single(part.Stages);

        Assert.Contains(notes, note => note.Contains("\"Leah's art show\" was left out: it touches a storyline the game tells itself"));
        Assert.Contains(notes, note => note.Contains("it touches something Clint keeps private"));
        Assert.Contains(notes, note => note.Contains("a cue for Gus was left out, since it involves the farmer"));
        Assert.Contains(notes, note => note.Contains("a cue for Willy was left out, since it scripts words for the villager to say"));
    }

    [Theory]
    [InlineData("Has been mending the old nets one by one in the evenings.", "Willy", null)]
    [InlineData("", "Gus", "was empty")]
    [InlineData("Is planning an art show in the town square.", "Leah", "storyline the game tells itself")]
    [InlineData("Is planning an Art Show in the town square.", "Gus", "storyline the game tells itself")]
    [InlineData("Has been fretting over Pam’s tab again.", "Gus", "storyline the game tells itself")]
    [InlineData("Keeps finding reasons to walk past Emily's house.", "Clint", "something Clint keeps private")]
    [InlineData("Keeps finding reasons to walk past Emily's house.", "Gus", null)]
    [InlineData("Wants to ask the farmer for help with the harvest.", "Gus", "involves the farmer")]
    [InlineData("Has been knitting a scarf for Rowan.", "Emily", "involves the farmer")]
    [InlineData("Is thinking about moving away to the city.", "Gus", "change the town or someone's life")]
    [InlineData("Has fallen for someone at the saloon.", "Gus", "change the town or someone's life")]
    [InlineData("Is getting the saloon ready for Christmas.", "Gus", "real world")]
    [InlineData("Tells anyone who will listen \"this stew is the best thing I have ever made\".", "Gus", "scripts words")]
    [InlineData("Has started calling the new dish \"the stew\" as if there were no other.", "Gus", null)]
    public void A_cue_is_checked_before_it_can_reach_the_writer(string cue, string villager, string? expected)
    {
        string? problem = PlanParser.CheckCue(cue, StoryFixture.Rules(), villager);

        if (expected == null)
            Assert.Null(problem);
        else
            Assert.Contains(expected, problem);
    }

    [Fact]
    public void The_farmers_name_is_matched_as_a_name_and_never_confused_with_a_villagers()
    {
        PlanRules rose = StoryFixture.Rules(rules => { rules.FarmerNames.Clear(); rules.FarmerNames.Add("Rose"); });
        Assert.Null(PlanParser.CheckCue("Has been pruning the rose bushes behind the shop.", rose, "Gus"));
        Assert.NotNull(PlanParser.CheckCue("Has been saving the best cuttings for Rose.", rose, "Gus"));

        // a farmer who shares a villager's name can't be told apart from them, so the name is let through
        PlanRules alex = StoryFixture.Rules(rules => { rules.FarmerNames.Clear(); rules.FarmerNames.Add("Alex"); });
        Assert.Null(PlanParser.CheckCue("Has been tossing a gridball around with Alex after work.", alex, "Gus"));
    }

    [Fact]
    public void A_long_cue_is_cut_back_to_a_whole_sentence()
    {
        string cue = "Has been mending the old nets one by one in the evenings. " + string.Join(" ", Enumerable.Repeat("It goes on and on and on.", 20));

        string cleaned = PlanParser.CleanCue(cue, 100);

        Assert.True(cleaned.Length <= 100);
        Assert.EndsWith(".", cleaned);
        Assert.StartsWith("Has been mending the old nets", cleaned);
        Assert.Equal("", PlanParser.CleanCue("   ", 100));
    }

    [Fact]
    public void A_nightly_decision_is_read()
    {
        const string reply = """
            {
              "touched": ["L1", " L3 "],
              "changes": [
                { "target": "b2", "action": "move", "villager": "", "from_day": 10, "to_day": 12, "cue": "", "tags": [] },
                { "target": "c1", "action": "reword", "villager": "Gus", "from_day": 0, "to_day": 0, "cue": "Has gone back to his mother's way with pumpkin.", "tags": ["pumpkin"] }
              ]
            }
            """;

        NightlyDecision? decision = PlanParser.ParseNightly(reply);

        Assert.Equal(new[] { "L1", "L3" }, decision!.Touched);
        Assert.Equal(2, decision.Changes.Count);
        Assert.Equal(("b2", "move", 10, 12), (decision.Changes[0].Target, decision.Changes[0].Action, decision.Changes[0].FromDay, decision.Changes[0].ToDay));
        Assert.Equal(("Gus", "Has gone back to his mother's way with pumpkin."), (decision.Changes[1].Villager, decision.Changes[1].Cue));
        Assert.Equal(new[] { "pumpkin" }, decision.Changes[1].Tags);

        NightlyDecision? nothing = PlanParser.ParseNightly("{\"touched\": [], \"changes\": []}");
        Assert.Empty(nothing!.Touched);
        Assert.Empty(nothing.Changes);
    }
}

public class StoryPromptTests
{
    private static int Day(int dayOfMonth) => StoryFixture.Day(dayOfMonth);

    private static CharacterCard Gus()
    {
        return new CharacterCard
        {
            Name = "Gus",
            Role = "Owner and chef of the Stardrop Saloon.",
            Personality = "Jovial and generous.",
            Voice = "Warm and hearty.",
            Life = { "Cooks and tends bar every evening", "Lives above the saloon." },
            Interests = { "cooking", "his regulars" },
            People = { ["Pam"] = "A regular", ["Emily"] = "Works for him at the bar." },
            Never = { "turn a hungry person away." },
            Secrets = { new Secret { MinHearts = 6, Topic = "how the saloon is really doing", Detail = "Business is thin.", Guard = { "in debt" } } }
        };
    }

    private static ReservedArcs Reserved()
    {
        var reserved = new ReservedArcs();
        reserved.AddFromJson("""
            [
              { "name": "Everyone", "topics": ["the Junimos"], "guard": ["Junimo"] },
              { "name": "Gus", "topics": ["what Pam owes at the saloon"], "guard": ["Pam's tab"] }
            ]
            """);
        return reserved;
    }

    private static PlanContext PlanContext()
    {
        ReservedArcs reserved = Reserved();
        var memory = new VillagerMemory
        {
            Name = "Gus",
            Events =
            {
                new MemoryEvent { Day = Day(1) - 2, Kind = MemoryKind.Talk },
                new MemoryEvent { Day = Day(1) - 2, Kind = MemoryKind.Gift },
                new MemoryEvent { Day = Day(1) - 5, Kind = MemoryKind.Talk },
                new MemoryEvent { Day = Day(1) - 6, Kind = MemoryKind.Cutscene },
                new MemoryEvent { Day = Day(1) - 40, Kind = MemoryKind.Talk }
            },
            RecentLines = { new SaidLine { Day = Day(1) - 9, Text = "Evening!" } }
        };

        return new PlanContext
        {
            Season = "fall",
            Year = 1,
            DayOfMonth = 1,
            Calendar = { new CalendarDay { Day = 27, What = "Spirit's Eve" }, new CalendarDay { Day = 16, What = "the Stardew Valley Fair" } },
            TownFacts = { "The minecarts around the valley work again." },
            RecentNews = { "The old bus has been repaired." },
            FarmerName = "Rowan",
            FarmName = "Tumbledown",
            HandsOff = reserved.ForEveryone.ToList(),
            Cast =
            {
                StoryCast.Member(Gus(), new VillagerState { Name = "Gus", Hearts = 4 }, memory, Day(1), birthdayThisSeason: 0, reserved),
                StoryCast.Member(new CharacterCard { Name = "Willy", Role = "The fisherman." }, new VillagerState { Name = "Willy", HasMet = false }, null, Day(1), birthdayThisSeason: 0, reserved)
            },
            History =
            {
                new PastCurrent { SeasonNumber = 1, Season = "summer", Year = 1, Title = "Too hot to fish", Summary = "Willy fished at night all summer.", Villagers = { "Willy" }, TimesVoiced = 2 }
            },
            Limits = new StoryLimits { MaxCurrents = 2, MaxBeats = 1 }
        };
    }

    [Fact]
    public void The_plan_request_goes_to_the_director_with_room_to_think_and_a_schema()
    {
        LlmRequest request = StoryPrompts.BuildPlan(PlanContext());

        Assert.Equal("plan", request.Purpose);
        Assert.Equal("medium", request.Effort);
        Assert.True(request.TimeoutSeconds >= 120);
        Assert.True(request.MaxTokens >= 8000);
        Assert.Equal(StoryPrompts.PlanSchema, request.JsonSchema);

        // asked for once a season, so there is nothing to cache
        SystemBlock brief = Assert.Single(request.System);
        Assert.Same(StoryPrompts.PlanBrief, brief.Text);
        Assert.False(brief.CacheBreakpoint);
    }

    [Fact]
    public void The_plan_request_says_what_the_season_holds_and_how_small_to_keep_it()
    {
        string request = StoryPrompts.RenderPlanRequest(PlanContext());

        Assert.Contains("It is the morning of Fall 1, year 1. The plan covers the whole season, through day 28.", request);
        Assert.Contains("The farmer is Rowan, who runs Tumbledown Farm.", request);
        Assert.Contains("On the calendar: day 16, the Stardew Valley Fair; day 27, Spirit's Eve.", request);
        Assert.Contains("- The minecarts around the valley work again.", request);
        Assert.Contains("- Lately: The old bus has been repaired.", request);
        Assert.Contains("- Hands off for everyone: the Junimos.", request);
        Assert.Contains("At most 2 currents, 1 beat and 4 villagers involved altogether. Fewer is better.", request);
        Assert.Contains("Tone: Mostly gentle. One current, and no more than one, may carry some real weight", request);
        Assert.Contains("has to be settled before the season ends", request);
        Assert.Contains("- Summer, year 1: \"Too hot to fish\" (Willy). Willy fished at night all summer. The farmer heard it come up twice.", request);
        Assert.EndsWith("Plan the season.", request);
    }

    [Fact]
    public void Each_villager_is_shown_in_short_with_what_is_hands_off()
    {
        string request = StoryPrompts.RenderPlanRequest(PlanContext());

        Assert.Contains("GUS\nWho: Owner and chef of the Stardrop Saloon.\nTemperament: Jovial and generous.\n", request);
        Assert.Contains("Life: Cooks and tends bar every evening. Lives above the saloon.\n", request);
        Assert.Contains("Cares about: cooking, his regulars\n", request);
        Assert.Contains("People: Emily: Works for him at the bar. Pam: A regular.\n", request);
        Assert.Contains("Would never: turn a hungry person away\n", request);

        // talked on three days of the last four weeks: two of talk or gifts, one of a line heard
        Assert.Contains("With the farmer: friendly with the farmer. Talked on 3 of the last 28 days.\n", request);

        // the label of what he keeps private and the game's own storylines, never the detail
        Assert.Contains("Hands off: how the saloon is really doing; what Pam owes at the saloon.\n", request);
        Assert.DoesNotContain("Business is thin", request);
        Assert.DoesNotContain("Warm and hearty", request); // how he talks is the line writer's business

        Assert.Contains("WILLY\nWho: The fisherman.\nWith the farmer: has not met the farmer yet. They have not talked lately.\n", request);
    }

    [Fact]
    public void A_plan_made_late_and_kept_gentle_says_so()
    {
        PlanContext context = PlanContext();
        context.DayOfMonth = 9;
        context.Limits.Drama = StoryDrama.Gentle;
        context.History.Clear();
        context.FarmerSpouse = "Leah";
        context.Cast[0].BirthdayThisSeason = 8;

        string request = StoryPrompts.RenderPlanRequest(context);

        Assert.Contains("It is the morning of Fall 9, year 1. The plan covers what is left of the season, through day 28.", request);
        Assert.Contains("The farmer's partner is Leah", request);
        Assert.Contains("Tone: Keep everything gentle.", request);
        Assert.DoesNotContain("real weight", request);
        Assert.Contains("- None. This is the first season planned for this farm.", request);
        Assert.Contains("Birthday: day 8 of this season.", request);
    }

    [Theory]
    [InlineData("gentle", "gentle")]
    [InlineData(" Gentle ", "gentle")]
    [InlineData("Stakes", "stakes")]
    [InlineData(" STAKES ", "stakes")]
    [InlineData("melodrama", "stakes")]
    [InlineData("", "stakes")]
    [InlineData(null, "stakes")]
    public void A_tone_that_is_not_recognised_is_read_as_the_default(string? setting, string expected)
    {
        Assert.Equal(expected, StoryDrama.Parse(setting));
    }

    [Fact]
    public void A_season_starts_out_small_with_room_for_one_current_of_some_weight()
    {
        var limits = new StoryLimits();

        Assert.Equal(2, limits.MaxCurrents);
        Assert.Equal(2, limits.MaxBeats);
        Assert.Equal(4, limits.MaxInvolved);
        Assert.Equal(StoryDrama.Stakes, limits.Drama);
    }

    [Fact]
    public void The_briefs_carry_the_rules_that_keep_the_plan_subtle_and_inside_canon()
    {
        string brief = StoryPrompts.PlanBrief;

        Assert.Contains("a season with no currents at all is an acceptable plan", brief);
        Assert.Contains("The mod never writes an extra line for your plan.", brief);
        Assert.Contains("Never start, advance, settle or contradict one of those.", brief);
        Assert.Contains("Nothing you plan changes the world.", brief);
        Assert.Contains("The farmer is not part of any current.", brief);
        Assert.Contains("It is direction, never dialogue.", brief);
        Assert.DoesNotContain("\r", brief);

        string review = StoryPrompts.ReviewBrief;
        Assert.Contains("an empty list of changes is the normal answer", review);
        Assert.Contains("If the farmer shared a scene with one of its villagers today and that scene covers the same ground, retire it.", review);
        Assert.Contains("The mod never writes an extra line for the plan.", review);
    }

    [Fact]
    public void The_nightly_request_shows_the_plan_what_was_heard_and_what_happened()
    {
        StoryBoard board = StoryFixture.Board();
        StoryFixture.Say(board, "Gus", Day(2), StoryFixture.StewLine, StoryFixture.StewTopic);
        board.BeginDay(Day(8));
        StoryFixture.Say(board, "Emily", Day(8), "Lovely morning for it.", "the morning");
        board.EndDay(Day(8));

        var context = new ReviewContext
        {
            Season = "fall",
            Year = 1,
            Today = Day(8),
            Plan = board.Plan!,
            Lines = board.LinesToReview(),
            Events =
            {
                new ReviewEvent { Villager = "Gus", Text = "Rowan was there for something that stayed with me (The Stardrop Saloon)." },
                new ReviewEvent { Text = "The old bus has been repaired." }
            },
            Calendar = { new CalendarDay { Day = 16, What = "the Stardew Valley Fair" } },
            Cast = { StoryCast.Member(Gus(), new VillagerState { Name = "Gus", Hearts = 4 }, null, Day(8), 0, Reserved()) },
            Limits = board.Limits
        };

        LlmRequest request = StoryPrompts.BuildReview(context);
        Assert.Equal("review", request.Purpose);
        Assert.Equal("low", request.Effort);
        Assert.Equal(StoryPrompts.ReviewSchema, request.JsonSchema);
        Assert.Same(StoryPrompts.ReviewBrief, Assert.Single(request.System).Text);

        string text = request.User;
        Assert.Contains("Fall 8, year 1, has just ended. 20 days of the season are left.", text);
        Assert.Contains("You may make at most 3 changes. The season may hold 2 beats.", text);
        Assert.Contains("[c1] A stew for the fall menu\n", text);
        Assert.Contains("- Gus, from day 1: Has been trying out a pumpkin stew for the saloon's fall menu and can't get the seasoning right. (brought up on day 2)\n", text);
        Assert.Contains("- Gus, from day 15: The pumpkin stew is on the menu at last, and he is quietly pleased with how it is going down.\n", text);
        Assert.Contains("- Emily, from day 3: Has been Gus's taster for a pumpkin stew all week and is running out of kind things to say about nutmeg. (current, not yet brought up)\n", text);
        Assert.Contains("[b1] Willy, days 8 to 11, part of c2, still to come: ", text);
        Assert.Contains("[b2] Robin, days 5 to 8, lapsed tonight, since its days passed without coming up: ", text);
        Assert.Contains("L1. Day 2, Gus, cue from c1. Said: \"That stew still isn't right. Too much pepper, I think.\" The writer's note on its subject: the pumpkin stew. The mod's guess: touched.\n", text);
        Assert.Contains("L2. Day 8, Emily, cue from c1. Said: \"Lovely morning for it.\" The writer's note on its subject: the morning. The mod's guess: did not touch.\n", text);
        Assert.Contains("- Gus, in their own words: Rowan was there for something that stayed with me (The Stardrop Saloon).\n", text);
        Assert.Contains("- Around town: The old bus has been repaired.\n", text);

        // the villagers involved, in a line or two each
        Assert.Contains("GUS\nWith the farmer: friendly with the farmer.\nHands off: how the saloon is really doing; what Pam owes at the saloon.\n", text);
        Assert.DoesNotContain("Temperament:", text);
        Assert.EndsWith("Review the plan.", text);
    }

    [Theory]
    [InlineData(StoryPrompts.PlanSchema)]
    [InlineData(StoryPrompts.ReviewSchema)]
    public void The_schemas_are_ones_the_api_accepts(string schema)
    {
        using JsonDocument document = JsonDocument.Parse(schema);
        int objects = 0;

        // structured outputs want every object closed, with every property required
        void Walk(JsonElement node)
        {
            if (node.ValueKind != JsonValueKind.Object)
                return;

            string type = node.GetProperty("type").GetString()!;
            if (type == "object")
            {
                objects++;
                Assert.False(node.GetProperty("additionalProperties").GetBoolean());
                var properties = node.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToList();
                var required = node.GetProperty("required").EnumerateArray().Select(item => item.GetString()!).ToList();
                Assert.Equal(properties, required);
                foreach (JsonProperty property in node.GetProperty("properties").EnumerateObject())
                    Walk(property.Value);
            }
            else if (type == "array")
            {
                Walk(node.GetProperty("items"));
            }

            // none of the keywords structured outputs reject
            foreach (string unsupported in new[] { "minimum", "maximum", "minLength", "maxLength", "minItems", "maxItems", "pattern" })
                Assert.False(node.TryGetProperty(unsupported, out _));
        }

        Walk(document.RootElement);
        Assert.True(objects >= 2);
    }

    [Fact]
    public void A_reply_in_the_schemas_shape_is_what_the_parser_reads()
    {
        // every property the plan schema names is one the parser looks for, and the other way round
        using JsonDocument schema = JsonDocument.Parse(StoryPrompts.PlanSchema);
        JsonElement current = schema.RootElement.GetProperty("properties").GetProperty("currents").GetProperty("items").GetProperty("properties");
        JsonElement stage = current.GetProperty("villagers").GetProperty("items").GetProperty("properties").GetProperty("stages").GetProperty("items").GetProperty("properties");
        JsonElement beat = schema.RootElement.GetProperty("properties").GetProperty("beats").GetProperty("items").GetProperty("properties");

        Assert.Equal(new[] { "title", "summary", "villagers" }, current.EnumerateObject().Select(p => p.Name));
        Assert.Equal(new[] { "from_day", "cue", "tags" }, stage.EnumerateObject().Select(p => p.Name));
        Assert.Equal(new[] { "current", "villager", "from_day", "to_day", "cue", "tags" }, beat.EnumerateObject().Select(p => p.Name));

        using JsonDocument review = JsonDocument.Parse(StoryPrompts.ReviewSchema);
        JsonElement change = review.RootElement.GetProperty("properties").GetProperty("changes").GetProperty("items").GetProperty("properties");
        Assert.Equal(new[] { "target", "action", "villager", "from_day", "to_day", "cue", "tags" }, change.EnumerateObject().Select(p => p.Name));
        Assert.Equal(new[] { "move", "drop", "reword", "retire", "add_beat" }, change.GetProperty("action").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
    }

    [Theory]
    [InlineData(RelationshipStatus.Friendly, 0, false, "has not met the farmer yet")]
    [InlineData(RelationshipStatus.Friendly, 1, true, "barely knows the farmer")]
    [InlineData(RelationshipStatus.Friendly, 3, true, "knows the farmer to say hello")]
    [InlineData(RelationshipStatus.Friendly, 5, true, "friendly with the farmer")]
    [InlineData(RelationshipStatus.Friendly, 7, true, "a good friend of the farmer")]
    [InlineData(RelationshipStatus.Friendly, 10, true, "a close friend of the farmer")]
    [InlineData(RelationshipStatus.Dating, 8, true, "dating the farmer")]
    [InlineData(RelationshipStatus.Divorced, 0, true, "divorced from the farmer, and it is still raw")]
    public void Where_a_villager_stands_with_the_farmer_is_put_in_a_few_words(string relationship, int hearts, bool met, string expected)
    {
        Assert.Equal(expected, StoryPrompts.DescribeStanding(new VillagerState { Relationship = relationship, Hearts = hearts, HasMet = met }));
    }
}

public class StoryCastTests
{
    [Fact]
    public void The_rules_hold_every_guard_word_whatever_the_farmer_has_learned()
    {
        var clint = new CharacterCard
        {
            Name = "Clint",
            Secrets =
            {
                new Secret { MinHearts = 3, Topic = "who he has feelings for", Guard = { "Emily" } },
                new Secret { MinHearts = 6, Topic = "how he feels about his trade" }
            }
        };
        var reserved = new ReservedArcs();
        reserved.AddFromJson("""[ { "name": "Leah", "topics": ["her sculptures"], "guard": ["art show", "Art Show", "exhibition"] } ]""");

        PlanRules rules = StoryCast.Rules(
            new[] { new KeyValuePair<CharacterCard, string>(clint, "Clint"), new KeyValuePair<CharacterCard, string>(new CharacterCard { Name = "Wizard" }, "Rasmodius") },
            new StoryLimits { MaxCurrents = 1 },
            new OutputFilter(),
            reserved,
            " Rowan ");

        Assert.Equal(new[] { "Clint", "Wizard" }, rules.Cast.OrderBy(name => name));
        Assert.Equal("Wizard", rules.Resolve("rasmodius"));
        Assert.Null(rules.Resolve("Marlon"));
        Assert.Equal(new[] { "Emily" }, rules.GuardFor("Clint"));
        Assert.Empty(rules.GuardFor("Wizard"));
        Assert.Equal(new[] { "art show", "exhibition" }, rules.ReservedTerms);
        Assert.Equal(new[] { "Rowan" }, rules.FarmerNames);
        Assert.Equal(1, rules.Limits.MaxCurrents);
    }

    [Fact]
    public void The_shipped_list_of_the_games_own_storylines_matches_the_cards()
    {
        var errors = new List<string>();
        ReservedArcs reserved = ReservedArcs.LoadFile(StoryFixture.RepositoryFile("src", "BetterBanter", "assets", "story", "reserved.json"), errors.Add);
        CardLibrary cards = CardLibrary.LoadFolder(StoryFixture.RepositoryFile("src", "BetterBanter", "assets", "cards"));

        Assert.Empty(errors);
        Assert.NotEmpty(reserved.ForEveryone);
        Assert.Equal(cards.Count + 1, reserved.Count); // every villager with a card, and the entry for everyone

        var terms = reserved.AllGuardTerms.ToList();
        Assert.Contains("art show", terms);
        Assert.All(terms, term => Assert.True(term.Trim().Length >= 3, $"'{term}' is too short to be a safe giveaway word"));

        foreach (string name in cards.Names)
        {
            Assert.True(cards.TryGet(name, out CharacterCard card));
            Assert.True(reserved.TopicsFor(name).Count > 0 || card.Secrets.Count > 0 || name == "Robin", $"{name} has nothing listed as hands off");

            // A giveaway word must not turn up in what a card says openly about anyone, or the
            // director couldn't mention the plain facts of that villager's life.
            string open = string.Join(" ", new[] { card.Role, card.Personality }.Concat(card.Life).Concat(card.Interests).Concat(card.People.Values).Concat(card.Never));
            PlanRules rules = StoryCast.Rules(new[] { new KeyValuePair<CharacterCard, string>(card, name) }, new StoryLimits(), null, reserved, "");
            foreach (string term in rules.ReservedTerms)
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(open, @"(?<![\p{L}])" + System.Text.RegularExpressions.Regex.Escape(term) + @"(?![\p{L}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase), $"'{term}' is on {name}'s card as an everyday fact");
        }
    }

    [Fact]
    public void A_missing_list_of_storylines_is_reported_and_leaves_the_director_with_the_cards_alone()
    {
        var errors = new List<string>();
        ReservedArcs reserved = ReservedArcs.LoadFile(Path.Combine(Path.GetTempPath(), "betterbanter-no-such-file.json"), errors.Add);

        Assert.Single(errors);
        Assert.Equal(0, reserved.Count);
        Assert.Empty(reserved.TopicsFor("Leah"));
        Assert.Empty(reserved.ForEveryone);
    }
}

public class StoryCueInPromptTests
{
    private static DialogueContext Context(Action<DialogueContext>? configure = null)
    {
        var context = new DialogueContext
        {
            Card = new CharacterCard { Name = "Gus", Role = "Owner and chef of the Stardrop Saloon.", Personality = "Jovial.", Voice = "Warm." },
            Facts = new VillagerFacts { DisplayName = "Gus" },
            State = new VillagerState { Name = "Gus", Hearts = 4 },
            World = new WorldSnapshot
            {
                Day = StoryFixture.Day(16), Season = "fall", DayOfMonth = 16, Year = 1, Weekday = "Tuesday", TimeOfDay = 1900,
                Weather = "clear and sunny", Location = "The Stardrop Saloon", Outdoors = false, FarmerName = "Rowan", FarmName = "Tumbledown"
            },
            Memory = new VillagerMemory
            {
                Name = "Gus",
                RecentLines =
                {
                    new SaidLine { Day = StoryFixture.Day(12), Text = StoryFixture.StewLine, Topic = StoryFixture.StewTopic },
                    new SaidLine { Day = StoryFixture.Day(14), Text = "Pam was in early tonight.", Topic = "Pam coming in early" }
                }
            }
        };
        configure?.Invoke(context);
        return context;
    }

    private static StoryCue Cue(Action<StoryCue>? configure = null)
    {
        var cue = new StoryCue
        {
            Villager = "Gus",
            Text = "The pumpkin stew is on the menu at last, and he is quietly pleased with how it is going down",
            CurrentId = "c1",
            Stage = 1,
            Tags = { "stew", "menu" }
        };
        configure?.Invoke(cue);
        return cue;
    }

    [Fact]
    public void A_line_without_a_cue_is_exactly_what_it_was_before()
    {
        string plain = PromptBuilder.RenderScene(Context());

        Assert.DoesNotContain("mind lately", plain);
        Assert.DoesNotContain("WORTH A MENTION TODAY", plain);
        Assert.Contains("the pumpkin stew (4 days ago)", plain);
    }

    [Fact]
    public void A_cue_is_one_more_thing_worth_a_mention_and_no_more_than_that()
    {
        string scene = PromptBuilder.RenderScene(Context(c => c.Cue = Cue()));

        Assert.Contains("WORTH A MENTION TODAY\nOut of the ordinary, so Gus may well bring one up. One at most.\n", scene);
        Assert.Contains("- On Gus's mind lately: The pumpkin stew is on the menu at last, and he is quietly pleased with how it is going down. If it comes up, it is a passing remark in Gus's own words. It asks nothing of the farmer and offers nothing to go and see.\n", scene);
        Assert.DoesNotContain("has mentioned this to the farmer before", scene);
        Assert.DoesNotContain("PICK UP A THREAD", scene);

        // the brief every line shares is untouched, so the prompt cache still holds
        LlmRequest request = PromptBuilder.BuildDialogue(Context(c => c.Cue = Cue()));
        Assert.Same(Brief.Dialogue, request.System[0].Text);
        Assert.DoesNotContain("mind lately", request.System[1].Text);
    }

    [Fact]
    public void A_subject_the_plan_carries_forward_is_not_listed_as_already_raised()
    {
        string scene = PromptBuilder.RenderScene(Context(c => c.Cue = Cue(cue => cue.EarlierTopic = StoryFixture.StewTopic)));

        Assert.Contains("Gus has mentioned this to the farmer before (the pumpkin stew), so a remark now moves on from there.", scene);
        Assert.Contains("Subjects already raised, most recent first. Choose something that isn't among them: Pam coming in early (2 days ago).", scene);

        // the earlier line itself is still shown, so it isn't said again
        Assert.Contains(StoryFixture.StewLine, scene);
    }

    [Fact]
    public void When_a_thread_about_a_current_is_picked_up_the_cue_says_where_it_stands()
    {
        SaidLine earlier = Context().Memory.RecentLines[0];
        string scene = PromptBuilder.RenderScene(Context(c =>
        {
            c.FollowUp = earlier;
            c.Cue = Cue(cue => { cue.ForFollowUp = true; cue.EarlierTopic = StoryFixture.StewTopic; });
        }));

        Assert.DoesNotContain("WORTH A MENTION TODAY", scene);
        Assert.DoesNotContain("On Gus's mind lately", scene);

        int thread = scene.IndexOf("PICK UP A THREAD", StringComparison.Ordinal);
        Assert.True(thread > 0);
        string section = scene[thread..];
        Assert.Contains("- That was about: the pumpkin stew.\n- Where the matter stands now: The pumpkin stew is on the menu at last, and he is quietly pleased with how it is going down. Keep to that. It asks nothing of the farmer and offers nothing to go and see.\n", section);
    }

    [Fact]
    public void A_reaction_to_a_gift_never_carries_a_cue()
    {
        DialogueContext context = Context(c => c.Cue = Cue());
        string scene = PromptBuilder.RenderGiftScene(context, new GiftInfo { ItemId = "(O)276", Name = "Pumpkin", Taste = GiftTaste.Like });

        Assert.DoesNotContain("mind lately", scene);
    }
}

public class DirectorRequestTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> respond;

        public FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
        {
            this.respond = respond;
        }

        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            this.LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
            return await this.respond(request);
        }
    }

    private static LlmRequest PlanRequest()
    {
        return new LlmRequest
        {
            Purpose = StoryPrompts.PlanPurpose,
            System = { new SystemBlock("the brief") },
            User = "the season",
            MaxTokens = 16000,
            Effort = "medium",
            TimeoutSeconds = 240,
            JsonSchema = StoryPrompts.PlanSchema
        };
    }

    [Fact]
    public void The_directors_requests_go_to_the_directors_model()
    {
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k", Model = "claude-sonnet-5-5", DirectorModel = " claude-opus-5-5 " });

        Assert.Equal("claude-opus-5-5", client.ModelFor(new LlmRequest { Purpose = "plan" }));
        Assert.Equal("claude-opus-5-5", client.ModelFor(new LlmRequest { Purpose = "review" }));
        Assert.Equal("claude-sonnet-5-5", client.ModelFor(new LlmRequest { Purpose = "dialogue" }));

        using var shared = new ClaudeClient(new ClaudeOptions { ApiKey = "k", Model = "claude-sonnet-5-5", DirectorModel = "" });
        Assert.Equal("claude-sonnet-5-5", shared.ModelFor(new LlmRequest { Purpose = "plan" }));
    }

    [Fact]
    public void A_request_can_ask_for_json_and_set_its_own_effort()
    {
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k", Effort = "low" });

        using JsonDocument body = JsonDocument.Parse(client.BuildBody(PlanRequest(), "claude-opus-5-5"));
        JsonElement config = body.RootElement.GetProperty("output_config");

        Assert.Equal("medium", config.GetProperty("effort").GetString());
        JsonElement format = config.GetProperty("format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Equal("object", format.GetProperty("schema").GetProperty("type").GetString());
        Assert.True(format.GetProperty("schema").GetProperty("properties").TryGetProperty("currents", out _));
        Assert.Equal(16000, body.RootElement.GetProperty("max_tokens").GetInt32());

        // thinking and sampling settings are left to the model, as for every other request
        Assert.False(body.RootElement.TryGetProperty("thinking", out _));
        Assert.False(body.RootElement.TryGetProperty("temperature", out _));
    }

    [Fact]
    public void An_everyday_request_is_sent_as_it_always_was()
    {
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k", Effort = "low" });
        var request = new LlmRequest { System = { new SystemBlock("the brief", cacheBreakpoint: true) }, User = "the scene" };

        using JsonDocument body = JsonDocument.Parse(client.BuildBody(request, "claude-opus-5-5"));
        JsonElement config = body.RootElement.GetProperty("output_config");

        Assert.Equal("low", config.GetProperty("effort").GetString());
        Assert.False(config.TryGetProperty("format", out _));
    }

    [Fact]
    public void With_effort_turned_off_a_schema_is_still_sent_and_no_effort_is()
    {
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k", Effort = "" });

        using JsonDocument withSchema = JsonDocument.Parse(client.BuildBody(PlanRequest(), "claude-opus-5-5"));
        JsonElement config = withSchema.RootElement.GetProperty("output_config");
        Assert.False(config.TryGetProperty("effort", out _));
        Assert.True(config.TryGetProperty("format", out _));

        using JsonDocument plain = JsonDocument.Parse(client.BuildBody(new LlmRequest { User = "the scene" }, "claude-opus-5-5"));
        Assert.False(plain.RootElement.TryGetProperty("output_config", out _));
    }

    [Fact]
    public void A_request_can_be_given_longer_than_a_line_of_dialogue_gets()
    {
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k", TimeoutSeconds = 25 });

        Assert.Equal(25, client.TimeoutFor(new LlmRequest()));
        Assert.Equal(240, client.TimeoutFor(PlanRequest()));
        Assert.Equal(5, client.TimeoutFor(new LlmRequest { TimeoutSeconds = 1 }));
    }

    [Fact]
    public async Task A_request_that_runs_out_of_time_fails_quietly_and_says_how_long_it_waited()
    {
        var handler = new FakeHandler(_ => throw new TaskCanceledException("timed out"));
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k" }, handler);

        LlmResponse response = await client.CompleteAsync(PlanRequest(), CancellationToken.None);

        Assert.Equal(LlmOutcome.Unavailable, response.Outcome);
        Assert.Contains("timed out after 240 seconds", response.Error);
    }

    [Fact]
    public async Task A_plan_comes_back_as_text_for_the_parser()
    {
        const string plan = "{\"currents\":[],\"beats\":[]}";
        string payload = JsonSerializer.Serialize(new
        {
            model = "claude-opus-5-5",
            content = new object[] { new { type = "thinking", thinking = "" }, new { type = "text", text = plan } },
            stop_reason = "end_turn",
            usage = new { input_tokens = 11000, output_tokens = 3000 }
        });
        var handler = new FakeHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") }));
        using var client = new ClaudeClient(new ClaudeOptions { ApiKey = "k" }, handler);

        LlmResponse response = await client.CompleteAsync(PlanRequest(), CancellationToken.None);

        Assert.True(response.IsOk);
        Assert.Equal(plan, response.Text);
        Assert.NotNull(PlanParser.ParsePlan(response.Text, StoryFixture.Rules(), StoryFixture.Day(1), "fall", 1, out _));
        Assert.Contains("\"json_schema\"", handler.LastBody);
    }
}
