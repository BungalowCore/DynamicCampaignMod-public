using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DynamicCampaignMod.Core.BattleAI
{
    internal enum AiLogLevel
    {
        Info,
        Warning,
        Error,
    }

    // (0.25, Battle AI overhaul, package G) The mod's log lines of a Battle AI test battle (Core/Sim/TestBattles; Game/Battle/AiTestBattles
    // feeds it every line the mod logs while the test runs), tallied as they come by commander: what each of the battle AI's commanders
    // decided (the "Battle AI: ..." lines, by the wording of their orders' Describe and the Game layer's notes), its fallbacks to the game's
    // own behaviour and the orders the game did not take, and the mod's other warnings. Its lines are kept (KeptLines at most, the rest
    // counted) for the report's file; the last LastLines of the battle AI's for the window.
    internal sealed class AiTestLog
    {
        public const int KeptLines = 20000, LastLines = 40, KeptProblems = 12;

        public const string Surface = "Surface groups (A)", Salvos = "Salvos (B)", Air = "Air operations (C)", Decks = "Decks (F)",
            Subs = "Submarines (D)", Asw = "ASW (D)", Problems = "Fallbacks and orders not taken", Other = "Other Battle AI lines",
            // ((Package H) The side plan's roles and pairs, the escorts' threat-axis stations.)
            Plan = "Side plan and formations (H)";

        // The order the report shows the commanders in.
        public static readonly string[] Sections = { Surface, Plan, Salvos, Air, Decks, Subs, Asw, Problems, Other };

        private const string Prefix = "Battle AI: ";
        private static readonly Regex Minutes = new Regex(@"^\d+(\.\d+)? min: ", RegexOptions.Compiled);
        private static readonly Regex SalvoPlanned = new Regex(@"^salvo \d+ \([^)]*\) on .+?: (\d+) missiles? ", RegexOptions.Compiled);
        private static readonly Regex Spread = new Regex(@"arriving from (\d+(\.\d+)?) to (\d+(\.\d+)?) min", RegexOptions.Compiled);
        private static readonly Regex SalvoFired = new Regex(@"^salvo \d+ on .+?: .+ fires (\d+) ", RegexOptions.Compiled);
        // ((Package L5) An air strike's missiles at its target's datum (BattleSession.ApplyAir: "air: strike K fires M ... at its datum").)
        private static readonly Regex DatumFired = new Regex(@"^air: strike \d+ fires (\d+) .+ at its datum", RegexOptions.Compiled);
        private static readonly Regex StrikeLaunched = new Regex(@"^strike \d+ \([^)]*\) on .+?: (\d+) ", RegexOptions.Compiled);
        private static readonly Regex DeckLaunch = new Regex(@" launches \d+ .+ for its ([A-Z_]+)( relief)? \(", RegexOptions.Compiled);
        private static readonly Regex Posture = new Regex(@"^.+ \([^)]*\): \w+ -> \w+, ", RegexOptions.Compiled);
        private static readonly Regex Move = new Regex(@": to .+ at telegraph \d+", RegexOptions.Compiled);
        private static readonly Regex Torpedo = new Regex(@": fires \d+ .+ at .+, \d+(\.\d+)? nm off", RegexOptions.Compiled);

        private readonly List<string> _lines = new List<string>();
        private readonly List<string> _last = new List<string>();
        private readonly List<string> _problems = new List<string>();
        private readonly Dictionary<string, List<(string What, int Count)>> _counts = Sections.ToDictionary(s => s, s => new List<(string, int)>());
        private readonly Dictionary<string, int> _sectionLines = Sections.ToDictionary(s => s, s => 0);
        private readonly List<int> _salvoSizes = new List<int>(), _strikeSizes = new List<int>();
        private readonly List<double> _spreads = new List<double>();

        public int Dropped { get; private set; }
        public int BattleAiLines { get; private set; }
        public int Warnings { get; private set; }
        public int Errors { get; private set; }
        public int MissilesFired { get; private set; }
        public IReadOnlyList<string> Lines => _lines;
        public IReadOnlyList<string> Last => _last;
        public IReadOnlyList<string> ProblemLines => _problems;

        // (0.25.0, the battle AI's first test: a whole session of tests ran the classic AI, told in the log alone.) Whether the battle ran
        // the classic AI (the Game layer's "Battle: the classic battle AI" as its mission is written), why (its "unavailable with this
        // game version" line), and the parts handed back to the game's own AI in it (BattleSession.HandedBack's lines), in order: a part a
        // wider release took along (its line marked AlongMarker) folded into that release's ("..., taking along its carrier ops"). The Game
        // layer builds its lines from these constants.
        public bool RanClassic { get; private set; }
        public string ClassicWhy { get; private set; }
        public IReadOnlyList<string> HandedBack => _handedBack.Select(h => h.Along.Count == 0 ? h.Part : $"{h.Part}, taking along {string.Join(", ", h.Along)}").ToList();
        private readonly List<(string Part, List<string> Along)> _handedBack = new List<(string, List<string>)>();

        public const string ClassicLine = "Battle: the classic battle AI", UnavailableLine = "Battle AI: unavailable with this game version",
                            HandedBackLine = "Battle AI: handed back to the game's own AI: ", AlongMarker = " [along with ";

        public void Add(AiLogLevel level, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            if (text.StartsWith(ClassicLine, StringComparison.Ordinal))
                RanClassic = true;
            else if (text.StartsWith(UnavailableLine, StringComparison.Ordinal))
            {
                RanClassic = true;
                string rest = text.Substring(UnavailableLine.Length);
                ClassicWhy = "the battle AI is unavailable with this game version" + (rest.IndexOf(';') is int semi && semi >= 0 ? rest.Substring(0, semi) : rest.TrimEnd('.'));
            }
            else if (text.StartsWith(HandedBackLine, StringComparison.Ordinal))
            {
                string part = text.Substring(HandedBackLine.Length).TrimEnd('.');
                int along = part.IndexOf(AlongMarker, StringComparison.Ordinal);
                if (along >= 0 && _handedBack.Count > 0)
                {
                    // (Taken along: its name only, before its reason.)
                    string name = part.Substring(0, along);
                    int why = name.IndexOf(" (", StringComparison.Ordinal);
                    _handedBack[_handedBack.Count - 1].Along.Add(why >= 0 ? name.Substring(0, why) : name);
                }
                else
                    _handedBack.Add((along >= 0 ? part.Substring(0, along) : part, new List<string>()));
            }
            string line = level == AiLogLevel.Info ? text : $"[{level}] {text}";
            if (_lines.Count < KeptLines)
                _lines.Add(line);
            else
                Dropped++;
            if (level == AiLogLevel.Warning)
                Warnings++;
            else if (level == AiLogLevel.Error)
                Errors++;
            bool ours = text.StartsWith(Prefix, StringComparison.Ordinal);
            if (ours)
            {
                BattleAiLines++;
                _last.Add(line);
                if (_last.Count > LastLines)
                    _last.RemoveAt(0);
            }
            List<(string Section, string What)> found = Classify(level, text);
            foreach (string section in found.Select(f => f.Section).Distinct())
                _sectionLines[section]++;
            foreach (var (section, what) in found)
                Tally(section, what);
            if (found.Any(f => f.Section == Problems))
            {
                _problems.Add(line);
                if (_problems.Count > KeptProblems)
                    _problems.RemoveAt(0);
            }
            if (!ours)
                return;
            string body = Body(text);
            Match planned = SalvoPlanned.Match(body);
            if (planned.Success)
            {
                _salvoSizes.Add(int.Parse(planned.Groups[1].Value, CultureInfo.InvariantCulture));
                Match spread = Spread.Match(body);
                _spreads.Add(spread.Success ? Number(spread.Groups[3].Value) - Number(spread.Groups[1].Value) : 0);
            }
            Match fired = SalvoFired.Match(body);
            if (fired.Success)
                MissilesFired += int.Parse(fired.Groups[1].Value, CultureInfo.InvariantCulture);
            else if (DatumFired.Match(body) is Match datum && datum.Success)
                MissilesFired += int.Parse(datum.Groups[1].Value, CultureInfo.InvariantCulture);
            Match strike = StrikeLaunched.Match(body.StartsWith("air: ", StringComparison.Ordinal) ? body.Substring(5) : body);
            if (strike.Success)
                _strikeSizes.Add(int.Parse(strike.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

        // A line's text past "Battle AI: " and its "N min: ".
        internal static string Body(string text)
        {
            string body = text.StartsWith(Prefix, StringComparison.Ordinal) ? text.Substring(Prefix.Length) : text;
            Match minutes = Minutes.Match(body);
            return minutes.Success ? body.Substring(minutes.Length) : body;
        }

        public int Count(string section, string what) => _counts.TryGetValue(section, out var counts) ? counts.FirstOrDefault(c => c.What == what).Count : 0;

        public int LinesOf(string section) => _sectionLines.TryGetValue(section, out int n) ? n : 0;

        private void Tally(string section, string what)
        {
            List<(string What, int Count)> counts = _counts[section];
            int i = counts.FindIndex(c => c.What == what);
            if (i < 0)
                counts.Add((what, 1));
            else
                counts[i] = (what, counts[i].Count + 1);
        }

        // What one line tells: the commander (section) and the kind of decision, none for a line of the mod's that isn't the battle AI's
        // and isn't a warning. Pure (the tests feed it the orders' own Describe).
        public static List<(string Section, string What)> Classify(AiLogLevel level, string text)
        {
            var found = new List<(string, string)>();
            if (string.IsNullOrEmpty(text))
                return found;
            if (!text.StartsWith(Prefix, StringComparison.Ordinal))
            {
                if (level == AiLogLevel.Error)
                    found.Add((Problems, "errors logged"));
                else if (level == AiLogLevel.Warning)
                    found.Add((Problems, "other warnings"));
                return found;
            }
            string body = Body(text);
            if (level != AiLogLevel.Info)
            {
                found.Add((Problems, body.Contains("the game's own") || body.Contains("classic") || body.Contains("missing")
                    ? "commanders handed back to the game" : level == AiLogLevel.Error ? "errors logged" : "other warnings"));
                return found;
            }
            // Orders the game did not take (each lever's own note on the line).
            if (body.Contains("; the deck refused it") || body.Contains("; the game launched none") || body.Contains("the game took no attack order")
                || body.Contains("; none could take the order now") || body.Contains("; not made: ") || body.Contains("defensive turn not taken")
                || body.Contains(" not sent home yet: ") || Regex.IsMatch(body, @" not back to .+ yet: "))
                found.Add((Problems, "orders the game did not take (tried again)"));

            if (body.StartsWith("ASW: ", StringComparison.Ordinal) || body.StartsWith("the ASW commander has", StringComparison.Ordinal))
                found.Add((Asw, AswKind(body)));
            else if (body.StartsWith("the submarine commander runs", StringComparison.Ordinal))
                found.Add((Subs, "boats taken by the commander"));
            else if (body.Contains("(submarine, ") && body.Contains(" -> "))
                found.Add((Subs, "postures changed"));
            else if (Torpedo.IsMatch(body))
                found.Add((Subs, body.Contains("; not fired") ? "torpedo shots held" : "torpedo shots fired"));
            else if (body.Contains(", sprint ") && body.Contains("in contact telegraph"))
                found.Add((Subs, "helm orders (way, sprint and drift)"));
            else if (body.Contains("no deep way for it") || body.Contains("'s way waits till it is free"))
                found.Add((Subs, "ways waiting or refused"));
            else if (body.StartsWith("salvo ", StringComparison.Ordinal) || body.Contains("salvos settled not yet fired withdrawn")
                     || body.Contains("of its salvos not yet fired withdrawn") || body.StartsWith("gives up massing", StringComparison.Ordinal))
                found.Add((Salvos, SalvoKind(body)));
            else if (body.StartsWith("the air commander runs", StringComparison.Ordinal))
                found.Add((Air, "decks taken by the commander"));
            else if (body.StartsWith("air: ", StringComparison.Ordinal))
                found.AddRange(AirKinds(body.Substring(5)));
            else if (body.StartsWith("deck plan: ", StringComparison.Ordinal))
                found.Add((Decks, "deck plans"));
            else if (body.StartsWith("side plan: ", StringComparison.Ordinal))
                found.Add((Plan, PlanKind(body)));
            else if (body.Contains(": stations on the threat axis: "))
                found.Add((Plan, "escorts stationed on the threat axis"));
            else if (body.Contains(": formation stations given back ("))
                found.Add((Plan, "formation stations given back"));
            else
                found.AddRange(SurfaceKinds(body));
            return found;
        }

        // ((Package H) RoleOrder's and PairOrder's lines.)
        private static string PlanKind(string body) =>
            body.Contains(" concentrate at ") ? "pairs formed"
            : body.Contains(" joined: they sail in company") ? "pairs joined"
            : Regex.IsMatch(body, @" and .+ part \(") ? "pairs parted"
            : body.Contains(": main effort (was ") ? "main efforts named"
            : body.Contains(": support (was ") ? "supports"
            : body.Contains(": screen (was ") ? "screens"
            : body.Contains(": decoy (was ") ? "decoys"
            : body.Contains(": reserve (was ") ? "reserves"
            : body.Contains(": no role (was ") ? "roles ended"
            : "other side plan lines";

        private static string AswKind(string body) =>
            body.StartsWith("the ASW commander has", StringComparison.Ordinal) ? "decks taken by the commander"
            : Regex.IsMatch(body, @"^ASW: hunt \d+ \(") ? "hunts started"
            : Regex.IsMatch(body, @"^ASW: hunt \d+ on .+ over") ? "hunts over (given up or done)"
            : Regex.IsMatch(body, @"^ASW: hunt \d+: its datum is now") ? "hunts moved onto a live contact"
            : body.Contains(" not hunted: already ") ? "contacts not hunted (hunts at their most)"
            : body.Contains(" launched from ") && body.Contains(" for hunt ") ? "aircraft launched for hunts"
            : body.Contains(" pulled into hunt ") ? "searchers pulled into hunts"
            : body.Contains(" sonobuoys ") || body.Contains(" dips ") || body.Contains(" orbits round ") ? "search patterns given"
            : body.Contains(" attacks the submarine ") ? "attacks on a submarine"
            : body.Contains(" sees a torpedo ") ? "torpedo datums"
            : body.Contains(" home (") || body.Contains("sent home") ? "aircraft sent home"
            : "other ASW notes";

        private static string SalvoKind(string body) =>
            SalvoPlanned.IsMatch(body) ? "salvos planned"
            : SalvoFired.IsMatch(body) ? "shots fired"
            : body.Contains(" holds its part") ? "parts held back"
            : body.Contains(" not fired") ? "salvos not fired"
            : body.Contains("not yet fired withdrawn") ? "rounds withdrawn"
            : body.StartsWith("gives up massing", StringComparison.Ordinal) ? "massing given up"
            : "other salvo notes";

        private static IEnumerable<(string, string)> AirKinds(string air)
        {
            Match launch = DeckLaunch.Match(air);
            if (launch.Success)
            {
                yield return (Decks, $"{launch.Groups[1].Value} launches");
                if (launch.Groups[2].Success)
                    yield return (Decks, "reliefs on station");
                yield break;
            }
            yield return air.StartsWith("deck plan: ", StringComparison.Ordinal) ? (Decks, "deck plans")
                : air.Contains(" readies ") && air.Contains(" on deck alert") ? (Decks, "alert aircraft readied")
                : air.Contains(" scrambles ") ? (Decks, "scrambles")
                : air.Contains(" stands down ") || air.Contains("on deck alert stood down") ? (Decks, "alerts stood down")
                : air.Contains(" keeps readied ") ? (Decks, "deck readiness set")
                : Regex.IsMatch(air, @"^scout .+ backs off") ? (Decks, "scouts backing off from fighters")
                : Regex.IsMatch(air, @"^scout .+ goes back") ? (Decks, "scouts back to their orbit")
                : air.Contains(") sent home (") ? (Decks, "aircraft recalled")
                : air.Contains("no deck in the battle holds a scout") ? (Decks, "spotters not replaced")
                : air.Contains(": no aircraft able to fly its ") ? (Decks, "stations short of aircraft")
                : air.Contains("has no home deck left") ? (Decks, "aircraft with no deck left")
                : StrikeLaunched.IsMatch(air) ? (Air, "strikes launched")
                : air.Contains(" called back (") ? (Air, "strikes called back")
                : air.Contains(": CAP ") ? (Air, "CAP stations set")
                : air.Contains(" fighter(s) of pair ") || air.Contains(" escort(s) of pair ") ? (Air, "intercepts")
                : air.Contains(" let go of its target") ? (Air, "intercepts released")
                : air.Contains(" to take a spotter's orbit") ? (Air, "spotters sent")
                : air.Contains(" to search, bearing ") ? (Air, "searches sent")
                : air.Contains(" has flown its search") ? (Air, "searches flown")
                : air.Contains(" escort(s) sent home") || air.Contains(" escort(s) to ") ? (Air, "strike escorts ordered")
                : air.Contains(": waits to strike ") ? (Air, "strikes waiting (spotter, package)")
                : air.Contains(": no aircraft able to search") ? (Air, "searches short of aircraft")
                : air.Contains("a strike of the game's own") ? (Air, "strikes of the game's own seen")
                : (Air, "other air notes");
        }

        private static IEnumerable<(string, string)> SurfaceKinds(string body)
        {
            if (body.StartsWith("the new commander drives", StringComparison.Ordinal))
                yield return (Surface, "groups taken by the commander");
            else if (body.Contains("'s helm is the commander's"))
                yield return (Surface, "helms taken (groups and boats)");
            else if (body.Contains(" missiles coming from "))
                yield return (Surface, "defensive turns");
            else if (body.Contains("lets go of its defensive course"))
                yield return (Surface, "defensive turns released");
            else if (body.Contains(" as its radiating picket"))
                yield return (Surface, "decoy pickets out");
            else if (body.Contains("no longer a decoy"))
                yield return (Surface, "decoy pickets back");
            // ((Package I) Campaign value and damaged ships: Detachments, CampaignValue.)
            else if (body.Contains(" sent home ") && body.Contains(" at telegraph "))
                yield return (Surface, "damaged ships sent home (ordered)");
            else if (body.Contains("'s formation") && body.Contains(", home on "))
                yield return (Surface, "damaged ships out of their formations");
            else if (body.Contains(" back to its group (") || body.Contains("formation, on its station"))
                yield return (Surface, "escorts back to their group");
            else if (body.Contains(": no deep way home for "))
                yield return (Surface, "damaged ships with no deep way home (tried again)");
            else if (body.Contains("stays with its group"))
                yield return (Surface, "damaged ships kept with their group");
            else if (body.Contains(": its thresholds x") || body.Contains(": its thresholds its doctrine's again"))
                yield return (Surface, "thresholds weighed by campaign value");
            else if (body.Contains(": withdraws at telegraph"))
                yield return (Surface, "withdrawals");
            else if (Posture.IsMatch(body))
                yield return (Surface, "postures changed");
            else if (body.Contains(": back to its "))
                yield return (Surface, "back to their plan");
            else if (Move.IsMatch(body))
                yield return (Surface, "moves");
            else if (body.Contains(": course ") && body.Contains(" at telegraph "))
                yield return (Surface, "course changes");
            else if (body.Contains(": telegraph "))
                yield return (Surface, "speed changes");
            else if (body.Contains(": radars "))
                yield return (Surface, "emission changes");
            else if (body.Contains(": active sonars "))
                yield return (Surface, "sonar changes");
            // ((Package L3) Slow looks timed, and a group's lead taken back from an aircraft.)
            else if (body.StartsWith("perf: ", StringComparison.Ordinal))
                yield return (Other, "slow looks timed (perf)");
            else if (body.Contains("(an aircraft at the head of a surface group)") || body.Contains("the game would have handed it the group's lead"))
                yield return (Other, "a group's lead kept or taken back from an aircraft");
            else if (!body.Contains("defensive turn not taken"))
                yield return (Other, "other lines");
            if (body.Contains("; it waits till its leader is free"))
                yield return (Surface, "orders waiting on a busy leader");
        }

        // The tally as the report shows it: each commander's heading (its lines) and its counts, then what sizes the salvos and strikes had.
        public List<(string Heading, List<string> Lines)> Summary()
        {
            var sections = new List<(string, List<string>)>();
            foreach (string section in Sections)
            {
                List<(string What, int Count)> counts = _counts[section];
                var lines = counts.Select(c => $"{c.What}: {c.Count}").ToList();
                if (section == Salvos && _salvoSizes.Count > 0)
                    lines.Add($"sizes {_salvoSizes.Min()}-{_salvoSizes.Max()} missiles (mean {_salvoSizes.Average():0.0}), planned arrival spread {_spreads.Min():0.0}-{_spreads.Max():0.0} min; {MissilesFired} missiles fired in their shots");
                if (section == Air && _strikeSizes.Count > 0)
                    lines.Add($"strike sizes {_strikeSizes.Min()}-{_strikeSizes.Max()} aircraft (mean {_strikeSizes.Average():0.0})");
                if (section == Problems && _problems.Count > 0)
                    lines.AddRange(_problems.Select(p => $"  {p}"));
                if (lines.Count == 0)
                {
                    if (section == Other || section == Problems)
                        continue;
                    lines.Add("no decisions logged");
                }
                sections.Add(($"{section}: {LinesOf(section)} line{(LinesOf(section) == 1 ? "" : "s")}", lines));
            }
            return sections;
        }
    }

    // The report of a Battle AI test: its heading lines (the scenario, how it was set up, how it ended), the tally, the last lines, and the
    // file the whole log went to (or why it couldn't be written). Built by the Game layer (AiTestBattles) once the test is over.
    internal sealed class AiTestReport
    {
        public string Title;
        // (0.25.0, the battle AI's first test) What makes the test not a test of the battle AI, first and prominent: the battle ran the
        // classic AI, or parts of the battle AI were handed back to the game's own in it. Empty: the battle AI ran throughout.
        public readonly List<string> Alerts = new List<string>();
        public readonly List<string> Header = new List<string>();
        public List<(string Heading, List<string> Lines)> Sections = new List<(string, List<string>)>();
        public List<string> Last = new List<string>();
        public string FilePath, FileProblem;
        // The campaign it was fought in (its definition's id): shown on that campaign's map only.
        public string CampaignId;

        public static AiTestReport Of(string title, IEnumerable<string> header, AiTestLog log)
        {
            var report = new AiTestReport { Title = title, Sections = log.Summary(), Last = log.Last.ToList() };
            if (log.RanClassic)
                report.Alerts.Add($"This battle ran the CLASSIC AI: {log.ClassicWhy ?? "the battle AI did not command it (see the log)"}. Nothing below tests the battle AI.");
            foreach (string part in log.HandedBack)
                report.Alerts.Add($"The battle AI FELL BACK in this battle: {part}, handed back to the game's own AI from then on.");
            report.Header.AddRange(header);
            report.Header.Add($"{log.BattleAiLines} Battle AI lines, {log.Warnings} warnings, {log.Errors} errors in {log.Lines.Count + log.Dropped} lines of the mod's log"
                              + (log.Dropped > 0 ? $" ({log.Dropped} past the first {AiTestLog.KeptLines} not kept)" : ""));
            return report;
        }

        // The report's file: the heading, the tally, then every line of the mod's log kept during the test.
        public string FileText(AiTestLog log)
        {
            var text = new StringBuilder();
            text.AppendLine(Title);
            foreach (string line in Alerts)
                text.AppendLine($"!!! {line}");
            foreach (string line in Header)
                text.AppendLine(line);
            text.AppendLine();
            foreach (var (heading, lines) in Sections)
            {
                text.AppendLine(heading);
                foreach (string line in lines)
                    text.AppendLine($"  {line}");
            }
            text.AppendLine();
            text.AppendLine("The mod's log during the test:");
            foreach (string line in log.Lines)
                text.AppendLine(line);
            if (log.Dropped > 0)
                text.AppendLine($"({log.Dropped} more lines not kept)");
            return text.ToString();
        }
    }
}
