using TownTalk.Core.Characters;
using TownTalk.Core.Guardrails;
using TownTalk.Core.Llm;
using TownTalk.Core.Memory;
using TownTalk.Core.Prompting;
using TownTalk.Core.Story;
using TownTalk.Core.World;

// Shows the prompt TownTalk builds for a villager, outside the game, and can send it to Claude.
// It is the quick way to tune a personality card: edit the card, run this, read the lines.
//
//   dotnet run --project tools/PromptPreview -- Abigail
//   dotnet run --project tools/PromptPreview -- Shane --hearts 6 --weather raining --location "The Stardrop Saloon" --time 1900
//   dotnet run --project tools/PromptPreview -- Abigail --send 3
//   dotnet run --project tools/PromptPreview -- Abigail --gift Amethyst --taste love
//
// --followup has the villager pick up something they said a few days earlier.
// --gift shows the prompt for a reaction to being handed that item instead of an everyday line.
// With --send it goes to the gift model (--gift-model, Haiku 5.5 unless you say otherwise).
//
// --cue "TEXT" puts something from a season's plan on the villager's mind, as the story director
// would on the odd line.
//
//   dotnet run --project tools/PromptPreview -- --plan --season fall
//   dotnet run --project tools/PromptPreview -- --plan --season fall --send
//
// --plan shows the request the story director makes at the start of a season, for the whole
// cast, in place of a villager's line. With --send it asks for the plan, holds the reply to the
// same rules the mod does, and prints what was kept and what was left out. --drama, --currents
// and --beats set the limits the plan is asked to keep to.
//
// --send N asks Claude for N lines and needs the ANTHROPIC_API_KEY environment variable. The
// game's own sample lines aren't available outside the game; pass --samples <file> with one
// line of the villager's dialogue per row to include some.

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("Usage: PromptPreview <villager> [--hearts N] [--season S] [--day N] [--year N] [--time HHMM] [--weather TEXT]");
    Console.WriteLine("                     [--location TEXT] [--farmer NAME] [--farm NAME] [--status friendly|dating|engaged|married|divorced]");
    Console.WriteLine("                     [--again] [--followup] [--samples FILE] [--cards FOLDER] [--model ID] [--send N]");
    Console.WriteLine("                     [--said \"SUBJECT | LINE\"] [--gift ITEM] [--taste love|like|neutral|dislike|hate] [--birthday] [--gift-model ID]");
    Console.WriteLine("                     [--cue TEXT]");
    Console.WriteLine("       PromptPreview --plan [--season S] [--day N] [--year N] [--hearts N] [--drama gentle|stakes] [--currents N] [--beats N]");
    Console.WriteLine("                     [--farmer NAME] [--farm NAME] [--cards FOLDER] [--director-model ID] [--send]");
    return 0;
}

