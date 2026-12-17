using System.Text;
using BetterBanter.Core.Characters;
using BetterBanter.Core.Llm;
using BetterBanter.Core.World;

namespace BetterBanter.Core.Story;

/// <summary>One villager as the director sees them: a short form of their card, and where they stand with the farmer.</summary>
public sealed class CastMember
{
    public CharacterCard Card { get; set; } = new();

    /// <summary>Where they stand with the farmer, in a few words. See <see cref="StoryPrompts.DescribeStanding"/>.</summary>
    public string Standing { get; set; } = "";

    /// <summary>On how many of the last 28 days the farmer talked with them.</summary>
    public int TalkDays { get; set; }

    /// <summary>The day of this season their birthday falls on, or 0.</summary>
    public int BirthdayThisSeason { get; set; }

    /// <summary>Subjects the director must leave alone for this villager: what they keep private, and what the game tells itself.</summary>
    public List<string> HandsOff { get; set; } = new();
}

/// <summary>Something on the season's calendar.</summary>
public sealed class CalendarDay
{
    public int Day { get; set; }
    public string What { get; set; } = "";
}

/// <summary>Everything the director is shown when it plans a season.</summary>
public sealed class PlanContext
{
    public string Season { get; set; } = "spring";
    public int Year { get; set; } = 1;

    /// <summary>The day of the month the plan is made on. Normally 1.</summary>
    public int DayOfMonth { get; set; } = 1;

    /// <summary>Festivals in what is left of the season.</summary>
    public List<CalendarDay> Calendar { get; set; } = new();

    /// <summary>Standing facts about the valley.</summary>
    public List<string> TownFacts { get; set; } = new();

    /// <summary>What the town has been talking about lately, most recent last.</summary>
    public List<string> RecentNews { get; set; } = new();

    public string FarmerName { get; set; } = "";
    public string FarmName { get; set; } = "";

    /// <summary>The villager the farmer is married or engaged to, or empty.</summary>
    public string FarmerSpouse { get; set; } = "";

    /// <summary>Subjects no cue may touch, whoever it is for.</summary>
    public List<string> HandsOff { get; set; } = new();

    /// <summary>The villagers a cue can be written for.</summary>
    public List<CastMember> Cast { get; set; } = new();

    /// <summary>Currents from recent seasons, oldest first.</summary>
    public List<PastCurrent> History { get; set; } = new();

    public StoryLimits Limits { get; set; } = new();
}

/// <summary>Something that happened today that bears on the plan.</summary>
public sealed class ReviewEvent
{
    /// <summary>The villager it happened to, or empty for town news.</summary>
    public string Villager { get; set; } = "";

    public string Text { get; set; } = "";
}

/// <summary>Everything the director is shown at a nightly check.</summary>
public sealed class ReviewContext
{
    public string Season { get; set; } = "spring";
    public int Year { get; set; } = 1;

    /// <summary>The day that has just ended, as days since the save began.</summary>
    public int Today { get; set; }

    public SeasonPlan Plan { get; set; } = new();

    /// <summary>The lines to judge, in the order they are labelled L1, L2 and so on.</summary>
    public List<CueRecord> Lines { get; set; } = new();

    /// <summary>What happened today that bears on the plan.</summary>
    public List<ReviewEvent> Events { get; set; } = new();

    /// <summary>Festivals in what is left of the season.</summary>
    public List<CalendarDay> Calendar { get; set; } = new();

    /// <summary>The villagers who have a part in the plan.</summary>
    public List<CastMember> Cast { get; set; } = new();

    public StoryLimits Limits { get; set; } = new();
}

/// <summary>
/// Builds the two requests the story director makes: the plan at the start of a season, and
/// the look it takes at the plan on nights when something bears on it.
///
/// Both ask for JSON against a schema. Neither is cached: a plan is asked for once a season
/// and a check at most once a night, far outside the few minutes a cached prompt lasts.
/// </summary>
public static class StoryPrompts
{
    /// <summary>The purpose that marks a request for a seasonal plan.</summary>
    public const string PlanPurpose = "plan";

    /// <summary>The purpose that marks a request for a nightly check.</summary>
    public const string ReviewPurpose = "review";

