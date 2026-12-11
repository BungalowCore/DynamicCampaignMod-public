using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve step 6) Positions, fire rates
    // from launchers, the commander's fire spread and damage by chance.
    // - Bands (Schedule): the standard bands are 100 / 40 / 25 / 12 / 3 nm (BandNm; the 25 nm band added so that SS-N-14 and SM-1MR fire).
    //   A battle with real positions starts at the contact's real separation (Geometry.Separation, at most OpeningNm) and goes
    //   through the standard bands below it: a start at 60 nm fights 60/40/25/12/3, at 15 nm 15/12/3 (a start within SnapNm of a standard
    //   band is that band). Beyond 100 nm an opening stand-off band is fought first at the separation (200 nm at most), only when a side
    //   sees an enemy that far and has a weapon that reaches it (Resolve: Opens); else the battle starts at 100. A battle fought on from a
    //   band (BattleExit: `firstBand`, `continued`), or a plan without real positions (every unit at one point, as tests make them), goes
    //   through the standard bands from `firstBand`. Each band's ExchangeLog key is its range (ExchangeLog.KeyOf), so saved reports of
    //   the 4-band engine (keys 0-3) still read (ExchangeLog.NmOf).
    // - Positions (Geometry): every ship, submarine and unit ashore starts where the plan has it (its formation station: Battles places
    //   them, or `positions` in a battle left), on a flat map round their centroid. Each band the contact's groups (Engagement.Contacts;
    //   none listed: all) close on each other so that their nearest pair is the band's range apart, each side by its speed's share; the
    //   other groups (joiners, up to 200 nm off) close at their own speed, RoundHours a band, never inside the band's range; units ashore
    //   never move, and ships close on them only as a landing force on its beach (BattleUnit.Objective). Every shooter uses its own
    //   distance to its target (Nm) for its weapons' reach, its sensors and its SAMs. Aircraft (AirNm): a striker at its release point
    //   (RaiderNm), a spotter (an AEW, MPA or recon aircraft) at its surface sensor's range but no farther than the band's, an ASW aircraft
    //   or helicopter at the submarine it hunts (else beside its own ships), any other at the band's range; their arrival by flying time is
    //   as before (Arrival). Without real positions every distance is the band's range, as before step 6.
    // - Fire rates (LauncherRounds): a ship's or a unit ashore's launchers from the game's files (Data/LauncherFact): rails ready plus a
    //   reload of them every ReloadS while it has a magazine, at most FireRate a minute: in AttackWindowS (the band's half hour) for its
    //   salvos, torpedoes and anti-submarine weapons, in DefenceWindowS (2 minutes) for its SAMs, whose shots a band are also no more than its
    //   fire-control channels x SamShotsPerChannel. A Kirov's 20 SS-N-19 cells all go in one band; a Ticonderoga's Mk 26 2 every 7 s. What a
    //   side actually fires is the commander's (Aim). A weapon on no launcher read (a test's hand-made catalogue) keeps the flat rates of
    //   before (Salvo, TorpedoSalvo, AswShots a band); aircraft fire from their pylons, all they carry, by doctrine: AamPair at a target.
    // - The commander (Aim): fire goes at the most valuable target in reach until it is expected crippled (what it has taken and what is on
    //   its way, at each round's expected share through, CrippledShare of its capacity), then the next; ThreatShare of the side's fire is kept
    //   for the enemy's biggest threat (its ship with the highest own rating, AAW or ASuW, a carrier's wing counted: ThreatOf); every target
    //   in reach expected crippled, it holds its fire.
    // - Damage (Struck): below NeverSinksBelow of its capacity a ship never sinks; from there each further hit sinks it with SinkChance
    //   (linear, 0 at 50 % of capacity to 1 at SureSinkAt, 150 %); past 150 % it sinks. A heavyweight torpedo (WeightKg 1,000 or more)
    //   counts HeavyVsWarship x against a warship, HeavyVsMerchant x against a merchant (HitFactor). Submarines take damage as ships, their
    //   capacity SubmarineShare of a ship's of their displacement (a Mk 46 often only damages; a damaged submarine breaking off is step 7);
    //   an aircraft hit is lost; a unit ashore is destroyed at its capacity, as before. A survivor's damage is its share of capacity, at
    //   most MaxCarried (Outcome.Damage, the campaign's Hull.Damage).
    internal static partial class WeaponExchange
    {
        public const double OpeningNm = 200, SnapNm = 2, ApartNm = 0.5;
        public const double AttackWindowS = 1800, DefenceWindowS = 120;
        public const double NeverSinksBelow = 0.5, SureSinkAt = 1.5, MaxCarried = 0.99, SubmarineShare = 0.5;
        public const double HeavyweightKg = 1000, HeavyVsWarship = 1.5, HeavyVsMerchant = 2;
        public const double CrippledShare = 1.0, ThreatShare = 0.25;
        public const int AamPair = 2;

        // The index of a standard band (BandNm) by its range: Band(12) is 3. A range that is no standard band throws.
        public static int Band(double nm)
        {
            int index = Array.FindIndex(BandNm, b => Math.Abs(b - nm) < 1e-9);
            if (index < 0)
                throw new ArgumentException($"{nm} nm is no band of WeaponExchange.BandNm");
            return index;
        }

        // (0.26, auto-resolve step 6) The bands a HoldsFireToMass navy holds its fire to mass a salvo: its MassHoldMinutes in half-hour bands,
        // rounded up (the VMF's 20 min and the PLAN's 10: one band); none for a navy that fires when ready.
        public static int MassBands(Doctrine doctrine) =>
            doctrine.HoldsFireToMass ? (int)Math.Ceiling(doctrine.MassHoldMinutes / (AutoResolve.RoundHours * 60) - 1e-9) : 0;

        // (0.26, auto-resolve step 6) The rockets' worth on the boat of an unguided ASW pattern of `rockets` (its spread
        // puts about the square root of them where it counts): its hit chance and its Power, HuntSub.
        public static double PatternRockets(int rockets) => Math.Sqrt(Math.Max(1, rockets));

        // The chance a hit sinks a ship (or a submarine) that has taken `share` of its capacity in all, the hit included.
        public static double SinkChance(double share) =>
            share >= SureSinkAt ? 1 : share <= NeverSinksBelow ? 0 : (share - NeverSinksBelow) / (SureSinkAt - NeverSinksBelow);

        // The ranges of the bands fought (see the class comment). `separationNm`: the contact's real separation (null: no real positions);
        // `fixedStart`: from the standard band `firstBand` whatever the separation. `bands`: how many at most, the opening band aside.
        // `opening`: whether the first is the opening stand-off band (fought only if Opens says so).
        public static List<double> Schedule(double? separationNm, int firstBand, int bands, bool fixedStart, out bool opening)
        {
            opening = false;
            firstBand = Math.Max(0, Math.Min(BandNm.Length - 1, firstBand));
            List<double> list;
            if (fixedStart || separationNm == null)
                list = BandNm.Skip(firstBand).ToList();
            else
            {
                double start = Math.Min(OpeningNm, separationNm.Value);
                if (start > BandNm[0] + SnapNm)
                {
                    opening = true;
                    list = new List<double> { start };
                    list.AddRange(BandNm);
                }
                else
                {
                    double first = BandNm.Where(b => Math.Abs(b - start) <= SnapNm).Select(b => (double?)b).FirstOrDefault() ?? start;
                    list = new List<double> { first };
                    list.AddRange(BandNm.Where(b => b < first - 1e-9 && Math.Abs(b - first) > SnapNm));
                }
            }
            int take = Math.Max(1, bands);
            return list.Take(opening ? take + 1 : take).ToList();
        }

        // A launcher's rounds in `seconds` (see the class comment): its rails ready, again every reload while it has a magazine, at most its
        // fire rate (a launch an RBU's whole pattern, Salvo rockets); one at least.
        public static int LauncherRounds(LauncherFact launcher, double seconds)
        {
            int rails = Math.Max(1, launcher.Containers) * Math.Max(1, launcher.Rails);
            double rounds = rails;
            if (launcher.Reloads)
                rounds = launcher.ReloadS > 0 ? rails * (1 + Math.Floor(seconds / launcher.ReloadS)) : double.PositiveInfinity;
            double launches = Math.Max(1, Math.Floor(Math.Max(0, launcher.FireRate) * seconds / 60));
            return (int)Math.Max(1, Math.Min(rounds, launches * Math.Max(1, launcher.Salvo)));
        }

        // What a hit with this weapon counts against this target: a heavyweight torpedo's against a ship (a merchant's back broken).
        private static double HitFactor(WeaponSpec weapon, Unit target) =>
            weapon.Category == AmmoCategory.Torpedo && weapon.WeightKg >= HeavyweightKg && target.Kind == Kind.Ship
                ? target.Merchant ? HeavyVsMerchant : HeavyVsWarship
                : 1;

        // A hit's Power taken by its target (Power already counted with HitFactor), and whether it is lost: an aircraft at once, a unit ashore
        // at its capacity, a ship or a submarine by SinkChance (one roll, only between NeverSinksBelow and SureSinkAt).
        private static bool Struck(Unit target, double power, Random rng)
        {
            target.Damage += power;
            if (target.Kind == Kind.Aircraft)
                return true;
            if (target.Kind == Kind.Land)
                return target.Damage >= target.Capacity;
            double share = target.Capacity > 0 ? target.Damage / target.Capacity : 1;
            if (share >= SureSinkAt)
                return true;
            return share > NeverSinksBelow && rng.NextDouble() < SinkChance(share);
        }

        // A unit's launchers' rounds left this band, set at its start (NewBand): the band's AttackWindowS, as its damage lets it fire
        // (Unit.Shots). Those not on a launcher read, by the flat rate of their kind (Salvo, TorpedoSalvo, AswShots).
        private static void NewBand(Unit unit)
        {
            unit.FlatLeft.Clear();
            unit.BandStart.Clear();
            foreach (var w in unit.Magazine)
                unit.BandStart[w.Key] = w.Value;
            if (unit.Launchers == null)
                return;
            for (int i = 0; i < unit.Launchers.Count; i++)
                unit.LauncherLeft[i] = unit.Shots(LauncherRounds(unit.Launchers[i], AttackWindowS));
        }

        // How many of `ammo` a unit may still fire this band: an aircraft all it carries; else its launchers' that fire it, or the flat
        // rate `flat` of its kind (`kind`: "ssm", "torpedo", "asw") when no launcher read fires it.
        private static int Allow(Unit unit, string ammo, string kind, int flat)
        {
            if (unit.Kind == Kind.Aircraft)
                return int.MaxValue;
            if (LaunchersOf(unit, ammo) is int[] launchers)
            {
                int left = 0;
                foreach (int i in launchers)
                    left += unit.LauncherLeft[i];
                return left;
            }
            return unit.FlatLeft.TryGetValue(kind, out int n) ? n : unit.Shots(flat);
        }

        private static void Take(Unit unit, string ammo, string kind, int flat, int rounds)
        {
            if (unit.Kind == Kind.Aircraft || rounds <= 0)
                return;
            if (LaunchersOf(unit, ammo) is int[] launchers)
            {
                foreach (int i in launchers)
                {
                    int used = Math.Min(rounds, unit.LauncherLeft[i]);
                    unit.LauncherLeft[i] -= used;
                    rounds -= used;
                }
                return;
            }
            unit.FlatLeft[kind] = Allow(unit, ammo, kind, flat) - rounds;
        }

        // ((0.26, auto-resolve step 8) A submarine's tubes ready with `ammo` as its surprise spread goes: the rails of its launchers that fire
        // it, loaded, no reload counted (a Victor III's 533 mm and 650 mm tubes); none read, TorpedoSalvo.)
        private static int TubesReady(Unit unit, string ammo)
        {
            if (LaunchersOf(unit, ammo) is int[] launchers)
                return Math.Max(1, launchers.Sum(i => Math.Max(1, unit.Launchers[i].Containers) * Math.Max(1, unit.Launchers[i].Rails)));
            return TorpedoSalvo;
        }

        // The launchers of a unit's that fire `ammo` (their indices), worked out once; null: none read fires it.
        private static int[] LaunchersOf(Unit unit, string ammo)
        {
            if (unit.Launchers == null)
                return null;
            if (!unit.LauncherIndex.TryGetValue(ammo, out int[] indices))
            {
                indices = Enumerable.Range(0, unit.Launchers.Count).Where(i => unit.Launchers[i].Ammo.Contains(ammo)).ToArray();
                unit.LauncherIndex[ammo] = indices = indices.Length > 0 ? indices : null;
            }
            return indices;
        }

        // A unit's SAM shots a band (Resolve's samBudget): its fire-control channels x SamShotsPerChannel, at most what its SAM launchers fire
        // in DefenceWindowS (none read: the channels alone), as its damage lets it.
        private static int DefenceShots(Unit unit, Func<string, WeaponSpec> spec)
        {
            int channels = unit.SamChannels * SamShotsPerChannel;
            List<LauncherFact> sams = unit.Launchers?.Where(l => l.Ammo.Any(a => unit.Magazine.TryGetValue(a, out int n) && n > 0 && spec(a) is WeaponSpec w && w.Aaw && w.Missile)).ToList();
            if (sams == null || sams.Count == 0)
                return unit.Shots(channels);
            return unit.Shots(Math.Min(channels, sams.Sum(l => LauncherRounds(l, DefenceWindowS))));
        }

        // The enemy's biggest threat to a side (`ours`: the player's), what ThreatShare of its fire is kept for: the enemy's warship with the
        // highest own rating, AAW or ASuW (a carrier with her wing, AutoResolve.RatingOf), the more valuable of equals; none rated, null.
        private static Unit ThreatOf(List<Unit> all, string player, bool ours, IUnitCatalog catalog)
        {
            Unit best = null;
            int top = 0;
            foreach (Unit unit in all.Where(u => u.Kind == Kind.Ship && !u.Virtual && !u.Merchant && (u.SideId == player) != ours))
            {
                AutoResolve.Rating rating = AutoResolve.RatingOf(catalog, unit.Battle);
                int r = Math.Max(rating.Aaw, rating.Asuw);
                // (Of equals the more valuable, then by tag: never by the order the plan lists them, invariant I6.)
                if (r > top || r == top && r > 0 && best != null
                    && (unit.Value > best.Value || unit.Value == best.Value && string.CompareOrdinal(unit.Battle.Tag, best.Battle.Tag) < 0))
                {
                    top = r;
                    best = unit;
                }
            }
            return best;
        }

        // The commander's choice of the target for the next round (see the class comment), of `targets` in reach: null when all are expected
        // crippled. `pending`: what is on its way at each (Expect); `threat` the enemy's biggest threat, `fired` and `atThreat` the side's
        // rounds this band in all and at it.
        internal static Unit Aim(List<Unit> targets, Dictionary<Unit, double> pending, Unit threat, int fired, int atThreat, Random rng)
        {
            double Hurt(Unit t) => t.Damage + (pending.TryGetValue(t, out double p) ? p : 0);
            // (The most valuable open target, of equals the one hurt most, of those one by lot.)
            Unit first = null;
            double value = 0, hurt = 0;
            int draw = -1;
            bool threatOpen = false;
            foreach (Unit t in targets)
            {
                double h = Hurt(t);
                if (h >= CrippledShare * t.Capacity)
                    continue;
                threatOpen |= t == threat;
                if (first == null || t.Value > value || t.Value == value && h > hurt)
                {
                    first = t;
                    value = t.Value;
                    hurt = h;
                    draw = -1;
                }
                else if (t.Value == value && h == hurt)
                {
                    if (draw < 0)
                        draw = rng.Next();
                    int lot = rng.Next();
                    if (lot > draw)
                    {
                        first = t;
                        draw = lot;
                    }
                }
            }
            if (first == null)
                return null;
            if (threat != null && first != threat && threatOpen && atThreat < ThreatShare * (fired + 1))
                return threat;
            return first;
        }

        // Where the battle's ships, submarines and units ashore are, band by band (see the class comment), in nm on a flat map round their
        // centroid; and how far apart any two units are (Nm).
        private sealed class Geometry
        {
            private sealed class Piece
            {
                public BattleUnit Battle;
                public Unit Unit;
                public bool Ours, Land, Objective;
                public double X0, Y0, X, Y;
                public Mob Mob;
            }

            // A group that moves: a task force, a group, or a side's ships of none.
            private sealed class Mob
            {
                public bool Ours, Contact;
                public double Knots, Dx, Dy, Offset;
                public readonly List<Piece> Pieces = new List<Piece>();
            }

            public readonly bool Real;
            public readonly double? Separation;
            // The band's range.
            public double Range;
            private readonly Dictionary<BattleUnit, Piece> _pieces = new Dictionary<BattleUnit, Piece>();
            private readonly List<Mob> _mobs = new List<Mob>();
            private readonly double _lat0, _lon0, _cos;
            private readonly IReadOnlyDictionary<string, GeoPoint> _positions;

            public Geometry(BattlePlan plan, IUnitCatalog catalog, IReadOnlyDictionary<string, GeoPoint> positions, Func<BattleUnit, bool> remote)
            {
                _positions = positions;
                string player = plan.Engagement.PlayerSideId;
                List<BattleUnit> units = plan.Units.Where(u => u.Kind != BattleUnitKind.Field && u.Kind != BattleUnitKind.Aircraft && !remote(u)).ToList();
                if (units.Count == 0)
                    return;
                List<GeoPoint> starts = units.Select(Start).ToList();
                _lat0 = starts.Average(p => p.Lat);
                _lon0 = starts.Average(p => p.Lon);
                _cos = Math.Cos(_lat0 * Math.PI / 180);
                for (int i = 0; i < units.Count; i++)
                {
                    var (x, y) = Xy(starts[i]);
                    _pieces[units[i]] = new Piece { Battle = units[i], Ours = units[i].SideId == player, Land = units[i].Kind == BattleUnitKind.Land,
                                                    Objective = units[i].Kind == BattleUnitKind.Land && units[i].Objective, X0 = x, Y0 = y, X = x, Y = y };
                }
                List<Piece> all = _pieces.Values.ToList();
                // ((0.26, auto-resolve step 8: an air-only raid on ships gets the opening band at the raid's real distance,
                // up to 200 nm, when a spotter sees the target and a striker is within its radius, even with no enemy surface ships) Ships of one
                // side only, the other's aircraft beyond the first band: the separation is the nearest of those aircraft to a ship, so that the
                // schedule opens with that band (at most OpeningNm), fought if Opening finds a spotter and a striker in its radius; nearer, none
                // set, as before.)
                List<bool> surfaceSides = units.Select(u => u.SideId == player).Distinct().ToList();
                if (surfaceSides.Count == 1)
                {
                    List<BattleUnit> raiders = plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && (u.SideId == player) != surfaceSides[0]).ToList();
                    List<BattleUnit> ships = units.Where(u => u.Kind == BattleUnitKind.Ship).ToList();
                    if (raiders.Count > 0 && ships.Count > 0)
                    {
                        double nearest = raiders.Min(r => ships.Min(s => GeoPoint.DistanceNm(Start(r), Start(s))));
                        if (nearest > BandNm[0] + SnapNm)
                            Separation = nearest;
                    }
                }
                // (Real: any two of them apart, the same side's too: a dispersed convoy's ships 10 nm apart against a raid, BattlePlan.Dispersed.)
                Real = all.Any(a => all.Any(b => Dist(a, b) > ApartNm));
                if (!Real)
                    return;
                var contacts = new HashSet<int>(plan.Engagement.Contacts.Select(c => c.Id).Where(id => !plan.Engagement.Linked.Contains(id)));
                foreach (var group in all.Where(p => !p.Land).GroupBy(p => (p.Ours, p.Battle.TaskForce?.Id ?? p.Battle.GroupId)))
                {
                    var mob = new Mob { Ours = group.Key.Ours, Contact = contacts.Count == 0 || contacts.Contains(group.Key.Item2),
                                        Knots = Math.Max(1, group.Min(p => catalog.ShipSpeedKnots(p.Battle.UnitIni))) };
                    mob.Pieces.AddRange(group);
                    foreach (Piece p in group)
                        p.Mob = mob;
                    _mobs.Add(mob);
                }
                // (A side whose groups are none of the contact's: all of them are.)
                foreach (bool ours in new[] { true, false })
                    if (_mobs.Any(m => m.Ours == ours) && !_mobs.Any(m => m.Ours == ours && m.Contact))
                        _mobs.Where(m => m.Ours == ours).ToList().ForEach(m => m.Contact = true);
                foreach (Mob mob in _mobs)
                {
                    List<Piece> targets = Targets(mob.Ours, mob.Contact);
                    if (targets.Count == 0)
                        continue;
                    double cx = mob.Pieces.Average(p => p.X0), cy = mob.Pieces.Average(p => p.Y0);
                    double tx = targets.Average(p => p.X0) - cx, ty = targets.Average(p => p.Y0) - cy, d = Math.Sqrt(tx * tx + ty * ty);
                    if (d > 1e-6)
                    {
                        mob.Dx = tx / d;
                        mob.Dy = ty / d;
                    }
                }
                var (a, b) = Closing();
                if (a.Count > 0 && b.Count > 0)
                    Separation = Nearest(a, b);
                else
                {
                    // (Ships against units ashore that aren't a beach: the bands are time, the distances stay.)
                    List<Piece> ships = all.Where(p => !p.Land).ToList(), land = all.Where(p => p.Land).ToList();
                    List<Piece> facing = ships.Where(s => land.Any(l => l.Ours != s.Ours)).ToList();
                    if (facing.Count > 0)
                        Separation = facing.Min(s => land.Where(l => l.Ours != s.Ours).Min(l => Dist(s, l)));
                }
            }

            private GeoPoint Start(BattleUnit unit) => _positions != null && unit.Tag != null && _positions.TryGetValue(unit.Tag, out GeoPoint p) ? p : unit.Position;

            private (double X, double Y) Xy(GeoPoint p) => ((p.Lon - _lon0) * 60 * _cos, (p.Lat - _lat0) * 60);

            private static double Dist(Piece a, Piece b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

            // ((10c) A piece's distance from the segment (ax, ay)-(bx, by).)
            private static double ToSegment(Piece p, double ax, double ay, double bx, double by)
            {
                double vx = bx - ax, vy = by - ay, len = vx * vx + vy * vy;
                double t = len < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((p.X - ax) * vx + (p.Y - ay) * vy) / len));
                return Dist(p, ax + t * vx, ay + t * vy);
            }

            private static double Dist(Piece a, double x, double y) => Math.Sqrt((a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y));

            private static double Nearest(List<Piece> a, List<Piece> b) => a.Min(p => b.Min(q => Dist(p, q)));

            // What a side's groups close on: the enemy's contact groups (joiners: any of its groups), else its beach (units ashore that are
            // a landing's objective).
            private List<Piece> Targets(bool ours, bool contact)
            {
                List<Piece> ships = _mobs.Where(m => m.Ours != ours && (m.Contact || !contact)).SelectMany(m => m.Pieces).Where(Alive).ToList();
                return ships.Count > 0 ? ships : _pieces.Values.Where(p => p.Ours != ours && p.Objective && Alive(p)).ToList();
            }

            // ((0.26, auto-resolve step 7) Not leaving nor broken off either: those no longer close on anyone, Close moves them itself.)
            private static bool Alive(Piece p) => p.Unit == null || !p.Unit.Down && !p.Unit.Leaving && !p.Unit.Broke;

            // (0.26, step 7) One that no group's closing moves: leaving (held where it was for its parting band) or broken off (sailing away).
            private static bool Apart(Piece p) => p.Unit != null && (p.Unit.Leaving || p.Unit.Broke);

            // The contact's two ends that close on each other: both sides' contact groups, or a landing force and its beach.
            private (List<Piece> A, List<Piece> B) Closing()
            {
                List<Piece> ours = _mobs.Where(m => m.Ours && m.Contact).SelectMany(m => m.Pieces).Where(Alive).ToList();
                List<Piece> theirs = _mobs.Where(m => !m.Ours && m.Contact).SelectMany(m => m.Pieces).Where(Alive).ToList();
                if (ours.Count > 0 && theirs.Count > 0)
                    return (ours, theirs);
                if (ours.Count > 0)
                    return (ours, Targets(true, true));
                return (Targets(false, true), theirs);
            }

            // The exchange's units on their pieces (for who is still afloat).
            public void Bind(IEnumerable<Unit> units)
            {
                foreach (Unit unit in units.Where(u => !u.Virtual && u.Battle != null && _pieces.ContainsKey(u.Battle)))
                    _pieces[unit.Battle].Unit = unit;
            }

            private void Advance(Mob mob, double nm)
            {
                if (nm <= 0 || mob.Dx == 0 && mob.Dy == 0)
                    return;
                mob.Offset += nm;
                foreach (Piece p in mob.Pieces.Where(p => !Apart(p)))
                {
                    p.X = p.X0 + mob.Offset * mob.Dx;
                    p.Y = p.Y0 + mob.Offset * mob.Dy;
                }
            }

            // (The band's range only, no group moved: weapons in flight as a battle is left (InFlight).)
            public void Hold(double range) => Range = range;

            // (Where the groups are, to put them back after a look ahead (Opens: the opening band tried, joiners not to
            // advance twice nor at all if it isn't fought).)
            public double[] Save() => _mobs.Select(m => m.Offset).ToArray();

            public void Restore(double[] offsets)
            {
                for (int i = 0; i < _mobs.Count && i < offsets.Length; i++)
                {
                    Mob mob = _mobs[i];
                    mob.Offset = offsets[i];
                    foreach (Piece p in mob.Pieces.Where(p => !Apart(p)))
                    {
                        p.X = p.X0 + mob.Offset * mob.Dx;
                        p.Y = p.Y0 + mob.Offset * mob.Dy;
                    }
                }
            }

            // The band's positions: the contact's ends `range` apart (each side by its speed's share; a beach doesn't move), the joiners a
            // RoundHours' sail nearer, never inside `range`.
            // ((0.26, auto-resolve 10c: a carrier can stay far at bay and not get closer) Whether a unit's
            // group holds at its launch distance this band (WeaponExchange.HoldsAtRange: a carrier group whose aircraft fight, the player's by his
            // order); null: none holds.)
            public Func<Unit, bool> Holds;

            // ((10c) The mobs holding this band: one with a unit afloat that holds.)
            private HashSet<Mob> Holding() =>
                new HashSet<Mob>(Holds == null ? Enumerable.Empty<Mob>() : _mobs.Where(m => m.Pieces.Any(p => p.Unit != null && Alive(p) && Holds(p.Unit))));

            // ((10c) The nearest pair of `a` and `b` of which one moves at least (`moves`): a pair of holders (or of a holder and a beach) never
            // closes, so it never sets the band's gap.)
            private static double NearestMoving(List<Piece> a, List<Piece> b, Func<Piece, bool> moves)
            {
                double best = double.PositiveInfinity;
                foreach (Piece p in a)
                    foreach (Piece q in b)
                        if (moves(p) || moves(q))
                            best = Math.Min(best, Dist(p, q));
                return best;
            }

            // ((A) The last Close: a side holding at range kept the closers short of its band's range (they closed at their speed
            // only, and are still farther off). Never in a pursuit band (no Close then) nor where nobody holds.)
            public bool HeldShort;

            public void Close(double range)
            {
                Range = range;
                HeldShort = false;
                if (!Real)
                    return;
                var (a, b) = Closing();
                // ((0.26, auto-resolve 10c) A holding group never moves: the others close, the band's range then between the closing
                // groups (or between them and the holders); with none closing, nobody moves. With none holding, as before.)
                HashSet<Mob> holding = Holding();
                if (a.Count > 0 && b.Count > 0)
                {
                    List<Mob> movers = a.Concat(b).Where(p => p.Mob != null).Select(p => p.Mob).Distinct().Where(m => !holding.Contains(m)).ToList();
                    bool Moves(Piece p) => p.Mob != null && movers.Contains(p.Mob);
                    double Speed(bool ours) => movers.Where(m => m.Ours == ours && (m.Dx != 0 || m.Dy != 0)).Select(m => m.Knots).DefaultIfEmpty(0).Min();
                    double va = Speed(a[0].Ours), vb = Speed(b[0].Ours);
                    // ((0.26, auto-resolve 10c: when the other side holds, the closing side moves at most its speed x
                    // half an hour a band: a carrier holding 150 nm off stays out of reach for hours, only aircraft fight) A side all of whose
                    // contact groups hold (none of them moving): the other's close at most their own speed (Mob.Knots, the slowest ship's) x
                    // RoundHours a band, and the band's range is then where they got to (Range: the band fought, keyed and shown there).
                    bool AllHold(List<Piece> side) => !side.Any(Moves) && side.Any(p => p.Mob != null && holding.Contains(p.Mob));
                    bool limited = AllHold(a) || AllHold(b);
                    var left = movers.ToDictionary(m => m, m => limited ? m.Knots * AutoResolve.RoundHours : double.PositiveInfinity);
                    for (int pass = 0; pass < 6 && va + vb > 0; pass++)
                    {
                        double gap = NearestMoving(a, b, Moves) - range;
                        if (double.IsPositiveInfinity(gap) || gap <= 0.05)
                            break;
                        foreach (Mob mob in movers)
                        {
                            double step = Math.Min(left[mob], gap * (mob.Ours == a[0].Ours ? va : vb) / (va + vb));
                            Advance(mob, step);
                            left[mob] -= step;
                        }
                    }
                    // (Within half a mile of the band's range: that range, as a close that got there.)
                    if (limited && Nearest(a, b) > range + 0.5)
                        Range = Nearest(a, b);
                    // ((A) Whether a side's hold kept the closers short of the band's range: what alone lets a
                    // battle fight on past its schedule.)
                    HeldShort = limited && Nearest(a, b) > range + 0.5;
                }
                else
                    HeldShort = false;
                foreach (Mob mob in _mobs.Where(m => !m.Contact && !holding.Contains(m)))
                {
                    List<Piece> targets = Targets(mob.Ours, false);
                    List<Piece> afloat = mob.Pieces.Where(Alive).ToList();
                    if (targets.Count == 0 || afloat.Count == 0)
                        continue;
                    Advance(mob, Math.Min(mob.Knots * AutoResolve.RoundHours, Nearest(afloat, targets) - range));
                }
                Flee();
            }

            // (0.26, auto-resolve step 7) Those broken off sail away from the enemy, RoundHours a band at their speed (Unit.Knots).
            private void Flee()
            {
                foreach (Piece p in _pieces.Values.Where(p => p.Unit != null && p.Unit.Broke && !p.Unit.Down && p.Unit.Knots > 0))
                {
                    List<Piece> enemy = _pieces.Values.Where(q => q.Ours != p.Ours && (q.Unit == null || !q.Unit.Down)).ToList();
                    if (enemy.Count == 0)
                        continue;
                    double dx = p.X - enemy.Average(q => q.X), dy = p.Y - enemy.Average(q => q.Y), n = Math.Sqrt(dx * dx + dy * dy);
                    if (n < 1e-6)
                    {
                        dx = p.Ours ? -1 : 1;
                        dy = 0;
                        n = 1;
                    }
                    Shift(p, p.Unit.Knots * AutoResolve.RoundHours * dx / n, p.Unit.Knots * AutoResolve.RoundHours * dy / n);
                }
            }

            private static void Shift(Piece p, double dx, double dy)
            {
                p.X0 += dx;
                p.Y0 += dy;
                p.X += dx;
                p.Y += dy;
            }

            // (0.26, auto-resolve step 7, rule 3c) A pursuit band (the battle's bands done, or the enemy gone): those broken off sail away
            // (Flee), each chasing submarine closes on its quarry at its speed, RoundHours a band, to a mile off at nearest; nothing else
            // moves. The band's range: the nearest chaser's distance to its quarry after it.
            public double Chase(List<(Unit Sub, Unit Target)> chase)
            {
                Flee();
                double nearest = double.PositiveInfinity;
                foreach (var (sub, target) in chase)
                {
                    if (Of(sub) is Piece s && Of(target) is Piece t)
                    {
                        double dx = t.X - s.X, dy = t.Y - s.Y, d = Math.Sqrt(dx * dx + dy * dy);
                        double step = Math.Min(sub.Knots * AutoResolve.RoundHours, Math.Max(0, d - 1));
                        if (d > 1e-6 && step > 0)
                            Shift(s, step * dx / d, step * dy / d);
                    }
                    nearest = Math.Min(nearest, Nm(sub, target));
                }
                // ((C: air pursuit) No submarine chasing (aircraft pursue): the band at the distance from those
                // broken off to the nearest enemy ship still there (a pursuer's carrier), opening as they sail away, not the last band's again.)
                if (chase.Count == 0)
                    foreach (Piece p in _pieces.Values.Where(p => p.Unit != null && p.Unit.Broke && !p.Unit.Down))
                        foreach (Piece q in _pieces.Values.Where(q => q.Ours != p.Ours && !q.Land && q.Unit != null && !q.Unit.Down && !q.Unit.Broke))
                            nearest = Math.Min(nearest, Dist(p, q));
                Range = double.IsPositiveInfinity(nearest) ? Range : Math.Max(0.5, nearest);
                return Range;
            }

            // How far apart two units are this band.
            public double Nm(Unit a, Unit b)
            {
                if (a.Kind == Kind.Aircraft || b.Kind == Kind.Aircraft)
                    return AirNm(a.Kind == Kind.Aircraft ? a : b, a.Kind == Kind.Aircraft ? b : a);
                if (!Real || !(Of(a) is Piece pa) || !(Of(b) is Piece pb))
                    return Range;
                return Dist(pa, pb);
            }

            private Piece Of(Unit unit) => unit.Battle != null && !unit.Virtual && _pieces.TryGetValue(unit.Battle, out Piece p) ? p : null;

            // ((0.26, auto-resolve 10d G) Where a ship, submarine or unit ashore really is this band (nm on the flat map); null without real
            // places or for an aircraft: the honest range label, HeldRange.)
            public (double X, double Y)? At(Unit unit) => Real && Of(unit) is Piece p ? (p.X, p.Y) : ((double, double)?)null;

            // An aircraft's distance from a unit (see the class comment); two aircraft are the band's range apart.
            private double AirNm(Unit air, Unit other)
            {
                // ((0.26, auto-resolve 10c: an AEW aircraft stays at range if it can, EW jammers likewise) A stand-off
                // aircraft holds StandOffMarginNm beyond the reach of an enemy unit's SAMs (Unit.SamReachNm), as far as its sensors still see
                // that far (an AEW's surface range; a jammer's no limit); never nearer than it would be otherwise.)
                if (air.StandsOff && other.Kind != Kind.Aircraft && other.SideId != air.SideId && other.SamReachNm > 0)
                {
                    double usual = StandOffFree(air, other);
                    double clear = other.SamReachNm + StandOffMarginNm;
                    double most = air.Aew ? Math.Max(usual, air.Sensor.SurfaceNm) : double.PositiveInfinity;
                    return Math.Max(usual, Math.Min(clear, most));
                }
                return StandOffFree(air, other);
            }

            private double StandOffFree(Unit air, Unit other)
            {
                // (Its datum, with or without real positions: over it (0), or that far short of it.)
                if (other == air.Datum && air.Datum != null && !air.Datum.Down)
                    return Math.Max(0, air.DatumNm);
                // ((0.26, auto-resolve 10c: a barrier patrol ahead along the threat axis) Without real places, an ASW
                // aircraft on its barrier PatrolNm out toward the enemy, the band's range away: that much nearer a submarine.)
                if (!Real && air.PatrolNm > 0 && air.Datum == null && other.Kind == Kind.Submarine)
                    return Math.Max(0, Range - air.CoveredNm);
                if (!Real || other.Kind == Kind.Aircraft || !(Of(other) is Piece them))
                    return Range;
                // ((0.26, auto-resolve 10c: find, fly over, drop) An ASW aircraft over its datum (Unit.Datum, DatumNm 0) is
                // where that submarine is: 0 from it, a ship's distance from it from anything else.)
                if (air.Datum != null && air.DatumNm <= 1e-9 && !air.Datum.Down && Of(air.Datum) is Piece datum)
                    return Dist(datum, them);
                // (On its way to its datum: that far short of it.)
                if (other == air.Datum && air.DatumNm > 1e-9)
                    return air.DatumNm;
                // (On its barrier (Patrol): a submarine from the part of its leg searched this band (to CoverX, CoverY:
                // buoys while they last, dips), anything else from its station; flying from it to a datum, from there.)
                if (air.HasStation)
                    return other.Kind == Kind.Submarine && air.Datum == null ? ToSegment(them, air.LegX, air.LegY, air.CoverX, air.CoverY)
                        : Dist(them, air.StationX, air.StationY);
                bool ours = air.SideId == _playerSide;
                // (Without a list a call: the detection step asks often.) The nearest afloat of its own side's ships and submarines to `p`.
                double OwnNearest(Piece p)
                {
                    double best = double.PositiveInfinity;
                    foreach (Piece q in _pieces.Values)
                        if (q.Ours == ours && !q.Land && Alive(q))
                            best = Math.Min(best, Dist(q, p));
                    return best;
                }
                // (At a submarine: searching and dropping round its own ships, at the boat's real distance from the nearest of them (not
                // capped at the band's range); with no ship or submarine of its side, at the band's range.)
                if (other.Kind == Kind.Submarine)
                {
                    double near = OwnNearest(them);
                    return double.IsPositiveInfinity(near) ? Range : near;
                }
                if (air.Hunter)
                {
                    // (The submarine it hunts: the enemy's nearest to its own ships.)
                    Piece hunted = null;
                    double closest = double.PositiveInfinity;
                    foreach (Piece s in _pieces.Values)
                        if (s.Ours != ours && s.Unit?.Kind == Kind.Submarine && Alive(s))
                        {
                            double d = OwnNearest(s);
                            if (hunted == null || d < closest)
                            {
                                hunted = s;
                                closest = d;
                            }
                        }
                    if (hunted != null)
                        return Dist(hunted, them);
                }
                if (air.Sensor.SurfaceNm >= SpotterNm)
                    return Math.Min(Range, air.Sensor.SurfaceNm);
                if (air.Helicopter || air.Hunter)
                {
                    double near = OwnNearest(them);
                    return double.IsPositiveInfinity(near) ? Range : near;
                }
                return Range;
            }

            private string _playerSide;

            public void PlayerIs(string player) => _playerSide = player;

            // ((0.26, auto-resolve 10c: ASW aircraft fly a barrier patrol ahead along the threat axis at their transit
            // speed, the patrol distance limited by transit speed x time and the aircraft's endurance/radius) An ASW aircraft with no datum flies
            // `step` nm further out along the threat axis this band, from its group's screen (its side's ship nearest the threat) toward the
            // enemy (the middle of the enemy ships and submarines its side holds, `held`; none held, of the enemy's groups: the contact's line
            // of approach), no farther than `radius` nor than the enemy's middle; its station is there (Unit.StationX, StationY). Without real
            // places only PatrolNm counts (up to the band's range: AirNm).
            // ((Buoy credit) `cover`: of the leg flown this band (nm), how much is searched (buoy patterns
            // while they last, a dipping helicopter's dips): CoveredNm, CoverX/CoverY.)
            public void Patrol(Unit air, double step, double radius, Func<Unit, bool> held, Func<double, double> cover)
            {
                double limit = Math.Max(0, radius);
                if (!Real)
                {
                    double was = air.PatrolNm;
                    air.PatrolNm = Math.Min(air.PatrolNm + step, Math.Min(limit, Range));
                    double flown = Math.Max(0, air.PatrolNm - was);
                    air.CoveredNm = Math.Min(was, air.PatrolNm) + Math.Min(flown, Math.Max(0, cover(flown)));
                    return;
                }
                bool ours = air.SideId == _playerSide;
                List<Piece> enemy = _pieces.Values.Where(p => p.Ours != ours && !p.Land && Alive(p) && p.Unit != null).ToList();
                List<Piece> threat = enemy.Where(p => held(p.Unit)).ToList();
                if (threat.Count == 0)
                    threat = enemy;
                List<Piece> own = _pieces.Values.Where(p => p.Ours == ours && !p.Land && Alive(p)).ToList();
                if (threat.Count == 0 || own.Count == 0)
                {
                    air.HasStation = false;
                    return;
                }
                double tx = threat.Average(p => p.X), ty = threat.Average(p => p.Y);
                Piece screen = own.OrderBy(p => Dist(p, tx, ty)).First();
                double dx = tx - screen.X, dy = ty - screen.Y, d = Math.Sqrt(dx * dx + dy * dy);
                if (d < 1e-6)
                {
                    air.HasStation = false;
                    return;
                }
                // (It lays its buoys or dips along the leg it flies this band, from where it was on the barrier to where it gets: LegX, LegY
                // to Station; on station already, the leg is the point.)
                double before = air.PatrolNm;
                air.PatrolNm = Math.Min(air.PatrolNm + step, Math.Min(limit, d));
                air.LegX = screen.X + Math.Min(before, air.PatrolNm) * dx / d;
                air.LegY = screen.Y + Math.Min(before, air.PatrolNm) * dy / d;
                air.StationX = screen.X + air.PatrolNm * dx / d;
                air.StationY = screen.Y + air.PatrolNm * dy / d;
                double leg = Math.Max(0, air.PatrolNm - before);
                air.CoveredNm = Math.Min(before, air.PatrolNm) + Math.Min(leg, Math.Max(0, cover(leg)));
                air.CoverX = screen.X + air.CoveredNm * dx / d;
                air.CoverY = screen.Y + air.CoveredNm * dy / d;
                air.HasStation = true;
            }

            // ((0.26, battle viewer) Where the viewer's plot draws each unit, in nm on this flat map (east, north): a ship, a submarine or a
            // unit ashore where it is (Real); an aircraft at its distance (Nm) from the enemy surface unit or submarine nearest it, on the line
            // from that unit to where the aircraft comes from (its carrier, its field, where it was read; else its own side's units), so a
            // striker sits at its release point and a spotter at its sensor's range. Without real positions (a plan whose units stand at one
            // point) the sides are drawn the band's `range` apart, the player's west, each side's units a mile apart north to south, so the
            // plot still shows the range closing.)
            // ((The fog) `held`: the enemy units the player's side holds; one of our aircraft is placed only against them
            // (with none, beside our own units), so its place never gives away an enemy he hasn't found.)
            public Dictionary<Unit, (double X, double Y)> Plot(List<Unit> units, string player, double range, Func<Unit, bool> held = null)
            {
                var at = new Dictionary<Unit, (double X, double Y)>();
                List<Unit> placed = units.Where(u => u.Kind != Kind.Aircraft).ToList();
                if (Real)
                {
                    foreach (Unit u in placed)
                        if (Of(u) is Piece p)
                            at[u] = (p.X, p.Y);
                }
                else
                    foreach (bool ours in new[] { true, false })
                    {
                        List<Unit> side = placed.Where(u => (u.SideId == player) == ours).ToList();
                        for (int i = 0; i < side.Count; i++)
                            at[side[i]] = ((ours ? -0.5 : 0.5) * range, (side.Count - 1) / 2.0 - i);
                    }
                (double X, double Y)? Centre(bool ours)
                {
                    List<(double X, double Y)> own = at.Where(e => (e.Key.SideId == player) == ours).Select(e => e.Value).ToList();
                    return own.Count == 0 ? ((double, double)?)null : (own.Average(p => p.X), own.Average(p => p.Y));
                }
                // ((0.26, battle viewer: the Tu-142 at the beginning of benchmark A1) An aircraft
                // faces the other side's ships, submarines and units ashore only, never an aircraft placed before it in this loop: with both
                // sides in the air only (2 F-14A and an E-2C against a Tu-142), the Bear faced the F-14s at the first picture's distance of 0
                // and was drawn on top of them, "Nearest enemy: Tu-142M, 0 nm off", then eased out to 100 nm. Now each side's aircraft with no
                // surface unit to face stand where the flat layout puts the sides, the band's `range` apart.)
                var surface = new HashSet<Unit>(at.Keys);
                foreach (Unit air in units.Where(u => u.Kind == Kind.Aircraft))
                {
                    bool ours = air.SideId == player;
                    Unit facing = surface.Where(u => (u.SideId == player) != ours && !u.Down && (!ours || held == null || held(u))).OrderBy(u => Nm(air, u)).ThenBy(u => u.LogId).FirstOrDefault();
                    (double X, double Y)? home = Centre(ours);
                    if (facing == null)
                    {
                        at[air] = home ?? (ours ? -0.5 * range : 0.5 * range, 0);
                        continue;
                    }
                    var t = at[facing];
                    double d = Nm(air, facing);
                    var (ox, oy) = Real && (air.Virtual && air.Carrier != null || air.At != null || air.Battle != null) ? Origin(air) : home ?? (ours ? t.X - 1 : t.X + 1, t.Y);
                    double dx = ox - t.X, dy = oy - t.Y, n = Math.Sqrt(dx * dx + dy * dy);
                    if (n < 1e-6 && home is (double hx, double hy))
                    {
                        dx = hx - t.X;
                        dy = hy - t.Y;
                        n = Math.Sqrt(dx * dx + dy * dy);
                    }
                    if (n < 1e-6)
                    {
                        dx = ours ? -1 : 1;
                        dy = 0;
                        n = 1;
                    }
                    at[air] = (t.X + d * dx / n, t.Y + d * dy / n);
                }
                return at;
            }

            // How far a defender is from a raider letting go `release` nm from its target, on the line from the target to where the raider
            // comes from (its start; else from its side's ships; else east). Without real positions, `release`.
            public double RaiderNm(Unit defender, Unit striker, Unit target, double release)
            {
                if (!Real || !(Of(target) is Piece t) || !(Of(defender) is Piece d))
                    return release;
                var (ox, oy) = Origin(striker);
                double dx = ox - t.X, dy = oy - t.Y, n = Math.Sqrt(dx * dx + dy * dy);
                if (n < 1e-6)
                {
                    List<Piece> side = _pieces.Values.Where(p => p.Ours == (striker.SideId == _playerSide)).ToList();
                    dx = side.Count > 0 ? side.Average(p => p.X) - t.X : 1;
                    dy = side.Count > 0 ? side.Average(p => p.Y) - t.Y : 0;
                    n = Math.Sqrt(dx * dx + dy * dy);
                    if (n < 1e-6)
                    {
                        dx = 1;
                        dy = 0;
                        n = 1;
                    }
                }
                return Dist(d, t.X + release * dx / n, t.Y + release * dy / n);
            }

            private (double X, double Y) Origin(Unit striker)
            {
                if (striker.Virtual && striker.Carrier != null && _pieces.TryGetValue(striker.Carrier, out Piece carrier))
                    return (carrier.X, carrier.Y);
                if (striker.At is GeoPoint at)
                    return Xy(at);
                return striker.Battle != null ? Xy(Start(striker.Battle)) : (0, 0);
            }
        }
    }
}
