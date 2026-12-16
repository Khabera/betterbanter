using System.Text;
using TownTalk.Core.Characters;
using TownTalk.Core.Llm;
using TownTalk.Core.Memory;
using TownTalk.Core.Story;
using TownTalk.Core.Text;
using TownTalk.Core.World;

namespace TownTalk.Core.Prompting;

/// <summary>Everything needed to write one line for one villager.</summary>
public sealed class DialogueContext
{
    public CharacterCard Card { get; set; } = new();
    public VillagerFacts Facts { get; set; } = new();
    public VillagerState State { get; set; } = new();
    public WorldSnapshot World { get; set; } = new();
    public VillagerMemory Memory { get; set; } = new();
    public TownMemory Town { get; set; } = new();

    /// <summary>Clean sample lines from the game's own dialogue for this villager (see <see cref="CanonLines"/>).</summary>
    public List<string> SampleLines { get; set; } = new();

    /// <summary>How many remembered moments to show the writer.</summary>
    public int MaxMemories { get; set; } = 6;

    /// <summary>Why an earlier draft was thrown out, when this is a second attempt.</summary>
    public string RetryReason { get; set; } = "";

    /// <summary>
    /// Something the villager said on an earlier day that they come back to this time, or null
    /// for an ordinary line. See <see cref="FollowUps"/>.
    /// </summary>
    public SaidLine? FollowUp { get; set; }

    /// <summary>
    /// Something the season's plan has put on this villager's mind, or null. Most lines carry
    /// none. See <see cref="StoryBoard"/>.
    /// </summary>
    public StoryCue? Cue { get; set; }
}

/// <summary>
/// Builds the prompts.
///
/// A dialogue prompt is ordered from least to most changeable so the prompt cache can do its
/// job, with a cache breakpoint wherever the text starts changing more often:
///   1. the writer's brief, identical for every request, cached for an hour;
///   2. the villager's card and the facts the game holds about them, which stay the same for
///      the whole save, cached for an hour so the next visit to that villager reads it back;
///   3. a handful of the villager's own lines, picked afresh each day, cached for the few
///      minutes in which a second line or a retry for the same villager follows;
///   4. the scene and the villager's memory, which change with every request and are never
///      cached.
/// A cache read costs a twentieth of the normal input price on the default model, and every
/// read starts the block's time over.
/// </summary>
public static class PromptBuilder
{
    /// <summary>Build the request for one line of dialogue.</summary>
    public static LlmRequest BuildDialogue(DialogueContext context)
    {
        return new LlmRequest
        {
            Purpose = "dialogue",
            System = SystemFor(context),
            User = RenderScene(context),
            MaxTokens = 3000
        };
    }

    /// <summary>
    /// Build the request for what a villager says on being handed a gift. The line is kept and
    /// said again whenever the farmer brings the same thing that season, so the prompt leaves
    /// out everything that belongs to one particular day.
    /// </summary>
    public static LlmRequest BuildGiftReaction(DialogueContext context, GiftInfo gift)
    {
        return new LlmRequest
        {
            Purpose = "gift",
            System = SystemFor(context),
            User = RenderGiftScene(context, gift),
            MaxTokens = 3000
        };
    }

