# BetterBanter

BetterBanter is a Stardew Valley mod that gives the villagers something new to say. Each villager keeps a memory of what has happened between them and the farmer, knows what kind of day it is in the valley, and speaks in their own voice. The lines are written by Claude through the Claude API and are shaped to sit beside the game's own writing, so a line from Shane on a wet Tuesday evening in the saloon reads like Shane and not like a chatbot.

The mod never takes anything away from the game. When a new line is ready it stands in for the villager's ordinary line of the day; when it isn't, or when the API is slow, unreachable or declines, the villager says exactly what the game would have had them say. Questions, quest dialogue, festival lines and every heart event stay as ConcernedApe wrote them. Friendship works as it always has, too: the game itself awards the points for the first chat of the day and for each gift, and the mod changes only the words on screen.

## How it works

When the farmer comes within about twenty tiles of a villager, the mod prepares a line for them in the background. By the time the farmer walks over and talks, the line is already waiting in the villager's dialogue, and the game shows it the way it shows any other line, portrait and all. Talking to the same villager again gives a second, different line. Because the game's own code displays the dialogue, friendship points, gifts and quests behave as they always have. No Harmony patches are involved.

Each request to Claude is built from three parts. The first is a writer's brief that describes how Stardew dialogue works and which habits give a generated line away; it is identical for every villager and every request, so the API caches it. The second is the villager's character sheet: a personality card from this repository, plus their birthday and favourite gifts and a handful of their real lines, all read from your own copy of the game. The third is the moment itself: the date and hour, the weather and tomorrow's forecast, where the villager is standing and who else is there, how close they are to the farmer, what has changed around town, and what the villager remembers.

The request is laid out so the API's prompt cache does the reading it can. The brief comes first and carries the request's one cache mark, so it is stored once and read by every request after it, whoever is speaking. It is kept for an hour, and every read starts the hour over. Reading it from the cache costs a twentieth of the normal input price on the default model. The character sheet and the scene are sent at the normal price each time; nothing is written to the cache that only one villager could read back, so every cache write is one that every later request benefits from.

A model handed that much tends to use all of it, and a villager who remarks on the rain, your parsnip and tomorrow's festival in one breath sounds like a machine. So the brief tells the writer that nearly everything in the request is background, there to keep a line from contradicting the world, and that most lines should mention none of it and come from the villager's own life instead. A line may carry one detail from the scene or one from memory, never both. The few things that are out of the ordinary on a given day, such as the villager's birthday, a festival today or tomorrow, or a gift earlier in the day, are listed apart under their own heading so the writer can tell them from the background.

Villagers also keep track of what they have told you. Each line comes back from Claude with a few words naming its subject, which the player never sees. The last thirty lines are kept with their subjects. The writer is shown the most recent lines and the subjects raised over the past four weeks and asked to choose something else, and a draft that returns to a subject from the last seven days is set aside and retried. About one line in four, when there is something to come back to, the mod instead picks something the villager said in the past two weeks and asks them to pick that thread up: how it turned out, or that it is still on their mind. Each thread is picked up once, and the rate is the `FollowUpChance` setting.

A season also gets a little shape. On its first morning the mod sends Claude one request that describes the season, the state of the town and a short form of every villager's card, and asks for a small plan. The plan holds up to two currents, which are things going on in someone's life, such as a dish being worked out for the saloon's menu or nets being mended before winter, each involving one to three villagers. It can also hold up to two beats, which are small moments tied to a few particular days. The plan may be smaller than that, or empty, and a quiet season is an acceptable answer. Nearly all of it stays at the scale of an ordinary week. One current a season may carry more weight, such as a real worry, a setback or a falling-out between two villagers, and the director is asked to plan that one so it is settled before the season ends and leaves the town as the game has it. Setting `StoryDrama` to `gentle` rules even that out. Nothing in the plan adds a line. When a villager with a part in the plan is about to have an ordinary line written, the writer is sometimes shown a sentence or two about what has been on that villager's mind, listed with the day's other things worth a mention, and is free to leave it out. A villager brings their part up once and then lets it rest until it moves on to its next stage a week or two later. At most three villagers carry anything from the plan on a given day, and a current is heard from one villager a day. A birthday or a festival takes precedence. What the farmer catches is a remark from one person and, a week later, a remark from another that fits with it.

