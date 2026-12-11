using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1d: the background gives player-only modifiers: units of the player's own command in that domain fight one crew-skill
    // step better, in battles and in auto-resolve) The player's background as crews, through package I's crew skill (Sim/CrewSkills: the
    // game's Green ... Ultra, written by the mission writer as each unit's CrewSkill):
    // - Surface officer: his surface ships (not submarines) one step better;
    // - Naval aviator: his aircraft in flight (his flights, his squadrons' aircraft) and his ships' embarked aircraft;
    // - Submariner: his submarines;
    // - ASW specialist: his ships of the game's ASW role ([AI] Role ASW: the frigates and ASW destroyers), his aircraft of the ASW or MPA role
    //   and his helicopters (ASW helicopters, patrol aircraft), and his ships' embarked helicopters; in the auto-resolve only their
    //   anti-submarine shots (their torpedoes, depth charges and rockets at a submarine), in a played battle their whole crew (the game has one
    //   skill a unit).
    // Only units inside his command (Career.Commands: in Theatre Commander every unit of his side), never the enemy's; capped at the game's top
    // step (Ultra: a Seasoned navy's veterans gain nothing more). In the auto-resolve, which has no crew skill of its own, a step is StepShare
    // more on the unit's kill chances (WeaponExchange.Unit.Skill, AswSkill), within the usual caps. Set on the battle's units when its plan is
    // made (Battles.Plan, and a lane attack's: Lanes/LaneAttrition). No background (PlayerCommander.NoBackground: an older save's default, any
    // commander not made on the setup screen): nothing, the game plays as before.
    // (Not in the raids on bases (Sim/BaseStrikes): their own maths (the SAM sites' defence model, BaseStrikes.Defence, at each raider, the
    // parked aircraft and ships in port hit by the raid's weight) have no shooter's crew to take the step; left as they are.)
    internal static class PlayerCrew
    {
        public const int Steps = 1;
        // (The auto-resolve's step: a tenth more on each kill chance.)
        public const double StepShare = 0.1;

        // The line the setup screen's hint shows.
        public static string Modifier(string background) => background switch
        {
            "surface" => "In battle your surface ships fight one crew step better.",
            "aviator" => "In battle your aircraft (flights, squadrons, your ships' embarked aircraft) fight one crew step better.",
            "submariner" => "In battle your submarines fight one crew step better.",
            "asw" => "In battle your ASW ships, ASW and patrol aircraft and helicopters (and the helicopters your ships carry) fight one crew step better against submarines.",
            _ => "No background: no modifier.",
        };

        // The steps `crew` can still take (none past Ultra).
        public static int Effective(CrewSkill crew, int steps) => Math.Max(0, Math.Min(steps, (int)CrewSkill.Ultra - (int)crew));

        public static CrewSkill With(CrewSkill crew, int steps) => (CrewSkill)((int)crew + Effective(crew, steps));

        // The auto-resolve's factor on a kill chance.
        public static double Factor(CrewSkill crew, int steps) => 1 + StepShare * Effective(crew, steps);

        // Each unit of the plan given its steps from the player's background (0 for any other unit).
        public static void Mark(CampaignState state, IUnitCatalog catalog, BattlePlan plan)
        {
            string background = PlayerCommander.Of(state)?.Background;
            foreach (BattleUnit unit in plan.Units)
            {
                unit.CrewSteps = unit.AswSteps = unit.WingSteps = unit.WingAswSteps = 0;
                if (background == null || !state.IsPlayerSide(unit.SideId) || !Inside(state, unit))
                    continue;
                switch (background)
                {
                    case "surface" when unit.Kind == BattleUnitKind.Ship:
                        unit.CrewSteps = Steps;
                        break;
                    case "submariner" when unit.Kind == BattleUnitKind.Submarine:
                        unit.CrewSteps = Steps;
                        break;
                    case "aviator" when unit.Kind == BattleUnitKind.Aircraft:
                        unit.CrewSteps = Steps;
                        break;
                    case "aviator" when unit.Kind == BattleUnitKind.Ship:
                        unit.WingSteps = Steps;
                        break;
                    case "asw" when unit.Kind == BattleUnitKind.Ship:
                        ShipSpec ship = catalog?.Ship(unit.UnitIni);
                        if (ship?.HasRole("ASW") == true)
                            unit.AswSteps = Steps;
                        // (Her embarked aircraft only when they are helicopters alone (a frigate's, a Moskva's): a carrier's
                        // wing lines have one crew for all its squadrons, so her whole wing would get it.)
                        if (HelicoptersOnly(catalog, ship, unit.Hull))
                            unit.WingAswSteps = Steps;
                        break;
                    case "asw" when unit.Kind == BattleUnitKind.Aircraft && AswAircraft(catalog?.Aircraft(unit.UnitIni)):
                        unit.AswSteps = Steps;
                        break;
                }
            }
        }

        // A ship whose embarked aircraft are all helicopters (at least one).
        public static bool HelicoptersOnly(IUnitCatalog catalog, ShipSpec ship, Hull hull)
        {
            if (ship == null || catalog == null)
                return false;
            var wing = CarrierWings.Full(ship, hull).Where(g => g.Count > 0).ToList();
            return wing.Count > 0 && wing.All(g => catalog.Aircraft(g.Aircraft)?.Helicopter == true);
        }

        // An aircraft of the ASW specialist's: of the ASW or MPA role, or a helicopter.
        public static bool AswAircraft(AircraftSpec spec) =>
            spec != null && (spec.Helicopter || spec.Roles.Any(r => string.Equals(r, "ASW", StringComparison.OrdinalIgnoreCase) || string.Equals(r, "MPA", StringComparison.OrdinalIgnoreCase)));

        // Whether a battle unit is of the player's command: a ship by its task force, an aircraft by its flight or squadron, one ashore by its base.
        private static bool Inside(CampaignState state, BattleUnit unit) =>
            unit.TaskForce != null ? Career.Commands(state, unit.TaskForce)
            : unit.Flight != null ? Career.Commands(state, unit.Flight)
            : unit.Squadron != null ? Career.CommandsSquadron(state, unit.Squadron)
            : unit.BaseId != null && Career.CommandsBase(state, unit.BaseId);
    }
}
