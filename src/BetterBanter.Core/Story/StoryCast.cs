using BetterBanter.Core.Characters;
using BetterBanter.Core.Guardrails;
using BetterBanter.Core.Memory;
using BetterBanter.Core.World;

namespace BetterBanter.Core.Story;

/// <summary>
/// Turns the villagers' cards into what the story director is shown and what its answers are
/// held to. Kept apart from the game so the same code serves the mod, the preview tool and the
/// tests.
/// </summary>
public static class StoryCast
{
    /// <summary>How far back to count the days the farmer talked with a villager.</summary>
    public const int TalkWindowDays = 28;

    /// <summary>One villager as the director sees them.</summary>
    /// <param name="card">The villager's card.</param>
    /// <param name="state">Where they stand with the farmer.</param>
    /// <param name="memory">What they remember of the farmer, if anything.</param>
    /// <param name="today">Today, as days since the save began.</param>
    /// <param name="birthdayThisSeason">The day of this season their birthday falls on, or 0.</param>
    /// <param name="reserved">The storylines the game tells itself.</param>
    public static CastMember Member(CharacterCard card, VillagerState state, VillagerMemory? memory, int today, int birthdayThisSeason, ReservedArcs reserved)
    {
        return new CastMember
        {
            Card = card,
            Standing = StoryPrompts.DescribeStanding(state),
            TalkDays = TalkDays(memory, today),
            BirthdayThisSeason = birthdayThisSeason,
            HandsOff = HandsOff(card, reserved)
        };
    }

    /// <summary>
    /// What the director must leave alone for a villager: everything they keep to themselves,
    /// however close the farmer has become, and everything the game tells in its own scenes.
    /// </summary>
    public static List<string> HandsOff(CharacterCard card, ReservedArcs reserved)
    {
        var topics = new List<string>();
        void Add(string? topic)
        {
            if (!string.IsNullOrWhiteSpace(topic) && !topics.Contains(topic.Trim(), StringComparer.OrdinalIgnoreCase))
                topics.Add(topic.Trim());
        }

        foreach (Secret secret in card.Secrets)
            Add(secret.Topic);
        foreach (string topic in reserved.TopicsFor(card.Name))
            Add(topic);
        return topics;
    }

    /// <summary>On how many of the last few weeks' days the farmer and a villager talked.</summary>
    public static int TalkDays(VillagerMemory? memory, int today)
    {
        if (memory == null)
            return 0;

        var days = new HashSet<int>();
        foreach (MemoryEvent memoryEvent in memory.Events)
        {
            if (memoryEvent.Kind is MemoryKind.Talk or MemoryKind.Gift && memoryEvent.Day <= today && today - memoryEvent.Day < TalkWindowDays)
                days.Add(memoryEvent.Day);
        }
        foreach (SaidLine line in memory.RecentLines)
        {
            if (line.Day <= today && today - line.Day < TalkWindowDays)
                days.Add(line.Day);
        }
        return days.Count;
    }

    /// <summary>The rules a plan for this cast has to pass.</summary>
    /// <param name="cast">The villagers a cue can be written for, with the name the game shows for each.</param>
    /// <param name="limits">The limits in force.</param>
    /// <param name="filter">The filter whose word lists keep the real world out, or null.</param>
    /// <param name="reserved">The storylines the game tells itself.</param>
    /// <param name="farmerName">The name the player chose for the farmer.</param>
    public static PlanRules Rules(IEnumerable<KeyValuePair<CharacterCard, string>> cast, StoryLimits limits, OutputFilter? filter, ReservedArcs reserved, string? farmerName)
    {
        var rules = new PlanRules { Limits = limits, Filter = filter };
        foreach (KeyValuePair<CharacterCard, string> member in cast)
        {
            // every guard word counts here, whatever the farmer has learned: a current is heard
            // by the whole town in the end, not by one confidant
            rules.AddVillager(member.Key.Name, member.Value, member.Key.Secrets.SelectMany(secret => secret.Guard));
        }

        rules.ReservedTerms.AddRange(reserved.AllGuardTerms.Distinct(StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(farmerName))
            rules.FarmerNames.Add(farmerName.Trim());
        return rules;
    }
}
