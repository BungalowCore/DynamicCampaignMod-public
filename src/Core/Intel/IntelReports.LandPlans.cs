using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Front AI FA7) Warnings of the enemy's land offensives, for the player's side, in the pattern of the
    // landing warnings. At each report's hour every enemy plan standing (a front's pincer, else its objective: as the front fights them; breakouts are never told of) is weighed once a campaign day
    // by a seeded roll (LandPlanChance), at a seeded hour of the day per front. One learnt is a report graded as any other (DrawGrade), wrong at its band's WrongByBand: then it names another place of ours
    // within the enemy's reach, shaped as a real plan of its kind (WrongPlan), and its arrows point there. NO WORDING DEPENDS ON WHETHER IT IS WRONG; an objective's start is the enemy's line nearest the
    // place it names, right or wrong. What the arrow draws is written once, here, into SideReports.LandPlans (a LandPlanMark): from then on neither a change of the real plan nor the line's moving touches it, and
    // only a new report naming the same place on the same front (the same kind) moves it, restarting its age (LandPlanHours). Costs a walk of a plan's front's cells, once a game day a plan at most.
    internal sealed partial class IntelReports
    {
        // (The reports' land war; null without one: nothing here. Set by CampaignSim.)
        public LandFronts Fronts;

        // ((In the landing warnings' range) The chance a standing plan is learnt of, each day it stands; how long an arrow lasts after its last report (48 h).)
        public static double LandPlanChance = 0.5;
        public const double LandPlanHours = 48;
        // (The tests) Weighed at the first look of the day, whatever its front's seeded hour.
        internal static bool LandPlanAtOnce;
        // (A wrong report's place: at least this far (nm) from the real one; a wrong pincer's neck: the line wrapping our ground over this many of its cells, the way round this many times the way across; a wrong
        // objective's score raised to this power as its weight; how wide a neck can be and still be crossed by a corridor (nm), so that a window doesn't run round two bulges.)
        public const double LandWrongFarNm = 30, LandWrongBulgeRatio = 1.4, LandWrongScorePower = 2, LandWrongNeckNm = 80;
        public const int WrongTries = 12, LandWrongBulgeCells = 5;
        // ((1.0.1 package 5) A wrong objective's arrow at most this much (nm) longer than the real one's would be from the same line: see
        // WrongObjective.)
        public const double LandWrongDeeperNm = 20;
        // (How long the report says it will take: this many km of advance a day, 12 h at least.)
        public const double LandReportKmPerDay = 25, LandReportHoursLeast = 12;

        // (Each report's hour, the player's side) See the comment above.
        internal void LandPlanWarnings(string side, string about)
        {
            SideReports book = Book.Of(side);
            if (book.LandPlans.RemoveAll(m => (_state.Now - m.Confirmed).TotalHours >= LandPlanHours) > 0)
                Book.Revision++;
            LandFronts war = Fronts;
            if (war?.On != true)
                return;
            foreach (string old in book.LandPlansWeighed.Where(w => (_state.Now - w.Value).TotalDays > 2).Select(w => w.Key).ToList())
                book.LandPlansWeighed.Remove(old);
            byte enemy = (byte)war.SideIndex(about);
            foreach (LandFrontState front in _state.Fronts.Fronts)
            {
                if (!front.Sides.TryGetValue(about, out FrontSideState standing) || war.Key(front.Id) is not LandFronts.FrontKey key)
                    continue;
                if (standing.Pincer != null)
                {
                    if (standing.Pincer.Count > 0 && war.Map.Cell(standing.Pincer[standing.Pincer.Count / 2]) is LandCell middle && Weigh(book, side, key, LandPlanKind.Pincer, middle, out string weigh)
                        && LandPlans.PincerArms(war, standing.Pincer, enemy, out LandCell neck) is List<LandPlanArm> arms)
                        LandPlanStage(side, about, war, key, LandPlanKind.Pincer, weigh, neck, arms);
                }
                else if (war.Map.Cell(standing.Objective) is LandCell target && war.Owner[target.Index] != enemy && Weigh(book, side, key, LandPlanKind.Objective, target, out string weigh)
                         && LandPlans.ObjectiveArms(war, LandPlans.LineCells(war, key, enemy), target) is List<LandPlanArm> arms)
                    LandPlanStage(side, about, war, key, LandPlanKind.Objective, weigh, target, arms);
            }
        }

        // A plan's roll for the day, once a day ((performance) before anything of its arrows is worked out), not before its front's seeded hour of that day (else, a fog tell: on the day's first tick
        // every report came in one lump and a report at any other hour told of a plan just made): true when it is learnt of.
        private bool Weigh(SideReports book, string side, LandFronts.FrontKey key, LandPlanKind kind, LandCell real, out string weigh)
        {
            double hours = (_state.Now - _state.Definition.start).TotalHours;
            long day = (long)Math.Floor(hours / 24);
            weigh = $"{key.Id}/{kind}/{real.Id}/{day}";
            if (book.LandPlansWeighed.ContainsKey(weigh) || !LandPlanAtOnce && hours - day * 24 < Math.Floor(Roll($"{side}/landplan/hour/{key.Id}/{day}") * 24))
                return false;
            book.LandPlansWeighed[weigh] = _state.Now;
            return Roll($"{side}/landplan/{weigh}") < LandPlanChance;
        }

        // One plan learnt of: its report and its arrows. `aim`: the cell they end on (for a right report also what it is known by, if not the corridor's middle: `weigh`).
        private void LandPlanStage(string side, string about, LandFronts war, LandFronts.FrontKey key, LandPlanKind kind, string weigh, LandCell aim, List<LandPlanArm> arms)
        {
            SideReports book = Book.Of(side);
            Random rng = Rng($"{side}/landplan/{weigh}/content");
            var (reliability, credibility) = DrawGrade(rng);
            var report = new IntelReport
            {
                SideId = side, AboutSideId = about, At = _state.Now, Reliability = reliability, Credibility = credibility, Source = rng.NextDouble() < 0.5 ? "SIGINT" : "HUMINT",
                Kind = ReportKind.LandOffensive, LandPlan = kind,
            };
            report.Wrong = rng.NextDouble() < WrongByBand[report.Band];
            report.Vague = report.Band >= 3 && rng.NextDouble() < VagueShare;
            LandCell shown = aim;
            if (report.Wrong)
            {
                (shown, arms, kind) = WrongPlan(side, war, key, kind, about, aim, weigh.Substring(0, weigh.LastIndexOf('/')));
                if (shown == null)
                    return;
                report.LandPlan = kind;
            }
            // (Known by what it draws, right or wrong: a right pincer's head moved by an arm's advance is a new arrow, not the same one's head moving, which a wrong one's never would.)
            string place = LandPlans.PlaceOf(_state, war, shown), plot = $"{key.Id}/{kind}/{shown.Id}", words = SourceWords(report.Source);
            double nm = arms.Max(a => GeoPoint.DistanceNm(a.From, a.To));
            double hours = Math.Max(LandReportHoursLeast, nm * 1.852 / LandReportKmPerDay * 24 * (1 + (rng.NextDouble() - 0.5) * 0.3 * (1 + report.Band)));
            report.Place = place;
            report.PlotKey = plot;
            report.Area = shown.Centre;
            report.Notice = reliability <= 1 && credibility <= 2;
            report.Text = LandPlanText(_state.Definition, words, kind, place, hours, report.Vague);
            Keep(report);
            LandPlanMark mark = book.LandPlans.Find(m => m.Key == plot);
            if (mark == null)
                book.LandPlans.Add(mark = new LandPlanMark { Key = plot, FrontId = key.Id, Kind = kind, First = report.At });
            mark.Place = place;
            mark.Origin = LandPlans.PlaceAt(_state, war, arms[0].From);
            mark.Target = shown.Centre;
            mark.Confirmed = report.At;
            mark.ReportId = report.Id;
            mark.Reliability = reliability;
            mark.Credibility = credibility;
            mark.Source = report.Source;
            mark.Text = report.Text;
            mark.Arms.Clear();
            mark.Arms.AddRange(arms);
        }

        // (One wording, right or wrong.)
        // ((The Texts window) Its sentence the campaign's own or the mod's, Intel/IntelTexts.)
        private static string LandPlanText(Data.CampaignDefinition definition, string words, LandPlanKind kind, string place, double hours, bool vague)
        {
            string key = kind == LandPlanKind.Pincer ? vague ? "ashorePincerVague" : "ashorePincer" : vague ? "ashoreOffensiveVague" : "ashoreOffensive";
            return $"{words}: {IntelTexts.Say(definition, IntelTexts.Prefix + key, ("place", place), ("when", When(hours)))}";
        }

        // ((A wrong report points the arrow at a different, plausible place) Where a wrong report puts it: a place of ours away from the real one and not known by its name, chosen as a real plan of
        // that kind is, so that the map doesn't give it away (as measured: wrong pincers on a city 299 times in 300; wrong objectives far deeper than any real one, and on ground a counter-attacking front
        // could not be going for). The candidates are ranked by a roll kept for GuessKeepDays, not drawn afresh: a deception repeats for some days, and a second wrong report in them confirms the first's arrow.
        // A wrong pincer with no place where his line visibly wraps our ground becomes a wrong objective, one arrow, plausible anywhere: its report's odds hold. Nulls: none to name, no report.
        private (LandCell Place, List<LandPlanArm> Arms, LandPlanKind Kind) WrongPlan(string side, LandFronts war, LandFronts.FrontKey key, LandPlanKind kind, string about, LandCell real, string known)
        {
            byte enemy = (byte)war.SideIndex(about);
            string realName = LandPlans.PlaceOf(_state, war, real);
            long period = (long)Math.Floor((_state.Now - _state.Definition.start).TotalDays / GuessKeepDays);
            double Rank(string what) => Roll($"{side}/landplan/wrong/{known}/{period}/{what}");
            bool Fits(LandCell cell) => GeoPoint.DistanceNm(cell.Centre, real.Centre) >= LandWrongFarNm && LandPlans.PlaceOf(_state, war, cell) != realName;
            List<int> line = LandPlans.LineCells(war, key, enemy);
            bool ownGround = war.Battle.OwnGroundOnly(key, about);
            if (kind == LandPlanKind.Pincer)
            {
                var (neck, arms) = WrongPincer(war, key, enemy, line, ownGround, Rank, Fits);
                if (neck != null)
                    return (neck, arms, LandPlanKind.Pincer);
            }
            // ((1.0.1 package 5) No deeper than the real one's arrow from the same line (LandWrongFarNm at least, the nearest a wrong place may be to it) by more than LandWrongDeeperNm: WrongObjective.)
            double realDepth = LandPlans.ObjectiveArms(war, line, real) is List<LandPlanArm> realArms && realArms.Count > 0
                ? GeoPoint.DistanceNm(realArms[0].From, realArms[0].To) : double.MaxValue;
            var (place, one) = WrongObjective(war, key, enemy, line, ownGround, Rank, Fits, Math.Max(realDepth, LandWrongFarNm) + LandWrongDeeperNm);
            return (place, one, LandPlanKind.Objective);
        }

        // As a front picks one (LandBattle.PickObjective): over the ground it may go for, within ObjectiveReachCost by the way there, worth having, the likelier the better its ObjectiveScore: the higher of a seeded
        // roll to the power 1 / weight comes first (a weighted draw kept for the period, whatever else joins the pool). A real one is the best of all, so its score counts for more than in proportion.
        // ((1.0.1 package 5, LandPlanReportTests.AWrongObjectiveIsAsDeepAsARightOne, failing since a1017a0e, divisions advance into unopposed
        // ground) Its arrow no longer than `deepestNm` (the real one's from the same line, LandWrongFarNm at least so that a real one next to
        // the line leaves a few places to name, plus LandWrongDeeperNm): with the war now mobile a
        // beaten-back front's line shrinks (Korea's North to a dozen cells), the valuable places in reach beyond LandWrongFarNm of the real
        // one lie far behind ours, and a wrong arrow 77-90 nm deep against real ones of 13-22 gave the deception away by its depth alone,
        // the tell first measured.)
        private static (LandCell Place, List<LandPlanArm> Arms) WrongObjective(LandFronts war, LandFronts.FrontKey key, byte enemy, List<int> line, bool ownGround, Func<string, double> rank, Func<LandCell, bool> fits,
                                                                               double deepestNm = double.MaxValue)
        {
            var pool = new List<(double Rank, LandCell Cell)>();
            foreach (var (i, cost) in war.Battle.ObjectiveReach(key, enemy, line, ownGround))
            {
                double value = war.Battle.ValueFromState(i);
                if (value > 0)
                    pool.Add((Math.Pow(rank(war.Map.Cells[i].Id), 1 / Math.Pow(LandBattle.ObjectiveScore(value, cost), LandWrongScorePower)), war.Map.Cells[i]));
            }
            foreach (var (_, cell) in pool.OrderByDescending(p => p.Rank).ThenBy(p => p.Cell.Index).Take(WrongTries))
                if (fits(cell) && LandPlans.ObjectiveArms(war, line, cell) is List<LandPlanArm> arms
                    && (arms.Count == 0 || GeoPoint.DistanceNm(arms[0].From, arms[0].To) <= deepestNm))
                    return (cell, arms);
            return (null, null);
        }

        // A neck, as a real pincer's: a corridor of PincerMaxCorridor cells at most, across a place where his line wraps our ground (a looser search than a front's own, LandWrongBulgeCells and LandWrongBulgeRatio, for a
        // real one's bulge is excluded, being the real place, and a front rarely has a second); over the ground it may go for; its arms made as a real one's (LandPlans.PincerArms). Nulls: none.
        private static (LandCell Place, List<LandPlanArm> Arms) WrongPincer(LandFronts war, LandFronts.FrontKey key, byte enemy, List<int> line, bool ownGround, Func<string, double> rank, Func<LandCell, bool> fits)
        {
            var necks = new List<(double Rank, List<string> Corridor)>();
            foreach (List<int> stretch in FrontSectors.Stretches(line, i => war.Next[i]))
                foreach (var (a, b) in war.Battle.Bulges(stretch, enemy, LandWrongBulgeCells, LandWrongBulgeRatio, LandWrongNeckNm, overlapping: true))
                    if (LandPlans.AcrossNeck(war, key, enemy, stretch[a], stretch[b], ownGround) is List<string> corridor)
                        necks.Add((rank(corridor[corridor.Count / 2]), corridor));
            foreach (var (_, corridor) in necks.OrderBy(n => n.Rank).ThenBy(n => n.Corridor[0], StringComparer.Ordinal))
                if (LandPlans.PincerArms(war, corridor, enemy, out LandCell neck) is List<LandPlanArm> arms && fits(neck))
                    return (neck, arms);
            return (null, null);
        }
    }
}
