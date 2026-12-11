using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // An AI side's northern and southern fronts (0.20: 4 landing ships in the northern front and 4 in the south), and the
    // roles its plan sorts by. ((Rework P2: the AI no longer builds ships or aircraft) What was AiWishes' and is not its
    // economy: the wishes, the floor and the capital-ship rebuild rules went with the AI's yards; its fronts, kept here, are read by
    // its commander (Commander, CommanderFront: landings, front balance, patrol craft), the landings (Invasions: the front a port was
    // taken on) and the state (CampaignState.LastCapturedOnFront).)
    internal static class AiFronts
    {
        // Landing ships a side keeps on each front (0.20: 4 landing ships in the northern front and 4 in the south, a build
        // priority). (Rework P2) No longer ordered by the AI: the game master keeps each front at it (the cast, until P6).
        public const int LandingShipsPerFront = 4;

        // The line between its northern and southern fronts (0.20: 4 landing ships in the north, 4 in the south): the campaign's
        // (campaign.json ai.frontLat, Atlantic 1972; Pacific 1985's 25°N by default: AiDefinition.DefaultFrontLat).
        public static double FrontLat(CampaignState state) => state.Definition.ai.frontLat;

        // Its landing ships in the north and the south (afloat, by their home front: North(state, t, ship)).
        public static (int North, int South) LandingShips(CampaignState state, Invasions invasions, string side)
        {
            var hulls = state.TaskForces.Where(t => t.SideId == side && t.Convoy == null)
                .SelectMany(t => t.Ships.Where(s => invasions.LiftOf(s) > 0).Select(s => North(state, t, s))).ToList();
            return (hulls.Count(north => north), hulls.Count(north => !north));
        }

        // A group's front (0.22: a northern landing group sailing south of FrontLat to retake Tsoying
        // counted as the south's): its port's in port, else the port it sailed from (TaskForce.SailedFrom), else (an older
        // save's, at sea) where it is. True: the north.
        public static bool North(CampaignState state, TaskForce t)
        {
            string port = !t.AtSea ? t.PortId : t.SailedFrom;
            BaseDefinition b = port != null ? state.Base(port) : null;
            return (b != null ? b.lat : t.Position.Lat) >= FrontLat(state);
        }

        public static bool North(BaseDefinition b) => b.lat >= b.FrontLat;

        // ((T5) The 0.24.3 Reconnaissance, read only by the AI's orders that went, went too: its scouts are CommanderFront's Scouting.)

        // A ship's home front (0.22: one landing group took ports on both fronts in turn and the
        // south's landing ships joined it): its home's (Hull.HomeId: the base it started at, or the yard that built it), else
        // (an older save's) its group's.
        public static bool North(CampaignState state, TaskForce t, Hull ship) =>
            ship.HomeId != null && state.Base(ship.HomeId) is BaseDefinition home ? North(home) : North(state, t);

        // A landing group's home front: that of most of its landing ships (lift by campaign.json ground.lift; the north on a
        // tie), else its own.
        public static bool HomeNorth(CampaignState state, TaskForce t)
        {
            List<bool> fronts = t.Ships.Where(s => Lift(state, s) > 0).Select(s => North(state, t, s)).ToList();
            return fronts.Count == 0 ? North(state, t) : fronts.Count(n => n) * 2 >= fronts.Count;
        }

        private static int Lift(CampaignState state, Hull ship) => state.Definition.ground.lift.TryGetValue(ship.UnitIni, out int n) ? n : 0;

        // A front's key for a side's memory ("red:north"; CampaignState.LastCapturedOnFront).
        public static string FrontKey(string side, bool north) => $"{side}:{(north ? "north" : "south")}";

        // (0.22 R4) A patrol craft (Commander.RoleOf's rule: a surface ship under PatrolCraftTonnes, missile and torpedo boats and
        // small corvettes), which keeps near its base (Commander.CoastalPatrols).
        public static bool PatrolCraft(CampaignState state, IUnitCatalog catalog, string unit) =>
            Commander.RoleOf(state, catalog, unit) == Commander.ShipRole.PatrolCraft;
    }
}