    /// <summary>Build the request for a villager's nightly impression of the farmer.</summary>
    /// <param name="card">The villager's card.</param>
    /// <param name="facts">Facts read from the game.</param>
    /// <param name="memory">The villager's memory.</param>
    /// <param name="newEvents">Events since the last summary.</param>
    /// <param name="farmerName">The farmer's name.</param>
    /// <param name="today">The day being summarized, as days since the save began.</param>
    public static LlmRequest BuildSummary(CharacterCard card, VillagerFacts facts, VillagerMemory memory, IReadOnlyList<MemoryEvent> newEvents, string farmerName, int today)
    {
        string name = DisplayName(card, facts);
        var user = new StringBuilder();

        user.Append("Villager: ").Append(name).Append('\n');
        AppendLine(user, "Who they are", card.Role);
        AppendLine(user, "Temperament", card.Personality);
        AppendLine(user, "How they talk", card.Voice);
        user.Append("The farmer's name: ").Append(farmerName).Append('\n');

        user.Append('\n').Append("The impression ").Append(name).Append(" held until now:\n");
        user.Append(string.IsNullOrWhiteSpace(memory.Summary) ? "None yet. They are only getting to know the farmer." : memory.Summary.Trim()).Append('\n');

        user.Append('\n').Append("What has happened since:\n");
        foreach (MemoryEvent memoryEvent in newEvents.OrderBy(e => e.Day))
            user.Append("- ").Append(MemoryRetriever.Ago(today, memoryEvent.Day)).Append(": ").Append(memoryEvent.Text.Trim()).Append('\n');

        var linesToday = memory.RecentLines.Where(l => l.Day == today).ToList();
        if (linesToday.Count > 0)
        {
            user.Append('\n').Append("What ").Append(name).Append(" said to the farmer today:\n");
            foreach (SaidLine line in linesToday)
                user.Append("- \"").Append(line.Text.Trim()).Append("\"\n");
        }

        user.Append('\n').Append("Write the impression ").Append(name).Append(" holds of the farmer now.");

        return new LlmRequest
        {
            Purpose = "summary",
            // The nights come a quarter of an hour or so apart, so only an hour-long entry
            // would last from one to the next. At its present length this brief is under the
            // 512 tokens the API needs before it caches anything, so the mark changes nothing
            // yet; it is there for when the brief grows.
            System = new List<SystemBlock> { new(Brief.Summary, CacheLife.OneHour) },
            User = user.ToString(),
            MaxTokens = 3000
        };
    }

    /// <summary>
    /// The system prompt for a line from a villager, an everyday one or a reaction to a gift.
    /// Both kinds send exactly the same blocks, so whichever comes first writes the cache the
    /// other reads when they share a model.
    /// </summary>
    private static List<SystemBlock> SystemFor(DialogueContext context)
    {
        var system = new List<SystemBlock>
        {
            new(Brief.Dialogue, CacheLife.OneHour),
            new(RenderCard(context.Card, context.Facts), CacheLife.OneHour)
        };

        string samples = RenderSampleLines(context.Card, context.Facts, context.SampleLines);
        if (samples.Length > 0)
            system.Add(new SystemBlock(samples, CacheLife.FiveMinutes));

        return system;
    }

    /// <summary>
    /// Render the villager's whole character sheet: the card, then their lines from the game.
    /// The request sends the two as separate blocks; this is the sheet as one text, for showing.
    /// </summary>
    public static string RenderCharacterSheet(CharacterCard card, VillagerFacts facts, IReadOnlyList<string> sampleLines)
    {
        string samples = RenderSampleLines(card, facts, sampleLines);
        return samples.Length > 0 ? RenderCard(card, facts) + "\n" + samples : RenderCard(card, facts);
    }

    /// <summary>
    /// Render the lasting part of a villager's sheet: their card and the facts the game holds
    /// about them. Nothing here may depend on the day, the weather, the farmer's standing with
    /// them or anything else that moves, because the API caches this text and a single changed
    /// character means paying to write it again.
    /// </summary>
    public static string RenderCard(CharacterCard card, VillagerFacts facts)
    {
        string name = DisplayName(card, facts);
        var sheet = new StringBuilder();

        sheet.Append("CHARACTER SHEET: ").Append(name).Append('\n');
        AppendLine(sheet, "Who " + name + " is", card.Role);
        AppendLine(sheet, "Temperament", card.Personality);
        AppendLine(sheet, "How " + name + " talks", card.Voice);
        AppendList(sheet, name + "'s life", card.Life);

        if (card.Interests.Count > 0)
            sheet.Append("Cares about: ").Append(string.Join(", ", card.Interests)).Append('\n');

        if (card.People.Count > 0)
        {
            sheet.Append("The people around ").Append(name).Append(":\n");
            foreach (var pair in card.People.OrderBy(p => p.Key, StringComparer.Ordinal))
                sheet.Append("- ").Append(pair.Key).Append(": ").Append(pair.Value).Append('\n');
        }

        var stages = new List<string>();
        if (!string.IsNullOrWhiteSpace(card.Closeness.Early))
            stages.Add("- While they barely know each other: " + card.Closeness.Early);
        if (!string.IsNullOrWhiteSpace(card.Closeness.Friend))
            stages.Add("- As friends: " + card.Closeness.Friend);
        if (!string.IsNullOrWhiteSpace(card.Closeness.Close))
            stages.Add("- Once close: " + card.Closeness.Close);
        if (!string.IsNullOrWhiteSpace(card.Closeness.Partner))
            stages.Add("- As a partner: " + card.Closeness.Partner);
        if (stages.Count > 0)
        {
            sheet.Append("How ").Append(name).Append(" is with the farmer:\n");
            foreach (string stage in stages)
                sheet.Append(stage).Append('\n');
        }

        AppendList(sheet, name + " would never", card.Never);

        if (!string.IsNullOrWhiteSpace(facts.Birthday))
            sheet.Append("Birthday: ").Append(facts.Birthday).Append('\n');
        if (facts.Loves.Count > 0)
            sheet.Append("Favorite things: ").Append(string.Join(", ", facts.Loves)).Append('\n');

        return sheet.ToString();
    }

