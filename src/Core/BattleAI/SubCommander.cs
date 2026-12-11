using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package D: submarines approach on intercept geometry
    // (sprint and drift), attack depth and range by weapon, fire, then evade and clear datum; SSGNs join B's salvos) A computer side's
    // submarines' commander. The game's own AI boat (the game's code, 0.8.5, SubmarineStates, Submarine.initStates) sails its waypoints sprinting
    // and drifting (Sprint 600 s at a telegraph scaled to the nearest threat, ApplyAiTransitSpeed; Drift 120 s at Ahead Slow; a trip to
    // periscope depth when safe) and works a contact up by steering at its TRUE position (ClassifyContact, IdentifyContact, then
    // BuildContactSolution's beam legs, which never close: its `_inRange` is never set false), firing torpedoes only when a target it has
    // identified (AI._allowedTargetsForSubmarineTorpedoes) happens into range. A posture per boat, from what its side's table and its own
    // hold (no cheating: never the truth), with the orders that carry it out:
    // - Patrol: its plan's way and loop (an ambush station, a chokepoint, a convoy route: Battles.Plan placed it), quiet;
    // - Approach: on intercept geometry to its target as its side has it (Intercept: led along the track's course and speed), sprinting and
    //   drifting by its doctrine's cadence (a sprint leg at its sprint telegraph, a drift at Ahead Slow to listen); a diesel boat that
    //   can't catch a faster target lies in ambush where the target's track passes nearest (Ambush); an SSGN closes to its missiles' reach
    //   and holds there, its fire package B's (SalvoPlanner); a target lost is searched for where it was last seen;
    // - Attack: within its torpedoes' reach (by weapon), it closes straight in at its attack telegraph, and fires TorpedoSalvo at the
    //   target once its side holds it live, it is within TorpedoFireShare of the torpedo's range, and its own AI has identified it (the
    //   game's own torpedo targets): a doctrine's priority picks the target (a carrier, a landing, a merchant), not the nearest;
    // - Evade: after firing (its own shot or the game's), or hunted (an enemy ship or aircraft its side holds within SubHuntedNm, a
    //   torpedo seen coming), it clears the datum: away, deep, fast, for EvadeMinutes (a doctrine that presses an attack in range keeps
    //   it); the game's own torpedo evasion and counter-fire stay the game's;
    // - Withdraw: damaged, out of torpedoes and missiles, or (a diesel boat) on a flat battery, away from what its side knows, slowly
    //   on a battery so that the game snorkels it once safe (Snorkelling, SafeToGoShallow); a boat with no business fighting leaves
    //   once its side knows of us.
    // Each order carries its helm: the sprint telegraph (the game's Sprint state's, BattleSession.SprintTelegraph), and the telegraph and
    // depth it holds in a contact state (the Game layer's helm there, which sails its way rather than at the contact's true position).
    internal static class SubCommander
    {
        // An approach is re-aimed once its aim has moved ReaimNm (or ReaimShare of the way there; AttackReaimNm closing in); a target is led
        // LeadCapMinutes at most; a boat ArrivedNm from an ambush point or an SSGN's hold is there. Its attack begins AttackMarginNm beyond its
        // firing range (AttackShare of it at least); it evades EvadeDelayMinutes after a shot (the torpedo away); an evasion leg EvadeNm
        // (EvadeDieselNm) long; LiveMinutes: a track live enough to fire on.
        public const double ReaimNm = 3, ReaimShare = 0.1, AttackReaimNm = 1, LeadCapMinutes = 180, ArrivedNm = 1;
        // ((Package L5) An approach re-aimed no oftener than this (its cadence's sprint and drift aside).)
        public const double ReaimMinutes = 3;
        // A diesel boat lies in ambush for a target that reaches the point nearest it within AmbushLeadMinutes.
        public const double AmbushLeadMinutes = 120;
        public const double AttackMarginNm = 6, AttackShare = 2, EvadeDelayMinutes = 1, EvadeNm = 10, EvadeDieselNm = 5, LiveMinutes = 0.5;
        // ((Package J) Waiting for darkness it keeps NightKeepShare of its firing range off its target, NightKeepMarginNm beyond it at least:
        // outside its attack line, AttackShare and AttackMarginNm.)
        public const double NightKeepShare = 3, NightKeepMarginNm = 10;
        // ((Allied battle AI, package 2) A boat whose torpedo is held clear of its friends (KeepClear.Torpedo) waits
        // TorpedoKeepOffNm beyond its torpedo's reach of the target; held ClearHeldMinutes on one target, it picks another if it has one.)
        public const double TorpedoKeepOffNm = 2, ClearHeldMinutes = 10;
        // (Once holding off a target, the hold's edges widen by ClearHoldSlackNm (in and out).)
        public const double ClearHoldSlackNm = 3;
        // A boat's speed on a telegraph, as a share of its best (TelegraphShare: slow, half, standard, full, flank), for its approach's
        // average (a sprint leg and a drift); an SSGN holds within SsgnCloseShare of its missiles' reach; a diesel boat back above its
        // DieselWithdrawBattery by BatteryHysteresis turns back; ShallowWaterM of water or less: shallow depth.
        public static readonly double[] TelegraphShare = { 0, 0.18, 0.35, 0.55, 0.75, 1 };
        public const double SsgnCloseShare = 0.8, SsgnSlackShare = 0.1, AttackHysteresis = 1.2, BatteryHysteresis = 0.2, ShallowWaterM = 100;
        // ((Package E) An SSGN trails (Doctrine.SsgnTrails) a carrier making TrailLeastKn or more at its reach from where it will be TrailLeadMinutes on,
        // at the least telegraph making TrailSpeedMargin of its speed.)
        public const double TrailLeastKn = 3, TrailLeadMinutes = 10, TrailSpeedMargin = 1.1;
        // The game's depth presets (Submarine.GetPresetDepthFeet): 1 periscope, 2 shallow (above cavitation and the layer), 3 just above the
        // layer, 4 below it, 5 deep below it.
        public const int Periscope = 1, Shallow = 2, AboveLayer = 3, BelowLayer = 4, Deep = 5;

        // The orders for `picture`'s submarines, in tag order: posture changes (for the log), each boat's helm and way, its torpedo shots.
        // `doctrine` null: each boat's nation's.
        public static IReadOnlyList<CommandOrder> Plan(BattlePicture picture, CommanderMemory memory, Doctrine doctrine = null)
        {
            var orders = new List<CommandOrder>();
            foreach (UnitPicture boat in picture.Submarines.OrderBy(b => b.Tag, StringComparer.Ordinal))
            {
                Doctrine d = doctrine ?? Doctrine.Of(boat.Nation);
                SubMemory memoryOf = memory.SubOf(boat.Tag);
                memoryOf.Clock = picture.Minutes;
                Decision decision = Decide(picture, d, boat, memoryOf);
                Carry(picture, d, boat, memoryOf, decision, orders);
            }
            return orders;
        }

        private sealed class Decision
        {
            public SubPosture To;
            public ContactPicture Target;
            public GeoPoint? Aim;
            public bool Hold, Return, Final, Cadence;
            public int Contact = BattleOrders.AheadSlow, Depth = AboveLayer;
            public int? Sprint;
            public string Reason;
            public TorpedoOrder Shot;
            // ((Package J) Waiting for darkness: told once a boat, its posture changed or not.)
            public bool NightWait;
            // ((Allied battle AI, package 2) A torpedo shot held by the keep-clear rule: its line (told once a spell).
            public string ClearNote;
        }

        // What a boat knows of the other side: its side's table and its own (the fresher of the two for a unit both hold; identified if
        // either has it so).
        public static List<ContactPicture> Known(BattlePicture picture, UnitPicture boat)
        {
            var known = new Dictionary<string, ContactPicture>();
            foreach (ContactPicture c in picture.Contacts.Concat(boat.OwnContacts))
            {
                if (!known.TryGetValue(c.Key, out ContactPicture had) || c.AgeMinutes < had.AgeMinutes - 1e-9 || Math.Abs(c.AgeMinutes - had.AgeMinutes) < 1e-9 && c.Identified && !had.Identified)
                    known[c.Key] = c;
            }
            return known.Values.OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
        }

        private static Decision Decide(BattlePicture picture, Doctrine d, UnitPicture boat, SubMemory m)
        {
            double now = picture.Minutes;
            bool diesel = boat.Battery != null;
            List<ContactPicture> known = Known(picture, boat);
            // ((1.0.1 subsprint) The enemy's ASW it knows near it (no sprint legs there: Approach), and whether it has been shot at.)
            m.QuietFor = AswNear(picture, d, boat, known);
            if (boat.Inbound > 0 || boat.BattleDamage > 0.005)
                m.ShotAtUs = true;
            // Withdraw: for good (damage, weapons spent, no business fighting and found), or on a flat battery until it has charged.
            if (m.Final)
                return Leave(d, boat, known, "keeps leaving", final: true);
            if (boat.BattleDamage >= d.SubWithdrawDamage - 1e-9)
                return Leave(d, boat, known, $"damaged: {boat.BattleDamage:P0} taken in this battle (its doctrine leaves at {d.SubWithdrawDamage:P0})", final: true);
            if (!boat.Weapons.Any(w => (w.Kind == WeaponKind.Torpedo || w.Kind == WeaponKind.AntiShip) && w.Rounds > 0))
                return Leave(d, boat, known, "its torpedoes and missiles spent", final: true);
            if (boat.Intent == BattleIntent.Withdraw)
            {
                int seen = known.Count(c => c.AgeMinutes <= d.SubStaleMinutes);
                if (seen > 0 || boat.Inbound > 0 || boat.BattleDamage > 0.005)
                    return Leave(d, boat, known, $"no business fighting: {(boat.Inbound > 0 ? "a torpedo coming" : seen > 0 ? $"its side knows of {picture.TheOthers} ({seen} contact{(seen == 1 ? "" : "s")})" : "hit")}", final: true);
                return Patrol(d, boat, m, "on its way out, its side knowing of nothing");
            }
            if (diesel)
            {
                double battery = boat.Battery.Value;
                if (battery <= d.DieselWithdrawBattery + 1e-9 || m.Charging && battery < d.DieselWithdrawBattery + BatteryHysteresis)
                {
                    m.Charging = true;
                    return Leave(d, boat, known, $"its battery at {battery:P0} (its doctrine leaves at {d.DieselWithdrawBattery:P0}): away to snorkel");
                }
                m.Charging = false;
            }
            WeaponPicture torpedo = Torpedo(boat);
            ContactPicture target = null;
            GeoPoint? ambush = null;
            // ((Allied battle AI, package 2) Its torpedo held ClearHeldMinutes on one target (Engage): another, if
            // it has one, while that one stays held; the held one forgotten once clear. Only with friends: never for an enemy's boat.)
            // (Every target held that long left out, not the last one alone; with nothing else, the best of all.)
            if (m.ClearHeld != null && m.ClearHeld.Count > 0 && picture.Friends.Count > 0 && torpedo != null)
            {
                foreach (string key in m.ClearHeld.Keys.ToList())
                {
                    ContactPicture was = known.FirstOrDefault(c => c.Key == key);
                    if (was == null || KeepClear.Torpedo(picture, SalvoPlanner.Predict(was, 0), was.Kind == TrackKind.Surface || torpedo.AtShips) == null)
                        m.ClearHeld.Remove(key);
                }
                var waited = new HashSet<string>(m.ClearHeld.Where(e => now - e.Value >= ClearHeldMinutes - 1e-9).Select(e => e.Key));
                if (waited.Count > 0)
                    target = BestTarget(picture, d, boat, m, known.Where(c => !waited.Contains(c.Key)).ToList(), diesel, out ambush);
            }
            if (target == null)
                target = BestTarget(picture, d, boat, m, known, diesel, out ambush);
            double fireNm = torpedo == null ? 0 : torpedo.RangeNm * d.TorpedoFireShare;
            double toTarget = target == null ? double.MaxValue : GeoPoint.DistanceNm(boat.Position, SalvoPlanner.Predict(target, 0));
            // Evade: after a shot, or hunted.
            // (Quiet: approaching, in ambush or on patrol, no torpedo coming, not hit in the battle.)
            bool quiet = (m.Posture == null || m.Posture == SubPosture.Approach || m.Posture == SubPosture.Patrol) && boat.Inbound == 0 && boat.BattleDamage <= 0.005;
            List<GeoPoint> hunters = Hunters(picture, d, boat, known, target, quiet);
            if (hunters.Count > 0 || boat.Inbound > 0)
                m.HuntedAt = now;
            bool inRange = target != null && torpedo != null && toTarget <= fireNm + 1e-9;
            bool pressing = d.PressWhenHunted && inRange;
            // (A shot ready at this look goes first, hunted or not: fire, then clear the datum (the SSN's classic).)
            bool ready = inRange && ShotReady(d, boat, m, target, now);
            if (!pressing && now - m.LastShotAt >= EvadeDelayMinutes - 1e-9 && now - m.LastShotAt < EvadeDelayMinutes + d.EvadeMinutes)
                return Evade(d, boat, m, m.ShotAt is GeoPoint shot ? new List<GeoPoint> { shot } : hunters, $"clears its datum after firing at {m.ShotName}");
            if (!pressing && !ready && now - m.HuntedAt < d.EvadeMinutes)
                return Evade(d, boat, m, hunters.Count > 0 ? hunters : m.HuntedFrom, hunters.Count > 0 ? $"hunted: {hunters.Count} of the enemy's ASW units closing within {d.SubHuntedNm:0} nm"
                                 : boat.Inbound > 0 ? "a torpedo seen coming" : $"hunted {now - m.HuntedAt:0} min ago", quieter: !m.ShotAtUs);
            // ((Package J, night) A torpedo boat of a doctrine that attacks at night (the VMF's, the PLAN's, the coastal navies'), quiet, not
            // yet attacking, out of its torpedoes' reach and unseen, waits for darkness when it falls within NightWaitMinutes: it keeps
            // NightKeepShare of its firing range off (no nearer than NightKeepMarginNm beyond it), and goes in once it is dark. An SSGN's fire
            // is the salvos' (package B): never held for the night here.)
            bool ssgn = boat.Weapons.Any(w => w.Kind == WeaponKind.AntiShip && w.AtShips && w.Rounds > 0 && w.RangeNm > 0);
            if (target != null && torpedo != null && !ssgn && quiet && hunters.Count == 0 && m.Posture != SubPosture.Attack && !inRange
                && Darkness.WaitFor(picture, d) is double dark && Darkness.Unseen(picture, new[] { boat.Position }, boat.Inbound > 0 || boat.BattleDamage > 0.005))
            {
                m.TargetKey = target.Key;
                m.TargetAt = SalvoPlanner.Predict(target, 0);
                m.TargetSeen = now - target.AgeMinutes;
                double keep = Math.Max(fireNm * NightKeepShare, fireNm + NightKeepMarginNm);
                string why = $"waits for darkness in {dark:0} min ({d.Name} attacks at night, unseen, when it comes within {d.NightWaitMinutes:0} min): keeps {keep:0} nm off {NameOf(target)} ({toTarget:0} nm now)";
                Decision wait;
                if (toTarget > keep + ArrivedNm)
                {
                    GeoPoint at = SalvoPlanner.Predict(target, 0);
                    GeoPoint aim = GeoPoint.Offset(at, GeoPoint.DistanceNm(at, boat.Position) >= 0.1 ? GeoPoint.BearingDeg(at, boat.Position) : boat.CourseDeg + 180, keep);
                    wait = Approach(d, boat, m, target, aim, diesel, why);
                }
                else
                    wait = Held(d, boat, target, SubPosture.Approach, why);
                wait.NightWait = true;
                return wait;
            }
            if (target != null)
            {
                Decision engage = Engage(picture, d, boat, m, target, torpedo, fireNm, toTarget, ambush, diesel, same: m.TargetKey == target.Key);
                m.TargetKey = target.Key;
                m.TargetAt = SalvoPlanner.Predict(target, 0);
                m.TargetSeen = now - target.AgeMinutes;
                return engage;
            }
            // A target lost: searched for where it was last seen (led along its course while it was).
            if (m.TargetAt is GeoPoint lost && now - m.TargetSeen <= d.SubSearchMinutes)
                return Approach(d, boat, m, null, lost, diesel, $"its target lost {now - m.TargetSeen:0} min ago: searches where it was last seen, for {d.SubSearchMinutes:0} min at most");
            m.TargetKey = null;
            m.TargetAt = null;
            return Patrol(d, boat, m, m.Posture == null || m.Posture == SubPosture.Patrol ? "its patrol" : "back to its patrol: no target known");
        }

        // A target engaged: an SSGN to its missiles' reach, a torpedo boat to its torpedoes', firing once it may.
        private static Decision Engage(BattlePicture picture, Doctrine d, UnitPicture boat, SubMemory m, ContactPicture target, WeaponPicture torpedo, double fireNm,
            double toTarget, GeoPoint? ambush, bool diesel, bool same)
        {
            double now = picture.Minutes;
            string name = NameOf(target);
            // An SSGN: its missiles' reach, held there; its fire is the salvos' (package B). Its torpedoes still fire when it is in their reach.
            WeaponPicture missile = boat.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.AtShips && w.Rounds > 0 && w.RangeNm > 0).OrderByDescending(w => w.RangeNm).FirstOrDefault();
            // ((1.0.1 subharpoon) Its missiles held off this target (a force that could hunt it back, not worth giving itself
            // away for: HuntsBack): no SSGN's stand-off; it goes in as a torpedo boat.)
            if (missile != null && target.Kind == TrackKind.Surface && HuntsBack(picture, d, boat, m, target) != null)
                missile = null;
            if (missile != null && target.Kind == TrackKind.Surface && missile.RangeNm * SsgnCloseShare > fireNm && toTarget > fireNm + AttackMarginNm)
            {
                double keep = missile.RangeNm * SsgnCloseShare;
                // (Holding, it lets a moving target open SsgnSlackShare of its reach before it closes again: no flip-flop each minute.)
                // (((Package E) Trailing too: an SSGN of a doctrine that trails stays on its trail through the same slack.))
                double slack = m.Posture == SubPosture.Attack && (m.Held || d.SsgnTrails) && same ? missile.RangeNm * SsgnSlackShare : 0;
                if (toTarget > keep + ArrivedNm + slack)
                {
                    GeoPoint at = SalvoPlanner.Predict(target, 0);
                    GeoPoint aim = GeoPoint.Offset(at, GeoPoint.DistanceNm(at, boat.Position) >= 0.1 ? GeoPoint.BearingDeg(at, boat.Position) : boat.CourseDeg + 180, keep);
                    return Approach(d, boat, m, target, aim, diesel, $"an SSGN: closes to {keep:0} nm of {name}, its {missile.Ammo} reaching {missile.RangeNm:0} nm (its fire the salvos')");
                }
                // ((Package E: the SSGN trail) A doctrine whose SSGNs trail (the VMF's Echo IIs, Charlies, Oscars): at a
                // carrier group under way (its carrier identified, or inferred at its formation's centre), it keeps at that reach of where the
                // carrier will be TrailLeadMinutes on, at the least telegraph that keeps up, rather than hold a box the carrier steams away
                // from before its side's salvo is ready.)
                if (d.SsgnTrails && target.SpeedKn is double kn && kn >= TrailLeastKn
                    && (target.Identified && target.Role == ContactRole.Carrier || BattleOdds.AtFormationCentre(picture, d, target)))
                {
                    // (At its range now when nearer than that reach: it never opens the range to trail.)
                    double trail = Math.Min(keep, toTarget);
                    GeoPoint ahead = SalvoPlanner.Predict(target, TrailLeadMinutes);
                    GeoPoint aim = GeoPoint.Offset(ahead, GeoPoint.DistanceNm(ahead, boat.Position) >= 0.1 ? GeoPoint.BearingDeg(ahead, boat.Position) : boat.CourseDeg + 180, trail);
                    int keepUp = Limited(Enumerable.Range(BattleOrders.AheadHalf, BattleCommander.Flank - BattleOrders.AheadHalf + 1)
                                             .FirstOrDefault(t => SpeedAt(boat, t) >= kn * TrailSpeedMargin) is int t && t > 0 ? t : SprintOf(d, boat), boat);
                    return new Decision
                    {
                        To = SubPosture.Attack, Target = target, Aim = aim, Contact = keepUp, Sprint = keepUp, Depth = DepthOf(d, boat, SubPosture.Attack),
                        Reason = $"an SSGN in its missiles' reach of {name} ({toTarget:0} nm), making {kn:0} kn: trails it at {trail:0} nm for its side's salvo, telegraph {keepUp}",
                    };
                }
                return Held(d, boat, target, SubPosture.Attack, $"an SSGN in its missiles' reach of {name} ({toTarget:0} nm): holds there, quiet, for its side's salvo");
            }
            if (torpedo == null)
                return Patrol(d, boat, m, $"no torpedo reaches {name}");
            double attackNm = Math.Max(fireNm * AttackShare, fireNm + AttackMarginNm);
            // (Attacking, it keeps on to AttackHysteresis times that: no flip-flop at the line.)
            if (m.Posture == SubPosture.Attack && same)
                attackNm *= AttackHysteresis;
            // ((Allied battle AI, package 2) Kept clear of its friends (KeepClear.Torpedo): no torpedo is fired while a
            // friend's submarine is within KeepClear.AswNm of the target, nor a friend's surface ship when the target is a ship or the
            // torpedo also takes ships (a homing torpedo takes what it finds first). Tried again at each look, told once a spell
            // (Decision.ClearNote, Carry). An enemy side has no friends: never held.
            // (Asked before its attack and its own shot (the `engaged` one below), and it waits out of its game
            // AI's way: within its attack range, or within TorpedoKeepOffNm beyond its torpedo's reach, it goes to and holds that far off
            // the target, outside its reach, where the game's own submarine AI fires nothing by itself (AI._allowedTargetsForSubmarine-
            // Torpedoes), quiet: Ahead Slow, its approach depth, as a boat in ambush (Held). Held ClearHeldMinutes on it, it picks
            // another target, if it has one (Decide). It goes in again once the target is clear. Only for a picture with friends: the
            // enemy's boats never come here, nor is anything worked out for them.)
            // (With a band (ClearHoldSlackNm) once it holds off this target (ClearHolding): a target running
            // away doesn't flip it between its approach's sprint and Ahead Slow at the edge, nor between holding and moving.)
            if (picture.Friends.Count > 0)
            {
                bool holding = m.ClearHolding == target.Key;
                m.ClearHolding = null;
                if (KeepClear.Torpedo(picture, SalvoPlanner.Predict(target, 0), target.Kind == TrackKind.Surface || torpedo.AtShips) is KeepClear.Held clear)
                {
                    double keepNm = torpedo.RangeNm + TorpedoKeepOffNm, slack = holding ? ClearHoldSlackNm : 0;
                    if (toTarget <= Math.Max(attackNm, keepNm) + ArrivedNm + slack)
                    {
                        m.ClearHeld ??= new Dictionary<string, double>();
                        if (!m.ClearHeld.ContainsKey(target.Key))
                            m.ClearHeld[target.Key] = now;
                        m.ClearHolding = target.Key;
                        Decision held;
                        if (Math.Abs(toTarget - keepNm) > ArrivedNm + (holding && m.Held ? slack : 0))
                        {
                            GeoPoint at = SalvoPlanner.Predict(target, 0);
                            held = new Decision
                            {
                                To = SubPosture.Approach, Target = target, Contact = BattleOrders.AheadSlow, Sprint = BattleOrders.AheadSlow, Depth = DepthOf(d, boat, SubPosture.Approach),
                                Aim = GeoPoint.Offset(at, GeoPoint.DistanceNm(at, boat.Position) >= 0.1 ? GeoPoint.BearingDeg(at, boat.Position) : boat.CourseDeg + 180, keepNm),
                                Reason = $"to {keepNm:0} nm off {name}, outside its torpedoes' reach ({toTarget:0.0} nm now), quiet, its fire held: {clear.Text}",
                            };
                        }
                        else
                            held = Held(d, boat, target, SubPosture.Approach, $"holds {toTarget:0.0} nm off {name}, outside its torpedoes' reach, quiet, its fire held: {clear.Text}");
                        held.ClearNote = $"{boat.Name}: holds its fire on {name} {toTarget:0.0} nm off, quiet outside its torpedoes' reach: {clear.Text}";
                        return held;
                    }
                }
                else
                    m.ClearHeld?.Remove(target.Key);
            }
            if (toTarget > attackNm)
            {
                if (ambush is GeoPoint lie)
                {
                    if (GeoPoint.DistanceNm(boat.Position, lie) <= ArrivedNm)
                        return Held(d, boat, target, SubPosture.Approach, $"lies in ambush on {name}'s track ({toTarget:0} nm off, too fast to chase)");
                    return Approach(d, boat, m, target, lie, diesel, $"too slow to catch {name}: to an ambush where its track passes nearest");
                }
                GeoPoint intercept = Intercept(boat.Position, ApproachKn(d, boat, diesel), SalvoPlanner.Predict(target, 0), target.CourseDeg, target.SpeedKn)?.Aim ?? SalvoPlanner.Predict(target, 0);
                return Approach(d, boat, m, target, intercept, diesel,
                                $"approaches {name} {toTarget:0} nm off{(target.AgeMinutes > 0 ? $" (its track {target.AgeMinutes:0} min old)" : "")} on intercept geometry, its torpedoes firing within {fireNm:0} nm");
            }
            // Attack: straight in, firing once it may.
            int contact = Limited(d.AttackTelegraph, boat);
            var decision = new Decision
            {
                To = SubPosture.Attack, Target = target, Aim = Intercept(boat.Position, SpeedAt(boat, contact), SalvoPlanner.Predict(target, 0), target.CourseDeg, target.SpeedKn)?.Aim ?? SalvoPlanner.Predict(target, 0),
                Contact = contact, Sprint = contact, Depth = DepthOf(d, boat, SubPosture.Attack),
            };
            bool live = target.AgeMinutes <= LiveMinutes + 1e-9, own = boat.OwnIdentified.Contains(target.Key), engaged = boat.Engaging.Contains(target.Key),
                 covered = boat.Covered.Contains(target.Key);
            if (engaged && now - m.LastShotAt >= d.ReattackMinutes - 1e-9)
            {
                // (Its own AI has fired at it (an engage task, or its torpedo running at it): a shot all the same, for the datum it leaves.)
                Shot(m, boat, target, now);
                decision.Reason = $"fires on {name} {toTarget:0.0} nm off (its own torpedo attack)";
            }
            else if (toTarget <= fireNm + 1e-9 && ShotReady(d, boat, m, target, now))
            {
                int shots = Math.Min(torpedo.Rounds, target.Identified && (target.Role == ContactRole.Carrier || target.Role == ContactRole.Amphibious) ? d.TorpedoSalvoHvu : d.TorpedoSalvo);
                decision.Shot = new TorpedoOrder
                {
                    GroupId = -1, Tag = boat.Tag, Name = boat.Name, TargetKey = target.Key, TargetName = name, Ammo = torpedo.Ammo, Shots = shots, RangeNm = toTarget,
                    Reason = $"within {fireNm:0} nm ({d.TorpedoFireShare:P0} of its {torpedo.RangeNm:0} nm), its track live, identified by its own sonar",
                };
                Shot(m, boat, target, now);
                decision.Reason = $"fires {shots} {torpedo.Ammo} at {name} {toTarget:0.0} nm off";
            }
            else
                decision.Reason = $"closes on {name} {toTarget:0.0} nm off to fire within {fireNm:0} nm"
                                  + (!live ? $" (its track {target.AgeMinutes:0} min old: no shot)" : !own ? " (not yet identified by its own sonar: no shot)"
                                      : covered ? " (another of its side's torpedoes running at it: no shot)"
                                      : now - m.LastShotAt < d.ReattackMinutes ? $" (fired {now - m.LastShotAt:0} min ago)" : "");
            return decision;
        }

        // A shot it may fire at this look (range aside): its track live, identified by its own sonar, no torpedo of its own nor of its side's
        // already on it, its re-attack time passed, a torpedo with rounds left.
        private static bool ShotReady(Doctrine d, UnitPicture boat, SubMemory m, ContactPicture target, double now) =>
            target.AgeMinutes <= LiveMinutes + 1e-9 && boat.OwnIdentified.Contains(target.Key) && !boat.Engaging.Contains(target.Key) && !boat.Covered.Contains(target.Key)
            && now - m.LastShotAt >= d.ReattackMinutes - 1e-9 && Torpedo(boat) != null;

        private static void Shot(SubMemory m, UnitPicture boat, ContactPicture target, double now)
        {
            (m.PreviousShotAt, m.PreviousShotFrom, m.PreviousShotName) = (m.LastShotAt, m.ShotAt, m.ShotName);
            m.LastShotAt = now;
            m.ShotAt = boat.Position;
            m.ShotName = NameOf(target);
        }

        // Its target: of the contacts it knows (classified, not older than SubStaleMinutes) the one its doctrine puts first over the
        // distance, within its reach (a nuclear boat SubApproachNm, a diesel one DieselApproachNm; its current one a quarter farther) and
        // one it can catch, or (a diesel boat with Ambush) whose track passes within AmbushNm ahead of it (`ambush`: where).
        private static ContactPicture BestTarget(BattlePicture picture, Doctrine d, UnitPicture boat, SubMemory m, List<ContactPicture> known, bool diesel, out GeoPoint? ambush)
        {
            ambush = null;
            ContactPicture best = null;
            double bestScore = 0;
            // (An SSGN goes after a ship out to its missiles' reach: it need only close to that.)
            double missileNm = boat.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.AtShips && w.Rounds > 0).Select(w => w.RangeNm).DefaultIfEmpty(0).Max();
            double reach = diesel ? d.DieselApproachNm : d.SubApproachNm, speed = ApproachKn(d, boat, diesel);
            foreach (ContactPicture c in known)
            {
                if (!c.Classified || c.AgeMinutes > d.SubStaleMinutes + 1e-9 || c.Kind == TrackKind.Air)
                    continue;
                if (c.Kind == TrackKind.Submarine && (!d.SubsHuntSubs || diesel))
                    continue;
                double weight = d.SubPriorityOf(c, picture);
                if (weight <= 0)
                    continue;
                GeoPoint at = SalvoPlanner.Predict(c, 0);
                double nm = GeoPoint.DistanceNm(boat.Position, at);
                double within = Math.Max(reach, c.Kind == TrackKind.Surface ? missileNm : 0) * (c.Key == m.TargetKey ? 1.25 : 1);
                GeoPoint? lie = null;
                if (Intercept(boat.Position, speed, at, c.CourseDeg, c.SpeedKn) == null || nm > within)
                {
                    // (It can't catch it, or it is beyond its reach: an ambush on its track (it comes to the boat: from any distance, reaching
                    // the point nearest it within AmbushLeadMinutes), or none.)
                    if (!(diesel && d.Ambush && Ambush(boat.Position, speed, at, c.CourseDeg, c.SpeedKn, d.AmbushNm, AmbushLeadMinutes) is GeoPoint point))
                        continue;
                    lie = point;
                }
                double score = weight / (1 + nm / BattleCommander.DistanceScaleNm) * (c.Key == m.TargetKey ? BattleCommander.StickFactor : 1);
                if (best == null || score > bestScore)
                {
                    (best, bestScore) = (c, score);
                    ambush = lie;
                }
            }
            return best;
        }

        // ((Package E) A boat sent at us: approaching or attacking, or clearing its datum after a shot of its own
        // (not one evading only because it is hunted): its campaign group counts in the fight (BattleSession.SentAtUs, BattleExit).
        public static bool SentAtUs(SubMemory m) =>
            m.Posture == SubPosture.Approach || m.Posture == SubPosture.Attack || m.Posture == SubPosture.Evade && !double.IsNegativeInfinity(m.LastShotAt);

        // Its torpedo: the longest-reaching with rounds left.
        public static WeaponPicture Torpedo(UnitPicture boat) =>
            boat.Weapons.Where(w => w.Kind == WeaponKind.Torpedo && w.Rounds > 0 && w.RangeNm > 0).OrderByDescending(w => w.RangeNm).ThenBy(w => w.Ammo, StringComparer.Ordinal).FirstOrDefault();

        // What hunts it: the other side's units it holds live within SubHuntedNm of it (not its target, nor a merchant, a landing ship or a
        // carrier it stalks). (Only what hunts it: a warship closing on it (its track heading within ClosingDeg of it at 3 kn or more) or
        // within CloseByNm; an aircraft identified as an ASW one (a helicopter, a patrol aircraft: not a CAP fighter, nor an AEW aircraft), or
        // an unidentified one within CloseByNm (low over it). A carrier's screen holding its station and a CAP overhead don't: a boat on an
        // attack fires through them.)
        // (A warship steaming within WithFormationDeg of its target's course, or of a carrier's, landing ship's
        // or merchant's it holds within FormationNm of it, moves with its formation: a screen on the target's track, not prosecuting the boat
        // (else every ambush on a screened track breaks off as the forward screen comes down it). A quiet boat (`quiet`: approaching, lying in
        // ambush or on patrol, no torpedo coming at it, not hit) counts ships within CloseByNm, and a ship closing on it off any formation's
        // course within QuietClosingNm. With no target or carrier near, a ship also moves with its formation when another warship it
        // holds within GroupNm of it steams within WithFormationDeg of its course and isn't itself closing on the boat (its own group's track:
        // the side's tracks alone, it knows no group; two ships closing together are a hunting pair, not a formation).)
        public const double ClosingDeg = 45, CloseByNm = 2, QuietClosingNm = 4, WithFormationDeg = 30, FormationNm = 25, GroupNm = 10;

        private static List<GeoPoint> Hunters(BattlePicture picture, Doctrine d, UnitPicture boat, List<ContactPicture> known, ContactPicture target, bool quiet)
        {
            bool Near(ContactPicture c, double nm) => c.AgeMinutes <= LiveMinutes + 1e-9 && GeoPoint.DistanceNm(c.Position, boat.Position) <= nm + 1e-9;
            double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
            bool Closing(ContactPicture c) =>
                c.CourseDeg is double course && c.SpeedKn is double kn && kn >= 3 && GeoPoint.DistanceNm(c.Position, boat.Position) >= 0.1
                && Off(course, GeoPoint.BearingDeg(c.Position, boat.Position)) <= ClosingDeg;
            bool WithFormation(ContactPicture c) =>
                c.CourseDeg is double course
                && known.Concat(target == null ? Enumerable.Empty<ContactPicture>() : new[] { target })
                    .Where(f => f == target || f.Kind == TrackKind.Surface && f.Identified
                                && (f.Role == ContactRole.Carrier || f.Role == ContactRole.Amphibious || f.Role == ContactRole.Merchant)
                                && GeoPoint.DistanceNm(f.Position, c.Position) <= FormationNm)
                    .Any(f => f.CourseDeg is double theirs && f.SpeedKn is double kn && kn >= 3 && Off(course, theirs) <= WithFormationDeg)
                || c.CourseDeg is double own
                && known.Any(f => f != c && f.Kind == TrackKind.Surface && f.Classified && f.AgeMinutes <= LiveMinutes + 1e-9 && GeoPoint.DistanceNm(f.Position, c.Position) <= GroupNm
                                  && f.CourseDeg is double theirs && f.SpeedKn is double kn && kn >= 3 && Off(own, theirs) <= WithFormationDeg && !Closing(f));
            IEnumerable<ContactPicture> ships = known.Where(c => c.Kind == TrackKind.Surface && c.Classified && c.Key != target?.Key
                                                                 && !(c.Identified && (c.Role == ContactRole.Merchant || c.Role == ContactRole.Amphibious || c.Role == ContactRole.Carrier))
                                                                 && Near(c, d.SubHuntedNm)
                                                                 && (Near(c, CloseByNm) || (!quiet || Near(c, QuietClosingNm)) && Closing(c) && !WithFormation(c)));
            IEnumerable<ContactPicture> aircraft = picture.AirTracks.Concat(known.Where(c => c.Kind == TrackKind.Air))
                .Where(c => c.Identified ? c.AirAsw && Near(c, d.SubHuntedNm) : Near(c, CloseByNm));
            return ships.Concat(aircraft).Select(c => c.Position).ToList();
        }

        private static Decision Approach(Doctrine d, UnitPicture boat, SubMemory m, ContactPicture target, GeoPoint aim, bool diesel, string why)
        {
            double now = m.Clock;
            // The cadence: a sprint leg, then a drift to listen (Ahead Slow), by its doctrine and propulsion.
            double sprint = diesel ? d.DieselSprintMinutes : d.SprintMinutes, drift = diesel ? d.DieselDriftMinutes : d.DriftMinutes;
            if (m.Posture != SubPosture.Approach || double.IsNegativeInfinity(m.PhaseSince))
                (m.Drifting, m.PhaseSince) = (false, now);
            else if (now - m.PhaseSince >= (m.Drifting ? drift : sprint) - 1e-9)
                (m.Drifting, m.PhaseSince) = (!m.Drifting, now);
            int fast = SprintOf(d, boat);
            // ((1.0.1 subsprint) No sprint leg with the enemy's ASW known within SprintQuietNm of it (AswNear): its sprint at Ahead Slow too.)
            bool quiet = !m.Drifting && m.QuietFor != null;
            return new Decision
            {
                To = SubPosture.Approach, Target = target, Aim = aim, Cadence = true, Sprint = m.Drifting || quiet ? BattleOrders.AheadSlow : fast,
                Contact = BattleOrders.AheadSlow, Depth = DepthOf(d, boat, SubPosture.Approach),
                Reason = $"{why}; {(m.Drifting ? $"drifting to listen ({drift:0} min at Ahead Slow)" : quiet ? $"no sprint with {m.QuietFor} within {SprintQuietNm:0} nm: Ahead Slow" : $"sprinting ({sprint:0} min at telegraph {fast})")}",
            };
        }

        // ((1.0.1 subsprint) The enemy's ASW within SprintQuietNm of the boat as its side knows it: a warship classified and seen within its
        // doctrine's SubStaleMinutes (not a merchant, a landing ship nor a carrier it stalks, nor one identified with no ASW at all), or an
        // aircraft identified as an ASW one; the nearest's name, null: none. A boat hunted but not yet shot at (no torpedo seen coming, not
        // hit, this battle: SubMemory.ShotAtUs) evades at HuntedEvadeTelegraph at most, quieter than its doctrine's run; after its own shot
        // (its datum known) or once shot at, at its doctrine's.)
        public const double SprintQuietNm = 10;
        public const int HuntedEvadeTelegraph = BattleOrders.AheadStandard;

        // ((1.0.1 subharpoon; a player: "I love fishing for Harpoon strikes from submarines with a Udaloy, quick and easy ASW") Why a boat
        // keeps its anti-ship missiles off `target` (null: it may fire them), as a captain not yet found would: a launch gives him away.
        // - Found already (a torpedo coming at it, hit, shot at in this battle, or hunted within its doctrine's EvadeMinutes): it may fire.
        // - Within its torpedoes' firing range of the target (its doctrine's TorpedoFireShare of their reach): torpedoes, not missiles.
        // - A target worth giving itself away for (identified as a carrier, a capital ship, a landing ship or a merchant: a convoy's): it
        //   may fire.
        // - Else its force's ASW as its side knows it (BattleOdds.Cluster: each ship's rating identified, the stand-in's not) at its
        //   doctrine's SubMissileHuntBackAsw or more: held; a force that can't hunt it back may be fired at.
        // After a missile salvo it clears its datum as after a torpedo shot (SubMemory.MissileFired, Decide's Evade). The salvo planner leaves such a
        // boat out of its salvos (SalvoPlanner.PlanAt), and the game's own submarine missile fire at that target is held
        // (MissileHolds, BattleSession.HoldsAntiShipFire).
        public static string HoldsMissiles(BattlePicture picture, Doctrine d, UnitPicture boat, SubMemory m, ContactPicture target)
        {
            if (Found(picture, d, boat, m))
                return null;
            double nm = GeoPoint.DistanceNm(boat.Position, target.Position);
            if (Torpedo(boat) is WeaponPicture torpedo && target.Kind == TrackKind.Surface && nm <= torpedo.RangeNm * d.TorpedoFireShare + 1e-9)
                return $"within its torpedoes' reach of {NameOf(target)} ({nm:0.0} nm): torpedoes, not missiles that give it away";
            return HuntsBack(picture, d, boat, m, target);
        }

        private static bool Found(BattlePicture picture, Doctrine d, UnitPicture boat, SubMemory m) =>
            boat.Inbound > 0 || boat.BattleDamage > 0.005 || m != null && (m.ShotAtUs || picture.Minutes - m.HuntedAt < d.EvadeMinutes);

        // ((1.0.1 subharpoon) HoldsMissiles without its torpedo clause: the target's force could hunt a boat not yet found back and
        // isn't worth giving itself away for (null: it may fire missiles). Engage then sails the boat as a torpedo boat, to its torpedoes'
        // reach, not to its missiles' (an SSGN's) to hold there all battle.)
        public static string HuntsBack(BattlePicture picture, Doctrine d, UnitPicture boat, SubMemory m, ContactPicture target)
        {
            if (Found(picture, d, boat, m))
                return null;
            if (target.Identified && (target.Role == ContactRole.Carrier || target.Role == ContactRole.Amphibious || target.Role == ContactRole.Merchant || target.Capital))
                return null;
            // (Only its ships within the doctrine's SubHuntBackNm of the boat: farther off they can't come back at it.)
            double asw = BattleOdds.Cluster(picture, d, target).Where(c => c.Kind == TrackKind.Surface && GeoPoint.DistanceNm(c.Position, boat.Position) <= d.SubHuntBackNm + 1e-9)
                .Sum(c => c.Identified ? c.Rating?.Asw ?? 0 : picture.UnknownSurface.Rating.Asw);
            return asw >= d.SubMissileHuntBackAsw - 1e-9
                ? $"{NameOf(target)}'s force could hunt it back (its ASW {asw:0} within {d.SubHuntBackNm:0} nm, as its side knows it) and isn't worth giving itself away for"
                : null;
        }

        // ((1.0.1 subharpoon) Each of the side's boats with anti-ship missiles and the targets it holds them off (HoldsMissiles), for the
        // Game layer's hold of the game's own submarine missile fire.)
        public static IEnumerable<(string Boat, string Target)> MissileHolds(BattlePicture picture, CommanderMemory memory)
        {
            foreach (UnitPicture boat in picture.Submarines.Where(b => b.Weapons.Any(w => w.Kind == WeaponKind.AntiShip && w.AtShips && w.Rounds > 0)))
            {
                Doctrine d = Doctrine.Of(boat.Nation);
                memory.Subs.TryGetValue(boat.Tag, out SubMemory m);
                foreach (ContactPicture target in BattleOdds.Targets(picture, d))
                    if (HoldsMissiles(picture, d, boat, m, target) != null)
                        yield return (boat.Tag, target.Key);
            }
        }

        private static string AswNear(BattlePicture picture, Doctrine d, UnitPicture boat, List<ContactPicture> known) =>
            known.Where(c => c.Kind == TrackKind.Surface && c.Classified
                             && !(c.Identified && (c.Role == ContactRole.Merchant || c.Role == ContactRole.Amphibious || c.Role == ContactRole.Carrier || c.Rating?.Asw == 0)))
                .Concat(picture.AirTracks.Concat(known.Where(c => c.Kind == TrackKind.Air)).Where(c => c.Identified && c.AirAsw))
                .Where(c => c.AgeMinutes <= d.SubStaleMinutes + 1e-9 && GeoPoint.DistanceNm(c.Position, boat.Position) <= SprintQuietNm + 1e-9)
                .OrderBy(c => GeoPoint.DistanceNm(c.Position, boat.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).Select(NameOf).FirstOrDefault();

        private static Decision Held(Doctrine d, UnitPicture boat, ContactPicture target, SubPosture posture, string why) =>
            new Decision
            {
                To = posture, Target = target, Hold = true, Contact = BattleOrders.AheadSlow, Sprint = BattleOrders.AheadSlow, Depth = DepthOf(d, boat, posture), Reason = why,
            };

        private static Decision Patrol(Doctrine d, UnitPicture boat, SubMemory m, string why) =>
            new Decision { To = SubPosture.Patrol, Return = m.Moved, Contact = BattleOrders.AheadSlow, Sprint = null, Depth = DepthOf(d, boat, SubPosture.Patrol), Reason = why };

        private static Decision Evade(Doctrine d, UnitPicture boat, SubMemory m, List<GeoPoint> from, string why, bool quieter = false)
        {
            bool diesel = boat.Battery != null;
            // (Away from what it clears: straight away, 30° off it to one side (by its tag, so that two boats don't sail one line).)
            double away = from == null || from.Count == 0 ? boat.CourseDeg + 90 : BattleCommander.AwayFrom(boat.Position, from);
            double turn = (boat.Tag ?? "").Sum(ch => ch) % 2 == 0 ? 30 : -30;
            if (from != null && from.Count > 0)
                m.HuntedFrom = from;
            // ((1.0.1 subsprint) Hunted, not yet shot at: no faster than HuntedEvadeTelegraph.)
            int run = diesel ? d.DieselEvadeTelegraph : d.EvadeTelegraph;
            int fast = Limited(quieter ? Math.Min(run, HuntedEvadeTelegraph) : run, boat);
            return new Decision
            {
                To = SubPosture.Evade, Aim = GeoPoint.Offset(boat.Position, away + turn, diesel ? EvadeDieselNm : EvadeNm), Sprint = fast, Contact = fast, Depth = DepthOf(d, boat, SubPosture.Evade),
                Reason = $"{why}: away, deep, at telegraph {fast}{(quieter && fast < Limited(run, boat) ? " (not yet shot at: quietly)" : "")} for {d.EvadeMinutes:0} min",
            };
        }

        private static Decision Leave(Doctrine d, UnitPicture boat, List<ContactPicture> known, string why, bool final = false)
        {
            bool diesel = boat.Battery != null;
            List<GeoPoint> threats = known.Where(c => c.Kind != TrackKind.Air && c.AgeMinutes <= d.SubStaleMinutes).Select(c => c.Position).ToList();
            GeoPoint aim;
            string where;
            if (threats.Count > 0)
            {
                aim = GeoPoint.Offset(boat.Position, BattleCommander.AwayFrom(boat.Position, threats), BattleExit.GoneNm);
                where = "away from what its side knows";
            }
            else if (boat.PlanExit is GeoPoint exit)
                (aim, where) = (exit, "on its plan's way out");
            else if (boat.PlanHold is GeoPoint hold && GeoPoint.DistanceNm(hold, boat.Position) > ArrivedNm)
                (aim, where) = (hold, "back to where its plan holds");
            else
                (aim, where) = (GeoPoint.Offset(boat.Position, boat.CourseDeg, BattleExit.GoneNm), "on along its course");
            int slow = diesel ? (boat.Battery < 0.4 ? BattleOrders.AheadSlow : BattleOrders.AheadHalf) : BattleOrders.AheadStandard;
            return new Decision
            {
                To = SubPosture.Withdraw, Aim = aim, Final = final, Sprint = slow, Contact = slow, Depth = DepthOf(d, boat, SubPosture.Withdraw), Reason = $"{why}: withdraws {where}",
            };
        }

        // The dwell is none (a boat's postures follow what its side holds, each with its own hysteresis); the memory and the orders.
        private static void Carry(BattlePicture picture, Doctrine d, UnitPicture boat, SubMemory m, Decision decision, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            SubPosture from = m.Posture ?? SubPosture.Patrol;
            if (m.Posture == null)
            {
                orders.Add(new SubPostureOrder { GroupId = -1, Tag = boat.Tag, Name = boat.Name, Doctrine = d.Name, From = from, To = from, Reason = $"taken in hand ({boat.Intent}, {(boat.Battery == null ? "nuclear" : $"diesel, battery {boat.Battery:P0}")}), on its plan's way" });
                m.Posture = from;
            }
            bool changed = decision.To != from;
            if (changed)
            {
                orders.Add(new SubPostureOrder { GroupId = -1, Tag = boat.Tag, Name = boat.Name, Doctrine = d.Name, From = from, To = decision.To, Reason = decision.Reason });
                m.Posture = decision.To;
                m.Since = now;
                if (decision.To != SubPosture.Approach)
                    m.PhaseSince = double.NegativeInfinity;
            }
            // ((Package J) A wait for darkness told once, also when its posture stays (a boat already approaching).)
            if (decision.NightWait && !m.NightWaitTold)
            {
                m.NightWaitTold = true;
                if (!changed)
                    orders.Add(new SubPostureOrder { GroupId = -1, Tag = boat.Tag, Name = boat.Name, Doctrine = d.Name, From = from, To = from, Reason = decision.Reason });
            }
            // ((Allied battle AI, package 2) A shot held clear of a friend: told once a spell.)
            if (decision.ClearNote != null && !m.ClearTold)
                orders.Add(new KeepClearNote { Text = decision.ClearNote });
            m.ClearTold = decision.ClearNote != null;
            m.Final |= decision.Final;
            var order = new SubOrder
            {
                GroupId = -1, Tag = boat.Tag, Name = boat.Name, Posture = decision.To, Sprint = decision.Sprint, Contact = decision.Contact, Depth = decision.Depth,
                // ((Package L6; the sixth test: "Approach, re-aimed" for 55 min, the boat's range never told) Its target and range in it.)
                Reason = changed ? decision.Reason
                    : $"{decision.To}, re-aimed" + (decision.Target is ContactPicture on
                        ? $" on {NameOf(on)} {GeoPoint.DistanceNm(boat.Position, SalvoPlanner.Predict(on, 0)):0} nm off{(on.AgeMinutes > 0.5 ? $" (its track {on.AgeMinutes:0} min old)" : "")}"
                        : decision.To == SubPosture.Approach ? " (searching where its target was last seen)" : ""),
            };
            bool moves = false;
            if (decision.Hold)
            {
                if (changed || !m.Held)
                {
                    order.Hold = true;
                    moves = true;
                    m.Held = true;
                    m.Aim = boat.Position;
                    m.Moved = true;
                }
            }
            else if (decision.Aim is GeoPoint aim)
            {
                m.Held = false;
                double there = GeoPoint.DistanceNm(boat.Position, aim);
                double reaim = decision.To == SubPosture.Attack ? AttackReaimNm : Math.Max(ReaimNm, ReaimShare * there);
                // ((Package L5; the fifth test: the SSN "re-aimed" at 31, 32, 33 and 35 min, sprint telegraph 4 each time, its target's
                // track jumping about) An approach is re-aimed no oftener than ReaimMinutes, its target's track moving or not, unless its
                // way is flown (or its sprint and drift change: the cadence's own order).)
                bool due = decision.To != SubPosture.Approach || now - m.AimedAt >= ReaimMinutes - 1e-9 || m.Sprint != decision.Sprint;
                if (changed || m.Aim == null || due && GeoPoint.DistanceNm(m.Aim.Value, aim) >= reaim || !boat.HasWay && there > ArrivedNm)
                {
                    order.To = aim;
                    moves = true;
                    m.Aim = aim;
                    m.AimedAt = now;
                    m.Moved = true;
                }
            }
            else
            {
                m.Held = false;
                if (decision.Return && m.Moved)
                {
                    order.Return = true;
                    order.HoldsAt = boat.PlanHold;
                    order.ExitAt = boat.PlanExit;
                    order.Loop.AddRange(boat.PlanLoop);
                    order.PlanTelegraph = boat.PlanTelegraph;
                    moves = true;
                    m.Moved = false;
                }
                m.Aim = null;
            }
            order.Moves = moves;
            bool helm = m.Sprint != decision.Sprint || m.Contact != decision.Contact || m.Depth != decision.Depth;
            if (moves || helm || changed)
            {
                orders.Add(order);
                (m.Sprint, m.Contact, m.Depth) = (decision.Sprint, decision.Contact, decision.Depth);
            }
            if (decision.Shot != null)
                orders.Add(decision.Shot);
        }

        // Where a boat at `from` making `speedKn` meets a target at `target` on `courseDeg` at `targetKn` (a flat sea over the battle's few
        // dozen miles): the first time t at which |target + u t - from| = v t, its point and minutes, the lead LeadCapMinutes at most (beyond:
        // where the target will be then); a target with no course or speed known: where it is. Null: it can't catch it (slower, and behind).
        public static (GeoPoint Aim, double Minutes)? Intercept(GeoPoint from, double speedKn, GeoPoint target, double? courseDeg, double? targetKn)
        {
            double nm = GeoPoint.DistanceNm(from, target);
            if (!(courseDeg is double course) || !(targetKn is double u) || u < 0.5)
                return speedKn <= 0 ? ((GeoPoint, double)?)null : (target, nm / speedKn * 60);
            double bearing = nm < 1e-6 ? 0 : GeoPoint.BearingDeg(from, target) * Math.PI / 180, c = course * Math.PI / 180;
            double rx = nm * Math.Sin(bearing), ry = nm * Math.Cos(bearing), ux = u * Math.Sin(c), uy = u * Math.Cos(c);
            double a = ux * ux + uy * uy - speedKn * speedKn, b = 2 * (rx * ux + ry * uy), cc = rx * rx + ry * ry;
            double hours;
            if (Math.Abs(a) < 1e-9)
            {
                if (b >= 0)
                    return null;
                hours = -cc / b;
            }
            else
            {
                double disc = b * b - 4 * a * cc;
                if (disc < 0)
                    return null;
                double root = Math.Sqrt(disc), t1 = (-b - root) / (2 * a), t2 = (-b + root) / (2 * a);
                double first = Math.Min(t1, t2), second = Math.Max(t1, t2);
                hours = first > 1e-9 ? first : second > 1e-9 ? second : -1;
                if (hours < 0)
                    return null;
            }
            double minutes = Math.Min(hours * 60, LeadCapMinutes);
            return (GeoPoint.Offset(target, course, u * minutes / 60), hours * 60);
        }

        // (A diesel boat's ambush) Where a target's track (from `target` on `courseDeg` at `targetKn`) passes nearest `from`, when that is
        // within `withinNm` of it, ahead of the target (reached within `leadMinutes`), and the boat can be there first at `speedKn`; null: none.
        public static GeoPoint? Ambush(GeoPoint from, double speedKn, GeoPoint target, double? courseDeg, double? targetKn, double withinNm, double leadMinutes = double.MaxValue)
        {
            if (!(courseDeg is double course) || !(targetKn is double u) || u < 0.5)
                return null;
            double nm = GeoPoint.DistanceNm(target, from);
            double bearing = nm < 1e-6 ? 0 : GeoPoint.BearingDeg(target, from) * Math.PI / 180, c = course * Math.PI / 180;
            // (From the target: the boat at r; the target runs along unit vector e; the nearest point is r·e along it.)
            double rx = nm * Math.Sin(bearing), ry = nm * Math.Cos(bearing), along = rx * Math.Sin(c) + ry * Math.Cos(c);
            if (along <= 0 || along / u * 60 > leadMinutes + 1e-9)
                return null;
            GeoPoint nearest = GeoPoint.Offset(target, course, along);
            double off = GeoPoint.DistanceNm(nearest, from);
            if (off > withinNm + 1e-9 || speedKn <= 0)
                return null;
            // (AmbushOffNm off the track, on the boat's own side of it (the water it came through), for a beam
            // shot: not on the track, where the forward screen steams over it.)
            GeoPoint lie = GeoPoint.Offset(nearest, off >= 0.1 ? GeoPoint.BearingDeg(nearest, from) : course + 90, AmbushOffNm);
            return GeoPoint.DistanceNm(from, lie) / speedKn > along / u + 1e-9 ? (GeoPoint?)null : lie;
        }

        public const double AmbushOffNm = 2;

        // Its approach's average speed: a sprint leg and a drift by its doctrine's cadence, on its best speed's telegraph shares.
        public static double ApproachKn(Doctrine d, UnitPicture boat, bool diesel)
        {
            double sprint = diesel ? d.DieselSprintMinutes : d.SprintMinutes, drift = diesel ? d.DieselDriftMinutes : d.DriftMinutes;
            return (sprint * SpeedAt(boat, SprintOf(d, boat)) + drift * SpeedAt(boat, BattleOrders.AheadSlow)) / Math.Max(1e-9, sprint + drift);
        }

        public static double SpeedAt(UnitPicture boat, int telegraph) => boat.MaxSpeedKn * TelegraphShare[Math.Max(0, Math.Min(TelegraphShare.Length - 1, telegraph))];

        // Its sprint telegraph: its doctrine's, a diesel boat's cut on a low battery (half below half charge, slow below 40 %).
        public static int SprintOf(Doctrine d, UnitPicture boat) => Limited(boat.Battery == null ? d.SprintTelegraph : d.DieselSprintTelegraph, boat);

        private static int Limited(int telegraph, UnitPicture boat) =>
            boat.Battery is double battery ? Math.Min(telegraph, battery < 0.4 ? BattleOrders.AheadSlow : battery < 0.5 ? BattleOrders.AheadHalf : telegraph) : telegraph;

        // The depth it holds in a contact state (the game's presets): listening just above the layer on patrol, its doctrine's side of the layer
        // to approach and attack, deep to evade, shallow to leave on a battery (snorkel depth near); never deeper than shallow over shallow water.
        public static int DepthOf(Doctrine d, UnitPicture boat, SubPosture posture)
        {
            int depth = posture switch
            {
                SubPosture.Approach or SubPosture.Attack => d.AttackBelowLayer ? BelowLayer : AboveLayer,
                SubPosture.Evade => Deep,
                SubPosture.Withdraw => boat.Battery != null ? Shallow : BelowLayer,
                _ => AboveLayer,
            };
            return boat.WaterM > 0 && boat.WaterM <= ShallowWaterM ? Math.Min(depth, Shallow) : depth;
        }

        private static string NameOf(ContactPicture target) =>
            target.Identified ? $"the {target.Name}" : target.Kind == TrackKind.Submarine ? "a submarine contact" : "a surface contact (unidentified)";
    }

    // (Package D) A submarine's posture (SubCommander).
    internal enum SubPosture
    {
        Patrol,
        Approach,
        Attack,
        Evade,
        Withdraw,
    }

    // (Package D) What the submarine commander keeps of one boat from one look to the next, for one battle: its posture and since when, its
    // target and where and when that was last seen, its cadence (drifting, since when), its last aim and helm, whether the commander moved it
    // off its plan (its way back then), its last shot (when, from where, at what), when it was last hunted and from where, a flat battery
    // charging, leaving for good. `Clock`: the look's battle minute (set by Plan).
    internal sealed class SubMemory
    {
        public SubPosture? Posture;
        public double Since = double.NegativeInfinity;
        public string TargetKey;
        public GeoPoint? TargetAt;
        public double TargetSeen;
        public bool Drifting;
        public double PhaseSince = double.NegativeInfinity;
        public GeoPoint? Aim;
        // ((Package L5) When its way was last given (its approach re-aimed no oftener than SubCommander.ReaimMinutes).)
        public double AimedAt = double.NegativeInfinity;
        public bool Moved, Held, Charging, Final;
        public int? Sprint, Contact, Depth;
        public double LastShotAt = double.NegativeInfinity, HuntedAt = double.NegativeInfinity;
        public GeoPoint? ShotAt;
        public string ShotName;
        public List<GeoPoint> HuntedFrom = new List<GeoPoint>();
        public double Clock;
        // ((1.0.1 subsprint) The enemy's ASW it knows within SubCommander.SprintQuietNm, as read at this look (null: none: it may sprint);
        // and whether a torpedo has come at it or it has been hit in this battle (its hunted evasion at its doctrine's run from then).)
        public string QuietFor;
        public bool ShotAtUs;
        // ((Package J) Its wait for darkness told (once).)
        public bool NightWaitTold;
        // ((Allied battle AI, package 2) Its torpedo shot held clear of a friend told (once a spell: KeepClear).)
        public bool ClearTold;
        // ((Allied battle AI, package 2) The targets its torpedo has been held at (each since when): after
        // SubCommander.ClearHeldMinutes on one it picks another, if it has one, and takes none of them again while it stays held
        // (a set: two held targets are not taken in turn). Null until it is first held (never for an enemy's
        // boat). ClearHolding: the target it held off at its last look (the hold's wider edges, ClearHoldSlackNm).)
        public Dictionary<string, double> ClearHeld;
        public string ClearHolding;
        // (The shot before the last, given back when the Game layer couldn't fire the last (Refused).)
        public double PreviousShotAt = double.NegativeInfinity;
        public GeoPoint? PreviousShotFrom;
        public string PreviousShotName;

        // (The Game layer, BattleSession.FireTorpedo) Its last shot not fired (its target no longer identified, no rounds, already firing):
        // forgotten, so that it neither evades nor waits to re-attack for a shot that never left.
        public void Refused() => (LastShotAt, ShotAt, ShotName) = (PreviousShotAt, PreviousShotFrom, PreviousShotName);

        // ((Package L3; the third test: an LA fired two Harpoons a minute at one target after another and kept closing) Its missile salvo
        // (SalvoPlanner, committed): a shot as a torpedo's is, at its last round's launch, so that it clears its datum after it (Decide's
        // Evade); and no salvo of its own again until that salvo's result is looked at (MissileAssessAt: its arrival and the doctrine's
        // AssessMinutes; SalvoPlanner.Shooters).
        public double MissileAssessAt = double.NegativeInfinity;

        public void MissileFired(double atMinutes, GeoPoint from, string targetName, double assessAt)
        {
            (PreviousShotAt, PreviousShotFrom, PreviousShotName) = (LastShotAt, ShotAt, ShotName);
            (LastShotAt, ShotAt, ShotName) = (atMinutes, from, targetName);
            MissileAssessAt = Math.Max(MissileAssessAt, assessAt);
        }
    }

    // (Package D) A submarine's posture changed (the decision log's line).
    internal sealed class SubPostureOrder : CommandOrder
    {
        public string Tag, Name, Doctrine;
        public SubPosture From, To;

        public override string Describe() => $"{Name} (submarine, {Doctrine}): {From} -> {To}, {Reason}";
    }

    // (Package D) A submarine's helm and way: its sprint telegraph (null: the game's own), the telegraph and depth preset it holds in a
    // contact state; and when it Moves, a way to `To` (Way: on deep water, the Game layer's), a hold where it is (Hold), or back to its plan
    // (Return: to HoldsAt and round its Loop, or on to ExitAt, at PlanTelegraph).
    internal sealed class SubOrder : CommandOrder
    {
        public string Tag, Name;
        public SubPosture Posture;
        public bool Moves, Hold, Return;
        public GeoPoint? To, HoldsAt, ExitAt;
        public readonly List<GeoPoint> Loop = new List<GeoPoint>();
        public int PlanTelegraph = BattleOrders.AheadSlow;
        public List<GeoPoint> Way;
        public int? Sprint;
        public int Contact, Depth;

        public override string Describe() =>
            $"{Name}: {(Hold ? "holds where it is" : Return ? "back to its plan" : To is GeoPoint to ? $"to {to}" : "its helm")}{MoveOrder.WayText(Way)}, "
            + $"sprint {(Sprint is int s ? $"telegraph {s}" : "the game's")}, in contact telegraph {Contact} depth preset {Depth} ({Reason})";
    }

    // (Package D) A torpedo shot: `Shots` of `Ammo` at its target (the Game layer's engage task, on the boat's own identified target, its
    // track live).
    internal sealed class TorpedoOrder : CommandOrder
    {
        public string Tag, Name, TargetKey, TargetName, Ammo;
        public int Shots;
        public double RangeNm;

        public override string Describe() => $"{Name}: fires {Shots} {Ammo} at {TargetName}, {RangeNm:0.0} nm off ({Reason})";
    }
}