The plan is held inside the game's own story. The request lists what is hands off for every villager: the things their card says they keep private, and the storylines the game tells through its own heart events, which are written down in `assets/story/reserved.json`. Every cue that comes back is checked again in code before it can reach the writer. It is left out if it touches one of those storylines, names something a villager keeps private, involves the farmer, reaches for anything that would change the town or somebody's life, mentions the real world, or scripts words to say. The director changes nothing in the game. It sends no letters, starts no quests and sets no flags, and everything it knows is in one file beside the villagers' memories. On nights when something bears on the plan, such as a cutscene with someone in it, a beat whose days passed unheard, or a few lines that brought a current up, a second and smaller request asks whether the plan should change. It can move or drop a beat, move a villager's part along, or end a current early. Most nights nothing bears on the plan and no request is made.

Memory is an event log with a summary on top. During the day the mod notes what a villager would remember: the first meeting, gifts and how they landed, conversations, friendship deepening or souring, dating, engagement, marriage and divorce, favours done through the notice board, and the cutscenes the farmer shares with them (including what the villager said). When the day ends, Claude rewrites each affected villager's overall impression of the farmer in a few sentences, so that a villager's sense of the farmer survives for years without the prompt growing. For each line, the mod picks the handful of memories that matter most right now, weighing how important they were, how recent they are, whether today's scene brings them to mind, and whether it is the anniversary of something. Town-wide changes such as the bus being repaired or the Community Center reopening are remembered once and known to everyone.

Villagers also react in new words when you hand them a gift. While you stand near a villager holding something they could be given, the mod prepares what they would say on receiving it and puts it where the game looks for a line written for that item. The game then shows it itself at the moment of the gift, with the friendship change exactly as it always is. Three things keep this cheap. A reaction is only prepared when the game would accept the gift, so a villager who has had today's gift or the week's two costs nothing. Each reaction is kept in the villager's memory file and said again whenever you bring them the same thing during the rest of that season. And reactions are written by Claude Haiku 5.5, a small model, while everyday lines stay on the main one. Where the game or another mod already has a line for a particular item or kind of item, including the lines the game has kept by taste since 1.6.9, that line is left alone, and if a reaction isn't ready in time you get the game's stock one.

Every reply passes through a filter before it can reach the game. The filter strips anything the game's dialogue parser would treat as a command, removes stage directions and speaker labels, and throws the line out if it runs long, mentions the real world, breaks the fourth wall, uses language too strong for the game, repeats something the villager said recently, or touches a secret the villager is still keeping. A rejected draft is retried once with the reason attached, and after that the game's line stands. Each personality card lists the things a villager only shares at a given heart level; until then the writer is told only the topic to steer around, never the secret itself.

## Installing

You need Stardew Valley 1.6.14 or later (1.6.15 is the current release), SMAPI 4.1.10 or later, the .NET 6 SDK or newer to build, and a Claude API key from the Claude Console.

Build the mod from the repository root with `dotnet build src/BetterBanter`. The first build downloads its packages from nuget.org, which the repository's `nuget.config` names, so it needs an internet connection. The build finds your game, compiles against it, and copies the finished mod into the game's `Mods/BetterBanter` folder; it also leaves a release zip in `src/BetterBanter/bin`. If the build can't find the game, create a file named `stardewvalley.targets` in your home folder with this content, using the folder that holds the Stardew Valley executable:

```xml
<Project>
  <PropertyGroup>
    <GamePath>C:\Path\To\Stardew Valley</GamePath>
  </PropertyGroup>
</Project>
```

Run the game once through SMAPI so it creates `Mods/BetterBanter/config.json`, then close it, put your API key in the `ApiKey` field, and start the game again. Alternatively, leave `ApiKey` empty and set the `ANTHROPIC_API_KEY` environment variable. The key is read from your machine and sent only to the Claude API. `config.json` and the `memories` folder are both listed in `.gitignore` so neither can be committed by accident.

To confirm everything is connected, load a save and type `betterbanter_test Abigail` in the SMAPI console. It asks Claude for one line and prints the reply and the filter's verdict without showing anything in the game.

### Coming from TownTalk