    /// <summary>
    /// Render a handful of the villager's own lines from the game, which show the voice. The
    /// pick changes from day to day and must not change within one, so a second request for the
    /// same villager soon after the first sends the same text. Empty when there are no lines.
    /// </summary>
    public static string RenderSampleLines(CharacterCard card, VillagerFacts facts, IReadOnlyList<string> sampleLines)
    {
        if (sampleLines.Count == 0)
            return "";

        string name = DisplayName(card, facts);
        var sheet = new StringBuilder();
        sheet.Append("LINES ").Append(name.ToUpperInvariant()).Append(" SAYS IN THE GAME\n");
        sheet.Append("These show the voice. Match how they sound and never reuse what they say. {farmer} stands for the farmer's name.\n");
        foreach (string line in sampleLines)
            sheet.Append("- ").Append(line).Append('\n');

        return sheet.ToString();
    }

    /// <summary>The parts of a request's system prompt that are about one villager, as one text for showing.</summary>
    public static string DescribeVillagerBlocks(LlmRequest request)
    {
        return string.Join("\n", request.System.Skip(1).Select(block => block.Text.TrimEnd('\n')));
    }

    /// <summary>Render the part of the prompt that is specific to this moment.</summary>
    public static string RenderScene(DialogueContext context)
    {
        CharacterCard card = context.Card;
        WorldSnapshot world = context.World;
        VillagerState state = context.State;
        string name = DisplayName(card, context.Facts);
        var scene = new StringBuilder();

        // The moment. Everything under this heading is background: it keeps the line from
        // contradicting the world, and the brief tells the writer it is not a list to work through.
        scene.Append("THE MOMENT\n");
        scene.Append("Background. The line must not contradict it and needn't mention any of it.\n");
        scene.Append("- It is ").Append(world.Weekday).Append(", ").Append(Capitalize(world.Season)).Append(' ').Append(world.DayOfMonth)
            .Append(", year ").Append(world.Year).Append(", ").Append(DescribeTime(world.TimeOfDay)).Append(".\n");
        scene.Append("- Weather: ").Append(world.Weather);
        if (!string.IsNullOrWhiteSpace(world.WeatherTomorrow))
            scene.Append(". Tomorrow's forecast: ").Append(world.WeatherTomorrow);
        scene.Append(".\n");

        scene.Append("- ").Append(name).Append(" is ");
        scene.Append(string.IsNullOrWhiteSpace(world.Location) ? "out and about" : "at " + world.Location);
        scene.Append(world.Outdoors ? ", outdoors" : ", indoors").Append(".");
        if (world.OthersPresent.Count > 0)
            scene.Append(" Also here: ").Append(string.Join(", ", world.OthersPresent)).Append('.');
        scene.Append('\n');

        if (!string.IsNullOrWhiteSpace(world.FarmerHolding))
            scene.Append("- The farmer is carrying ").Append(world.FarmerHolding).Append(".\n");

        if (world.TownFacts.Count > 0)
        {
            scene.Append("- Around the valley: ").Append(string.Join(" ", world.TownFacts)).Append('\n');
        }

        // the few things that are out of the ordinary today, set apart from the background
        List<string> notable = NotableToday(context, name);
        if (notable.Count > 0)
        {
            scene.Append('\n').Append("WORTH A MENTION TODAY\n");
            scene.Append("Out of the ordinary, so ").Append(name).Append(" may well bring one up. One at most.\n");
            foreach (string item in notable)
                scene.Append("- ").Append(item).Append('\n');
        }

        // the two of them
        AppendFarmer(scene, context, name);

        if (state.LinesSaidToday > 0)
            scene.Append("- The farmer already stopped to talk today and has come back. No greeting this time: say something new, as if another thought has crossed ").Append(name).Append("'s mind.\n");
        else if (state.TalkedToday)
            scene.Append("- They have already exchanged a few words today.\n");
        else
            scene.Append("- They haven't spoken yet today.\n");

        AppendSecrets(scene, card, state);

        // memory, what has been said, and a thread to pick up
        AppendMemory(scene, context, name);
        AppendSaid(scene, context, name);
        AppendFollowUp(scene, context, name);

        // the ask
        scene.Append('\n');
        if (!string.IsNullOrWhiteSpace(context.RetryReason))
            scene.Append("An earlier draft was set aside because ").Append(context.RetryReason.TrimEnd('.')).Append(". Write a different line that avoids this.\n");

        scene.Append("Write what ").Append(name).Append(" says now.");
        AppendLanguage(scene, world);

        return scene.ToString();
    }

