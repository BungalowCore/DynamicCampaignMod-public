using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve 10d D: the EW section; EW was modelled but never
    // told; display only, the engine's EW unchanged) The electronic war of a stored log, under the report's fog and names:
    // - the feed's jamming cards (JamCards): a side's escort jamming when it starts or changes, "2 × EA-6B Prowler jamming from 60 nm", and
    //   what it does to the strongest enemy air radar it cuts, "Prj.1134 «Berkut»'s radar finds the strike at 38 nm, not 120" (ours: "finds
    //   the raid"); the enemy's jammers by the report's names (an unidentified flight by its number), those covering from a deck we never saw
    //   "unseen jammers";
    // - the action report's EW panel (Ew): per side, its jammers and their stand-off, the enemy radars they cut (reach and burn-through),
    //   its decoys used and what they stopped (a ship's ECM and chaff at missiles, an aircraft's jammer, flares and chaff at SAMs and air-to-air
    //   missiles), the SAM radars its anti-radiation missiles knocked out. A report saved before the EW was kept (BattleLog.Ew false): "No EW
    //   data".
    internal static partial class BattleLogs
    {
        // A stored log's jamming line (BattleLog.Jams).
        internal sealed class ParsedJam
        {
            public int Band;
            public string SideId = "";
            public readonly List<int> Units = new List<int>();
            public readonly List<(string Name, int Count)> Wing = new List<(string, int)>();
            public double StandOffNm;
            public readonly List<(int Radar, double NormalNm, double JammedNm)> Radars = new List<(int, double, double)>();
        }

        private static double Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;

        private static int IntOr(string s, int none) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : none;

        // The jamming lines of a stored log, in the order fought (none for a report saved before, or a line that doesn't read).
        internal static List<ParsedJam> JamsOf(BattleLog log)
        {
            var jams = new List<ParsedJam>();
            foreach (string line in log?.Jams ?? new List<string>())
            {
                string[] f = (line ?? "").Split(';');
                if (f.Length < 6)
                    continue;
                var jam = new ParsedJam { Band = IntOr(f[0], int.MinValue), SideId = f[1], StandOffNm = Num(f[4]) };
                jam.Units.AddRange(f[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => IntOr(s, -1)).Where(u => u >= 0));
                foreach (string w in f[3].Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int star = w.LastIndexOf('*');
                    if (star > 0)
                        jam.Wing.Add((w.Substring(0, star), IntOr(w.Substring(star + 1), 1)));
                }
                foreach (string r in f[5].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] x = r.Split(':');
                    if (x.Length == 3 && IntOr(x[0], -1) >= 0)
                        jam.Radars.Add((IntOr(x[0], -1), Num(x[1]), Num(x[2])));
                }
                if (jam.Band != int.MinValue)
                    jams.Add(jam);
            }
            return jams;
        }

        // The jammers of a line in words: ours by type ("2 × EA-6B Prowler"), the enemy's by the report's names (an unidentified flight by its
        // number), those covering from a deck "unseen jammers" for the enemy's, by type for ours.
        private static string Jammers(Parsed p, ParsedJam jam)
        {
            bool ours = jam.SideId == p.Player;
            var parts = new List<(string What, int N)>();
            foreach (var g in jam.Units.Where(u => u < p.Units.Count).GroupBy(u => ours || !Unidentified(p, u) ? TypeOf(Name(p, u)) : Name(p, u)))
                // (An unidentified flight: "a jammer with Unidentified flight 1 (5 aircraft)", not the whole flight jamming.)
                parts.Add(ours || !Unidentified(p, g.First()) ? (g.Key, g.Count()) : (g.Count() == 1 ? $"a jammer with {g.Key}" : $"{g.Count()} jammers with {g.Key}", 0));
            if (ours)
                parts.AddRange(jam.Wing.Select(w => (w.Name, w.Count)));
            else if (jam.Wing.Count > 0)
                parts.Add(("unseen jammers", 0));
            // (One type from the deck and in the air: one count.)
            return string.Join(", ", parts.GroupBy(t => t.What).Select(g => g.Sum(t => t.N) is int n && n > 1 ? $"{n} × {g.Key}" : g.Key));
        }

        // What a line's jamming changes, to tell it once until it changes: its jammers and stand-off, and the strongest radar it cuts that
        // may be named (`named`).
        private static string JamKey(ParsedJam jam, Func<int, bool> named) =>
            $"{string.Join(",", jam.Units)}|{string.Join(",", jam.Wing.Select(w => $"{w.Name}*{w.Count}"))}|{Math.Round(jam.StandOffNm)}|{Strongest(jam, named).Radar}";

        private static (int Radar, double NormalNm, double JammedNm) Strongest(ParsedJam jam, Func<int, bool> named) =>
            jam.Radars.Where(r => named(r.Radar)).OrderByDescending(r => r.NormalNm).ThenBy(r => r.Radar).DefaultIfEmpty((-1, 0, 0)).First();

        // ((The fog) Whether a radar may be named: ours; an enemy unit our side saw at least once by the band (the
        // campaign's sight, or a detection in the battle, ESM's among them); any other is one of the "unlocated radars", counted, never named
        // (its name, "Unidentified ship 3", would hint at its class through its figures).
        private static bool Located(Parsed p, int unit, int band) =>
            unit >= 0 && unit < p.Units.Count && (p.Units[unit].Side == p.Player || p.Units[unit].Sight >= 1 || p.Events.Any(e => e.Kind == 'S' && e.Unit == unit && e.Band <= band));

        private static string Unlocated(int n) => $"{n} unlocated radar{(n == 1 ? "" : "s")}";

        // (The feed) A band's jamming cards: a side's escort jamming the first band it jams, or as its jammers, stand-off or strongest radar
        // cut change (a band without it in between starts it again). `last`: each side's key told last (JamKey; null once it stopped).
        private static List<FeedCard> JamCards(Parsed p, List<ParsedJam> jams, int band, Dictionary<string, string> last)
        {
            var cards = new List<FeedCard>();
            List<ParsedJam> now = jams.Where(j => j.Band == band).ToList();
            foreach (string side in last.Keys.ToList())
                if (!now.Any(j => j.SideId == side))
                    last[side] = null;
            foreach (ParsedJam jam in now)
            {
                bool Named(int u) => Located(p, u, band);
                string key = JamKey(jam, Named);
                bool started = !last.TryGetValue(jam.SideId, out string was) || was == null;
                last[jam.SideId] = key;
                if (!started && was == key)
                    continue;
                bool ours = jam.SideId == p.Player;
                var (radar, normal, jammed) = Strongest(jam, Named);
                int more = jam.Radars.Count(r => Named(r.Radar)) - 1, unlocated = jam.Radars.Count(r => !Named(r.Radar));
                var card = new FeedCard
                {
                    Band = band, Kind = FeedKind.Jamming, Ours = ours, Edge = ours ? FeedEdge.Ours : FeedEdge.Neutral,
                    Title = ours ? $"{Jammers(p, jam)} jamming from {jam.StandOffNm:0} nm" : $"Enemy jamming from {jam.StandOffNm:0} nm ({Jammers(p, jam)})",
                    Result = (radar < 0 ? $"{Unlocated(unlocated)} cut"
                                 : $"{Name(p, radar)}'s radar finds the {(ours ? "strike" : "raid")} at {jammed:0} nm, not {normal:0}"
                                   + (more > 0 ? $"; {more} more radar{(more == 1 ? "" : "s")} cut" : "") + (unlocated > 0 ? $"; {Unlocated(unlocated)} cut" : "")),
                    // (Its start a key moment's weight; a change none.)
                    Weight = started ? 10 : 0,
                };
                card.Units.UnionWith(jam.Units.Where(u => u < p.Units.Count));
                card.Units.UnionWith(jam.Radars.Select(r => r.Radar).Where(Named));
                cards.Add(card);
            }
            return cards;
        }

        // --- The action report's EW panel ------------------------------------------------------------------------------------------

        // A side's electronic war: its title ("OUR EW", "ENEMY EW"), a few lines (jammers, decoys, SEAD), and the enemy radars its jammers cut,
        // one a line (the panel's collapsed detail).
        internal sealed class EwSide
        {
            public string Title = "", RadarsTitle = "";
            public bool Ours;
            public readonly List<string> Lines = new List<string>();
            public readonly List<string> Radars = new List<string>();
        }

        internal sealed class EwView
        {
            // A report saved before the EW was kept, or a battle without a log: why there is none; else null.
            public string Missing;
            public readonly List<EwSide> Sides = new List<EwSide>();
        }

        // The EW panel of a report (see the class comment): ours first, then the enemy's; a side with nothing to tell left out, both nothing
        // "No jamming, decoys or anti-radiation missiles in this battle".
        public static EwView Ew(BattleReport report)
        {
            var view = new EwView();
            BattleLog log = report?.Log;
            if (log == null || report.IsStrike)
                return view;
            if (!log.Ew)
            {
                view.Missing = "No EW data: this battle was resolved before the EW was kept in its report.";
                return view;
            }
            Parsed p = Parse(log, report.PlayerSideId);
            List<ParsedRow> rows = log.Rows.Select(ParseRow).Where(r => r != null).ToList();
            Numbering(p, log, rows);
            string Weapon(int w) => w >= 0 && w < log.Weapons.Count ? log.Weapons[w] : "?";
            bool Valid(int u) => u >= 0 && u < p.Units.Count;
            bool Ours(int u) => Valid(u) && p.Units[u].Side == p.Player;
            List<ParsedJam> jams = JamsOf(log);
            var decoys = new Dictionary<int, int>();
            foreach (string line in log.Decoys)
            {
                string[] f = (line ?? "").Split(';');
                if (f.Length >= 2 && Valid(IntOr(f[0], -1)))
                    decoys[IntOr(f[0], -1)] = IntOr(f[1], 0);
            }
            int Bands(IEnumerable<ParsedJam> of) => of.Select(j => j.Band).Distinct().Count();
            foreach (bool ours in new[] { true, false })
            {
                var side = new EwSide { Ours = ours, Title = ours ? "Our side" : "The enemy",
                                     RadarsTitle = ours ? "The enemy's radars our jamming cut" : "Our radars the enemy's jamming cut" };
                List<ParsedJam> mine = jams.Where(j => (j.SideId == p.Player) == ours).ToList();
                // Jammers: each set of them as it stood, how many bands.
                foreach (var set in mine.GroupBy(j => (Jammers(p, j), Math.Round(j.StandOffNm))))
                    side.Lines.Add($"Jamming: {set.Key.Item1} from {set.Key.Item2:0} nm, {Bands(set)} half hour{(Bands(set) == 1 ? "" : "s")}");
                // The enemy radars cut: each its reach and the nearest it was cut to.
                // (Ships of one name and the same figures one line: "2 × Prj.1174 «Nosorog»: 150 nm, jammed 6 nm".)
                // (Only radars our side located; the rest "N unlocated radars".)
                var cut = mine.SelectMany(j => j.Radars).Where(r => Valid(r.Radar) && Located(p, r.Radar, int.MaxValue)).GroupBy(r => r.Radar)
                    .Select(g => (Name: Name(p, g.Key), Normal: Math.Round(g.Max(r => r.NormalNm)), Jammed: Math.Round(g.Min(r => r.JammedNm)))).ToList();
                foreach (var same in cut.GroupBy(c => c).OrderByDescending(g => g.Key.Normal).ThenBy(g => g.Key.Jammed))
                    side.Radars.Add($"{(same.Count() > 1 ? $"{same.Count()} × " : "")}{same.Key.Name}: {same.Key.Normal:0} nm, jammed {same.Key.Jammed:0} nm");
                int unseen = mine.SelectMany(j => j.Radars).Where(r => Valid(r.Radar) && !Located(p, r.Radar, int.MaxValue)).Select(r => r.Radar).Distinct().Count();
                if (unseen > 0)
                    side.Radars.Add(Unlocated(unseen));
                if (cut.Count + unseen > 0)
                    side.Lines.Add($"{(ours ? "Enemy" : "Our")} radars cut: {cut.Count + unseen} (their burn-through ranges: Show radars)");
                // Decoys: what its ships' ECM and chaff stopped of the missiles at them; what its aircraft's jammers, flares and chaff sent
                // off of the missiles at them; the rounds used.
                var stopped = new Dictionary<string, int>();
                void Add(string what, int n) => stopped[what] = (stopped.TryGetValue(what, out int had) ? had : 0) + n;
                foreach (ParsedRow row in rows)
                {
                    // (A missile at an aircraft missed for its countermeasures has no target in its row: the aircraft was the other side's
                    // to the shooter's, or to the side that fired it in flight.)
                    bool firedByOurs = row.Shooter >= 0 ? Ours(row.Shooter) : row.Side == p.Player;
                    foreach (var r in row.Results)
                        if (r.Fate == 'D' && Valid(r.By) && Ours(r.By) == ours && (Weapon(r.Weapon) == "ECM" || Weapon(r.Weapon) == "chaff"))
                            Add($"{DecoyedBy(Weapon(r.Weapon))} (ships)", r.Count);
                        else if (r.Fate == 'M' && r.Weapon >= 0 && firedByOurs != ours)
                            Add($"{DecoyedBy(Weapon(r.Weapon))} (aircraft)", r.Count);
                }
                // (The rounds used ours only: the enemy's dispensers we never see, only what our missiles met.)
                int shipRounds = ours ? decoys.Where(d => Ours(d.Key) && p.Units[d.Key].Kind != 'A').Sum(d => d.Value) : 0;
                int airRounds = ours ? decoys.Where(d => Ours(d.Key) && p.Units[d.Key].Kind == 'A').Sum(d => d.Value) : 0;
                if (stopped.Count > 0 || shipRounds + airRounds > 0)
                {
                    string used = string.Join(", ", new[] { shipRounds > 0 ? $"{shipRounds} chaff rounds from ships" : null, airRounds > 0 ? $"{airRounds} flare and chaff rounds from aircraft" : null }
                        .Where(s => s != null));
                    string Of(string who) => string.Join(", ", stopped.Where(s => s.Key.EndsWith($" ({who})", StringComparison.Ordinal)).OrderByDescending(s => s.Value)
                        .Select(s => $"{s.Value} {s.Key.Substring(0, s.Key.Length - who.Length - 3)}"));
                    string did = stopped.Count == 0 ? "no missile sent off"
                        : string.Join("; ", new[] { ("missiles at ships", Of("ships")), ("missiles at aircraft", Of("aircraft")) }.Where(t => t.Item2.Length > 0).Select(t => $"{t.Item1} {t.Item2}"));
                    side.Lines.Add($"Countermeasures: {did}{(used.Length > 0 ? $" ({used})" : "")}");
                }
                // SEAD: the SAM radars its anti-radiation missiles knocked out (the enemy's ships, Events X).
                List<int> silenced = p.Events.Where(e => e.Kind == 'X' && Valid(e.Unit) && Ours(e.Unit) != ours).Select(e => e.Unit).Distinct().ToList();
                if (silenced.Count > 0)
                    side.Lines.Add($"SAM radars knocked out by anti-radiation missiles: {Listed(p, silenced)}");
                if (side.Lines.Count > 0)
                    view.Sides.Add(side);
            }
            if (view.Sides.Count == 0)
                view.Missing = "No jamming, decoys or anti-radiation missiles in this battle.";
            return view;
        }
    }
}