string villager = args[0];
string Option(string name, string fallback)
{
    int index = Array.IndexOf(args, "--" + name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
}
bool Flag(string name) => args.Contains("--" + name);
int Number(string name, int fallback) => int.TryParse(Option(name, ""), out int value) ? value : fallback;

string cardFolder = Option("cards", FindCardFolder());
CardLibrary cards = CardLibrary.LoadFolder(cardFolder, Console.Error.WriteLine);
if (Flag("plan"))
    return await PreviewPlan();

if (!cards.TryGet(villager, out CharacterCard card))
{
    Console.Error.WriteLine($"No card for '{villager}'. Cards found: {string.Join(", ", cards.Names)}");
    return 1;
}

int hearts = Number("hearts", 4);
int dayOfMonth = Number("day", 9);
int year = Number("year", 1);
string season = Option("season", "summer").ToLowerInvariant();
int seasonIndex = Math.Max(0, Array.IndexOf(new[] { "spring", "summer", "fall", "winter" }, season));
int today = ((year - 1) * 4 + seasonIndex) * 28 + dayOfMonth - 1;
string farmer = Option("farmer", "Rowan");

var samples = new List<string>();
string sampleFile = Option("samples", "");
if (sampleFile.Length > 0 && File.Exists(sampleFile))
{
    samples = File.ReadAllLines(sampleFile)
        .Select(line => CanonLines.Clean(line))
        .Where(line => line != null)
        .Select(line => line!)
        .Take(6)
        .ToList();
}

// a little history, so the memory section has something in it
var memory = new VillagerMemory
{
    Name = card.Name,
    Summary = hearts >= 2 ? $"{farmer} took over the old farm this year. Friendly enough, and keeps turning up." : ""
};
if (hearts >= 2)
{
    memory.Events.Add(new MemoryEvent { Day = today - 1, Season = season, DayOfMonth = dayOfMonth - 1, Kind = MemoryKind.Gift, Importance = 4, Text = $"{farmer} brought me a gift: Blackberry Cobbler. I loved it.", Tags = { "Blackberry Cobbler", "gift" } });
    memory.Events.Add(new MemoryEvent { Day = today - 6, Season = season, DayOfMonth = dayOfMonth - 6, Kind = MemoryKind.Talk, Importance = 1, Text = $"{farmer} stopped to talk with me (Pelican Town, in the morning)." });
}

// --said "subject | the line" adds something the villager said three days ago, so the lists of
// what has been said and --followup have something to work with
string saidEarlier = Option("said", "");
if (saidEarlier.Contains('|'))
{
    string[] parts = saidEarlier.Split('|', 2);
    memory.RecentLines.Add(new SaidLine { Day = today - 3, Topic = Topics.Clean(parts[0]), Text = parts[1].Trim() });
}

var context = new DialogueContext
{
    Card = card,
    Facts = new VillagerFacts { DisplayName = card.Name },
    State = new VillagerState
    {
        Name = card.Name,
        Hearts = hearts,
        Relationship = Option("status", RelationshipStatus.Friendly),
        LinesSaidToday = Flag("again") ? 1 : 0,
        TalkedToday = Flag("again"),
        IsBirthdayToday = Flag("birthday")
    },
    World = new WorldSnapshot
    {
        Day = today,
        Season = season,
        DayOfMonth = dayOfMonth,
        Year = year,
        Weekday = new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" }[dayOfMonth % 7],
        TimeOfDay = Number("time", 1030),
        Weather = Option("weather", "clear and sunny"),
        Location = Option("location", "Pelican Town"),
        Outdoors = !Flag("indoors"),
        FarmerName = farmer,
        FarmName = Option("farm", "Tumbledown"),
        FarmerGender = ""
    },
    Memory = memory,
    SampleLines = samples
};
string cueText = Option("cue", "");
if (cueText.Length > 0)
    context.Cue = new StoryCue { Villager = card.Name, Text = cueText, CurrentId = "c1", Stage = 0 };

if (Flag("followup"))
{
    context.FollowUp = FollowUps.Pick(memory, today, chance: 1, seed: today);
    if (context.FollowUp == null)
        Console.Error.WriteLine("--followup needs something said earlier. Add one with --said \"subject | the line\".");
}

string giftName = Option("gift", "");
var gift = new GiftInfo { ItemId = "(O)" + giftName, Name = giftName, Taste = Option("taste", GiftTaste.Like).ToLowerInvariant() };
LlmRequest Build() => giftName.Length > 0 ? PromptBuilder.BuildGiftReaction(context, gift) : PromptBuilder.BuildDialogue(context);

LlmRequest request = Build();
string[] blockNames =
{
    "THE WRITER'S BRIEF (the same for every villager)",
    "THE VILLAGER'S CARD (the same for the whole save)",
    "THE VILLAGER'S OWN LINES (picked afresh each day)"
};
for (int i = 0; i < request.System.Count; i++)
{
    string cached = request.System[i].Cache switch
    {
        CacheLife.OneHour => "cached for an hour",
        CacheLife.FiveMinutes => "cached for five minutes",
        _ => "not cached"
    };
    Console.WriteLine($"===== SYSTEM, BLOCK {i + 1}: {(i < blockNames.Length ? blockNames[i] : "MORE")}; {cached} =====");
    Console.WriteLine(request.System[i].Text);
}
Console.WriteLine("===== USER: THE SCENE (never cached) =====");
Console.WriteLine(request.User);

int count = Flag("send") ? Math.Max(1, Number("send", 1)) : 0;
if (count == 0)
    return 0;

using var client = new ClaudeClient(new ClaudeOptions { Model = Option("model", "claude-opus-5-5"), GiftModel = Option("gift-model", "claude-haiku-5-5"), TimeoutSeconds = 60 });
if (!client.IsConfigured)
{
    Console.Error.WriteLine("\nSet the ANTHROPIC_API_KEY environment variable to use --send.");
    return 1;
}

var filter = new OutputFilter();
var usage = new UsageTracker();
bool partner = context.State.Relationship is RelationshipStatus.Dating or RelationshipStatus.Engaged or RelationshipStatus.Married;
var said = new List<string>();

Console.WriteLine($"\n===== {count} LINE(S) FROM {client.ModelFor(request)} =====");
for (int i = 0; i < count; i++)
{
    LlmResponse response = await client.CompleteAsync(request, CancellationToken.None);
    usage.Record(response, client.ModelFor(request));
    if (response.Usage.TotalInputTokens > 0)
        Console.WriteLine($"  [{response.Usage.Describe()}]");
    if (!response.IsOk)
    {
        Console.WriteLine($"[{response.Outcome}] {response.Error}");
        if (response.Outcome is LlmOutcome.AuthError or LlmOutcome.BadRequest)
            break;
        continue;
    }

    FilterResult result = filter.Check(response.Text, new FilterContext
    {
        RecentLines = said.ToList(),
        RecentTopics = giftName.Length > 0 ? new List<string>() : memory.RecentLines.Where(line => line.Topic.Length > 0 && today - line.Day <= Topics.RestDays).Select(line => line.Topic).ToList(),
        FollowUpTopic = context.FollowUp?.Topic ?? context.Cue?.EarlierTopic ?? "",
        GuardedTerms = OutputFilter.GuardedTermsFor(card, hearts, partner),
        IsPartner = partner,
        SpeakerName = card.Name,
        AllowedNames = { farmer, context.World.FarmName }
    });

    if (result.Accepted && result.Line != null)
    {
        said.Add(result.Line.PlainText);
        Console.WriteLine($"[{result.Line.Mood}{(result.Line.Topic.Length > 0 ? ", about " + result.Line.Topic : "")}] {string.Join("  //  ", result.Line.Boxes)}");
        Console.WriteLine($"    in the game: {DialogueFormatter.ToGameString(result.Line)}");

        // the next request sees this line as already said, as it would in the game
        memory.RecentLines.Add(new SaidLine { Day = today, Text = result.Line.PlainText, Topic = result.Line.Topic });
        request = Build();
    }
    else
    {
        Console.WriteLine($"[set aside: {result.Reason}] {response.Text.Replace("\n", " / ")}");
    }
}

Console.WriteLine();
Console.WriteLine(usage.Describe());
return 0;

// Show the request the story director makes at the start of a season, and with --send what
// comes back once the mod's rules have been applied to it.
async Task<int> PreviewPlan()
{
    string planSeason = Option("season", "summer").ToLowerInvariant();
    int planYear = Number("year", 1);
    int planDay = Math.Clamp(Number("day", 1), 1, 28);
    int planHearts = Number("hearts", 2);
    int planSeasonIndex = Math.Max(0, Array.IndexOf(new[] { "spring", "summer", "fall", "winter" }, planSeason));
    int planToday = ((planYear - 1) * 4 + planSeasonIndex) * 28 + planDay - 1;
    string planFarmer = Option("farmer", "Rowan");

    var limits = new StoryLimits
    {
        MaxCurrents = Math.Clamp(Number("currents", 2), 0, 5),
        MaxBeats = Math.Clamp(Number("beats", 2), 0, 8),
        Drama = StoryDrama.Parse(Option("drama", StoryDrama.Default))
    };

    ReservedArcs reserved = ReservedArcs.LoadFile(Path.Combine(cardFolder, "..", "story", "reserved.json"), Console.Error.WriteLine);

    // the villagers a farmer can't simply walk up to are left out, as they are in a first season
    string[] hardToReach = { "Sandy", "Leo", "Dwarf", "Krobus" };
    List<CharacterCard> cast = cards.Names
        .OrderBy(name => name, StringComparer.Ordinal)
        .Select(name => cards.TryGet(name, out CharacterCard found) ? found : null)
        .Where(found => found != null && found.FromYear <= planYear && !hardToReach.Contains(found.Name))
        .Select(found => found!)
        .ToList();

    // the festivals of an unmodded game, which the mod reads from the game itself
    var festivals = new Dictionary<string, (int Day, string What)[]>
    {
        ["spring"] = new[] { (13, "the Egg Festival"), (15, "the Desert Festival (through day 17)"), (24, "the Flower Dance") },
        ["summer"] = new[] { (11, "the Luau"), (20, "the Trout Derby (through day 21)"), (28, "the Dance of the Moonlight Jellies") },
        ["fall"] = new[] { (16, "the Stardew Valley Fair"), (27, "Spirit's Eve") },
        ["winter"] = new[] { (8, "the Festival of Ice"), (12, "SquidFest (through day 13)"), (15, "the Night Market (through day 17)"), (25, "the Feast of the Winter Star") }
    };

    var planContext = new PlanContext
    {
        Season = planSeason,
        Year = planYear,
        DayOfMonth = planDay,
        Calendar = festivals.GetValueOrDefault(planSeason, Array.Empty<(int Day, string What)>())
            .Where(entry => entry.Day >= planDay)
            .Select(entry => new CalendarDay { Day = entry.Day, What = entry.What })
            .ToList(),
        FarmerName = planFarmer,
        FarmName = Option("farm", "Tumbledown"),
        HandsOff = reserved.ForEveryone.ToList(),
        Cast = cast.Select(member => StoryCast.Member(member, new VillagerState { Name = member.Name, Hearts = planHearts }, null, planToday, 0, reserved)).ToList(),
        Limits = limits
    };
    if (planYear >= 2)
        planContext.TownFacts.Add("Kent, Jodi's husband, is home from the war.");

    LlmRequest planRequest = StoryPrompts.BuildPlan(planContext);
    Console.WriteLine("===== SYSTEM: THE STORY EDITOR'S BRIEF =====");
    Console.WriteLine(planRequest.System[0].Text);
    Console.WriteLine("===== USER: THE SEASON AND THE CAST =====");
    Console.WriteLine(planRequest.User);
    Console.WriteLine();
    Console.WriteLine($"About {(planRequest.System[0].Text.Length + planRequest.User.Length) / 4:N0} tokens of input, going by four characters to a token, for a cast of {cast.Count}.");

    if (!Flag("send"))
        return 0;

    using var director = new ClaudeClient(new ClaudeOptions { DirectorModel = Option("director-model", "claude-opus-5-5") });
    if (!director.IsConfigured)
    {
        Console.Error.WriteLine("\nSet the ANTHROPIC_API_KEY environment variable to use --send.");
        return 1;
    }

    Console.WriteLine($"\n===== THE PLAN FROM {director.ModelFor(planRequest)} =====");
    LlmResponse reply = await director.CompleteAsync(planRequest, CancellationToken.None);
    var spent = new UsageTracker();
    spent.Record(reply, director.ModelFor(planRequest));
    if (!reply.IsOk)
    {
        Console.WriteLine($"[{reply.Outcome}] {reply.Error}");
        return 1;
    }

    PlanRules rules = StoryCast.Rules(cast.Select(member => new KeyValuePair<CharacterCard, string>(member, member.Name)), limits, new OutputFilter(), reserved, planFarmer);
    SeasonPlan? plan = PlanParser.ParsePlan(reply.Text, rules, planToday, planSeason, planYear, out List<string> notes);
    if (plan == null)
    {
        Console.WriteLine("The reply couldn't be read as a plan:\n" + reply.Text);
        return 1;
    }

    var board = new StoryBoard { Limits = limits };
    board.Adopt(plan);
    Console.WriteLine(board.Describe(planToday));
    if (notes.Count > 0)
    {
        Console.WriteLine("\nLeft out by the mod's rules:");
        foreach (string note in notes)
            Console.WriteLine("- " + note);
    }

    Console.WriteLine();
    Console.WriteLine(spent.Describe());
    return 0;
}

static string FindCardFolder()
{
    DirectoryInfo? folder = new(AppContext.BaseDirectory);
    while (folder != null && !File.Exists(Path.Combine(folder.FullName, "TownTalk.sln")))
        folder = folder.Parent;
    return folder != null
        ? Path.Combine(folder.FullName, "src", "TownTalk", "assets", "cards")
        : Path.Combine(Directory.GetCurrentDirectory(), "src", "TownTalk", "assets", "cards");
}