    /// <summary>Render the scene for a reaction to a gift.</summary>
    public static string RenderGiftScene(DialogueContext context, GiftInfo gift)
    {
        CharacterCard card = context.Card;
        WorldSnapshot world = context.World;
        VillagerState state = context.State;
        VillagerMemory memory = context.Memory;
        string name = DisplayName(card, context.Facts);
        string item = string.IsNullOrWhiteSpace(gift.Name) ? "the gift" : gift.Name.Trim();
        var scene = new StringBuilder();

        scene.Append("THE GIFT\n");
        scene.Append("- The farmer has just handed ").Append(name).Append(" a gift: ").Append(item);
        if (!string.IsNullOrWhiteSpace(gift.Category))
            scene.Append(" (").Append(gift.Category.Trim().ToLowerInvariant()).Append(')');
        scene.Append(".\n");
        if (!string.IsNullOrWhiteSpace(gift.Description))
            scene.Append("- What it is: ").Append(gift.Description.Trim()).Append('\n');
        scene.Append("- How ").Append(name).Append(" feels about it: ").Append(DescribeTaste(gift.Taste)).Append('\n');
        if (!string.IsNullOrWhiteSpace(gift.StockLine))
            scene.Append("- The game's stock line for a gift ").Append(name).Append(" feels this way about: \"")
                .Append(gift.StockLine.Trim().Replace("{farmer}", string.IsNullOrWhiteSpace(world.FarmerName) ? "you" : world.FarmerName))
                .Append("\" React about that strongly, in new words.\n");
        if (state.IsBirthdayToday)
            scene.Append("- Today is ").Append(name).Append("'s birthday, and this is a birthday present.\n");
        scene.Append("- The season is ").Append(world.Season).Append(", year ").Append(world.Year).Append(".\n");

        AppendFarmer(scene, context, name);
        AppendSecrets(scene, card, state);

        scene.Append('\n').Append("WHAT ").Append(name.ToUpperInvariant()).Append(" REMEMBERS\n");
        scene.Append("- Overall impression of the farmer: ");
        scene.Append(string.IsNullOrWhiteSpace(memory.Summary) ? "none yet." : memory.Summary.Trim()).Append('\n');
        AppendSaidLines(scene, memory, world.Day, "- Already said to the farmer. Never repeat or rephrase these:");

        scene.Append('\n');
        if (!string.IsNullOrWhiteSpace(context.RetryReason))
            scene.Append("An earlier draft was set aside because ").Append(context.RetryReason.TrimEnd('.')).Append(". Write a different line that avoids this.\n");

        scene.Append("Write what ").Append(name).Append(" says on being handed the ").Append(item).Append(". ");
        scene.Append(name).Append(" will say this same line whenever the farmer brings the same thing again this season, so keep it to the gift and to ")
            .Append(name).Append(". Leave out the hour, the weather, the day of the week, where they are standing, who else is around, and any earlier gift or conversation. One dialogue box.");
        AppendLanguage(scene, world);

        return scene.ToString();
    }

    /// <summary>Describe how a villager feels about a gift, as the writer needs to hear it.</summary>
    public static string DescribeTaste(string taste)
    {
        return taste switch
        {
            GiftTaste.Love => "Loves it. It is a favorite, and that shows.",
            GiftTaste.Like => "Likes it. A good present, gladly taken.",
            GiftTaste.Dislike => "Doesn't like it, and isn't good at hiding that.",
            GiftTaste.Hate => "Can't stand it, and isn't pleased to be handed it.",
            _ => "No strong feelings either way. Takes it politely."
        };
    }