This mod was called TownTalk until it was renamed, and the rename changes three things for anyone who has already built it. The build now copies the mod into `Mods/BetterBanter`, SMAPI knows it as `Khabera.BetterBanter`, and the console commands start with `betterbanter_` where they used to start with `towntalk_`.

Your settings and the villagers' memories are kept in the mod's own folder, so they would otherwise stay behind in `Mods/TownTalk`. The first time BetterBanter starts it looks for that folder beside its own and copies `config.json`, your API key included, and the `memories` folder across. It copies only what it doesn't already have, and it never changes or removes anything in the old folder.

The old folder still holds the old copy of the mod, and two copies would each ask Claude for the same villagers' lines. While both are installed BetterBanter stands by and says so in the SMAPI console, and at each start it brings its copy of the memories up to date with whatever the old mod has written since. Close the game, delete `Mods/TownTalk`, and start again, and BetterBanter picks up where TownTalk left off. If you kept the old mod somewhere other than `Mods/TownTalk`, move `config.json` and `memories` into `Mods/BetterBanter` yourself before deleting it.

## Settings and commands

Settings live in `config.json` and take effect the next time the game starts.

| Setting | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | Turns the mod off without uninstalling it. |
| `ApiKey` | empty | Your Claude API key. Empty means use `ANTHROPIC_API_KEY`. |
| `Model` | `claude-opus-5-5` | The model that writes dialogue. |
| `SummaryModel` | `claude-opus-5-5` | The model that writes nightly impressions. |
| `Effort` | `low` | How much the model deliberates before writing. Low is quickest and suits a single short line. |
| `UseRefusalFallback` | `true` | Lets the API pass a request to another Claude model when a safety check declines it, instead of failing. |
| `LongPromptCache` | `true` | Keeps the writer's brief, the part of the prompt every villager shares, in the API's cache for an hour instead of five minutes. Writing to the hour-long cache costs twice the normal input price instead of 1.25 times, which pays for itself whenever more than five minutes pass between two lines. |
| `RequestTimeoutSeconds` | `25` | How long to wait for a reply before keeping the game's line. |
| `MaxLinesPerVillagerPerDay` | `2` | New lines one villager can say in a day. Setting it to 1 roughly halves the cost. |
| `MaxNearbyVillagers` | `4` | How many of the nearest villagers have a line prepared at once. |
| `NearbyTiles` | `20` | How close a villager must be before a line is prepared. |
| `MaxRequestsPerDay` | `60` | A ceiling on dialogue requests per in-game day. Once reached, villagers use the game's lines until morning. |
| `FollowUpChance` | `0.25` | How often a villager comes back to something they told you on an earlier day, when there is something to come back to. 0 is never, 1 is every time. |
| `GiftReactions` | `true` | Has villagers react in new words when handed a gift. |
| `GiftModel` | `claude-haiku-5-5` | The model that writes gift reactions. Empty means use `Model`. |
| `MaxGiftReactionsPerDay` | `30` | A ceiling on new gift reactions per in-game day, counted apart from `MaxRequestsPerDay`. Reactions already written this season don't count. |
| `MaxCharactersPerBox` | `220` | The longest a single dialogue box may run. |
| `KeepGameLines` | `false` | When true, a villager says the game's line first and the new line when spoken to again. |
| `NightlySummaries` | `true` | Rewrites each villager's impression of the farmer at day's end. |
| `StoryDirector` | `true` | Plans one or two things going on in town each season and lets the villagers involved have them on their minds. It adds no lines of its own. |
| `DirectorModel` | `claude-opus-5-5` | The model that plans the season and looks the plan over at night. Empty means use `Model`. |
| `MaxCurrentsPerSeason` | `2` | The most currents in a season's plan. The director may plan fewer, or none. |
| `MaxBeatsPerSeason` | `2` | The most beats in a season's plan. |
| `MaxCueCarriersPerDay` | `3` | The most villagers whose lines may carry something from the plan on one day. |
| `StoryDrama` | `stakes` | How much weight the plan may carry. `stakes` lets one current a season hold a real worry, a setback or a falling-out that is settled before the season ends. `gentle` keeps everything at the scale of an ordinary week. |
| `NightlyStoryCheck` | `true` | Asks whether the plan should change on nights when something bears on it. |
| `TalkForVillagersWithoutCards` | `false` | Also writes for villagers with no card, such as ones added by other mods, using only their existing dialogue for voice. |
| `LogPrompts` | `false` | Writes every prompt and reply to the SMAPI log. |

