using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;

namespace BetterBanter.Core.Tests;

public class OutputFilterTests
{
    private static readonly OutputFilter Filter = new();

    private static FilterContext Context(Action<FilterContext>? configure = null)
    {
        var context = new FilterContext { SpeakerName = "Abigail" };
        configure?.Invoke(context);
        return context;
    }

    [Fact]
    public void Reads_the_mood_line_and_a_single_box()
    {
        FilterResult result = Filter.Check("mood: happy\nDad finally got strawberry seeds in. You should grab some before Marnie does.", Context());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(Mood.Happy, result.Line!.Mood);
        Assert.Single(result.Line.Boxes);
        Assert.StartsWith("Dad finally got", result.Line.Boxes[0]);
    }

    [Fact]
    public void Splits_two_boxes_on_a_blank_line()
    {
        FilterResult result = Filter.Check("mood: neutral\nIt rained all night.\n\nThe frogs by the lake were so loud I gave up on sleeping.", Context());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(2, result.Line!.Boxes.Count);
        Assert.Equal(Mood.Neutral, result.Line.Mood);
    }

    [Fact]
    public void A_reply_with_no_mood_line_is_neutral()
    {
        FilterResult result = Filter.Check("The tide's low. Good morning for clams.", Context());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(Mood.Neutral, result.Line!.Mood);
    }

    [Fact]
    public void Drops_a_line_of_preamble_above_the_mood_line()
    {
        FilterResult result = Filter.Check("Sure thing.\nmood: sad\nRain again. The shop's been dead all week.", Context());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(Mood.Sad, result.Line!.Mood);
        Assert.Equal("Rain again. The shop's been dead all week.", result.Line.PlainText);
    }