    /// <summary>The meaningful words of the current scene, used to decide which memories it brings to mind.</summary>
    public static HashSet<string> SceneKeywords(WorldSnapshot world, VillagerState state)
    {
        var parts = new List<string?>
        {
            world.Season, world.Weather, world.FestivalToday, world.FestivalTomorrow, world.Location, world.FarmerHolding
        };
        parts.AddRange(world.OthersPresent);
        if (state.IsBirthdayToday)
            parts.Add("birthday");
        return Words.Keywords(parts);
    }

    /// <summary>Describe where a villager stands with the farmer, without numbers or game terms.</summary>
    public static string DescribeCloseness(VillagerState state)
    {
        switch (state.Relationship)
        {
            case RelationshipStatus.Married:
                return "They are married and share the farmhouse.";
            case RelationshipStatus.Engaged:
                return "They are engaged, and the wedding is days away.";
            case RelationshipStatus.Roommate:
                return "They share the farmhouse as roommates and are good friends.";
            case RelationshipStatus.Divorced:
                return "They were married and are now divorced. It is still raw.";
            case RelationshipStatus.Dating:
                return "They are dating. The town knows.";
        }

        if (!state.HasMet)
            return "They have never spoken. The farmer is new in town and this is their first conversation.";
        if (state.Hearts <= 1)
            return "They barely know each other. The farmer is still the new face in town.";
        if (state.Hearts <= 3)
            return "They know each other to say hello. It is mostly small talk.";
        if (state.Hearts <= 5)
            return "They are friendly and chat when they cross paths.";
        if (state.Hearts <= 7)
            return "They are good friends. The villager is relaxed and honest around the farmer.";
        return "They are close friends. The villager trusts the farmer with things most people never hear.";
    }

    /// <summary>Describe the game clock in words, such as "half past two in the afternoon".</summary>
    public static string DescribeTime(int timeOfDay)
    {
        int hour = (timeOfDay / 100) % 24;
        int minute = timeOfDay % 100;

        string part = hour switch
        {
            < 5 => "in the middle of the night",
            < 9 => "early in the morning",
            < 12 => "in the morning",
            12 => "around midday",
            < 17 => "in the afternoon",
            < 21 => "in the evening",
            _ => "late at night"
        };

        int displayHour = hour % 12 == 0 ? 12 : hour % 12;
        string suffix = hour < 12 ? "AM" : "PM";
        return $"{displayHour}:{minute:00} {suffix}, {part}";
    }

    private static void AppendSecrets(StringBuilder scene, CharacterCard card, VillagerState state)
    {
        bool partner = state.Relationship is RelationshipStatus.Dating or RelationshipStatus.Engaged or RelationshipStatus.Married;
        var locked = new List<Secret>();
        var open = new List<Secret>();
        foreach (Secret secret in card.Secrets)
        {
            if (IsUnlocked(secret, state.Hearts, partner))
                open.Add(secret);
            else
                locked.Add(secret);
        }

        if (locked.Count > 0)
        {
            scene.Append("- Keeps private for now, so steer around these and don't hint: ");
            scene.Append(string.Join("; ", locked.Select(s => s.Topic.TrimEnd('.')))).Append(".\n");
        }
        if (open.Count > 0)
        {
            scene.Append("- Has come to trust the farmer with these. They can colour a line but shouldn't be retold:\n");
            foreach (Secret secret in open)
                scene.Append("  - ").Append(secret.Detail.Trim()).Append('\n');
        }
    }

    /// <summary>Whether a villager would talk about a secret at this point.</summary>
    public static bool IsUnlocked(Secret secret, int hearts, bool isPartner)
    {
        return hearts >= secret.MinHearts || (isPartner && secret.MinHearts <= 10);
    }

