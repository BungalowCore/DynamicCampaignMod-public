using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- (0.25, Battle AI package L4: the AI sent one fighter at a time to intercept a helicopter even
        // though it was within the air defence) The game's own engagements of the commanded side's CAP and interceptors policed by its
        // doctrine (Core/BattleAI/CapEngagement). In the game's code (0.8.6), how a CAP fighter of the game's picks an air target: AI.Update's
        // auto-engage check (every second or so, by its crew) runs ProcessContacts, then takes the nearest of its _objectsToDestroyList
        // into _objectToDestroy unless another fighter of its side is nearer to it (CloserEligibleShooterExists: one fighter at a time);
        // then GetPossibleTargetsList fills _possibleTargetsWithPriorities, from which AutoAttackOpponentInRange adds every hostile within
        // its weapons' reach + 15 nm to the list (picked at the next check) and, in its second loop, inserts an engage task itself
        // (InsertEngageTask, autoAttack) on any in its weapons' reach, bypassing the list; MaintainAirDefence (the deck's
        // HandleCarrierFunctions) adds every hostile in the deck's defence zone to each CAP and interceptor's list. Nothing of it knows the
        // enemy's SAMs: a Ka-27 over its own SAG drew F/A-18s in one by one, each shot down and replaced by the deck's CAP relief.
        // - CapPoliced (each look): the side's fighters up on a CAP or interceptor station of its decks' formations (not those the
        //   commander ordered itself: AirOrdered, CapWingmen);
        // - CapRefused (CapRulesOrder, each look): the air contacts its doctrine leaves alone (low value, inside the enemy's air defence as
        //   its side knows it, a no-fly ring of its losses), by game unit;
        // - the filters (Patches/CapEngagePatch, postfixes of AI.ProcessContacts, before the list's pick, and of AI.GetPossibleTargetsList,
        //   before AutoAttackOpponentInRange): a policed fighter's list and possible targets cleared of those, and its target let go if it
        //   is one (LetGo), unless it defends itself (the target attacks it or launched a missile now at it, or is a fighter within
        //   SelfDefenceNm) or guides a missile in flight;
        // - LetGo: _objectToDestroy cleared and CeaseFire (as the game's own ShouldAbandonAirChase); never CeaseFire
        //   while the fighter evades a missile (Aircraft.CeaseFire in AdvancedMissileEvasion ignores that missile and ends the evasion):
        //   then its engage tasks alone are cleared (ClearEngageTasksKeepGuiding) and its CeaseFire waits for the evasion's end (CapCeaseLater);
        // - pairs (PairCaps, every half second): a policed fighter on an aircraft of its own pick (the game's) with no other fighter of its
        //   side on it is joined by the nearest free one (CapEngagement.Wingman: the attack order the intercepts use); with none, it keeps a
        //   raid within the doctrine's InterceptNm of its decks alone, else lets go and leaves that target alone for LoneHoldMinutes; a
        //   wingman let go once its lead is off the target or the target is gone.
        private const string CapRulesPart = "the battle AI's CAP rules (no fighter into a known SAM ring, fighters in pairs)";
        private const double SelfDefenceNm = 10, LoneHoldMinutes = 2;

        private static readonly Dictionary<ObjectBase, string> CapPoliced = new Dictionary<ObjectBase, string>();
        private static readonly Dictionary<string, double> CapInterceptNm = new Dictionary<string, double>();
        private static readonly Dictionary<string, Dictionary<ObjectBase, (string Why, bool LowValue)>> CapRefused = new Dictionary<string, Dictionary<ObjectBase, (string, bool)>>();
        private static readonly Dictionary<int, (ObjectBase Wingman, ObjectBase Target, ObjectBase Lead)> CapWingmen = new Dictionary<int, (ObjectBase, ObjectBase, ObjectBase)>();
        private static readonly Dictionary<ObjectBase, (ObjectBase Target, double Until)> CapLone = new Dictionary<ObjectBase, (ObjectBase, double)>();
        private static readonly Dictionary<ObjectBase, ObjectBase> CapCeaseLater = new Dictionary<ObjectBase, ObjectBase>();
        private static readonly HashSet<string> CapRefusedTold = new HashSet<string>();
        private static readonly HashSet<(int, int)> CapHeldTold = new HashSet<(int, int)>();

        private static bool CapRulesOn => AirOpsOn && !HasFailed(CapRulesPart) && GameFacts.Has(GameFacts.BattleAiCapRules);

        private static void ResetCapRules()
        {
            CapPoliced.Clear();
            CapInterceptNm.Clear();
            CapRefused.Clear();
            CapWingmen.Clear();
            CapLone.Clear();
            CapCeaseLater.Clear();
            CapRefusedTold.Clear();
            CapHeldTold.Clear();
        }

        private static void FailCapRules(Exception e)
        {
            Failed(CapRulesPart, e);
            ResetCapRules();
        }

        // (Each look, after its orders) The side's fighters on a CAP or interceptor station of its decks' formations; its doctrine's
        // InterceptNm (a raid that near its decks is fought alone if need be).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PoliceCap(string side, double interceptNm)
        {
            CapInterceptNm[side] = interceptNm;
            foreach (ObjectBase gone in CapPoliced.Where(p => p.Value == side).Select(p => p.Key).ToList())
                CapPoliced.Remove(gone);
            foreach (BattleUnit planned in Plan.Units.Where(u => Commands(side, u)))
                if (DeckObjects.TryGetValue(planned.Tag, out ObjectBase deck) && (object)deck != null && !deck.IsDestroyed && deck.Formation != null)
                    foreach (SeaPower.Station station in deck.Formation.Stations)
                        if (station != null && (station.Role == StationRole.CAP || station.Role == StationRole.Intercept) && station.UnitObject is Aircraft { _isInFlight: true } fighter
                            && !fighter.IsDestroyed && AirToAir(fighter))
                            CapPoliced[fighter] = side;
            foreach (ObjectBase lone in CapLone.Keys.Where(f => (object)f == null || f.IsDestroyed || !CapPoliced.ContainsKey(f)).ToList())
                CapLone.Remove(lone);
        }

        // (3.) Its doctrine's refusals at this look, by game unit; each told once (and once when it is free again).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyCapRules(string side, CapRulesOrder rules, Dictionary<string, ObjectBase> alive, string at)
        {
            var refused = new Dictionary<ObjectBase, (string, bool)>();
            var keys = new HashSet<string>();
            foreach (var (key, why) in rules.Refused)
            {
                if (!AirObjects.TryGetValue(key, out ObjectBase unit) && !alive.TryGetValue(key, out unit) || (object)unit == null || unit.IsDestroyed)
                    continue;
                refused[unit] = (why, why.StartsWith("an ASW aircraft", StringComparison.Ordinal));
                keys.Add(key);
                if (CapRefusedTold.Add(side + "|" + key))
                    Plugin.Log.LogInfo(at + $"its CAP and interceptors leave {NameOf(unit)} alone: {why} (the game's own engagements of it held off; a fighter attacked still fights back).");
            }
            foreach (string told in CapRefusedTold.Where(t => t.StartsWith(side + "|", StringComparison.Ordinal) && !keys.Contains(t.Substring(side.Length + 1))).ToList())
                CapRefusedTold.Remove(told);
            CapRefused[side] = refused;
        }

        // Whether the fighter evades a missile now (the game's evasion states; Aircraft._missileToEvade set).
        private static bool Evading(ObjectBase fighter)
        {
            string state = fighter.StateMachine?.CurrentStateName;
            return state == "AdvancedMissileEvasion" || state == "EvadeMissile" || state == "MissileEvasion" || fighter is Aircraft { _missileToEvade: { } };
        }

        // `fighter` lets `target` go: its pick cleared and CeaseFire; while it evades a missile, its engage tasks alone (CeaseFire later).
        private static void LetGo(ObjectBase fighter, ObjectBase target)
        {
            if (fighter._ai != null && fighter._ai._objectToDestroy == target)
                fighter._ai._objectToDestroy = null;
            if (Evading(fighter))
            {
                fighter.ClearEngageTasksKeepGuiding();
                CapCeaseLater[fighter] = target;
                return;
            }
            CapCeaseLater.Remove(fighter);
            fighter.CeaseFire(report: false, clearOrder: true, formationCheck: false);
        }

        // Whether `shooter` defends itself against `target`: the target attacks it or launched a missile now at it, or is a fighter (not a
        // low-value one) within SelfDefenceNm.
        private static bool SelfDefence(ObjectBase shooter, ObjectBase target, bool lowValue) =>
            target._ai?._objectToDestroy == shooter
            || shooter.ThreateningMissile is Missile missile && (object)missile != null && !missile.IsDestroyed && missile._launchPlatform == target
            || !lowValue && (target.transform.position - shooter.transform.position).magnitude < SelfDefenceNm * UnityPerNm;

        // Whether a policed fighter leaves `target` alone now (its side's refusals, or the target it let go for want of a wingman).
        private static bool CapHolds(ObjectBase shooter, ObjectBase target, Dictionary<ObjectBase, (string Why, bool LowValue)> refused, (ObjectBase Target, double Until) lone, out string why)
        {
            why = null;
            if ((object)target == null || target.IsDestroyed || !target.IsAirUnit)
                return false;
            bool low = false;
            if (refused != null && refused.TryGetValue(target, out var r))
                (why, low) = r;
            else if (lone.Target == target && BattleHours() * 60 < lone.Until)
                why = "no wingman free to go with it (its CAP fights in pairs)";
            return why != null && !SelfDefence(shooter, target, low);
        }

        // The policed fighter's refusals and the target it let go, if it is policed and not on a commander's order; false: none to apply.
        private static bool Policed(ObjectBase shooter, out Dictionary<ObjectBase, (string Why, bool LowValue)> refused, out (ObjectBase Target, double Until) lone)
        {
            refused = null;
            lone = default;
            if ((object)shooter == null || CapPoliced.Count == 0 || !CapPoliced.TryGetValue(shooter, out string side) || !CapRulesOn)
                return false;
            int id = shooter.GetInstanceID();
            if (AirOrdered.ContainsKey(id) || CapWingmen.ContainsKey(id))
                return false;
            CapRefused.TryGetValue(side, out refused);
            CapLone.TryGetValue(shooter, out lone);
            return refused != null && refused.Count > 0 || (object)lone.Target != null;
        }

        // (Patches/CapEngagePatch, AI.ProcessContacts' postfix: every unit's auto-engage check) A policed fighter's targets cleared of those it
        // leaves alone, before the game picks one; its pick let go if it is one.
        public static void FilterCapTargets(ObjectBase shooter, AI ai)
        {
            // ((Package L5) Its SEAD and jammers: no ship or land unit of the game's own pick (BattleSession.Sead, SeadHeld).)
            if (ai == null || SeadHeld(shooter, ai, possible: false) || !Policed(shooter, out var refused, out var lone))
                return;
            List<ObjectBase> list = ai._objectsToDestroyList;
            for (int i = list.Count - 1; i >= 0; i--)
                if (CapHolds(shooter, list[i], refused, lone, out _))
                    list.RemoveAt(i);
            ObjectBase target = ai._objectToDestroy;
            if (CapHolds(shooter, target, refused, lone, out string why) && !shooter.HasGuidingAlignment())
            {
                LetGo(shooter, target);
                if (CapHeldTold.Add((shooter.GetInstanceID(), target.GetInstanceID())))
                    Plugin.Log.LogInfo($"{Ai(shooter)}{BattleHours() * 60:0} min: air: {NameOf(shooter)} called off {NameOf(target)}: {why}.");
            }
        }

        // (Patches/CapEngagePatch, AI.GetPossibleTargetsList's postfix) A policed fighter's possible targets cleared of
        // those it leaves alone, before AutoAttackOpponentInRange lists them or inserts an engage task on one in its weapons' reach.
        public static void FilterCapPossible(ObjectBase shooter, AI ai)
        {
            if (ai == null || ai._possibleTargetsWithPriorities.Count == 0 || SeadHeld(shooter, ai, possible: true) || !Policed(shooter, out var refused, out var lone))
                return;
            List<ObjectBase> held = null;
            foreach (ObjectBase target in ai._possibleTargetsWithPriorities.Keys)
                if (CapHolds(shooter, target, refused, lone, out _))
                    (held ??= new List<ObjectBase>()).Add(target);
            if (held != null)
                foreach (ObjectBase target in held)
                    ai._possibleTargetsWithPriorities.Remove(target);
        }

        // (Every half second) Its CAP in pairs: a fighter on a target of its own joined by the nearest free one, or let go; wingmen let go;
        // a CeaseFire held for an evasion given once it is over.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PairCaps()
        {
            double now = BattleHours() * 60;
            foreach (var (fighter, target) in CapCeaseLater.ToList())
                if ((object)fighter == null || fighter.IsDestroyed)
                    CapCeaseLater.Remove(fighter);
                else if (!Evading(fighter))
                {
                    CapCeaseLater.Remove(fighter);
                    if (fighter._ai?._objectToDestroy == target || (object)target != null && AttackOn(fighter, target))
                        LetGo(fighter, target);
                }
            foreach (var (wid, (wingman, target, lead)) in CapWingmen.ToList())
            {
                bool leadOn = (object)lead != null && !lead.IsDestroyed && (lead._ai?._objectToDestroy == target || AttackOn(lead, target));
                if ((object)wingman != null && !wingman.IsDestroyed && (object)target != null && !target.IsDestroyed && leadOn)
                    continue;
                CapWingmen.Remove(wid);
                if ((object)wingman != null && !wingman.IsDestroyed && (object)target != null && AttackOn(wingman, target) && !wingman.HasGuidingAlignment())
                    LetGo(wingman, target);
            }
            foreach (var (fighter, side) in CapPoliced.ToList())
            {
                if ((object)fighter == null || fighter.IsDestroyed || !Fighting(fighter))
                    continue;
                int id = fighter.GetInstanceID();
                ObjectBase target = fighter._ai?._objectToDestroy;
                // (Aircraft alone: no wingman for a missile or chaff.)
                if ((object)target == null || target.IsDestroyed || !target.IsAirUnit || AirOrdered.ContainsKey(id) || CapWingmen.ContainsKey(id)
                    || SelfDefence(fighter, target, lowValue: false) || CapCeaseLater.ContainsKey(fighter))
                    continue;
                bool paired = CapPoliced.Keys.Any(o => o != fighter && (object)o != null && !o.IsDestroyed && (o._ai?._objectToDestroy == target || AttackOn(o, target)))
                              || AirOrdered.Values.Any(v => v.Target == target && v.Fighter != fighter && (object)v.Fighter != null && !v.Fighter.IsDestroyed);
                if (paired)
                    continue;
                var free = CapPoliced.Where(o => o.Key != fighter && o.Value == side && (object)o.Key != null && !o.Key.IsDestroyed && Fighting(o.Key) && o.Key._ai?._objectToDestroy == null
                                                 && !AirOrdered.ContainsKey(o.Key.GetInstanceID()) && !CapWingmen.ContainsKey(o.Key.GetInstanceID()) && !Evading(o.Key))
                    .ToDictionary(o => o.Key.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture), o => o.Key);
                string key = CapEngagement.Wingman(PositionOf(fighter), free.Select(f => (f.Key, PositionOf(f.Value))));
                if (key != null && AttackOrder(free[key], target))
                {
                    CapWingmen[free[key].GetInstanceID()] = (free[key], target, fighter);
                    if (CapHeldTold.Add((free[key].GetInstanceID(), target.GetInstanceID())))
                        Plugin.Log.LogInfo($"{Ai(side)}{now:0} min: air: {NameOf(free[key])} joins {NameOf(fighter)} on {NameOf(target)} (its CAP fights in pairs, never one fighter alone).");
                    continue;
                }
                // (No wingman: a raid within its doctrine's InterceptNm of its decks is fought alone all the same (its
                // refusals already keep the low-value and the ringed ones off); else it lets go, and leaves that target alone a while.)
                if (NearFleet(side, target, Math.Max(CapEngagement.RaidOnFleetNm, CapInterceptNm.TryGetValue(side, out double nm) ? nm : 0)))
                    continue;
                CapLone[fighter] = (target, now + LoneHoldMinutes);
                if (!fighter.HasGuidingAlignment())
                    LetGo(fighter, target);
                if (CapHeldTold.Add((id, target.GetInstanceID())))
                    Plugin.Log.LogInfo($"{Ai(side)}{now:0} min: air: {NameOf(fighter)} called off {NameOf(target)}: no wingman free to go with it (its CAP fights in pairs).");
            }
        }

        private static bool NearFleet(string side, ObjectBase target, double nm) =>
            Plan.Units.Where(u => Commands(side, u)).Any(u => DeckObjects.TryGetValue(u.Tag, out ObjectBase deck) && (object)deck != null && !deck.IsDestroyed
                                                              && (deck.transform.position - target.transform.position).magnitude <= nm * UnityPerNm);
    }
}