    [Fact]
    public void Rejects_more_than_two_boxes()
    {
        FilterResult result = Filter.Check("One thing.\n\nAnother thing.\n\nAnd a third thing.", Context());

        Assert.False(result.Accepted);
        Assert.Contains("two dialogue boxes", result.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n  ")]
    [InlineData("mood: happy")]
    [InlineData("...")]
    public void Rejects_a_reply_with_nothing_to_say(string draft)
    {
        Assert.False(Filter.Check(draft, Context()).Accepted);
    }

    [Fact]
    public void Removes_every_character_the_game_reads_as_a_command()
    {
        FilterResult result = Filter.Check("I paid $500 for this #junk @ 50% off [the pile] {really} | ^ok <3 *.", Context());

        Assert.True(result.Accepted, result.Reason);
        string text = result.Line!.PlainText;
        foreach (char c in "#$^@%[]{}|<>*¦")
            Assert.DoesNotContain(c, text);
        Assert.Contains("500g", text);
        Assert.Contains("50 percent", text);
    }

    [Fact]
    public void Turns_typographic_characters_into_plain_ones()
    {
        FilterResult result = Filter.Check("“Don’t wait up,” she said… and then she left — just like that.", Context());

        Assert.True(result.Accepted, result.Reason);
        string text = result.Line!.PlainText;
        Assert.DoesNotContain('’', text);
        Assert.DoesNotContain('…', text);
        Assert.DoesNotContain('—', text);
        Assert.Contains("Don't wait up", text);
        Assert.Contains("...", text);
    }

    [Fact]
    public void Keeps_the_space_before_a_trailing_off_that_opens_a_thought()
    {
        // the game's own lines do this constantly ("Hmm. ...I guess so."), and gluing the dots
        // onto the sentence before reads as a typo
        Assert.Equal("It gets cold after dark. ...I'll bring a spare.", OutputFilter.Clean("It gets cold after dark. ...I'll bring a spare."));
        Assert.Equal("Hmm... okay.", OutputFilter.Clean("Hmm... okay ."));
        Assert.Equal("Wait, what? No!", OutputFilter.Clean("Wait , what ? No !"));
    }

    [Fact]
    public void Strips_a_speaker_label_and_stage_directions()
    {
        FilterResult result = Filter.Check("Abigail: *sighs* Long day at the shop. (laughs) I mean it.", Context());

        Assert.True(result.Accepted, result.Reason);
        Assert.StartsWith("Long day at the shop.", result.Line!.PlainText);
        Assert.DoesNotContain("sighs", result.Line.PlainText);
    }

    [Fact]
    public void Keeps_a_label_that_is_not_the_speakers_name()
    {
        FilterResult result = Filter.Check("Careful: the bridge by the mines is slick when it rains.", Context());

        Assert.True(result.Accepted, result.Reason);
        Assert.StartsWith("Careful: the bridge", result.Line!.PlainText);
    }

    [Theory]
    [InlineData("As an AI, I don't really have a favorite season.")]
    [InlineData("Every NPC in this town knows your name by now.")]
    [InlineData("Claude here. Lovely weather.")]
    [InlineData("I can't help with that, but the weather is nice.")]
    public void Rejects_a_line_that_steps_outside_the_story(string draft)
    {
        FilterResult result = Filter.Check(draft, Context());

        Assert.False(result.Accepted);
        Assert.Contains("outside the story", result.Reason);
    }

    [Theory]
    [InlineData("I can't wait for Christmas this year.")]
    [InlineData("My cousin moved to New York last fall.")]
    [InlineData("I saw it on YouTube.")]
    [InlineData("That cost me twenty dollars.")]
    public void Rejects_a_line_that_mentions_the_real_world(string draft)
    {
        FilterResult result = Filter.Check(draft, Context());

        Assert.False(result.Accepted);
        Assert.Contains("real world", result.Reason);
    }

    [Fact]
    public void Does_not_trip_on_words_that_merely_contain_a_listed_word()
    {
        // "Christ" is listed, "Christmas" is listed, but "christened" and "modern" are fine
        FilterResult result = Filter.Check("Willy christened the new boat this morning. Very modern, he says.", Context());

        Assert.True(result.Accepted, result.Reason);
    }

    [Fact]
    public void Always_allows_names_the_player_chose()
    {
        const string draft = "Morning, Paris. How are things out at Texas Farm?";

        Assert.False(Filter.Check(draft, Context()).Accepted);

        FilterResult result = Filter.Check(draft, Context(c => c.AllowedNames = new List<string> { "Paris", "Texas" }));
        Assert.True(result.Accepted, result.Reason);
        Assert.Contains("Paris", result.Line!.PlainText);
    }

    [Fact]
    public void Rejects_strong_language()
    {
        Assert.False(Filter.Check("This shitty weather is ruining everything.", Context()).Accepted);
    }

    [Fact]
    public void Rejects_a_line_that_gives_away_a_guarded_secret()
    {
        FilterContext context = Context(c => c.GuardedTerms = new List<string> { "wizard", "real father" });

        FilterResult result = Filter.Check("Sometimes I wonder if the wizard knows more about my family than he lets on.", context);

        Assert.False(result.Accepted);
        Assert.Contains("private", result.Reason);
    }

    [Fact]
    public void Guarded_terms_come_from_secrets_that_are_still_locked()
    {
        var card = new CharacterCard
        {
            Name = "Abigail",
            Secrets =
            {
                new Secret { MinHearts = 2, Topic = "caves", Detail = "explores the mines", Guard = { "sword" } },
                new Secret { MinHearts = 8, Topic = "parentage", Detail = "doubts about her father", Guard = { "real father", "wizard" } }
            }
        };

        Assert.Equal(new[] { "real father", "wizard" }, OutputFilter.GuardedTermsFor(card, hearts: 4, isPartner: false));
        Assert.Empty(OutputFilter.GuardedTermsFor(card, hearts: 8, isPartner: false));
        Assert.Empty(OutputFilter.GuardedTermsFor(card, hearts: 4, isPartner: true));
    }

    [Fact]
    public void Rejects_a_line_too_close_to_one_already_said()
    {
        FilterContext context = Context(c => c.RecentLines = new List<string> { "The frogs by the lake kept me up all night again." });

        Assert.False(Filter.Check("The frogs by the lake kept me up all night, again!", context).Accepted);
        Assert.False(Filter.Check("The frogs by the lake kept everyone awake, I heard.", context).Accepted);
        Assert.True(Filter.Check("Sebastian says the new comic is out. I'm heading over after lunch.", context).Accepted);
    }

    [Fact]
    public void Only_a_partner_gets_the_love_portrait()
    {
        const string draft = "mood: love\nI saved you the last slice. Don't tell my dad.";

        Assert.Equal(Mood.Happy, Filter.Check(draft, Context()).Line!.Mood);
        Assert.Equal(Mood.Love, Filter.Check(draft, Context(c => c.IsPartner = true)).Line!.Mood);
    }

    [Fact]
    public void Trims_an_overlong_box_back_to_a_full_sentence()
    {
        string draft = "The shop was quiet today. " + string.Join(" ", Enumerable.Repeat("Nobody came in all afternoon and I counted the ceiling tiles twice.", 6));

        FilterResult result = Filter.Check(draft, Context(c => c.MaxCharsPerBox = 120));

        Assert.True(result.Accepted, result.Reason);
        string box = result.Line!.Boxes[0];
        Assert.True(box.Length <= 121, $"box was {box.Length} characters");
        Assert.EndsWith(".", box);
    }

    [Fact]
    public void Rejects_an_overlong_box_with_no_sentence_to_cut_at()
    {
        string draft = string.Join(" ", Enumerable.Repeat("and then", 60));

        Assert.False(Filter.Check(draft, Context(c => c.MaxCharsPerBox = 120)).Accepted);
    }

    [Fact]
    public void Unwraps_a_code_fence_and_wrapping_quotes()
    {
        FilterResult result = Filter.Check("```\nmood: happy\n\"The melons came in early this year.\"\n```", Context());

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal("The melons came in early this year.", result.Line!.PlainText);
    }
}

public class DialogueFormatterTests
{
    [Fact]
    public void Joins_boxes_with_the_games_break_and_adds_the_portrait()
    {
        var line = new FilteredLine { Boxes = { "First box.", "Second box." }, Mood = Mood.Happy };

        Assert.Equal("First box.$h#$b#Second box.$h", DialogueFormatter.ToGameString(line));
    }

    [Fact]
    public void A_neutral_line_carries_no_portrait_command()
    {
        var line = new FilteredLine { Boxes = { "Just a line." }, Mood = Mood.Neutral };

        Assert.Equal("Just a line.", DialogueFormatter.ToGameString(line));
    }

    [Theory]
    [InlineData(Mood.Happy, 0, "$h")]
    [InlineData(Mood.Sad, 0, "$s")]
    [InlineData(Mood.Love, 0, "$l")]
    [InlineData(Mood.Angry, 0, "$a")]
    [InlineData(Mood.Angry, 6, "$a")]
    [InlineData(Mood.Angry, 4, "")]
    [InlineData(Mood.Love, 4, "")]
    [InlineData(Mood.Sad, 2, "")]
    [InlineData(Mood.Happy, 2, "$h")]
    public void Falls_back_to_the_neutral_portrait_when_the_sheet_is_too_small(Mood mood, int portraitCount, string expected)
    {
        Assert.Equal(expected, DialogueFormatter.PortraitCommand(mood, portraitCount));
    }
}
