using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    // (0.25, Battle AI overhaul, package I: damaged ships detached home with an escort)
    // The lever of Core/BattleAI/Detachments: a damaged ship of the computer's and its escort out of their group's formation into one of
    // their own, home on its way (the game's code, 0.8.5):
    // - a cripple that leads hands the lead over first (UnitFormation.SwapLeader: the next ship takes its waypoints, CopyWaypointsFrom, the
    //   cripple a member), then both leave (DetachUnit: a member's waypoints cleared, CleanUpStation) and form a pair (new UnitFormation,
    //   the cripple leading, its escort AddUnit'ed on a station PairSpacingNm abeam: LineAbreast rotates with its leader), the cripple sent
    //   home at its telegraph (Steer: its way, a course of the commander's own let go);
    // - one owner: the group's threat-axis stations, its decoy picket and its defensive course are taken off the pair first (StationOff,
    //   ReleaseDecoy, LetGoOfCourse), its forced EMCON lifted (the game's radars from now: no group's EMCON reaches it), the pair's own
    //   hold triggers disabled for good (MissionWriter.WriteHolds: one a ship, which would call it back to its group's loop) and never
    //   enabled again, nor the group's charges and withdrawals for it, when the surface part is given back (GiveBackSurface: the pair's
    //   ships taken off a trigger's units, a trigger of the pair alone left disabled);
    // - nothing to hold each look, so nothing to give back: a pair formed sails home whatever becomes of the commander;
    // - an escort back (RejoinOrder): AddUnit into its group's leader's formation (its station: the formation sails it back to it).
    // Never while the cripple or the next leader is busy (the keel watch, a torpedo evasion, the player: told once a spell; the commander
    // gives its order again: Detachments.RetryMinutes). A failure part way puts the ships back in their group's formation and turns the
    // lever off for the battle (CommanderMemory.DetachOff: damaged ships stay with their groups, as before).
    internal static partial class BattleSession
    {
        private const string DetachLever = "the battle AI's damaged ships sent home (their formations)";
        // The pair's escort this far abeam of its cripple (nm; the formation's spacing).
        private const float PairSpacingNm = 1;

        private static readonly HashSet<ObjectBase> DetachedObjects = new HashSet<ObjectBase>();
        private static readonly HashSet<SeaPower.Trigger> DetachedTriggers = new HashSet<SeaPower.Trigger>();
        private static readonly HashSet<string> DetachBusyTold = new HashSet<string>();

        private static bool DetachOn => !HasFailed(DetachLever) && GameFacts.Has(GameFacts.BattleAiDetach) && !HasFailed(HelmLever) && GameFacts.Has(GameFacts.BattleAiHelm);

        private static void ResetDetach()
        {
            DetachedObjects.Clear();
            DetachedTriggers.Clear();
            DetachBusyTold.Clear();
            EscortHolds.Clear();
        }

        // A Detachments order carried out, the commander told (DetachedShip.Confirmed; an escort back, out of its memory); without the lever,
        // or once it failed, none sent home any more (CommanderMemory.DetachOff).
        private static void DetachOrdered(string side, GroupPicture group, CommandOrder order, Dictionary<string, ObjectBase> alive, double minutes)
        {
            if (!Commanders.TryGetValue(side, out CommanderMemory memory) || group == null)
                return;
            if (!DetachOn)
            {
                memory.DetachOff = true;
                return;
            }
            try
            {
                if (order is DetachOrder detach && Detach(group, detach, alive, minutes))
                {
                    foreach (string tag in new[] { detach.CrippleTag, detach.EscortTag }.Where(t => t != null))
                        if (memory.Detached.TryGetValue(tag, out DetachedShip ship))
                            ship.Confirmed = true;
                }
                else if (order is RejoinOrder rejoin && Rejoin(group, rejoin, alive, minutes) && memory.Detached.TryGetValue(rejoin.EscortTag, out DetachedShip escort))
                {
                    memory.Detached.Remove(rejoin.EscortTag);
                    if (escort.PartnerTag != null && memory.Detached.TryGetValue(escort.PartnerTag, out DetachedShip cripple))
                        cripple.PartnerTag = null;
                }
            }
            catch (Exception e)
            {
                Failed(DetachLever, e);
                memory.DetachOff = true;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Detach(GroupPicture group, DetachOrder order, Dictionary<string, ObjectBase> alive, double minutes)
        {
            if (order.Way == null || order.Way.Count == 0 || !alive.TryGetValue(order.CrippleTag, out ObjectBase cripple) || !(cripple.Formation is UnitFormation formation))
                return false;
            ObjectBase escort = null;
            if (order.EscortTag != null && (!alive.TryGetValue(order.EscortTag, out escort) || !ReferenceEquals(escort.Formation, formation) || escort.IsFormationLeader))
                return false;
            ObjectBase next = null;
            if (cripple.IsFormationLeader && (!alive.TryGetValue(order.NewLeaderTag ?? "", out next) || !ReferenceEquals(next.Formation, formation) || ReferenceEquals(next, escort)))
                return false;
            string busy = Busy(cripple) ?? ((object)next != null ? Busy(next) : null);
            if (busy != null)
            {
                if (DetachBusyTold.Add(order.CrippleTag))
                    Plugin.Log.LogInfo($"{AiGroup(group.Id)}{minutes:0} min: {order.CrippleName} not sent home yet: {busy}; tried again.");
                return false;
            }
            DetachBusyTold.Remove(order.CrippleTag);
            var pair = new[] { cripple, escort }.Where(s => (object)s != null).ToList();
            // (One owner: what its group's commander placed on them taken off first.)
            foreach (ObjectBase ship in pair)
                StationOff(group.Id, ship);
            if (Restations.TryGetValue(group.Id, out Restation stations) && ReferenceEquals(stations.Leader, cripple))
                RestoreStations(group.Id);
            if (Decoys.TryGetValue(group.Id, out Decoy decoy) && (pair.Any(s => ReferenceEquals(decoy.Picket, s)) || ReferenceEquals(decoy.Leader, cripple)))
                ReleaseDecoy(group.Id);
            if (DefendLeaderOf.TryGetValue(group.Id, out ObjectBase defended) && ReferenceEquals(defended, cripple))
            {
                LetGoOfCourse(cripple);
                DefendLeaderOf.Remove(group.Id);
            }
            try
            {
                if ((object)next != null)
                    formation.SwapLeader(next);
                if ((object)escort != null)
                    formation.DetachUnit(escort);
                formation.DetachUnit(cripple);
                if ((object)escort != null)
                {
                    var home = new UnitFormation(new UnitFormationParameters
                    {
                        _name = $"{order.CrippleName} home", _leaderObject = cripple, _pattern = UnitFormation.FormationPattern.LineAbreast, _spacing = PairSpacingNm,
                    });
                    home.AddUnit(escort);
                }
            }
            catch (Exception)
            {
                // (Back in their group's formation; the lead stays where it went, with the way.)
                foreach (ObjectBase ship in pair)
                    try
                    {
                        if (!ship.IsDestroyed && !ReferenceEquals(ship.Formation, formation))
                            formation.AddUnit(ship);
                    }
                    catch (Exception) { }
                throw;
            }
            foreach (ObjectBase ship in pair)
                DetachedObjects.Add(ship);
            HandOverHolds(group.Id, cripple, escort, next, formation.LeaderStation?.UnitObject);
            if (GameFacts.Has(GameFacts.BattleAiEmcon) && !HasFailed(EmconLever))
                foreach (ObjectBase ship in pair.Where(s => s._ai != null && s._ai._excludeFromAIRadarRoutine))
                {
                    ship._ai._excludeFromAIRadarRoutine = false;
                    ship.setEMCON(emcon: false);
                }
            // ((Package L1) Through the helm: its way home planned on the battle's grid for a lone ship.)
            HelmSteer(cripple, group.Id, $"{order.CrippleName} (sent home from {group.Name})", order, order.Way, order.Telegraph, boat: false, sentHome: true);
            Plugin.Log.LogInfo($"{AiGroup(group.Id)}{minutes:0} min: {order.CrippleName} out of {group.Name}'s formation{((object)escort != null ? $" with {order.EscortName} abeam" : ", alone")}, "
                               + $"home on {order.Way.Count} points{((object)next != null ? $"; {group.Units.FirstOrDefault(u => u.Tag == order.NewLeaderTag)?.Name ?? order.NewLeaderTag} leads {group.Name}, on its way" : "")}.");
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Rejoin(GroupPicture group, RejoinOrder order, Dictionary<string, ObjectBase> alive, double minutes)
        {
            if (!alive.TryGetValue(order.EscortTag, out ObjectBase escort) || !alive.TryGetValue(order.LeaderTag ?? "", out ObjectBase leader)
                || !(leader.Formation is UnitFormation formation) || !leader.IsFormationLeader || ReferenceEquals(escort.Formation, formation))
                return false;
            if (Busy(escort) is string busy)
            {
                if (DetachBusyTold.Add(order.EscortTag))
                    Plugin.Log.LogInfo($"{AiGroup(group.Id)}{minutes:0} min: {order.EscortName} not back to {group.Name} yet: {busy}; tried again.");
                return false;
            }
            DetachBusyTold.Remove(order.EscortTag);
            formation.AddUnit(escort);
            DetachedObjects.Remove(escort);
            // (Its hold triggers and conditions as they were: should it lead later, the group still loops.)
            RestoreHolds(group.Id, escort);
            Plugin.Log.LogInfo($"{AiGroup(group.Id)}{minutes:0} min: {order.EscortName} back in {group.Name}'s formation, on its station.");
            return true;
        }

        // (The group's hold triggers (MissionWriter.WriteHolds: one a ship that may lead, the k-th's waiting for the
        // ships before it to sink, a UnitDestroyed condition) made right for the pair gone: the cripple's own, when it led, handed to the
        // next leader (its action's unit and its area condition's), the next's own retired (it would wait for the cripple to sink); the
        // pair's others disabled for good; the pair's ships taken off every UnitDestroyed condition (the next leader in the cripple's place
        // when it led and isn't listed; a condition never emptied: an empty one fails for ever), so that the ships after them still take up
        // the hold as before, whether the commander drives the group or the classic battle has it back (GiveBackSurface). The game's code:
        // Trigger.Conditions, Condition._type/_conditionUnits/_minimumConditionUnits (SceneCreator: the minimum is the units' count when
        // not written), Condition.CheckCondition (UnitDestroyed counts the units gone).)
        // (A condition left with only one of the pair (the ships before it sunk earlier): the group's leader now
        // (`leaderNow`) in its place, so that it doesn't wait for the pair's ship to sink. What was changed for an escort is kept (EscortHolds)
        // and undone when it rejoins (Rejoin: its own triggers as they were, it back in its conditions), so that it still takes up the hold
        // should it lead later.)
        private sealed class HoldChange
        {
            public SeaPower.Trigger Trigger;
            public Condition Condition;
            public ObjectBase Put;
            public bool Removed, WasDisabled;
        }

        private static readonly Dictionary<ObjectBase, List<HoldChange>> EscortHolds = new Dictionary<ObjectBase, List<HoldChange>>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HandOverHolds(int groupId, ObjectBase cripple, ObjectBase escort, ObjectBase next, ObjectBase leaderNow)
        {
            bool InPair(ObjectBase u) => (object)u != null && (ReferenceEquals(u, cripple) || (object)escort != null && ReferenceEquals(u, escort));
            var escortChanges = new List<HoldChange>();
            List<SeaPower.Trigger> holds = GroupTriggers(groupId, t => t.Name.Contains(MissionWriter.TakesUp)).ToList();
            List<SeaPower.Trigger> handed = (object)next == null ? new List<SeaPower.Trigger>() : holds.Where(t => t._actionUnits.Any(u => ReferenceEquals(u, cripple))).ToList();
            List<SeaPower.Trigger> retired = (object)next == null ? new List<SeaPower.Trigger>()
                : holds.Where(t => !handed.Contains(t) && t._actionUnits.Any(u => ReferenceEquals(u, next))).ToList();
            foreach (SeaPower.Trigger trigger in holds)
            {
                foreach (Condition condition in trigger.Conditions.Where(c => c != null && c._type == SeaPower.Trigger.TriggerType.UnitDestroyed))
                    foreach (ObjectBase ship in condition._conditionUnits.Where(InPair).ToList())
                    {
                        int at = condition._conditionUnits.IndexOf(ship);
                        bool isEscort = (object)escort != null && ReferenceEquals(ship, escort);
                        if ((object)next != null && ReferenceEquals(ship, cripple) && !condition._conditionUnits.Contains(next))
                            condition._conditionUnits[at] = next;
                        else if (condition._conditionUnits.Count > 1)
                        {
                            condition._conditionUnits.RemoveAt(at);
                            condition._minimumConditionUnits = Math.Max(1, condition._minimumConditionUnits - 1);
                            if (isEscort)
                                escortChanges.Add(new HoldChange { Trigger = trigger, Condition = condition, Removed = true });
                        }
                        else if ((object)leaderNow != null && !InPair(leaderNow) && !condition._conditionUnits.Contains(leaderNow))
                        {
                            condition._conditionUnits[at] = leaderNow;
                            if (isEscort)
                                escortChanges.Add(new HoldChange { Trigger = trigger, Condition = condition, Put = leaderNow });
                        }
                    }
                if (handed.Contains(trigger))
                {
                    for (int i = 0; i < trigger._actionUnits.Count; i++)
                        if (ReferenceEquals(trigger._actionUnits[i], cripple))
                            trigger._actionUnits[i] = next;
                    foreach (Condition area in trigger.Conditions.Where(c => c != null && c._type == SeaPower.Trigger.TriggerType.UnitsInTheArea))
                        for (int i = 0; i < area._conditionUnits.Count; i++)
                            if (ReferenceEquals(area._conditionUnits[i], cripple))
                                area._conditionUnits[i] = next;
                }
                else if (retired.Contains(trigger) || trigger._actionUnits.Any(InPair))
                {
                    if ((object)escort != null && trigger._actionUnits.Any(u => ReferenceEquals(u, escort)))
                        escortChanges.Add(new HoldChange { Trigger = trigger, WasDisabled = trigger.Disabled });
                    trigger.Disabled = true;
                    DetachedTriggers.Add(trigger);
                }
            }
            if ((object)escort != null)
                EscortHolds[escort] = escortChanges;
        }

        // An escort back in its group: what HandOverHolds changed for it undone (its own hold triggers as they were, but disabled while the
        // commander has the group's helm: GiveBackSurface enables them with the others; it back in the conditions it was taken off, the
        // leader put in its place taken out again).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RestoreHolds(int groupId, ObjectBase escort)
        {
            if (!EscortHolds.TryGetValue(escort, out List<HoldChange> changes))
                return;
            EscortHolds.Remove(escort);
            foreach (HoldChange change in changes)
            {
                if (change.Condition == null)
                {
                    DetachedTriggers.Remove(change.Trigger);
                    change.Trigger.Disabled = change.WasDisabled || HelmTaken.Contains(groupId);
                    continue;
                }
                List<ObjectBase> units = change.Condition._conditionUnits;
                if (units.Contains(escort))
                    continue;
                int put = (object)change.Put == null ? -1 : units.FindIndex(u => ReferenceEquals(u, change.Put));
                if (put >= 0)
                    units[put] = escort;
                else
                {
                    units.Add(escort);
                    change.Condition._minimumConditionUnits++;
                }
            }
        }

        // (The exit's readback, BattleExit.Readback.SentHome) The ships sent home and their escorts with them (formed), by tag; null: the
        // classic battle.
        private static HashSet<string> SentHome() =>
            _commanded == null ? null : new HashSet<string>(Commanders.Values.SelectMany(m => m.Detached.Values.Where(s => s.Confirmed).Select(s => s.Tag)));

        // (GiveBackSurface) Whether a trigger of the commanded groups may be enabled again: never one the pair's ships alone act on or one
        // disabled for them; the others with the pair's ships taken off their units first (a trigger with no units acts on the player's
        // taskforce: Trigger, its action's units, so one is never emptied).
        private static bool MayEnableForPairs(SeaPower.Trigger trigger)
        {
            if (DetachedTriggers.Contains(trigger))
                return false;
            if (DetachedObjects.Count == 0 || !trigger._actionUnits.Any(u => DetachedObjects.Contains(u)))
                return true;
            if (trigger._actionUnits.All(u => (object)u == null || DetachedObjects.Contains(u)))
                return false;
            trigger._actionUnits.RemoveAll(u => (object)u != null && DetachedObjects.Contains(u));
            return true;
        }
    }
}
