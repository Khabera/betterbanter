using TownTalk.Core.Characters;
using TownTalk.Core.Guardrails;
using TownTalk.Core.Llm;
using TownTalk.Core.Memory;
using TownTalk.Core.Prompting;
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
// --send N asks Claude for N lines and needs the ANTHROPIC_API_KEY environment variable. The
// game's own sample lines aren't available outside the game; pass --samples <file> with one
// line of the villager's dialogue per row to include some.

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("Usage: PromptPreview <villager> [--hearts N] [--season S] [--day N] [--year N] [--time HHMM] [--weather TEXT]");
    Console.WriteLine("                     [--location TEXT] [--farmer NAME] [--farm NAME] [--status friendly|dating|engaged|married|divorced]");
    Console.WriteLine("                     [--again] [--followup] [--samples FILE] [--cards FOLDER] [--model ID] [--send N]");
    Console.WriteLine("                     [--said \"SUBJECT | LINE\"] [--gift ITEM] [--taste love|like|neutral|dislike|hate] [--birthday] [--gift-model ID]");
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
Console.WriteLine("===== SYSTEM, BLOCK 1: THE WRITER'S BRIEF (cached, the same for every villager) =====");
Console.WriteLine(request.System[0].Text);
Console.WriteLine("===== SYSTEM, BLOCK 2: THE CHARACTER SHEET =====");
Console.WriteLine(request.System[1].Text);
Console.WriteLine("===== USER: THE SCENE =====");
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
        FollowUpTopic = context.FollowUp?.Topic ?? "",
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

static string FindCardFolder()
{
    DirectoryInfo? folder = new(AppContext.BaseDirectory);
    while (folder != null && !File.Exists(Path.Combine(folder.FullName, "TownTalk.sln")))
        folder = folder.Parent;
    return folder != null
        ? Path.Combine(folder.FullName, "src", "TownTalk", "assets", "cards")
        : Path.Combine(Directory.GetCurrentDirectory(), "src", "TownTalk", "assets", "cards");
}