    private static void AppendMemory(StringBuilder scene, DialogueContext context, string name)
    {
        WorldSnapshot world = context.World;
        VillagerMemory memory = context.Memory;

        scene.Append('\n').Append("WHAT ").Append(name.ToUpperInvariant()).Append(" REMEMBERS\n");
        scene.Append("Background as well. Most lines touch none of it.\n");
        scene.Append("- Overall impression of the farmer: ");
        scene.Append(string.IsNullOrWhiteSpace(memory.Summary) ? "none yet." : memory.Summary.Trim()).Append('\n');

        HashSet<string> keywords = SceneKeywords(world, context.State);
        List<MemoryEvent> moments = MemoryRetriever.Select(memory.Events, keywords, world.Day, world.Season, world.DayOfMonth, context.MaxMemories);
        if (moments.Count > 0)
        {
            scene.Append("- Moments, in ").Append(name).Append("'s own words:\n");
            foreach (MemoryEvent moment in moments)
                scene.Append("  - ").Append(MemoryRetriever.Ago(world.Day, moment.Day)).Append(": ").Append(moment.Text.Trim()).Append('\n');
        }

        List<MemoryEvent> news = MemoryRetriever.Select(context.Town.News, keywords, world.Day, world.Season, world.DayOfMonth, 3)
            .Where(n => world.Day - n.Day <= 28)
            .ToList();
        if (news.Count > 0)
        {
            scene.Append("- Town talk ").Append(name).Append(" has heard:\n");
            foreach (MemoryEvent item in news)
                scene.Append("  - ").Append(MemoryRetriever.Ago(world.Day, item.Day)).Append(": ").Append(item.Text.Trim()).Append('\n');
        }

    }

    /// <summary>The out-of-the-ordinary things about today that a villager might naturally bring up.</summary>
    private static List<string> NotableToday(DialogueContext context, string name)
    {
        WorldSnapshot world = context.World;
        var notable = new List<string>();

        if (context.State.IsBirthdayToday)
            notable.Add("Today is " + name + "'s birthday.");
        if (!string.IsNullOrWhiteSpace(world.FestivalToday))
            notable.Add("Today is " + world.FestivalToday + ".");
        if (!string.IsNullOrWhiteSpace(world.FestivalTomorrow) && !string.Equals(world.FestivalTomorrow, world.FestivalToday, StringComparison.OrdinalIgnoreCase))
            notable.Add("Tomorrow is " + world.FestivalTomorrow + ".");
        if (context.State.GiftedToday)
            notable.Add("The farmer gave " + name + " something earlier today.");

        // something the season's plan has put on the villager's mind; see StoryBoard
        StoryCue? cue = context.Cue;
        if (cue != null && !cue.ForFollowUp && !string.IsNullOrWhiteSpace(cue.Text))
        {
            var item = new StringBuilder();
            item.Append("On ").Append(name).Append("'s mind lately: ").Append(Sentence(cue.Text));
            item.Append(" If it comes up, it is a passing remark in ").Append(name).Append("'s own words. It asks nothing of the farmer and offers nothing to go and see.");
            if (!string.IsNullOrWhiteSpace(cue.EarlierTopic))
                item.Append(' ').Append(name).Append(" has mentioned this to the farmer before (").Append(cue.EarlierTopic.Trim()).Append("), so a remark now moves on from there.");
            notable.Add(item.ToString());
        }

        return notable;
    }

    /// <summary>What the villager has said lately and the subjects already raised, so neither comes round again.</summary>
    private static void AppendSaid(StringBuilder scene, DialogueContext context, string name)
    {
        VillagerMemory memory = context.Memory;
        int today = context.World.Day;

        // the thread being picked up, and a subject the season's plan carries forward, are the
        // two things a villager is meant to come back to
        string carried = context.Cue?.EarlierTopic ?? "";
        List<SaidLine> subjects = Topics.Recent(memory, today)
            .Where(line => context.FollowUp == null || !Topics.Same(line.Topic, context.FollowUp.Topic))
            .Where(line => carried.Length == 0 || !Topics.Same(line.Topic, carried))
            .ToList();
        if (memory.RecentLines.Count == 0)
            return;

        scene.Append('\n').Append("WHAT ").Append(name.ToUpperInvariant()).Append(" HAS ALREADY SAID TO THE FARMER\n");
        AppendSaidLines(scene, memory, today, "- Never repeat or rephrase these:");
        if (subjects.Count > 0)
        {
            scene.Append("- Subjects already raised, most recent first. Choose something that isn't among them: ");
            scene.Append(string.Join("; ", subjects.Select(line => line.Topic + " (" + MemoryRetriever.Ago(today, line.Day) + ")"))).Append(".\n");
        }
    }

