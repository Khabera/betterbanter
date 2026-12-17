using BetterBanter.Core.Memory;
using BetterBanter.Core.Text;

namespace BetterBanter.Core.Tests;

public sealed class MemoryStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "betterbanter-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(this.folder))
            Directory.Delete(this.folder, recursive: true);
    }

    private static MemoryEvent Event(int day, string text, int importance = 2, params string[] tags)
    {
        return new MemoryEvent { Day = day, Date = $"day {day}", Season = "spring", DayOfMonth = day % 28 + 1, Kind = MemoryKind.Gift, Text = text, Importance = importance, Tags = tags.ToList() };
    }

    [Fact]
    public void What_is_saved_is_what_loads()
    {
        var store = new MemoryStore();
        store.Remember("Abigail", Event(3, "Sam brought me a gift: Amethyst. I loved it.", 4, "Amethyst"));
        store.RememberLine("Abigail", 3, "You found this in the mines? Okay, I'm impressed.");
        store.ApplySummary("Abigail", "Sam is the new farmer. Brings good rocks.", 3);
        store.RememberTownNews("ccVault", Event(3, "The bus is running again.", 3));
        store.Save(this.folder, throughDay: 3);

        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 4);

        VillagerMemory memory = loaded.Get("Abigail");
        Assert.Equal("Sam is the new farmer. Brings good rocks.", memory.Summary);
        Assert.Equal(3, memory.SummaryThroughDay);
        Assert.Single(memory.Events);
        Assert.Equal("Amethyst", memory.Events[0].Tags[0]);
        Assert.True(memory.Events[0].Summarized);
        Assert.Single(memory.RecentLines);
        Assert.Single(loaded.Town.News);
        Assert.Contains("ccVault", loaded.Town.SeenFlags);
    }

    [Fact]
    public void A_day_in_progress_is_never_written()
    {
        var store = new MemoryStore();
        store.Remember("Leah", Event(5, "saved day"));
        store.Remember("Leah", Event(6, "day still in progress"));
        store.RememberLine("Leah", 6, "said on the unsaved day");
        store.RememberTownNews("later", Event(6, "news from the unsaved day"));
        store.Save(this.folder, throughDay: 5);

        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 6);

        Assert.Equal(new[] { "saved day" }, loaded.Get("Leah").Events.Select(e => e.Text));
        Assert.Empty(loaded.Get("Leah").RecentLines);
        Assert.Empty(loaded.Town.News);

        // and the store in memory still has the day in progress
        Assert.Equal(2, store.Get("Leah").Events.Count);
    }

    [Fact]
    public void Loading_an_older_save_rolls_memory_back_to_match_it()
    {
        var store = new MemoryStore();
        store.Remember("Shane", Event(10, "kept"));
        store.Remember("Shane", Event(11, "from a day the older save never reached"));
        store.RememberLine("Shane", 11, "a line from that day");
        store.ApplySummary("Shane", "written on day 11", 11);
        store.Save(this.folder, throughDay: 11);

        // the player goes back to a save that opens on the morning of day 11
        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 11);

        VillagerMemory memory = loaded.Get("Shane");
        Assert.Equal(new[] { "kept" }, memory.Events.Select(e => e.Text));
        Assert.Empty(memory.RecentLines);
        Assert.Equal(10, memory.SummaryThroughDay);
    }

    [Fact]
    public void Saving_one_villager_leaves_the_others_alone()
    {
        var store = new MemoryStore();
        store.Remember("Emily", Event(2, "first"));
        store.Remember("Haley", Event(2, "first"));
        store.Save(this.folder, throughDay: 2);

        store.ApplySummary("Emily", "Kind, a bit scattered.", 2);
        store.ApplySummary("Haley", "Not written to disk yet.", 2);
        store.SaveVillager(this.folder, "Emily", throughDay: 2);

        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 3);
        Assert.Equal("Kind, a bit scattered.", loaded.Get("Emily").Summary);
        Assert.Equal("", loaded.Get("Haley").Summary);
    }

    [Fact]
    public void A_damaged_file_is_skipped_and_reported()
    {
        var store = new MemoryStore();
        store.Remember("Gus", Event(1, "fine"));
        store.Save(this.folder, throughDay: 1);
        File.WriteAllText(Path.Combine(this.folder, "Pam.json"), "{ this is not json");

        var errors = new List<string>();
        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 2, errors.Add);

        Assert.Single(errors);
        Assert.Contains("Pam.json", errors[0]);
        Assert.Single(loaded.Get("Gus").Events);
    }

    [Fact]
    public void Loading_from_a_folder_that_does_not_exist_starts_empty()
    {
        var store = new MemoryStore();
        store.Load(Path.Combine(this.folder, "nope"), currentDay: 0);

        Assert.Empty(store.Names);
    }

    [Fact]
    public void Only_the_most_recent_lines_are_kept()
    {
        var store = new MemoryStore();
        for (int i = 0; i < MemoryStore.MaxRecentLines + 10; i++)
            store.RememberLine("Sam", i, $"line {i}");

        List<SaidLine> lines = store.Get("Sam").RecentLines;
        Assert.Equal(MemoryStore.MaxRecentLines, lines.Count);
        Assert.Equal($"line {MemoryStore.MaxRecentLines + 9}", lines[^1].Text);
        Assert.Equal("line 10", lines[0].Text);
    }

    [Fact]
    public void A_line_is_kept_with_what_it_was_about()
    {
        var store = new MemoryStore();
        SaidLine line = store.RememberLine("Sam", 4, "Vincent got into my amp cables again.", " \"Vincent and the amp cables.\" ", isFollowUp: true);

        Assert.Equal("Vincent and the amp cables", line.Topic);
        Assert.True(line.IsFollowUp);
        Assert.Equal(-1, line.FollowedUpDay);
        Assert.Same(line, store.Get("Sam").RecentLines.Single());
    }

    [Fact]
    public void Subjects_and_threads_survive_a_save_and_a_load()
    {
        var store = new MemoryStore();
        SaidLine first = store.RememberLine("Sam", 4, "Vincent got into my amp cables again.", "Vincent and the amp cables");
        store.RememberLine("Sam", 6, "Mom made me buy new cables. With my own money.", "Vincent and the amp cables", isFollowUp: true);
        store.MarkFollowedUp("Sam", first, 6);
        store.Save(this.folder, throughDay: 6);

        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 7);
        List<SaidLine> lines = loaded.Get("Sam").RecentLines;

        Assert.Equal("Vincent and the amp cables", lines[0].Topic);
        Assert.Equal(6, lines[0].FollowedUpDay);
        Assert.False(lines[0].IsFollowUp);
        Assert.True(lines[1].IsFollowUp);
    }

    [Fact]
    public void Winding_back_reopens_a_thread_that_was_picked_up_on_a_day_that_no_longer_exists()
    {
        var store = new MemoryStore();
        SaidLine first = store.RememberLine("Sam", 4, "Vincent got into my amp cables again.", "Vincent and the amp cables");
        store.RememberLine("Sam", 6, "Mom made me buy new cables.", "Vincent and the amp cables", isFollowUp: true);
        store.MarkFollowedUp("Sam", first, 6);
        store.Save(this.folder, throughDay: 6);

        var loaded = new MemoryStore();
        loaded.Load(this.folder, currentDay: 5); // an older copy of the save, opening on day 5

        SaidLine kept = Assert.Single(loaded.Get("Sam").RecentLines);
        Assert.Equal(4, kept.Day);
        Assert.Equal(-1, kept.FollowedUpDay);
        Assert.True(FollowUps.IsOpen(kept, today: 5));
    }

    [Fact]
    public void A_memory_file_from_before_subjects_were_kept_still_loads()
    {
        Directory.CreateDirectory(this.folder);
        File.WriteAllText(Path.Combine(this.folder, MemoryStore.FileNameFor("Sam")), """
            { "Version": 1, "Name": "Sam", "Summary": "", "SummaryThroughDay": -1, "Events": [],
              "RecentLines": [ { "Day": 3, "Text": "Band practice ran late." } ] }
            """);

        var loaded = new MemoryStore();
        var errors = new List<string>();
        loaded.Load(this.folder, currentDay: 5, errors.Add);

        Assert.Empty(errors);
        SaidLine line = Assert.Single(loaded.Get("Sam").RecentLines);
        Assert.Equal("", line.Topic);
        Assert.Equal(-1, line.FollowedUpDay);
        Assert.False(FollowUps.IsOpen(line, today: 5)); // with no subject there is no thread to pick up
    }

    [Fact]
    public void Town_news_is_recorded_once_per_flag()
    {
        var store = new MemoryStore();

        Assert.True(store.RememberTownNews("ccVault", Event(1, "The bus runs again.")));
        Assert.False(store.RememberTownNews("ccVault", Event(2, "The bus runs again.")));
        Assert.Single(store.Town.News);

        store.MarkTownFlagSeen("leoMoved");
        Assert.False(store.RememberTownNews("leoMoved", Event(3, "A boy moved in.")));
        Assert.Single(store.Town.News);
    }

    [Fact]
    public void A_summary_marks_what_it_covers_and_nothing_later()
    {
        var store = new MemoryStore();
        store.Remember("Penny", Event(4, "covered"));
        store.Remember("Penny", Event(5, "not covered"));

        Assert.Equal(2, store.GetUnsummarized("Penny", throughDay: 5).Count);
        store.ApplySummary("Penny", "  Thoughtful. Reads to the kids.  ", throughDay: 4);

        Assert.Equal("Thoughtful. Reads to the kids.", store.Get("Penny").Summary);
        Assert.Equal(new[] { "not covered" }, store.GetUnsummarized("Penny", throughDay: 5).Select(e => e.Text));
        Assert.Empty(store.GetUnsummarized("Penny", throughDay: 4));
    }

    [Fact]
    public void Pruning_keeps_turning_points_and_anything_not_yet_summarized()
    {
        var memory = new VillagerMemory { Name = "Linus" };
        for (int i = 0; i < 50; i++)
            memory.Events.Add(new MemoryEvent { Day = i, Text = $"routine {i}", Importance = 1, Summarized = true });
        memory.Events.Add(new MemoryEvent { Day = 1, Text = "turning point", Importance = 5, Summarized = true });
        memory.Events.Add(new MemoryEvent { Day = 2, Text = "fresh", Importance = 1, Summarized = false });

        MemoryStore.Prune(memory);

        Assert.Equal(MemoryStore.MaxRoutineEvents, memory.Events.Count(e => e.Text.StartsWith("routine")));
        Assert.DoesNotContain(memory.Events, e => e.Text == "routine 0");
        Assert.Contains(memory.Events, e => e.Text == "routine 49");
        Assert.Contains(memory.Events, e => e.Text == "turning point");
        Assert.Contains(memory.Events, e => e.Text == "fresh");
    }

    [Fact]
    public void Forgetting_wipes_one_villager_only()
    {
        var store = new MemoryStore();
        store.Remember("Elliott", Event(1, "something"));
        store.RememberLine("Elliott", 1, "a line");
        store.ApplySummary("Elliott", "an impression", 1);
        store.Remember("Leah", Event(1, "something else"));

        store.Forget("Elliott");

        Assert.Empty(store.Get("Elliott").Events);
        Assert.Empty(store.Get("Elliott").RecentLines);
        Assert.Equal("", store.Get("Elliott").Summary);
        Assert.Single(store.Get("Leah").Events);
    }

    [Fact]
    public void File_names_are_safe_for_any_villager_name()
    {
        Assert.Equal("Abigail.json", MemoryStore.FileNameFor("Abigail"));
        Assert.DoesNotContain("/", MemoryStore.FileNameFor("Mr/Qi"));
        Assert.Equal("Mr_ Qi.json", MemoryStore.FileNameFor("Mr. Qi"));
    }
}

