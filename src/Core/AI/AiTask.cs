using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // What an AI task may use: the state to read, and the same orders the player gives (the AI plays by the
    // player's rules: it sorties, sets courses, arms and launches, embarks and lands through Orders, AirOperations
    // and Invasions), and where its side believes an enemy group is (Locate: its contact under the fog of war;
    // LocateWithin: one seen within so many hours, for aircraft, of which a stale contact says nothing).
    internal sealed class AiContext
    {
        public CampaignState State;
        public Orders Orders;
        public AirOperations Air;
        public Logistics Logistics;
        public Invasions Invasions;
        // The player's standing orders, which the AI gives its groups too (0.22: an escort, EscortTask).
        public Missions Missions;
        public IUnitCatalog Catalog;
        // ((Rework P4, A3) The game master's rhythm, for the commander's counter in SendToShare (Rhythm.Answer); null in a context without it.)
        public Rhythm Rhythm;
        public Func<string, int, GeoPoint?> Locate;
        public Func<string, int, double, GeoPoint?> LocateWithin;
        // (Rework A) Where the side reckons an enemy group is now: its contact seen within so many hours (game time, as given, not a
        // sixth for a ship), run on along its last course at its map speed (CampaignAI.Reckon); null when older or none. A spotter flies to
        // it (AirMission.Spot). Null in a context without it (AlertLines'): Locate's.
        public Func<string, int, double, GeoPoint?> Reckon;
        // What the side knows of the enemy now (its SideView's enemies).
        public Func<string, IReadOnlyList<KnownEnemy>> Enemies;
        // The memory of the side whose tasks run (set by CampaignAI before they do).
        public SideAiState Ai;
        // ((1.0.5, A1: straight at it, on intelligence) The task of the player's side's commanders whose Execute runs now
        // (CampaignAI.UpdateCommand), so that Locate and Reckon ask Knowledge.Truth with its commander's node; null otherwise (the enemy's tasks,
        // AlertLines', any reader by side id).)
        public AiTask Running;
        // (Rework N4) The supply lanes, both sides' (visible to both), and their escorts (bought as the player buys them): the
        // lane watch and the attacks on the enemy's trunks (Commander.LaneWatch, PatrolLanes). Null in a context without them (a test's,
        // AlertLines').
        public Lanes Lanes;
        public LaneAttrition Attrition;
        // Their flow: the strain, merchant tonnage bought (Commander.BuyTonnage).
        public LaneFlow Flow;
        // ((Audit M13) The ways home searched in the step at HomeGoesAt (AiTask.GoHome), for AiTask.HomeGoesPerStep. Not saved.)
        public DateTime HomeGoesAt;
        public int HomeGoes;

        // (M13) A new attempt at the step at State.Now (CampaignAI.Update): none searched yet, also when a failed step is run again for the
        // same minute (CampaignSim.Advance puts the clock back).
        public void NewStep()
        {
            HomeGoesAt = State.Now;
            HomeGoes = 0;
        }
    }

    // One thing the AI has a force do. Executed every simulation step (cheap: mostly "is the order still
    // running?"); the Commander hands tasks out and takes them back. Refers to its force by id, so the AI's
    // memory can be saved with the campaign.
    internal abstract class AiTask
    {
        public int Id;
        // The task force or flight it drives (0 for an air mission until its flight is up).
        public int MoverId;
        // Set by Execute when the task cannot be carried out at all (not merely finished).
        public bool Failed;
        // When it was handed out.
        public DateTime Since;

        public abstract string Describe(CampaignState state);

        // Give the orders the task needs now. False when it is over (done, failed, or its force is gone).
        public abstract bool Execute(AiContext context);

        // Its force still exists (else the Commander drops it).
        public virtual bool Alive(CampaignState state) => TaskForce(state) != null;

        // ((Audit M04) A plain loop: every task looks its group up every step.)
        protected TaskForce TaskForce(CampaignState state)
        {
            List<TaskForce> all = state.TaskForces;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Id == MoverId)
                    return all[i];
            return null;
        }

        // ((Audit M04: NeedsPort every step for each patrol, lane, escort and cover task, the sim's largest garbage, for an answer
        // that changes only when a ship is hit, fires or crosses a fuel line) Those tasks look at it once every PortCheckMinutes of game time
        // (StationTask's own NextCheck is older and slower): NextPortCheck, saved, default (an older save's, a new task's) at once.
        public const double PortCheckMinutes = 10;
        public DateTime NextPortCheck;

        protected bool PortCheckDue(AiContext context)
        {
            if (context.State.Now < NextPortCheck)
                return false;
            NextPortCheck = context.State.Now.AddMinutes(PortCheckMinutes);
            return true;
        }

        // NeedsPort when the look is due (PortCheckDue), else null. (A battle its group fought in makes it due at once: Battles.PortCheckNow.)
        protected string NeedsPortNow(AiContext context, TaskForce taskForce) => PortCheckDue(context) ? NeedsPort(context, taskForce) : null;

        // (M04) A group held after its retreat (CampaignAI.Update, SideAiState.RetreatRespiteHours) needs port: looked at every PortCheckMinutes
        // as at sea; a need found is due again at once, so that its task's own look (Execute, in this step) sees it too.
        public bool HeldNeedsPort(AiContext context, TaskForce taskForce)
        {
            if (!PortCheckDue(context) || NeedsPort(context, taskForce) == null)
                return false;
            NextPortCheck = default;
            return true;
        }

        // ((Audit M13: a synchronised wave of groups sent home searched every way in one step, a few hundred ms) At most HomeGoesPerStep
        // GoHome searches a step for the tasks that look by the clock (a station's, a patrol's, a return): the others wait for the next step,
        // in the tasks' order (their side's list, saved: the same every run). A landing's or a chase's end, once each, always searches (and
        // counts).
        public const int HomeGoesPerStep = 2;

        protected static bool HomeSearchWaits(AiContext context) => context.HomeGoesAt == context.State.Now && context.HomeGoes >= HomeGoesPerStep;

        // Out of port if in it; true when at sea.
        protected static bool ToSea(AiContext context, TaskForce taskForce) => taskForce.AtSea || context.Orders.Sortie(taskForce) == null;

        // To a naval base of its side it can reach by sea (false if none): of the PortChoices nearest, the one best able to
        // make good what it lacks (0.19: by the stocks there and the convoys coming in, PortCover), less a
        // PortDetourNm-th for each nm of the way (a port 750 nm further must cover half as much again).
        public const int PortChoices = 6;
        public const double PortDetourNm = 1500;

        // (0.22) A group with a carrier short of aircraft (WingShort) goes to a depot of its side, where they are
        // replaced ((Rework P2) a supplied one, CarrierWings.RefillsAt: the game master's refill); none: as any group. (0.22 R4: a carrier that can't reach a depot, lost or too
        // dangerous, can go to another depot) The depot whose way costs
        // least by its length and danger (DepotFor: RouteDanger, a lost one never: its side's only); every way past
        // RouteDanger.Gauntlet: none, it goes home to a safe port of its own as any group, its magazine refilled there. Any group
        // home weighs the danger too, lighter (HomeWays).
        protected static bool GoHome(AiContext context, TaskForce taskForce)
        {
            CampaignState state = context.State;
            // ((M13) Counted for HomeSearchWaits.)
            if (context.HomeGoesAt != state.Now)
            {
                context.HomeGoesAt = state.Now;
                context.HomeGoes = 0;
            }
            context.HomeGoes++;
            if (WantsDepot(context, taskForce))
                foreach (RouteDanger.Way way in DepotWays(context, taskForce).Where(w => w.Threat < RouteDanger.Gauntlet).OrderBy(w => w.Cost).Take(3))
                    if (context.Orders.SetCourse(taskForce, state.Position(way.Port), append: false) == null && taskForce.DestinationPortId == way.Port.id)
                        return true;
            // (0.22 R4) A patrol group to its own base, the port it sailed from, a minor port too: it keeps near home
            // (Commander.CoastalPatrols); else as any group.
            if (PatrolGroup(state, context.Catalog, taskForce) && taskForce.SailedFrom is string home && state.OwnerOf(home) == taskForce.SideId
                && state.Base(home) is BaseDefinition port && port.kind != BaseKind.AirBase
                && context.Orders.SetCourse(taskForce, state.Position(port), append: false) == null && taskForce.DestinationPortId == home)
                return true;
            foreach (RouteDanger.Way way in HomeWays(context, taskForce).Take(3))
            {
                if (context.Orders.SetCourse(taskForce, state.Position(way.Port), append: false) == null && taskForce.DestinationPortId != null)
                    return true;
            }
            return false;
        }

        // (0.22 R4) A group with a carrier short of its wing that can be refilled, with a depot of its side left. ((Rework P2) Refilled
        // by the game master, not paid for: a supplied depot of its side, CarrierWings.CanRefillWing.)
        public static bool WantsDepot(AiContext context, TaskForce taskForce) =>
            WingShort(context.Catalog, taskForce) && CarrierWings.CanRefillWing(context.State, context.Catalog, taskForce);

        // Its side's depots (lost ones aren't: IsDepot, its owner; (Rework P2) nor starved ones: CarrierWings.RefillsAt), weighed by their
        // way's length and danger (RouteDanger.DepotWeight).
        // (0.22 R4) `beatCost`: only those whose straight line is under RouteDanger.RerouteShare of it (Commander.Reroute: no other
        // could be worth turning for); `except`: not that one (the way it is on).
        public static List<RouteDanger.Way> DepotWays(AiContext context, TaskForce taskForce, double beatCost = double.MaxValue, string except = null)
        {
            CampaignState state = context.State;
            return RouteDanger.Weigh(context, taskForce, state.Definition.bases.Where(b => CarrierWings.RefillsAt(state, b, taskForce.SideId) && b.id != except
                                                                                            && GeoPoint.DistanceNm(taskForce.Position, state.Position(b)) < RouteDanger.RerouteShare * beatCost),
                                     RouteDanger.DepotWeight);
        }

        // The depot a group with a carrier short of its wing sails for, else null (none, or every way past RouteDanger.Gauntlet).
        public static BaseDefinition DepotFor(AiContext context, TaskForce taskForce) =>
            WantsDepot(context, taskForce) ? DepotWays(context, taskForce).Where(w => w.Threat < RouteDanger.Gauntlet).OrderBy(w => w.Cost).FirstOrDefault()?.Port : null;

        // Its naval bases a group may go home to, best first: of the PortChoices nearest, the one best able to make good what it
        // lacks (PortCover), less a PortDetourNm-th for each nm of its way's cost (its length × (1 + RouteDanger.HomeWeight ×
        // threat), 0.22 R4: a port 750 nm further, or as far again by danger, must cover half as much again). Each way is a sea route
        // searched, so: a port that couldn't beat the best found so far even making good all it lacks by a way as short as the
        // straight line isn't looked at, and HomeSearches at most are (the nearest first). `beatCost`, `except`: as DepotWays'.
        public const int HomeSearches = 3;

        public static List<RouteDanger.Way> HomeWays(AiContext context, TaskForce taskForce, double beatCost = double.MaxValue, string except = null)
        {
            CampaignState state = context.State;
            var ways = new List<(RouteDanger.Way Way, double Score)>();
            double best = double.MinValue;
            int searched = 0;
            foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == taskForce.SideId && b.id != except)
                         .OrderBy(b => GeoPoint.DistanceNm(taskForce.Position, state.Position(b))).Take(PortChoices))
            {
                double straight = GeoPoint.DistanceNm(taskForce.Position, state.Position(b));
                if (searched >= HomeSearches || straight >= RouteDanger.RerouteShare * beatCost || 1 - straight / PortDetourNm < best)
                    continue;
                searched++;
                if (!(RouteDanger.Weigh(context, taskForce, new[] { b }, RouteDanger.HomeWeight).FirstOrDefault() is RouteDanger.Way way))
                    continue;
                double score = PortCover(state, context.Catalog, taskForce, b) - way.Cost / PortDetourNm;
                best = Math.Max(best, score);
                ways.Add((way, score));
            }
            return ways.OrderByDescending(w => w.Score).Select(w => w.Way).ToList();
        }

        // (0.22 R4) A patrol group (Commander.KindOf's rule, the doctrine's): it keeps near its base.
        public static bool PatrolGroup(CampaignState state, IUnitCatalog catalog, TaskForce taskForce) =>
            Commander.KindOf(state, catalog, taskForce) == Commander.GroupKind.Patrol;

        // (0.22: red's carriers stayed hollow) A carrier of the group with WingShortShare or more of its whole
        // wing lost: it wants a depot (NeedsPort, GoHome, Commander.Home).
        public const double WingShortShare = 0.3;

        // ((Audit M04) A plain loop: NeedsPort's path, a group without a carrier allocates nothing.)
        public static bool WingShort(IUnitCatalog catalog, TaskForce taskForce)
        {
            foreach (Hull s in taskForce.Ships)
                if (s.Wing != null && catalog.Ship(s.UnitIni) is ShipSpec spec && CarrierWings.Tracked(spec, s)
                    && CarrierWings.Missing(spec, s) >= WingShortShare * CarrierWings.Full(spec, s).Sum(g => g.Count))
                    return true;
            return false;
        }

        // How much of what a group lacks a base can give it (0 to 1): the mean, over its ship fuel and each class of weapon it
        // is short of, of the share the base's stock and the convoys on their way there (their merchants still afloat) make
        // good; 1 when it lacks nothing (it comes in for repairs, or after long at sea).
        public static double PortCover(CampaignState state, IUnitCatalog catalog, TaskForce taskForce, BaseDefinition b)
        {
            var need = new BaseStock();
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = catalog.Ship(ship.UnitIni);
                if (!spec.Nuclear && spec.FuelT > 0)
                    need.ShipFuelT += (1 - ship.Fuel) * spec.FuelT;
                foreach (var entry in Logistics.FullLoad(spec, ship))
                    if (entry.Value > Logistics.Aboard(ship, entry.Key) && SupplyClasses.KeyFor(catalog, entry.Key) is string key)
                        need.Add(key, entry.Value - Logistics.Aboard(ship, entry.Key));
            }
            // (0.22: a carrier short of magazine chose a port that couldn't refill it) Its carriers' magazines.
            foreach (Hull ship in taskForce.Ships)
                need.Add(CarrierWings.Needs(catalog, catalog.Ship(ship.UnitIni), ship));
            BaseStock have = state.StockOf(b.id).Copy();
            foreach (TaskForce convoy in state.TaskForces.Where(t => t.Convoy?.Phase == ConvoyPhase.Outbound && t.Convoy.ToBaseId == b.id && t.SideId == taskForce.SideId))
                have.Add(convoy.Convoy.Cargo, convoy.Convoy.Surviving(convoy));
            List<double> shares = need.Ammo.Where(n => n.Value > 0).Select(n => Math.Min(1.0, (double)have.AmmoOf(n.Key) / n.Value)).ToList();
            if (need.ShipFuelT >= 1)
                shares.Add(Math.Min(1, have.ShipFuelT / need.ShipFuelT));
            return shares.Count == 0 ? 1 : shares.Average();
        }

        // A group at sea stays out for several missions (0.17: it came home as soon as one was over); it goes back to
        // port only when it needs to: fuel under PortFuel (the reserve to get home on; a mission is only given to a group
        // that can sail there and back on what it has: Commander.CanReach), its missiles, torpedoes and the like under
        // PortWeapons (the mean share left of its armed ships, AutoResolve.ArmedShare), a ship damaged over PortDamage, or
        // MaxSeaDays at sea since it sailed (NuclearSeaDays for a group all nuclear-powered, 0.19: a submarine on a far lane,
        // a lone nuclear cruiser; a group in port has none: SeaDaysLeft). Why, or null.
        public const double PortFuel = 0.3, PortWeapons = 0.35, PortDamage = 0.3, MaxSeaDays = 10, NuclearSeaDays = 30;

        public static string NeedsPort(AiContext context, TaskForce taskForce) => NeedsPort(context.State, context.Catalog, taskForce);

        // ((Rework F4) `fuel`, `weapons`, `damage`: another commander's thresholds (the player's commanders' traits, AI/CommanderTraits.PortLevels:
        // a Logistician's half fuel, a Cautious one's light damage); the side AI's are the defaults.)
        public static string NeedsPort(CampaignState state, IUnitCatalog catalog, TaskForce taskForce, double fuel = PortFuel, double weapons = PortWeapons, double damage = PortDamage)
        {
            if (taskForce.Ships.Count == 0)
                return null;
            if (Logistics.FuelLevel(taskForce) < fuel)
                return "low on fuel";
            // ((Audit M04) Plain loops, the same sums in the same order.)
            double armedSum = 0;
            int armed = 0;
            bool damaged = false;
            foreach (Hull s in taskForce.Ships)
            {
                ShipSpec spec = catalog.Ship(s.UnitIni);
                if (!spec.Unarmed)
                {
                    armedSum += AutoResolve.ArmedShare(catalog, spec, s);
                    armed++;
                }
                damaged |= s.Damage > damage;
            }
            if (armed > 0 && armedSum / armed < weapons)
                return "low on weapons";
            if (damaged)
                return "damaged";
            // (0.22) A carrier with under PortWing of its magazine (its points or any accountable category, e.g. a
            // Kiev's torpedoes) goes home to refill it, to a port that can (PortCover counts it); one with WingShortShare of its
            // wing lost, to a depot (GoHome; in port elsewhere, Commander.Home sends it on).
            // ((Audit M04) In its own method (WingReason), looked at only for a group with an air wing: its lambdas cost every call
            // a closure before, carrier or not.)
            bool wing = false;
            foreach (Hull s in taskForce.Ships)
                wing |= s.Wing != null;
            if (wing && WingReason(state, catalog, taskForce) is string why)
                return why;
            if (SeaDaysLeft(state, catalog, taskForce) < 0)
                return "long at sea";
            return null;
        }

        // NeedsPort's reasons for a group with an air wing, or null.
        private static string WingReason(CampaignState state, IUnitCatalog catalog, TaskForce taskForce)
        {
            // (Only where it can be refilled: in port, that port's stock; at sea, a naval base of its side holding any of it. Else
            // it would wait in a port that can't, or sail back and forth.)
            bool Refillable(ShipSpec spec, Hull s) => taskForce.AtSea
                ? state.Definition.bases.Any(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == taskForce.SideId && CarrierWings.CanRefillFrom(catalog, spec, s, state.StockOf(b.id)))
                : CarrierWings.CanRefillFrom(catalog, spec, s, state.StockOf(taskForce.PortId));
            if (taskForce.Ships.Any(s => s.Wing != null && catalog.Ship(s.UnitIni) is ShipSpec spec && CarrierWings.Tracked(spec, s)
                                         && CarrierWings.MagazineLowest(spec, s) < PortWing && Refillable(spec, s)))
                return "its air wing's magazine low";
            // (Not at a depot already: there it is made whole, and may sail meanwhile; nor with no depot left to go to; nor,
            // while it can't be refilled: it shuttled between the depot and the sea. (Rework P2) Refilled by the game
            // master at a supplied depot, not paid for: CarrierWings.CanRefillWing.)
            if (WingShort(catalog, taskForce) && CarrierWings.CanRefillWing(state, catalog, taskForce) && (taskForce.AtSea || !state.IsDepot(state.Base(taskForce.PortId))))
                return WingShortReason;
            return null;
        }

        public const double PortWing = 0.25;
        // (0.25, audit F03) NeedsPort's reason for a carrier short of its wing: made whole at a depot only (a group in port elsewhere
        // doesn't wait for it: ReadyToSail; Commander.Home sends it to a depot).
        public const string WingShortReason = "its air wing short";

        // (0.25, audit F03, F25: a standing patrol and a landing's escorts sailed out of port as they were, empty or damaged) A group in
        // port ready to sail on a mission: it needs no port (NeedsPort; its carrier's wing aside, made whole at a depot only), and is
        // refuelled, rearmed and repaired, or has waited LaneTask.FullWaitHours there for what its port can't give (a port short of
        // something it has enough of doesn't hold it for good). The wait counts from when it came in, or from `since` if later (a
        // group long in port newly given a patrol is given its time too).
        // ((Audit M04) Looked at every step for a patrol waiting in port (PatrolTask: it sails at the step it is ready), so in plain
        // loops: a group without a carrier allocates nothing.)
        public static bool ReadyToSail(AiContext context, TaskForce taskForce, DateTime since = default)
        {
            // (A ship of it in refit (Sim/Refits; only ever a player's group, delegated): not ready, however long it has waited.)
            if (Refits.Busy(taskForce))
                return false;
            if (!(NeedsPort(context, taskForce) is null or WingShortReason))
                return false;
            bool full = true;
            foreach (Hull ship in taskForce.Ships)
                if (!context.Logistics.IsFull(ship))
                {
                    full = false;
                    break;
                }
            return full && context.Logistics.HoursToRepair(taskForce) <= 0 || WaitedInPort(context, taskForce, since);
        }

        // In port LaneTask.FullWaitHours since it came in, or since `since` if later.
        public static bool WaitedInPort(AiContext context, TaskForce taskForce, DateTime since = default) =>
            (context.State.Now - (since > taskForce.InPortSince ? since : taskForce.InPortSince)).TotalHours >= LaneTask.FullWaitHours;

        // (0.25, the F03 and F25 fixes: a group that needed port waited for good in one whose stock of what it
        // lacked was empty) Whether the port a group is in will make good what it needs port for: its stock and the convoys on their way
        // there cover all it lacks (PortCover), and its repairs are done there within `repairHours` (by default: any time at a naval
        // base, the best there is; within LaneTask.FullWaitHours more at a lesser port, where they go at a third of the pace).
        public static bool MendsHere(AiContext context, TaskForce taskForce, double repairHours = double.NaN)
        {
            if (taskForce.AtSea || !(context.State.Base(taskForce.PortId) is BaseDefinition port))
                return false;
            double limit = !double.IsNaN(repairHours) ? repairHours : port.kind == BaseKind.NavalBase ? double.PositiveInfinity : LaneTask.FullWaitHours;
            return context.Logistics.HoursToRepair(taskForce) <= limit && PortCover(context.State, context.Catalog, taskForce, port) >= 1;
        }

        // (0.25) For a group in a port that can't make good what it needs port for (MendsHere): a naval base of its
        // side that can do better, null if none (Commander.Home, PatrolTask): of its ways home (HomeWays, that port aside, best first),
        // the first whose port covers more of what it lacks (PortCover), or for repairs from a lesser port any. (Its way is weighed by
        // length and danger, not by its fuel: a group low on fuel may be sent far and limp there, as GoHome may send it.)
        public static BaseDefinition BetterPort(AiContext context, TaskForce taskForce)
        {
            CampaignState state = context.State;
            if (taskForce.AtSea || !(state.Base(taskForce.PortId) is BaseDefinition here))
                return null;
            double cover = PortCover(state, context.Catalog, taskForce, here);
            bool repairs = here.kind != BaseKind.NavalBase && taskForce.Ships.Any(s => s.Damage > PortDamage);
            return HomeWays(context, taskForce, except: here.id).Select(w => w.Port)
                .FirstOrDefault(b => repairs || PortCover(state, context.Catalog, taskForce, b) > cover);
        }

        // The days a group may yet stay at sea before it comes home for being long out (NeedsPort): all of them in port.
        public static double SeaDaysLeft(CampaignState state, IUnitCatalog catalog, TaskForce taskForce)
        {
            // ((Audit M04) A plain loop: NeedsPort's path.)
            bool nuclear = taskForce.Ships.Count > 0;
            foreach (Hull s in taskForce.Ships)
                if (!catalog.Ship(s.UnitIni).Nuclear)
                {
                    nuclear = false;
                    break;
                }
            double limit = nuclear ? NuclearSeaDays : MaxSeaDays;
            if (!taskForce.AtSea)
                return limit;
            // (SailedAt is set on sailing: Orders.Sortie; a group at sea since the campaign began counts from its start.)
            DateTime sailed = taskForce.SailedAt != default ? taskForce.SailedAt : state.Definition.start;
            return limit - (state.Now - sailed).TotalDays;
        }
    }

    // A group at sea between missions: it sails to its station (Point: where its commander wants it, worked out from
    // AnchorId, the naval base it covers: Commander.StationPoint, moved when that changes) and holds there, stopped,
    // burning no fuel, free to be given its next mission (Commander.Free), until it needs port (NeedsPort, looked at
    // every CheckMinutes); then home (if no way home can be found, it holds and tries again HomeRetryHours later). A
    // station it can't sail to (another sea, say) it holds where it is until the station moves. A way home that ends
    // short of port (the port lost) ends the task: the next plan sees to the group again.
    internal sealed class StationTask : AiTask
    {
        public const double StationNm = 30, ArrivedNm = 5, CheckMinutes = 30, HomeRetryHours = 6;

        public GeoPoint Point;
        public string AnchorId;
        public bool Homeward;
        // The station can't be sailed to: it waits where it is until moved.
        public bool Holding;
        // A depot's guard (Commander.GuardDepots, 0.19: the AI defends its depot ports heavily): its anchor stays that depot,
        // and the front's other work (blockades, approaches, scouting, forward basing) leaves it be.
        public bool Guard;
        public DateTime NextCheck;
        // ((Rework P4, D1: a weakened one falls back under the fighters of its nearest base and waits there) A known group of the
        // game master's, weakened, falling back within Commander.DefendingNm of its nearest base under its fighters (Commander.KnownGroups):
        // not a filler (Rhythm.Filler: a use) and not free (Commander.Free) until he holds nothing on it or Until passes; then home. False and
        // default in an older save: a station as before.
        public bool FallBack;
        public DateTime Until;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: {(Homeward ? "returning to base" : Guard ? $"guarding {state.Base(AnchorId)?.name}" : FallBack ? "falling back under its fighters" : "on station")}";

        // A new station: sailed to from where it is.
        public void MoveTo(GeoPoint point, TaskForce taskForce)
        {
            Point = point;
            Holding = false;
            taskForce.Route.Clear();
            taskForce.DestinationPortId = null;
        }

        public override bool Execute(AiContext context)
        {
            TaskForce taskForce = TaskForce(context.State);
            if (taskForce == null || !taskForce.AtSea)
                return false;
            if (Homeward)
                return taskForce.Route.Count > 0;
            if (context.State.Now >= NextCheck)
            {
                bool needs = NeedsPort(context, taskForce) != null;
                // ((Audit M13) Its way home searched when this step's searches allow: else looked at again next step.)
                if (!needs || !HomeSearchWaits(context))
                {
                    NextCheck = context.State.Now.AddMinutes(CheckMinutes);
                    if (needs)
                    {
                        if (GoHome(context, taskForce))
                        {
                            Homeward = true;
                            return true;
                        }
                        NextCheck = context.State.Now.AddHours(HomeRetryHours);
                    }
                }
            }
            if (taskForce.Route.Count > 0 || Holding || GeoPoint.DistanceNm(taskForce.Position, Point) <= ArrivedNm)
                return true;
            Holding = context.Orders.SetCourse(taskForce, Point, append: false) != null;
            taskForce.DestinationPortId = null;
            return true;
        }

        public static bool NearPort(CampaignState state, string sideId, GeoPoint point) =>
            state.Definition.bases.Any(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == sideId
                                            && GeoPoint.DistanceNm(state.Position(b), point) <= Orders.PortSnapNm + 5);
    }

    // Sail a loop of points (a standing order from campaign.json): out of port, round the points, again. Once it needs
    // port (NeedsPort: fuel, weapons, damage, its carrier's wing, long at sea) it goes home (GoHome), waits there until
    // ready, and sails again.
    // (0.25, audit F03: a missile cruiser group kept circling with empty launchers and half its hulls damaged until its fuel ran
    // low, a lone nuclear boat that had fired all its torpedoes stayed out for good, and a patrol given in port sailed at once
    // with empty magazines) At sea, home for any of NeedsPort's reasons (the other at-sea tasks' rule), not fuel alone (ResupplyFuel
    // is PortFuel, NeedsPort's first); with no way home, it patrols on and looks again HomeRetryHours later (StationTask's). In port
    // (resupplying or newly given the patrol: Commander.StandingPatrol, AssignStandingPatrols, RefillPatrols), it sails once ready
    // (ReadyToSail: needing no port, as any group in port is given no mission then, Commander.CanReach; and full and repaired, or
    // LaneTask.FullWaitHours there); past that wait in a port that can't make good what it needs port for (MendsHere), it sails for
    // one that can do better (BetterPort), else as it is, and then looks for a port again FullWaitHours later.
    internal sealed class PatrolTask : AiTask
    {
        public const double ResupplyFuel = PortFuel;

        public readonly List<GeoPoint> Points = new List<GeoPoint>();
        public bool Resupplying;
        // (0.25, audit F03) Its next look for a way home, after one found none (default in an older save: at once).
        public DateTime NextHomeTry;

        public override string Describe(CampaignState state) =>
            $"{TaskForce(state)?.Name}: patrol ({Points.Count} points){(Resupplying ? ", resupplying" : "")}";

        public override bool Execute(AiContext context)
        {
            TaskForce taskForce = TaskForce(context.State);
            if (taskForce == null)
                return false;
            if (!taskForce.AtSea)
            {
                // (The F03 fix: one whose port can never make it good waited there for good) Past its wait, in a
                // port that can't make good what it needs port for (MendsHere): it sails for a port that can do better (BetterPort, as
                // Commander.Home's; this runs at the step its wait ended, before the hourly round could),
                // resupplying there; with none, it sails as it is, and looks for a port again only FullWaitHours later.
                // ((Audit M04) Not gated by PortCheckMinutes as at sea: the wait's end is acted on at its step, above.)
                bool ready = ReadyToSail(context, taskForce, Since);
                bool shortHanded = !ready && !Refits.Busy(taskForce) && WaitedInPort(context, taskForce, Since) && !MendsHere(context, taskForce);
                if (!ready && !shortHanded)
                    return true;
                BaseDefinition better = shortHanded ? BetterPort(context, taskForce) : null;
                Resupplying = false;
                if (context.Orders.Sortie(taskForce) != null)
                    return true;
                if (better != null && context.Orders.SetCourse(taskForce, context.State.Position(better), append: false) == null && taskForce.DestinationPortId == better.id)
                {
                    Resupplying = true;
                    return true;
                }
                if (shortHanded)
                    NextHomeTry = context.State.Now.AddHours(LaneTask.FullWaitHours);
                // ((M04) Just sailed: its look at sea below in this step, as ever.)
                NextPortCheck = default;
            }
            // ((Audit M04, M13) NeedsPort every PortCheckMinutes; its way home searched when this step's searches allow, else
            // looked at again next step.)
            if (!Resupplying && context.State.Now >= NextHomeTry && NeedsPortNow(context, taskForce) != null)
            {
                if (HomeSearchWaits(context))
                    NextPortCheck = default;
                else if (GoHome(context, taskForce))
                {
                    Resupplying = true;
                    return true;
                }
                else
                    NextHomeTry = context.State.Now.AddHours(StationTask.HomeRetryHours);
            }
            if (Resupplying)
            {
                // On its way in; a way that ended short of the port (lost to the enemy) is tried again.
                if (taskForce.Route.Count == 0)
                    Resupplying = false;
                return true;
            }
            if (taskForce.Route.Count > 0)
                return true;
            foreach (GeoPoint point in Points)
                context.Orders.SetCourse(taskForce, point, append: true);
            if (taskForce.Route.Count == 0)
            {
                // Unreachable points: give up (retrying would search sea routes every step).
                context.State.Tell(taskForce.SideId, $"{taskForce.Name}: patrol has no sea route; holding.", MessageKind.Fleet, MessageLevel.Routine);
                Failed = true;
                return false;
            }
            return true;
        }
    }

    // A group holding a box at sea: a submarine group on the enemy's supply lane (0.19, lane patrols:
    // Commander.PatrolLanes; Kind null), or (Kind) a blockade off one of his ports, the approaches of a port of ours, a
    // search for one of his submarines, a scouting sweep (Commander's front work). In port, it waits to be full (at most
    // FullWaitHours), then sails; at sea, its old course dropped, it goes back and forth along a barrier across the box
    // (Points; one point: it holds there), meeting what comes by (the battles its contacts bring), until it needs port
    // (NeedsPort) or its time is up (Until, if set); then the task is over, it goes home or on station (Commander.Home)
    // and the box is free for the next. Free for another mission meanwhile (Commander.Free), which takes it off the box.
    internal sealed class LaneTask : AiTask
    {
        public const double FullWaitHours = 48, HoldNm = 5;

        // Its lane ("depot>base", Commander.Lanes), as named, and the lane's middle.
        public string Lane, Name;
        public GeoPoint Center;
        public readonly List<GeoPoint> Points = new List<GeoPoint>();
        // Its course to the lane plotted (the one it had before dropped).
        public bool Plotted;

        // What the box is (null: a lane; Blockade, SubBlockade, Approach, Hunt, Scout, 0.22 R4 Coastal); for how long once there (Hours: a
        // search, a scouting sweep; it doesn't wait in port to be full, and its time starts on its first arrival, Until; 0:
        // until the group needs port). One that hasn't arrived within MaxTransitHours of being given is over all the same.
        public string Kind;
        public double Hours;
        public DateTime Until;
        // ((Rework P3: task forces or subs raiding a supply line stay for a bit) When its course first ran out there: on station since
        // (Rhythm.RaiderHeld). Default: not there yet (an older save's: from its next step).
        public DateTime OnStationSince;
        // ((Rework A) 12 h, 72 h before: the same transit at 6x on the map, Movement.ShipMapFactor.)
        public const double MaxTransitHours = 72 / Movement.ShipMapFactor;
        public const string Blockade = "blockade", SubBlockade = "subblockade", Approach = "approach", Hunt = "hunt", Scout = "scout";
        // (0.22 R4) A patrol group's coastal patrol off its base (Commander.CoastalPatrols): its Lane "coastal:<port>:<box>".
        public const string Coastal = "coastal";
        // (0.24.1, A4) A group put out on patrol off its port so that the AI keeps MinSortieGroups groups at sea (Commander.Sorties): Lane "sortie:<port>:<n>".
        public const string Sortie = "sortie";
        // ((Rework P6, package D) A game master's distraction's box (EnemyLandings.Distractions): a fleet demonstration's (Kind Demonstration,
        // Lane "demonstration:<its key>": a capital group showing itself off his coast, fighting only in its own defence, BattleOrders.Why), or
        // an offensive's raider or boat on his trunk (its own kinds). Distraction: on top of the everyday strength (never counted nor gated:
        // Rhythm.Attacking) and held to it (Commander.HoldsLane). False in an older save.)
        public const string Demonstration = "demonstration";
        public bool Distraction;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: " + Kind switch
        {
            Demonstration => $"showing itself off {Name}",
            Blockade or SubBlockade => $"blockading {Name}",
            Approach => $"patrolling the approaches to {Name}",
            Hunt => $"searching for {Name}",
            Scout => $"scouting {Name}",
            Coastal => $"on coastal patrol off {Name}",
            Sortie => $"on patrol off {Name}",
            // ((Rework N4) A light group raiding the enemy's trunk: Commander.RaidTrunks.)
            Commander.LaneRaid => $"raiding the enemy's {Name} lane",
            _ => $"on the {Name} lane",
        };

        public override bool Execute(AiContext context)
        {
            TaskForce taskForce = TaskForce(context.State);
            if (taskForce == null)
                return false;
            if (!taskForce.AtSea && Hours <= 0 && !taskForce.Ships.All(context.Logistics.IsFull) && (context.State.Now - Since).TotalHours < FullWaitHours)
                return true;
            if (!ToSea(context, taskForce))
                return true;
            // ((Audit M04) NeedsPort every PortCheckMinutes.)
            if (NeedsPortNow(context, taskForce) != null || Until != default && context.State.Now >= Until
                || Hours > 0 && Until == default && (context.State.Now - Since).TotalHours > MaxTransitHours)
                return false;
            bool plotted = Plotted;
            if (!Plotted)
            {
                taskForce.Route.Clear();
                taskForce.DestinationPortId = null;
                Plotted = true;
            }
            if (taskForce.Route.Count > 0)
                return true;
            // (Its course to the box run out, and it is on it: there. Its time on station starts.) ((Rhythm: a raider's 48 h hold
            // runs from reaching its station, not from its order) Not at its first step, when
            // its old course has only been dropped and none to the box plotted yet.)
            // (The player's own commanders' boxes as before: on its first step too.)
            // ((R6: nothing of the rhythm before the takeover) The step's wait only for a side the rhythm runs for
            // (Rhythm.RunsFor): every other side's boxes, the tutorial's and those before the takeover, as before.)
            bool there = (plotted || !Rhythm.RunsFor(context.State, taskForce.SideId)) && (Points.Count == 0 || Points.Any(p => GeoPoint.DistanceNm(taskForce.Position, p) <= HoldNm));
            if (there && OnStationSince == default)
                OnStationSince = context.State.Now;
            if (there && Hours > 0 && Until == default)
                Until = context.State.Now.AddHours(Hours);
            if (Points.Count == 1 && GeoPoint.DistanceNm(taskForce.Position, Points[0]) <= HoldNm)
                return true;
            // A point it has no way to (another sea) is dropped, not looked for again (0.22: off Sasebo one
            // point of a box lay in an enclosed bay; its group, on the other, plotted a leg of no length to it and searched
            // the whole ocean for the bay, every step, for days); no point left: no way there.
            foreach (GeoPoint point in Points.ToList())
                if (context.Orders.SetCourse(taskForce, point, append: true) != null)
                    Points.Remove(point);
            if (Points.Count == 0)
            {
                // No way there: given up for a while (SideAiState.GaveUpLane).
                Failed = true;
                return false;
            }
            return true;
        }
    }

    // Close with an enemy group (to fight it) or a convoy (to sink it): sail for where the side believes it is,
    // again whenever that moves ReplotNm (a tenth of the way when far) or the course runs out short of it, until the
    // target is lost (no contact), sunk, has
    // broken away from it (an avoided contact: Battles.Avoid), can't be sailed to, the task has run MaxHours or the fuel
    // is low; then home if it needs port (NeedsPort), else it stays at sea for its next mission (put on station at once:
    // CampaignAI). A chase that ran out of time, or found no way, is remembered (SideAiState.GaveUpChase): that group
    // isn't sent after that target again for ChaseRespiteHours.
    // ((Rework P1) The enemy's plan reads the truth: its target is never lost for want of a contact, only once it is in port.)
    internal sealed class InterceptTask : AiTask
    {
        // ((Rework A) MaxHours: 8 h, 48 h before: the same chase at 6x on the map, Movement.ShipMapFactor. The respite unchanged.)
        public const double ReplotNm = 20, ReplotShare = 0.1, ArrivedNm = 2, MaxHours = 48 / Movement.ShipMapFactor, ResupplyFuel = PortFuel, ChaseRespiteHours = 24;

        public int TargetId;
        public string Why;
        public GeoPoint? AimedAt;
        public bool Homeward;
        // (0.22 R4) A patrol group's leash (Commander.FarFromHome): the chase is over once its target is further than LeashNm from
        // HomeId, its base (null: none).
        public string HomeId;
        public double LeashNm;
        // ((Rework P: the defence against his landing force passes at any distance) Commander.Defend's chase of a landing force of the
        // player's heading for the side's land: never held by the rhythm's top, never counted (Rhythm.Attacking). False in an older save.
        public bool AgainstLanding;
        // ((1.0.1, game master takeover, package 1: kept) The game master's own round's defence of its bases: Commander.Defend's
        // chase of a group of his within Commander.DefendingNm of a base of the side (not a landing force heading for its land: AgainstLanding).
        // It passes the region's top and is never counted (Rhythm.Attacking, TargetOf). False in an older save and on any side the game master
        // does not own (Rhythm.OwnsSide): a chase as before.
        public bool HomeDefence;
        // ((Rework P4, B2: it becomes a chase) An ambush ahead on his route (Rhythm, B1): while WaitAt holds it sails there and
        // stops, not at him, aimed once (no re-aim by ReplotNm), with no timeout; it is a chase in every count all the same (Rhythm.Attacking,
        // TargetOf). WaitUntil: his reckoned time there plus Rhythm.AmbushOverHours. At each plan Commander.Waits makes it a plain chase (WaitAt
        // cleared, ChaseSince set) when he turns, slows, enters port or the wait runs out; never set again. MaxHours counts from ChaseSince, else
        // Since. Null and default in an older save: a plain chase as before.
        public GeoPoint? WaitAt;
        public DateTime WaitUntil, ChaseSince;
        // ((Rework P4, C2-C4: the same contact) An arm of a timed attack (Rhythm, RhythmState.Attacks; 0: none). A
        // surface arm holds, until released, a point Rhythm.HoldNm from him on its own bearing (HoldBearing, degrees off his course), moved with
        // him each plan (HoldAt, set by Commander.TimedAttacks): it sails there, not at him, re-plotted only when the point moves, with no
        // timeout. Released: when the attack let it go for the final run (a plain chase from then, MaxHours from it). 0, null and default in an
        // older save: a plain chase as before.
        public int AttackId;
        public double? HoldBearing;
        public GeoPoint? HoldAt;
        public DateTime Released;
        // ((Rework P4, D2: just outside contact) A known group shadowing him (Commander.KnownGroups): it holds a point
        // Rhythm.ShadowNm from him on its own bearing (HoldBearing, HoldAt: sailed to as a hold point, no timeout), moved each plan, until
        // ShadowUntil (Rhythm.ShadowHours from its start); counted at his group like a chase; it never opens the fight itself (Battles.EnemySees,
        // Rhythm.Shadowing) and is a raid's scout while it holds him (Commander.StrikeAt). False and default in an older save.
        public bool Shadow;
        public DateTime ShadowUntil;
        // ((Rework P4, D4: never closer than 150 nm to his nearest base) A chase of one of his cripples: over once he is within this of
        // his nearest base or of the base his route ends at, seen to at the plan (Commander.Cripples) (0: none; an older save's).
        public double StopNearHisBaseNm;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: {(Homeward ? "returning to base" : Shadow ? "shadowing the enemy" : Why)}";

        // (B2) The wait over: a plain chase from now, aimed at him at the next step.
        public void BecomeChase(CampaignState state, TaskForce taskForce)
        {
            WaitAt = null;
            ChaseSince = state.Now;
            AimedAt = null;
            if (taskForce != null && taskForce.AtSea)
            {
                taskForce.Route.Clear();
                taskForce.DestinationPortId = null;
            }
        }

        public override bool Execute(AiContext context)
        {
            CampaignState state = context.State;
            TaskForce taskForce = TaskForce(state);
            if (taskForce == null)
                return false;
            // (A way home that ended short of port, the port lost: the next plan sees to it.)
            if (Homeward)
                return taskForce.AtSea && taskForce.Route.Count > 0;
            // ((Rework P1: a chase gives up as before, and also when the target enters a port) The enemy's plan knows where the target is
            // (Knowledge.Truth: no contact to lose); a target gone into port it no longer locates (CampaignAI.Locate) and lets go as one lost.
            // The player's commanders' chases lose it with its contact, as before: no word of the port's truth.)
            GeoPoint? target = context.Locate(taskForce.SideId, TargetId);
            // (0.25, audit F24) Its target already lost: over before it leaves port (it sailed for a chase that ended in the same step).
            if (target == null && !taskForce.AtSea)
                return false;
            if (!ToSea(context, taskForce))
                return true;
            // A target that has just broken away from it (an avoided contact) is let go.
            bool evaded = state.Disengaged.Any(d => d.Quiet && d.A == TargetId && d.B == taskForce.Id);
            // ((Rework P4, B2) No timeout while it waits; the chase's MaxHours from ChaseSince once it turned to one.)
            // ((Rework P4, C3) Nor while it holds its ring; from its release once released.)
            DateTime from = Released != default ? Released : ChaseSince != default ? ChaseSince : Since;
            bool timedOut = WaitAt == null && HoldAt == null && (state.Now - from).TotalHours > MaxHours;
            if (target == null || evaded || timedOut || Logistics.FuelLevel(taskForce) < ResupplyFuel)
                return End(context, taskForce, giveUp: timedOut);
            if (HomeId != null && state.Base(HomeId) is BaseDefinition home && GeoPoint.DistanceNm(state.Position(home), target.Value) > LeashNm)
                return End(context, taskForce, giveUp: true);
            // ((Rework P4, D4) A cripple's chase over 150 nm from his base: ended at the plan (Commander.Cripples;
            // nothing per step).)
            // ((Rework P4, B2) Waiting: to its point, plotted once (AimedAt the point), then stopped there; one it can't sail to turns to a chase.)
            if (WaitAt is GeoPoint wait)
            {
                if (AimedAt is GeoPoint aimed && aimed.Lat == wait.Lat && aimed.Lon == wait.Lon)
                    return true;
                AimedAt = wait;
                if (GeoPoint.DistanceNm(taskForce.Position, wait) <= StationTask.ArrivedNm)
                    return true;
                if (context.Orders.SetCourse(taskForce, wait, append: false) == null)
                {
                    taskForce.DestinationPortId = null;
                    return true;
                }
                BecomeChase(state, taskForce);
            }
            // ((Rework P4, C3) Holding its ring: to its hold point, plotted again only when the plan moved it; there, it stops. One it can't sail
            // to is left as it is: the plan tries another bearing, or lets it go.)
            if (HoldAt is GeoPoint hold)
            {
                if (AimedAt is GeoPoint aimed && aimed.Lat == hold.Lat && aimed.Lon == hold.Lon)
                    return true;
                AimedAt = hold;
                if (GeoPoint.DistanceNm(taskForce.Position, hold) <= StationTask.ArrivedNm)
                    return true;
                if (context.Orders.SetCourse(taskForce, hold, append: false) == null)
                    taskForce.DestinationPortId = null;
                return true;
            }
            // Aimed again once the target has moved ReplotNm, or ReplotShare of the way to it if more (its bearing off some 6°:
            // 0.22: a far chase plotted its whole way again every 20 nm), its last leg turned if it can
            // be (Orders.Reaim); its course run out, again unless it is there (ArrivedNm: the contact meets it, or it is
            // lost; 0.22: a course to where it was, every step).
            double off = GeoPoint.DistanceNm(taskForce.Position, target.Value);
            if (AimedAt == null || GeoPoint.DistanceNm(AimedAt.Value, target.Value) > Math.Max(ReplotNm, ReplotShare * off)
                                || taskForce.Route.Count == 0 && off > ArrivedNm)
            {
                AimedAt = target;
                if (context.Orders.Reaim(taskForce, target.Value) != null)
                    return End(context, taskForce, giveUp: true);
            }
            return true;
        }

        // Over: home only if it needs port; else the task ends at sea where it is, the group free for its next mission.
        private bool End(AiContext context, TaskForce taskForce, bool giveUp)
        {
            if (giveUp && context.Ai != null)
                context.Ai.GaveUpChase[ChaseKey(taskForce.Id, TargetId)] = context.State.Now;
            if (NeedsPort(context, taskForce) == null)
            {
                // ((Rework P4, D1) The game master's attacking chase over at sea, its group free: its job done, seen to at the next plan.)
                if (context.Ai != null && !AgainstLanding)
                    Rhythm.MarkJobDone(context.State, context.Ai, taskForce, TargetId);
                taskForce.Route.Clear();
                taskForce.DestinationPortId = null;
                return false;
            }
            Homeward = GoHome(context, taskForce);
            return Homeward;
        }

        public static string ChaseKey(int groupId, int targetId) => $"{groupId}:{targetId}";

        // Whether this group gave up chasing this target lately.
        public static bool GaveUp(SideAiState ai, CampaignState state, int groupId, int targetId) =>
            ai.GaveUpChase.TryGetValue(ChaseKey(groupId, targetId), out DateTime when) && (state.Now - when).TotalHours < ChaseRespiteHours;
    }

    // Back to the nearest naval base (after a mission, or out of fuel or weapons), there to resupply; or to PortId (a
    // group called in to escort a landing from there: Commander.Invade; 0.22, landing ships gathering on their home front:
    // Commander.GatherLandings, out of the port they are in first).
    internal sealed class ReturnTask : AiTask
    {
        public bool Ordered;
        public string PortId;
        // ((Rework P) Sent home after a battle (Rhythm.SendHome's `away`): where the enemies it fought were, so that a way home the
        // home-waters hold turns for its navy's own harbour still heads away from them (CommanderHomeWaters.SendHome). Null: none (an older save).
        public GeoPoint? Away;
        // ((1.0.1, game master takeover, package 3: no idle stations 150 nm toward him) An idle group of a side the game master
        // owns going home with nothing to do (Commander.Home), instead of holding a station toward him: free for the share on its way (Commander.Free;
        // a submarine group not: his "1. Keep, but no extra chases"), and fighting as a station's group did if met (BattleOrders: not homeward).
        // False in an older save and on every other side.
        public bool Idle;
        // ((1.0.5, A4) A kept-safe capital group cornered by an enemy surface group (AI/AlliedCapital.KeepClear): that
        // enemy's group id. It makes for port as any group going home, and takes work again once clear of him (AlliedCapital.ClearAgain). 0
        // for every other return, and in an older save.
        public int KeptClearOf;

        public override string Describe(CampaignState state) =>
            PortId != null ? $"{TaskForce(state)?.Name}: called in to {state.Base(PortId)?.name}" : $"{TaskForce(state)?.Name}: returning to base";

        public override bool Execute(AiContext context)
        {
            TaskForce taskForce = TaskForce(context.State);
            if (taskForce == null)
                return false;
            if (!taskForce.AtSea && (Ordered || PortId == null || taskForce.PortId == PortId))
                return false;
            // (0.22: called in from a port it couldn't leave, it was called in again every round) Failed, so
            // the side waits before trying again (SideAiState.HomeFailed).
            if (!taskForce.AtSea && !ToSea(context, taskForce))
            {
                Failed = true;
                return false;
            }
            if (!Ordered)
            {
                // ((Audit M13) Its way home searched when this step's searches allow, else next step.)
                if (PortId == null && HomeSearchWaits(context))
                    return true;
                Ordered = true;
                bool going = PortId != null
                    ? context.Orders.SetCourse(taskForce, context.State.Position(context.State.Base(PortId)), append: false) == null && taskForce.DestinationPortId == PortId
                    : GoHome(context, taskForce);
                if (!going)
                {
                    Failed = true;
                    return false;
                }
            }
            return taskForce.Route.Count > 0;
        }
    }

    // A lone ship sailing to join a group of its kind in another port (Commander.SailToJoin): out of its port, to that
    // one; over once it is there (the doctrine merges it in: Commander.Organise), if it can't get there (its route ended
    // short, the port lost), or once the group it sails for has sailed or is gone (it is then free: Commander.Home).
    internal sealed class RegroupTask : AiTask
    {
        public bool Ordered;
        public string PortId;
        public int GroupId;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: sailing to join a group at {state.Base(PortId)?.name}";

        public override bool Execute(AiContext context)
        {
            TaskForce taskForce = TaskForce(context.State);
            if (taskForce == null || !taskForce.AtSea && taskForce.PortId == PortId)
                return false;
            TaskForce group = context.State.TaskForces.FirstOrDefault(t => t.Id == GroupId);
            if (group == null || group.AtSea || group.PortId != PortId || context.State.OwnerOf(PortId) != taskForce.SideId)
                return false;
            if (!Ordered)
            {
                Ordered = true;
                if (!ToSea(context, taskForce) || context.Orders.SetCourse(taskForce, context.State.Position(context.State.Base(PortId)), append: false) != null || taskForce.DestinationPortId != PortId)
                {
                    Failed = true;
                    return false;
                }
            }
            return taskForce.AtSea && taskForce.Route.Count > 0 && taskForce.DestinationPortId == PortId;
        }
    }

    internal enum AirMission
    {
        // Anti-ship strike on an enemy group.
        Strike,
        // Fighters over a point (a threatened base no interceptor can reach the raid from).
        Cap,
        // Patrol or reconnaissance aircraft sweeping an area for contacts (and submarines).
        Search,
        // Fighters scrambled at an enemy flight near its bases or groups, chasing it while it is seen
        // (InterceptLostHours).
        Intercept,
        // Fighters sweeping ahead of a strike at its target (the strike, farther back, joins the fight they start).
        Escort,
        // Fighters over one of its own groups at sea (TargetId), following it.
        Cover,
        // Aircraft flown to another field of its side (Point: the field), to be based there (0.19: forward basing).
        Ferry,
        // (0.22) A strike on an enemy base (BaseId; Point: the base): once up, flown as the player's Strike a base
        // (Missions.StrikeBase, Sim/BaseStrikes).
        StrikeBase,
        // (0.24.3: bombers need a spotter) A recon or patrol aircraft shadowing an enemy group (TargetId) from
        // Commander.SpotterOffNm out, holding it on its sensors for the raid that follows (Detection: SideIntel.Spotted); home
        // once the raid is flown, or after Commander.SpotMostHours.
        Spot,
        // ((Rework I3) A strike on an enemy rail node (RailNodeId; Point: the node): once up, flown as the player's Strike a rail
        // target (Missions.StrikeRail, Sim/BaseStrikes.Rail.cs).)
        StrikeRail,
    }

    // An air mission: aircraft armed and launched from their squadron's field, then flown at a target (the group's
    // believed position, followed while it moves; an enemy flight while it is seen; one of its own groups) or over a
    // point, or round a search leg. The flight comes home by itself at bingo fuel or with its weapons spent
    // (AirOperations); the task is over when it has landed.
    internal sealed class AirMissionTask : AiTask
    {
        public const double ReaimNm = 30, FollowReaimNm = 10, InterceptLostHours = 0.5;
        // Another target when its own is lost (0.17: several missions before home), as its commander would pick one:
        // a strike, with anti-ship weapons still aboard, an enemy surface group placed lately (within RetargetFreshNm),
        // not struck within Commander.StrikeRespiteHours nor another strike's target; an interception, with air-to-air
        // missiles aboard, an enemy flight seen within InterceptLostHours and RetargetAirNm, not another interception's.
        // Either only if it can get there and back to its field on RetargetFuelShare of its fuel. Its escorts follow it,
        // and the new target counts as struck. With its weapons spent it goes home all the same (AirOperations). (0.23)
        // Not after a battle: a strike that fought one goes home, its escorts with it (Battles.RaidsHome).
        // (0.25, audit F57: a Backfire raid whose target entered port took a convoy only a coastal radar had seen, held 110 nm off it
        // until bingo with no spotter to make the contact, and spared it real raids for a day) A strike's new target must be held by a
        // spotter of its side, as any raid's (KnownEnemy.Spotted: Commander.StrikeAt), so that the raid can make its contact, stand-off
        // or not. (The same sortie: it doesn't count as another of the day's strikes, Commander.DayAllows.)
        public const double RetargetFuelShare = 0.8, RetargetFreshNm = 30, RetargetAirNm = 150;

        // (0.24.3: a raid at stand-off range needs the spotter's contact) A strike with stand-off weapons
        // (Battles.StandOffOf: it can't fire inside their minimum range) flies only to its stand-off point: that range and Battles.StandOffMarginNm
        // off the group it holds, on the side it comes from (so, followed as the group moves, kept up to date by Execute's re-aim), and holds
        // there for a spotter to hold the group, which makes the contact (Battles.StandOffContact). Its escort flies to the same point (else it would meet the group first,
        // before the spotter). Anything else, or none aboard: the group itself.
        private GeoPoint? StandOffPoint(AiContext context, Flight flight, GeoPoint? held)
        {
            if (held == null || context.Catalog == null)
                return held;
            Flight carrier = flight;
            if (Mission == AirMission.Escort)
            {
                carrier = TargetId == 0 || context.Ai == null ? null
                    : context.Ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && t.TargetId == TargetId && t.MoverId != 0)
                        .Select(t => context.State.Flights.FirstOrDefault(f => f.Id == t.MoverId)).FirstOrDefault(f => f != null && !f.Returning);
                if (carrier == null)
                    return held;
            }
            double standOff = Battles.StandOffOf(carrier.Weapons.Where(w => w.Value > 0).Select(w => context.Catalog.Weapon(w.Key)).Where(w => w != null));
            if (standOff <= 0)
                return held;
            double away = GeoPoint.DistanceNm(held.Value, flight.Position) < 1 ? 0 : GeoPoint.BearingDeg(held.Value, flight.Position);
            return GeoPoint.Offset(held.Value, away, standOff + Battles.StandOffMarginNm);
        }

        // (0.25, audit F04: a raid's MiG-23s, armed in 15 minutes, were up 45 minutes before its Backfires, armed in 60, and met the
        // player's group alone; a stand-off raid's escort flew at the group itself, its strike not yet up to hold off with) An escort
        // (planned with its strike, Commander.StrikeAt and StrikeBases) is armed only once it would be ready no sooner than its strike:
        // while every strike it escorts (at its target; a base strike's, at its base) still arms for longer than its own ready-up time
        // (its loadout's, slower on a damaged runway: BaseStrikes.TurnaroundFactor), it waits unarmed, its aircraft kept for it
        // (Commander.Untaken). False: arm now (a strike is up, or as good as); true: wait; null: no strike left to escort (refused at its
        // field, stood down), the escort is dropped unflown.
        private bool? EscortWaits(AiContext context, Squadron squadron)
        {
            CampaignState state = context.State;
            if (context.Ai == null || context.Catalog == null)
                return false;
            List<AirMissionTask> strikes = context.Ai.Tasks.OfType<AirMissionTask>()
                .Where(t => t != this && (TargetId != 0 ? t.Mission == AirMission.Strike && t.TargetId == TargetId
                                                        : BaseId != null && t.Mission == AirMission.StrikeBase && t.BaseId == BaseId)).ToList();
            // (Its flight up and on its way, or taking off this step: its task finds it at its next look. Every one up turned home, as
            // after its battle, Battles.RaidsHome: nothing to escort.)
            if (strikes.Any(t => t.MoverId != 0 && state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight striker && !striker.Returning))
                return false;
            List<PendingFlight> arming = strikes.Where(t => t.MoverId == 0 && t.Launched)
                .Select(t => state.PendingFlights.FirstOrDefault(p => p.Id == t.PendingId)).ToList();
            if (arming.Any(p => p == null))
                return false;
            if (arming.Count == 0)
                return strikes.Any(t => !t.Launched) ? true : (bool?)null;
            LoadoutSpec loadout = context.Catalog.Aircraft(UnitIni)?.Loadout(LoadoutName);
            double readyUp = (loadout?.ReadyUpMinutes ?? 0) * BaseStrikes.TurnaroundFactor(state, squadron?.BaseId);
            return (arming.Min(p => p.ReadyAt) - state.Now).TotalMinutes > readyUp;
        }

        private KnownEnemy Retarget(AiContext context, Flight flight)
        {
            if (Mission != AirMission.Strike && Mission != AirMission.Intercept || context.Enemies == null)
                return null;
            CampaignState state = context.State;
            bool Carries(Func<WeaponSpec, bool> use) => flight.Weapons.Any(w => w.Value > 0 && use(context.Catalog.Weapon(w.Key)));
            if (Mission == AirMission.Strike ? !Carries(w => w.Asuw && w.PrimaryAsuw) : !Carries(w => w.Aaw && w.Missile))
                return null;
            if (!(Origin(state) is GeoPoint field))
                return null;
            var taken = new HashSet<int>(context.Ai?.Tasks.OfType<AirMissionTask>().Where(t => t != this && t.Mission == Mission).Select(t => t.TargetId)
                                         ?? Enumerable.Empty<int>());
            bool StruckLately(int id) => context.Ai != null && context.Ai.Struck.TryGetValue(id, out DateTime when) && (state.Now - when).TotalHours < Commander.StrikeRespiteHours;
            // ((1.0.1, game master takeover, package 5: a raid switches target) A raid of a side the game master owns
            // (Rhythm.OwnsSide) switches only to a group in a region not in Back's quiet (Rhythm.Quiet), held by a spotter (Spotted: Knowledge.
            // SpotterHolds on such a side). Every other side's raids as before.)
            bool owned = Mission == AirMission.Strike && context.Ai != null && Rhythm.OwnsSide(state, flight.SideId);
            return context.Enemies(flight.SideId)
                .Where(e => e.MoverId != TargetId && !taken.Contains(e.MoverId))
                .Where(e => !owned || !Rhythm.Quiet(state, context.Ai, Rhythm.RegionKey(state, e.Position)))
                .Where(e => Mission == AirMission.Strike
                    ? e.Kind == ContactKind.Surface && e.UncertaintyNm <= RetargetFreshNm && e.Spotted && !StruckLately(e.MoverId)
                    : e.Kind == ContactKind.Air && (state.Now - e.Seen).TotalHours <= InterceptLostHours && GeoPoint.DistanceNm(e.Position, flight.Position) <= RetargetAirNm)
                .Where(e => GeoPoint.DistanceNm(flight.Position, e.Position) + GeoPoint.DistanceNm(e.Position, field) <= flight.FuelNm * RetargetFuelShare)
                .OrderBy(e => GeoPoint.DistanceNm(e.Position, flight.Position))
                .FirstOrDefault();
        }

        public AirMission Mission;
        public int SquadronId;
        public string UnitIni, LoadoutName, Callsign;
        public int Count;
        public int TargetId;
        public GeoPoint Point;
        public int PendingId;
        public GeoPoint? AimedAt;
        public bool Launched;
        // A standing fighter patrol (0.20, Commander.StandingPatrols): relieved by another once it turns for home.
        public bool Standing;
        // A strike on a base (0.22): the base, and whether its flight has been given the strike (Missions.StrikeBase). (0.23) A base
        // strike's escort: the base too (Commander.StrikeBases), so it goes home with its strike.
        public string BaseId;
        public bool StrikeGiven;
        // ((Rework I3) A strike on the rail: the node (LandRail's id), given as a base strike is (Missions.StrikeRail). Older saves have none.)
        public string RailNodeId;
        // (0.24.3) When its flight got up (a spotter goes home after Commander.SpotLeastHours with no raid at its target).
        public DateTime UpSince;
        // ((Rework F2: a carrier's air wing is run by its task force's commander with the same air logic) A mission flown off
        // a carrier's deck (her Hull.Id; SquadronId 0) by the player's task force commander (AI/BaseCommand): armed by Sim/CarrierAir.Prepare
        // from her wing and magazine, its flight found by her hull, its origin her group's place now. 0: a field's squadron's, as before.)
        public int CarrierHullId;
        // ((Rework F2b) The player's commanders' look it flies (SideAiState.AirLooks' key: "scout:<group>", "asw:<source>"...),
        // forgotten with it at a Replan (AI/BaseCommand.Replan). Null for any other.)
        public string Look;

        public override string Describe(CampaignState state) => $"{Callsign}: {Mission} with {Count} {UnitIni}";

        public override bool Alive(CampaignState state) =>
            MoverId != 0 ? state.Flights.Any(f => f.Id == MoverId)
            : CarrierHullId != 0 ? state.TaskForces.Any(t => t.Ships.Any(h => h.Id == CarrierHullId)) : state.Squadrons.Any(s => s.Id == SquadronId);

        // ((Rework F2) A carrier flight's course never ends within AirOperations.SnapToFieldNm of her: that lands it aboard (Orders.SetCourse,
        // as the player's own course does). A point that near her (a CAP over her own group, a raid over her) is flown DeckClearNm further
        // out, on the line from her to it (to the flight, when it is over her). A field's flight's, as given.)
        public const double DeckClearNm = AirOperations.SnapToFieldNm + 5;

        // ((F2a) Nor within SnapToFieldNm of a field of ours: Orders.SetCourse refuses a carrier flight a course there (it
        // lands only aboard), and the flight stalled. Moved DeckClearNm off that field alike; a few passes, as AirOperations.ClearOfFields.)
        internal static GeoPoint DeckClear(AiContext context, Flight flight, GeoPoint aim)
        {
            // (The player's commanders' flights only: an enemy flight's course as before (no rebalancing).)
            // ((Rework P8, package C) And the game master's deck raids and spotters (CommanderDecks): carrier flights too, which never flew
            // before C; a field's enemy flight still as before.)
            if (flight.CarrierHullId == 0 || context.Air == null || !context.State.IsPlayerSide(flight.SideId) && !Rhythm.RunsFor(context.State, flight.SideId))
                return aim;
            GeoPoint Off(GeoPoint from, GeoPoint point) =>
                GeoPoint.Offset(from, GeoPoint.DistanceNm(from, point) > 1 ? GeoPoint.BearingDeg(from, point)
                    : GeoPoint.DistanceNm(from, flight.Position) > 1 ? GeoPoint.BearingDeg(from, flight.Position) : 0, DeckClearNm);
            for (int pass = 0; pass < 3; pass++)
            {
                if (context.Air.HomeOf(flight) is Home deck && deck.IsCarrier && deck.DistanceNm(aim) <= AirOperations.SnapToFieldNm + 1)
                    aim = Off(deck.Point, aim);
                else if (context.Air.FieldNear(flight.SideId, aim) is string field)
                    aim = Off(context.State.Position(context.State.Base(field)), aim);
                else
                    break;
            }
            return aim;
        }

        // ((Rework F2) Where it flies from: its squadron's field, or its carrier's group's place now; null with neither left.)
        public GeoPoint? Origin(CampaignState state)
        {
            if (CarrierHullId != 0)
                return state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == CarrierHullId))?.Position;
            return state.Squadron(SquadronId) is Squadron squadron && state.Base(squadron.BaseId) is BaseDefinition field ? state.Position(field) : (GeoPoint?)null;
        }

        public override bool Execute(AiContext context)
        {
            CampaignState state = context.State;
            // ((Rework F2) Off a carrier's deck: armed there, the escort's wait as a field's.)
            if (!Launched && CarrierHullId != 0)
            {
                Hull hull = context.Air?.Deck?.HullOf(CarrierHullId, out _);
                if (hull == null)
                    return false;
                if (Mission == AirMission.Escort)
                {
                    bool? waits = EscortWaits(context, null);
                    if (waits != false)
                        return waits == true;
                }
                PendingFlight deck = context.Air.Deck.Prepare(hull, UnitIni, LoadoutName, Count, Callsign, launchWhenReady: true, out _);
                if (deck == null)
                {
                    Failed = true;
                    return false;
                }
                deck.Commanded = true;
                PendingId = deck.Id;
                Launched = true;
                return true;
            }
            if (!Launched)
            {
                Squadron squadron = state.Squadron(SquadronId);
                if (squadron == null)
                    return false;
                // (0.24.1, B1) Planned before its field's runway went out, or in the same round: not launched (the field is asked again later).
                if (BaseStrikes.Grounded(state, squadron.BaseId))
                {
                    Failed = true;
                    return false;
                }
                // (0.25, audit F04) An escort armed only in time to go up with its strike.
                if (Mission == AirMission.Escort)
                {
                    bool? waits = EscortWaits(context, squadron);
                    if (waits != false)
                        return waits == true;
                }
                // ((Rework F2b: the commander never launches below it) One of the player's commanders' (the side AI's tasks never
                // run for his side) armed only above the reserve he keeps at its base (Sim/BaseOrders.Affords), as it was planned.
                if (state.IsPlayerSide(squadron.SideId) && context.Catalog != null && !BaseOrders.Affords(state, context.Catalog, squadron.BaseId, UnitIni, LoadoutName, Count))
                {
                    Failed = true;
                    return false;
                }
                PendingFlight pending = context.Air.Prepare(squadron, UnitIni, LoadoutName, Count, Callsign, launchWhenReady: true, out _);
                if (pending == null)
                {
                    Failed = true;
                    return false;
                }
                // ((Rework F2) One of the player's commanders': its flight takes off on its commander's mission, no "holding for orders".)
                pending.Commanded = state.IsPlayerSide(squadron.SideId);
                PendingId = pending.Id;
                Launched = true;
                return true;
            }
            if (MoverId == 0)
            {
                PendingFlight arming = state.PendingFlights.FirstOrDefault(p => p.Id == PendingId);
                if (arming != null)
                {
                    // (0.24.1, B1: a runway out stops every launch, the AI's too) Its field's runway went out while it armed: the mission
                    // is dropped, the aircraft stood down (their weapons and fuel back), and the Commander plans it again from another field.
                    if (context.Air.LaunchRefused(arming) != null)
                    {
                        context.Air.Cancel(arming);
                        return false;
                    }
                    return true;
                }
                Flight up = state.Flights.FirstOrDefault(f => (CarrierHullId != 0 ? f.CarrierHullId == CarrierHullId : f.SquadronId == SquadronId) && f.Name == Callsign);
                if (up == null)
                    return false;
                MoverId = up.Id;
                UpSince = state.Now;
            }
            Flight flight = state.Flights.FirstOrDefault(f => f.Id == MoverId);
            if (flight == null)
                return false;
            if (flight.Returning)
                return true;
            // A strike on a base: flown as the player's (Missions.StrikeBase: there, the strike, home); refused, home.
            if (Mission == AirMission.StrikeBase)
            {
                if (!StrikeGiven)
                {
                    StrikeGiven = true;
                    if (context.Missions == null || context.Missions.StrikeBase(flight, state.Base(BaseId)) != null)
                    {
                        context.Air.ReturnToBase(flight, "strike called off");
                        return true;
                    }
                }
                return flight.Mission?.Kind == MissionKind.StrikeBase || flight.Returning;
            }
            // ((Rework I3) A strike on the rail: the same, by Missions.StrikeRail.)
            if (Mission == AirMission.StrikeRail)
            {
                if (!StrikeGiven)
                {
                    StrikeGiven = true;
                    if (context.Missions == null || context.Missions.StrikeRail(flight, RailNodeId) != null)
                    {
                        context.Air.ReturnToBase(flight, "strike called off");
                        return true;
                    }
                }
                return flight.Mission?.Kind == MissionKind.StrikeRail || flight.Returning;
            }
            // (0.23: the raiders turn home after release; the audit: a stand-off strike's escort came over the field
            // alone after it) A base strike's escort goes home with its strike: once no flight of it is still up and on its way
            // (released, turned home, shot down or landed; not while it arms).
            if (Mission == AirMission.Escort && TargetId == 0 && BaseId != null && context.Ai != null
                && !context.Ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == BaseId
                                                                   && (t.MoverId == 0 || state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight striker && !striker.Returning)))
            {
                context.Air.ReturnToBase(flight, "strike released");
                return true;
            }
            // (0.23: its escorts go home with it; an escort still arming when its raid went home after its
            // battle flew at the target alone once up) A raid's escort the same: once no strike at its target is arming or up and on
            // its way (Battles.RaidsHome sends those up at once).
            if (Mission == AirMission.Escort && TargetId != 0 && context.Ai != null
                && !context.Ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == TargetId
                                                                   && (t.MoverId == 0 || state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight striker && !striker.Returning)))
            {
                context.Air.ReturnToBase(flight, Battles.RaidHomeReason);
                return true;
            }
            // (0.24.3: spotter required) A spotter goes home once its raid is flown: after SpotLeastHours up with no raid at its
            // target arming or on its way, or SpotMostHours at all.
            if (Mission == AirMission.Spot && context.Ai != null
                && ((state.Now - UpSince).TotalHours >= Commander.SpotMostHours
                    || (state.Now - UpSince).TotalHours >= Commander.SpotLeastHours
                       && !context.Ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == TargetId
                                                                           && (t.MoverId == 0 || state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight striker && !striker.Returning))))
            {
                context.Air.ReturnToBase(flight, "target spotted");
                return true;
            }
            GeoPoint? target = Mission switch
            {
                // (An escort over a base struck, 0.22: no group to follow, its point.)
                AirMission.Escort when TargetId == 0 => Point,
                AirMission.Strike or AirMission.Escort => StandOffPoint(context, flight, context.Locate(flight.SideId, TargetId)),
                AirMission.Intercept => context.LocateWithin(flight.SideId, TargetId, InterceptLostHours),
                AirMission.Cover => state.TaskForces.FirstOrDefault(t => t.Id == TargetId && t.AtSea)?.Position,
                // (0.24.3) SpotterOffNm short of where its side holds the group, on the line from the flight: out of its SAMs. ((Rework A)
                // Where its side reckons the group is now, its last fix run on along its course at its map speed (Reckon), aimed
                // again as that moves on (ReaimNm): at 6x a ship contact's last fix is 150 nm stale in an hour; it searches there, its
                // contact taken up again by its own sensors (Detection). Followed up to twice Commander.SpotterFreshHours old, game time (2 h):
                // older, its reckoning is too far run on to search.)
                AirMission.Spot => (context.Reckon?.Invoke(flight.SideId, TargetId, 2 * Commander.SpotterFreshHours) ?? context.Locate(flight.SideId, TargetId)) is GeoPoint held
                    ? GeoPoint.Offset(held, GeoPoint.DistanceNm(held, flight.Position) < 1 ? 0 : GeoPoint.BearingDeg(held, flight.Position), Commander.SpotterOffNm) : (GeoPoint?)null,
                _ => Point,
            };
            // Its target lost: a strike or an interception looks for another within reach before turning for home.
            if (target == null && Retarget(context, flight) is KnownEnemy next)
            {
                int was = TargetId;
                TargetId = next.MoverId;
                AimedAt = null;
                target = Mission == AirMission.Strike ? StandOffPoint(context, flight, next.Position) : next.Position;
                if (Mission == AirMission.Strike && context.Ai != null)
                {
                    context.Ai.Struck[next.MoverId] = state.Now;
                    // (0.25, audit F57) The aircraft holding it on a search stays on it, as for any raid (Commander.KeepSpotter).
                    Commander.KeepSpotter(state, context.Ai, next.MoverId);
                    foreach (AirMissionTask escort in context.Ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Escort && t.TargetId == was))
                    {
                        escort.TargetId = next.MoverId;
                        escort.AimedAt = null;
                    }
                }
            }
            if (target == null)
            {
                context.Air.ReturnToBase(flight, Mission == AirMission.Cover ? "group back in port" : "target lost");
                return true;
            }
            // A flight, or a group it covers, is followed closely.
            // (0.25, audit F02: a patrol over a threatened base was flown onto the base and landed as it took off; an interception near
            // a field of its landed there) Its course never means landing at a field (Orders.SetCourse, toField false: kept clear of
            // them), but a ferry's, which does. A patrol over a point (Cap) goes round it CapOrbitNm out, as the player's does
            // (Missions.Orbit), round again each time its round is done.
            double reaim = Mission is AirMission.Intercept or AirMission.Cover ? FollowReaimNm : ReaimNm;
            bool roundDone = Mission == AirMission.Cap && flight.Route.Count == 0;
            if (AimedAt == null || GeoPoint.DistanceNm(AimedAt.Value, target.Value) > reaim || roundDone)
            {
                AimedAt = target;
                if (Mission == AirMission.Cap)
                {
                    List<GeoPoint> round = Missions.Orbit(target.Value, Missions.CapOrbitNm, flight.Position);
                    for (int i = 0; i < round.Count; i++)
                        context.Orders.SetCourse(flight, DeckClear(context, flight, round[i]), append: i > 0, toField: false);
                }
                // ((F2a) A carrier flight's course refused: not taken as aimed, tried again at the next step. A field's
                // flight's as before.)
                else if (context.Orders.SetCourse(flight, DeckClear(context, flight, target.Value), append: false, toField: Mission == AirMission.Ferry) != null
                         && flight.CarrierHullId != 0 && state.IsPlayerSide(flight.SideId))
                    AimedAt = null;
                // A search flies out and sweeps a leg across its line before holding.
                if (Mission == AirMission.Search && AimedAt != null)
                {
                    double bearing = GeoPoint.BearingDeg(Origin(state) ?? flight.Position, target.Value);
                    context.Orders.SetCourse(flight, DeckClear(context, flight, GeoPoint.Offset(target.Value, bearing + 90, 150)), append: true, toField: false);
                }
            }
            return true;
        }
    }

    // An invasion (0.20): a landing group with its battalions (and its escort, joined to it) sails for an enemy port and
    // holds within Invasions.InvadeNm of it for InvadeHours: taken (Invasions.Hold). Over when taken, or its battalions
    // fall short (ships sunk) or the port is no longer the enemy's; then home.
    internal sealed class InvasionTask : AiTask
    {
        public string BaseId;
        public bool Landed, Homeward;
        // Within Invasions.InvadeNm of the port since then (null: not there now, 0.20).
        public DateTime? HoldSince;
        // Held where it is until then (an opening landing, timed to go in with another: campaign.json "invasions"); one of
        // the campaign's opening landings (the enemy's Admiralty learns of it at once).
        public DateTime NotBefore;
        public bool Opening;
        // ((R1) A give-up rule at the beach) Since when it has been within reach of the base with its
        // defences ashore standing (null: not so now), and its battles at the beach in a row that destroyed nothing there
        // (Invasions.BeachFought): it turns home at Invasions.BeachGivenUp.
        public DateTime? BeachSince;
        public int FruitlessBeaches;
        // ((0.25, Battle AI package L2) Why the battle AI turned this landing home for good in a battle (held off a strong
        // enemy past its doctrine's time, or half its landing ships lost: Battles.Apply from the battle's readback); null: it didn't. At its
        // next step it gives the beach up as a landing does at the beach (GaveUpBeach: that beach left for a while; it regroups at a port of
        // its front, Regroup, and may try again as a new landing would).
        public string TurnedBackInBattle;
        // ((Rework D1) Its failure counted in its side's war will, once: beaten off, called off or sunk (Sim/WarWill.LandingFailed). No
        // change to what it does.)
        public bool WarWillCounted;
        // ((Rework P6, package B) A game master's keyed landing: its record's key in its side's
        // SideAiState.Landings (EnemyLandings). Package I's rules switch on for it alone (Invasions.AshoreRules(TaskForce)): the battle ashore at
        // the port, no 4-hour hold, any battalions; beaten it goes home and leaves, never regroups (Keyed). Null: today's landing (an opening, an
        // older save's ready-when-able one), which keeps the approach and the hold to its end.
        public string EnemyLandingKey;
        // ((Rework P6, package C, C2) A keyed landing on a beach: its land cell (LandCell.Id) and its beach (the land by the water, Invasions.BeachOf),
        // as its record has them (EnemyLanding.CellId, BeachPoint); BaseId null then. BeachGiven: its LandBeach mission given at sea (so one the
        // missions dropped is told from one not given yet). Null, null, false in an older save and for every port landing.)
        public string CellId;
        public GeoPoint? Beach;
        public bool BeachGiven;
        // ((Rework P6, package D, D3) A game master's feint: made exactly as a landing on its decoy, it never goes in: off the port it holds and
        // waits (never the battle ashore, never the hold: Keyed, Invasions.Approaches), and its side's plan turns it home (EnemyLandings.
        // Distractions). False in an older save and on every other landing.)
        public bool Feint;

        public override string Describe(CampaignState state) =>
            CellId != null ? $"{TaskForce(state)?.Name}: landing on a beach" : $"{TaskForce(state)?.Name}: invading {state.Base(BaseId)?.name}";

        // ((P6, C2) Where it lands: its port's place, or its beach; null: neither known.)
        public GeoPoint? Goal(CampaignState state) => state.Base(BaseId) is BaseDefinition b ? state.Position(b) : Beach;

        public override bool Execute(AiContext context)
        {
            CampaignState state = context.State;
            TaskForce taskForce = TaskForce(state);
            if (taskForce == null)
            {
                // ((Rework D1) Sunk to the last ship before it landed: beaten, in its side's war will.)
                if (!Landed && context.Ai != null)
                    Sim.WarWill.LandingFailed(state, context.Ai.SideId, this, "destroyed");
                // ((P6, B3) A keyed landing sunk whole: beaten.)
                if (EnemyLandingKey != null && context.Ai != null && !Landed)
                    EnemyLandings.Settle(state, context.Ai, this, EnemyLanding.Beaten, "sunk whole");
                return false;
            }
            if (EnemyLandingKey != null)
                return Keyed(context, taskForce);
            // ((0.26, 10d F) A landing beaten in a battle (Battles.Retreat) is called off at once, Homeward, and turned back: it gives the
            // beach up and regroups here, at its next step, as one the battle AI turned back.)
            if (Homeward && TurnedBackInBattle == null)
                return taskForce.AtSea && taskForce.Route.Count > 0;
            BaseDefinition target = state.Base(BaseId);
            // (0.20: its battalions its landing ships' lift; the opening landings went in whatever they carried; now a landing
            // aborts when the AI loses its landing ships below what the invasion needs, for all AI invasions:
            // every one turns home short of them, with its side's other
            // landings on the same base counted with it, Invasions.LandingBattalions.)
            bool pointless = Landed || state.OwnerOf(BaseId) == taskForce.SideId || context.Invasions.AssaultRefused(taskForce, target, together: true) != null;
            if (pointless)
            {
                // ((Rework D1) Short of the battalions to take it now (its landing ships sunk), the base still the enemy's: beaten.)
                // (The base its side's already, another landing took it: done, nothing to count, then or if it is sunk
                // later on its way home, Commander.Plan and the group gone above.)
                if (!Landed && state.OwnerOf(BaseId) != taskForce.SideId)
                    Sim.WarWill.LandingFailed(state, taskForce.SideId, this, "beaten off");
                else
                    WarWillCounted = true;
                TurnedBackInBattle = null;
                Homeward = GoHome(context, taskForce);
                return Homeward;
            }
            // ((Package L2) Turned home in a battle by the battle AI: the beach given up, as at the beach (below).)
            if (TurnedBackInBattle != null)
            {
                string turned = TurnedBackInBattle;
                TurnedBackInBattle = null;
                // ((Rework D1) Beaten in the battle: in its side's war will.)
                Sim.WarWill.LandingFailed(state, taskForce.SideId, this, "beaten off");
                if (context.Ai != null)
                    context.Ai.GaveUpBeach[BaseId] = state.Now;
                BaseDefinition back = Regroup(context, taskForce, target);
                state.Tell(taskForce.SideId, $"{taskForce.Name} gives up the landing on {target?.name}: turned back in battle ({turned})"
                                             + (back != null ? $"; it regroups at {back.name}." : "."), MessageKind.Landing, MessageLevel.Notice, taskForce.Position, taskForce.Id);
                Homeward = back != null || GoHome(context, taskForce);
                return Homeward;
            }
            if (state.Now < NotBefore)
            {
                taskForce.Route.Clear();
                return true;
            }
            if (!ToSea(context, taskForce))
                return true;
            // Within reach of the port: it holds there; taken after Invasions.InvadeHours.
            DateTime? since = HoldSince;
            Landed = context.Invasions.Hold(taskForce, target, ref since);
            HoldSince = since;
            // (Within reach with the base's land units standing: it holds there all the same, for the battle at
            // the beach, Invasions.Approaches.)
            // (R1) At the beach (within reach, no hold yet) since when; too long there for nothing, home.
            BeachSince = !Landed && HoldSince == null && context.Invasions.InReach(taskForce, target) ? BeachSince ?? state.Now : (DateTime?)null;
            if (BeachSince != null && context.Invasions.BeachGivenUp(this, taskForce) is string why)
            {
                // (0.22 R4: instead of turning home, the landing regroups at the nearest friendly port on its
                // front, rearms and refuels there, then may try again, as a new landing would: Commander.Invade, its respite rules; this
                // beach last for a while, SideAiState.GaveUpBeach.)
                if (context.Ai != null)
                    context.Ai.GaveUpBeach[BaseId] = state.Now;
                // ((Rework D1) Called off at the beach: in its side's war will.)
                Sim.WarWill.LandingFailed(state, taskForce.SideId, this, "called off");
                BaseDefinition regroup = Regroup(context, taskForce, target);
                state.Tell(taskForce.SideId, $"{taskForce.Name} gives up the landing on {target.name}: {why}"
                                             + (regroup != null ? $"; it regroups at {regroup.name}." : "."), MessageKind.Landing, MessageLevel.Notice, taskForce.Position, taskForce.Id);
                if (state.OwnerOf(target.id) is string holder)
                    state.Tell(holder, $"The enemy landing group off {target.name} turns away: our defences ashore held.", MessageKind.Landing, MessageLevel.Notice, state.Position(target));
                Homeward = regroup != null || GoHome(context, taskForce);
                return Homeward;
            }
            if (Landed || HoldSince != null || context.Invasions.InReach(taskForce, target))
            {
                taskForce.Route.Clear();
                return true;
            }
            if (taskForce.Route.Count == 0 && context.Orders.SetCourse(taskForce, state.Position(target), append: false) != null)
            {
                Failed = true;
                return false;
            }
            return true;
        }

        // (0.22 R4) Where a landing that gave its beach up regroups: of its side's ports and naval bases on its front (its landing
        // ships' home front, AiFronts.HomeNorth), not the beach's, the RegroupChoices nearest, the one whose way costs least by its
        // length and danger (RouteDanger.HomeWeight) that it can sail to; its course set there. Null: none (it goes home as ever).
        public const int RegroupChoices = 6;

        public static BaseDefinition Regroup(AiContext context, TaskForce taskForce, BaseDefinition beach)
        {
            CampaignState state = context.State;
            bool north = AiFronts.HomeNorth(state, taskForce);
            var ways = new List<RouteDanger.Way>();
            int searched = 0;
            foreach (BaseDefinition b in state.Definition.bases
                         .Where(b => b.kind != BaseKind.AirBase && b != beach && state.OwnerOf(b.id) == taskForce.SideId && AiFronts.North(b) == north)
                         .OrderBy(b => GeoPoint.DistanceNm(taskForce.Position, state.Position(b))).Take(RegroupChoices))
            {
                // (One no way to could cost less than the best found, its straight line as long, isn't looked for.)
                if (ways.Count > 0 && GeoPoint.DistanceNm(taskForce.Position, state.Position(b)) >= ways.Min(w => w.Cost) || searched >= HomeSearches)
                    continue;
                searched++;
                ways.AddRange(RouteDanger.Weigh(context, taskForce, new[] { b }, RouteDanger.HomeWeight));
            }
            foreach (RouteDanger.Way way in ways.OrderBy(w => w.Cost))
                if (context.Orders.SetCourse(taskForce, state.Position(way.Port), append: false) == null && taskForce.DestinationPortId == way.Port.id)
                    return way.Port;
            return null;
        }

        // ((Rework P6, package B: B2, B3) A keyed landing (EnemyLandingKey), each step, every exit mapped
        // to an outcome:
        // - turned back in a battle (TurnedBackInBattle: its approach's sea battle lost, Battles.Retreat and Rhythm.AfterBattleOrders; thrown
        //   back ashore, or none of its battalions left there, Invasions.AshoreFought): beaten;
        // - its port its side's (it took it: Invasions.Take, Capture): taken, home with nothing counted; the port no longer the enemy's
        //   otherwise, or called home without a battle (Homeward): called off, home, no cost;
        // - not one battalion left aboard (its landing ships sunk: Invasions.AssaultRefused): beaten;
        // - within Invasions.InvadeNm of the port: it holds there, its route cleared, for the battle ashore (Invasions.Approaches), with no
        //   clock (Invasions.Hold is never called for it); there Invasions.BeachMostHours, or Invasions.FruitlessBeachesMost battles ashore in a
        //   row that destroyed no defender (Invasions.AshoreGivenUp): beaten;
        // - else on its course for the port (held in port until NotBefore); no way there: called off, home.
        // Beaten: -5 to its side's war will (WarWill.LandingFailed, once), its record settled (EnemyLandings.Settle), the group marked beaten
        // (RhythmState.BeatenAt) and sent home by a ReturnTask (Rhythm.SendHome, away from the port), so that it leaves once home by the cast's
        // rules (Rhythm.Leave: unseen, never while he holds anything on it). It never regroups in a port near by (Regroup is today's landings'):
        // a retry is always a new force.
        private bool Keyed(AiContext context, TaskForce taskForce)
        {
            CampaignState state = context.State;
            if (CellId != null)
                return KeyedBeach(context, taskForce);
            BaseDefinition target = state.Base(BaseId);
            if (TurnedBackInBattle != null)
                return Beaten(context, taskForce, target, $"turned back in battle ({TurnedBackInBattle})");
            string holder = target == null ? null : state.OwnerOf(target.id);
            if (Landed || holder == taskForce.SideId || holder == null || Homeward)
            {
                bool taken = Landed || holder == taskForce.SideId;
                WarWillCounted = true;
                if (context.Ai != null)
                    EnemyLandings.Settle(state, context.Ai, this, taken ? EnemyLanding.Taken : EnemyLanding.CalledOff,
                                         taken ? $"{target?.name} taken" : holder == null ? "its port no longer held" : "called home");
                SendKeyedHome(context, taskForce, target, beaten: false);
                return false;
            }
            if (context.Invasions.AssaultRefused(taskForce, target, together: true) != null)
                return Beaten(context, taskForce, target, "its battalions gone");
            if (state.Now < NotBefore)
            {
                taskForce.Route.Clear();
                return true;
            }
            if (!ToSea(context, taskForce))
                return true;
            if (context.Invasions.InReach(taskForce, target))
            {
                // ((P6, D3) A feint off its decoy (its plan turns it before, from FeintTurnNm: this only if a plan came late): it holds there, no
                // battle ashore, no give-up count.)
                if (Feint)
                {
                    taskForce.Route.Clear();
                    return true;
                }
                BeachSince ??= state.Now;
                if (context.Invasions.AshoreGivenUp(this) is string why)
                {
                    // (The holder told in the existing line of a landing that turns away from its beach.)
                    state.Tell(holder, $"The enemy landing group off {target.name} turns away: our defences ashore held.", MessageKind.Landing, MessageLevel.Notice, state.Position(target));
                    return Beaten(context, taskForce, target, why);
                }
                taskForce.Route.Clear();
                return true;
            }
            // ((Package B) Out of reach: its count of fruitless battles ashore starts again with its time off the port.)
            BeachSince = null;
            FruitlessBeaches = 0;
            if (taskForce.Route.Count == 0 && context.Orders.SetCourse(taskForce, state.Position(target), append: false) != null)
            {
                WarWillCounted = true;
                if (context.Ai != null)
                    EnemyLandings.Settle(state, context.Ai, this, EnemyLanding.CalledOff, "no way to its port");
                SendKeyedHome(context, taskForce, target, beaten: false);
                return false;
            }
            return true;
        }

        // A keyed landing beaten (Keyed): see there.
        private bool Beaten(AiContext context, TaskForce taskForce, BaseDefinition target, string why) =>
            Beaten(context, taskForce, target?.name, target != null ? context.State.Position(target) : (GeoPoint?)null, why);

        private bool Beaten(AiContext context, TaskForce taskForce, string place, GeoPoint? away, string why)
        {
            CampaignState state = context.State;
            TurnedBackInBattle = null;
            Sim.WarWill.LandingFailed(state, taskForce.SideId, this, "beaten off");
            if (context.Ai != null)
                EnemyLandings.Settle(state, context.Ai, this, EnemyLanding.Beaten, why);
            state.Tell(taskForce.SideId, $"{taskForce.Name} gives up the landing on {place}: {why}.", MessageKind.Landing, MessageLevel.Notice, taskForce.Position, taskForce.Id);
            SendKeyedHome(context, taskForce, away, beaten: true);
            return false;
        }

        // Home by a ReturnTask (Rhythm.SendHome, away from its port), this task dropped with it; `beaten`: marked so (RhythmState.BeatenAt).
        private void SendKeyedHome(AiContext context, TaskForce taskForce, BaseDefinition target, bool beaten) =>
            SendKeyedHome(context, taskForce, target != null ? context.State.Position(target) : (GeoPoint?)null, beaten);

        // ((P6, C2) `away`: its port's place or its beach. A beach landing's LandBeach mission ends with it: the missions would sail it back.)
        private void SendKeyedHome(AiContext context, TaskForce taskForce, GeoPoint? away, bool beaten)
        {
            Homeward = true;
            if (taskForce.Mission?.Kind == MissionKind.LandBeach)
                taskForce.Mission = null;
            if (context.Ai == null)
            {
                GoHome(context, taskForce);
                return;
            }
            if (beaten)
                context.Ai.Rhythm.BeatenAt[taskForce.Id] = context.State.Now;
            Rhythm.SendHome(context.State, context.Ai, taskForce, away);
        }

        // ((Rework P6, package C, C2: "ONE mechanism (a LandBeach mission with the InvasionTask yielding while unloading)") A keyed landing on a
        // beach (CellId, Beach), each step, every exit mapped to an outcome as a port's (Keyed):
        // - the beach its side's ground (its battle for it won: Invasions.BeachAshoreFought, WinBeach; FrontOutcomes.OnBeachTaken): while its
        //   LandBeach mission unloads the beachhead's stores (HoldSince: FrontOutcomes.Beachheads frees it after Invasions.BeachUnloadHours) it
        //   yields, the mission holding it off the beach; then (or driven off meanwhile) taken, home with nothing counted;
        // - turned back in a battle (thrown back ashore, never got ashore, its sea battle lost): beaten; no land war there, or called home without
        //   a battle: called off, no cost; not one battalion left aboard: beaten;
        // - held in port until NotBefore; then at sea it is given its LandBeach mission (the missions sail it to the beach and hold it within
        //   Invasions.BeachNm of it, where the battle for the beach comes: Invasions.BeachApproaches) and tracks its record only, routing nothing
        //   itself; the missions dropping it (no way there, the beach refused: Missions' LandBeachRound): called off, home;
        // - within reach of the beach, its defenders still standing: Invasions.AshoreGivenUp's limits (3 fruitless battles, 24 h there): beaten.
        private bool KeyedBeach(AiContext context, TaskForce taskForce)
        {
            CampaignState state = context.State;
            Invasions invasions = context.Invasions;
            LandFronts fronts = invasions?.Fronts;
            LandCell cell = fronts?.On == true ? fronts.Map?.Cell(CellId) : null;
            string holder = cell == null ? null : fronts.OwnerOf(cell);
            string place = $"the beach {invasions?.BeachPlace(CellId) ?? "at a beach"}";
            GroupMission m = taskForce.Mission;
            bool onIt = m?.Kind == MissionKind.LandBeach && m.CellId == CellId;
            if (holder != null && holder == taskForce.SideId && !Landed)
            {
                // ((P6 fix) The beach its side's without this landing having won it (its land war took the cell while the force was on
                // its way: no beachhead of this landing's, never in reach of the beach): called off and home, no cost, never booked taken.)
                if (!(invasions.BeachheadAt(cell, taskForce.SideId) is Beachhead head && head.LandedAt >= NotBefore) && BeachSince == null)
                {
                    WarWillCounted = true;
                    if (context.Ai != null)
                        EnemyLandings.Settle(state, context.Ai, this, EnemyLanding.CalledOff, "the beach already its side's");
                    SendKeyedHome(context, taskForce, Beach, beaten: false);
                    return false;
                }
                // (Its mission given back to unload there, or unloading: the missions see to it.)
                if (onIt && TurnedBackInBattle == null && !Homeward)
                    return true;
                Landed = true;
            }
            if (Landed)
            {
                TurnedBackInBattle = null;
                WarWillCounted = true;
                if (context.Ai != null)
                    EnemyLandings.Settle(state, context.Ai, this, EnemyLanding.Taken, $"{place} taken");
                SendKeyedHome(context, taskForce, Beach, beaten: false);
                return false;
            }
            if (TurnedBackInBattle != null)
                return Beaten(context, taskForce, place, Beach, $"turned back in battle ({TurnedBackInBattle})");
            if (holder == null || Homeward || Beach == null)
            {
                WarWillCounted = true;
                if (context.Ai != null)
                    EnemyLandings.Settle(state, context.Ai, this, EnemyLanding.CalledOff, holder == null ? "no land war there" : "called home");
                SendKeyedHome(context, taskForce, Beach, beaten: false);
                return false;
            }
            if (invasions.Battalions(taskForce) <= 0)
                return Beaten(context, taskForce, place, Beach, "its battalions gone");
            if (state.Now < NotBefore)
            {
                taskForce.Route.Clear();
                return true;
            }
            if (!ToSea(context, taskForce))
                return true;
            if (!onIt)
            {
                if (BeachGiven)
                {
                    WarWillCounted = true;
                    if (context.Ai != null)
                        EnemyLandings.Settle(state, context.Ai, this, EnemyLanding.CalledOff, "no way to its beach");
                    SendKeyedHome(context, taskForce, Beach, beaten: false);
                    return false;
                }
                taskForce.Mission = new GroupMission { Kind = MissionKind.LandBeach, CellId = CellId, Point = Beach.Value };
                taskForce.Route.Clear();
                BeachGiven = true;
                return true;
            }
            if (Sim.Invasions.InBeachReach(taskForce, Beach.Value))
            {
                BeachSince ??= state.Now;
                if (invasions.AshoreGivenUp(this) is string why)
                {
                    // (The holder told in the existing line of a landing that turns away from its beach.)
                    state.Tell(holder, $"The enemy landing group off {place} turns away: our defences ashore held.", MessageKind.Landing, MessageLevel.Notice, Beach.Value);
                    return Beaten(context, taskForce, place, Beach, why);
                }
                return true;
            }
            BeachSince = null;
            FruitlessBeaches = 0;
            return true;
        }
    }

    // Where one of the enemy's submarine groups was believed to be (0.19: the AI's "intel" on the player's subs):
    // within RadiusNm of At when learnt, and how (ocean surveillance, an agent, a radio intercept, a sighting); Hunted once
    // aircraft or ships were sent to look for it (a newer lead for the boat is hunted again).
    internal sealed class SubLead
    {
        public int MoverId;
        public GeoPoint At;
        public double RadiusNm;
        public DateTime Learnt;
        public string Source;
        public bool Hunted;
    }

    // A convoy of the side's that lost merchants in a battle (0.22): its lane (LaneOf: depot and destination) and when.
    internal sealed class ConvoyLoss
    {
        public string Lane;
        public DateTime When;
        // (0.22 R4) Where (the battle's point: RouteDanger weighs a way home by the losses near it); null in an older save.
        public GeoPoint? At;

        public static string LaneOf(Convoy convoy) => $"{convoy.FromBaseId}>{convoy.ToBaseId}";
    }

    // Aircraft of one of its standing fighter patrols shot down (0.22): the patrol's station, when, how many. Losses within
    // SameStationNm of a station are that station's.
    internal sealed class CapLoss
    {
        public const double SameStationNm = Commander.CapApartNm / 2;

        public GeoPoint At;
        public DateTime When;
        public int Aircraft;
    }

    // (0.22 R4) A field of its that sent aircraft into a contact (Sim/Battles.EnemySorties): when, and the contact.
    internal sealed class FieldSortie
    {
        public DateTime When;
        public int EngagementId;
    }

    // (0.23) Its strikes of one kind on a campaign day (Commander.DayAllows): the day, none before Earliest, how many flown.
    internal sealed class DayStrikes
    {
        public DateTime Day, Earliest;
        public int Flown;
    }

    // A warship group escorting one of its convoys (0.22: AI warships start to escort convoys if losses mount,
    // Commander.EscortConvoys): out of port, then as the player's groups escort theirs (Missions.Escort: StationNm ahead of it
    // to its port), until the convoy is in, gone or turned home, or the group needs port (then the next plan sees to it).
    internal sealed class EscortTask : AiTask
    {
        public int ConvoyId;
        // Its escort mission given (Missions.Escort): once it is over, so is the task.
        public bool Escorting;

        public override string Describe(CampaignState state) =>
            $"{TaskForce(state)?.Name}: escorting {state.TaskForces.FirstOrDefault(t => t.Id == ConvoyId)?.Name ?? "a convoy"}";

        public override bool Execute(AiContext context)
        {
            CampaignState state = context.State;
            TaskForce taskForce = TaskForce(state);
            if (taskForce == null)
                return false;
            TaskForce convoy = state.TaskForces.FirstOrDefault(t => t.Id == ConvoyId);
            bool over = convoy?.Convoy == null || !convoy.AtSea || convoy.Convoy.Phase != ConvoyPhase.Outbound
                        || Escorting && taskForce.Mission?.Kind != MissionKind.Escort || NeedsPortNow(context, taskForce) != null;
            if (over)
            {
                if (taskForce.Mission?.Kind == MissionKind.Escort)
                    taskForce.Mission = null;
                return false;
            }
            if (!ToSea(context, taskForce))
                return true;
            if (!Escorting)
            {
                if (context.Missions == null || context.Missions.Escort(taskForce, convoy) != null)
                {
                    Failed = true;
                    return false;
                }
                Escorting = true;
            }
            return true;
        }
    }

    // (Rework B2, package B: landings no longer take capital ships; a capital group covers a landing as a whole group) A capital
    // group covering one of its side's landings (Commander.Invade, when the escort the defence calls for is more than its surface and ASW
    // groups can give; an AI opening landing whose campaign.json escort holds a capital ship, StateFactory.OpeningInvasions): it keeps its
    // template, ships and name and sails with the landing as the player's groups follow another (Missions.Follow: FollowNm astern of it,
    // inside the battle AI's SupportNm and Battles.AlwaysJoinNm, so it fights beside it; a battle reads it as the landing's escort,
    // Guarded). It waits in port while the landing does, sails once the landing is at sea, and is released (the next plan sees to it, as a
    // convoy escort's: home, or a new task) once the landing is over: its InvasionTask gone, the port taken (Landed) or the landing turned
    // home (Homeward: called off, beaten, its beach given up), the landing back in port or sunk; or when it needs port itself (NeedsPort),
    // or its Follow mission was ended.
    internal sealed class CoverLandingTask : AiTask
    {
        public int LandingId;
        // Its Follow mission given (Missions.Follow): once that is over, so is the task. Sailed: the landing seen at sea (back in port: over).
        public bool Following, Sailed;

        public override string Describe(CampaignState state) =>
            $"{TaskForce(state)?.Name}: covering {state.TaskForces.FirstOrDefault(t => t.Id == LandingId)?.Name ?? "a landing"}";

        // Whether the landing `landingId` is still under way: afloat, its InvasionTask there and not over (taken: Landed; turned home: Homeward).
        public static bool LandingOn(AiContext context, int landingId) =>
            context.State.TaskForces.Any(t => t.Id == landingId) && context.Ai?.TaskOf(landingId) is InvasionTask { Landed: false, Homeward: false };

        public override bool Execute(AiContext context)
        {
            CampaignState state = context.State;
            TaskForce taskForce = TaskForce(state);
            if (taskForce == null)
                return false;
            TaskForce landing = state.TaskForces.FirstOrDefault(t => t.Id == LandingId);
            bool over = !LandingOn(context, LandingId) || Sailed && !landing.AtSea
                        || Following && taskForce.Mission?.Kind != MissionKind.Follow || NeedsPortNow(context, taskForce) != null;
            if (over)
            {
                if (taskForce.Mission?.Kind == MissionKind.Follow)
                    taskForce.Mission = null;
                return false;
            }
            // (The landing still in port: it waits with it, in that port or its own nearby.)
            if (!landing.AtSea)
                return true;
            Sailed = true;
            if (!ToSea(context, taskForce))
                return true;
            if (!Following)
            {
                if (context.Missions == null || context.Missions.Follow(taskForce, landing) != null)
                {
                    Failed = true;
                    return false;
                }
                Following = true;
            }
            return true;
        }

        // The group a task guards in a battle (BattleOrders, BattlePictures, Battles): a convoy's escort its convoy (EscortTask), a covering
        // capital group its landing; null: none.
        public static int? Guarded(AiTask task) => task is EscortTask escort ? escort.ConvoyId : task is CoverLandingTask cover ? cover.LandingId : (int?)null;
    }

    // (Rework N4: the AI reacts, cover below 50 %) A warship group of the AI's covering one of its
    // lane segments (SegmentId; Commander.LaneWatch): out of port, then as the player's groups cover a lane (Missions.CoverLane: back and
    // forth along it; in its corridor the segment counts it as a Cover lane order, Lanes.OnStation), until the commander lets it go
    // (Released: the threat gone, the segment secure again), its segment is gone, its Cover lane mission was ended, or it needs port (the
    // next plan sees to it then: home, or a new task).
    internal sealed class CoverLaneTask : AiTask
    {
        public string SegmentId;
        // Its Cover lane mission given: once that is over, so is the task. Released by the commander's lane watch.
        public bool Covering, Released;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: covering a supply lane";

        public override bool Execute(AiContext context)
        {
            CampaignState state = context.State;
            TaskForce taskForce = TaskForce(state);
            if (taskForce == null)
                return false;
            bool over = Released || context.Lanes?.Network.Segment(SegmentId) == null
                        || Covering && (taskForce.Mission?.Kind != MissionKind.CoverLane || taskForce.Mission.SegmentId != SegmentId) || NeedsPortNow(context, taskForce) != null;
            if (over)
            {
                if (taskForce.Mission?.Kind == MissionKind.CoverLane)
                    taskForce.Mission = null;
                return false;
            }
            if (!ToSea(context, taskForce))
                return true;
            if (!Covering)
            {
                if (context.Missions == null || context.Missions.CoverLane(taskForce, SegmentId) != null)
                {
                    Failed = true;
                    return false;
                }
                Covering = true;
            }
            return true;
        }
    }

    // (Rework N4) What the AI's lane watch remembers of one of its lanes (SideAiState.LaneWatch, by lane key): since when it has been cut
    // (its weakest segment under Lanes.InterdictedBelow; default: not cut), since when secure (Lanes.SecureAt or more), and when it last
    // changed its escorts or its depot, and last looked for another depot.
    internal sealed class LaneWatchRecord
    {
        public DateTime CutSince, SecureSince, EscortChanged, Rerouted, RerouteTried;
    }

    // One AI side's memory: its tasks and when it plans next.
    internal sealed class SideAiState
    {
        public string SideId;
        public DateTime NextPlan = DateTime.MinValue;
        // When it next looks at the enemy's aircraft between plans (Commander.React).
        public DateTime NextReact = DateTime.MinValue;
        // When it last looked at the enemy's rail for a strike (Commander.StrikeRail, once a game hour at most). Saved: a load mustn't move the hour.
        public DateTime RailLooked = DateTime.MinValue;
        public readonly List<AiTask> Tasks = new List<AiTask>();
        // Chases given up (out of time, or no way to the target), by group and target (InterceptTask.ChaseKey): not
        // taken up again for a while.
        public readonly Dictionary<string, DateTime> GaveUpChase = new Dictionary<string, DateTime>();
        // ((0.26, 10d F: a beaten group on station sailed straight back to it and met its winner again every 4 h) The
        // groups that retreated after a battle (Sim/Battles.Retreat), by group, when: for RetreatRespiteHours their station, patrol or box
        // isn't sailed back to (CampaignAI: they hold where they were put, unless they need port); empty in an older save.
        public readonly Dictionary<int, DateTime> Retreated = new Dictionary<int, DateTime>();
        public const double RetreatRespiteHours = 24;
        // Groups that found no way home (a ReturnTask failed), and when: held on station for a while instead.
        public readonly Dictionary<int, DateTime> HomeFailed = new Dictionary<int, DateTime>();
        // Enemy flights it tracks: where and when each was last seen, and whether it is closing on what it guards.
        public readonly Dictionary<int, (GeoPoint At, DateTime Seen)> RaidSeen = new Dictionary<int, (GeoPoint, DateTime)>();
        public readonly Dictionary<int, bool> RaidClosing = new Dictionary<int, bool>();
        // ((1.0.5, B1) The player's commanders only: the raids on a base of theirs he was told fighters went at (Commander.MeetRaidOnBase: once a
        // raid), and those he was told nobody could meet (once a raid, before any scramble line), by flight id, forgotten once the flight is
        // gone; empty in an older save.)
        public readonly HashSet<int> RaidsTold = new HashSet<int>();
        public readonly HashSet<int> RaidsUnmetTold = new HashSet<int>();
        // ((1.0.5, B2) The player's commanders only: the enemy landings on a base of theirs he was told "reinforcing <base> (against the
        // landing)" of, and those he was told nothing could reach (Commander.LandingDefenceLines), by landing group and base (Invasions.ApproachKey),
        // forgotten once the group is gone or in port; empty in an older save.)
        public readonly HashSet<string> LandingsTold = new HashSet<string>();
        public readonly HashSet<string> LandingsUnmetTold = new HashSet<string>();
        // Forces whose standing order failed (a patrol with no sea route): not given it again.
        public readonly HashSet<int> GaveUp = new HashSet<int>();
        // Lanes a boat found no way to (a LaneTask failed), by "boat:lane", and when: not sent there again for a while
        // (Commander.LaneRespiteHours).
        public readonly Dictionary<string, DateTime> GaveUpLane = new Dictionary<string, DateTime>();
        // What it has learnt of the enemy's submarines (Commander.LearnSubmarines), by boat: the latest lead of each.
        public readonly List<SubLead> SubLeads = new List<SubLead>();
        // When each squadron last flew a mission (missions are spaced), and each enemy group was last struck.
        public readonly Dictionary<int, DateTime> SquadronFlew = new Dictionary<int, DateTime>();
        public readonly Dictionary<int, DateTime> Struck = new Dictionary<int, DateTime>();
        // When it last reorganised its fleet in port, and last mounted a landing.
        public DateTime Reorganised, LastInvasion;
        // Mount a landing at the next planning round whatever the timing (the test menu's cheat).
        public bool InvadeNow;
        // Its convoys hit, by lane (0.22, Battles.Rewards: Commander.EscortConvoys escorts a lane's convoys once losses mount),
        // and its standing fighter patrols' losses, by station (Commander.StandingPatrols keeps off one for a while). The last
        // days' (Commander.Forget); empty in an older save.
        public readonly List<ConvoyLoss> ConvoyLosses = new List<ConvoyLoss>();
        public readonly List<CapLoss> CapLosses = new List<CapLoss>();
        // Since when a landing has waited in a port for the escort the defence calls for (0.22, by port: Commander.Invade).
        public readonly Dictionary<string, DateTime> EscortWait = new Dictionary<string, DateTime>();
        // ((1.0.1, game master takeover, package 5: a defence air raid near its bases, one a day per base) On a side the
        // game master owns, the campaign day (UTC date) of its last defence raid for each of its bases, by base id (Commander.StrikeAt). Empty in
        // an older save.
        public readonly Dictionary<string, DateTime> DefenceRaids = new Dictionary<string, DateTime>();
        // ((1.0.1, game master takeover, the extra rule: kept, but no extra chases; they go home or leave like other idle groups)
        // On a side the game master owns, its submarine groups sent home idle (Commander.Home: ReturnTask.Idle), by group id: free for no chase,
        // at sea or once docked (Commander.Free), until the group leaves the map (Rhythm.Leave, a quiet removal, sunk: dropped at the next plan),
        // is sent by its own arrival's pass, or is given a lane raid. Empty in an older save.
        public readonly HashSet<int> IdleBoats = new HashSet<int>();
        // (0.22) Enemy bases it struck from the air, by base id, and when (Commander.StrikeBases: each at most every
        // BaseStrikeRespiteHours); and its last strike on a base made for its own sake (not before a landing). Empty, never, in
        // an older save.
        public readonly Dictionary<string, DateTime> StruckBases = new Dictionary<string, DateTime>();
        public DateTime LastBaseStrike;
        // (Rework N5) Whether that last strike was on a supply depot (its next for its own sake then goes to fields and ports first: the two
        // take turns). False in an older save.
        public bool LastBaseStrikeDepot;
        // (0.23) Its last anti-ship raid of its own choosing (Commander.StrikeAt: not at a landing force nor a threat
        // to a depot): the next none within Commander.StrikeEveryHours. Never, in an older save.
        public DateTime LastStrike;
        // (0.23: one sortie against a convoy, one against an enemy fleet and one base strike a day) Its
        // strikes of each kind today, by kind (Commander.ConvoyStrike, FleetStrike, BaseStrike: Commander.DayAllows; not those
        // defending): the day's earliest time and how many flown. Empty in an older save (a day's record is made at its first look).
        public readonly Dictionary<string, DayStrikes> StrikesToday = new Dictionary<string, DayStrikes>();
        // (0.22) Its strikes on bases that lost aircraft (At: the base; Commander.StrikeCostly keeps off it a
        // while), and the targets of its feints, by base id, and when (their fields struck too). Empty in an older save.
        public readonly List<CapLoss> StrikeLosses = new List<CapLoss>();
        public readonly Dictionary<string, DateTime> Feints = new Dictionary<string, DateTime>();
        // (0.22 R4) When each of its groups on its way home was last weighed for the danger on its way (Commander.Reroute), and the
        // bases whose beach a landing of its gave up, and when (Invasions.BeachRespiteDays: its next landing's target only if
        // there is no other). Empty in an older save.
        public readonly Dictionary<int, DateTime> Rerouted = new Dictionary<int, DateTime>();
        // (0.22 R4) The threat on each of its homeward groups' ways at its last look, the least since (Commander.Reroute).
        public readonly Dictionary<int, double> RouteThreat = new Dictionary<int, double>();
        // (0.22 R4) Its fields' last sorties into a contact, by field (Battles.EnemySorties: one contact each SortieRespiteHours).
        public readonly Dictionary<string, FieldSortie> FieldSorties = new Dictionary<string, FieldSortie>();
        public readonly Dictionary<string, DateTime> GaveUpBeach = new Dictionary<string, DateTime>();
        // (0.22 R4b, the losing experiment) The enemy's bases its landings took (Invasions.Capture): lost again, they are its lost
        // ports too (Commander.Lost), retaken first. Its groups covered by fighters, and when (Commander.Cover: once each
        // CoverRespiteHours). Its squadrons' air missions refused at their field (no aircraft, short of stocks: AirOperations.Prepare),
        // by "squadron:mission", and when (Commander.Launch: not asked again for AirRefusedHours). Empty in an older save.
        public readonly HashSet<string> Conquered = new HashSet<string>();
        public readonly Dictionary<int, DateTime> Covered = new Dictionary<int, DateTime>();
        public readonly Dictionary<string, DateTime> AirRefused = new Dictionary<string, DateTime>();
        // (0.22 R4b) Targets its landings were called back from, by base id, and the lost port that called each back
        // (Commander.Recall, Forsaken): not landed on again while that port stays lost and in reach. Empty in an older save.
        public readonly Dictionary<string, string> Recalled = new Dictionary<string, string>();
        // (0.25, audit F55) The supply priorities it sets on its bases (Commander.Prioritise), by base id: read for the bases it holds
        // (CampaignState.PriorityOf), the player's own kept apart. Empty in an older save (set again at its next round).
        public readonly Dictionary<string, SupplyPriority> SupplyPriorities = new Dictionary<string, SupplyPriority>();
        // (Rework B1: a port forming a new group avoids the template used for the last group formed there) The
        // template of the last group it formed in each port, by port id (CommanderGroups.Gather, GroupTemplates.FormAtStart). Empty in an
        // older save.
        public readonly Dictionary<string, string> LastTemplate = new Dictionary<string, string>();
        // (Rework N4) Its lane watch (Commander.LaneWatch): each of its lanes' record, by lane key ("depot>base"); its segments let go by a
        // cover, by segment id, and when (not covered again for Commander.LaneCoverRespiteHours unless cut). Empty in an older save.
        public readonly Dictionary<string, LaneWatchRecord> LaneWatch = new Dictionary<string, LaneWatchRecord>();
        public readonly Dictionary<string, DateTime> CoverReleased = new Dictionary<string, DateTime>();
        // Since when its side's strain has been red (default: it isn't), and when it bought merchant tonnage within
        // Commander.LaneBudgetDays (Commander.BuyTonnage). Empty in an older save.
        public DateTime StrainRedSince;
        public readonly List<DateTime> TonnageBought = new List<DateTime>();
        // ((Rework F2) The player's commanders only (CommandTree.Memory): their air looks, by key ("recon:<source>", "asw:<source>"
        // for a base's or a carrier's own searches, "scout:<group>", "screen:<group>", "aew:<group>" for the support of our groups at sea:
        // AI/BaseCommand), and when each was last flown. Empty in an older save and on the enemy's.)
        public readonly Dictionary<string, DateTime> AirLooks = new Dictionary<string, DateTime>();
        // ((Rework P2) The game master's (AI/Cast), an enemy side's only. CastThrough: the plan round it last ran at (a step run
        // again after a failure adds nothing twice). TakenOver: since when it runs for the side (its opening landings in, or at once with none),
        // and the side's strength then (Commander's measure summed over its groups, convoys left out: F7's readout only; no starting
        // total, anywhere: no rule reads it).
        // Arrivals: those decided ahead, saved so a reload replays them (placed ones kept Cast.PlacedKeepHours, their group's id set). Squadrons:
        // each one's strength and type as the game master first found it, its field's last loss and the aircraft given back there today
        // (Cast.AircraftBack). ArrivalsMade: the arrivals' own numbering. Empty or default in a save from before: it starts from what it finds.)
        public DateTime CastThrough;
        public bool TakenOver;
        public DateTime TakeoverAt;
        public double TakeoverStrength;
        // (Its bases whose lanes read red at the takeover: their lanes don't starve them, only their fuel does (Cast.Starved).
        // Null until kept: at the takeover, or at the first round of a save from before.)
        public List<string> LanesRedAtTakeover;
        public readonly List<Arrival> Arrivals = new List<Arrival>();
        public int ArrivalsMade;
        // ((P9) The arrivals drawn at his own command in Career, counted apart (Cast.Decide's `his`): their seeds are
        // numbered by this count, never by ArrivalsMade. 0 in an older save: his count starts there.)
        public int HisArrivalsMade;
        // ((1.0.1, game master takeover, package 2, M2, the near battle's guard) The lane raiders drawn (ArrivalPurpose.Lane), counted
        // apart as his command's are: their seeds numbered by this count and their ids below 0 (-1, -2, ...), so a lane raider never shifts which
        // group any other arrival of the side draws. 0 in an older save.)
        public int LaneArrivalsMade;
        public readonly Dictionary<int, SquadronRecord> Squadrons = new Dictionary<int, SquadronRecord>();
        public readonly Dictionary<string, DateTime> FieldLostAt = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, FieldBackDay> FieldBack = new Dictionary<string, FieldBackDay>();
        // ((Rework P3) The game master's rhythm's (AI/Rhythm): its numbers by sea region, Back's quiet, its peaks. An enemy side's
        // only; default in a save from before.)
        public RhythmState Rhythm = new RhythmState();
        // ((Rework P6, package B) Its game master's landings, each decided once and saved (EnemyLanding: its key, target, port, size, warned
        // roll, first contact, outcome), the open one and those settled. Empty in an older save.)
        public readonly List<EnemyLanding> Landings = new List<EnemyLanding>();
        // ((Rework P6, A1) Where it stands in its campaign's list of big landings (LandingListState); empty in an older save.)
        public LandingListState LandingList = new LandingListState();
        // ((Rework P6, package D) Its game master's distractions (EnemyLanding of the kinds SmallLanding, Feint, Offensive, Demonstration), each
        // decided once and saved, apart from the big landings (their own keys, so the list's records and rolls never shift for them): at most
        // one open (EnemyLandings.Distractions). Empty in an older save.)
        public readonly List<EnemyLanding> Distractions = new List<EnemyLanding>();
        // ((Rework P8, package R1) Its crossings (AI/Crossings: Red Storm Rising's NATO only). Empty in an older save.)
        public CrossingState Crossing = new CrossingState();

        public AiTask TaskOf(int moverId) => Tasks.FirstOrDefault(t => t.MoverId == moverId && moverId != 0);
    }
}