    /// <summary>The brief for planning a season.</summary>
    public static readonly string PlanBrief = Normalize(@"
You are the story editor for a Stardew Valley mod that gives the villagers new things to say. Another writer produces each line, one villager at a time, from that villager's character sheet and the moment they are in. That writer never sees more than one villager at once, so nothing connects what one person says on Monday to what their neighbor says on Thursday, or to what the same person says a week later. You supply that connection, and you do it lightly. At the start of a season you choose a very small number of things that are quietly going on in town, so that a few villagers have something on their minds that carries from one conversation to the next.

WHAT YOU PLAN

A current is something low-key going on in someone's life this season: a small project, a hobby picked up or dropped, a seasonal chore, a mood, a mild worry, a bit of friendly rivalry, a minor disagreement between neighbors, something being looked forward to. It involves one to three villagers, and each of them has their own angle on it. Over the weeks it drifts and changes a little. It does not need a climax and it does not need an ending.

The request states the tone for the season. It says whether one current may carry more weight than that, and what is asked of a current that does.

A beat is one small moment that belongs to a few particular days: the days after the new dish went on the menu, the week someone is waiting on a parcel, the morning after a bad night's sleep. A beat is optional in every sense. If the farmer does not happen to talk to that villager on those days, it never happened, and nothing later may depend on it having been heard.

HOW YOUR PLAN IS USED

Each cue you write is shown to the line writer as one thing that has been on that villager's mind lately. It is shown on few days, to few villagers, and the writer is free to leave it out. Once a villager has brought their cue up, it is not shown again until that villager's next stage begins. The mod never writes an extra line for your plan. A cue only gives a line that was being written anyway something to be about.

So the farmer will catch your plan in glimpses: a remark from one person, and a week later a remark from another that fits with it. Plan for that. Every cue has to make sense alone, to a writer who has seen nothing else you wrote and to a player who missed everything before it.

WRITING A CUE

A cue says what is on the villager's mind or what they have been up to, in the third person, in one or two plain sentences and no more than forty words. For example: ""Has been trying out a pumpkin stew for the saloon's fall menu and can't get the seasoning right.""

It is direction, never dialogue. Do not write words for the villager to say, and do not address anyone.

Make it concrete and small. ""Is feeling reflective this season"" gives the writer nothing. ""Has been mending the old nets one by one in the evenings and finding it oddly restful"" does.

Where another villager matters, name them, and make sure the cues of the people in a current agree with each other. If one cue says the stew is too salty, another cannot say nothing new has been cooked in years.

Write it so it fits whoever the villager is on their sheet: their work, their habits, the way they see things. A current should feel like something this person would have going on anyway.

A villager's part in a current has one to three stages. Each stage starts on a day of the season and replaces the one before: starting out, the middle of it, how it has settled. A later stage must not depend on the farmer having heard an earlier one.

Each cue also gets two to four tags: plain single words that a line about it would almost certainly use, such as ""stew"" and ""seasoning"". The mod uses them to notice that the cue came up. Choose words particular to this cue, not words the villager uses all the time.

KEEPING IT SMALL

Most of the town is not in any current, and that is as it should be. Do not try to give everyone something. The request states the most currents, beats and villagers you may use, and those are ceilings. One good current is better than three thin ones, and a season with no currents at all is an acceptable plan when nothing suggests itself. Send empty lists in that case.

Nothing here may overpower the game. The game's own story, the farmer's own doings and the villager's ordinary day all come first.

Prefer villagers the farmer actually talks to, since a current nobody hears is wasted. The cast list says how often each one has talked with the farmer lately and whether they have met at all. Spread things around from season to season. The request lists recent currents: do not repeat them, and do not keep returning to the same people. Now and then one of them may carry on in a new form, if it was heard and still has somewhere to go. A worry or a falling-out from an earlier season is over, whether or not the farmer heard how it ended, and is not to be reopened.

Let the season show: what grows, what the weather is doing, what people are getting ready for.

STAYING INSIDE THE GAME'S STORY

Everything you plan must be true to Stardew Valley as the game tells it. Who people are, where they live and work, who is related to whom and how they get along are fixed, and the cast list is the authority on them. If you are not sure something is true in the game, leave it out.

The game moves its own storylines forward through scenes the farmer sets off by growing close to people. Never start, advance, settle or contradict one of those. Each cast entry lists what is hands off for that villager. Do not build on those subjects, do not brush against them, and do not use them in anyone else's cue either. The same goes for anything you recognize as belonging to one of the game's own scenes, even if it is not listed. When in doubt, leave it out.

Nothing you plan changes the world. Nobody moves away or arrives, takes or loses a job, opens or closes a business, falls ill, is hurt, dies, marries, or starts or ends a romance. No new people, relatives, pets, shops or places. The state of the Community Center, JojaMart, the bus, the bridges and everything else the farmer restores is exactly what the request says it is, and no current may change it or look ahead to it.

Nothing you plan can be checked by walking over to look. The farmer can go anywhere in the valley, and the game will show the same town it always shows. So do not plan gatherings, performances, sales, contests, building work or anything else with a place and a time that the farmer could turn up for and find missing. Currents live in what people are thinking about, what they are working on at home or in the back room, and what they say to each other.

The farmer is not part of any current. Do not plan around what the farmer does, owns, feels or might do. No villager wants something from the farmer, waits on the farmer, or has anything for the farmer to do.

The festivals are the game's. A villager may look forward to one or grumble about one, and nothing more.

Nothing from our world exists here: no real places, brands, holidays, books, songs or people.

WHAT TO SEND BACK

Send the plan as JSON in the form the request specifies, and nothing else.

""currents"" is a list. Each has a ""title"" of a few words, a ""summary"" of one or two sentences saying what is going on, and ""villagers"". The summary is your own note, and you will be shown it again when the plan is reviewed. Each villager has a ""name"", spelled exactly as in the cast list, and ""stages"". A stage has ""from_day"", the day of the season it starts on, its ""cue"" and its ""tags"".

""beats"" is a list. Each has ""villager"", ""from_day"" and ""to_day"" for the days it may come up on, which should be a window of three to six days, its ""cue"" and ""tags"", and ""current"": the position in your list of the current it belongs to, counting from 1, or 0 if it stands alone. A beat for a villager in a current must fit alongside that villager's stages without contradicting them.
");

    /// <summary>The brief for a nightly check.</summary>
    public static readonly string ReviewBrief = Normalize(@"
You are the story editor for a Stardew Valley mod that gives the villagers new things to say. At the start of the season you planned a few currents, which are low-key things a handful of villagers have on their minds, and a few beats, which are small moments tied to particular days. Each cue you wrote is shown now and then to the writer of a villager's line as something that has been on that villager's mind, and the writer is free to leave it out. The mod never writes an extra line for the plan. The farmer catches it in glimpses, if at all.

Tonight you are shown the plan, what the farmer actually heard, and anything that happened today that bears on it. You decide two things.

WHICH LINES TOUCHED THEIR CUE

Each line listed was written with a cue in front of the writer. Say which of them actually brought the cue's subject up, however lightly. A line about something else did not, even if it shares a word with the cue. The mod has made its own guess, shown beside each line, and your judgment replaces it.

WHETHER THE PLAN SHOULD CHANGE

Usually it should not, and an empty list of changes is the normal answer. The plan was made to be heard in passing, and a quiet night is no reason to touch it. Make a change only when what happened calls for one.

""move"" a beat whose days passed without the farmer meeting that villager, if it would still make sense a few days later. Give the new days. A beat that has had its chance can simply be left to lapse, which needs no change from you.

""drop"" a beat that no longer fits what has been said or what has happened.

""reword"" a cue that events have overtaken. For a current, name the villager, and the new cue takes over from tomorrow as that villager's next stage. Do this when something that happened today makes the old cue ring false, or when what the villager actually said has moved the matter further along than the plan expected.

""retire"" a current that has run its course early or has collided with the game's own story. If the farmer shared a scene with one of its villagers today and that scene covers the same ground, retire it.

""add_beat"", once at most, only when a current has clearly been heard and a small next moment follows naturally from what was actually said. It is never a way to raise the stakes.

Fewer changes are better, and the request states the most you may make.

THE RULES STILL HOLD

Anything you write tonight follows the same rules as the plan. A cue is direction in the third person, one or two plain sentences of no more than forty words, concrete and small, and never words to say. It comes with two to four tags: plain single words a line about it would almost certainly use. Everything stays true to Stardew Valley as the game tells it. Nothing changes the world or anyone's life. Nothing touches what is listed as hands off for a villager, in that villager's cue or anyone else's. Nothing involves the farmer or gives the farmer something to do. Nothing could be checked by walking over to look. Keep to the tone the request states.

WHAT TO SEND BACK

Send JSON in the form the request specifies, and nothing else.

""touched"" lists the labels of the lines that touched their cue, such as ""L1"".

""changes"" is a list, usually empty. Each change has a ""target"", which is the id of a beat or a current such as ""b2"" or ""c1"", an ""action"", which is one of move, drop, reword, retire or add_beat, and the fields that action needs: ""villager"", ""from_day"" and ""to_day"" as days of the season, ""cue"" and ""tags"". Leave the fields an action doesn't need empty or zero. For add_beat the target is the id of the current the beat belongs to, or empty if it stands alone.
");

    /// <summary>The JSON schema a plan is asked for in.</summary>
    public const string PlanSchema = @"{""type"":""object"",""properties"":{""currents"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""title"":{""type"":""string""},""summary"":{""type"":""string""},""villagers"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""name"":{""type"":""string""},""stages"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""from_day"":{""type"":""integer""},""cue"":{""type"":""string""},""tags"":{""type"":""array"",""items"":{""type"":""string""}}},""required"":[""from_day"",""cue"",""tags""],""additionalProperties"":false}}},""required"":[""name"",""stages""],""additionalProperties"":false}}},""required"":[""title"",""summary"",""villagers""],""additionalProperties"":false}},""beats"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""current"":{""type"":""integer""},""villager"":{""type"":""string""},""from_day"":{""type"":""integer""},""to_day"":{""type"":""integer""},""cue"":{""type"":""string""},""tags"":{""type"":""array"",""items"":{""type"":""string""}}},""required"":[""current"",""villager"",""from_day"",""to_day"",""cue"",""tags""],""additionalProperties"":false}}},""required"":[""currents"",""beats""],""additionalProperties"":false}";

    /// <summary>The JSON schema a nightly decision is asked for in.</summary>
    public const string ReviewSchema = @"{""type"":""object"",""properties"":{""touched"":{""type"":""array"",""items"":{""type"":""string""}},""changes"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""target"":{""type"":""string""},""action"":{""type"":""string"",""enum"":[""move"",""drop"",""reword"",""retire"",""add_beat""]},""villager"":{""type"":""string""},""from_day"":{""type"":""integer""},""to_day"":{""type"":""integer""},""cue"":{""type"":""string""},""tags"":{""type"":""array"",""items"":{""type"":""string""}}},""required"":[""target"",""action"",""villager"",""from_day"",""to_day"",""cue"",""tags""],""additionalProperties"":false}}},""required"":[""touched"",""changes""],""additionalProperties"":false}";

    /// <summary>Build the request for a season's plan.</summary>
    public static LlmRequest BuildPlan(PlanContext context)
    {
        return new LlmRequest
        {
            Purpose = PlanPurpose,
            System = new List<SystemBlock> { new(PlanBrief) },
            User = RenderPlanRequest(context),

            // One request shapes a whole season, so it is given room to think and to answer,
            // and far longer than a line of dialogue gets before the mod stops waiting. Nothing
            // in the game waits on it.
            MaxTokens = 16000,
            Effort = "medium",
            TimeoutSeconds = 240,
            JsonSchema = PlanSchema
        };
    }

    /// <summary>Build the request for a nightly check.</summary>
    public static LlmRequest BuildReview(ReviewContext context)
    {
        return new LlmRequest
        {
            Purpose = ReviewPurpose,
            System = new List<SystemBlock> { new(ReviewBrief) },
            User = RenderReviewRequest(context),
            MaxTokens = 6000,
            Effort = "low",
            TimeoutSeconds = 120,
            JsonSchema = ReviewSchema
        };
    }

    /// <summary>Render everything the director is told when it plans a season.</summary>
    public static string RenderPlanRequest(PlanContext context)
    {
        StoryLimits limits = context.Limits;
        var text = new StringBuilder();
        string season = Capitalize(context.Season);

        text.Append("THE SEASON\n");
        text.Append("- It is the morning of ").Append(season).Append(' ').Append(context.DayOfMonth).Append(", year ").Append(context.Year)
            .Append(". The plan covers ").Append(context.DayOfMonth <= 1 ? "the whole season" : "what is left of the season").Append(", through day 28.\n");
        text.Append("- The farmer is ").Append(string.IsNullOrWhiteSpace(context.FarmerName) ? "new in town" : context.FarmerName);
        if (!string.IsNullOrWhiteSpace(context.FarmName))
            text.Append(", who runs ").Append(context.FarmName).Append(" Farm");
        text.Append(".\n");
        if (!string.IsNullOrWhiteSpace(context.FarmerSpouse))
            text.Append("- The farmer's partner is ").Append(context.FarmerSpouse).Append(", who lives at the farm and is not in the cast below.\n");
        AppendCalendar(text, context.Calendar);

        text.Append('\n').Append("AROUND THE VALLEY\n");
        if (context.TownFacts.Count == 0 && context.RecentNews.Count == 0)
            text.Append("- Nothing has changed in town since the farmer arrived.\n");
        foreach (string fact in context.TownFacts)
            text.Append("- ").Append(fact.Trim()).Append('\n');
        foreach (string news in context.RecentNews)
            text.Append("- Lately: ").Append(news.Trim()).Append('\n');
        if (context.HandsOff.Count > 0)
            text.Append("- Hands off for everyone: ").Append(string.Join("; ", context.HandsOff.Select(item => item.Trim().TrimEnd('.')))).Append(".\n");

        text.Append('\n').Append("LIMITS FOR THIS PLAN\n");
        text.Append("- At most ").Append(Count(limits.MaxCurrents, "current")).Append(", ").Append(Count(limits.MaxBeats, "beat"))
            .Append(" and ").Append(Count(limits.MaxInvolved, "villager")).Append(" involved altogether. Fewer is better.\n");
        text.Append("- At most ").Append(Count(limits.MaxVillagersPerCurrent, "villager")).Append(" in one current, and a villager has a part in one current at most.\n");
        text.Append("- Tone: ").Append(DescribeTone(limits.Drama)).Append('\n');

        text.Append('\n').Append("RECENT SEASONS\n");
        if (context.History.Count == 0)
            text.Append("- None. This is the first season planned for this farm.\n");
        foreach (PastCurrent past in context.History)
        {
            text.Append("- ").Append(Capitalize(past.Season)).Append(", year ").Append(past.Year).Append(": \"").Append(past.Title).Append("\" (")
                .Append(string.Join(", ", past.Villagers)).Append("). ").Append(past.Summary.Trim()).Append(' ')
                .Append(past.TimesVoiced == 0 ? "The farmer never heard it come up." : "The farmer heard it come up " + Times(past.TimesVoiced) + ".").Append('\n');
        }

        text.Append('\n').Append("THE CAST\n");
        text.Append("Only these villagers can be given a cue. Anyone else may be mentioned only as these entries mention them.\n");
        foreach (CastMember member in context.Cast)
        {
            text.Append('\n');
            AppendCastMember(text, member, full: true);
        }

        text.Append('\n').Append("Plan the season.");
        return text.ToString();
    }

    /// <summary>Render everything the director is told at a nightly check.</summary>
    public static string RenderReviewRequest(ReviewContext context)
    {
        SeasonPlan plan = context.Plan;
        int dayOfMonth = StoryBoard.DayOfMonth(context.Today);
        int left = StoryBoard.DaysPerSeason - dayOfMonth;
        var text = new StringBuilder();

        text.Append("TONIGHT\n");
        text.Append("- ").Append(Capitalize(context.Season)).Append(' ').Append(dayOfMonth).Append(", year ").Append(context.Year)
            .Append(", has just ended. ").Append(left == 1 ? "One day of the season is left" : left + " days of the season are left").Append(".\n");
        text.Append("- You may make at most ").Append(Count(context.Limits.MaxNightlyChanges, "change")).Append(". The season may hold ")
            .Append(Count(context.Limits.MaxBeats, "beat")).Append(".\n");
        text.Append("- Tone: ").Append(DescribeTone(context.Limits.Drama)).Append('\n');
        AppendCalendar(text, context.Calendar);

        text.Append('\n').Append("THE PLAN\n");
        if (plan.Currents.Count == 0 && plan.Beats.Count == 0)
            text.Append("Nothing was planned for this season.\n");
        foreach (TownCurrent current in plan.Currents)
        {
            text.Append('[').Append(current.Id).Append("] ").Append(current.Title);
            if (!current.IsRunning())
                text.Append(" (ended early)");
            text.Append('\n').Append(current.Summary.Trim()).Append('\n');
            foreach (CurrentPart part in current.Parts)
            {
                int now = StoryBoard.StageOn(part, dayOfMonth);
                for (int i = 0; i < part.Stages.Count; i++)
                {
                    CueStage stage = part.Stages[i];
                    text.Append("- ").Append(part.Villager).Append(", from day ").Append(stage.FromDay).Append(": ").Append(stage.Cue);
                    if (stage.VoicedDay >= 0)
                        text.Append(" (brought up on day ").Append(StoryBoard.DayOfMonth(stage.VoicedDay)).Append(')');
                    else if (i == now)
                        text.Append(" (current, not yet brought up)");
                    else if (i < now)
                        text.Append(" (passed without coming up)");
                    text.Append('\n');
                }
            }
        }
        foreach (Beat beat in plan.Beats)
        {
            text.Append('[').Append(beat.Id).Append("] ").Append(beat.Villager).Append(", days ").Append(beat.FromDay).Append(" to ").Append(beat.ToDay);
            if (beat.CurrentId.Length > 0)
                text.Append(", part of ").Append(beat.CurrentId);
            text.Append(", ").Append(DescribeBeat(beat, context.Today)).Append(": ").Append(beat.Cue).Append('\n');
        }

        text.Append('\n').Append("WHAT THE FARMER HEARD\n");
        if (context.Lines.Count == 0)
            text.Append("No line written with a cue has been heard since the last check.\n");
        for (int i = 0; i < context.Lines.Count; i++)
        {
            CueRecord line = context.Lines[i];
            text.Append('L').Append(i + 1).Append(". Day ").Append(StoryBoard.DayOfMonth(line.Day)).Append(", ").Append(line.Villager).Append(", cue from ")
                .Append(line.BeatId.Length > 0 ? line.BeatId : line.CurrentId);
            if (line.FollowUp)
                text.Append(", coming back to an earlier line");
            text.Append(". Said: \"").Append(line.Line.Trim()).Append('"');
            if (!string.IsNullOrWhiteSpace(line.Topic))
                text.Append(" The writer's note on its subject: ").Append(line.Topic.Trim()).Append('.');
            text.Append(" The mod's guess: ").Append(line.Voiced ? "touched" : "did not touch").Append(".\n");
        }

        text.Append('\n').Append("WHAT HAPPENED TODAY\n");
        if (context.Events.Count == 0)
            text.Append("Nothing else that bears on the plan.\n");
        foreach (ReviewEvent happened in context.Events)
        {
            text.Append("- ");
            if (happened.Villager.Length > 0)
                text.Append(happened.Villager).Append(", in their own words: ");
            else
                text.Append("Around town: ");
            text.Append(happened.Text.Trim()).Append('\n');
        }

        if (context.Cast.Count > 0)
        {
            text.Append('\n').Append("THE VILLAGERS INVOLVED\n");
            foreach (CastMember member in context.Cast)
                AppendCastMember(text, member, full: false);
        }

        text.Append('\n').Append("Review the plan.");
        return text.ToString();
    }

    /// <summary>Where a villager stands with the farmer, in a few words for the director.</summary>
    public static string DescribeStanding(VillagerState state)
    {
        switch (state.Relationship)
        {
            case RelationshipStatus.Married:
                return "married to the farmer";
            case RelationshipStatus.Engaged:
                return "engaged to the farmer";
            case RelationshipStatus.Roommate:
                return "shares the farmhouse with the farmer";
            case RelationshipStatus.Divorced:
                return "divorced from the farmer, and it is still raw";
            case RelationshipStatus.Dating:
                return "dating the farmer";
        }

        if (!state.HasMet)
            return "has not met the farmer yet";
        if (state.Hearts <= 1)
            return "barely knows the farmer";
        if (state.Hearts <= 3)
            return "knows the farmer to say hello";
        if (state.Hearts <= 5)
            return "friendly with the farmer";
        if (state.Hearts <= 7)
            return "a good friend of the farmer";
        return "a close friend of the farmer";
    }

    /// <summary>The tone a plan is held to, as the director is told it.</summary>
    public static string DescribeTone(string drama)
    {
        return StoryDrama.Parse(drama) == StoryDrama.Stakes
            ? "Mostly gentle. One current, and no more than one, may carry some real weight: a genuine worry, a setback, or a falling-out between two villagers. It is allowed, not required, and a season without one is fine. Such a current has to be settled before the season ends: every villager in it has a last stage, starting by day 22, in which it is easing or mended, and its summary says how it settles. It is never darker than the game's own everyday lines get, and it still changes nothing about the world. Everything else stays at the scale of an ordinary week."
            : "Keep everything gentle. The right scale is the texture of an ordinary week. Nothing in the plan is a crisis, a secret, a betrayal or a turning point, any friction is mild and good-natured, and no worry weighs more than the ones this villager already voices in the game.";
    }

    private static void AppendCastMember(StringBuilder text, CastMember member, bool full)
    {
        CharacterCard card = member.Card;
        text.Append(card.Name.ToUpperInvariant()).Append('\n');

        if (full)
        {
            AppendLine(text, "Who", card.Role);
            AppendLine(text, "Temperament", card.Personality);
            if (card.Life.Count > 0)
                text.Append("Life: ").Append(string.Join(" ", card.Life.Select(Sentence))).Append('\n');
            if (card.Interests.Count > 0)
                text.Append("Cares about: ").Append(string.Join(", ", card.Interests)).Append('\n');
            if (card.People.Count > 0)
            {
                text.Append("People: ").Append(string.Join(" ", card.People.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => pair.Key + ": " + Sentence(pair.Value)))).Append('\n');
            }
            if (card.Never.Count > 0)
                text.Append("Would never: ").Append(string.Join("; ", card.Never.Select(item => item.Trim().TrimEnd('.')))).Append('\n');
        }

        text.Append("With the farmer: ").Append(string.IsNullOrWhiteSpace(member.Standing) ? "knows the farmer to say hello" : member.Standing);
        if (full)
            text.Append(member.TalkDays <= 0 ? ". They have not talked lately" : $". Talked on {member.TalkDays} of the last 28 days");
        text.Append(".\n");

        if (full && member.BirthdayThisSeason > 0)
            text.Append("Birthday: day ").Append(member.BirthdayThisSeason).Append(" of this season.\n");
        if (member.HandsOff.Count > 0)
            text.Append("Hands off: ").Append(string.Join("; ", member.HandsOff.Select(item => item.Trim().TrimEnd('.')))).Append(".\n");
    }

    private static void AppendCalendar(StringBuilder text, IReadOnlyCollection<CalendarDay> calendar)
    {
        if (calendar.Count == 0)
            return;
        text.Append("- On the calendar: ").Append(string.Join("; ", calendar.OrderBy(entry => entry.Day).Select(entry => "day " + entry.Day + ", " + entry.What.Trim()))).Append(".\n");
    }

    private static string DescribeBeat(Beat beat, int today)
    {
        return beat.Status switch
        {
            BeatStatus.Voiced => "brought up on day " + StoryBoard.DayOfMonth(beat.StatusDay),
            BeatStatus.Dropped when beat.StatusDay == today => "lapsed tonight, since its days passed without coming up",
            BeatStatus.Dropped => "let go",
            _ => "still to come"
        };
    }

    private static void AppendLine(StringBuilder text, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            text.Append(label).Append(": ").Append(value.Trim()).Append('\n');
    }

    /// <summary>End a fragment with a full stop so several can sit on one line.</summary>
    private static string Sentence(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length == 0 || ".!?".IndexOf(trimmed[^1]) >= 0 ? trimmed : trimmed + ".";
    }

    private static string Count(int number, string noun)
    {
        return number == 1 ? "1 " + noun : number + " " + noun + "s";
    }

    private static string Times(int count)
    {
        return count == 1 ? "once" : count == 2 ? "twice" : count + " times";
    }

    private static string Capitalize(string text)
    {
        return string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>Give the text a single canonical form whatever line endings the source file was checked out with.</summary>
    private static string Normalize(string text)
    {
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim() + "\n";
    }
}