public class MemoryRetrieverTests
{
    private static readonly HashSet<string> NoKeywords = new();

    private static MemoryEvent Event(int day, string text, int importance, bool summarized = false, string season = "spring", int dayOfMonth = 1, params string[] tags)
    {
        return new MemoryEvent { Day = day, Text = text, Importance = importance, Summarized = summarized, Season = season, DayOfMonth = dayOfMonth, Tags = tags.ToList() };
    }

    [Fact]
    public void Yesterday_outweighs_last_season_when_both_are_small_things()
    {
        MemoryEvent old = Event(10, "old chat", 1);
        MemoryEvent recent = Event(59, "recent chat", 1);

        List<MemoryEvent> picked = MemoryRetriever.Select(new[] { old, recent }, NoKeywords, today: 60, "summer", 5, limit: 1);

        Assert.Same(recent, picked[0]);
    }

    [Fact]
    public void A_turning_point_from_long_ago_outlasts_recent_small_talk()
    {
        MemoryEvent wedding = Event(10, "We got married.", 5);
        MemoryEvent chat = Event(50, "We chatted.", 1);

        Assert.True(MemoryRetriever.Score(wedding, NoKeywords, 60, "summer", 5) > MemoryRetriever.Score(chat, NoKeywords, 60, "summer", 5));
    }