Six commands are available in the SMAPI console. `betterbanter_status` shows whether the mod is running, how many requests it has used today, and the session's token use and cost. `betterbanter_prompt <villager>` prints the full prompt that would be sent for a villager right now, without sending it. `betterbanter_test <villager>` sends one request and prints the result without showing it in the game. `betterbanter_gift <villager>` asks how a villager would react to the item you are holding and prints the reply, without giving the item or keeping the reaction; add `prompt` to print the prompt instead of sending it. `betterbanter_forget <villager>` wipes what a villager remembers about the farmer, including the gift reactions written for them. `betterbanter_story` prints this season's plan, which gives away what villagers may bring up; add `prompt` to print the request a plan is made from without sending it, or `replan` to throw the plan away and ask for a new one.

## What it costs

With the default model, one line costs somewhere around three quarters of a cent to one cent: about a thousand uncached input tokens for the character sheet and the scene, the cached brief at a twentieth of the normal input price, and a few hundred output tokens, which are most of the bill. Writing the brief to the cache costs more than reading it: the first request of a session, or the first after an hour away, pays about two cents to put it there. These figures are estimates from list prices and rough token counts, not measurements. A day in which the mod prepares twenty-five lines comes to roughly a quarter of a dollar, and the default ceiling of sixty requests bounds a single in-game day at about sixty cents, with up to twelve nightly impressions on top. Lines are prepared for villagers you walk near whether or not you stop to talk, which is what makes them instant when you do; `MaxNearbyVillagers`, `MaxLinesPerVillagerPerDay` and `MaxRequestsPerDay` are the levers if you want to spend less, and switching `Model` to `claude-sonnet-5-5` halves the price per line.

A gift reaction costs far less, somewhere around a thirtieth of a cent at Haiku 5.5's list prices, and it is paid once per villager and item each season. The default ceiling of thirty new reactions a day keeps that part of the bill to about a cent a day at most. This is an estimate too.

The season's plan is one request of roughly ten to thirteen thousand input tokens and a few thousand output tokens, thinking included, which comes to somewhere between ten and twenty cents a season at Opus 5.5's list prices. The nightly check is about a fifth of that size and only runs on nights when something bears on the plan, which should be one or two nights a week, so it adds a few cents a week. A cue adds about eighty tokens to at most three lines a day. These are estimates from the size of the prompts, and no plan has been requested from the live API yet.

`betterbanter_status` in the SMAPI console reports the real numbers for your session: requests made, tokens used, the share of input read from the prompt cache, how much was written to it, and the cost at list prices. `betterbanter_test` prints the same split for its one reply, so running it twice shows the cache at work: the second reply should read the whole brief, which is most of its input, from the cache.

## Memory files

Memories are kept as plain JSON in `Mods/BetterBanter/memories/<save name>/`, one file per villager and one for the town. They are meant to be read, and can be edited or deleted while the game is closed. The lines a villager has said are kept there with their subjects and with whether the thread has been picked up since. A villager's file also holds the gift reactions written for them this season, each with the item, the season and the words, so you can read or reword those too.

The game only saves overnight, so the mod only writes memories when the game saves. If you quit without sleeping, the day is lost from both the save and the villagers' memories, and they stay in step. Loading an older copy of a save winds memory back to match it: anything dated on or after the day the save opens on is dropped.

The season's plan is kept the same way, in `story/season.json` inside that folder. It holds the currents and beats, each cue and the days it applies to, a record of the lines that carried a cue, and the titles of the last few seasons' currents so the next plan doesn't repeat them. Reading it gives away what villagers may bring up. Deleting it while the game is closed has a new plan requested the next morning, as long as the season is no more than three weeks old. The file is written when the game saves, and once more when a new plan arrives, so a plan isn't paid for twice if you quit before sleeping. Loading an older copy of a save keeps the plan and winds back the record of what the farmer has heard.

Each request sends the farmer's name, the farm's name, the names of the farmer's spouse, children and pet, and the villager's memories of in-game events to the Claude API under your own key. The request for a season's plan sends the farmer's and the farm's names, the name of the farmer's spouse, how close each villager is to the farmer and how often they have talked. The nightly check sends the lines in question and what the villagers involved remember of that day's scenes. Nothing else leaves your computer, and nothing is sent anywhere but the Claude API.

