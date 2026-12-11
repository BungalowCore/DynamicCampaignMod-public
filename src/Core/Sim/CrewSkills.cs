using System;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, Battle AI overhaul, package I: crew skill by nation and era for both sides, plus veterans, applied
    // always, the Battle AI option off too) How good a ship's crew is, by the game's own scale (ObjectBase.CrewSkill, the mission's
    // CrewSkill key read by SceneCreator: Green, Trained, Seasoned, Veterans, Ultra; Crew.SetCrewSkill: fire-control error and solution
    // rate, target acquisition, the delay to align a launcher, repair rates, the AI's auto-engage checks, a submarine's TMA). Names as
    // the game parses them (Enum.TryParse, ignoring case): never renamed.
    internal enum CrewSkill
    {
        Green,
        Trained,
        Seasoned,
        Veterans,
        Ultra,
    }

    // A navy's baseline by its doctrine (Doctrine.CrewBaseline: US Navy and JMSDF Seasoned; Soviet, RAN and NATO Trained; PLAN and the
    // coastal navies Green; any other Trained; the Atlantic 1972 navies by the same table), and its veterans: a hull one step up once it
    // has fought VeteranBattles battles (Hull.Battles: each battle played or auto-resolved it was deployed in and came out of afloat:
    // Battles.ApplyResult), another at EliteBattles; at most two steps above its baseline, so that only a Seasoned navy's crews reach
    // Ultra. A new hull (built, or in an older save: 0 battles) starts at its navy's baseline. Aircraft, ashore units and ships with no
    // hull of the campaign's fly and fight at their nation's baseline (no veterans).
    internal static class CrewSkills
    {
        public const int VeteranBattles = 3, EliteBattles = 8, MaxSteps = 2;

        public static CrewSkill Baseline(string nation) => Doctrine.Of(nation).CrewBaseline;

        // The steps a hull has earned by its battles (0, 1, 2).
        public static int Steps(int battles) => battles >= EliteBattles ? 2 : battles >= VeteranBattles ? 1 : 0;

        public static CrewSkill Of(string nation, int battles)
        {
            int skill = (int)Baseline(nation) + Math.Min(MaxSteps, Steps(battles));
            return (CrewSkill)Math.Min((int)CrewSkill.Ultra, skill);
        }

        public static CrewSkill Of(string nation, Hull hull) => hull == null ? Baseline(nation) : Of(nation, hull.Battles);

        // What a mission writes (CrewSkill=<this>): the game's own name.
        public static string Key(CrewSkill skill) => skill.ToString();

        // What the panels show: "Veteran" for the game's "Veterans".
        public static string Text(CrewSkill skill) => skill == CrewSkill.Veterans ? "Veteran" : skill.ToString();

        // The task force panel's line: "Crew: Seasoned (5 battles) · Veteran at 8 battles", "Crew: Trained (no battle yet) · Seasoned at 3
        // battles": its skill, its battles, and when its next step comes (none after its second).
        public static string Describe(string nation, Hull hull)
        {
            int battles = hull?.Battles ?? 0;
            CrewSkill now = Of(nation, battles);
            string fought = battles == 0 ? "no battle yet" : battles == 1 ? "1 battle" : $"{battles} battles";
            int next = Steps(battles) == 0 ? VeteranBattles : Steps(battles) == 1 ? EliteBattles : 0;
            return $"Crew: {Text(now)} ({fought})" + (next > 0 && now != CrewSkill.Ultra ? $" · {Text((CrewSkill)Math.Min((int)CrewSkill.Ultra, (int)now + 1))} at {next} battles" : "");
        }
    }
}