    [Fact]
    public void The_scene_brings_related_memories_to_mind()
    {
        MemoryEvent beach = Event(20, "We watched the jellyfish at the beach.", 2, tags: "Beach");
        MemoryEvent mines = Event(20, "We talked about the mines.", 2);
        HashSet<string> scene = Words.Keywords("The Beach, raining");

        Assert.True(MemoryRetriever.Score(beach, scene, 60, "summer", 5) > MemoryRetriever.Score(mines, scene, 60, "summer", 5));
    }

    [Fact]
    public void The_same_day_in_an_earlier_year_comes_back()
    {
        MemoryEvent anniversary = Event(12, "The farmer brought me a cake on my birthday.", 3, season: "spring", dayOfMonth: 13);
        MemoryEvent otherDay = Event(12, "The farmer brought me a cake.", 3, season: "spring", dayOfMonth: 14);

        double onTheDay = MemoryRetriever.Score(anniversary, NoKeywords, today: 12 + 112, "spring", 13);
        double anotherDay = MemoryRetriever.Score(otherDay, NoKeywords, today: 12 + 112, "spring", 13);

        Assert.Equal(4.0, onTheDay - anotherDay, precision: 6);
    }

    [Fact]
    public void Memories_come_back_oldest_first_and_within_the_limit()
    {
        var events = Enumerable.Range(0, 10).Select(i => Event(i, $"event {i}", 2)).ToList();

        List<MemoryEvent> picked = MemoryRetriever.Select(events, NoKeywords, today: 10, "spring", 11, limit: 3);

        Assert.Equal(new[] { 7, 8, 9 }, picked.Select(e => e.Day));
    }

