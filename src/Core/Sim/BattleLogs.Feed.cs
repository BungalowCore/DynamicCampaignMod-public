using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, battle viewer redesign, auto-resolve 10c: so that the player
    // can easily see what is happening) The battle told in plain words, from the report's stored log (State/BattleLog), so that the viewer
    // and the action report say the same, under the same fog and with the same numbers (BattleLogs.Names):
    // - the event feed (Feed): a card an attack, who fired what at whom (its shooters merged as the report merges them, an aircraft row by
    //   its flight and type), what stopped it by defence (each SAM by name, guns, CIWS, decoyed by ECM or chaff), how many missed and hit,
    //   and what the hits did; the defenders' own salvos folded into the attack they answered (a missile defence's lines are the attack's
    //   "stopped" already; the SAMs and guns at raiders a line "on the way in" of the raid's card, or a card of their own when the raid
    //   fired nothing); its edge red for a loss of ours, amber for damage of ours, blue for our own action; short cards for contacts made,
    //   launchers not found, withdrawals, aircraft gone home, a convoy scattered, radars switched;
    // - the bands as columns (Columns): always the standard bands, 200 (the opening band), 100, 40, 25, 12 and 3 nm, a band fought from a
    //   closer real start in its band's column with the start shown ("100 nm, from 80"), each band not fought saying why;
    // - the action report's page (Reason, Losses, KeyMoments, Timeline): the result with a line on why, each side's losses as cards (the
    //   kind, SideResult.LostKinds), the biggest feed cards, the bands as a timeline.
    internal static partial class BattleLogs
    {
        internal enum FeedKind
        {
            Attack,
            Defence,
            Contact,
            Unfound,
            Withdrew,
            Home,
            Scattered,
            Missed,
            Radars,
            // ((0.26, auto-resolve 10c) A carrier's aircraft back from rearming on her deck (LogEventKind.Returned, 'A').)
            Back,
            // ((0.26, auto-resolve 10d D) A side's escort jamming starting or changing (BattleLogs.Ew.cs, JamCards).)
            Jamming,
        }

        // A card's edge: our loss (red), damage to ours (amber), our own action (blue), anything else.
        internal enum FeedEdge
        {
            Neutral,
            Ours,
            Damage,
            Loss,
        }

        internal sealed class FeedCard
        {
            public int Band;
            public FeedKind Kind;
            public FeedEdge Edge;
            // Our side's (fired by us, ours withdrew ...).
            public bool Ours;
            public string Title = "", Stopped = "", Result = "";
            // The defences at a raid on its way in (a line each).
            public readonly List<string> OnTheWay = new List<string>();
            // The units it is about (the report's log indices, the exchange's ids): the viewer's filter to the selection.
            public readonly HashSet<int> Units = new HashSet<int>();
            // How much it mattered (losses, then damage, then hits): the report's key moments.
            public int Weight;
            // (An attack's: its phase's letter, its weapon's name and its shooters (log ids), by which the viewer shows
            // it only once its salvos' tracks have arrived, and names a shooter never detected by its sector.)
            public char Phase;
            public string Weapon = "";
            public readonly HashSet<int> Shooters = new HashSet<int>();
            // (The viewer's: its salvos are in the air now (the window lights the card).)
            public bool Flying;
            // (An attack's rounds fired and those that missed in the end; the viewer's running tally while its salvos arrive
            // (stopped, missed, through, still in flight), null once its final numbers are shown.)
            public int Fired, Missed;
            public (int Stopped, int Missed, int Through, int Flying)? Tally;

            // The same card without what its hits did (the viewer, until the plot shows the band's states): its result and the defences'
            // kills on the way in left out, its edge no loss nor damage.
            public FeedCard Untold()
            {
                FeedCard card = Copy();
                card.Result = "";
                card.OnTheWay.Clear();
                card.Edge = Edge == FeedEdge.Loss || Edge == FeedEdge.Damage ? FeedEdge.Neutral : Edge;
                return card;
            }

            // A copy (the viewer words a shared card its own way).
            public FeedCard Copy()
            {
                var card = new FeedCard
                {
                    Band = Band, Kind = Kind, Edge = Edge, Ours = Ours, Title = Title, Stopped = Stopped, Result = Result, Weight = Weight, Phase = Phase, Weapon = Weapon,
                    Flying = Flying, Fired = Fired, Missed = Missed, Tally = Tally,
                };
                card.OnTheWay.AddRange(OnTheWay);
                card.Units.UnionWith(Units);
                card.Shooters.UnionWith(Shooters);
                return card;
            }

            // The card in one line: "Unidentified submarine 1 fires 24 SS-N-19 at Ticonderoga: 19 stopped (...); 5 hit: Ticonderoga sunk".
            public string Text => Title + (Details.Count > 0 ? ": " + string.Join("; ", Details) : "");

            public List<string> Details => new[] { Stopped }.Concat(OnTheWay).Concat(new[] { Result }).Where(s => !string.IsNullOrEmpty(s)).ToList();
        }

        // A phase's letter, as the stored log writes it (the feed's cards keep it).
        internal static char PhaseCode(LogPhase phase) => PhaseCodes[phase];

        // The cards of a report's log, band by band in the order fought (none without a log: a battle played to its end, an older save's).
        public static List<FeedCard> Feed(BattleReport report)
        {
            var cards = new List<FeedCard>();
            BattleLog log = report?.Log;
            if (log == null)
                return cards;
            Parsed p = Parse(log, report.PlayerSideId);
            List<ParsedRow> rows = log.Rows.Select(ParseRow).Where(r => r != null).ToList();
            Numbering(p, log, rows);
            string Weapon(int w) => w >= 0 && w < log.Weapons.Count ? log.Weapons[w] : "?";
            bool Ours(int u) => u >= 0 && u < p.Units.Count && p.Units[u].Side == p.Player;
            bool Valid(int u) => u >= 0 && u < p.Units.Count;
            // (A row's shooters as the card tells them: an unidentified aircraft by its flight, a known one by its type, so that a wing's five
            // F-14s, or the escorts' helicopters, firing are one card.)
            string Shooters(ParsedRow r) => r.Shooter < 0 ? "-" + r.Side
                : p.Units[r.Shooter].Kind != 'A' ? "U" + r.Shooter
                : FlightOf(p, r.Shooter) is string flight ? "F" + flight : $"T{p.Units[r.Shooter].Side}|{TypeOf(Name(p, r.Shooter))}";
            var merged = new List<(ParsedRow Row, HashSet<int> Shooters)>();
            foreach (ParsedRow row in rows.Where(r => Valid(r.Shooter) || r.Shooter < 0))
            {
                string key = Shooters(row);
                var same = merged.FirstOrDefault(m => m.Row.Band == row.Band && m.Row.Phase == row.Phase && m.Row.Weapon == row.Weapon && m.Row.Side == row.Side && Shooters(m.Row) == key);
                if (same.Row == null)
                {
                    var copy = new ParsedRow { Band = row.Band, Phase = row.Phase, Shooter = row.Shooter, Weapon = row.Weapon, Rounds = row.Rounds, Side = row.Side };
                    copy.Results.AddRange(row.Results);
                    copy.Aims.AddRange(row.Aims);
                    merged.Add((copy, new HashSet<int>(row.Shooter >= 0 ? new[] { row.Shooter } : new int[0])));
                    continue;
                }
                same.Row.Rounds += row.Rounds;
                same.Row.Results.AddRange(row.Results);
                same.Row.Aims.AddRange(row.Aims.Where(a => !same.Row.Aims.Contains(a)));
                if (row.Shooter >= 0)
                    same.Shooters.Add(row.Shooter);
            }
            // (Whether we held a unit in a band: its last detection or contact lost up to it, in order.)
            bool Held(int unit, int band)
            {
                bool held = false;
                foreach (var e in p.Events.Where(e => e.Unit == unit && e.Band <= band))
                    if (e.Kind == 'S')
                        held = true;
                    else if (e.Kind == 'C')
                        held = false;
                return held;
            }
            var detected = new HashSet<int>();
            // (The units already told lost: "sunk" once, on the first card that hit it.)
            var told = new HashSet<int>();
            // ((0.26, auto-resolve 10d D) The jamming, told as it starts or changes: JamCards.)
            List<ParsedJam> jams = JamsOf(log);
            var jamTold = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (int band in log.Bands)
            {
                cards.AddRange(JamCards(p, jams, band, jamTold));
                // Contacts made this band: the enemy's units first found, those identified.
                var found = p.Events.Where(e => e.Band == band && e.Kind == 'S' && Valid(e.Unit) && !Ours(e.Unit) && detected.Add(e.Unit)).ToList();
                if (found.Count > 0)
                {
                    var card = new FeedCard { Band = band, Kind = FeedKind.Contact, Title = $"Contact: {Listed(p, found.Select(e => e.Unit))}" };
                    List<int> named = found.Where(e => e.Percent >= 2 || p.Units[e.Unit].Sight >= 2).Select(e => e.Unit).ToList();
                    if (named.Count > 0 && named.Count < found.Count)
                        card.Result = $"identified: {Listed(p, named)}";
                    card.Units.UnionWith(found.Select(e => e.Unit));
                    cards.Add(card);
                }
                var attacks = new List<(ParsedRow Row, FeedCard Card, HashSet<int> Shooters)>();
                bool unfoundTold = false;
                foreach (var (row, shooters) in merged.Where(m => m.Row.Band == band && m.Row.Phase != 'X' && m.Row.Phase != 'D')
                             .OrderBy(m => Math.Max(0, PhaseOrder.IndexOf(m.Row.Phase))))
                {
                    FeedCard card = AttackCard(p, row, shooters, band, Weapon, told);
                    cards.Add(card);
                    attacks.Add((row, card, shooters));
                    // (("Our group hasn't found the launchers") An enemy's attack from shooters we don't hold: said once a band.)
                    if (!unfoundTold && row.Shooter >= 0 && !Ours(row.Shooter) && !shooters.Any(s => Held(s, band)))
                    {
                        unfoundTold = true;
                        // (Nothing of how many: no plural from the count.)
                        var unfound = new FeedCard
                        {
                            Band = band, Kind = FeedKind.Unfound,
                            Title = "We haven't found where these missiles came from",
                            Result = "only the bearing they came in on is known",
                        };
                        unfound.Units.UnionWith(row.Aims.Where(Valid));
                        cards.Add(unfound);
                    }
                }
                // The defences at raiders (SAMs, guns at aircraft coming in): folded into the raid's card, else a card of their own.
                var defences = merged.Where(m => m.Row.Band == band && m.Row.Phase == 'D').ToList();
                foreach (var side in defences.GroupBy(m => m.Row.Shooter >= 0 && Ours(m.Row.Shooter)))
                {
                    // (By the raid hit: the flight its hits went to; a defence that hit nothing goes with the side's one raid, if one.)
                    var byRaid = new Dictionary<string, List<(ParsedRow Row, HashSet<int> Shooters)>>();
                    foreach (var d in side)
                    {
                        string raid = d.Row.Results.Where(r => (r.Fate == 'H' || r.Fate == 'O') && Valid(r.Target)).Select(r => Shooters(new ParsedRow { Shooter = r.Target }))
                            .FirstOrDefault() ?? "";
                        if (!byRaid.TryGetValue(raid, out var list))
                            byRaid[raid] = list = new List<(ParsedRow, HashSet<int>)>();
                        list.Add(d);
                    }
                    var raids = attacks.Where(a => a.Row.Shooter >= 0 && Ours(a.Row.Shooter) != side.Key && p.Units[a.Row.Shooter].Kind == 'A').ToList();
                    foreach (var (raidKey, list) in byRaid)
                    {
                        string flight = raidKey.Length == 0 ? null : raidKey;
                        var into = flight != null ? raids.FirstOrDefault(a => Shooters(a.Row) == flight) : raids.Count == 1 ? raids[0] : default;
                        int fired = list.Sum(d => d.Row.Rounds);
                        int down = list.Sum(d => d.Row.Results.Where(r => r.Fate == 'H').Sum(r => r.Count));
                        List<int> lost = list.SelectMany(d => d.Row.Results).Where(r => r.Fate == 'H' && Valid(r.Target)).Select(r => r.Target).Distinct()
                            .Where(t => p.Events.Any(e => e.Band == band && e.Kind == 'L' && e.Unit == t)).Where(told.Add).ToList();
                        string weapons = string.Join(", ", list.GroupBy(d => Weapon(d.Row.Weapon)).Select(g => $"{g.Sum(d => d.Row.Rounds)} {g.Key}"));
                        // ((0.26, auto-resolve 10d D) Those its jammers and dispensers sent off: "3 jammed, 1 decoyed by flares".)
                        string countered = string.Join(", ", list.SelectMany(d => d.Row.Results).Where(r => r.Fate == 'M' && r.Weapon >= 0).GroupBy(r => DecoyedBy(Weapon(r.Weapon)))
                            .Select(g => $"{g.Sum(r => r.Count)} {g.Key}"));
                        string cm = countered.Length > 0 ? $" ({countered})" : "";
                        if (into.Card != null)
                        {
                            into.Card.OnTheWay.Add($"on the way in: {fired} fired at them ({weapons}), {(lost.Count == 0 ? "none shot down" : $"{lost.Count} shot down")}{cm}");
                            foreach (var d in list)
                                into.Card.Units.UnionWith(d.Shooters);
                            into.Card.Weight += 15 * lost.Count;
                            continue;
                        }
                        var card = new FeedCard
                        {
                            Band = band, Kind = FeedKind.Defence, Ours = side.Key, Edge = side.Key ? FeedEdge.Ours : FeedEdge.Neutral,
                            Title = $"{Teller(p, list.SelectMany(d => d.Shooters).Distinct().ToList())} fire{(list.SelectMany(d => d.Shooters).Distinct().Count() == 1 ? "s" : "")} {fired} {(list.Select(d => d.Row.Weapon).Distinct().Count() == 1 ? Weapon(list[0].Row.Weapon) : "SAMs and shells")}"
                                    + (lost.Count > 0 || flight != null ? $" at {Listed(p, list.SelectMany(d => d.Row.Results).Where(r => (r.Fate == 'H' || r.Fate == 'O') && Valid(r.Target)).Select(r => r.Target).Distinct())}" : " at aircraft coming in"),
                            Result = (down == 0 ? "none hit" : lost.Count > 0 ? $"{lost.Count} shot down" : $"{down} hit") + cm,
                            Weight = 15 * lost.Count,
                        };
                        if (!side.Key && lost.Any(Ours))
                            card.Edge = FeedEdge.Loss;
                        foreach (var d in list)
                        {
                            card.Units.UnionWith(d.Shooters);
                            card.Units.UnionWith(d.Row.Results.Where(r => Valid(r.Target)).Select(r => r.Target));
                        }
                        cards.Add(card);
                    }
                }
                // What else happened in the band: gone home, withdrew, a convoy scattered, a chance missed, radars switched, ((0.26,
                // auto-resolve 10c) a carrier's aircraft back from rearming).
                foreach (var (kind, letter, label) in new[]
                         {
                             (FeedKind.Withdrew, 'B', "Withdrew"), (FeedKind.Home, 'H', "Gone home"), (FeedKind.Scattered, 'P', "Convoy scattered"),
                             (FeedKind.Missed, 'M', "Missed its chance"), (FeedKind.Radars, 'R', "Radars on"), (FeedKind.Radars, 'Q', "Radars off"),
                             (FeedKind.Back, 'A', "Back from rearming"),
                         })
                {
                    foreach (bool ours in new[] { true, false })
                    {
                        List<int> units = p.Events.Where(e => e.Band == band && e.Kind == letter && Valid(e.Unit) && Ours(e.Unit) == ours).Select(e => e.Unit).Distinct().ToList();
                        if (units.Count == 0)
                            continue;
                        var card = new FeedCard
                        {
                            Band = band, Kind = kind, Ours = ours, Edge = ours && kind == FeedKind.Withdrew ? FeedEdge.Ours : FeedEdge.Neutral,
                            Title = $"{label}: {(ours ? "" : "the enemy's ")}{Listed(p, units)}",
                        };
                        card.Units.UnionWith(units);
                        cards.Add(card);
                    }
                }
            }
            return cards;
        }

        // "Unidentified submarine 1", "5 × F-14A" (known aircraft by type), or the flight's name for an unidentified one.
        private static string Teller(Parsed p, List<int> shooters)
        {
            if (shooters.Count == 0)
                return "?";
            if (shooters.Count == 1 || FlightOf(p, shooters[0]) != null)
                return Name(p, shooters[0]);
            if (shooters.All(s => p.Units[s].Kind == 'A'))
                return string.Join(", ", shooters.GroupBy(s => TypeOf(Name(p, s))).Select(g => g.Count() > 1 ? $"{g.Count()} × {g.Key}" : g.Key));
            return Listed(p, shooters);
        }

        // "F-14A (Kitty Hawk)" → "F-14A".
        private static string TypeOf(string name)
        {
            int paren = name.IndexOf(" (", StringComparison.Ordinal);
            return paren > 0 ? name.Substring(0, paren) : name;
        }

        // An attack's card (see the class comment).
        // (`told`: the units already told lost by an earlier card, which this one only says it hit; it adds those it tells.)
        private static FeedCard AttackCard(Parsed p, ParsedRow row, HashSet<int> shooters, int band, Func<int, string> weaponOf, HashSet<int> told)
        {
            bool Valid(int u) => u >= 0 && u < p.Units.Count;
            bool ours = row.Shooter >= 0 ? p.Units[row.Shooter].Side == p.Player : row.Side == p.Player;
            string weapon = weaponOf(row.Weapon);
            int fired = Math.Max(row.Rounds, row.Phase == 'F' || weapon == "CIWS" ? row.Results.Sum(r => r.Count) : 0);
            List<int> who = shooters.OrderBy(s => s).ToList();
            bool many = who.Count > 1 && FlightOf(p, who[0]) == null;
            string shooter = row.Shooter < 0 ? (ours ? "Our weapons in flight" : "The enemy's weapons in flight") : Teller(p, who);
            // At whom: what its salvos were aimed at (State/BattleLog's aims), else what it hit.
            List<int> aims = row.Aims.Where(Valid).ToList();
            if (aims.Count == 0)
                aims = row.Results.Where(r => (r.Fate == 'H' || r.Fate == 'O') && Valid(r.Target)).Select(r => r.Target).Distinct().ToList();
            string at = aims.Count == 0 ? "" : $" at {Listed(p, aims)}";
            var card = new FeedCard
            {
                Band = band, Kind = FeedKind.Attack, Ours = ours, Edge = ours ? FeedEdge.Ours : FeedEdge.Neutral,
                Title = row.Shooter < 0 ? $"{shooter}: {fired} {weapon}{at}" : $"{shooter} fire{(many ? "" : "s")} {fired} {weapon}{at}",
                Phase = row.Phase, Weapon = weapon,
            };
            card.Shooters.UnionWith(who);
            card.Units.UnionWith(who);
            card.Units.UnionWith(aims);
            // What stopped it, by defence: each SAM by name, guns, CIWS, decoyed; then those that missed.
            int Count(char fate) => row.Results.Where(r => r.Fate == fate).Sum(r => r.Count);
            var stops = new List<(string What, int N)>();
            foreach (var g in row.Results.Where(r => r.Fate == 'S').GroupBy(r => weaponOf(r.Weapon)))
                stops.Add((g.Key, g.Sum(r => r.Count)));
            stops = stops.OrderByDescending(s => s.N).ToList();
            if (Count('G') > 0)
                stops.Add(("by guns", Count('G')));
            if (Count('C') > 0)
                stops.Add(("by CIWS", Count('C')));
            // ((0.26, auto-resolve 10d D) Decoyed by what: "jammed" (a ship's ECM), "decoyed by chaff", by noisemakers ...; a report saved
            // before, "ECM and chaff" or none, "decoyed".)
            foreach (var g in row.Results.Where(r => r.Fate == 'D').GroupBy(r => DecoyedBy(weaponOf(r.Weapon))))
                stops.Add((g.Key, g.Sum(r => r.Count)));
            card.Units.UnionWith(row.Results.Where(r => "SCGD".IndexOf(r.Fate) >= 0 && Valid(r.By)).Select(r => r.By));
            int stopped = stops.Sum(s => s.N), missed = Count('M');
            var said = new List<string>();
            if (stopped > 0)
                said.Add($"{stopped} stopped ({string.Join(", ", stops.Select(s => $"{s.N} {s.What}"))})");
            // ((10d D) Those at an aircraft that would have hit but for its countermeasures: "3 missed (1 jammed, 1 decoyed by flares)".)
            var countered = row.Results.Where(r => r.Fate == 'M' && r.Weapon >= 0).GroupBy(r => DecoyedBy(weaponOf(r.Weapon))).Select(g => (What: g.Key, N: g.Sum(r => r.Count))).ToList();
            if (missed > 0)
                said.Add(countered.Count == 0 ? $"{missed} missed" : $"{missed} missed ({string.Join(", ", countered.Select(c => $"{c.N} {c.What}"))})");
            card.Stopped = string.Join("; ", said);
            card.Fired = fired;
            card.Missed = missed;
            // What hit, and what it did.
            // (("2 missed, 2 hit: Tu-142M Bear F shot down" had been told for 1 hit and the pair's second missile on
            // the Bear already down) Hits are the rounds that hit; those on a target already gone (Overkill) told on their own after them,
            // "1 on a target already down", only when there are some.)
            int hits = Count('H');
            card.Units.UnionWith(row.Results.Where(r => r.Fate == 'O' && Valid(r.Target)).Select(r => r.Target));
            var effects = new List<string>();
            foreach (var g in row.Results.Where(r => r.Fate == 'H' && Valid(r.Target)).GroupBy(r => Key(p, r.Target)))
            {
                int first = g.First().Target;
                var target = p.Units[first];
                bool targetOurs = target.Side == p.Player;
                card.Units.UnionWith(g.Select(r => r.Target));
                if (g.Key.StartsWith("F"))
                {
                    int down = g.Where(r => r.Fate == 'H').Select(r => r.Target).Distinct()
                        .Where(u => p.Events.Any(e => e.Band == band && e.Kind == 'L' && e.Unit == u)).Count(told.Add);
                    effects.Add($"{Name(p, first)}: {(down > 0 ? $"{down} shot down" : "hit")}");
                    card.Weight += 15 * down;
                    continue;
                }
                // (Lost here and not yet told by an earlier card: this card tells it.)
                bool lostHere = p.Events.Any(e => e.Band == band && e.Kind == 'L' && e.Unit == first) && g.Any(r => r.Fate == 'H') && told.Add(first);
                bool toldBefore = !lostHere && told.Contains(first);
                int? percent = p.Events.Where(e => e.Band == band && e.Kind == 'D' && e.Unit == first).Select(e => (int?)e.Percent).LastOrDefault();
                string state = toldBefore ? target.Kind == 'A' ? "already down" : target.Kind == 'L' ? "already destroyed" : "already sunk"
                    : lostHere ? target.Kind == 'A' ? "shot down" : target.Kind == 'L' ? "destroyed" : "sunk"
                    : percent != null ? targetOurs ? $"damaged {percent} %" : "damaged"
                    : "hit";
                effects.Add($"{Name(p, first)} {state}");
                if (toldBefore)
                    continue;
                if (lostHere)
                {
                    card.Weight += target.Kind == 'A' ? 15 : targetOurs ? 100 : 60;
                    if (targetOurs)
                        card.Edge = FeedEdge.Loss;
                }
                else if (percent != null || g.Any(r => r.Fate == 'H'))
                {
                    card.Weight += 10;
                    if (targetOurs && card.Edge != FeedEdge.Loss)
                        card.Edge = FeedEdge.Damage;
                }
            }
            card.Weight += hits;
            // (The same effect on several of a kind once, counted: "3 × Tu-22M2 (Backfire regiment) shot down".)
            List<string> said2 = effects.GroupBy(e => e).Select(e => e.Count() > 1 ? $"{e.Count()} × {e.Key}" : e.Key).ToList();
            card.Result = hits > 0 ? $"{hits} hit: {string.Join("; ", said2)}" : fired > 0 && stopped + missed >= fired ? "none hit" : "";
            string overkill = Overkill(p, row);
            if (overkill.Length > 0)
                card.Result = card.Result.Length > 0 ? $"{card.Result}; {overkill}" : overkill;
            return card;
        }

        // ((0.26, auto-resolve 10d D) A decoy's or jammer's round in words, by its weapon's name in the log: a ship's ECM or an aircraft's
        // jammer "jammed", anything else "decoyed by <it>" (chaff, flares, noisemakers); "decoyed" for one of a report saved before ("ECM and
        // chaff", none).
        internal static string DecoyedBy(string name) =>
            name == "ECM" || name == "jammer" ? "jammed" : string.IsNullOrEmpty(name) || name == "?" || name == "ECM and chaff" ? "decoyed" : $"decoyed by {name}";

        // --- The bands as columns --------------------------------------------------------------------------------------------------

        // A column of the bands: its key (the band fought's, else the standard band's ExchangeLog.KeyOf), its title ("100 nm", "100 nm, from
        // 80"), whether it was fought (so far), and what its header's tooltip says (why one wasn't).
        internal sealed class BandColumn
        {
            public int Key;
            public double Nm;
            public string Title = "", Note = "", Tip = "";
            // Fought (so far); (not fought and never to be (before the start, after the end): its Note the reason in a
            // few words, shown, its Tip the sentence.)
            public bool Fought, Skipped;
            // (A grid's header, short ("100 nm", its note under it: "from 80 nm"), so it fits a narrow column.)
            // ((0.26, auto-resolve 10d G) A band fought where its range wasn't where the forces were: by the real distance to the nearest
            // enemy held ("143 nm", Real), or "no contact" with none held (Header); Nm stays its range, which places the dark columns.)
            public string Head => Header ?? $"{Nm:0} nm";
            public string Header;
            public bool Real;
        }

        // ((Skip reasons hover-only) An end's cause in a few words, for a column's note and its cells.
        private static string Short(string cause) => cause switch
        {
            "our forces were lost" => "our forces lost",
            "the enemy was destroyed" => "enemy destroyed",
            "our forces broke off" => "we broke off",
            "the enemy broke off" => "enemy broke off",
            "the forces broke contact" => "contact broken",
            "neither side could fight on" => "fighting over",
            _ => "battle over",
        };

        // The standard bands as columns, the opening 200 nm band first.
        public static readonly double[] ColumnNm = new[] { WeaponExchange.OpeningNm }.Concat(WeaponExchange.BandNm).ToArray();

        // The columns (see the class comment): `fought` the bands fought so far (key, range) in order; `firstNm` the range the battle begins at
        // (the first band's); `startNm` the real separation (null: none, or fought on from a band); `openingSkipped` the 200 nm band tried and
        // not fought; `over` the battle ended, `endCause` why (EndCause).
        // ((0.26, battle viewer, with the engine's speed-limited closing: the bands are fought at their
        // real distance, 80, 72.4, 65 ... nm) A column a half hour fought, titled with its real distance ("72 nm"; the same distance as the
        // half hour before, by its whole nm, "50 nm, again"), in the order fought; each standard band (200, 100, 40, 25, 12, 3: all
        // bands shown even if not fought) within SnapNm of a half hour fought is that column, any other a dark column of its own, placed
        // before the first half hour fought nearer than it: before the start why it began nearer ("met at 80 nm"), between two half hours
        // fought "passed" (closed past it within a half hour), after the last the battle's end ("enemy destroyed") or "not yet".
        // ((0.26, auto-resolve 10d G: "12 nm", "3 nm", "3 nm again" had been shown while the forces were 135 nm apart)
        // `real`: the bands whose range wasn't where the forces were (ExchangeLog.Real, BattleLog.Real; none in a report saved before), by key:
        // the real distance to the nearest enemy ship, submarine or unit ashore held, -1 none held. Such a column reads that distance ("143 nm",
        // its note "nearest held"), or "no contact" ("No contact held"), never "again" nor "range opened" (the next column compares with the
        // distance shown); its range (Nm) still places the standard bands' dark columns, as it was fought.)
        public static List<BandColumn> Columns(IList<(int Key, double Nm)> fought, double firstNm, double? startNm, bool openingSkipped, bool over, string endCause,
                                               IReadOnlyDictionary<int, double> real = null)
        {
            var columns = new List<BandColumn>();
            double lastNm = double.NaN;
            foreach (var (key, nm) in fought)
            {
                if (real != null && real.TryGetValue(key, out double held))
                {
                    columns.Add(held < 0
                        ? new BandColumn { Key = key, Nm = nm, Fought = true, Real = true, Title = "No contact held", Header = "no contact",
                                           Tip = "Fought with no enemy ship, submarine or unit ashore held" }
                        : new BandColumn { Key = key, Nm = nm, Fought = true, Real = true, Title = $"{held:0} nm", Header = $"{held:0} nm", Note = "nearest held",
                                           Tip = $"{held:0} nm, {RangeName(held)}: fought, the nearest enemy held {held:0} nm off" });
                    lastNm = held < 0 ? double.NaN : held;
                    continue;
                }
                bool again = !double.IsNaN(lastNm) && Math.Round(nm) == Math.Round(lastNm);
                // (("3 nm | 5 nm" looked out of order) A half hour farther than the one before: the range opened
                // (a side breaking off, a pursuit falling behind), said so.)
                bool opened = !again && !double.IsNaN(lastNm) && nm > lastNm;
                columns.Add(new BandColumn
                {
                    Key = key, Nm = nm, Fought = true, Title = again ? $"{nm:0} nm, again" : $"{nm:0} nm", Note = again ? "again" : opened ? "range opened" : "",
                    Tip = again ? $"{nm:0} nm, {RangeName(nm)}: fought again at the same distance"
                        : opened ? $"{nm:0} nm, {RangeName(nm)}: fought as the range opened" : $"{nm:0} nm, {RangeName(nm)}: fought",
                });
                lastNm = nm;
            }
            int foughtCount = columns.Count;
            double start = startNm ?? firstNm;
            foreach (double band in ColumnNm)
            {
                // (Any column fought at it, wherever the dark ones put before it moved it.)
                if (columns.Any(c => c.Fought && Math.Abs(c.Nm - band) <= WeaponExchange.SnapNm))
                    continue;
                var column = new BandColumn { Key = ExchangeLog.KeyOf(band), Nm = band, Title = $"{band:0} nm" };
                // (Before the first column fought nearer than it.)
                int at = columns.FindIndex(c => c.Fought && c.Nm < band - WeaponExchange.SnapNm);
                bool before = at >= 0 && columns[at] == columns.First(c => c.Fought) || foughtCount == 0 && band > firstNm + WeaponExchange.SnapNm;
                bool passed = at >= 0 && !before;
                if (before)
                {
                    column.Skipped = true;
                    bool opening = band >= WeaponExchange.OpeningNm - 1e-9 && openingSkipped;
                    column.Note = opening ? "nobody saw that far" : startNm != null ? $"met at {start:0} nm" : $"began at {firstNm:0} nm";
                    column.Tip = opening
                        ? "Not fought: no side saw the other that far out with a weapon to reach it"
                        : startNm != null ? $"Not fought: the forces met {start:0} nm apart" : $"Not fought: the battle began at {firstNm:0} nm";
                }
                else if (passed)
                {
                    column.Skipped = true;
                    column.Note = "passed";
                    column.Tip = $"Not fought: the forces closed past {band:0} nm within a half hour";
                }
                else if (over)
                {
                    column.Skipped = true;
                    column.Note = Short(endCause);
                    column.Tip = $"Not fought: {(string.IsNullOrEmpty(endCause) ? "the battle was over" : endCause)}";
                }
                else
                {
                    column.Note = "not yet";
                    column.Tip = "Not fought yet";
                }
                if (at < 0)
                    columns.Add(column);
                else
                    columns.Insert(at, column);
            }
            return columns;
        }

        // Why the battle ended where it did, in the player's words (from the log so far): our side out of it, the enemy's, or both broken off.
        public static string EndCause(BattleReport report)
        {
            BattleLog log = report?.Log;
            if (log == null)
                return null;
            Parsed p = Parse(log, report.PlayerSideId);
            var gone = new Dictionary<int, char>();
            // ((0.26, auto-resolve 10c) A carrier's aircraft back from rearming ('A') is in the fight again: not gone.)
            foreach (var e in p.Events.Where(e => e.Unit >= 0 && e.Unit < p.Units.Count && "LBHPA".IndexOf(e.Kind) >= 0))
                if (e.Kind == 'A')
                    gone.Remove(e.Unit);
                else
                    gone[e.Unit] = e.Kind;
            // (A unit ashore never leaves: a side with one still standing hasn't broken off (a base whose CAP was shot
            // down while the raid went home: "the enemy broke off", not ours).)
            bool AllOut(bool ours) => Enumerable.Range(0, p.Units.Count).Where(u => (p.Units[u].Side == p.Player) == ours).All(gone.ContainsKey);
            // ((0.26, battle viewer: with the Bear shot down, the F-14s home, the columns after it read "we broke
            // off") A side's fighting units: its ships, submarines and units ashore, or, a side only in the air, its aircraft. All of them
            // lost is a side destroyed, which comes before any breaking off (the winners' aircraft going home once nothing is left to fight).
            // (Units ashore count: a base's SAM sites still standing, its CAP shot down, is no side destroyed.)
            List<int> Fighting(bool ours)
            {
                List<int> side = Enumerable.Range(0, p.Units.Count).Where(u => (p.Units[u].Side == p.Player) == ours).ToList();
                List<int> surface = side.Where(u => p.Units[u].Kind != 'A').ToList();
                return surface.Count > 0 ? surface : side;
            }
            bool AllLost(bool ours)
            {
                List<int> side = Fighting(ours);
                return side.Count > 0 && side.All(u => gone.TryGetValue(u, out char k) && k == 'L');
            }
            if (AllLost(true))
                return "our forces were lost";
            if (AllLost(false))
                return "the enemy was destroyed";
            if (AllOut(true))
                return "our forces broke off";
            if (AllOut(false))
                return "the enemy broke off";
            if (p.Events.Any(e => e.Kind == 'B'))
                return "the forces broke contact";
            return "neither side could fight on";
        }

        // The columns of a stored report (its timeline), the battle over.
        public static List<BandColumn> Columns(BattleReport report)
        {
            BattleLog log = report?.Log;
            if (log == null)
                return new List<BandColumn>();
            // ((0.26, auto-resolve 10d G) Each band at the range it was fought (RangeOf), not its key's "12 nm" for a pursuit band at 35.)
            Func<int, double> range = RangeOf(log);
            var fought = log.Bands.Where(b => !double.IsNaN(ExchangeLog.NmOf(b))).Select(b => (b, range(b))).ToList();
            if (fought.Count == 0)
                return new List<BandColumn>();
            Dictionary<int, (double Nm, int Unit, int Group)> real = RealOf(log);
            List<BandColumn> columns = Columns(fought, fought[0].Item2, log.StartNm, log.OpeningSkipped, true, EndCause(report), real.ToDictionary(r => r.Key, r => r.Value.Nm));
            // ((10d D: the stored unit read) A column at its real distance names the enemy held in its tip,
            // "<name> group" for one of a group, as the viewer's banner.)
            Parsed p = Parse(log, report.PlayerSideId);
            foreach (BandColumn column in columns.Where(c => c.Real))
                if (real.TryGetValue(column.Key, out var held) && HeldName(p, held) is string name)
                    column.Tip = $"{column.Tip}: {name}";
            return columns;
        }

        // ((0.26, auto-resolve 10d G) A stored report's bands shown at their real distance (BattleLog.Real), by key: the distance (-1 none
        // held) and the enemy held (its index, -1 none). Empty for a report saved before, or a line that doesn't read.
        // ((10d D) And how many of its group were in the fight (1 for a line saved without it: the unit alone).)
        public static Dictionary<int, (double Nm, int Unit, int Group)> RealOf(BattleLog log)
        {
            var real = new Dictionary<int, (double, int, int)>();
            foreach (string line in log?.Real ?? new List<string>())
            {
                string[] f = (line ?? "").Split(';');
                if (f.Length >= 3 && int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int band)
                    && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double nm) && int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int unit))
                    real[band] = (nm < 0 ? -1 : nm, unit, f.Length >= 4 && int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int group) ? group : 1);
            }
            return real;
        }

        // ((0.26, auto-resolve 10d D) The enemy held a column or a band table is at, named as the report
        // names it, "<name> group" for one of a group (as the viewer's banner); null for none, or a unit index out of the log.
        private static string HeldName(Parsed p, (double Nm, int Unit, int Group) real) =>
            real.Nm < 0 || real.Unit < 0 || real.Unit >= p.Units.Count ? null : real.Group > 1 ? $"{Name(p, real.Unit)} group" : Name(p, real.Unit);

        // ((0.26, auto-resolve 10d G) A stored report's band at the range it was fought: BattleLog.Ranges where its key can't say it (a band
        // fought as the range opened, a pursuit band), else its key's (ExchangeLog.NmOf; a report saved before: always).
        public static Func<int, double> RangeOf(BattleLog log)
        {
            var ranges = new Dictionary<int, double>();
            foreach (string line in log?.Ranges ?? new List<string>())
            {
                string[] f = (line ?? "").Split(';');
                if (f.Length >= 2 && int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int band)
                    && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double nm))
                    ranges[band] = nm;
            }
            return band => ranges.TryGetValue(band, out double nm) ? nm : ExchangeLog.NmOf(band);
        }

        // --- The action report's page --------------------------------------------------------------------------------------------

        // A loss, as its card shows it: its name, its class (or flight, air wing), its kind (S ship, U submarine, A aircraft, L ashore).
        internal sealed class LossCard
        {
            public string Name = "", Class = "";
            public char Kind = 'S';
            // ((Rework Q3.2) Its unit file and flag (SideResult.LostUnits, LostNations; null: unknown, under the fog or in an older save's
            // report) and its value (NaN where unknown, as those, and in an older save's).
            public string UnitIni, Nation;
            public double Value = double.NaN;
        }

        // ((Rework Q3.2) A unit damaged and afloat at the battle's end, as the report's log has it (an auto-resolved battle, or the part of one
        // auto-resolved after it was left): its side, kind, name as the fog allows (BattleLogs' Name), its damage (percent of its capacity, in
        // all), its unit file and flag once known (BattleLog.Files; null under the fog or in an older save's log).
        internal sealed class DamageCard
        {
            public bool Ours;
            public char Kind = 'S';
            public string Name = "", UnitIni, Nation;
            public int Percent;
        }

        // The report's damaged units afloat at its end, ours first, in the log's order; none without a log (a battle played to its end).
        public static List<DamageCard> Damaged(BattleReport report)
        {
            var cards = new List<DamageCard>();
            BattleLog log = report?.Log;
            if (log == null)
                return cards;
            Parsed p = Parse(log, report.PlayerSideId);
            Numbering(p, log, log.Rows.Select(ParseRow).Where(r => r != null).ToList());
            var lost = new HashSet<int>(p.Events.Where(e => e.Kind == 'L').Select(e => e.Unit).Concat(log.PlayedLost));
            // (Its last line's share, as the exchange's summary takes it.)
            var last = new Dictionary<int, int>();
            var order = new List<int>();
            foreach (var e in p.Events)
                if (e.Kind == 'D' && e.Unit >= 0 && e.Unit < p.Units.Count && !lost.Contains(e.Unit))
                {
                    if (!last.ContainsKey(e.Unit))
                        order.Add(e.Unit);
                    last[e.Unit] = e.Percent;
                }
            foreach (int u in order.OrderBy(u => p.Units[u].Side == p.Player ? 0 : 1))
            {
                bool known = !Unidentified(p, u);
                string[] file = log.Files != null && u < log.Files.Count ? log.Files[u].Split('|') : null;
                cards.Add(new DamageCard
                {
                    Ours = p.Units[u].Side == p.Player, Kind = p.Units[u].Kind, Name = Name(p, u), Percent = last[u],
                    UnitIni = known && file != null && file[0].Length > 0 ? file[0] : null,
                    Nation = known && file != null && file.Length > 1 && file[1].Length > 0 ? file[1] : null,
                });
            }
            return cards;
        }

        // A side's losses as cards, in the report's order. (SideResult.LostKinds gives each its kind; a report saved before, by its words.)
        public static List<LossCard> Losses(SideResult side)
        {
            var cards = new List<LossCard>();
            if (side == null)
                return cards;
            for (int i = 0; i < side.Lost.Count; i++)
            {
                string line = side.Lost[i] ?? "";
                char kind = side.LostKinds != null && i < side.LostKinds.Length ? side.LostKinds[i]
                    : line.Contains("aircraft") || line.Contains("(air wing)") || line.Contains("(parked at") ? 'A' : line.Contains("submarine") ? 'U' : 'S';
                var card = new LossCard
                {
                    Kind = kind, Name = line,
                    UnitIni = side.LostUnits != null && i < side.LostUnits.Count ? side.LostUnits[i] : null,
                    Nation = side.LostNations != null && i < side.LostNations.Count ? side.LostNations[i] : null,
                    Value = side.LostValues != null && i < side.LostValues.Count ? side.LostValues[i] ?? double.NaN : double.NaN,
                };
                // ("Ticonderoga CG-47, Ticonderoga class"; "F-14A (air wing)", "Tu-22M2 (Backfire regiment)": the name, then its class or flight.)
                int comma = line.IndexOf(", ", StringComparison.Ordinal), paren = line.IndexOf(" (", StringComparison.Ordinal);
                if (kind != 'A' && comma > 0)
                {
                    card.Name = line.Substring(0, comma);
                    card.Class = line.Substring(comma + 2);
                }
                else if (paren > 0 && line.EndsWith(")", StringComparison.Ordinal) && kind == 'A')
                {
                    card.Name = line.Substring(0, paren);
                    card.Class = line.Substring(paren + 2, line.Length - paren - 3);
                }
                else if (paren > 0 && line.IndexOf("): ", StringComparison.Ordinal) > paren && kind == 'A')
                {
                    card.Name = line.Substring(0, paren);
                    card.Class = line.Substring(paren + 2).Replace("): ", ", ");
                }
                cards.Add(card);
            }
            return cards;
        }

        // How many of a side's losses, by kind, in words: "one ship", "3 enemy aircraft", "2 ships and 4 aircraft".
        private static string Counted(List<LossCard> losses, string whose = "")
        {
            int ships = losses.Count(l => l.Kind == 'S' || l.Kind == 'U'), aircraft = losses.Count(l => l.Kind == 'A'), land = losses.Count(l => l.Kind == 'L');
            string N(int n) => n == 1 ? "one" : n.ToString(CultureInfo.InvariantCulture);
            var parts = new List<string>();
            if (ships > 0)
                parts.Add($"{N(ships)} {whose}ship{(ships == 1 ? "" : "s")}");
            if (aircraft > 0)
                parts.Add($"{N(aircraft)} {whose}aircraft");
            if (land > 0)
                parts.Add($"{N(land)} {whose}unit{(land == 1 ? "" : "s")} ashore");
            return parts.Count <= 1 ? parts.FirstOrDefault() ?? "nothing" : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts.Last();
        }

        // (The result with a one-line reason, e.g. 'Defeat: a cruiser lost for one bomber') The result and why, by the losses as
        // the report lists them (under the fog, only what we saw of the enemy's). Null for an air strike (its own header).
        public static string Reason(BattleReport report)
        {
            if (report?.Player == null || report.IsStrike)
                return null;
            List<LossCard> ours = Losses(report.Player), theirs = Losses(report.Enemy);
            string outcome = report.Outcome;
            string our = ours.Count == 1 && ours[0].Kind != 'A' ? ours[0].Name : Counted(ours);
            string their = Counted(theirs, "enemy ");
            if (ours.Count == 0 && theirs.Count == 0)
                return $"{outcome}: no losses on either side";
            if (ours.Count == 0)
                return $"{outcome}: {their} lost for no loss of ours";
            if (theirs.Count == 0)
                return $"{outcome}: {our} lost for nothing in return";
            return $"{outcome}: {our} lost for {their}";
        }

        // The biggest moments of the battle: the feed's cards that cost or did the most, at most `count`, in the order fought.
        public static List<FeedCard> KeyMoments(BattleReport report, int count = 4)
        {
            List<FeedCard> feed = Feed(report);
            // ((0.26, auto-resolve 10d D) The first jamming of the battle, either side's, in place of the lightest of the rest: the EW told.
            // (Never in place of a card of one of our losses: then left out.)
            FeedCard jamming = feed.FirstOrDefault(c => c.Kind == FeedKind.Jamming && c.Weight >= 10);
            var top = feed.Where(c => c.Weight >= 10 && c.Kind != FeedKind.Jamming).OrderByDescending(c => c.Weight).ThenBy(c => feed.IndexOf(c)).Take(count).ToList();
            if (jamming != null && top.Count < count)
                top.Add(jamming);
            else if (jamming != null && top[top.Count - 1].Edge != FeedEdge.Loss)
                top[top.Count - 1] = jamming;
            return feed.Where(top.Contains).ToList();
        }

        // A side's cell of the report's timeline in a band: what it fired at the other and how many hit, what it lost, its worst state then.
        internal sealed class TimelineCell
        {
            public string Text = "", Tip = "";
            // 0 not fought, 1 nothing happened to it, 2 damaged, 3 lost something.
            public int State;
        }

        // The timeline: the columns, and a row for each side (ours first) of a cell a column.
        public static (List<BandColumn> Columns, List<TimelineCell> Ours, List<TimelineCell> Theirs) Timeline(BattleReport report)
        {
            List<BandColumn> columns = Columns(report);
            var ours = new List<TimelineCell>();
            var theirs = new List<TimelineCell>();
            BattleLog log = report?.Log;
            if (log == null || columns.Count == 0)
                return (columns, ours, theirs);
            Parsed p = Parse(log, report.PlayerSideId);
            List<ParsedRow> rows = log.Rows.Select(ParseRow).Where(r => r != null).ToList();
            // ((0.26, auto-resolve 10d G) A column at its real distance names the enemy held in its tip: Columns(report), HeldName.)
            foreach (BandColumn column in columns)
                foreach (bool side in new[] { true, false })
                {
                    var cell = new TimelineCell { Tip = column.Tip };
                    (side ? ours : theirs).Add(cell);
                    if (!column.Fought)
                    {
                        cell.Text = column.Note;
                        continue;
                    }
                    bool Mine(int u) => u >= 0 && u < p.Units.Count && (p.Units[u].Side == p.Player) == side;
                    var attacks = rows.Where(r => r.Band == column.Key && "ASMGTWF".IndexOf(r.Phase) >= 0 && (r.Shooter >= 0 ? Mine(r.Shooter) : (r.Side == p.Player) == side)).ToList();
                    int fired = attacks.Sum(r => r.Rounds), hits = attacks.Sum(r => r.Results.Where(x => x.Fate == 'H').Sum(x => x.Count));
                    var lost = p.Events.Where(e => e.Band == column.Key && e.Kind == 'L' && Mine(e.Unit)).Select(e => e.Unit).Distinct().ToList();
                    int damaged = p.Events.Where(e => e.Band == column.Key && e.Kind == 'D' && Mine(e.Unit) && !lost.Contains(e.Unit)).Select(e => e.Unit).Distinct().Count();
                    var parts = new List<string>();
                    if (fired > 0)
                        parts.Add($"fired {fired}, {hits} hit");
                    if (lost.Count > 0)
                        parts.Add($"lost {lost.Count}");
                    if (damaged > 0)
                        parts.Add($"{damaged} damaged");
                    cell.Text = parts.Count == 0 ? "—" : string.Join("\n", parts);
                    cell.State = lost.Count > 0 ? 3 : damaged > 0 ? 2 : 1;
                    if (lost.Count > 0)
                        cell.Tip = $"{column.Title}: lost {Listed(p, lost)}";
                }
            return (columns, ours, theirs);
        }

        // (Whether the action report has a right column to fill (its timeline and exchange: a battle with its log, not
        // an air strike): else one column.)
        public static bool Wide(BattleReport report) => report?.Log != null && !report.IsStrike && report.Log.Bands.Count > 0;

        // (0.26, battle viewer redesign) What the player knows of each unit of the report's log: 0 never seen, 1 seen, 2 identified (the
        // campaign's sight raised by the battle's own detections; ours 2): the viewer's banner names what is still coming only when seen.
        public static List<int> Sights(BattleReport report)
        {
            BattleLog log = report?.Log;
            if (log == null)
                return new List<int>();
            Parsed p = Parse(log, report.PlayerSideId);
            return p.Units.Select(u => u.Side == p.Player ? 2 : u.Sight).ToList();
        }
    }
}