    /// <summary>The earlier line the villager comes back to this time, when there is one.</summary>
    private static void AppendFollowUp(StringBuilder scene, DialogueContext context, string name)
    {
        SaidLine? earlier = context.FollowUp;
        if (earlier == null)
            return;

        scene.Append('\n').Append("PICK UP A THREAD\n");
        scene.Append("- ").Append(Capitalize(MemoryRetriever.Ago(context.World.Day, earlier.Day))).Append(' ').Append(name).Append(" said to the farmer: \"").Append(earlier.Text.Trim()).Append("\"\n");
        if (!string.IsNullOrWhiteSpace(earlier.Topic))
            scene.Append("- That was about: ").Append(earlier.Topic.Trim()).Append(".\n");
        if (context.Cue is { ForFollowUp: true } cue && !string.IsNullOrWhiteSpace(cue.Text))
            scene.Append("- Where the matter stands now: ").Append(Sentence(cue.Text)).Append(" Keep to that. It asks nothing of the farmer and offers nothing to go and see.\n");
        scene.Append("- This time ").Append(name).Append(" comes back to it: where it stands now, how it turned out, or that it is still on their mind. This takes the place of an ordinary line, and nothing else needs mentioning.\n");
    }

    private static void AppendSaidLines(StringBuilder scene, VillagerMemory memory, int today, string heading)
    {
        var said = memory.RecentLines.Skip(Math.Max(0, memory.RecentLines.Count - 6)).ToList();
        if (said.Count == 0)
            return;

        scene.Append(heading).Append('\n');
        foreach (SaidLine line in said)
            scene.Append("  - ").Append(MemoryRetriever.Ago(today, line.Day)).Append(": \"").Append(line.Text.Trim()).Append("\"\n");
    }

    /// <summary>Who the farmer is and where the two of them stand.</summary>
    private static void AppendFarmer(StringBuilder scene, DialogueContext context, string name)
    {
        WorldSnapshot world = context.World;

        scene.Append('\n').Append(name.ToUpperInvariant()).Append(" AND THE FARMER\n");
        scene.Append("- The farmer is ").Append(world.FarmerName);
        if (!string.IsNullOrWhiteSpace(world.FarmerGender))
            scene.Append(", a ").Append(world.FarmerGender);
        if (!string.IsNullOrWhiteSpace(world.FarmName))
            scene.Append(", who runs ").Append(world.FarmName).Append(" Farm");
        scene.Append(".\n");
        scene.Append("- Where they stand: ").Append(DescribeCloseness(context.State)).Append('\n');

        if (!string.IsNullOrWhiteSpace(world.FarmerSpouse) && !string.Equals(world.FarmerSpouse, context.Card.Name, StringComparison.OrdinalIgnoreCase))
            scene.Append("- The farmer's partner is ").Append(world.FarmerSpouse).Append(", as the whole town knows.\n");
    }

    private static void AppendLanguage(StringBuilder scene, WorldSnapshot world)
    {
        if (!string.IsNullOrWhiteSpace(world.Language) && !string.Equals(world.Language, "English", StringComparison.OrdinalIgnoreCase))
            scene.Append(" Write the dialogue in ").Append(world.Language).Append(", the language this player's game is set to. Keep the mood line in English.");
    }

    private static string DisplayName(CharacterCard card, VillagerFacts facts)
    {
        return string.IsNullOrWhiteSpace(facts.DisplayName) ? card.Name : facts.DisplayName;
    }

    private static void AppendLine(StringBuilder builder, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            builder.Append(label).Append(": ").Append(value.Trim()).Append('\n');
    }

    private static void AppendList(StringBuilder builder, string label, IReadOnlyCollection<string> values)
    {
        if (values.Count == 0)
            return;
        builder.Append(label).Append(":\n");
        foreach (string value in values)
            builder.Append("- ").Append(value.Trim()).Append('\n');
    }

    /// <summary>End a note with a full stop so more can follow it on the same line.</summary>
    private static string Sentence(string text)
    {
        string trimmed = text.Trim();
        return trimmed.Length == 0 || ".!?".IndexOf(trimmed[^1]) >= 0 ? trimmed : trimmed + ".";
    }

    private static string Capitalize(string text)
    {
        return string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
