using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, battle viewer: the HoI-style battle viewer) The exchange fought
    // band by band, so that the player watching it (the viewer, UI half) decides between bands. One engine: Resolve is the same run (Fight)
    // taken to its end at once, so the viewer's battle with no order changed is the one-shot battle, the same outcome and the same log
    // (BattleViewerTests on every benchmark, several seeds).
    // - ExchangeSteps: the run. Next() fights on to the next frame: the first is where everyone starts (Round -1), then one after each band
    //   fought (its salvos and events are those of the log since the last frame), the last Done with the outcome. Finish() runs to the end
    //   with the orders as they stand: the viewer's Skip, and Resolve.
    // - ViewerOrders: the player's. Break off (a row, or the whole side) leaves from the next band by the step 7 rules (Decide, with the AI's own
    //   decisions of the same moment: the parting band, both sides at once, a whole side's parting band at the range just fought); radars on
    //   or off for a row of the player's ships, taken as the next band begins, before its detection step (off holds until he switches it on;
    //   on, the step 5 rules from then on); fight to the end, read
    //   at each decision (the player's side breaks off by none of the exchange's rules; its own orders still go).
    // - BandFrame: what the viewer draws after a band: every unit's place on the plot (Geometry.PlotXy: the flat map in nm round the units'
    //   centroid, a ship where it is, an aircraft at its distance from the enemy it faces), its state, damage, EMCON and whether the other
    //   side holds a contact on it (the fog of the plot), and how far the log had got.
    // - Rows (RowOf): the viewer's groups. A side's ships, submarines and units ashore by their EMCON group (Unit.Group: a task force, else a
    //   battle group), its aircraft by flight (a campaign flight's group; a carrier's wing aloft as one, by its carrier).
    // - ViewedBattle: a watched battle applied to the campaign once (its outcome's hours, as a played battle's), whether it ends, is skipped
    //   or its window closed.
    internal static partial class WeaponExchange
    {
        // The battle the viewer watches: Resolve's run, frames built, the player's `orders` taken between bands (their FightToEnd as the
        // battle begins too, as the auto-resolve window's checkbox). `firstBand`, `bands`, `launch` as Resolve's (the tests fight the
        // benchmarks without places from their band; the campaign's Auto-resolve button leaves them as they are).
        public static ExchangeSteps Start(BattlePlan plan, IUnitCatalog catalog, int seed, ViewerOrders orders, int firstBand = 0, int bands = AutoResolve.Rounds,
                                          bool launch = true)
        {
            orders = orders ?? new ViewerOrders();
            return new ExchangeSteps(Fight(plan, catalog, seed, null, null, null, null, firstBand, bands, null, null, launch, false, orders.FightToEnd, orders, true), orders);
        }

        // (Resolve's run a band at a time, no frame built (the odds window's work: AutoResolve.EstimateWork.StepBand): Next fights
        // the next band, Finish the rest; the same outcome as Resolve's with the same seed.)
        internal static ExchangeSteps Resolving(BattlePlan plan, IUnitCatalog catalog, int seed, bool fightToEnd) =>
            new ExchangeSteps(Fight(plan, catalog, seed, null, null, null, null, 0, AutoResolve.Rounds, null, null, true, false, fightToEnd, null, false), null);

        // A unit's row (see the class comment): its side, then g<group> for ships and submarines, l<group> ashore, f<group> for a campaign
        // flight, w<carrier tag> for a carrier's wing aloft.
        internal static string RowOf(Unit unit)
        {
            switch (unit.Kind)
            {
                case Kind.Aircraft:
                    return unit.Virtual || unit.Battle == null ? $"{unit.SideId}/w{unit.Carrier?.Tag}" : $"{unit.SideId}/f{unit.Battle.GroupId}";
                case Kind.Land:
                    return $"{unit.SideId}/l{unit.Battle?.GroupId ?? 0}";
                default:
                    return $"{unit.SideId}/g{unit.Group}";
            }
        }

        // The player's radar switches given since the last band (ViewerOrders.Radars), on the player's ships of each row still in the fight:
        // on, the group radiates (RadarsOn, as Sight's own switch) and the step 5 rules govern it again; off, it falls silent (RadarsOff) and
        // (the player's order holds) stays silent until he switches it on, even while the enemy's radar holds it: it can
        // still be seen, but radiates nothing (no ESM fix on it) and sees only by ESM and the eye (Unit.HeldSilent; Sight.On skips it). A
        // switch to what a ship already is logs nothing (off still holds a silent one from then on).
        private static void SwitchRadars(List<Unit> all, string player, ViewerOrders orders, Recorder log)
        {
            foreach (var (row, on) in orders.TakeRadars())
                foreach (Unit u in all.Where(u => u.Kind == Kind.Ship && u.SideId == player && !u.Down && !u.Broke && !u.Left && RowOf(u) == row))
                {
                    // (Off holds until he switches it on: Unit.HeldSilent, which Sight.On never switches.)
                    u.HeldSilent = !on;
                    if (u.Silent != on)
                        continue;
                    u.Silent = !on;
                    log.Log.Event(log.Band, on ? LogEventKind.RadarsOn : LogEventKind.RadarsOff, u.LogId);
                }
        }

        // ((0.26, auto-resolve 10d G: the bands read 40, 25, 12, 3 nm and "3 nm again" while the header
        // said "Nearest enemy: Yukan-class group, 143 nm off") The honest range label. The ladder stays (the band is fought and keyed at its
        // range, as before), but the band's range is set by the groups that close; with a carrier holding on each side and the closers out of
        // sight, it is no distance the player sees. After each band (as the viewer's frame is made), the real distance from our ships,
        // submarines and units ashore in the fight (broken off too; not lost before the band, gone home or still coming) to the nearest of
        // the enemy's that our side holds (never an aircraft, at either end; never an enemy unseen): where it differs from the band's range by
        // more than SnapNm, it is kept (ExchangeLog.Real: the distance, that enemy and ((10d D) how many of its group were in the fight with it, held (never its unseen mates),
        // for the report's "<unit> group")) for the viewer's banner and columns and the report's timeline to show instead. With none held:
        // kept as none (-1) where the forces really are elsewhere than the band's range (the nearest of any two, held or not), else nothing (a
        // first band before any contact reads as today). Without real places (the flat layout, a band its range by definition), or a side
        // with no ship, submarine or unit ashore in it (an air raid), nothing.
        private static void HeldRange(List<Unit> all, string player, Geometry geo, Sight sight, Recorder log, int round, double range)
        {
            if (!geo.Real)
                return;
            // (One lost in this band was in it: the Kilos the submarines sank at 12 nm make it a 12 nm band, not the carrier's 112 held after;
            // held if the player's side held it as it went, ExchangeLog.DetectedBy.)
            var lostNow = new HashSet<int>(log.Log.Events.Where(e => e.Band == log.Band && e.Kind == LogEventKind.Lost).Select(e => e.Unit));
            bool InFight(Unit u) => u.Kind != Kind.Aircraft && !u.Virtual && (!u.Down || lostNow.Contains(u.LogId)) && !u.Left && u.JoinsAt <= Math.Max(0, round);
            bool Held(Unit u) => sight.Sees(true, u) || u.Down && log.Log.DetectedBy(u.LogId, log.Band);
            var ours = new List<(double X, double Y)>();
            var theirs = new List<(Unit Unit, double X, double Y)>();
            foreach (Unit u in all.Where(InFight))
                if (geo.At(u) is (double x, double y))
                {
                    if (u.SideId == player)
                        ours.Add((x, y));
                    else
                        theirs.Add((u, x, y));
                }
            if (ours.Count == 0 || theirs.Count == 0)
                return;
            double Nearest((Unit Unit, double X, double Y) e) => ours.Min(o => Math.Sqrt((o.X - e.X) * (o.X - e.X) + (o.Y - e.Y) * (o.Y - e.Y)));
            var held = theirs.Where(e => Held(e.Unit)).Select(e => (e.Unit, Nm: Nearest(e))).OrderBy(e => e.Nm).ThenBy(e => e.Unit.LogId).ToList();
            if (held.Count > 0)
            {
                Unit near = held[0].Unit;
                if (Math.Abs(held[0].Nm - range) > SnapNm)
                    log.Log.Real[log.Band] = (held[0].Nm, near.LogId, theirs.Count(e => e.Unit.SideId == near.SideId && e.Unit.Group == near.Group && Held(e.Unit)));
            }
            else if (Math.Abs(theirs.Min(Nearest) - range) > SnapNm)
                log.Log.Real[log.Band] = (-1, -1, 0);
        }

        // The viewer's picture of the battle at a frame (`round`: the band just fought, -1 before the first; `range`: its range).
        private static BandFrame Frame(List<Unit> all, string player, Geometry geo, Sight sight, Recorder log, int round, double range, IUnitCatalog catalog,
                                       ViewerOrders orders, Arrival arrival)
        {
            // ((0.26, battle viewer redesign: "Subs 80 nm off; the Backfire raid 300 nm off, due next half hour") A unit still on its
            // way: how far its start is from the nearest of the other side's ships, submarines and units ashore (their starts, Arrival.From),
            // for the viewer's banner, which names it only as the fog allows.)
            double ComingNm(Unit u)
            {
                if (!(arrival?.From(u) is GeoPoint from))
                    return double.NaN;
                List<double> d = all.Where(o => o.SideId != u.SideId && o.Kind != Kind.Aircraft && !o.Down).Select(o => arrival.From(o)).Where(g => g != null)
                    .Select(g => GeoPoint.DistanceNm(from, g.Value)).ToList();
                return d.Count == 0 ? double.NaN : d.Min();
            }
            var frame = new BandFrame
            {
                Round = round, Key = round < 0 ? 0 : log.Band, Nm = range, Log = log.Log, Salvos = log.Log.Salvos.Count, Events = log.Log.Events.Count,
                FightToEnd = orders?.FightToEnd ?? false,
            };
            Dictionary<Unit, (double X, double Y)> places = geo.Plot(all, player, range, u => round >= 0 && sight.Sees(true, u));
            WeaponSpec Spec(string key) => key == null ? null : LandWeapon(key) ?? catalog.Weapon(key);
            foreach (Unit u in all)
            {
                bool ours = u.SideId == player;
                var (x, y) = places.TryGetValue(u, out var p) ? p : (0, 0);
                frame.Units.Add(new FrameUnit
                {
                    LogId = u.LogId, Row = RowOf(u), Ours = ours, X = x, Y = y,
                    Kind = u.Kind == Kind.Aircraft ? BattleUnitKind.Aircraft : u.Kind == Kind.Submarine ? BattleUnitKind.Submarine : u.Kind == Kind.Land ? BattleUnitKind.Land : BattleUnitKind.Ship,
                    State = u.Down ? FrameState.Lost : u.Broke ? FrameState.Withdrawn : u.Left ? FrameState.Home : u.Leaving ? FrameState.Leaving
                        : u.JoinsAt > Math.Max(0, round) ? FrameState.Coming : FrameState.Fighting,
                    Damage = u.Kind == Kind.Aircraft ? 0 : DamageShare(u),
                    Silent = u.Kind == Kind.Submarine || u.Kind == Kind.Ship && u.Silent && !u.Aew,
                    Contact = round >= 0 && sight.Sees(!ours, u),
                    Helicopter = u.Helicopter,
                    // (The card's weapons left; the plot's rings: its air search radar's reach while it radiates, its longest SAM with a round.)
                    Left = u.Magazine.Where(m => m.Value > 0 && Spec(m.Key)?.Category != AmmoCategory.Sonobuoy).OrderBy(m => m.Key, StringComparer.Ordinal)
                        .Select(m => (m.Key, m.Value)).ToList(),
                    RadarNm = u.Kind == Kind.Submarine || u.Kind == Kind.Ship && u.Silent && !u.Aew ? 0 : u.Sensor.AirNm,
                    SamNm = u.Magazine.Where(m => m.Value > 0 && Spec(m.Key) is WeaponSpec w && w.Aaw && w.Missile && u.Kind != Kind.Aircraft)
                        .Select(m => Spec(m.Key).RangeNm).DefaultIfEmpty(0).Max(),
                    JoinsAt = u.JoinsAt,
                    ComingNm = u.JoinsAt > Math.Max(0, round) ? ComingNm(u) : double.NaN,
                    // ((0.26, auto-resolve 10c) An ASW aircraft's datum and how far it still is from it; a carrier's aircraft
                    // rearming, the band it is back.)
                    Datum = u.Datum != null ? u.Datum.LogId : -1,
                    DatumNm = u.Datum != null ? u.DatumNm : double.NaN,
                    Dropped = u.Datum != null && u.OverBand == round && round >= 0,
                    ReturnsAt = u.ReturnsAt,
                    OnDeck = u.OnDeck,
                });
            }
            // ((0.26, auto-resolve 10c: the carrier at bay) The rows that can hold at range now, and whether they hold.)
            foreach (var hold in HoldRows(all, player, orders))
                frame.Holds[hold.Key] = hold.Value;
            return frame;
        }
    }

    // (0.26, battle viewer) The player's orders between bands (see WeaponExchange.Stepping.cs). Rows are WeaponExchange.RowOf's.
    internal sealed class ViewerOrders
    {
        // ((0.26, auto-resolve step 7, rule 5) The player's side breaks off by none of the exchange's rules; read at each decision.)
        public bool FightToEnd;
        // The whole side ordered off.
        public bool BreakOffAll { get; private set; }
        private readonly HashSet<string> _off = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<(string Row, bool On)> _radars = new List<(string, bool)>();
        // ((Rework Q3.5) Moves with every order and every order taken: what the viewer's window compares instead of reading them all again.)
        public int Version { get; private set; }

        public void BreakOff(string row)
        {
            if (row != null)
            {
                _off.Add(row);
                Version++;
            }
        }

        public void BreakOffSide()
        {
            BreakOffAll = true;
            Version++;
        }

        public bool Ordered(string row) => BreakOffAll || row != null && _off.Contains(row);

        // A row's ships' radars on (radiating) or off (silent) from the next band; the last switch of a row before it counts.
        public void Radars(string row, bool on)
        {
            _radars.RemoveAll(r => r.Row == row);
            _radars.Add((row, on));
            Version++;
        }

        // ((0.26, auto-resolve 10c: the carrier at bay is the player's choice) A carrier group's row holds at its launch
        // distance (true, the default) or closes band by band with the others (false), from the next band's positions on; the last order of a
        // row counts. Only a row that can hold (BandFrame.Holds) is moved by it.
        private readonly Dictionary<string, bool> _hold = new Dictionary<string, bool>(StringComparer.Ordinal);

        public void HoldAtRange(string row, bool hold)
        {
            if (row != null)
            {
                _hold[row] = hold;
                Version++;
            }
        }

        // Whether the row holds at range when it can (no order given: it does).
        public bool HoldsAtRange(string row) => row == null || !_hold.TryGetValue(row, out bool hold) || hold;

        // Whether a radar switch for the row waits for the next band (what the viewer shows until then).
        public bool? PendingRadars(string row) => _radars.Where(r => r.Row == row).Select(r => (bool?)r.On).FirstOrDefault();

        internal bool AnyBreakOff => BreakOffAll || _off.Count > 0;

        internal bool Leaves(string row) => Ordered(row);

        internal List<(string Row, bool On)> TakeRadars()
        {
            var taken = _radars.ToList();
            _radars.Clear();
            Version++;
            return taken;
        }
    }

    internal enum FrameState
    {
        // In the fight.
        Fighting,
        // Not in it yet (an aircraft on its way, by its flying time).
        Coming,
        // Breaking off: its parting band (it only defends).
        Leaving,
        // Out of the fight: broke off (a merchant scattered), or an aircraft gone home.
        Withdrawn,
        Home,
        Lost,
    }

    // One unit in a frame. X, Y: nm on the battle's flat map (east, north).
    internal sealed class FrameUnit
    {
        public int LogId;
        public string Row;
        public bool Ours;
        public BattleUnitKind Kind;
        public double X, Y;
        public FrameState State;
        // Its share of capacity taken in all (a ship, a submarine, a unit ashore; at most MaxCarried afloat).
        public double Damage;
        // Its radars off (a submarine always).
        public bool Silent;
        // The other side holds a contact on it this band (an enemy unit the player sees; one of ours the enemy sees).
        public bool Contact;
        // What it has left (weapon key, rounds; sonobuoys aside); its air search radar's reach while it radiates and its longest SAM's (0: none).
        public List<(string Weapon, int Rounds)> Left = new List<(string, int)>();
        public double RadarNm, SamNm;
        // A helicopter (the plot's symbol).
        public bool Helicopter;
        // ((0.26, battle viewer redesign) The band it joins in, counted from the first fought (Arrival), and, still on its way, how far its
        // start is from the other side's nearest ship, submarine or unit ashore (NaN unknown, or in the fight): the banner's "due next half
        // hour, 300 nm off".)
        public int JoinsAt;
        public double ComingNm = double.NaN;
        // ((0.26, auto-resolve 10c: find, fly over, drop) An ASW aircraft's datum: the log id of the submarine it
        // prosecutes (-1: none) and how far it still is from it (0: over it, where the plot draws it; NaN: none); Dropped: it attacked it from
        // on top in this band (the submarine may have sunk under it: the plot keeps it over where it was). (Its datum is always a submarine its
        // side held; the plot's fog still decides what of it is shown.)
        public int Datum = -1;
        public double DatumNm = double.NaN;
        public bool Dropped;
        // ((0.26, auto-resolve 10c: a carrier flight can rearm and attack again) A carrier's aircraft gone home to rearm (State
        // Home): the band it is due back in the fight (counted as JoinsAt, from the first fought; -1: none, or home for good).
        public int ReturnsAt = -1;
        // ((0.26, auto-resolve 10d C) One rearmed on her deck, waiting for her next wave or her CAP (Unit.OnDeck).)
        public bool OnDeck;
    }

    internal sealed class BandFrame
    {
        // The band just fought (0 the first; -1: before the first) and its log key (ExchangeLog.KeyOf) and range.
        public int Round = -1, Key;
        public double Nm;
        // How far the log had got: its salvos and events up to this frame (those since the last frame are this band's, and the decisions
        // after the last band).
        public int Salvos, Events;
        public ExchangeLog Log;
        public bool FightToEnd;
        public readonly List<FrameUnit> Units = new List<FrameUnit>();
        // ((0.26, auto-resolve 10c: the carrier at bay is the player's choice) Each row of ships (WeaponExchange.RowOf)
        // that can hold at range now (a carrier with aircraft in the fight, not a landing's group): whether it holds (the player's by his
        // order, ViewerOrders.HoldAtRange, default hold; the AI's always). A row not in it can't hold (it closes band by band).
        public readonly Dictionary<string, bool> Holds = new Dictionary<string, bool>(StringComparer.Ordinal);
        public bool Done;
        public AutoResolve.Outcome Outcome;
    }

    // (0.26, battle viewer) A run of the exchange, frame by frame (WeaponExchange.Start; Resolve takes it to its end at once).
    internal sealed class ExchangeSteps
    {
        private readonly IEnumerator<BandFrame> _run;
        public readonly ViewerOrders Orders;
        // The last frame (null between bands of a run with no frames, Resolve's).
        public BandFrame Frame { get; private set; }
        public AutoResolve.Outcome Outcome { get; private set; }
        public bool Done => Outcome != null;

        internal ExchangeSteps(IEnumerable<BandFrame> run, ViewerOrders orders)
        {
            _run = run.GetEnumerator();
            Orders = orders;
        }

        // On to the next frame (the last again once done).
        public BandFrame Next()
        {
            if (Done)
                return Frame;
            if (!_run.MoveNext())
                throw new InvalidOperationException("The exchange ended without an outcome.");
            Frame = _run.Current;
            if (Frame != null && Frame.Done)
                Outcome = Frame.Outcome;
            return Frame;
        }

        // To the end, the orders as they stand (Skip).
        public AutoResolve.Outcome Finish()
        {
            while (!Done)
                Next();
            return Outcome;
        }
    }

    // (0.26, battle viewer: when it ends, the battle's time is applied to the campaign as for a played battle) A watched
    // battle and what applies it to the campaign (Battles.Apply, its hours among it): applied once, at its end, whether it played to the end,
    // was skipped, or its window was closed.
    internal sealed class ViewedBattle
    {
        private readonly Action<AutoResolve.Outcome> _apply;
        public readonly ExchangeSteps Steps;
        public bool Applied { get; private set; }

        public ViewedBattle(ExchangeSteps steps, Action<AutoResolve.Outcome> apply)
        {
            Steps = steps;
            _apply = apply;
        }

        // Fought to its end (what is left of it at once: Skip) and applied, once; the outcome.
        public AutoResolve.Outcome End()
        {
            AutoResolve.Outcome outcome = Steps.Finish();
            if (!Applied)
            {
                Applied = true;
                _apply?.Invoke(outcome);
            }
            return outcome;
        }
    }
}
