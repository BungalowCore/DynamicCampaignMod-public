using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package C: the air operations commander: scouting to find the
    // enemy (search sectors from the last known position); target choice by doctrine priority, not the first contact; strike packages
    // (strikers + escort fighters + EW/SEAD where the side has them) from carriers and airfields, joined to B's time-on-target; CAP zones
    // over the fleet on the threat axis; AEW kept up; re-strikes after rearming. The game's own CheckAirstrikeLaunch is stopped for the
    // side when the new AI is on)
    //
    // What the game does on its own (the game's code, 0.8.5, AI.HandleCarrierFunctions every 10 s, for a carrier, an airfield, a CVS or CVL of
    // a computer side whose deck AI is on; a CVS only while it leads its formation): AEW (one kept up, CheckAEWLaunch), CAP (its count
    // from the raids and missiles its table holds, at least two, CheckCAPLaunch; none at night without night sensors), interceptors
    // against raids inside its defence zone (MaintainAirDefence), a patrol aircraft (CheckMPALaunch), and every minute a strike
    // (CheckAirstrikeLaunch): on the FIRST hostile surface contact its table holds within 300 nm, Bomb type whatever the aircraft carry,
    // all-or-nothing sized to the target group's air defence (AirStrikeStates.AssigningAircraft), then 40 minutes before the next. Its CAP
    // stations sit on a threat bearing it works out from every hostile unit's true position (AI.CalculateThreatBearing).
    //
    // At each look of the side's commander (BattleSession.Commander, every minute of the battle's clock, after its groups' orders and
    // before its salvos) Plan gives the side's air orders from its picture (AirPicture: its decks, its aircraft up, its strikes, only its
    // own table's tracks):
    // 1. Its strikes settled (Settle): one over (the game's AirStrike finished) frees its target for a re-strike after the doctrine's
    //    RestrikeMinutes (its aircraft land and are readied again on the deck, the game's own); one not yet attacking whose target is gone
    //    from its side's plot (sunk or lost: it can't tell which) or whose track is older than StrikeAbortStaleMinutes is called back;
    //    so is one not on its way that has made no launch progress for FormUpGraceMinutes after its
    //    loadout's ready-up (the game's AssembleAndDepart would wait for ever for a launch a sunk deck or a dropped task never makes).
    // 2. CAP (Caps): each deck whose air ops the game runs gets its stations out on the threat axis its side knows (the nearest raid its
    //    table holds live within 1.5 x InterceptNm; else the enemy force nearest to reaching it; none: the game's own rotating stations),
    //    at the doctrine's CapNm (USN 120 nm: the outer air battle's barrier, its E-2C at two thirds of it; Soviet 25: the Yak-38's
    //    reach), never farther than 40 % of its fighters' radius nor beyond 80 % of the way to the threat, and
    //    CapSamMarginNm outside the SAMs of every enemy force its side knows within CapSamArcDeg of the bearing (OutsideSams: an
    //    identified class's SAM reach, else the unknown stand-in's); no room outside them, a close-in CAP over the fleet.
    //    The game's CheckCAPLaunch, AEW and MPA launches, interceptors and night rules are kept: the commander only aims them.
    //    ((Package F) With the carrier ops on (BattlePicture.DeckOps), DeckCommander plans each deck instead, right after: its AEW, CAP,
    //    patrol stations, deck alert, scrambles, reliefs and reserve, its scouts' survival; the game's own launches stopped there, its
    //    night rule kept; the searches and strikes below draw only on what its plan leaves free.)
    // 3. Search (Scout): with no live track on the enemy's ships for ScoutAfterMinutes (or since the battle began), and fewer than
    //    ScoutsUp of its search aircraft up, every ScoutEveryMinutes a sortie from the deck with the doctrine's preferred scout (USN: an
    //    S-3/P-3 before the E-2C, which stays the fleet's eye; Soviet: the Bear-D's reconnaissance loadout), out along a sector from the
    //    last known position (the best stale track led along its course) or else where its side believed us at the start, a cross leg
    //    to sweep it, and back; successive sorties fan out round the datum (SearchWay, ScoutFanDeg; CarrierSearch.FanDeg round a mere
    //    belief). This supersedes the 0.24.3 carrier search pairs (BattleSession.WatchCarrierSearches) while the commander runs: no
    //    duplicated launches.
    // 4. Strikes (Strike): at most MaxStrikes under way and one new a look; its targets the surface contacts its side has classified
    //    (BattleOdds.Targets, as its groups and salvos), live or up to StrikeStaleMinutes old, not under a strike of its own nor struck
    //    within RestrikeMinutes, by its doctrine's priority over their distance from its decks (a carrier first for the Soviets and the
    //    US Navy, as packages A and B); the first in reach of a loadout ready on its decks (not a deck still readying a strike) gets a
    //    package (PackageFor): the loadout with the most anti-ship missiles in reach (else bombs), from every deck holding it (carriers and
    //    airfields together); missiles to swamp the target's air defence (SalvoPlanner.Defence x StrikeFactor, at least MinSalvo; a bomb
    //    strike BombersPerAaw a point), escorts at EscortRatio against fighters its side knows (identified fighters near the target, a
    //    quarter of an identified carrier's class fighters: EnemyFighters), CapReserve fighters a deck kept for its CAP, more strikers for
    //    the fighters its escorts don't match (CapAttrition); everything at a carrier for an all-in doctrine; it waits on the best target
    //    while fewer than MinStrikeShare of that are ready. The game's own AirStrike flies it (its assembly, transit, attack run, retreat).
    // 5. Escorts (Escorts): held near their deck until the strike is on its way, then led 10 nm ahead of it but never nearer the target
    //    than the SAMs of its force as its side knows them and CapSamMarginNm, nor past its strikers' launch point (EscortStandOffNm), on
    //    a fighter that threatens it within 30 nm, home with the strike; at night only fighters that see air targets at night.
    // 6. Intercepts (Intercepts): its fighters up (CAP, interceptors; never a campaign flight: a raid's escort) on the identified raids
    //    its table holds live within InterceptNm of
    //    its ships or decks, one target a pair, strikers first, held while within 1.25 x that; a pair the game has engaged on its own is
    //    left to it. This supersedes the 0.24.3 carrier fighters (BattleSession.WatchCarrierFighters) while the commander runs.
    // A strike on its way with anti-ship missiles is a shooter of package B's salvos (Shooters: its launch point, its arrival there): the
    // ships' missiles are timed to arrive with its own (SalvoPlanner.Schedule).
    internal static partial class AirCommander
    {
        // A target's distance from its decks discounts its priority: weight / (1 + nm / DistanceScaleNm). A strike takes StrikeCap
        // aircraft at most (the game's AssigningAircraft caps its count at 36).
        public const double DistanceScaleNm = 150;
        public const int StrikeCap = 36;
        // Escorts hold EscortHoldNm out from their deck towards the target until the strike is on its way, then fly EscortLeadNm ahead of
        // its leader (sent again once that moved ReaimNm), and turn on an identified fighter within EscortEngageNm of it.
        public const double EscortHoldNm = 15, EscortLeadNm = 10, EscortEngageNm = 30, ReaimNm = 5;
        // A CAP order is given again once its bearing turns CapTurnDeg or its radius changes CapStepNm; its radius at least LeastCapNm (a
        // CVS's own 5 nm), with no threat known NoThreatCapNm at most; CapShareOfRadius of its fighters' radius, CapShareOfThreat of the
        // way to the threat at most. Raids within RaidWatchFactor x InterceptNm, surface forces within SurfaceThreatNm, set the axis.
        public const double CapTurnDeg = 15, CapStepNm = 5, LeastCapNm = 5, NoThreatCapNm = 30, CapShareOfRadius = 0.4, CapShareOfThreat = 0.8;
        public const double RaidWatchFactor = 1.5, SurfaceThreatNm = 400;
        // The enemy's CAP over a target: its identified fighters within EnemyCapNm, or EnemyCapShare of an identified carrier's.
        public const double EnemyCapNm = 100, EnemyCapShare = 0.25;
        // A search flies out to its datum and ScoutBeyondNm beyond (LeastOutNm at least, CarrierSearch.OutFraction of its range at
        // most), a ScoutCrossNm leg across, and back; sorties round a known datum fan ScoutFanDeg apart.
        public const double ScoutBeyondNm = 40, ScoutCrossNm = 30, ScoutFanDeg = 20;
        // A pair keeps its target while within InterceptHoldFactor x InterceptNm.
        public const double InterceptHoldFactor = 1.25;
        // A strike on its way reckoned at its leader's speed (LeastStrikeSpeedKn at least); the game's MissileAttack looks every 10 s
        // (MissileAttackTickSeconds) for its launch range; an aircraft shooter's reach has AircraftReachSlackNm to spare (its strike
        // re-aims at the side's track as it flies: AirStrike.OnUpdate).
        public const double LeastStrikeSpeedKn = 250, MissileAttackTickSeconds = 10, AircraftReachSlackNm = 30;
        // (A strike not on its way FormUpGraceMinutes without launch progress after its loadout's
        // ready-up is called back; a CAP (and a strike's escorts) stays
        // CapSamMarginNm outside the air defence of every known force within CapSamArcDeg of its bearing.)
        public const double FormUpGraceMinutes = 20, CapSamMarginNm = 10, CapSamArcDeg = 45;

        // The side's doctrine for its air: its carriers' nation, else its fields', else its commanded groups'. ((Package E: a
        // mixed-nation side, a US carrier beside a JMSDF field) The deck holding the most strike aircraft (fixed-wing types with an
        // anti-ship or strike loadout) leads: its navy runs the side's air war; among equals a carrier before a field, then by tag.
        public static Doctrine SideDoctrine(BattlePicture picture) =>
            Doctrine.Of(picture.Decks.Where(d => !string.IsNullOrEmpty(d.Nation))
                            .OrderByDescending(d => d.Aboard.Where(a => !a.Helicopter && a.Loadouts.Any(l => l.Role == AirRole.AntiShip || l.Role == AirRole.Strike)).Sum(a => a.Count))
                            .ThenBy(d => d.Kind == DeckKind.Airfield ? 1 : 0).ThenBy(d => d.Tag, StringComparer.Ordinal).Select(d => d.Nation).FirstOrDefault()
                        ?? picture.Groups.Where(g => g.Commanded).Select(g => g.Nation).FirstOrDefault(n => n != null)
                        ?? picture.Groups.Select(g => g.Nation).FirstOrDefault()
                        // ((Reports #9 and #22) A side with a campaign raid and nothing else: the raid's.)
                        ?? picture.Raids.Select(r => r.Nation).FirstOrDefault(n => n != null));

        // `picture`'s side's air orders at this look, its air kept in `memory.Air`. `doctrine` null: the side's (SideDoctrine).
        public static IReadOnlyList<CommandOrder> Plan(BattlePicture picture, CommanderMemory memory, Doctrine doctrine = null)
        {
            var orders = new List<CommandOrder>();
            Doctrine d = doctrine ?? SideDoctrine(picture);
            AirMemory air = memory.Air;
            if (picture.Contacts.Any(c => c.Kind == TrackKind.Surface && c.Classified && c.AgeMinutes <= 1e-9))
                air.LastLive = picture.Minutes;
            // ((Package J) The other side's fields as its side knows them at this look: what flies over them, the SAM sites near them.)
            FieldStrikes.Look(picture, air);
            Settle(picture, d, air, orders);
            Caps(picture, d, air, orders);
            // ((Package F) The carrier ops commander: each deck's stations, alerts, reliefs and reserve, its scouts' survival; the decks' counts
            // taken down by what it launches and holds, before the searches and strikes below draw on them.)
            if (picture.DeckOps)
                orders.AddRange(DeckCommander.Plan(picture, air, d));
            Scout(picture, d, air, orders);
            // ((Package K) Its scouts' radars by doctrine, apart from their group's EMCON (the scouts are the deck plan's read: DeckOps).)
            if (picture.DeckOps)
                ElectronicWarfare.Scouts(picture, d, memory, orders);
            // ((Package F) The strikes drawing on what its decks' plans keep readied for them.)
            if (picture.DeckOps)
                DeckCommander.ReadyForStrikes(picture);
            Strike(picture, d, air, orders);
            // ((Reports #9 and #22) The campaign's raids at their points.)
            RaidWatch.Look(picture, d, air, orders);
            Escorts(picture, d, air, orders);
            // ((Package J) Its strikes' anti-radiation shooters: held, fired ahead of the strike, home.)
            SeadPlanner.Plan(picture, d, air, orders);
            // ((Package K) Its strikes' stand-off jammers: to their orbits, jamming when due (with the SEAD's shot at the latest), home.)
            ElectronicWarfare.Jammers(picture, d, air, orders);
            // ((Package L4) Its fighters lost near a SAM ring since the last look: that ring a no-fly ring (CapEngagement).)
            CapEngagement.NoteLosses(picture, d, air, orders);
            Intercepts(picture, d, air, orders);
            // ((Package L4) What its CAP and interceptors leave alone (low value, inside the enemy's air defence): the Game layer keeps the
            // game's own engagements off them; given while any, once more with none.)
            List<(string Key, string Why)> refused = CapEngagement.Refused(picture, d, air);
            if (refused.Count > 0 || air.CapRefusing)
            {
                var rules = new CapRulesOrder();
                rules.Refused.AddRange(refused);
                orders.Add(rules);
            }
            air.CapRefusing = refused.Count > 0;
            // ((Package L2) Identification by doctrine: its fighters to unknown air contacts near its ships, its searches to the unknown ships
            // they meet; its helicopters' targeting and safety (AirCommander.Identify.cs).)
            Identify(picture, d, air, orders);
            Investigate(picture, d, air, orders);
            OthHelos(picture, d, air, orders);
            return orders;
        }

        // ((Package J) A strike's target as its side holds it: a contact, else one of the other side's fields (FieldStrikes); null: gone.)
        public static ContactPicture TargetOf(BattlePicture picture, string key) =>
            picture.Contacts.FirstOrDefault(c => c.Key == key) ?? FieldStrikes.Of(picture, key)?.Track;

        // The other side's aircraft its table holds: campaign units (Contacts) and the rest (AirTracks).
        public static IEnumerable<ContactPicture> AirContacts(BattlePicture picture) => picture.Contacts.Where(c => c.Kind == TrackKind.Air).Concat(picture.AirTracks);

        // (Allied battle AI, package 2) The anti-ship rounds a strike fires, for the keep-clear rule: its
        // package's as it was planned (its loadouts' anti-ship missiles) and the one the Game layer reads off its aircraft (`seen`).
        private static IEnumerable<WeaponPicture> RoundsOf(StrikeMemory strike, StrikePicture seen) =>
            seen?.Weapon != null ? strike.Weapons.Append(seen.Weapon) : strike.Weapons;

        // (1.) Strikes over, or called back.
        private static void Settle(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            foreach (StrikeMemory strike in air.Active.ToList())
            {
                StrikePicture seen = picture.Strikes.FirstOrDefault(s => s.Number == strike.Number);
                if (seen != null)
                    strike.Seen = true;
                // ((1.0.1 intentions) Its attack made: in its run, or retreating not called back (the game's strike retreats
                // after its run), or its missiles fired at the datum. Retreating only after its attack state was seen (the
                // game's own Retreat before it is none); told once, so a battle left before it is over still has it.)
                if (seen != null && (seen.InAttack || seen.Phase == StrikePhase.Attacking))
                    strike.AttackSeen = true;
                if (!strike.Attacked && (!strike.Aborted && (seen?.Phase == StrikePhase.Attacking || seen?.Phase == StrikePhase.Retreating && strike.AttackSeen) || strike.DatumFired))
                {
                    strike.Attacked = true;
                    orders.Add(new AirNote { Text = $"strike {strike.Number} on {strike.TargetName} makes its run" });
                }
                // (Never seen after its order's look: the Game layer didn't make it, or the game dropped it at once.)
                if (seen == null && now > strike.Since + 1e-9 || seen?.Phase == StrikePhase.Finished)
                {
                    strike.Ended = true;
                    air.LastStrikeOn[strike.TargetKey] = now;
                    orders.Add(new AirNote
                    {
                        Text = $"strike {strike.Number} on {strike.TargetName} {(strike.Aborted ? "back" : strike.Attacked ? "over" : strike.Seen ? "over, no attack made" : "not made")}; "
                               + $"its target may be struck again from {now + d.RestrikeMinutes:0} min ({d.Name}: {d.RestrikeMinutes:0} min to rearm and look again)",
                    });
                    continue;
                }
                if (strike.Aborted || seen == null || seen.Phase >= StrikePhase.Attacking)
                    continue;
                ContactPicture target = TargetOf(picture, strike.TargetKey);
                // (One not on its way that has made no launch progress (an aircraft more up, a launch
                // fewer to come) for FormUpGraceMinutes, its loadout's ready-up counted from its order first, is called back: the game's
                // AssembleAndDepart waits for every launch it counted (_attackAircraftToLaunch, which only Spawn counts down) and gives up only
                // once every deck is gone, so a deck sunk or a launch task dropped would hold it for ever, its aircraft circling on unlimited
                // fuel and its decks busy. From its progress, not its order: a big strike from one field launches one after another for long.)
                if (seen.Aircraft > strike.SeenAircraft || strike.SeenToLaunch >= 0 && seen.ToLaunch < strike.SeenToLaunch)
                    strike.ProgressAt = now;
                strike.SeenAircraft = seen.Aircraft;
                strike.SeenToLaunch = seen.ToLaunch;
                // ((Package L5: they may fire on a poor track if it comes to it) A missile strike at its launch
                // range whose run the game doesn't begin (Stalled: the game's MissileAttack fires only on a track good to 20 nm, else flies
                // on at the target, climbing, radars on): its missiles fired at the target's datum while its side's track is no older than
                // its doctrine's DatumStrikeMinutes (the Game layer then sends its strikers home); older, called back below. Once.)
                if (strike.DatumFired)
                    continue;
                // ((Allied battle AI, package 2) Kept clear of its friends (KeepClear): a missile strike on a ship,
                // not yet in its attack, is called back while a friend its missiles could take is within the keep-clear radius of where
                // its side holds the target (its run would fire every missile aboard at it, the game's MissileAttack; its datum shot at
                // a point led from it). Its target may be struck again once it is clear and rearmed. An enemy side: never.
                // (The radius its missiles' own (RoundsOf: KeepClear.AntiShipRadiusNm), at a target.))
                if (picture.Friends.Count > 0 && strike.Missile && target != null && target.Kind == TrackKind.Surface
                    && KeepClear.AntiShip(picture, target.Position, RoundsOf(strike, seen), atPoint: false) is KeepClear.Held clear)
                {
                    strike.Aborted = true;
                    orders.Add(new StrikeAbortOrder { Number = strike.Number, TargetName = strike.TargetName, Reason = $"holds its fire: {clear.Text}" });
                    continue;
                }
                // (Only with missiles aboard to fire: one with none is called back below.)
                if (strike.Missile && seen.Phase == StrikePhase.Transit && seen.Stalled && seen.Missiles > 0 && target != null && target.AgeMinutes <= d.DatumStrikeMinutes + 1e-9
                    && seen.Leader is GeoPoint from)
                {
                    double nm = GeoPoint.DistanceNm(from, target.Position);
                    double flight = seen.Weapon != null ? SalvoPlanner.Flight(seen.Weapon, nm) / 60 : 0;
                    GeoPoint aim = SalvoPlanner.Predict(target, flight);
                    // ((Allied battle AI, package 2) Its datum kept clear too (the point its target is led to): home
                    // without firing while a friend is within the keep-clear radius of it. (A shot at a
                    // point: its missiles' seeker range counts, they fly on with their seekers open when nothing is there.))
                    if (picture.Friends.Count > 0 && target.Kind == TrackKind.Surface
                        && KeepClear.AntiShip(picture, aim, RoundsOf(strike, seen), atPoint: true) is KeepClear.Held atDatum)
                    {
                        strike.Aborted = true;
                        orders.Add(new StrikeAbortOrder { Number = strike.Number, TargetName = strike.TargetName, Reason = $"holds its fire at its datum: {atDatum.Text}" });
                        continue;
                    }
                    strike.DatumFired = true;
                    orders.Add(new StrikeDatumOrder
                    {
                        Number = strike.Number, TargetKey = strike.TargetKey, TargetName = strike.TargetName, Aim = aim, AgeMinutes = target.AgeMinutes,
                        RangeNm = nm, Reason = $"{d.Name}: at its launch range the game holds its run for a better track; it fires on one up to {d.DatumStrikeMinutes:0} min old, then home",
                    });
                    continue;
                }
                // ((Package K) Its hold on deck for its stand-off jammers counted in its ready-up: held, it makes no launch.)
                double idle = now - Math.Max(strike.Since + strike.ReadyUpMinutes + (strike.Jam?.HoldMinutes ?? 0), strike.ProgressAt);
                string why = target == null ? "its target gone from its side's plot (sunk, or its track lost: it can't tell which)"
                    : strike.Missile && seen.Stalled && seen.Missiles <= 0 ? "at its launch range, its run not begun, no missile left aboard"
                    : strike.Missile && seen.Stalled
                        ? $"at its launch range its run not begun, its side's track on the target {target.AgeMinutes:0} min old ({d.Name} fires at a datum up to {d.DatumStrikeMinutes:0} min old)"
                    // ((L5) At its attack the datum rule above decides, not the transit's StrikeAbortStaleMinutes.)
                    : !seen.InAttack && target.AgeMinutes > d.StrikeAbortStaleMinutes + 1e-9 ? $"its side's track on it {target.AgeMinutes:0} min stale ({d.Name} calls a strike back after {d.StrikeAbortStaleMinutes:0})"
                    // ((Package L5; the fifth test) The last resort: a missile strike in the game's attack state, its run
                    // not begun and not yet stalled, whose leader is already inside a known SAM ring of its target's force (one that went in
                    // from outside: the game's MissileAttack flies on at the target until its track is good). Never one merely because the
                    // enemy's ring closed over it on its transit.)
                    : strike.Missile && seen.InAttack && seen.Leader is GeoPoint lead && InsideSams(picture, d, target, lead) is string ring
                      && target.AgeMinutes > d.DatumStrikeMinutes + 1e-9
                        ? $"its run not begun and its leader inside {ring}, its side's track too old to fire at (never on into the SAMs)"
                    : seen.Phase < StrikePhase.Transit && idle > FormUpGraceMinutes + 1e-9
                        ? $"not on its way {now - strike.Since:0} min after its order, no launch for {idle:0} min ({strike.ReadyUpMinutes:0} min to ready its aircraft, then {FormUpGraceMinutes:0} at most without a launch)"
                    : null;
                if (why == null)
                    continue;
                strike.Aborted = true;
                orders.Add(new StrikeAbortOrder { Number = strike.Number, TargetName = strike.TargetName, Reason = why });
            }
        }

        // (2.) Each deck's CAP on the threat axis.
        private static void Caps(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            // ((Package L2, the second test: the Minsk's CAP never re-aimed once its deck was planned again) A deck that doesn't run its air
            // operations now (no longer leading, its deck out, sinking) is forgotten: aimed afresh the look it runs them again.)
            foreach (DeckPicture idle in picture.Decks.Where(x => !(x.Working && x.RunsAirOps && !x.Sinking)))
            {
                air.Caps.Remove(idle.Tag);
                air.CapSplits.Remove(idle.Tag);
                air.RoleAxes.Remove(idle.Tag);
                air.MpaAhead.Remove(idle.Tag);
            }
            foreach (DeckPicture deck in picture.Decks.Where(x => x.Working && x.RunsAirOps && !x.Sinking))
            {
                var (bearing, split, radius, why) = CapAxes(picture, d, deck);
                var (aew, aewWhy, mpa, mpaWhy) = RoleAxes(picture, d, deck, bearing);
                // ((Package L5; the fifth test: patrol stations on 073, 153, 178 as the carrier turned, each a CAP order placing every
                // station) Its patrol stations "ahead along its course" stay where they are until its course is AheadTurnDeg off them.)
                // (Only a bearing last ordered for that reason is kept, and kept only RoleApartDeg or more off the CAP's.)
                if (mpaWhy == AheadWhy && mpa is double ahead && air.MpaAhead.Contains(deck.Tag) && air.RoleAxes.TryGetValue(deck.Tag, out var had) && had.Mpa is double kept
                    && Off(kept, ahead) < AheadTurnDeg)
                    (mpa, mpaWhy) = bearing is double cap && Off(kept, cap) < RoleApartDeg ? ((double?)null, (string)null) : (kept, mpaWhy);
                if (air.Caps.TryGetValue(deck.Tag, out var was) && Same(was.Bearing, bearing) && Math.Abs(was.RadiusNm - radius) < CapStepNm
                    && Same(air.CapSplits.TryGetValue(deck.Tag, out double? wasSplit) ? wasSplit : null, split)
                    && air.RoleAxes.TryGetValue(deck.Tag, out var roles) && Same(roles.Aew, aew) && Same(roles.Mpa, mpa))
                    continue;
                air.Caps[deck.Tag] = (bearing, radius);
                air.CapSplits[deck.Tag] = split;
                air.RoleAxes[deck.Tag] = (aew, mpa);
                if (mpaWhy == AheadWhy)
                    air.MpaAhead.Add(deck.Tag);
                else
                    air.MpaAhead.Remove(deck.Tag);
                deck.ThreatBearingDeg = bearing;
                deck.CapRadiusNm = radius;
                orders.Add(new CapOrder
                {
                    DeckTag = deck.Tag, DeckName = deck.Name, BearingDeg = bearing, SplitBearingDeg = split, RadiusNm = radius, Reason = why,
                    // ((Package F) Its patrol aircraft's station inside the CAP for a doctrine that keeps its scouts under it.)
                    MpaRadiusNm = deck.Planned && d.ScoutsUnderCap ? DeckCommander.MpaRadius(d, radius) : (double?)null,
                    AewBearingDeg = aew, AewWhy = aewWhy, MpaBearingDeg = mpa, MpaWhy = mpaWhy,
                });
            }
        }

        // ((Package L2, per-role stations; the second test: "why did it send all helicopters and aircraft in one direction") Its AEW and patrol
        // stations' own axes, apart from its CAP's (null: with the CAP's, as the game places them): its AEW toward the most dangerous sector its
        // side doesn't see now (ThreatAxes.Unseen), when that is RoleApartDeg or more off the CAP's; its patrol stations (MPA aircraft, ASW
        // helicopters on MPA stations) on the submarine axis (ThreatAxes.Sub), else ahead along its ship's course (a carrier under way; a
        // field's stay with the CAP's), never merely on the air threat's bearing.
        public const double RoleApartDeg = 20, AheadLeastKn = 3;
        // ((Package L5) The patrol stations ahead along a carrier's course follow it once it has turned this far off them (CAP order
        // hysteresis: a carrier turning into the wind for its air operations moves no station).)
        public const double AheadTurnDeg = 45;
        public const string AheadWhy = "ahead along its course";

        public static (double? Aew, string AewWhy, double? Mpa, string MpaWhy) RoleAxes(BattlePicture picture, Doctrine d, DeckPicture deck, double? cap)
        {
            double? aew = null, mpa = null;
            string aewWhy = null, mpaWhy = null;
            if (cap is double c && ThreatAxes.Unseen(ThreatAxes.Air(picture, d, deck.Position)) is ThreatAxis unseen && Off(unseen.Bearing, c) >= RoleApartDeg)
                (aew, aewWhy) = (unseen.Bearing, $"the most dangerous sector it doesn't see: {unseen.What}");
            if (ThreatAxes.Sub(picture, d, deck.Position).FirstOrDefault() is ThreatAxis sub)
                (mpa, mpaWhy) = (sub.Bearing, $"the submarine axis: {sub.What}");
            else if (deck.Kind != DeckKind.Airfield && picture.Groups.SelectMany(g => g.Units).FirstOrDefault(u => u.Tag == deck.Tag) is UnitPicture ship && ship.SpeedKn >= AheadLeastKn)
                (mpa, mpaWhy) = (ship.CourseDeg, AheadWhy);
            if (mpa is double m && cap is double a && Off(m, a) < RoleApartDeg)
                (mpa, mpaWhy) = (null, null);
            return (aew, aewWhy, mpa, mpaWhy);
        }

        // ((Package E: the US Navy's CAP with no threat known) A deck's CAP (CapOf), and with no threat known to a
        // doctrine that SplitsCap, its stations split over the two likeliest axes (LikelyAxes; the second when SplitLeastDeg or more off the
        // first, else one axis), at its doctrine's CAP radius: a barrier on each road the enemy may come by, rather than stations rotating
        // round the deck. `Split`: the second axis (null: none).
        public const double SplitLeastDeg = 30, LikelyBaseNm = 1500;
        // ((Package L2) A second threat axis that weighs this share of the first or more splits a SplitsCap doctrine's CAP.)
        public const double SplitShare = 0.5;
        private const string AxisWhy = "the most dangerous axis it knows";

        public static (double? Bearing, double? Split, double RadiusNm, string Why) CapAxes(BattlePicture picture, Doctrine d, DeckPicture deck)
        {
            var (bearing, radius, why) = CapOf(picture, d, deck);
            // ((Package L2) Its CAP on the most dangerous axis (no raid nor strobe held): a doctrine that SplitsCap puts every other station on
            // the second when that weighs SplitShare of the first or more (two axes the danger may come by: E's barrier on each road).)
            if (bearing != null && d.SplitsCap && why.Contains(AxisWhy))
            {
                List<ThreatAxis> threat = ThreatAxes.Air(picture, d, deck.Position);
                ThreatAxis next = threat.Skip(1).FirstOrDefault(a => a.Score >= SplitShare * threat[0].Score - 1e-9 && Off(a.Bearing, bearing.Value) >= SplitLeastDeg);
                return next == null ? (bearing, null, radius, why)
                    : (bearing, next.Bearing, radius, why + $"; and {next.Bearing:000}, its fighters split between them: {next.What} (threat {next.Score:0.00})");
            }
            if (bearing != null || !d.SplitsCap)
                return (bearing, null, radius, why);
            List<(double Bearing, string What)> axes = LikelyAxes(picture, deck);
            if (axes.Count == 0)
                return (bearing, null, radius, why);
            double cap = Math.Max(LeastCapNm, CapRadius(d, deck));
            (double Bearing, string What)? second = axes.Skip(1).Where(a => Off(a.Bearing, axes[0].Bearing) >= SplitLeastDeg).Select(a => ((double, string)?)a).FirstOrDefault();
            return (axes[0].Bearing, second?.Bearing, cap,
                    $"{d.Name}: no threat known; CAP {cap:0} nm out on the likeliest axis{(second != null ? "es" : "")}: {axes[0].What} ({axes[0].Bearing:000})"
                    + (second != null ? $" and {second.Value.What} ({second.Value.Bearing:000}), its fighters split between them" : ""));
        }

        // The likeliest axes the enemy comes by from a deck, likeliest first: toward its nearest bases (campaign data, within LikelyBaseNm),
        // else its last known ships (any age: where it was last seen), nearest first; one a direction (SplitLeastDeg apart).
        public static List<(double Bearing, string What)> LikelyAxes(BattlePicture picture, DeckPicture deck)
        {
            var axes = new List<(double Bearing, string What)>();
            void Add(GeoPoint at, string what)
            {
                if (GeoPoint.DistanceNm(deck.Position, at) < 1)
                    return;
                double bearing = GeoPoint.BearingDeg(deck.Position, at);
                if (axes.All(a => Off(a.Bearing, bearing) >= SplitLeastDeg))
                    axes.Add((bearing, what));
            }
            foreach (GeoPoint port in picture.EnemyBases.Where(p => GeoPoint.DistanceNm(deck.Position, p) <= LikelyBaseNm).OrderBy(p => GeoPoint.DistanceNm(deck.Position, p)))
                Add(port, $"an enemy base {GeoPoint.DistanceNm(deck.Position, port):0} nm off");
            if (axes.Count == 0)
                foreach (ContactPicture c in picture.Contacts.Where(c => c.Kind != TrackKind.Submarine).OrderBy(c => c.AgeMinutes).ThenBy(c => GeoPoint.DistanceNm(deck.Position, c.Position))
                             .ThenBy(c => c.Key, StringComparer.Ordinal))
                    Add(c.Position, $"where its side last saw {NameOf(c)} {c.AgeMinutes:0} min ago");
            return axes.Take(2).ToList();
        }

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

        // ((Package E) Which axis each CAP fighter of a split deck flies (`axis`, by key: true the split one, kept from
        // look to look): those gone pruned; a newcomer joins its flight's axis (`Flight`: its leader's key, null: none) when its leader or a
        // mate has one, else the newcomers of this look with no flight known go by pairs (in key order: launched together) to the axis with
        // fewer fighters (the main one on a tie). Nobody already placed is moved. ((The game gives a CAP no
        // flight of aircraft, its formation's leader the ship) A newcomer left without a pair waits a look unplaced, on the main axis
        // (`waiting`), for its wingman launched just after; still alone then, it goes alone.)
        public static void AssignCapAxes(Dictionary<string, bool> axis, IEnumerable<(string Key, string Flight)> fighters, HashSet<string> waiting = null)
        {
            waiting ??= new HashSet<string>();
            List<(string Key, string Flight)> now = fighters.ToList();
            var here = new HashSet<string>(now.Select(f => f.Key));
            foreach (string gone in axis.Keys.Where(k => !here.Contains(k)).ToList())
                axis.Remove(gone);
            waiting.RemoveWhere(k => !here.Contains(k) || axis.ContainsKey(k));
            var fresh = new List<string>();
            foreach (var (key, flight) in now.Where(f => !axis.ContainsKey(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                string lead = flight ?? key;
                bool? known = axis.TryGetValue(lead, out bool leads) ? leads
                    : now.Where(f => (f.Flight ?? f.Key) == lead && axis.ContainsKey(f.Key)).Select(f => (bool?)axis[f.Key]).FirstOrDefault();
                if (known is bool join)
                    axis[key] = join;
                else
                    fresh.Add(key);
            }
            // (Two at a time, a pair, to the axis with fewer: the one that waited first, with the next newcomer. One left over waits a look,
            // or goes alone once it has waited.)
            List<string> queue = fresh.Where(waiting.Contains).Concat(fresh.Where(k => !waiting.Contains(k))).ToList();
            int i = 0;
            for (; i + 1 < queue.Count; i += 2)
            {
                bool onSplit = axis.Count(e => e.Value) < axis.Count(e => !e.Value);
                axis[queue[i]] = axis[queue[i + 1]] = onSplit;
            }
            if (i < queue.Count)
            {
                if (waiting.Contains(queue[i]))
                    axis[queue[i]] = axis.Count(e => e.Value) < axis.Count(e => !e.Value);
                else
                    waiting.Add(queue[i]);
            }
            waiting.RemoveWhere(axis.ContainsKey);
        }

        // Its CAP's radius by doctrine: CapNm, never beyond CapShareOfRadius of its fighters' radius.
        private static double CapRadius(Doctrine d, DeckPicture deck)
        {
            double fighters = deck.Aboard.Where(a => a.Fighter).SelectMany(a => a.Loadouts.Where(l => l.Role == AirRole.AirSuperiority && l.AirToAir > 0))
                .Select(l => l.RadiusNm).DefaultIfEmpty(0).Max();
            return fighters > 0 ? Math.Min(d.CapNm, fighters * CapShareOfRadius) : d.CapNm;
        }

        private static bool Same(double? a, double? b) =>
            a == null && b == null || a is double x && b is double y && Math.Abs(((x - y) % 360 + 540) % 360 - 180) < CapTurnDeg;

        // A deck's CAP: its threat bearing (null: none known) and radius, and why.
        public static (double? Bearing, double RadiusNm, string Why) CapOf(BattlePicture picture, Doctrine d, DeckPicture deck)
        {
            double cap = CapRadius(d, deck);
            // ((Package L2, the second test: the CAP, the patrol helicopter and a strike all sent at an F-1 pair) A raid: a striker or an aircraft
            // not identified; identified fighters, scouts and ASW aircraft are the intercepts' (package C) and weigh in the threat axes below.)
            ContactPicture raid = AirContacts(picture).Where(c => c.Classified && c.AgeMinutes <= 1e-9 && GeoPoint.DistanceNm(deck.Position, c.Position) <= d.InterceptNm * RaidWatchFactor
                                                                  && (!c.Identified || c.AirStriker))
                .OrderBy(c => GeoPoint.DistanceNm(deck.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (raid != null)
            {
                double nm = GeoPoint.DistanceNm(deck.Position, raid.Position), bearing = GeoPoint.BearingDeg(deck.Position, raid.Position);
                return OutsideSams(picture, d, deck, bearing, Math.Min(cap, nm * CapShareOfThreat), $"{d.Name}: an air contact {nm:0} nm off on bearing {bearing:000}");
            }
            // ((Package K) No raid held, but a jamming strobe: its CAP on the strobe's axis, pushed out along it to burn through when its
            // doctrine and its fighters up allow (ElectronicWarfare.BurnThroughAxis), outside the SAMs its side knows.)
            var strobe = ElectronicWarfare.BurnThroughAxis(picture, d, deck, cap);
            if (strobe != null)
                return OutsideSams(picture, d, deck, strobe.Value.Bearing, strobe.Value.RadiusNm, strobe.Value.Why);
            // ((Package L2) The most dangerous axis its side knows (ThreatAxes: value x strike reach x confidence: its surface contacts, the
            // aircraft it holds, its campaign intelligence's datums, the other side's fields), not merely the nearest thing: a reported carrier
            // group outweighs a fighter pair from a small field. Out to CapShareOfThreat of the way to a surface force within SurfaceThreatNm.)
            ThreatAxis axis = ThreatAxes.Air(picture, d, deck.Position).FirstOrDefault();
            if (axis != null)
            {
                bool force = axis.Kind == TrackKind.Surface && axis.Nm <= SurfaceThreatNm;
                return OutsideSams(picture, d, deck, axis.Bearing, force ? Math.Min(cap, axis.Nm * CapShareOfThreat) : cap,
                                   $"{d.Name}: {AxisWhy}, {axis.Bearing:000}: {axis.What} (threat {axis.Score:0.00}); CAP {d.CapNm:0} nm out by doctrine");
            }
            return (null, Math.Max(LeastCapNm, Math.Min(cap, NoThreatCapNm)), $"{d.Name}: no threat known to its side");
        }

        // ((The game's own CalculateThreatBearing kept its CAP short of the threat's air defence ring) A CAP on
        // `bearing` at `radius` kept CapSamMarginNm outside the air defence of every enemy force its side knows within CapSamArcDeg of that
        // bearing (its distance less its SAMs' reach as its side knows them: AawReachOf the class identified, else the unknown stand-in's,
        // never less); with no room outside them, a close-in CAP over the fleet (LeastCapNm).
        private static (double? Bearing, double RadiusNm, string Why) OutsideSams(BattlePicture picture, Doctrine d, DeckPicture deck, double bearing, double radius, string why)
        {
            ContactPicture limiting = null;
            double room = double.MaxValue;
            foreach (ContactPicture force in BattleOdds.Targets(picture, d).Where(c => GeoPoint.DistanceNm(deck.Position, c.Position) <= SurfaceThreatNm))
            {
                double off = Math.Abs(((GeoPoint.BearingDeg(deck.Position, force.Position) - bearing) % 360 + 540) % 360 - 180);
                if (off > CapSamArcDeg)
                    continue;
                double clear = GeoPoint.DistanceNm(deck.Position, force.Position) - SamReach(picture, force) - CapSamMarginNm;
                if (clear < room)
                    (room, limiting) = (clear, force);
            }
            if (limiting == null || radius <= room)
                return (bearing, Math.Max(LeastCapNm, radius), why);
            if (room < LeastCapNm)
                return (bearing, LeastCapNm, why + $"; {NameOf(limiting)}'s air defence ({SamReach(picture, limiting):0} nm) leaves no room out on that axis: CAP close in over the fleet");
            return (bearing, room, why + $"; kept {CapSamMarginNm:0} nm outside {NameOf(limiting)}'s air defence ({SamReach(picture, limiting):0} nm)");
        }

        // (How near a strike's escorts go to its target: the farthest SAM ring of the target's force (the
        // contacts within ClusterNm of it, each's reach as its side knows it, from where it is) and CapSamMarginNm, and never nearer than
        // its strikers' launch point (their weapon's range): the escorts hold at whichever of the two is farther out.)
        public static double EscortStandOffNm(BattlePicture picture, Doctrine d, ContactPicture target, StrikePicture strike) =>
            Math.Max(strike?.LaunchNm ?? 0, BattleOdds.Cluster(picture, d, target).Select(c => GeoPoint.DistanceNm(c.Position, target.Position) + SamReach(picture, c)).DefaultIfEmpty(0).Max()
                                            + CapSamMarginNm);

        // ((Package L5) A type that may fly a strike: never a patrol, ASW, AEW or jamming type (an S-3, a P-3, an E-2, an EA-6B).)
        public static bool Striker(AboardPicture type) => !type.HasRole("MPA") && !type.HasRole("ASW") && !type.Jammer && !DeckCommander.IsAew(type);

        // ((Package L5) A loadout that may fly a strike: never an ASW, reconnaissance or support one (an S-3's ASWBomb, a recon pod).)
        public static bool StrikeLoadout(LoadoutPicture loadout) =>
            loadout.Role != Core.AI.AirRole.Asw && loadout.Role != Core.AI.AirRole.Recon && loadout.Role != Core.AI.AirRole.Support;

        // ((Package L5) Why bombs may not go at `target`'s force (null: they may): a known SAM ring beyond its doctrine's BombSamCapNm that its
        // SEAD (SeadPlanner.PackageFor, from these decks) can't take on, every such ring.)
        public static string BombsRefused(BattlePicture picture, Doctrine d, IReadOnlyList<DeckPicture> decks, ContactPicture target)
        {
            // (Known: an identified ship's class's SAMs; ((1.0.1 d2-loadouts; stug41: "A-7s with bombs at Udaloys") an unidentified ship's
            // the stand-in's (SamReach: the median warship's), not "no SAMs": bombers no longer go at a force before it is identified.)
            List<ContactPicture> rings = BattleOdds.Cluster(picture, d, target).Where(c => (c.Identified || c.Kind == TrackKind.Surface) && SamReach(picture, c) > d.BombSamCapNm + 1e-9)
                .OrderByDescending(c => SamReach(picture, c)).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
            if (rings.Count == 0)
                return null;
            if (d.Sead)
            {
                // ((1.0.1 d2-loadouts) A ring cleared only by a SEAD shooter whose anti-radiation missiles outrange it (SeadPlanner sends
                // none that don't, its own hold margin besides: a Shrike at a short ring still leaves the bombers in the guns otherwise).)
                List<SeadLaunch> sead = SeadPlanner.PackageFor(picture, d, decks, Array.Empty<string>(), target).Launches;
                if (rings.All(c => sead.Any(l => l.EmitterKey == c.Key && l.RangeNm > SamReach(picture, c) + 1e-9)))
                    return null;
            }
            ContactPicture worst = rings[0];
            return $"{NameOf(worst)}'s SAMs ({SamReach(picture, worst):0} nm), not suppressed{(d.Sead ? " (no SEAD of its own takes on every ring)" : "")}";
        }

        // ((Package L5) The known SAM ring of `target`'s force (the contacts within ClusterNm of it) that `at` lies inside, named with its
        // reach; null: none.)
        public static string InsideSams(BattlePicture picture, Doctrine d, ContactPicture target, GeoPoint at) =>
            BattleOdds.Cluster(picture, d, target).Where(c => SamReach(picture, c) > 0 && GeoPoint.DistanceNm(at, c.Position) < SamReach(picture, c) - 1e-9)
                .OrderByDescending(c => SamReach(picture, c)).Select(c => $"{NameOf(c)}'s air defence ({SamReach(picture, c):0} nm)").FirstOrDefault();

        // ((Package L5) How far out the known SAM cover of `target`'s force reaches from the target: the farthest of its contacts' rings
        // (their distance from it and their reach); 0: none known.)
        public static double SamCoverNm(BattlePicture picture, Doctrine d, ContactPicture target) =>
            BattleOdds.Cluster(picture, d, target).Select(c => SamReach(picture, c) > 0 ? GeoPoint.DistanceNm(c.Position, target.Position) + SamReach(picture, c) : 0).DefaultIfEmpty(0).Max();

        // A surface contact's SAM reach as its side knows it: its class's (identified), else at least the unknown stand-in's.
        public static double SamReach(BattlePicture picture, ContactPicture contact) =>
            contact.Identified ? contact.AawReachNm : Math.Max(contact.AawReachNm, picture.UnknownSurface.AawReachNm);

        // (3.) A search when its side has lost the enemy's ships.
        private static void Scout(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            if (picture.Decks.Count == 0 || air.LastLive == now)
                return;
            double since = now - (air.LastLive ?? 0);
            // ((Package J, weather) In poor visibility (fog, rain, snow, an overcast sky: WeatherPicture.VisualFactor) its searches go out
            // that much more often and one more is kept up: a scout sees, and identifies, less far.)
            double seeing = picture.Weather.VisualFactor;
            double every = d.ScoutEveryMinutes * Math.Max(PoorVisibilityCadence, seeing);
            int scoutsUp = d.ScoutsUp + (seeing < PoorVisibility - 1e-9 ? 1 : 0);
            if (since < d.ScoutAfterMinutes - 1e-9 || now - air.LastScoutAt < every - 1e-9)
                return;
            int up = picture.Aircraft.Count(a => a.Mission == AirMission.Search) + picture.PendingSearches;
            if (up >= scoutsUp || picture.Night && !d.NightOps)
                return;
            // Its datum: the last known place of the enemy's main force (its best stale track by priority, the most recent among equals,
            // led along its course for its age), else where its side believed the enemy at the start.
            ContactPicture lost = picture.Contacts.Where(c => c.Kind == TrackKind.Surface && c.Classified)
                .OrderByDescending(c => d.PriorityOf(c.Identified ? c.Role : ContactRole.Unknown)).ThenBy(c => c.AgeMinutes).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            // ((Package L2) Else the most dangerous surface group its campaign intelligence reported in the area (a carrier group first: its
            // value over its age), before where its side believed us at the start.)
            IntelDatum reported = lost != null ? null
                : picture.Datums.Where(x => x.Kind == TrackKind.Surface).OrderByDescending(x => x.Value / (1 + x.AgeMinutes / ThreatAxes.DatumHalfMinutes)).ThenBy(x => x.MoverId).FirstOrDefault();
            GeoPoint? datum = lost != null ? SalvoPlanner.Predict(lost, 0) : reported?.Position ?? picture.Believed;
            if (datum == null)
                return;
            var pick = ScoutPick(picture, d, datum.Value);
            if (pick == null)
            {
                if (air.WaitTold.Add("search: none able"))
                    orders.Add(new AirNote { Text = $"{d.Name}: no aircraft able to search on its decks ({(picture.Night ? "at night, " : "")}{d.ScoutsUp - up} search(es) wanted)" });
                return;
            }
            var (deck, type, loadout, count, kind) = pick.Value;
            double fan = lost != null ? (air.Searches + 1) / 2 * ScoutFanDeg * (air.Searches % 2 == 1 ? 1 : -1) : CarrierSearch.FanDeg(air.Searches);
            List<GeoPoint> way = SearchWay(deck.Position, datum.Value, loadout.RadiusNm * 2, fan);
            // ((Package L2) A helicopter's way kept outside the SAM rings its side knows.)
            if (type.Helicopter)
                way = way.Select((p, i) => i == way.Count - 1 ? p : OutsideSamRings(picture, d, deck.Position, p)).ToList();
            air.LastScoutAt = now;
            air.Searches++;
            air.WaitTold.Remove("search: none able");
            orders.Add(new ScoutOrder
            {
                DeckTag = deck.Tag, DeckName = deck.Name, Type = type.Type, Loadout = loadout.Name, Count = count, Way = way, Datum = datum.Value, Helicopter = type.Helicopter,
                Reason = $"{d.Name}: {(air.LastLive == null ? $"no live track on the enemy's ships since the battle began, {since:0} min" : $"its last live track on the enemy's ships {since:0} min ago")}; "
                         + (lost != null ? $"from the last known place of {(lost.Identified ? $"the {lost.Name}" : "a surface contact")} ({lost.AgeMinutes:0} min old)"
                             : reported != null ? $"towards {(reported.Carrier ? "a carrier group" : reported.Name)} its side's intelligence reported {reported.AgeMinutes / 60:0.#} h ago"
                             : "towards where its side believed the enemy")
                         + $"{(fan != 0 ? $", {fan:+0;-0} deg off it" : "")}; {kind} first by doctrine"
                         + (seeing < 1 - 1e-9 ? $"; {picture.Weather.Describe()}: searches every {every:0} min, {scoutsUp} up" : ""),
            });
        }

        // ((Package J) Visibility below PoorVisibility keeps one more search up; the cadence never below PoorVisibilityCadence of the doctrine's.)
        public const double PoorVisibility = 0.75, PoorVisibilityCadence = 0.5;

        // Its search's way from `from`: out towards `datum` and ScoutBeyondNm past it (LeastOutNm at least, OutFraction of `rangeNm` at
        // most), turned `fanDeg` off its bearing, a ScoutCrossNm leg across, and back.
        public static List<GeoPoint> SearchWay(GeoPoint from, GeoPoint datum, double rangeNm, double fanDeg)
        {
            double nm = GeoPoint.DistanceNm(from, datum), bearing = (nm < 0.1 ? 0 : GeoPoint.BearingDeg(from, datum)) + fanDeg;
            double out_ = Math.Max(CarrierSearch.LeastOutNm, Math.Min(nm + ScoutBeyondNm, rangeNm * CarrierSearch.OutFraction));
            GeoPoint far = GeoPoint.Offset(from, bearing, out_);
            return new List<GeoPoint> { far, GeoPoint.Offset(far, bearing + 90, ScoutCrossNm), from };
        }

        // The search aircraft by doctrine (ScoutPreference): the first kind any deck has ready (seeing at night when it is night), of
        // that kind the deck nearest the datum. An AEW aircraft never the deck's last (the game's own station keeps one up); fighters
        // only beyond its CAP reserve; a pair of them, one AEW or patrol aircraft.
        private static (DeckPicture Deck, AboardPicture Type, LoadoutPicture Loadout, int Count, AirScout Kind)? ScoutPick(BattlePicture picture, Doctrine d, GeoPoint datum)
        {
            // ((Allied battle AI, package 3) Not from a deck of a group the player asked to hold back: AllyRequests.HeldBackDecks.)
            ISet<string> held = AllyRequests.HeldBackDecks(picture);
            foreach (AirScout kind in d.ScoutPreference)
            {
                var found = new List<(DeckPicture, AboardPicture, LoadoutPicture, int, AirScout)>();
                foreach (DeckPicture deck in picture.Decks.Where(x => x.Working && !held.Contains(x.Tag)))
                    // ((Package L2) Its radar helicopters too (a Ka-25T as a reconnaissance searcher, an MPA-role helicopter as a patrol one:
                    // RadarHelo), after the fixed-wing aircraft of the same kind.)
                    foreach (AboardPicture type in deck.Aboard.Where(a => (!a.Helicopter || RadarHelo(a)) && a.Count > 0))
                    {
                        IEnumerable<LoadoutPicture> able = type.Loadouts.Where(l => l.Ready > 0 && l.RadiusNm > 0 && (!picture.Night || l.Night));
                        LoadoutPicture loadout = null;
                        int count = 0;
                        switch (kind)
                        {
                            case AirScout.Aew:
                                loadout = type.Count >= 2 && !type.Helicopter ? able.FirstOrDefault(l => l.Name.StartsWith("AEW", StringComparison.OrdinalIgnoreCase)) : null;
                                count = 1;
                                break;
                            case AirScout.Mpa:
                                loadout = type.HasRole("MPA") ? able.OrderBy(l => l.Role == AirRole.Recon ? 0 : l.Role == AirRole.Asw ? 1 : 2).FirstOrDefault() : null;
                                count = 1;
                                break;
                            case AirScout.Recon:
                                loadout = able.FirstOrDefault(l => l.Role == AirRole.Recon) ?? (type.Helicopter && type.HasRole("Targeting") ? able.FirstOrDefault() : null);
                                count = Math.Min(type.Helicopter ? 1 : 2, loadout?.Ready ?? 0);
                                break;
                            case AirScout.Fighter:
                                loadout = type.Fighter ? able.Where(l => l.Role == AirRole.AirSuperiority && l.AirToAir > 0 && l.Ready > Reserve(d, deck)).OrderByDescending(l => l.RadiusNm).FirstOrDefault() : null;
                                count = Math.Min(2, (loadout?.Ready ?? 0) - Reserve(d, deck));
                                break;
                        }
                        if (loadout != null && count > 0)
                            found.Add((deck, type, loadout, count, kind));
                    }
                if (found.Count > 0)
                    return found.OrderBy(f => f.Item2.Helicopter ? 1 : 0).ThenBy(f => GeoPoint.DistanceNm(f.Item1.Position, datum)).ThenBy(f => f.Item1.Tag, StringComparer.Ordinal)
                        .ThenBy(f => f.Item2.Type, StringComparer.Ordinal).First();
            }
            return null;
        }

        // ((Package L2) A helicopter with a surface search radar, by its roles (CarrierSearch.RadarHelicopter): Targeting (a Ka-25T) or MPA.)
        public static bool RadarHelo(AboardPicture type) => type.Helicopter && (type.HasRole("Targeting") || type.HasRole("MPA"));

        // ((Package L2, helicopters held back from known SAM rings) `to` pulled back toward `from` until it lies HeloSamMarginNm outside the
        // air defence of every surface force (its SAMs' reach as its side knows it: SamReach) and land unit its side holds (AawReachNm); `from`
        // itself when no point on the line is.)
        public static GeoPoint OutsideSamRings(BattlePicture picture, Doctrine d, GeoPoint from, GeoPoint to)
        {
            var rings = BattleOdds.Targets(picture, d).Select(c => (At: c.Position, Nm: SamReach(picture, c)))
                .Concat(picture.LandTracks.Where(l => l.AawReachNm > 0).Select(l => (At: l.Position, Nm: l.AawReachNm)))
                .Where(r => r.Nm > 0).ToList();
            bool Inside(GeoPoint p) => rings.Any(r => GeoPoint.DistanceNm(p, r.At) < r.Nm + d.HeloSamMarginNm - 1e-9);
            double nm = GeoPoint.DistanceNm(from, to);
            if (rings.Count == 0 || nm < 0.1 || !Inside(to))
                return to;
            double bearing = GeoPoint.BearingDeg(from, to);
            for (double back = nm - 1; back > 0; back -= 1)
            {
                GeoPoint p = GeoPoint.Offset(from, bearing, back);
                if (!Inside(p))
                    return p;
            }
            return from;
        }

        // (4.) One new strike at most a look.
        private static void Strike(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            List<StrikeMemory> active = air.Active.ToList();
            if (active.Count >= d.MaxStrikes || picture.Night && !d.NightOps)
                return;
            // (A deck still readying, launching or forming up a strike takes no other.)
            var busy = new HashSet<string>(active.Where(s => !(picture.Strikes.FirstOrDefault(p => p.Number == s.Number) is StrikePicture p) || p.Phase < StrikePhase.Transit)
                                               .SelectMany(s => s.Decks));
            // ((Package L2, the second test: a strike still launched from the Minsk, sinking and no longer leading) Only a deck that runs its
            // air operations (a CVS while it leads its formation) and isn't sinking.)
            // ((Allied battle AI, package 3) Nor a deck of a group the player asked to hold back: its CAP and AEW alone
            // (AllyRequests.HeldBackDecks).)
            ISet<string> held = AllyRequests.HeldBackDecks(picture);
            List<DeckPicture> decks = picture.Decks.Where(x => x.Working && x.RunsAirOps && !x.Sinking && !busy.Contains(x.Tag) && !held.Contains(x.Tag)).ToList();
            if (decks.Count == 0)
                return;
            var targeted = new HashSet<string>(active.Select(s => s.TargetKey));
            bool Free(string key) => !targeted.Contains(key) && !(air.LastStrikeOn.TryGetValue(key, out double last) && now < last + d.RestrikeMinutes - 1e-9);
            var ranked = BattleOdds.Targets(picture, d)
                .Where(c => c.AgeMinutes <= d.StrikeStaleMinutes + 1e-9 && Free(c.Key))
                .Select(c => (Target: c, Field: (BasePicture)null, Score: Score(picture, d, c, decks), Why: (string)null)).ToList();
            // ((Package J) The other side's fields by doctrine (FieldStrikes.Candidates): a threatening one weighed among the ships (the VMF's
            // after the carrier), the rest once no ship can be struck (after every ship target, tried only when none had a package).
            var fields = FieldStrikes.Candidates(picture, d).Where(f => Free(f.Base.Key))
                .Select(f => (Target: f.Base.Track, Field: f.Base, Score: f.Weight / (1 + decks.Min(x => GeoPoint.DistanceNm(x.Position, f.Base.Position)) / DistanceScaleNm),
                              f.Why, f.AfterShips)).ToList();
            ranked.AddRange(fields.Where(f => !f.AfterShips).Select(f => (f.Target, f.Field, f.Score, f.Why)));
            ranked = ranked.OrderByDescending(r => r.Score).ThenBy(r => r.Target.Key, StringComparer.Ordinal).ToList();
            ranked.AddRange(fields.Where(f => f.AfterShips).OrderByDescending(f => f.Score).ThenBy(f => f.Target.Key, StringComparer.Ordinal)
                                .Select(f => (f.Target, f.Field, f.Score, f.Why)));
            // ((Allied battle AI, package 3) A contact the player asked a group with a deck among these to attack: first
            // (AllyRequests.AskedOfDecks), the others after it as ranked.)
            Dictionary<string, string> asked = AllyRequests.AskedOfDecks(picture);
            if (asked.Count > 0)
            {
                var first = ranked.Where(r => r.Field == null && decks.Any(x => asked.TryGetValue(x.Tag, out string key) && key == r.Target.Key)).ToList();
                if (first.Count > 0)
                    ranked = first.Concat(ranked.Where(r => !first.Contains(r))).ToList();
            }
            foreach (var (target, field, _, fieldWhy) in ranked)
            {
                Package package = PackageFor(picture, d, decks, target, field, fieldWhy);
                if (package == null)
                    continue;
                if (package.Wait != null)
                {
                    // (It waits on its best target rather than spend its aircraft on a lesser one.)
                    // ((Package E) Told once a wait: keyed on the target and the loadout, not on the counts in its
                    // text, which change look by look as the decks ready aircraft.)
                    if (air.WaitTold.Add($"strike: {target.Key}: {package.Loadout}"))
                        orders.Add(new AirNote { Text = $"{d.Name}: waits to strike {NameOf(target)}: {package.Wait}" });
                    return;
                }
                // ((Allied battle AI, package 2) Kept clear of its friends (KeepClear): no missile strike is made on
                // a ship with a friend its missiles could take within the keep-clear radius of it; the next target is tried, this one
                // again at each look. Told once a spell. A strike with bombs, or on a field, is not covered. An enemy side: never.
                // (The radius its loadouts' anti-ship missiles' own (Package.AntiShip), at a target.))
                if (picture.Friends.Count > 0 && field == null && package.Missile)
                {
                    if (KeepClear.AntiShip(picture, target.Position, package.AntiShip, atPoint: false) is KeepClear.Held clear)
                    {
                        KeepClear.Tell(air.WaitTold, $"strike: {target.Key}", orders, $"{d.Name}: holds its strike on {NameOf(target)}, holds its fire: {clear.Text}");
                        continue;
                    }
                    KeepClear.Free(air.WaitTold, $"strike: {target.Key}");
                }
                int number = ++air.StrikeCount;
                var order = new StrikeOrder
                {
                    Number = number, TargetKey = target.Key, TargetName = NameOf(target), Loadout = package.Loadout, Missile = package.Missile, Doctrine = d.Name,
                    Strikers = package.Strikers, Missiles = package.Missiles, Needed = package.Needed, Defence = package.Defence, EnemyFighters = package.EnemyFighters,
                    Ew = package.Ew, Datum = target.Position, Reason = package.Why,
                };
                order.Types.AddRange(package.Types);
                order.Decks.AddRange(package.Decks.Select(x => x.Tag));
                order.DeckNames.AddRange(package.Decks.Select(x => x.Name));
                order.Escorts.AddRange(package.Escorts);
                order.Field = field != null;
                order.LandAmmo = package.LandAmmo;
                var memory = new StrikeMemory
                {
                    Number = number, TargetKey = target.Key, TargetName = order.TargetName, Loadout = package.Loadout, Since = now, Strikers = package.Strikers,
                    Escorts = package.Escorts.Sum(e => e.Count), Missile = package.Missile, ReadyUpMinutes = package.ReadyUpMinutes, Field = field != null,
                };
                memory.Decks.AddRange(order.Decks);
                // ((Allied battle AI, package 2) Its anti-ship missiles, for the keep-clear rule on its way.)
                memory.Weapons.AddRange(package.AntiShip);
                // ((Package J, SEAD) Its strikers and escorts taken off the decks' counts first (one owner of every aircraft), then its
                // anti-radiation shooters from what is left, for the radars its side hears round the target (SeadPlanner).)
                foreach (var ((deck, type), n) in package.Taken)
                    if (picture.Deck(deck) is DeckPicture from)
                        DeckCommander.Take(from, type, package.Loadout, n, hold: false);
                foreach (EscortLaunch escort in package.Escorts)
                    if (picture.Deck(escort.DeckTag) is DeckPicture from)
                        DeckCommander.Take(from, escort.Type, escort.Loadout, escort.Count, hold: false);
                if (d.Sead && SeadPlanner.Emitters(picture, d, target).Count > 0)
                {
                    if (!SeadPlanner.AnyAboard(picture))
                    {
                        if (air.WaitTold.Add("sead: none aboard"))
                            orders.Add(new AirNote { Text = $"{d.Name}: no anti-radiation loadout aboard its decks (the game's data gives this side none): its strikes go without SEAD" });
                    }
                    else
                    {
                        var (sead, seadWhy) = SeadPlanner.PackageFor(picture, d, decks, order.Decks, target);
                        order.Sead.AddRange(sead);
                        foreach (SeadLaunch launch in sead)
                        {
                            if (picture.Deck(launch.DeckTag) is DeckPicture from)
                                DeckCommander.Take(from, launch.Type, launch.Loadout, launch.Count, hold: false);
                            memory.Sead.Add(new SeadMemory
                            {
                                EmitterKey = launch.EmitterKey, EmitterName = launch.EmitterName, Ammo = launch.Ammo, Type = launch.Type, Count = launch.Count, Rounds = launch.Rounds,
                                RangeNm = launch.RangeNm, SpeedKn = launch.SpeedKn, SamReachNm = launch.SamReachNm,
                            });
                        }
                        if (seadWhy != null)
                            order.Reason += "; " + seadWhy;
                        // (Its SEAD's decks busy with it too while it readies.)
                        memory.Decks.AddRange(sead.Select(l => l.DeckTag).Where(t => !memory.Decks.Contains(t)).Distinct());
                    }
                }
                // ((Package K) Its stand-off jammers from what its strikers, escorts and SEAD left aboard (one owner), held with it.)
                var (jammers, jamWhy) = ElectronicWarfare.JammersFor(picture, d, decks, order.Decks, target, out JamMemory jam);
                if (jammers.Count > 0)
                {
                    order.Jammers.AddRange(jammers);
                    order.JamHoldMinutes = d.JamHoldMinutes;
                    memory.Jam = jam;
                    foreach (JamLaunch launch in jammers)
                        if (picture.Deck(launch.DeckTag) is DeckPicture from)
                            DeckCommander.Take(from, launch.Type, launch.Loadout, launch.Count, hold: false);
                    memory.Decks.AddRange(jammers.Select(l => l.DeckTag).Where(t => !memory.Decks.Contains(t)).Distinct());
                }
                if (jamWhy != null)
                    order.Reason += "; " + jamWhy;
                air.Strikes[number] = memory;
                air.WaitTold.RemoveWhere(t => t.StartsWith($"strike: {target.Key}:", StringComparison.Ordinal));
                orders.Add(order);
                return;
            }
        }

        // A strike package for `target` (null: nothing ready reaches it).
        internal sealed class Package
        {
            public string Loadout, Why, Wait;
            public bool Missile, Ew;
            public readonly List<string> Types = new List<string>();
            public readonly List<DeckPicture> Decks = new List<DeckPicture>();
            public int Strikers, Missiles, Needed, EnemyFighters;
            public double Defence, ReadyUpMinutes;
            public readonly List<EscortLaunch> Escorts = new List<EscortLaunch>();
            // ((Package J) Its final strikers by (deck, type), taken off the decks' counts with its order (one owner: its SEAD comes from
            // what is left); a field's land-attack missile when it flies no bombs.)
            public readonly Dictionary<(string Deck, string Type), int> Taken = new Dictionary<(string, string), int>();
            public string LandAmmo;
            // ((Allied battle AI, package 2) A missile strike on a ship: its loadouts' anti-ship missiles
            // (LoadoutPicture.AntiShip), whose seekers give the radius it keeps clear of its friends (KeepClear.AntiShipRadiusNm).)
            public readonly List<WeaponPicture> AntiShip = new List<WeaponPicture>();
        }

        // ((Package J) `field`: the target is one of the other side's airfields (its Track): a loadout with bombs for targets ashore, else a
        // land-attack missile, sized to its known air defence (FieldStrikes), its fighters as its side reckons them there; `fieldWhy`: why
        // it is a target.)
        public static Package PackageFor(BattlePicture picture, Doctrine d, IReadOnlyList<DeckPicture> decks, ContactPicture target, BasePicture field = null, string fieldWhy = null)
        {
            // Its strikers: a loadout ready for a strike (the deck's PermittedUsage), with anti-ship missiles or bombs, seeing at night when
            // it is night, its radius (the game's own 300 nm at most) reaching the target from its deck.
            bool ashore = field != null;
            int Weapons(LoadoutPicture l) => ashore ? (l.LandBombs > 0 ? l.LandBombs : l.LandMissile?.Rounds ?? 0) : Math.Max(1, l.MissilesEach);
            var options = new List<(DeckPicture Deck, AboardPicture Type, LoadoutPicture Loadout)>();
            // ((Package L5; the fifth test: "21 usn_fa-18a/usn_s-3a (CAS, bombs) on the Udaloy-class") Never a patrol, ASW, AEW or jamming
            // type, nor an ASW, recon or support loadout, as a striker.)
            foreach (DeckPicture deck in decks)
                foreach (AboardPicture type in deck.Aboard.Where(a => !a.Helicopter && Striker(a)))
                    foreach (LoadoutPicture loadout in type.Loadouts.Where(l => l.StrikeReady > 0 && StrikeLoadout(l) && (ashore ? l.LandBombs > 0 || l.LandMissile != null : l.MissilesEach > 0 || l.Bombs > 0)
                                                                                && (!picture.Night || l.Night)))
                        if (GeoPoint.DistanceNm(deck.Position, target.Position) <= Math.Min(loadout.RadiusNm, BattlePictures.MaxAirStrikeNm) + 1e-9)
                            options.Add((deck, type, loadout));
            // ((Package L5) At a ship: strikes launch from outside the SAM cover its side knows round the target. A missile loadout whose
            // missiles don't reach from beyond it is not flown (the game's MissileAttack launches at their range, its strikers flying on
            // into the SAMs before that); bombs (flown over the target) only at a force with no SAM ring beyond its doctrine's
            // BombSamCapNm, or one whose every such ring its SEAD can take on (SeadPlanner); else it waits for its missile strikers to
            // rearm rather than send bombers into the SAMs.)
            string refused = null;
            if (!ashore && options.Count > 0)
            {
                double cover = SamCoverNm(picture, d, target);
                // (Weighed only when bombers are among the options (it plans a SEAD package to see).)
                string bombsWhy = options.Any(o => o.Loadout.MissilesEach == 0) ? BombsRefused(picture, d, decks, target) : null;
                bool bombsOut = bombsWhy != null && options.Any(o => o.Loadout.MissilesEach == 0);
                bool shortOut = options.Any(o => o.Loadout.MissilesEach > 0 && o.Loadout.AntiShip.RangeNm < cover - 1e-9);
                options = options.Where(o => o.Loadout.MissilesEach > 0 ? o.Loadout.AntiShip.RangeNm >= cover - 1e-9 : bombsWhy == null).ToList();
                var notes = new List<string>();
                if (bombsOut)
                    notes.Add($"no bombers into {bombsWhy}");
                if (shortOut)
                    notes.Add($"no missile strikers whose missiles don't reach from outside its force's known SAM cover ({cover:0} nm)");
                if (notes.Count > 0)
                    refused = string.Join("; ", notes);
            }
            if (options.Count == 0 && refused != null)
            {
                // (Missile strikers of a reach that clears the cover aboard, rearming or readying: it waits for them.)
                double cover = SamCoverNm(picture, d, target);
                var rearming = decks.SelectMany(x => x.Aboard.Where(a => !a.Helicopter && Striker(a) && a.Count > 0)
                        .SelectMany(a => a.Loadouts.Where(l => StrikeLoadout(l) && l.MissilesEach > 0 && l.AntiShip.RangeNm >= cover - 1e-9 && (!picture.Night || l.Night)
                                                               && GeoPoint.DistanceNm(x.Position, target.Position) <= Math.Min(l.RadiusNm, BattlePictures.MaxAirStrikeNm) + 1e-9)))
                    .OrderBy(l => l.Name, StringComparer.Ordinal).FirstOrDefault();
                if (rearming == null)
                    return null;
                var waiting = new Package { Loadout = rearming.Name, Missile = true, Wait = $"{refused}: waits for its {rearming.Name} strikers to ready" };
                return waiting;
            }
            if (options.Count == 0)
                return null;
            // (One loadout a strike, as the game's AirStrike flies one: the one with the most missiles in reach, else bombs.)
            // ((Package J) At a field: bombs first (the game's BombingRun), else a land-attack missile; the most weapons.)
            var groups = options.GroupBy(o => o.Loadout.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Name: g.Key,
                              Missile: ashore ? !g.Any(o => o.Loadout.LandBombs > 0) : g.Any(o => o.Loadout.MissilesEach > 0),
                              Items: g.Where(o => ashore ? (g.Any(x => x.Loadout.LandBombs > 0) ? o.Loadout.LandBombs > 0 : o.Loadout.LandMissile != null)
                                                         : g.Any(x => x.Loadout.MissilesEach > 0) ? o.Loadout.MissilesEach > 0 : o.Loadout.Bombs > 0).ToList()))
                .OrderByDescending(g => ashore ? !g.Missile : g.Missile).ThenByDescending(g => g.Items.Sum(o => o.Loadout.StrikeReady * Weapons(o.Loadout)))
                .ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
            var best = groups[0];
            List<(DeckPicture Deck, AboardPicture Type, LoadoutPicture Loadout)> items = best.Items
                .OrderBy(o => decks.ToList().IndexOf(o.Deck)).ThenByDescending(o => o.Loadout.StrikeReady).ThenBy(o => o.Type.Type, StringComparer.Ordinal).ToList();
            int ready = items.Sum(o => o.Loadout.StrikeReady);
            int missiles = items.Sum(o => o.Loadout.StrikeReady * (ashore ? o.Loadout.LandMissile?.Rounds ?? 0 : o.Loadout.MissilesEach));
            var package = new Package { Loadout = best.Name, Missile = best.Missile, ReadyUpMinutes = items.Max(o => o.Loadout.ReadyUpMinutes) };
            package.Types.AddRange(items.Select(o => o.Type.Type).Distinct());
            if (ashore && best.Missile)
                package.LandAmmo = items.Select(o => o.Loadout.LandMissile?.Ammo).FirstOrDefault(a => a != null);
            else if (best.Missile)
                package.AntiShip.AddRange(items.Select(o => o.Loadout.AntiShip).Where(w => w != null));
            package.Defence = ashore ? FieldStrikes.Defence(field) : SalvoPlanner.Defence(picture, d, target);
            // ((0.26, own ratings; re-anchored) StrikeFactor is missiles a point of the game's AAW: a point of the mod's own is
            // 1 / UnitRatings.AnchorAaw (214/230) of it, x 0.93.) ((1.0.1 salvosize) At most 2 a point at an identified ship: SalvoPlanner.FactorOn.)
            double factor = SalvoPlanner.FactorOn(target, d.StrikeFactor);
            package.Needed = ashore ? 0 : Math.Max(d.MinSalvo, (int)Math.Ceiling(factor / Sim.UnitRatings.AnchorAaw * package.Defence - 1e-9));
            double each = best.Missile ? missiles / (double)ready : 0;
            // ((0.26, own ratings; re-anchored) The doctrine's BombersPerAaw is a point of the game's AAW (and of the land table's,
            // FieldStrikes, unchanged): at ships, a point of the mod's own is 1 / UnitRatings.AnchorAaw (214/230) of it.)
            int strikers = ashore ? FieldStrikes.StrikersFor(d, field)
                : best.Missile ? (int)Math.Ceiling(package.Needed / each - 1e-9) : Math.Max(2, (int)Math.Ceiling(d.BombersPerAaw / Sim.UnitRatings.AnchorAaw * package.Defence - 1e-9));
            // Escorts against fighters its side knows: from the package's decks, fighters beyond its CAP reserve and the strikers they give.
            package.EnemyFighters = ashore ? FieldStrikes.EnemyFighters(picture, d, field) : EnemyFighters(picture, d, target);
            int wantEscorts = package.EnemyFighters > 0 ? (int)Math.Ceiling(d.EscortRatio * strikers - 1e-9) : 0;
            Dictionary<(string, string), int> striking = Allocate(items, Math.Min(StrikeCap, strikers));
            var escorts = new List<EscortLaunch>();
            if (wantEscorts > 0)
                foreach (DeckPicture deck in items.Select(o => o.Deck).Distinct())
                {
                    int reserve = Reserve(d, deck);
                    foreach (AboardPicture type in deck.Aboard.Where(a => a.Fighter).OrderBy(a => a.Type, StringComparer.Ordinal))
                    {
                        // (At night only a fit that sees air targets at night, the game's own CAP test.)
                        LoadoutPicture a2a = type.Loadouts.Where(l => l.Role == AirRole.AirSuperiority && l.AirToAir > 0 && l.CapReady > 0 && (!picture.Night || l.NightAir)
                                                                      && l.RadiusNm >= GeoPoint.DistanceNm(deck.Position, target.Position))
                            .OrderByDescending(l => l.AirToAir).ThenBy(l => l.Name, StringComparer.Ordinal).FirstOrDefault();
                        if (a2a == null)
                            continue;
                        int free = Math.Min(a2a.CapReady, type.Count - (striking.TryGetValue((deck.Tag, type.Type), out int taken) ? taken : 0));
                        int kept = Math.Min(free, reserve);
                        reserve -= kept;
                        int give = Math.Min(free - kept, wantEscorts - escorts.Sum(e => e.Count));
                        if (give > 0)
                            escorts.Add(new EscortLaunch
                            {
                                DeckTag = deck.Tag, Type = type.Type, Loadout = a2a.Name, Count = give,
                                HoldAt = GeoPoint.Offset(deck.Position, GeoPoint.BearingDeg(deck.Position, target.Position), EscortHoldNm),
                            });
                    }
                }
            int escorted = escorts.Sum(e => e.Count);
            int uncovered = Math.Max(0, package.EnemyFighters - escorted);
            strikers += (int)Math.Ceiling(d.CapAttrition * uncovered - 1e-9);
            bool allIn = target.Identified && target.Role == ContactRole.Carrier && d.AllInOnCarrier && target.AgeMinutes <= 1e-9;
            int want = Math.Min(StrikeCap, allIn ? ready : strikers);
            int least = (int)Math.Ceiling(d.MinStrikeShare * want - 1e-9);
            // ((1.0.1 a6share; the Midway with one A-6 never made a package) Its wing holds fewer of the strike's types than that share
            // (aboard its decks, and those of them up from there: a strike on its way home counts, it comes back to arm): it strikes with
            // what is ready rather than wait for aircraft it no longer has, so long as that is still a salvo (its doctrine's MinSalvo
            // missiles at a ship; two aircraft else). The bomb rule stands (BombsRefused, above).
            int wing = items.Select(o => (o.Deck, o.Type)).Distinct()
                .Sum(o => o.Type.Count + picture.Aircraft.Count(a => a.HomeTag == o.Deck.Tag && a.Type == o.Type.Type));
            bool allItHas = ready < least && wing < least && ready > 0 && (best.Missile && !ashore ? missiles >= d.MinSalvo : ready >= 2);
            if (allItHas)
                least = ready;
            if (ready < least)
            {
                package.Wait = $"{ready} {best.Name} aircraft ready of the {want} it wants ({d.MinStrikeShare:P0} needed)";
                return package;
            }
            package.Strikers = Math.Min(want, ready);
            package.Missiles = best.Missile ? Allocate(items, package.Strikers).Sum(e => e.Value * (ashore ? items.First(o => o.Deck.Tag == e.Key.Item1 && o.Type.Type == e.Key.Item2).Loadout.LandMissile?.Rounds ?? 0
                                                                                                    : items.First(o => o.Deck.Tag == e.Key.Item1 && o.Type.Type == e.Key.Item2).Loadout.MissilesEach)) : 0;
            // (Escorts not beyond what the final package's strikers leave aboard.)
            Dictionary<(string, string), int> final = Allocate(items, package.Strikers);
            foreach (var entry in final)
                package.Taken[entry.Key] = entry.Value;
            foreach (EscortLaunch escort in escorts)
            {
                DeckPicture from = items.Select(o => o.Deck).First(x => x.Tag == escort.DeckTag);
                AboardPicture type = from.Aboard.First(a => a.Type == escort.Type);
                int left = type.Count - (final.TryGetValue((escort.DeckTag, escort.Type), out int taken) ? taken : 0) - Reserve(d, from);
                escort.Count = Math.Max(0, Math.Min(escort.Count, left));
            }
            package.Escorts.AddRange(escorts.Where(e => e.Count > 0));
            package.Decks.AddRange(items.Select(o => o.Deck).Distinct().Where(x => final.Keys.Any(k => k.Item1 == x.Tag)));
            package.Ew = package.Decks.Any(x => x.Aboard.Any(a => a.Loadouts.Any(l => string.Equals(l.Name, "EW", StringComparison.OrdinalIgnoreCase) && l.StrikeReady > 0)));
            string unknown = target.Identified ? "" : ", unidentified: the median warship";
            package.Why = (ashore
                              ? $"{d.Name}: an airfield, {fieldWhy ?? "a field"} ({d.Fields}); its known air defence {package.Defence:0.#} "
                                + (field.Sams.Count > 0 ? $"({field.Sams.Count} SAM site(s) its side holds)" : $"(no SAM site known: {FieldStrikes.UnknownDefence:0} taken)")
                                + $": {FieldStrikes.StrikersFor(d, field)} strikers ({FieldStrikes.BaseStrikers} at least, {d.BombersPerAaw:0.#} a point, {FieldStrikes.BaseStrikersPerSam} more a site)"
                                + (best.Missile ? $", its {package.LandAmmo}" : ", bombs")
                              : $"{d.Name}: {(target.Identified ? target.Role.ToString().ToLowerInvariant() : "unidentified")} first by its priority; its air defence {package.Defence:0.#}{unknown}"
                                + (best.Missile ? $" x {factor / Sim.UnitRatings.AnchorAaw:0.##} = {package.Needed} missiles, {each:0.#} an aircraft" : $": {d.BombersPerAaw / Sim.UnitRatings.AnchorAaw:0.##} bomber(s) a point"))
                          + (package.EnemyFighters > 0 ? $"; {package.EnemyFighters} enemy fighter(s) reckoned over it, {package.Escorts.Sum(e => e.Count)} escort(s)" + (uncovered > 0 ? $", {(int)Math.Ceiling(d.CapAttrition * uncovered - 1e-9)} striker(s) more for those unmatched" : "")
                              : "; no enemy fighters known: no escort")
                          + (allIn ? "; a carrier: everything ready" : "")
                          + (package.Strikers < want ? $"; {package.Strikers} of the {want} it wants ready" + (allItHas ? $": all it has ({wing} in its wing)" : "") : "")
                          + $"; {GeoPoint.DistanceNm(package.Decks[0].Position, target.Position):0} nm{(target.AgeMinutes > 0 ? $", its track {target.AgeMinutes:0} min old" : "")}";
            return package;
        }

        // `count` strikers shared out as the game's Launch takes them: deck by deck, type by type (the most ready first).
        private static Dictionary<(string, string), int> Allocate(List<(DeckPicture Deck, AboardPicture Type, LoadoutPicture Loadout)> items, int count)
        {
            var taken = new Dictionary<(string, string), int>();
            foreach (var (deck, type, loadout) in items)
            {
                if (count <= 0)
                    break;
                int take = Math.Min(count, loadout.StrikeReady);
                if (take <= 0)
                    continue;
                taken[(deck.Tag, type.Type)] = (taken.TryGetValue((deck.Tag, type.Type), out int had) ? had : 0) + take;
                count -= take;
            }
            return taken;
        }

        // The fighters its side reckons over `target`: those it has identified within EnemyCapNm of it (seen within StaleMinutes), or a
        // share (EnemyCapShare) of an identified carrier's in its force, whichever is more.
        public static int EnemyFighters(BattlePicture picture, Doctrine d, ContactPicture target)
        {
            int seen = AirContacts(picture).Count(c => c.Identified && c.AirFighter && c.AgeMinutes <= d.StaleMinutes + 1e-9 && GeoPoint.DistanceNm(c.Position, target.Position) <= EnemyCapNm);
            int carriers = BattleOdds.Cluster(picture, d, target).Where(c => c.Identified && c.Role == ContactRole.Carrier)
                .Sum(c => (int)Math.Ceiling(c.CarrierFighters * EnemyCapShare - 1e-9));
            return Math.Max(seen, carriers);
        }

        // (5.) Its strikes' escorts.
        private static void Escorts(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            foreach (StrikeMemory strike in air.Strikes.Values.Where(s => s.Escorts > 0 && !s.EscortsHome))
            {
                List<AircraftPicture> escorts = picture.Aircraft.Where(a => a.Mission == AirMission.Escort && a.Strike == strike.Number).ToList();
                StrikePicture seen = picture.Strikes.FirstOrDefault(s => s.Number == strike.Number);
                if (strike.Ended || strike.Aborted || seen == null || seen.Phase >= StrikePhase.Retreating)
                {
                    // (Home each as it is found up: one still on the deck when its strike was called back is sent home once launched; the
                    // strike over, nothing more is looked for.)
                    foreach (string pair in escorts.Select(a => a.PairKey ?? a.Key).Distinct())
                        air.EscortsOn.Remove(pair);
                    List<AircraftPicture> going = escorts.Where(a => strike.EscortsSent.Add(a.Key)).ToList();
                    if (going.Count > 0)
                    {
                        var home = new EscortOrder { Strike = strike.Number, Home = true, Reason = strike.Aborted ? "its strike called back" : "its strike over" };
                        home.Keys.AddRange(going.Select(a => a.Key));
                        orders.Add(home);
                    }
                    if (strike.Ended)
                        strike.EscortsHome = true;
                    continue;
                }
                if (escorts.Count == 0 || seen.Phase < StrikePhase.Transit || !(seen.Leader is GeoPoint lead))
                    continue;
                // Fighters threatening it: identified, live, within EscortEngageNm of its leader; one a pair, the nearest.
                List<ContactPicture> threats = AirContacts(picture).Where(c => c.Identified && c.AirFighter && c.AgeMinutes <= 1e-9 && GeoPoint.DistanceNm(lead, c.Position) <= EscortEngageNm)
                    .OrderBy(c => GeoPoint.DistanceNm(lead, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
                var free = new List<AircraftPicture>();
                var taken = new HashSet<string>();
                foreach (IGrouping<string, AircraftPicture> pair in escorts.GroupBy(a => a.PairKey ?? a.Key).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    air.EscortsOn.TryGetValue(pair.Key, out string had);
                    ContactPicture on = threats.FirstOrDefault(c => c.Key == had) ?? threats.FirstOrDefault(c => !taken.Contains(c.Key)) ?? threats.FirstOrDefault();
                    if (on == null || pair.All(a => !a.Fighter))
                    {
                        if (had != null)
                        {
                            air.EscortsOn.Remove(pair.Key);
                            var release = new InterceptReleaseOrder { PairKey = pair.Key, Reason = $"strike {strike.Number}'s escort: no fighter threatening it now" };
                            release.FighterKeys.AddRange(pair.Select(a => a.Key));
                            orders.Add(release);
                        }
                        free.AddRange(pair);
                        continue;
                    }
                    taken.Add(on.Key);
                    air.EscortsOn[pair.Key] = on.Key;
                    var engage = new InterceptOrder
                    {
                        PairKey = pair.Key, TargetKey = on.Key, TargetName = NameOf(on), Nm = GeoPoint.DistanceNm(lead, on.Position), Escort = true, Fresh = had != on.Key,
                        Reason = $"strike {strike.Number}'s escort: a fighter {GeoPoint.DistanceNm(lead, on.Position):0} nm from the strike",
                    };
                    engage.FighterKeys.AddRange(pair.Select(a => a.Key));
                    orders.Add(engage);
                }
                if (free.Count == 0)
                    continue;
                // ((Package J) A field's too: its known SAM sites' rings, FieldStrikes.Look.)
                ContactPicture target = TargetOf(picture, strike.TargetKey);
                GeoPoint aim;
                string where;
                // (Never nearer the target than EscortStandOff: outside the SAMs of the target's force as
                // its side knows them, with CapSamMarginNm, and not past its strikers' launch point; held there, on the line from the target to
                // the strike's leader. (Not the game's transition end, which it works out from the SAMs of the units truly near the target.))
                if (target != null)
                {
                    double standOff = EscortStandOffNm(picture, d, target, seen);
                    double nm = GeoPoint.DistanceNm(target.Position, lead), from = Math.Max(standOff, nm - EscortLeadNm);
                    aim = nm < 0.1 ? lead : GeoPoint.Offset(target.Position, GeoPoint.BearingDeg(target.Position, lead), from);
                    where = from > nm - EscortLeadNm + 1e-6 ? $"held {standOff:0} nm from the target, outside its force's air defence as its side knows it" : $"{EscortLeadNm:0} nm ahead of its strike on its way";
                }
                else
                {
                    aim = strike.EscortAim ?? lead;
                    where = "held where it was sent, its strike's target not on the plot";
                }
                if (strike.EscortAim is GeoPoint was && GeoPoint.DistanceNm(was, aim) < ReaimNm)
                    continue;
                strike.EscortAim = aim;
                var move = new EscortOrder { Strike = strike.Number, To = aim, Reason = where };
                move.Keys.AddRange(free.Select(a => a.Key));
                orders.Add(move);
            }
        }

        // ((Package L3; the third test: a new pair a minute sent at one Ka-27PL 105-110 nm off) What its fighters go for: an aircraft that
        // threatens it (a striker, a fighter, a scout that targets its ships for the enemy's missiles, an EW or AEW aircraft, any not
        // identified as an ASW type); an ASW aircraft (a helicopter, a patrol aircraft that is no scout) only within AswThreatNm of its
        // ships or its submarines, hunting them. One pair a target (no second pair on a target taken), its pair kept on it.
        public const double AswThreatNm = 30;

        public static bool Threatens(BattlePicture picture, ContactPicture c) =>
            !c.AirAsw || c.AirStriker || c.AirFighter || c.AirScout
            || picture.Groups.SelectMany(g => g.Units).Select(u => u.Position).Concat(picture.Submarines.Select(s => s.Position))
                .Any(p => GeoPoint.DistanceNm(p, c.Position) <= AswThreatNm);

        // (6.) Its fighters up on the identified raids near its ships and decks.
        private static void Intercepts(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            var near = new List<GeoPoint>(picture.Decks.Select(x => x.Position).Concat(picture.Groups.SelectMany(g => g.Units.Select(u => u.Position))));
            double Nearest(ContactPicture c) => near.Count == 0 ? double.MaxValue : near.Min(p => GeoPoint.DistanceNm(p, c.Position));
            List<ContactPicture> held = AirContacts(picture).Where(c => c.Identified && c.AgeMinutes <= 1e-9 && Nearest(c) <= d.InterceptNm * InterceptHoldFactor && Threatens(picture, c)
                                                                      // ((Package L4) Never into the enemy's air defence as its side knows it.)
                                                                      && CapEngagement.Refusal(picture, d, air, c) == null)
                .ToList();
            List<ContactPicture> raids = held.Where(c => Nearest(c) <= d.InterceptNm).ToList();
            // ((Package F, scout survival) A doctrine that keeps its scouts under its CAP goes for the identified fighters closing on one of
            // them wherever they are (E's kill-the-archer is the mirror), with the strikers, before the rest.)
            var onScouts = new HashSet<string>();
            if (d.ScoutsUnderCap && picture.DeckOps)
                foreach (ContactPicture c in DeckCommander.ScoutThreats(picture, d).Select(t => t.Threat).Where(c => c.Identified).Distinct())
                {
                    onScouts.Add(c.Key);
                    if (!held.Contains(c))
                        held.Add(c);
                    if (!raids.Contains(c))
                        raids.Add(c);
                }
            int Rank(ContactPicture c) => onScouts.Contains(c.Key) ? Math.Min(1, InterceptRank(d, c)) : InterceptRank(d, c);
            var decks = new HashSet<string>(picture.Decks.Select(x => x.Tag));
            List<IGrouping<string, AircraftPicture>> pairs = picture.Aircraft
                // (Never a campaign flight: a raid's escort, a campaign CAP, flies its campaign mission.)
                .Where(a => a.Fighter && !a.Campaign && a.HomeTag != null && decks.Contains(a.HomeTag)
                            && (a.Mission == AirMission.Cap || a.Mission == AirMission.Intercept || a.Mission == AirMission.Other))
                .GroupBy(a => a.PairKey ?? a.Key).ToList();
            foreach (var entry in air.Intercepts.ToList())
            {
                IGrouping<string, AircraftPicture> pair = pairs.FirstOrDefault(p => p.Key == entry.Key);
                if (pair != null && held.Any(c => c.Key == entry.Value))
                    continue;
                air.Intercepts.Remove(entry.Key);
                var release = new InterceptReleaseOrder
                {
                    PairKey = entry.Key,
                    // ((Package L3) An ASW aircraft still held but no threat now: said so.)
                    Reason = pair == null ? "its fighters gone home, short of fuel or weapons, or down"
                        : AirContacts(picture).FirstOrDefault(c => c.Key == entry.Value && c.Identified && c.AgeMinutes <= 1e-9) is ContactPicture still && !Threatens(picture, still)
                            ? $"its target an ASW aircraft no longer within {AswThreatNm:0} nm of its ships or submarines"
                        : AirContacts(picture).FirstOrDefault(c => c.Key == entry.Value && c.AgeMinutes <= 1e-9) is ContactPicture inside && CapEngagement.Refusal(picture, d, air, inside) is string why
                            ? $"its target {why}"
                            : $"its target gone, lost or beyond {d.InterceptNm * InterceptHoldFactor:0} nm",
                };
                if (pair != null)
                    release.FighterKeys.AddRange(pair.Select(a => a.Key));
                orders.Add(release);
            }
            if (raids.Count == 0 && air.Intercepts.Count == 0)
                return;
            var taken = new HashSet<string>(air.Intercepts.Values);
            foreach (IGrouping<string, AircraftPicture> pair in pairs.OrderBy(p => held.Select(c => GeoPoint.DistanceNm(p.First().Position, c.Position)).DefaultIfEmpty(double.MaxValue).Min())
                         .ThenBy(p => p.Key, StringComparer.Ordinal))
            {
                bool mine = air.Intercepts.TryGetValue(pair.Key, out string given);
                // (A pair the game has engaged on its own is left to it.)
                if (!mine && pair.Any(a => a.Busy))
                    continue;
                GeoPoint at = pair.First().Position;
                // ((Package E, "kill the archer") A doctrine that KillsArchers takes the identified scouts first (the Bear-D or May that
                // targets its ships for the raid it cues), then the strikers; the others strikers first. ((Package L3) One pair a target: a
                // pair with none left untaken stays on its station, no second pair sent after a target another already chases.)
                ContactPicture target = mine ? held.First(c => c.Key == given)
                    : raids.Where(c => !taken.Contains(c.Key)).OrderBy(Rank).ThenBy(c => GeoPoint.DistanceNm(at, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
                if (target == null)
                    continue;
                taken.Add(target.Key);
                air.Intercepts[pair.Key] = target.Key;
                var order = new InterceptOrder
                {
                    PairKey = pair.Key, TargetKey = target.Key, TargetName = NameOf(target), Nm = Nearest(target), Fresh = !mine,
                    Reason = $"{d.Name}: {(target.AirScout ? (d.KillsArchers ? "a scout, first (it kills the archer before the arrows)" : "a scout") : target.AirStriker ? "a striker" : target.AirFighter ? "a fighter" : "an aircraft")} "
                             + (onScouts.Contains(target.Key) ? "closing on one of its scouts (it keeps them under its CAP)"
                                 : $"identified {Nearest(target):0} nm from its ships (it meets raids within {d.InterceptNm:0} nm)"),
                };
                order.FighterKeys.AddRange(pair.Select(a => a.Key));
                orders.Add(order);
            }
        }

        // ((Package F) The fighters a deck keeps back from searches and escorts: none where the carrier ops commander plans the deck (its
        // stations, alerts and reserve are held there already, DeckCommander.Holds), else the doctrine's CapReserve for the game's own CAP.)
        public static int Reserve(Doctrine d, DeckPicture deck) => deck.Planned ? 0 : d.CapReserve;

        // ((Package E) Which raid a free pair goes for first: a scout for a doctrine that KillsArchers, then a striker, then the rest.)
        public static int InterceptRank(Doctrine d, ContactPicture c) => d.KillsArchers && c.AirScout ? 0 : c.AirStriker ? 1 : 2;

        // (Package B's time on target) Its strikes on their way with anti-ship missiles, as salvo shooters: each at its launch point (the
        // range its run starts at, MissileAttack's, where its route first comes within it: ToLaunch), ready when it gets there (EtaSeconds at its
        // leader's speed), its missiles all of the package's, launched from as many aircraft; aimed at its own target only. It can't wait:
        // SalvoPlanner.Schedule times the ships' missiles to arrive with its own.
        public static List<SalvoShooter> Shooters(BattlePicture picture)
        {
            var shooters = new List<SalvoShooter>();
            foreach (StrikePicture strike in picture.Strikes.Where(s => s.Phase == StrikePhase.Transit && s.Missiles > 0 && s.Leader != null && s.Weapon != null && s.LaunchNm > 0)
                         .OrderBy(s => s.Number))
            {
                ContactPicture target = picture.Contacts.FirstOrDefault(c => c.Key == strike.TargetKey);
                if (target == null)
                    continue;
                // ((Package L6) Its launch point where its route first comes within its run's range, the way there flown leg by leg.)
                var (toLaunch, launch) = ToLaunch(strike, target.Position);
                WeaponPicture w = strike.Weapon;
                var weapon = new WeaponPicture
                {
                    Ammo = w.Ammo, Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = (strike.LaunchNm + AircraftReachSlackNm) / SalvoPlanner.InRangeShare, MinRangeNm = w.MinRangeNm,
                    Rounds = strike.Missiles, Full = strike.Missiles, SpeedKn = w.SpeedKn, Launchers = Math.Max(1, strike.Aircraft), Loaded = -1, CycleSeconds = 2, DelaySeconds = 2,
                    TerminalSpeedKn = w.TerminalSpeedKn, TerminalNm = w.TerminalNm, LoftSpeedKn = w.LoftSpeedKn, LoftBeyondNm = w.LoftBeyondNm,
                    // ((Allied battle AI, package 2) Its seeker, for the keep-clear rule.)
                    SeekerOnNm = w.SeekerOnNm, SeekerNm = w.SeekerNm,
                };
                var shooter = new SalvoShooter
                {
                    Tag = StrikeTag(strike.Number), Name = $"strike {strike.Number} ({strike.Aircraft} aircraft)", Nation = strike.Nation, Kind = ShooterKind.Aircraft,
                    Position = launch, Target = strike.TargetKey, ReadySeconds = EtaSeconds(toLaunch, 0, strike.LeaderSpeedKn),
                };
                shooter.Weapons.Add(weapon);
                shooters.Add(shooter);
            }
            return shooters;
        }

        public static string StrikeTag(int number) => $"strike:{number}";

        // The seconds a strike's leader `nm` from its target takes to its launch range `launchNm` at `speedKn` (LeastStrikeSpeedKn at
        // least), and half the game's MissileAttack look.
        public static double EtaSeconds(double nm, double launchNm, double speedKn) =>
            Math.Max(0, nm - launchNm) / Math.Max(LeastStrikeSpeedKn, speedKn) * 3600 + MissileAttackTickSeconds / 2;

        // ((Package L6) The same for a strike on its way, along its route (ToLaunch) to its run's range of `target`.)
        public static double EtaSeconds(StrikePicture strike, GeoPoint target) => EtaSeconds(ToLaunch(strike, target).Nm, 0, strike.LeaderSpeedKn);

        // ((Package L6; the sixth test: strike 1 reckoned 6 min from its launch point at 29 min, there at 49; its jammers on 8 min early)
        // The way a strike's leader has left to its launch point, and that point: along its route (StrikePicture.Route, the game's flank
        // dogleg) to where it first comes within its run's range (LaunchNm) of `target`, then straight in at it (the game's MissileAttack
        // flies at its aim). A leader already within its run's range is there. (The distance to a point along a leg is convex: it comes
        // within the range once, from its nearest approach back.)
        public static (double Nm, GeoPoint Launch) ToLaunch(StrikePicture strike, GeoPoint target)
        {
            GeoPoint at = strike.Leader ?? target;
            double range = Math.Max(0, strike.LaunchNm), walked = 0;
            if (GeoPoint.DistanceNm(at, target) <= range + 1e-9)
                return (0, at);
            foreach (GeoPoint next in (strike.Route ?? Enumerable.Empty<GeoPoint>()).Append(target))
            {
                double leg = GeoPoint.DistanceNm(at, next);
                if (leg < 1e-6)
                    continue;
                double bearing = GeoPoint.BearingDeg(at, next);
                double Off(double nm) => GeoPoint.DistanceNm(GeoPoint.Offset(at, bearing, nm), target);
                // (Its nearest approach to the target on this leg, then where it first comes within the range before it.)
                double lo = 0, hi = leg;
                for (int i = 0; i < 60; i++)
                {
                    double a = lo + (hi - lo) / 3, b = hi - (hi - lo) / 3;
                    if (Off(a) <= Off(b))
                        hi = b;
                    else
                        lo = a;
                }
                double nearest = (lo + hi) / 2;
                if (Off(nearest) <= range + 1e-9)
                {
                    (lo, hi) = (0, nearest);
                    for (int i = 0; i < 60; i++)
                    {
                        double mid = (lo + hi) / 2;
                        if (Off(mid) <= range)
                            hi = mid;
                        else
                            lo = mid;
                    }
                    return (walked + hi, GeoPoint.Offset(at, bearing, hi));
                }
                walked += leg;
                at = next;
            }
            return (walked, at);
        }

        // Its doctrine's priority over the distance from its nearest deck.
        // ((Package E) An unidentified ship at a formation's centre inferred a carrier (InfersCarrier); a ship shadowing its groups struck as
        // a carrier would be by a doctrine that KillsArchers (BattleOdds.Shadowing: the tattletale that targets them).)
        public static double Score(BattlePicture picture, Doctrine d, ContactPicture contact, IReadOnlyList<DeckPicture> decks)
        {
            double weight = d.PriorityOf(picture, contact);
            if (d.KillsArchers && BattleOdds.Shadowing(picture, d, contact))
                weight = Math.Max(weight, d.PriorityOf(ContactRole.Carrier));
            // ((Package L2) One that can reach one of its landings or convoys first: its decks strike what threatens the landing.)
            if (ThreatensObjective(picture, d, contact))
                weight *= d.ObjectiveThreatFactor;
            return weight / (1 + decks.Min(x => GeoPoint.DistanceNm(x.Position, contact.Position)) / DistanceScaleNm);
        }

        // ((Package L2) Whether `contact` can reach one of the side's landings or convoys afloat (within its reach and the doctrine's margin).)
        public static bool ThreatensObjective(BattlePicture picture, Doctrine d, ContactPicture contact) =>
            picture.Groups.Any(g => g.Objective != null && g.Units.Count > 0
                                    && GeoPoint.DistanceNm(g.Position, contact.Position) <= BattleOdds.Reach(contact, picture) + d.StandOffMarginNm + 1e-9);

        private static string NameOf(ContactPicture contact) =>
            contact.Identified ? $"the {contact.Name}" : contact.Kind == TrackKind.Air ? "an air contact (unidentified)" : "a surface contact (unidentified)";
    }
}
