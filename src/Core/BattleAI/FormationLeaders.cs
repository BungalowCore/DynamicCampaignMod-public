using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI package L3: enemy ships were seen trying to follow an aircraft) A surface
    // group's leader is always a ship. The mechanism found (in the game's code, 0.8.6): a CAP, interceptor, AEW or patrol aircraft launched from a
    // deck joins the deck's own surface formation while still on deck (Spawn.onExit: SetupCAPLaunch & co., _airbase.Formation.AddUnit);
    // as it leaves the deck, STOLTakeOff.onExit (and PlaneTakeOff.onExit) hand it the lead of its formation whenever the formation's
    // leader has a transform parent ("the flight's leader still on the deck", for an air formation launched together:
    // FlightDeck.launchVehicle), SwapLeader then Reform: the aircraft takes the leader's waypoints, the ship gets a station on it and, the
    // formation's pattern being a battle group's, every station is set at nought (Reform's default). A ship has a transform parent once it
    // streams a towed sonar or a variable-depth sonar (Cable.spawnCable: the ship put under a "towed_systems_root"): the Kiev and the
    // Minsk do (their VDS), so the first Yak-38 to take off after it was streamed led the Kiev's group, its ships steering onto the
    // aircraft (the second test's "Minsk unplanned at 11 min, no word why" was the same). The Game layer blocks the swap and the reform
    // while an aircraft takes off from a surface formation (Patches/TakeoffLeaderPatch), and, whatever made it so, repairs a computer
    // surface formation whose leader is an aircraft or a helicopter (BattleSession.Leaders): the lead swapped to the ship Best picks, its
    // group's way given back to it, its stations as they were.
    internal static class FormationLeaders
    {
        internal enum MemberKind
        {
            Ship,
            Submarine,
            Aircraft,
            Helicopter,
            Land,
        }

        internal sealed class Member
        {
            public string Tag;
            public MemberKind Kind;
            // Sinking or destroyed: never a leader (the game's own UnitOnStationNotValid).
            public bool Gone;
            // A carrier, a light carrier, a landing ship or a merchant: what its group is there for.
            public bool Hvu;
            // Its price to its side (CampaignValue.Points).
            public double Value;
            // Its place in the formation's stations (the game's own order).
            public int Index;
        }

        public static bool AirUnit(MemberKind kind) => kind == MemberKind.Aircraft || kind == MemberKind.Helicopter;

        public static bool Afloat(Member m) => m != null && !m.Gone && (m.Kind == MemberKind.Ship || m.Kind == MemberKind.Submarine);

        // Whether a formation led by `leader` is wrong: an aircraft or a helicopter leads, and a ship (or a boat) afloat is in it.
        public static bool Wrong(Member leader, IEnumerable<Member> members) =>
            leader != null && AirUnit(leader.Kind) && members.Any(Afloat);

        // The ship to lead it: the one that led it as a ship last (`formerTag`) while afloat; else its high-value unit (a carrier, a
        // landing ship) of the most value; else its most valuable escort; the formation's own order last. Null: no ship afloat.
        public static Member Best(IEnumerable<Member> members, string formerTag = null)
        {
            List<Member> ships = members.Where(m => Afloat(m) && m.Kind == MemberKind.Ship).ToList();
            if (ships.Count == 0)
                ships = members.Where(Afloat).ToList();
            if (ships.Count == 0)
                return null;
            return ships.FirstOrDefault(m => formerTag != null && m.Tag == formerTag)
                   ?? ships.OrderByDescending(m => m.Hvu).ThenByDescending(m => m.Value).ThenBy(m => m.Index).First();
        }

        // Whether the game's take-off hand-over of the lead (SwapLeader, then Reform) is refused: always from a formation led by anything
        // but an aircraft (a ship's, a boat's, a base's); an air formation's (its leader still on deck) is the game's.
        public static bool RefusesTakeoffSwap(MemberKind leader) => !AirUnit(leader);
    }
}