## Changing how villagers sound

The personality cards are in `src/BetterBanter/assets/cards` (and in `Mods/BetterBanter/assets/cards` once installed). Each card describes who the villager is, their temperament, how they talk, what their days look like, the people around them, how they behave at each stage of closeness, what they would never do, and what they keep private until a given heart level. The cards are written from the game's canon in this project's own words; none of the game's text is shipped here, and the sample lines that carry each villager's voice are read from your installed game at run time, so they match your language and any dialogue mods you use. A card for a villager added by another mod is just one more entry in a JSON file in that folder.

The writer's brief is in `src/BetterBanter.Core/Prompting/Brief.cs`. It is the part of the prompt that most determines whether a line sounds like the game or like a machine, and it must stay free of anything that changes between requests so the API can keep caching it.

The story editor's brief, which is what the season's plan is written from, is in `src/BetterBanter.Core/Story/StoryPrompts.cs`. The list of storylines it must leave alone is `assets/story/reserved.json`: for each villager, the subjects that are the game's to tell, and a few giveaway words that no cue may use for anyone. An entry for a villager added by another mod is one more object in that file.

The filter's word lists have built-in defaults. To replace them, create `assets/lore.json` beside the cards with any of three arrays: `realWorldTerms`, `outOfWorldPhrases` and `strongLanguage`.

To try changes without starting the game, `dotnet run --project tools/PromptPreview -- Shane --hearts 6 --weather raining --location "The Stardrop Saloon" --time 1900` prints the complete prompt for a made-up scene, and adding `--send 5` asks Claude for five lines and shows each one alongside the filter's verdict. Adding `--gift Amethyst --taste love` shows the prompt for a gift reaction instead, and `--said "the blue chicken | Marnie hatched a blue chicken last week." --followup` shows a villager being asked to pick up an earlier thread. `--cue "Has been mending the old nets in the evenings."` shows a prompt with something from a season's plan on the villager's mind. `dotnet run --project tools/PromptPreview -- --plan --season fall` prints the request a season's plan is made from, and with `--send` it asks for the plan and shows what was kept and what the rules left out.

## What has been checked and what hasn't

The core library, which holds memory, retrieval, the prompt, the filter, the season's plan and its rules, and the API client, has no dependency on the game. It compiles cleanly and is covered by 369 unit tests, which run with `dotnet test tests/BetterBanter.Core.Tests` and don't need the game installed.

The mod layer, which reads the game's state and places lines into dialogue, was written without access to a copy of the game. It has been type-checked against the decompiled source of Stardew Valley 1.6.15, the current release, and the source of SMAPI 4.5.2 with no errors, and its behaviour follows a close reading of the game's dialogue code, but it has not yet been compiled by the real mod build or run in the game. No request has been sent to the live API from this code either, so the first `betterbanter_test` is the first real one. Expect the first play session to turn up things to adjust.

The story director is the newest part and the least proven. Its rules for who carries a cue and when, the checks on what a plan may contain, the prompts and the shape of its requests are covered by the unit tests, and the code that connects it to the game type-checks. No plan has been requested from the live API, though, so three things are unknown until a season is played: whether the API accepts the request for a plan as it is built, how good the plans are that Opus writes from this brief, and how often villagers bring a cue up when they are shown one. The condition that a weightier current is settled before the season ends is something the request asks of the director. The code checks each cue for what it may not contain, but it cannot check that a falling-out was mended, so that is worth watching in the first seasons too. `betterbanter_story` shows what was planned, and the SMAPI log notes at trace level what the rules left out of a plan, each line that carried a cue, and each change the nightly check made.

The mod runs for the player hosting the farm; farmhands in multiplayer get the game's own lines. Typing your own replies to villagers is not part of this version. Settings are read at startup, and there is no in-game settings menu yet.

The repository has four parts. `src/BetterBanter.Core` is the game-independent library. `src/BetterBanter` is the SMAPI mod; it compiles the core's source files into its own DLL so the mod ships as one assembly, and it calls the Claude API over plain HTTPS so there are no bundled libraries to clash with the game's. `tests/BetterBanter.Core.Tests` holds the unit tests and `tools/PromptPreview` the prompt preview tool.
