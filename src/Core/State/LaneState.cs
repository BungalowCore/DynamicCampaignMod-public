using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // (Rework N1) The supply lanes' state as the campaign keeps it (Sim/Lanes): each lane segment's
    // quality, the merchants sunk on the lanes lately, and the segments a side covers. The network itself (lanes, segments, their routes)
    // isn't saved: it is drawn again from the bases' holders and the sea routes at load and on every capture, the same for the same campaign
    // (Sim/LaneNetwork), and a segment's record is found again by its id. (Rework N2) And the flow over the lanes (Sim/Lanes/LaneFlow): each
    // side's merchant tonnage, each lane's deliveries, each base's two limits (weapons, fuel). (Rework N3) And the attrition on them
    // (Sim/Lanes/LaneAttrition): each lane's escort level, the clock of the attacks, the hours each lane spent interdicted.
    internal sealed class LaneState
    {
        // By segment id, in id order (a save written twice is the same to the byte).
        public readonly List<LaneSegmentState> Segments = new List<LaneSegmentState>();
        // Merchants sunk on a lane, kept Sim/Lanes.SinkingDays for the quality and the map's crosses.
        public readonly List<LaneSinking> Sinkings = new List<LaneSinking>();
        // The segments under a Cover lane order (their ids; a segment is its side's): the order cancels up to Lanes.CoverCancels of threat
        // there. (N1's hook, with no group; (rework N4) the orders are the groups' and flights' missions, GroupMission.SegmentId, counted
        // while on station: Lanes.OnStation.)
        // (Sorted: written in the same order every time.)
        public readonly SortedSet<string> Covered = new SortedSet<string>();
        // The hour the qualities were last brought up to (Lanes.Update); default: never (a new campaign's, or an older save's).
        public DateTime UpdatedThrough;
        // The segments' SubmarineKnown and SurfaceKnown are from a weighing (false in an older save: weighed at its load).
        public bool ThreatsWeighed;

        // (Rework N2) Each side's merchant tonnage (t, by side id): what its lanes' capacity is shared from (LaneFlow). Tonnage only, no
        // ship numbers.
        public readonly Dictionary<string, double> Tonnage = new Dictionary<string, double>();
        // Each lane's deliveries (by lane key, "depot>base"): when it last delivered and when it next delivers.
        public readonly Dictionary<string, LaneDelivery> Deliveries = new Dictionary<string, LaneDelivery>();
        // Each base's limits (by base id; none: both 100 %): what it asks its lane for, a share of its own full stock (LaneFlow.LimitsOf).
        public readonly Dictionary<string, SupplyLimits> Limits = new Dictionary<string, SupplyLimits>();
        // The flow begun (LaneFlow.Start: the pools set, an older save's routine convoys dissolved); false in a save from before rework N2.
        public bool FlowStarted;
        // The deliveries' records are made by the steps alone from now on (LaneFlow's constructor); false in an older save: made at its load.
        public bool DeliveriesInStep;
        // The last day the pools regrew through (LaneFlow).
        public DateTime PoolGrownThrough;
        // ((F5) The ship map factor the pools were set at (Sim/Lanes/LaneFlow.Rescale): 0 in an older save, made at 6x,
        // whose tonnage is doubled once as it loads at 3x.)
        public double TonnageAtFactor;
        // ((1.0.4: the supply issues of current saves resolved) The one-time supply repair of a save from
        // before 1.0.4 made, or never needed (a campaign begun on 1.0.4: LaneFlow.Start): Sim/SupplyRepair. False in an older save.)
        public bool SupplyRepaired;

        // (Rework N3) Each lane's escort level (by lane key; none: None, free), for the side that set it (Sim/Lanes/LaneAttrition). Fields with
        // defaults: an older save reads as no escorts bought and nothing counted yet, no format change.
        public readonly Dictionary<string, LaneEscort> Escorts = new Dictionary<string, LaneEscort>();
        // The hour the abstract attacks and the interdicted lanes' hours were last brought up to (default: never, an older save's or a new
        // campaign's), and the last day closed: its interdicted hours charged to the war will, the escorts paid for the day after it.
        public DateTime AttritionThrough, AttritionDay;
        // Each lane's hours under Lanes.InterdictedBelow since the last day closed (by "side:lane key"), for the war will (LaneAttrition).
        public readonly SortedDictionary<string, double> InterdictedHours = new SortedDictionary<string, double>();
        // The abstract attacks on each side's traffic since the last day closed (by "side:where"), told as one notice a side then.
        public readonly SortedDictionary<string, LaneAttackDay> AttacksToday = new SortedDictionary<string, LaneAttackDay>();
        // (An attack hour's attacks not yet made, in the order they are made (each side's, its attackers by id): a few a step
        // (LaneAttrition.AttacksPerStep), so one step doesn't settle them all. A field with a default: an older save reads as none waiting.)
        public readonly List<LaneAttackDue> AttacksDue = new List<LaneAttackDue>();

        // (Rework N5) Each supply depot's damage from air strikes (by base id; Sim/Lanes/DepotStrikes): its output to its lanes cut while it
        // lasts. A field with a default: an older save reads as no depot damaged, no format change.
        public readonly SortedDictionary<string, DepotDamage> DepotDamage = new SortedDictionary<string, DepotDamage>();

        // (F17) When each base's depot was last changed (by base id; the player's choice, Supply.SetSource, or the AI's reroute):
        // its lane from the new depot first delivers LaneFlow.FirstDeliveryHours (48) after it. Kept until then. A field with a
        // default: an older save reads as no change waiting, no format change.
        public readonly SortedDictionary<string, DateTime> SourceChanged = new SortedDictionary<string, DateTime>();
        // The depot each of those bases was changed to (by base id): its loss within the 48 h is told
        // (LaneFlow.LostDepotOf, LogisticsReadout.FirstDelivery).
        public readonly SortedDictionary<string, string> SourceChangedTo = new SortedDictionary<string, string>();

        public double TonnageOf(string sideId) => sideId != null && Tonnage.TryGetValue(sideId, out double t) ? t : 0;

        public void AddTonnage(string sideId, double tonnes)
        {
            if (sideId != null && tonnes > 0)
                Tonnage[sideId] = TonnageOf(sideId) + tonnes;
        }

        // Tonnage out of a side's pool (sunk, or sailing in a named convoy): as much as it has, never below 0; returns what was taken.
        public double TakeTonnage(string sideId, double tonnes)
        {
            if (sideId == null || !(tonnes > 0))
                return 0;
            double taken = Math.Min(TonnageOf(sideId), tonnes);
            Tonnage[sideId] = TonnageOf(sideId) - taken;
            return taken;
        }
    }

    // A lane's deliveries (LaneFlow): the last, the next (5-7 h later, seeded), and how many it has made (the next one's seed).
    internal sealed class LaneDelivery
    {
        public DateTime Last, Next;
        public int Count;
        // ((1.0.1 package 7, item 2) Its last RecentKept deliveries that carried anything, the oldest
        // first (LaneFlow.Deliver): the Logistics window's "Last three" and "Held back". Empty in an older save ("no deliveries recorded yet").
        public const int RecentKept = 3;
        public readonly List<LaneDeliveryRecord> Recent = new List<LaneDeliveryRecord>();
    }

    // ((Item 2) One delivery of a lane: when, the tonnes loaded at the depot and those that arrived (the rest held back by the lane's quality:
    // never loaded, it stays at the depot) and the lane's quality then (%). (Not its segments' causes: those are worked out again after a load,
    // never saved (LaneSegmentState.Causes), so a record of them would differ between a campaign reloaded and one played on; the block's Held
    // back names the causes now.)
    internal sealed class LaneDeliveryRecord
    {
        public DateTime At;
        public double LoadedT, ArrivedT, Quality;
    }

    // (Rework N5) A depot's damage from air strikes (Sim/Lanes/DepotStrikes): the end of each strike's cut on its output that still runs (one
    // a strike that counted, DepotStrikes.CutPerStrike each, DepotStrikes.MostStrikes at once), the last such strike, and the holder it was
    // struck under (it counts for it only: a capture leaves it behind).
    internal sealed class DepotDamage
    {
        public string SideId;
        public readonly List<DateTime> Until = new List<DateTime>();
        public DateTime LastHit;
    }

    // What a base asks its lane for, each a share (0-1) of its own full stock (its target, with its airfields'): weapons, and fuel (ship
    // and aviation). The player sets them (N6's sliders); 1 by default. SideId: the holder that set them (they count for it only).
    internal sealed class SupplyLimits
    {
        public string SideId;
        public double Weapons = 1, Fuel = 1;
    }

    // (Rework N3) A lane's escort level, bought in points a day (Sim/Lanes/LaneAttrition: None free, Light 2, Strong 5). SideId: the holder
    // that set it (it counts for it only).
    internal sealed class LaneEscort
    {
        public string SideId;
        public EscortLevel Level;
    }

    // (Rework N3) A day's abstract attacks on one side's lane (or trunk: Where, "the Yokosuka–Chinhae lane"): how many, the tonnes lost, those
    // that sank nothing, the attackers it knew (named at the time) and those it didn't (Sim/Lanes/LaneAttrition.TellDay).
    internal sealed class LaneAttackDay
    {
        public string SideId, Where;
        public int Attacks, Unharmed, Unknown;
        public double Tonnes;
        public readonly List<string> Known = new List<string>();
    }

    // An attack of an attack hour waiting its turn (Sim/Lanes/LaneAttrition): the attacking group, the segment it goes for (the
    // nearest of the lane side's when the hour came), the hour (its seed and its record's time), the lane side, and whether its message stops
    // a fast-forward (the first of the hour's on that side's lanes only).
    internal sealed class LaneAttackDue
    {
        public int GroupId;
        public string SegmentId;
        public DateTime At;
        public string OwnerId;
        public bool Stop;
    }

    internal enum EscortLevel
    {
        None,
        Light,
        Strong,
    }

    // A lane segment's quality, 0-100 %, and its causes as last weighed (the map's tooltip).
    internal sealed class LaneSegmentState
    {
        public string Id;
        public string SideId;
        // Its middle, by which a new network's segment over the same water takes this one's quality (Lanes.Rebuild).
        public GeoPoint Mid;
        public double Quality = 100;
        // What it drifts to (100 - threats + protection, clamped), and its causes. Not saved: weighed again at load (Sim/Lanes), as
        // every hour (the causes' texts were a tenth of a save).
        [NonSerialized] public double Target = 100;
        [NonSerialized] public readonly List<LaneCause> Causes = new List<LaneCause>();
        // A submarine, a surface group known on it at the last hourly weighing: what the AI and the Admiralty's offers read. Saved, unlike the
        // causes: the load's own weighing, later in the hour, must not change their minds.
        public bool SubmarineKnown, SurfaceKnown;
    }

    // One cause on a segment: "Submarine contact" -30. On an enemy lane's tooltip only the kinds the player knows as well are shown (the
    // reach of the player's own airfields, the merchants the player sank: Sim/Lanes.FogSafe).
    internal sealed class LaneCause
    {
        public LaneCauseKind Kind;
        public string Text;
        public double Points;
    }

    internal enum LaneCauseKind
    {
        Submarine,
        SurfaceGroup,
        Airfield,
        Sinking,
        Escort,
        Cover,
        // (Rework N3) The lane's escort level cutting the threat (Sim/Lanes/LaneAttrition.Cut).
        EscortLevel,
    }

    // Shipping of a side sunk on its lanes, where and when (the segment it counts against is the side's nearest whose corridor holds it):
    // real merchants sunk in a battle (Merchants), or (rework N3: it affects tonnage, the concept of ships taken out of convoys
    // apart from real battles) an abstract attack's success, 0-1 after the escorts' cut (Attack, Merchants 0); and the tonnes it cost
    // (Tonnes; 0 in an older save's). Each merchant, and each whole attack, counts Lanes.SinkingThreat (Weight).
    internal sealed class LaneSinking
    {
        public string SideId;
        public GeoPoint At;
        public DateTime When;
        public int Merchants = 1;
        public double Attack, Tonnes;

        public double Weight => Merchants + Attack;
    }
}
