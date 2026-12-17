using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1f-2: the "OFFICER'S SERVICE RECORD") The typed fields of the player's service record on the Career setup
    // screen, pure: his name as a record prints it (family name in capitals first), his rank with the US pay grade where the navy has one,
    // a seeded file number, the strengths' short tags, and "How others will see you": a line generated from his name, branch and trait by a
    // few simple templates, the variant drawn from his name (the same choices, the same line).
    internal static class CareerRecord
    {
        // "GENTRY, Gary" from "Gary Gentry"; "HAYASHIDA, Hiroshi" from "Hayashida Hiroshi" (a family-first navy's order); one word in capitals.
        public static string RecordName(string name, bool familyFirst)
        {
            string[] parts = (name ?? "").Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return PlayerCommander.Unnamed.ToUpperInvariant();
            if (parts.Length == 1)
                return parts[0].ToUpperInvariant();
            string family = familyFirst ? parts[0] : parts[parts.Length - 1];
            string given = familyFirst ? string.Join(" ", parts.Skip(1)) : string.Join(" ", parts.Take(parts.Length - 1));
            return $"{family.ToUpperInvariant()}, {given}";
        }

        // His family name: the last word, the first in a family-first navy.
        public static string FamilyName(string name, bool familyFirst)
        {
            string[] parts = (name ?? "").Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 0 ? PlayerCommander.Unnamed : familyFirst ? parts[0] : parts[parts.Length - 1];
        }

        // ((Rework M1g-1: character as two grouped folding lists) Each trait's group in the Character lists, the game's tree rows:
        // strengths under Command, Operations, Specialities and Standing; flaws under Temper, Staff work and Ambition. A trait a mod adds that
        // isn't listed goes under Other.
        public const string OtherGroup = "Other";
        public static readonly IReadOnlyList<string> StrengthGroups = new[] { "Command", "Operations", "Specialities", "Standing" };
        public static readonly IReadOnlyList<string> FlawGroups = new[] { "Temper", "Staff work", "Ambition" };

        private static readonly IReadOnlyDictionary<string, string> Groups = new Dictionary<string, string>
        {
            ["aggressive"] = "Command", ["cautious"] = "Command", ["cool_head"] = "Command", ["opportunist"] = "Command",
            ["night_fighter"] = "Operations", ["weather_wise"] = "Operations", ["methodical"] = "Operations",
            ["missile_adherent"] = "Specialities", ["aviation_enthusiast"] = "Specialities", ["logistician"] = "Specialities", ["convoy_man"] = "Specialities",
            ["career_officer"] = "Standing", ["naval_lineage"] = "Standing", ["media_personality"] = "Standing",
            ["reckless"] = "Temper", ["hesitant"] = "Temper", ["caustic"] = "Temper",
            ["poor_planner"] = "Staff work", ["rigid"] = "Staff work", ["old_guard"] = "Staff work",
            ["glory_seeker"] = "Ambition", ["political"] = "Ambition", ["craven"] = "Ambition",
        };

        public static string TraitGroup(string traitId) => traitId != null && Groups.TryGetValue(traitId, out string group) ? group : OtherGroup;

        // Officer setup only. Keep the shared AI officer descriptions independent of the player's voice.
        private static readonly Dictionary<string, (string Personal, string Effect)> TraitDescriptions = new Dictionary<string, (string, string)>
        {
            ["aggressive"] = ("When the action starts, you're always the first to the table.",
                "Treat Defend orders as Hold and Hold orders as Attack. They’ll start a fight with a smaller advantage than usual."),
            ["cautious"] = ("Before you risk a ship, you want to be sure the stakes justify it.",
                "Treat Attack orders as Hold and Hold orders as Defend. They head for port if any ship takes more than 15% damage."),
            ["cool_head"] = ("The worse the news, the steadier your voice.",
                "Pursue only contacts they’ve identified."),
            ["opportunist"] = ("You have a knack for spotting openings others overlook.",
                "May leave their assigned area to pursue a group within 150 nm if it’s no more than half as strong as their own."),
            ["methodical"] = ("You go over every detail until everyone knows their part.",
                "Pursue a contact only if they have a position report from the past hour."),
            ["night_fighter"] = ("You feel most at home on the bridge after dark.",
                "Give targets 50% more weight when deciding what to pursue at night."),
            ["weather_wise"] = ("You often spot a change in the weather before the forecast catches up.",
                "Stop planning strikes, searches and reconnaissance when the sea state at their base or carrier is 6 or higher."),
            ["aviation_enthusiast"] = ("You see aviation as the future of the fleet.",
                "Plan 50% larger air strikes against ships when commanding a base or carrier."),
            ["missile_adherent"] = ("To you, missiles define the modern navy.",
                "React to threats 50 nm farther away when leading a task force. At bases and aboard carriers, they assign one fewer patrol pair if they would normally assign two or more."),
            ["logistician"] = ("You take pride in keeping even the smallest ship well supplied.",
                "Head for port when fuel or average weapons readiness falls below 50%."),
            ["convoy_man"] = ("For you, the voyage ends when the last merchant ship is safely in port.",
                "Move shipping lanes up one level in their priorities. When leading a sector, they reinforce a cut lane in half the usual time."),
            ["career_officer"] = ("You know your way around headquarters as well as you know the bridge.",
                "Gain experience 25% faster."),
            ["naval_lineage"] = ("The fleet knew your family name long before you joined.",
                "Continue a pursuit at odds 25% below their usual threshold, but never below even odds."),
            ["media_personality"] = ("You're at ease in front of a camera, even when the questions get tough.",
                "Gain 1 War Will for their side when they win a battle with a capital ship in their group. Strike missions don’t count."),
            ["reckless"] = ("You count on luck more often than your crew would like.",
                "Accept less favorable odds than usual when starting a fight, down to an even match."),
            ["hesitant"] = ("You often miss an opportunity while waiting for one more report.",
                "Wait an hour after spotting a new contact before pursuing it."),
            ["caustic"] = ("Your criticism still stings long after the debrief.",
                "Receive no automatic help from their sector against threats within 100 nm of their group."),
            ["poor_planner"] = ("You leave things to the last minute and expect the crew to improvise.",
                "Wait until fuel drops below 20% before heading back to refuel."),
            ["rigid"] = ("You stick to the plan long after circumstances have changed.",
                "Ask you for new orders when a mission becomes impossible, even if they report to a sector commander."),
            ["old_guard"] = ("You're slow to trust any idea you weren't taught as a cadet.",
                "Earn 25% less experience and stop pursuing enemies at the edge of their assigned area."),
            ["glory_seeker"] = ("You're happy to share the credit as long as your name comes first.",
                "Give twice as much weight to enemy groups known to include a capital ship."),
            ["political"] = ("You worry too much about how your decisions will look at headquarters.",
                "Pause fast-forward when they start or end a pursuit if “Needs orders” is on."),
            ["craven"] = ("When danger looms, you put your own safety ahead of your duty.",
                "Need 25% better odds than usual to continue a pursuit."),
        };

        public static string TraitDescription(TraitDefinition trait, string empty = "")
        {
            if (trait == null)
                return empty;
            if (trait.id == null || !TraitDescriptions.TryGetValue(trait.id, out var description))
                description = ($"{trait.name} is part of your character.", "Effect unknown.");
            return $"{description.Personal}\nAI Commanders: {description.Effect}";
        }

        // ((Rework M1g-1: the game's own rank insignia and navy emblems) The game's picture of a rank (its linear campaign's
        // ui/campaign/officer_ranks, five navies) for PlayerCommander.RankKey's ladder (0 Captain, 1 the one-star, 2 Rear Admiral, 3 Vice
        // Admiral, 4 Admiral, 5 Fleet Admiral); null where the game has none (another navy, the JMSDF's one-star, a fleet admiral but the US
        // and UK's): the mod's drawn board then.
        private static readonly IReadOnlyDictionary<string, (string Folder, string[] Ranks)> Insignia = new Dictionary<string, (string, string[])>
        {
            ["usn"] = ("usa", new[] { "capt", "rdml", "radm", "vadm", "adm", "fadm" }),
            ["rn"] = ("uk", new[] { "capt", "cdre", "radm", "vadm", "adm", "adm_fleet" }),
            ["ran"] = ("australia", new[] { "capt", "cdre", "radm", "vadm", "adm", null }),
            ["jmsdf"] = ("japan", new[] { "capt", null, "radm", "vadm", "adm", null }),
            ["bundesmarine"] = ("germany", new[] { "kptzs_of5", "fadm_of6", "kadm_of7", "vadm_of8", "adm_of9", null }),
        };

        public static string InsigniaPath(string navyId, int rankIndex) =>
            navyId != null && Insignia.TryGetValue(navyId, out var navy) && rankIndex >= 0 && rankIndex < navy.Ranks.Length && navy.Ranks[rankIndex] != null
                ? $"ui/campaign/officer_ranks/{navy.Folder}/insignia_{navy.Ranks[rankIndex]}.png" : null;

        // The game's US three stars (index 3) are stored 256 x 64, their stars a third too wide against its one and two stars: drawn 3:1 by the Admiralty.
        public static bool InsigniaIsSquashed(string navyId, int rankIndex) => navyId == "usn" && rankIndex == 3;

        // ((Rework M1g-2: the game's service record, "Nation" over its name) A campaign.json nation as the record names it ("US": "United
        // States"); one not listed with its underscores as spaces.
        private static readonly IReadOnlyDictionary<string, string> Nations = new Dictionary<string, string>
        {
            ["US"] = "United States", ["UK"] = "United Kingdom", ["Soviet"] = "Soviet Union", ["DDR"] = "East Germany", ["Germany"] = "West Germany",
            ["RoC"] = "Republic of China", ["China"] = "People's Republic of China", ["South_Korea"] = "South Korea", ["North_Korea"] = "North Korea",
        };

        public static string NationName(string nation) =>
            nation != null && Nations.TryGetValue(nation, out string name) ? name : (nation ?? "").Replace('_', ' ');

        // The game's emblem of a navy (ui/campaign/navy_emblems: the US, Royal, Australian and Japanese navies and the Bundesmarine); null else.
        public static string EmblemPath(string navyId) => navyId switch
        {
            "usn" => "ui/campaign/navy_emblems/usn_emblem.png",
            "rn" => "ui/campaign/navy_emblems/rn_emblem.png",
            "ran" => "ui/campaign/navy_emblems/ran_emblem.png",
            "jmsdf" => "ui/campaign/navy_emblems/jmsdf_emblem.png",
            "bundesmarine" => "ui/campaign/navy_emblems/bundesmarine.png",
            _ => null,
        };

        // ((Rework M1g-1: the game's difficulty stars) A start's difficulty as the game's campaign list shows a mission's: stars out
        // of StarsMost, one easy, two medium, three hard.
        public const int StarsMost = 3;

        public static int Stars(CareerDifficulty? difficulty) => difficulty switch
        {
            CareerDifficulty.Easy => 1,
            CareerDifficulty.Hard => 3,
            _ => 2,
        };

        // ((The task: "RANK (with the US grade e.g. O-6 where you have it; otherwise just the navy's title)") The US Navy's pay grade of a rank
        // index (PlayerCommander.RankKey's ladder: Captain O-6, the one-star O-7, Rear Admiral O-8, Vice Admiral O-9, Admiral O-10, Fleet Admiral
        // O-11); null for every other navy, whose grades the mod doesn't know.
        public static string Grade(string navyId, int rankIndex) =>
            navyId != "usn" ? null : $"O-{6 + Math.Max(0, Math.Min(5, rankIndex))}";

        // "Captain (O-6)", or the navy's title alone.
        public static string RankWithGrade(string rank, string navyId, int rankIndex) =>
            Grade(navyId, rankIndex) is string grade ? $"{rank} ({grade})" : rank;

        // A plausible personnel file number, seeded by the name and the navy (the same officer, the same number): "613-44-2071".
        public static string FileNumber(string name, string navyId)
        {
            string key = $"file/{navyId}/{(name ?? "").Trim().ToUpperInvariant()}";
            int a = 100 + (int)(Commanders.Roll(key + ":a") * 899), b = 10 + (int)(Commanders.Roll(key + ":b") * 89), c = 1000 + (int)(Commanders.Roll(key + ":c") * 8999);
            return $"{a:000}-{b:00}-{c:0000}";
        }

        // The strengths' short tags in the Character list ("bold", "careful"); none for a trait not listed.
        public static readonly IReadOnlyDictionary<string, string> Tags = new Dictionary<string, string>
        {
            ["aggressive"] = "bold", ["cautious"] = "careful", ["aviation_enthusiast"] = "air", ["missile_adherent"] = "missiles",
            ["logistician"] = "supply", ["convoy_man"] = "convoys", ["career_officer"] = "career", ["naval_lineage"] = "family",
            ["media_personality"] = "press", ["cool_head"] = "steady", ["methodical"] = "planner", ["night_fighter"] = "night",
            ["weather_wise"] = "weather", ["opportunist"] = "chances",
        };

        // What others say of a trait: the end of the reputation line.
        private static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>
        {
            ["aggressive"] = "pushing the ships hard and closing with the enemy",
            ["cautious"] = "never risking a ship without need",
            ["aviation_enthusiast"] = "trusting the aircraft before the guns",
            ["missile_adherent"] = "trusting the missiles before the aircraft",
            ["logistician"] = "keeping the magazines and bunkers full",
            ["convoy_man"] = "bringing the convoys through",
            ["career_officer"] = "a spotless record and the right friends",
            ["naval_lineage"] = "a family name the fleet remembers",
            ["media_personality"] = "an easy manner with the press",
            ["cool_head"] = "a calm voice on the bridge when it matters",
            ["methodical"] = "plans worked out to the last detail",
            ["night_fighter"] = "fighting best after dark",
            ["weather_wise"] = "reading the sea and the sky better than the forecasters",
            ["opportunist"] = "taking every chance the enemy gives",
            ["reckless"] = "taking risks others would not",
            ["hesitant"] = "waiting for certainty that seldom comes",
            ["glory_seeker"] = "an eye on the headlines",
            ["poor_planner"] = "improvising where others plan",
            ["political"] = "minding the staff more than the sea",
            ["rigid"] = "fighting by the book, page by page",
            ["old_guard"] = "the old ways and little patience for new ones",
            ["craven"] = "keeping well clear of a fight",
            ["caustic"] = "a sharp tongue in the wardroom",
        };

        // ((M1f-2) "a" or "an" by the first sound: a word by its vowel ("an Adams", "a Knox"), an abbreviation by its first
        // letter's name ("an ASW specialist", "an SH-3", "an F-4", "a CG").
        public static string Article(string word)
        {
            string w = (word ?? "").Trim();
            if (w.Length == 0)
                return "a";
            bool abbreviation = w.Length > 1 && char.IsUpper(w[0]) && (char.IsUpper(w[1]) || w[1] == '-' || char.IsDigit(w[1]));
            return (abbreviation ? "AEFHILMNORSX".IndexOf(w[0]) >= 0 : "aeiou".IndexOf(char.ToLowerInvariant(w[0])) >= 0) ? "an" : "a";
        }

        // The branch as others name it.
        private static string Noun(string background) => background switch
        {
            "aviator" => "naval aviator",
            "submariner" => "submariner",
            "asw" => "ASW specialist",
            _ => "surface officer",
        };

        // ((A generated reputation line) "Capt. Gentry, a surface officer of the aggressive school, known for pushing the ships hard
        // and closing with the enemy." Three templates; the variant by the name; a trait it doesn't know named by its own name.
        // ((Rework M1g-1: one strength and one optional flaw) With a flaw beside a strength, the strength's line and then the flaw:
        // "..., known for pushing the ships hard and closing with the enemy, though also for improvising where others plan.")
        public static string Reputation(string rankShort, string name, bool familyFirst, string background, TraitDefinition trait, TraitDefinition flaw)
        {
            if (trait == null || trait.kind == CommanderBook.Flaw || flaw == null)
                return Reputation(rankShort, name, familyFirst, background, trait ?? flaw);
            string line = Reputation(rankShort, name, familyFirst, background, trait);
            string flawKnown = Known.TryGetValue(flaw.id, out string k) ? k : $"being {flaw.name.ToLowerInvariant()}";
            return $"{line.Substring(0, line.Length - 2)}, though also for {flawKnown}.\"";
        }

        public static string Reputation(string rankShort, string name, bool familyFirst, string background, TraitDefinition trait)
        {
            string who = $"{rankShort} {FamilyName(name, familyFirst)}".Trim();
            string noun = Noun(background);
            string school = trait == null ? "" : trait.name.ToLowerInvariant();
            string known = trait != null && Known.TryGetValue(trait.id, out string k) ? k : trait != null ? $"being {school}" : "a quiet competence";
            string article = Article(noun);
            int variant = (int)(Commanders.Roll($"reputation/{(name ?? "").Trim().ToUpperInvariant()}") * 3);
            bool flaw = trait?.kind == CommanderBook.Flaw;
            return variant switch
            {
                0 when trait != null && !flaw => $"\"{who} is {article} {noun} of the {school} school, known for {known}.\"",
                1 => $"\"Ask around the fleet about {who} and you hear of {article} {noun} known for {known}.\"",
                _ => flaw ? $"\"{who}: {article} capable {noun}, though known for {known}.\"" : $"\"{who}: {article} {noun} known for {known}.\"",
            };
        }
    }
}
