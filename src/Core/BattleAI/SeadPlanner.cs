using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package J: our own anti-radar (SEAD)
    // packages) The game's AirStrike has a SEAD type whose attack state is empty (AirStrikeStates.SEAD: onEnter logs, onUpdate does
    // nothing: its aircraft would orbit), so the air commander's strikes get their anti-radiation shooters from here, flown by the mod:
    // 1. Package (with a strike's order, AirCommander.Strike): the radars its side holds on ESM, live, round the strike's target (Emitters:
    //    the classified ships within BattleOdds.ClusterNm with SAMs as its side knows them, AirCommander.SamReach, and the land SAM sites its
    //    table holds near a field, FieldStrikes.SamNm), the farthest-reaching first; for each, SeadPerEmitter aircraft (MaxSead in all) in a
    //    loadout with an anti-radiation missile (LoadoutPicture.Arm: the game's AntiRadiationHoming; the A-7E's and F/A-18's HARM and
    //    Shrike, the EA-6B's HARM, the Su-24's Kh-58) ready for a strike on the decks, drawn from what the strike's own package left (the
    //    decks' counts taken down first: one owner of every aircraft, the carrier ops' holds already off them), whose missiles reach the
    //    radar from outside its SAMs (Arm.RangeNm x InRangeShare >= its SAM reach + HoldMarginNm: a stand-off shot; a Shrike against an
    //    SA-N-6 can't, and is not sent), their hold within their radius (RadiusShare). None aboard: told once, no SEAD.
    // 2. Plan (each look, after the strikes): each emitter's shooters (assigned as they come up, by type) held at their hold point (on the
    //    line from the radar to them, outside its SAMs, inside their missiles' reach; again once it moves ReaimNm); once the strike is on its
    //    way (Transit, its leader and its run's range known: the same reckoning as package B's time on target, AirCommander.EtaSeconds and
    //    SalvoPlanner.Flight) their shot is due at the strike's arrival less the doctrine's SeadLeadSeconds less their missiles' flight
    //    (FireWindowMinutes ahead: the half-second watcher fires it at its minute), given only while the radar is held live on ESM (a
    //    silent radar: held fire, told once) and to those within their missiles' reach of it; once fired, or the strike called back or
    //    over, home (each once). The ARM's homing is the game's own.
    internal static class SeadPlanner
    {
        public const double HoldMarginNm = 10, InRangeShare = 0.85, HoldShare = 0.6, RadiusShare = 0.8, ReaimNm = 5, FireWindowMinutes = 1, HomeAfterFiringMinutes = 2;
        // (A shot not given (the radar silent at its minute, the game taking no task) is planned again this
        // many times at most, then its shooters go home.)
        public const int MaxRetries = 4;

        // The radars a strike on `target` faces that its side holds live on ESM, with SAMs, the farthest-reaching first.
        public static List<ContactPicture> Emitters(BattlePicture picture, Doctrine d, ContactPicture target)
        {
            IEnumerable<ContactPicture> ships = picture.Contacts.Where(c => c.Kind == TrackKind.Surface && c.Classified && c.Emitting && c.AgeMinutes <= 1e-9
                                                                            && AirCommander.SamReach(picture, c) > 0
                                                                            && GeoPoint.DistanceNm(c.Position, target.Position) <= BattleOdds.ClusterNm + 1e-9);
            IEnumerable<ContactPicture> land = picture.LandTracks.Where(t => t.Emitting && t.AgeMinutes <= 1e-9 && t.AawReachNm > 0
                                                                            && GeoPoint.DistanceNm(t.Position, target.Position) <= Math.Max(BattleOdds.ClusterNm, FieldStrikes.SamNm) + 1e-9);
            return ships.Concat(land).OrderByDescending(c => Reach(picture, c)).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        }

        public static double Reach(BattlePicture picture, ContactPicture emitter) => emitter.Kind == TrackKind.Land ? emitter.AawReachNm : AirCommander.SamReach(picture, emitter);

        // Whether any deck of the side holds an anti-radiation loadout at all (the game's data may offer none for a side).
        public static bool AnyAboard(BattlePicture picture) => picture.Decks.Any(x => x.Aboard.Any(a => !a.Helicopter && a.Loadouts.Any(l => l.Arm != null)));

        // (1.) The SEAD launches for a strike on `target` from `decks` (its package's first), and why; empty with none to be had.
        public static (List<SeadLaunch> Launches, string Why) PackageFor(BattlePicture picture, Doctrine d, IReadOnlyList<DeckPicture> decks, IReadOnlyCollection<string> packageDecks,
            ContactPicture target)
        {
            var launches = new List<SeadLaunch>();
            if (!d.Sead)
                return (launches, null);
            List<ContactPicture> emitters = Emitters(picture, d, target);
            if (emitters.Count == 0)
                return (launches, null);
            var notes = new List<string>();
            var free = new Dictionary<(string Deck, string Type), int>();
            List<(GeoPoint At, double Nm)> rings = Rings(picture, d);
            foreach (ContactPicture emitter in emitters)
            {
                int want = Math.Min(d.SeadPerEmitter, d.MaxSead - launches.Sum(l => l.Count));
                if (want <= 0)
                    break;
                double sams = Reach(picture, emitter);
                bool blocked = false;
                var options = new List<(DeckPicture Deck, AboardPicture Type, LoadoutPicture Loadout, double HoldNm, GeoPoint Hold)>();
                foreach (DeckPicture deck in decks.Where(x => x.Working))
                    foreach (AboardPicture type in deck.Aboard.Where(a => !a.Helicopter))
                        foreach (LoadoutPicture l in type.Loadouts.Where(l => l.Arm != null && l.Arm.Rounds > 0 && l.StrikeReady > 0 && (!picture.Night || l.Night)))
                        {
                            double reach = l.Arm.RangeNm * InRangeShare;
                            if (reach < sams + HoldMarginNm - 1e-9)
                                continue;
                            double holdNm = Math.Min(reach, Math.Max(sams + HoldMarginNm, l.Arm.RangeNm * HoldShare));
                            // ((Package L5) Outside every SAM ring its side knows, not just the radar's own: ClearHold.)
                            if (!(ClearHold(rings, emitter, deck.Position, holdNm, reach) is GeoPoint hold))
                            {
                                blocked = true;
                                continue;
                            }
                            if (GeoPoint.DistanceNm(deck.Position, hold) > l.RadiusNm * RadiusShare + 1e-9)
                                continue;
                            options.Add((deck, type, l, holdNm, hold));
                        }
                if (options.Count == 0)
                {
                    notes.Add(blocked ? $"no hold within its ARMs' reach of {NameOf(emitter)}'s radar lies outside every SAM ring its side knows (its force's cover)"
                                  : $"no ARM aboard reaches {NameOf(emitter)}'s radar from outside its SAMs ({sams:0} nm)");
                    continue;
                }
                foreach (var o in options.OrderBy(o => packageDecks.Contains(o.Deck.Tag) ? 0 : 1).ThenByDescending(o => o.Loadout.Arm.RangeNm)
                             .ThenByDescending(o => o.Loadout.StrikeReady).ThenBy(o => o.Deck.Tag, StringComparer.Ordinal).ThenBy(o => o.Type.Type, StringComparer.Ordinal))
                {
                    if (want <= 0)
                        break;
                    var key = (o.Deck.Tag, o.Type.Type);
                    if (!free.TryGetValue(key, out int left))
                        left = free[key] = o.Type.Count - (o.Type.Fighter ? AirCommander.Reserve(d, o.Deck) : 0);
                    int take = Math.Min(want, Math.Min(left, o.Loadout.StrikeReady));
                    if (take <= 0)
                        continue;
                    free[key] = left - take;
                    want -= take;
                    launches.Add(new SeadLaunch
                    {
                        DeckTag = o.Deck.Tag, Type = o.Type.Type, Loadout = o.Loadout.Name, Ammo = o.Loadout.Arm.Ammo, Rounds = o.Loadout.Arm.Rounds, Count = take,
                        RangeNm = o.Loadout.Arm.RangeNm, SpeedKn = o.Loadout.Arm.SpeedKn, SamReachNm = sams, HoldAt = o.Hold, EmitterKey = emitter.Key, EmitterName = NameOf(emitter),
                    });
                }
            }
            string why = launches.Count == 0 ? (notes.Count > 0 ? string.Join("; ", notes) : null)
                : $"SEAD ({d.Name}): " + string.Join("; ", launches.GroupBy(l => l.EmitterKey).Select(g =>
                      $"{g.Sum(l => l.Count)} {string.Join("/", g.Select(l => l.Type).Distinct())} for {g.First().EmitterName}'s radar (its SAMs {g.First().SamReachNm:0} nm, "
                      + $"their {g.First().Ammo} {g.First().RangeNm:0} nm), holding {GeoPoint.DistanceNm(g.First().HoldAt, Emitter(picture, g.Key)?.Position ?? g.First().HoldAt):0} nm off"))
                  + (notes.Count > 0 ? "; " + string.Join("; ", notes) : "");
            return (launches, why);
        }

        // (2.) Its strikes' SEAD shooters: held, fired, home.
        public static void Plan(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            foreach (StrikeMemory strike in air.Strikes.Values.Where(s => s.Sead.Count > 0).OrderBy(s => s.Number))
            {
                List<AircraftPicture> up = Up(picture, strike);
                // (Each as it comes up assigned to the first group of its type short of its count: one emitter a group.)
                foreach (AircraftPicture a in up.Where(a => !strike.Sead.Any(m => m.Keys.Contains(a.Key))).OrderBy(a => a.Key, StringComparer.Ordinal))
                {
                    SeadMemory group = strike.Sead.FirstOrDefault(m => m.Keys.Count < m.Count && string.Equals(m.Type, a.Type, StringComparison.OrdinalIgnoreCase))
                                       ?? strike.Sead.FirstOrDefault(m => m.Keys.Count < m.Count);
                    group?.Keys.Add(a.Key);
                }
                // (One no group has room for, which shouldn't be: home, not left orbiting its hold.)
                List<AircraftPicture> spare = up.Where(a => !strike.Sead.Any(m => m.Keys.Contains(a.Key)) && !strike.SeadSent.Contains(a.Key)).ToList();
                if (spare.Count > 0)
                {
                    var order = new SeadOrder { Strike = strike.Number, Step = SeadStep.Home, EmitterName = "no", Reason = "more SEAD aircraft up than its groups hold" };
                    order.Keys.AddRange(spare.Select(a => a.Key));
                    strike.SeadSent.UnionWith(order.Keys);
                    orders.Add(order);
                }
                StrikePicture seen = picture.Strikes.FirstOrDefault(s => s.Number == strike.Number);
                bool over = strike.Ended || strike.Aborted || seen == null && strike.Seen || seen?.Phase >= StrikePhase.Retreating;
                foreach (SeadMemory m in strike.Sead)
                {
                    List<AircraftPicture> members = up.Where(a => m.Keys.Contains(a.Key) && !strike.SeadSent.Contains(a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal).ToList();
                    if (members.Count == 0)
                        continue;
                    ContactPicture emitter = Emitter(picture, m.EmitterKey);
                    string home = over ? (strike.Aborted ? "its strike called back" : "its strike's run over")
                        : m.Fired && now - m.FiredAt >= HomeAfterFiringMinutes - 1e-9 ? "its ARMs fired"
                        : emitter == null ? $"{m.EmitterName} gone from its side's plot"
                        : m.Retries >= MaxRetries ? $"its shot not given {m.Retries} times" : null;
                    if (home != null)
                    {
                        var order = new SeadOrder { Strike = strike.Number, Step = SeadStep.Home, EmitterKey = m.EmitterKey, EmitterName = m.EmitterName, Reason = home };
                        order.Keys.AddRange(members.Select(a => a.Key));
                        strike.SeadSent.UnionWith(order.Keys);
                        orders.Add(order);
                        continue;
                    }
                    if (m.Fired)
                        continue;
                    // Held on the line from the radar to them, outside its SAMs, inside their missiles' reach.
                    var middle = new GeoPoint(members.Average(a => a.Position.Lat), members.Average(a => a.Position.Lon));
                    // ((Package L5) Its ARMs' reach: the book's, or shorter by the game's own kinematics as read off
                    // those at the hold (their height and speed: ArmKinematicNm), told once.)
                    double range = m.RangeNm;
                    List<double> kinematic = members.Where(a => a.ArmKinematicNm > 0 && m.HoldAt is GeoPoint at && GeoPoint.DistanceNm(a.Position, at) <= ReaimNm + 1e-9)
                        .Select(a => a.ArmKinematicNm).ToList();
                    if (kinematic.Count > 0 && kinematic.Min() < range - 1e-9)
                    {
                        range = kinematic.Min();
                        if (air.SeadReachTold.Add($"{strike.Number}|{m.EmitterKey}"))
                            orders.Add(new AirNote
                            {
                                Text = $"strike {strike.Number}'s SEAD: its {m.Ammo} reaches {range:0} nm from its hold by the game's kinematics at its height ({m.RangeNm:0} by the book): "
                                       + "held within that",
                            });
                    }
                    double holdNm = Math.Min(range * InRangeShare, Math.Max(m.SamReachNm + HoldMarginNm, range * HoldShare));
                    // ((Package L5; the fifth test: "the A6 performing SEAD were charging the ship and not firing at range") Its hold outside
                    // every SAM ring its side knows (ClearHold: the Udaloy's hold 18 nm off it lay inside the Kirov's 50 nm), kept while it
                    // still is and its radar is within its ARMs' reach of it; none: home, never on into the rings.)
                    double reachNm = range * InRangeShare;
                    List<(GeoPoint At, double Nm)> rings = Rings(picture, d);
                    bool keeps = m.HoldAt is GeoPoint held && Clear(rings, held)
                                 && GeoPoint.DistanceNm(held, emitter.Position) <= reachNm + 1e-9 && GeoPoint.DistanceNm(held, emitter.Position) >= m.SamReachNm + HoldMarginNm - ReaimNm;
                    GeoPoint? found = keeps ? m.HoldAt : ClearHold(rings, emitter, middle, holdNm, reachNm);
                    if (!(found is GeoPoint hold))
                    {
                        var order = new SeadOrder
                        {
                            Strike = strike.Number, Step = SeadStep.Home, EmitterKey = m.EmitterKey, EmitterName = m.EmitterName,
                            Reason = $"no hold within its {m.Ammo}'s reach of {m.EmitterName}'s radar outside every SAM ring its side knows",
                        };
                        order.Keys.AddRange(members.Select(a => a.Key));
                        strike.SeadSent.UnionWith(order.Keys);
                        orders.Add(order);
                        continue;
                    }
                    // ((L5) And whenever the hold it had no longer serves: out of its reach, inside a ring.)
                    if (m.HoldAt == null || !keeps && GeoPoint.DistanceNm(m.HoldAt.Value, hold) > 0.1 || GeoPoint.DistanceNm(m.HoldAt.Value, hold) >= ReaimNm - 1e-9)
                    {
                        holdNm = GeoPoint.DistanceNm(hold, emitter.Position);
                        m.HoldAt = hold;
                        var order = new SeadOrder
                        {
                            Strike = strike.Number, Step = SeadStep.Hold, To = hold, EmitterKey = m.EmitterKey, EmitterName = m.EmitterName, AltitudeFt = d.SeadAltitudeFt,
                            Reason = $"{holdNm:0} nm off it: outside its SAMs ({m.SamReachNm:0} nm) and every other SAM ring its side knows, inside its {m.Ammo}'s {range:0} nm, "
                                     + $"at {d.SeadAltitudeFt:0} ft (its ARMs' reach and their seekers' horizon)",
                        };
                        order.Keys.AddRange(members.Select(a => a.Key));
                        orders.Add(order);
                    }
                    if (!(Arrival(picture, strike, seen) is double arrival))
                        continue;
                    var arm = new WeaponPicture { Ammo = m.Ammo, Kind = WeaponKind.AntiShip, RangeNm = range, SpeedKn = m.SpeedKn };
                    List<AircraftPicture> inReach = members.Where(a => GeoPoint.DistanceNm(a.Position, emitter.Position) <= range * InRangeShare + 1e-9).ToList();
                    double flight = (inReach.Count > 0 ? inReach : members).Max(a => SalvoPlanner.Flight(arm, GeoPoint.DistanceNm(a.Position, emitter.Position))) / 60;
                    double fireAt = arrival - d.SeadLeadSeconds / 60 - flight;
                    // (Late (its missiles can no longer arrive ahead of the strike's), a shot, the first or one
                    // planned again after one not given, is still given while the strike is on its run (Transit or Attacking: Arrival is null
                    // before, and its retreat sends the shooters home above): a radar heard then still guides SAMs at strikers inside its ring
                    // (bombers over a field, a strike's second missiles), and an ARM in the air shuts it down or kills it. MaxRetries bounds
                    // the retries.)
                    if (fireAt > now + FireWindowMinutes + 1e-9)
                        continue;
                    // (Only on a radar its side hears now: a silent one gets no shot, which an ARM couldn't home on.)
                    if (!emitter.Emitting || emitter.AgeMinutes > 1e-9)
                    {
                        if (!m.SilentTold)
                        {
                            m.SilentTold = true;
                            orders.Add(new AirNote { Text = $"strike {strike.Number}'s SEAD holds fire: {m.EmitterName}'s radar not heard now (its ARMs home only on a radar that radiates)" });
                        }
                        continue;
                    }
                    if (inReach.Count == 0)
                        continue;
                    m.Fired = true;
                    m.FiredAt = Math.Max(now, fireAt);
                    var fire = new SeadOrder
                    {
                        Strike = strike.Number, Step = SeadStep.Fire, EmitterKey = m.EmitterKey, EmitterName = m.EmitterName, Ammo = m.Ammo, Rounds = m.Rounds,
                        AtMinutes = m.FiredAt, StrikeArrivalMinutes = arrival, LeadSeconds = d.SeadLeadSeconds, AltitudeFt = d.SeadAltitudeFt,
                        // ((Package L5) Its hold, and the rings: the Game layer calls a shooter off that flies within GuardMarginNm of a known
                        // SAM ring, its ARM not away (the game's EngageSurfaceContact ingress flies at the radar until its seeker hears it).)
                        To = m.HoldAt ?? hold,
                        Reason = $"{d.Name}: {d.SeadLeadSeconds:0} s ahead of the strike, {flight * 60:0} s of flight; its radar heard live",
                    };
                    fire.Rings.AddRange(rings);
                    fire.Keys.AddRange(inReach.Select(a => a.Key));
                    orders.Add(fire);
                }
            }
        }

        // ((Package L5) A shooter that flies within GuardMarginNm of a known SAM ring while its shot is given, its ARM
        // not away, is called off (BattleSession.GuardSeadShots: GuardCallsOff); a hold is looked for HoldTurnStepDeg by HoldTurnStepDeg up
        // to HoldTurnMaxDeg either side of the line from the radar to its shooters, its way in sampled every WayStepNm.)
        public const double GuardMarginNm = 3, HoldTurnStepDeg = 15, HoldTurnMaxDeg = 90, WayStepNm = 2;

        // ((Package L5) The ring a shooter at `at` has come within GuardMarginNm of (its reach), null: none.)
        public static double? GuardCallsOff(IEnumerable<(GeoPoint At, double Nm)> rings, GeoPoint at) =>
            rings.Where(r => GeoPoint.DistanceNm(at, r.At) < r.Nm + GuardMarginNm - 1e-9).Select(r => (double?)r.Nm).OrderByDescending(n => n).FirstOrDefault();

        // ((Package L5) The SAM rings its side knows: every surface force's (SamReach) and land unit's (AawReachNm).)
        public static List<(GeoPoint At, double Nm)> Rings(BattlePicture picture, Doctrine d) =>
            BattleOdds.Targets(picture, d).Select(c => (At: c.Position, Nm: AirCommander.SamReach(picture, c)))
                .Concat(picture.LandTracks.Where(l => l.AawReachNm > 0).Select(l => (At: l.Position, Nm: l.AawReachNm)))
                .Where(r => r.Nm > 0).ToList();

        // ((Package L5) `at` lies HoldMarginNm or more outside every ring.)
        public static bool Clear(List<(GeoPoint At, double Nm)> rings, GeoPoint at) => rings.All(r => GeoPoint.DistanceNm(at, r.At) >= r.Nm + HoldMarginNm - 1e-9);

        // ((Package L5; the fifth test: the SEAD A-6s' hold 18 nm off the Udaloy, "outside its SAMs (8 nm)", inside the Kirov's 50 nm ring
        // a few miles from it) The hold for `emitter`'s shooters coming from `from`: on the line from the radar toward them at `holdNm`, else
        // out to `reachNm` (their ARMs' reach), else turned off that line up to HoldTurnMaxDeg either way; the first point outside every
        // SAM ring its side knows by HoldMarginNm (Clear) whose straight way in from `from` crosses no ring (those `from` is already
        // inside aside: it is on its way out of them); null: none, no SEAD there.
        // (`rings`: Rings, built once by its caller.)
        public static GeoPoint? ClearHold(List<(GeoPoint At, double Nm)> rings, ContactPicture emitter, GeoPoint from, double holdNm, double reachNm)
        {
            List<(GeoPoint At, double Nm)> crossed = rings.Where(r => GeoPoint.DistanceNm(from, r.At) >= r.Nm - 1e-9).ToList();
            bool WayIn(GeoPoint to)
            {
                double nm = GeoPoint.DistanceNm(from, to), bearing = nm < 0.1 ? 0 : GeoPoint.BearingDeg(from, to);
                for (double s = WayStepNm; s < nm; s += WayStepNm)
                {
                    GeoPoint p = GeoPoint.Offset(from, bearing, s);
                    if (crossed.Any(r => GeoPoint.DistanceNm(p, r.At) < r.Nm - 1e-9))
                        return false;
                }
                return true;
            }
            double line = GeoPoint.DistanceNm(emitter.Position, from) < 0.1 ? 0 : GeoPoint.BearingDeg(emitter.Position, from);
            var ranges = new List<double> { holdNm };
            if (reachNm > holdNm + 1e-9)
                ranges.Add(reachNm);
            for (double turn = 0; turn <= HoldTurnMaxDeg + 1e-9; turn += HoldTurnStepDeg)
                foreach (double side in turn < 1e-9 ? new[] { 1.0 } : new[] { 1.0, -1.0 })
                    foreach (double nm in ranges)
                    {
                        GeoPoint p = GeoPoint.Offset(emitter.Position, line + side * turn, nm);
                        if (Clear(rings, p) && WayIn(p))
                            return p;
                    }
            return null;
        }

        // The strike's weapons' arrival at its target (battle minutes), once it is on its way: its leader to its run's range at its speed,
        // then its missiles' flight (a bomb strike: the run's start), re-reckoned each look and kept (StrikeMemory.ArrivalMinutes); its
        // run begun (its missiles in flight): the arrival last reckoned, else now. Null before (readying, launching, forming up).
        public static double? Arrival(BattlePicture picture, StrikeMemory strike, StrikePicture seen)
        {
            if (seen == null)
                return null;
            if (seen.Phase == StrikePhase.Attacking)
                return strike.ArrivalMinutes ?? picture.Minutes;
            if (seen.Phase != StrikePhase.Transit || !(seen.Leader is GeoPoint lead))
                return null;
            ContactPicture target = AirCommander.TargetOf(picture, strike.TargetKey);
            if (target == null)
                return null;
            double nm = GeoPoint.DistanceNm(lead, target.Position);
            double launch = Math.Max(0, seen.LaunchNm);
            // ((Package L6) Along its route: AirCommander.ToLaunch.)
            strike.ArrivalMinutes = picture.Minutes + (AirCommander.EtaSeconds(seen, target.Position)
                                                       + (seen.Weapon != null && launch > 0 ? SalvoPlanner.Flight(seen.Weapon, Math.Min(nm, launch)) : 0)) / 60;
            return strike.ArrivalMinutes;
        }

        private static List<AircraftPicture> Up(BattlePicture picture, StrikeMemory strike) =>
            picture.Aircraft.Where(a => a.Mission == AirMission.Sead && a.Strike == strike.Number).ToList();

        public static ContactPicture Emitter(BattlePicture picture, string key) =>
            picture.Contacts.FirstOrDefault(c => c.Key == key) ?? picture.LandTracks.FirstOrDefault(c => c.Key == key);

        private static string NameOf(ContactPicture c) =>
            c.Identified ? $"the {c.Name}" : c.Kind == TrackKind.Land ? "a land radar (unidentified)" : "a surface contact (unidentified)";
    }
}