    [Theory]
    [InlineData(10, 10, "earlier today")]
    [InlineData(10, 9, "yesterday")]
    [InlineData(10, 7, "3 days ago")]
    [InlineData(20, 10, "last week")]
    [InlineData(40, 20, "a couple of weeks ago")]
    [InlineData(60, 20, "last season")]
    [InlineData(200, 20, "more than a year ago")]
    public void Ages_read_the_way_a_person_would_say_them(int today, int day, string expected)
    {
        Assert.Equal(expected, MemoryRetriever.Ago(today, day));
    }
}

public class WordsTests
{
    [Fact]
    public void Keywords_drop_small_words_and_fold_simple_plurals()
    {
        HashSet<string> keywords = Words.Keywords("The farmer gave me two Amethysts at the beach");

        Assert.DoesNotContain("the", keywords);
        Assert.DoesNotContain("me", keywords);
        Assert.Contains("beach", keywords);
        Assert.True(keywords.Overlaps(Words.Keywords("amethyst")));
    }

    [Fact]
    public void Similarity_ignores_case_and_punctuation()
    {
        Assert.Equal(1.0, Words.Similarity("Nice day, isn't it?", "nice day isn't it"));
        Assert.Equal(0.0, Words.Similarity("Nice day", "Terrible storm"));
        Assert.Equal(0.0, Words.Similarity("", "anything"));
    }

    [Fact]
    public void Same_opening_needs_enough_words_to_judge()
    {
        Assert.True(Words.SameOpening("You know what I think about that", "You know what I think, honestly"));
        Assert.False(Words.SameOpening("Hi there", "Hi there"));
        Assert.False(Words.SameOpening("You know what I think about that", "You know what she thinks about that"));
    }
}
