using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P5, package B, B1-B6) The decision on the plan: when the surprise submarine of package A comes.
    // - When and for whom (B1): at each plan of a side the game master runs for after its takeover (Rhythm.RunsFor, Rhythm.Paced), once per plan
    //   minute (RhythmState.HiddenSubThrough), after the commander's plan (CampaignAI.Update). Never for the player's commanders, the allied AI,
    //   the tutorial or before the takeover; nothing between plans.
    // - His task forces that can meet one (B2, Refused): surface groups of his under way (landing forces anywhere), not in a
    //   fight nor within the hour after one, in Career his own command's only, never one an automatic commander of his runs, not in
    //   Back's quiet, none P4 has a move on, not within
    //   Rhythm.SubmarineSeamDays of P4's submarine ahead, in submarine waters (B3, WatersAt: near the side's naval bases, the straits the map names,
    //   his lanes).
    // - The day's roll (B4): for each such task force, once a game day, while the side's FleetGapDays do not run: Pace.HiddenSub (Easy 1 in 6,
    //   Normal 1 in 4, Hard 1 in 3), seeded by the game, the side, its lead hull and the day, the hour it is due drawn between now and the day's
    //   last plan (half an hour before midnight); saved hit or not.
    // - The meeting (B5): none while one is due or a boat is in its contact, or one was met within FleetGapDays (rolling, never a calendar week).
    //   Else the due hit of today whose task force still qualifies, a landing force first, then the earliest due, then the lowest
    //   lead hull, draws its boat (B6, Boats) and is decided. A landing force's hit of the day, due later or not, holds the other groups' hits of
    //   that day ("a landing first") until it is met or lapses (a due one it can't meet lapses at once while another's is due already and waits); the hit is then
    //   decided (Due): package A's Place makes it at the next Contacts step. A hit not met by midnight lapses ("lapsed", the last gate kept in
    //   Held).
    internal sealed partial class HiddenSubs
    {
        // ((Rule 6) Submarine waters: within BaseWatersNm of the side's naval bases, within StraitWatersNm of a strait the map names, within
        // Lanes.CorridorNm of his lanes. (Rule 8) A strait farther than FarStraitNm (great circle) from the side's nearest naval base
        // gets a nuclear boat. Two boats TwoBoatsShare of the time.)
        public const double BaseWatersNm = 300, StraitWatersNm = 50, FarStraitNm = 1000, TwoBoatsShare = 0.25;
        public const string BaseWaters = "base", StraitWaters = "strait", LaneWaters = "lane";

        // (The tests' check that nothing of it runs between plans.)
        public int Runs { get; private set; }

        // (CampaignSim's supply lanes: his lanes' waters.)
        internal Lanes Lanes { get; set; }
        private List<(GeoPoint A, GeoPoint B)> _straits;

        // The waters a place is in: its kind and, in a strait, the great-circle distance to the side's nearest naval base.
        internal readonly struct Waters
        {
            public readonly string Kind;
            public readonly double StraitNm;

            public Waters(string kind, double straitNm)
            {
                Kind = kind;
                StraitNm = straitNm;
            }
        }

        // --- When and for whom (B1) --------------------------------------------------------------------------------------------------

        public void Run(string sideId, SideAiState ai)
        {
            if (ai == null || !Rhythm.RunsFor(_state, sideId) || !Rhythm.Paced(_state))
                return;
            RhythmState r = ai.Rhythm;
            if (r.HiddenSubThrough != default && r.HiddenSubThrough >= _state.Now)
                return;
            r.HiddenSubThrough = _state.Now;
            Runs++;
            DateTime today = _state.Now.Date;
            // (A hit of an earlier day never met: lapsed, its last gate kept.)
            foreach (HiddenSub h in r.HiddenSubs)
                if (h.Hit && h.MetAt == default && h.DecidedAt == default && h.Why == null && h.Day < today)
                    h.Why = "lapsed";
            bool gap = GapRuns(r);
            if (!gap)
                Roll(sideId, ai, today);
            Meet(sideId, ai, today, gap);
        }

        // ((One a week at most) Whether the side's FleetGapDays since its last met boat still run: rolling, by its met
        // records (kept that long, Forget).)
        internal bool GapRuns(RhythmState r)
        {
            foreach (HiddenSub h in r.HiddenSubs)
                if (h.MetAt != default && (_state.Now - h.MetAt).TotalDays < FleetGapDays)
                    return true;
            return false;
        }

        // --- His task forces that can meet one (B2) ----------------------------------------------------------------------------------

        // Why his task force `t` can't meet a surprise submarine of the side now (null: it can, in `waters`).
        internal string Refused(TaskForce t, SideAiState ai, out Waters waters)
        {
            waters = default;
            if (Gates(t, ai) is string why)
                return why;
            if (P4Move(ai, t))
                return "P4 move";
            if (Rhythm.SubmarineAhead(_state, ai, t))
                return "P4 submarine";
            if (!(WatersAt(ai.SideId, t.SideId, t.Position) is Waters at))
                return "out of waters";
            waters = at;
            return null;
        }

        // Refused's cheap gates, without P4's moves and the waters: also Place's, for a decided boat that waited for a free Contacts step
        // (a group merging, leaving port, made a convoy or on its last approach by then lapses).
        internal string Gates(TaskForce t, SideAiState ai)
        {
            if (t == null || t.Ships.Count == 0 || !_state.IsPlayerSide(t.SideId))
                return "gone";
            if (!t.AtSea)
                return "in port";
            if (t.Convoy != null)
                return "a convoy";
            if (t.Ships.All(h => _catalog.IsSubmarine(h.UnitIni)))
                return "submarines";
            // ((Number 2) Under way: a route, past its way out of port, not held for a merge.)
            if (t.Route.Count == 0)
                return "stopped";
            if (t.LeavingPort(_state.Now))
                return "leaving port";
            if (_state.PendingMerge is PendingMerge merge && (merge.FromId == t.Id || merge.IntoId == t.Id))
                return "merging";
            // ((A landing force is a prime target: never spared, first pick) No exception for a landing force's last approach:
            // it is struck anywhere in submarine waters, at the same chance; Meet picks it first.)
            foreach (FoughtPair pair in _state.Fought)
                if ((pair.A == t.Id || pair.B == t.Id) && pair.Until > _state.Now)
                    return "in a fight";
            // ((My calls) Career: his own command's task forces only, as Rhythm.Measure reads "mine".)
            CommandTree tree = Career.On(_state) ? _state.Command : null;
            if (tree != null && tree.HasPost && tree.PlayerNode != null && !(tree.NodeOf(t.Id) is CommandNode node && tree.Inside(node)))
                return "not his command";
            // ((Only groups the player runs) Never a group one of his automatic commanders runs (CommandTree.Automatic, as
            // CommandBattles.Commanders reads it), in Theatre Commander and in Career alike.)
            if (_state.Command is CommandTree command && command.Automatic(t.Id))
                return "an automatic commander's";
            if (Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, t.Position)))
                return "quiet";
            // ((Rework P6, D6: one surprise per task force a day) His day's surprise met already (an ambush, a timed attack, the
            // bait): the boat waits for the next day or lapses by its own rules.)
            if (Rhythm.Surprised(_state, ai, t))
                return "his day's surprise met";
            return null;
        }

        // ((My calls: "never on a task force P4 has a move on") A group waiting ahead of him (an ambush not turned, before its Until), a timed attack
        // on him, a shadow on him.)
        private bool P4Move(SideAiState ai, TaskForce his)
        {
            foreach (Ambush a in ai.Rhythm.Ambushes)
                if (a.TurnedAt == default && _state.Now < a.Until && Rhythm.Falls(a, his))
                    return true;
            if (Rhythm.AttackOn(ai, his) != null)
                return true;
            foreach (AiTask task in ai.Tasks)
                if (task is InterceptTask { Shadow: true, Homeward: false } shadow && shadow.TargetId == his.Id)
                    return true;
            return false;
        }

        // (His landing force: a group with battalions aboard (Invasions.Battalions), on a landing mission or not.)
        internal bool LandingForce(TaskForce t) => t != null && _battles?.Invasions is Invasions invasions && invasions.Battalions(t) > 0;

        // --- Submarine waters (B3) ---------------------------------------------------------------------------------------------------

        // The waters `at` is in for the game master's side `sideId` against his side `hisSide`, or null: near a naval base of the side (BaseWatersNm),
        // near a strait the map names (StraitWatersNm; with the distance to the side's nearest naval base), on his lanes (Lanes.CorridorNm).
        internal Waters? WatersAt(string sideId, string hisSide, GeoPoint at)
        {
            double baseNm = NearestNavalBase(sideId, at, null, out _);
            if (baseNm <= BaseWatersNm)
                return new Waters(BaseWaters, baseNm);
            foreach (var (a, b) in Straits())
                if (Cast.SegmentNm(at, a, b) <= StraitWatersNm)
                    return new Waters(StraitWaters, baseNm);
            if (Lanes?.Network?.Nearest(hisSide, at, Commander.HuntCorridorNm) is LaneSegment lane && lane.DistanceNm(at) <= Lanes.CorridorNm)
                return new Waters(LaneWaters, baseNm);
            return null;
        }

        // (Number 8) Every strait the map names (mod/map_names, read once): its curve's points joined by straight lines. No names file: none.
        private List<(GeoPoint A, GeoPoint B)> Straits()
        {
            if (_straits != null)
                return _straits;
            _straits = new List<(GeoPoint, GeoPoint)>();
            MapNamesDefinition names;
            try
            {
                names = MapNamesDefinition.For(_state.Definition);
            }
            catch (Exception)
            {
                names = null;
            }
            foreach (MapName name in names?.names ?? new List<MapName>())
                if (name.kind == "strait")
                    for (int i = 1; i < name.curve.Count; i++)
                        _straits.Add((new GeoPoint(name.curve[i - 1][0], name.curve[i - 1][1]), new GeoPoint(name.curve[i][0], name.curve[i][1])));
            return _straits;
        }

        // The side's naval base (owned now) nearest `at`, of `nation` if given: its distance (great circle; MaxValue: none) and the base.
        private double NearestNavalBase(string sideId, GeoPoint at, string nation, out BaseDefinition nearest)
        {
            nearest = null;
            double best = double.MaxValue;
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (b.kind != BaseKind.NavalBase || _state.OwnerOf(b.id) != sideId || nation != null && b.nation != nation)
                    continue;
                double nm = GeoPoint.DistanceNm(at, _state.Position(b));
                if (nm < best)
                    (best, nearest) = (nm, b);
            }
            return best;
        }

        // --- The day's roll (B4) -----------------------------------------------------------------------------------------------------

        private void Roll(string sideId, SideAiState ai, DateTime today)
        {
            RhythmState r = ai.Rhythm;
            double share = Rhythm.Of(_state).HiddenSub;
            foreach (TaskForce his in _state.TaskForces)
            {
                if (!_state.IsPlayerSide(his.SideId) || his.Ships.Count == 0 || RolledToday(r, his, today) || Refused(his, ai, out _) != null)
                    continue;
                HiddenSub record = RecordFor(_state, his, 0, 0, Enumerable.Empty<string>(), null, null);
                // ((1.0.1 package 7: the surprise subs untouched, already rare) No far-sea factor here: the day's chance is
                // the difficulty's wherever his task force is.)
                record.Hit = DayRoll(_state, sideId, record.LeadHullId, share, out record.DueAt);
                r.HiddenSubs.Add(record);
            }
        }

        // (B4) The day's roll for his task force led by `leadHullId`, seeded by the game, the side, the lead hull and the day: a hit `share` of
        // the time; a hit's hour due drawn evenly from now to midnight (to the minute). (Up to the day's last plan, a plan's
        // length before midnight, so a plan of its day always comes at or after it (one due later could never be decided and always lapsed);
        // rolled after that: due now.)
        internal static bool DayRoll(CampaignState state, string sideId, int leadHullId, double share, out DateTime dueAt)
        {
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:hiddensub:{leadHullId}:{state.Now:yyyyMMdd}"));
            bool hit = rng.NextDouble() < share;
            double minutes = Math.Max(0, (state.Now.Date.AddDays(1).AddHours(-CampaignAI.PlanEveryHours) - state.Now).TotalMinutes);
            dueAt = hit ? state.Now.AddMinutes(Math.Floor(minutes * rng.NextDouble())) : default;
            return hit;
        }

        private static bool RolledToday(RhythmState r, TaskForce his, DateTime today)
        {
            foreach (HiddenSub h in r.HiddenSubs)
                if (h.Day == today && h.Falls(his))
                    return true;
            return false;
        }

        // --- The meeting (B5) --------------------------------------------------------------------------------------------------------

        private void Meet(string sideId, SideAiState ai, DateTime today, bool gap)
        {
            RhythmState r = ai.Rhythm;
            string held = r.HiddenSubDue != null || r.HiddenSubGroup != 0 ? "another due" : gap ? "fleet gap" : null;
            // ((Never spared, first pick) A landing force first (battalions aboard), then the earliest due, then the lowest lead hull.)
            bool Open(HiddenSub h) => h.Hit && h.Day == today && h.MetAt == default && h.DecidedAt == default && h.Why == null;
            bool Landing(HiddenSub h) => LandingForce(Rhythm.Recorded(_state, h.TaskForceId, h.LeadHullId));
            // ((It goes to the landing force first on the same day) A landing force's open hit of today, due or not yet: the other
            // groups' hits of the day wait for it ("a landing first") until it is met or lapses.)
            HiddenSub LandingWaits() => LandingFirstAllDay ? r.HiddenSubs.Where(h => Open(h) && Landing(h)).OrderBy(h => h.DueAt).ThenBy(h => h.LeadHullId).FirstOrDefault() : null;
            foreach (HiddenSub due in r.HiddenSubs.Where(h => Open(h) && h.DueAt <= _state.Now)
                         .OrderBy(h => Landing(h) ? 0 : 1).ThenBy(h => h.DueAt).ThenBy(h => h.LeadHullId).ToList())
            {
                if (held != null)
                {
                    due.Held = held;
                    continue;
                }
                if (LandingWaits() is HiddenSub first && first != due && !Landing(due))
                {
                    due.Held = "a landing first";
                    continue;
                }
                TaskForce his = Rhythm.Recorded(_state, due.TaskForceId, due.LeadHullId);
                if (Refused(his, ai, out Waters waters) is string why)
                {
                    due.Held = why;
                    // (A landing force's due hit it can't meet now lapses at once when another group's hit of the day is due already and so is
                    // really held for it, so the earliest of those may still be met that day; else (alone, or the others due later) it keeps its
                    // chance at the day's later plans as before. (Stopped at 10:00 with a carrier's hit due at 18:00, it
                    // lapsed and was never struck.))
                    if (LandingFirstAllDay && Landing(due) && r.HiddenSubs.Any(h => h != due && Open(h) && !Landing(h) && h.DueAt <= _state.Now))
                        due.Why = "lapsed";
                    continue;
                }
                if (!Draw(sideId, due, his, waters))
                {
                    due.Why = "no boat";
                    continue;
                }
                Due(_state, ai, due);
                held = "another due";
            }
        }

        // The boat drawn for `due` met by `his` in `waters`, seeded by the game, the side, his lead hull and the minute: its start (15-25 nm), its
        // turn off his heading (up to 20 deg either side), its classes (B6; a second boat TwoBoatsShare of the time), its nation and base. False:
        // no class to be had.
        internal bool Draw(string sideId, HiddenSub due, TaskForce his, Waters waters)
        {
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:hiddensub-boat:{due.LeadHullId}:{_state.Now:yyyyMMddHHmm}"));
            due.StartNm = MinStartNm + (MaxStartNm - MinStartNm) * rng.NextDouble();
            due.OffsetDeg = -MostOffsetDeg + 2 * MostOffsetDeg * rng.NextDouble();
            List<(string Unit, double Weight, string Nation)> boats = Boats(sideId, his.Position, waters);
            if (boats.Count == 0)
                return false;
            var first = Pick(boats, rng);
            due.Classes.Clear();
            due.Classes.Add(first.Unit);
            // (The second boat of the first one's navy: a two-boat group is one nation's.)
            if (rng.NextDouble() < TwoBoatsShare)
                due.Classes.Add(Pick(boats.Where(b => b.Nation == first.Nation).ToList(), rng).Unit);
            due.Nation = first.Nation;
            NearestNavalBase(sideId, his.Position, first.Nation, out BaseDefinition home);
            if (home == null)
                NearestNavalBase(sideId, his.Position, null, out home);
            due.BaseId = home?.id;
            return true;
        }

        private static (string Unit, double Weight, string Nation) Pick(List<(string Unit, double Weight, string Nation)> boats, Random rng)
        {
            double total = boats.Sum(b => b.Weight), x = rng.NextDouble() * total;
            foreach (var b in boats)
            {
                x -= b.Weight;
                if (x < 0)
                    return b;
            }
            return boats[boats.Count - 1];
        }

        // --- Which boat (B6) ---------------------------------------------------------------------------------------------------------

        // (Rule 8) The attack boats the side may send at `at` in `waters`, with their weights and nation: of the nation
        // whose naval base is nearest; a diesel near its bases and in a strait within FarStraitNm of the side's nearest naval base, a nuclear boat on
        // his lanes and in a far strait. Fall back, on his lanes and in a far strait: the nearest nation's nuclear boat, any nuclear
        // attack boat of the side, the nearest nation's diesel, any diesel of the side; near: the same nation's other kind, then a diesel of any
        // nation of the side.
        // Empty: none (the record lapses "no boat").
        internal List<(string Unit, double Weight, string Nation)> Boats(string sideId, GeoPoint at, Waters waters)
        {
            NearestNavalBase(sideId, at, null, out BaseDefinition nearest);
            var none = new List<(string, double, string)>();
            if (nearest == null)
                return none;
            string nation = nearest.nation;
            // ((An ally's nuclear boat) Out on his lanes (beyond BaseWatersNm of the side's naval bases) as in a far strait.)
            bool far = waters.Kind == LaneWaters || waters.Kind == StraitWaters && waters.StraitNm > FarStraitNm;
            bool nuclear = far;
            List<(string Unit, double Weight, string Nation, bool Nuclear)> all = AttackBoats(sideId);
            List<(string Unit, double Weight, string Nation)> Of(string n, bool nuc)
            {
                var found = new List<(string Unit, double Weight, string Nation)>();
                foreach (var b in all)
                    if (b.Nuclear == nuc && (n == null || b.Nation == n))
                    {
                        int i = found.FindIndex(f => f.Unit == b.Unit);
                        if (i < 0)
                            found.Add((b.Unit, b.Weight, b.Nation));
                        else
                            found[i] = (found[i].Unit, found[i].Weight + b.Weight, found[i].Nation);
                    }
                return found;
            }
            // ((The US and Soviet navies can be everywhere) Far out, with no nuclear boat of the nearest navy: the side's US or Soviet
            // nuclear boat before any other navy's (a British boat would be far from its home waters off Australia).)
            string superpower = SuperpowerFirst ? _state.Definition.Side(sideId)?.nations.FirstOrDefault(HomeWaters.Superpower) : null;
            IEnumerable<List<(string, double, string)>> order = far
                ? new[] { Of(nation, true), superpower != null ? Of(superpower, true) : none, Of(null, true), Of(nation, false), Of(null, false) }
                : new[] { Of(nation, nuclear), Of(nation, !nuclear), Of(null, nuclear) };
            return order.FirstOrDefault(l => l.Count > 0) ?? none;
        }

        // (A landing force's hit holds the day's other hits until it is met or lapses: off for the tests' "fails
        // with the rule off" only.)
        internal bool LandingFirstAllDay { get; set; } = true;

        // (The superpower's boat before any other's far out: off for the tests' "fails with the rule off" only.)
        internal bool SuperpowerFirst { get; set; } = true;

        // The side's attack boats by its templates of kind "submarine" (not a missile submarine's template): each slot class the catalogue knows
        // whose unit is an attack boat's ("_ss_" or "_ssn_": never "_ssg_", "_ssgn_", "_ssbn_"), its slot weight, the template's nations (each),
        // its propulsion (ShipSpec.Nuclear).
        private List<(string Unit, double Weight, string Nation, bool Nuclear)> AttackBoats(string sideId)
        {
            var boats = new List<(string, double, string, bool)>();
            foreach (GroupTemplateDefinition t in GroupTemplates.Of(_state, sideId))
            {
                if (t.kind != "submarine" || Rhythm.MissileSubmarine(t))
                    continue;
                foreach (GroupSlotDefinition slot in t.slots)
                    foreach (var c in slot.classes)
                    {
                        string unit = c.Key ?? "";
                        if (!(unit.Contains("_ss_") || unit.Contains("_ssn_")) || !(_catalog.Ship(unit) is ShipSpec spec) || !_catalog.IsSubmarine(unit))
                            continue;
                        foreach (string n in t.nations.Count > 0 ? t.nations : new List<string> { null })
                            boats.Add((unit, c.Value, n, spec.Nuclear));
                    }
            }
            return boats;
        }
    }
}
