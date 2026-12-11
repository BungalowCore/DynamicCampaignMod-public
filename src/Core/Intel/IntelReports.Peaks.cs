using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // ((Rework P7, package B, rules 2 and 3: warnings only for peaks and landings, as intelligence; hours ahead for attacks; graded, as
    // intelligence is) The game master's peaks, warned of:
    // - A WARNED peak (Peak.Warned, the difficulty's share, rolled and saved when it was planned) gets ONE report at the first report hour
    //   after it is aimed (Peak.AimedAt: Rhythm.WarnAheadHours, 12, before its due time, its region fixed from then), weighed once by the key
    //   peak/{enemy side}/{PlannedAt} in SideReports.LandingsWeighed (a put-off peak is not warned again; a reload never warns twice).
    // - An UNWARNED peak, a landing's anchored peak (Peak.FixedAt: its landing's reports cover it), F7's peak (never aimed) and a peak already
    //   begun: nothing.
    // - The report names the sea region only (its sector's player-facing name; IntelReport.Place) and its label point (IntelReport.Area,
    //   Career's check), no map circle (LandingStage 0, not a group report), no group (MoverId 0: it pins nothing). Graded by DrawGrade, wrong by
    //   WrongByBand (a NEIGHBOURING region, by water, seeded), vague by VagueShare; the hours jittered by the band as a landing's. Its words
    //   are: "Signals intercept: enemy forces are massing against our ships in the Norwegian Sea, expected within about 12 hours.";
    //   vague: "... enemy forces are believed to be massing in the Norwegian Sea."
    // Drawn from Rng("{side}/{key}/content"), outside the hourly draws, so ordinary reports keep their sequence. Costs one look at the peak an hour.
    internal sealed partial class IntelReports
    {
        private void PeakWarnings(string side, string about)
        {
            if (!_state.AiSides.TryGetValue(about, out SideAiState ai) || ai == null || !(ai.Rhythm?.Peak is Peak peak) || !peak.Warned
                || peak.AimedAt == default || peak.Begun || peak.FixedAt != default || peak.EnemyLandingKey != null || _state.Now >= peak.Due
                || _state.WarWill.TalksOpen || _state.Sectors == null)
                return;
            string key = PeakKey(about, peak);
            SortedDictionary<string, DateTime> weighed = Book.Of(side).LandingsWeighed;
            if (weighed.ContainsKey(key))
                return;
            weighed[key] = _state.Now;
            Random rng = Rng($"{side}/{key}/content");
            var (reliability, credibility) = DrawGrade(rng);
            var report = new IntelReport
            {
                SideId = side, AboutSideId = about, At = _state.Now, Reliability = reliability, Credibility = credibility, Source = rng.NextDouble() < 0.5 ? "SIGINT" : "HUMINT",
                Kind = ReportKind.Intention, Warning = WarningKind.Peak,
            };
            report.Wrong = rng.NextDouble() < WrongByBand[report.Band];
            report.Vague = report.Band >= 3 && rng.NextDouble() < VagueShare;
            // (The hours drawn before the wrong place, so a wrong report's hours are drawn as a right one's.)
            double hours = Math.Max(2, (peak.Due - _state.Now).TotalHours * (1 + (rng.NextDouble() - 0.5) * 0.3 * (1 + report.Band)));
            string region = peak.Region;
            if (report.Wrong)
            {
                string wrong = WrongRegion(region, rng);
                if (wrong == null)
                    report.Wrong = false;
                else
                    region = wrong;
            }
            int index = _state.Sectors.Index(region);
            report.Place = SeaName(region);
            report.Area = index >= 0 ? _state.Sectors.Labels[index] : (GeoPoint?)null;
            report.Notice = reliability <= 1 && credibility <= 2;
            report.Text = PeakText(_state.Definition, SourceWords(report.Source), report.Place, hours, report.Vague);
            report.WhenText = PeakWhen(hours, report.Vague);
            Keep(report);
        }

        // The once-key of a peak's warning.
        internal static string PeakKey(string about, Peak peak) => $"peak/{about}/{peak.PlannedAt:yyyyMMddHHmm}";

        // A wrong peak warning's region: a neighbour of the true one by water (SectorMap.Neighbours); seeded. Null: none (the report stays right:
        // (P7 fix) never "any other" sector of the map, which could be land or far outside the theatre).
        internal string WrongRegion(string region, Random rng)
        {
            SectorMap map = _state.Sectors;
            List<string> near = map.Neighbours(map.Index(region)).Select(i => map.SectorIds[i]).Where(id => id != region).ToList();
            return near.Count == 0 ? null : near[rng.Next(near.Count)];
        }

        // A sea region's player-facing name (its sector's in campaign.json), else its id. ((Rework P9, F6) Shared: the battle elsewhere's line.)
        private string SeaName(string region) => SeaName(_state, region);

        internal static string SeaName(CampaignState state, string region) => state.Definition.sectors?.FirstOrDefault(s => s.id == region)?.name ?? region;

        // ((Rework P9, F5: with the usual intelligence warning) The battle elsewhere's warning: PeakWarnings'
        // twin for the side's surge (AI/RhythmSurge): a WARNED surge (its roll, saved when planned) gets ONE report at the first report hour after
        // it is aimed (Surge.AimedAt, WarnAheadHours before its due time, its region fixed), weighed once by surge/{enemy side}/{PlannedAt} in
        // LandingsWeighed; graded, wrong and vague as a peak's, but a wrong one names a neighbouring region OUTSIDE his command only (else it stays
        // right), so that it always comes through P7's rule for a place outside his command: a Routine "Outside your command: intelligence warns of
        // enemy forces massing in the ..." line, no alert, no stop (TellWarning). Its report reads as a peak's (WarningKind.Peak, the same
        // words). With the fog off there is none (every report needs the fog, as P7's).
        // ((P9, Tests) Off: a wrong surge report may name any neighbouring region, his command's too, to show its test fails.)
        internal static bool SurgeWrongOutsideHim = true;

        private void SurgeWarnings(string side, string about)
        {
            if (!_state.AiSides.TryGetValue(about, out SideAiState ai) || ai == null || !(ai.Rhythm?.Surge is Surge surge) || !surge.Warned
                || surge.AimedAt == default || surge.Begun || surge.Region == null || _state.Now >= surge.Due || _state.WarWill.TalksOpen || _state.Sectors == null)
                return;
            string key = $"surge/{about}/{surge.PlannedAt:yyyyMMddHHmm}";
            SortedDictionary<string, DateTime> weighed = Book.Of(side).LandingsWeighed;
            if (weighed.ContainsKey(key))
                return;
            weighed[key] = _state.Now;
            Random rng = Rng($"{side}/{key}/content");
            var (reliability, credibility) = DrawGrade(rng);
            var report = new IntelReport
            {
                SideId = side, AboutSideId = about, At = _state.Now, Reliability = reliability, Credibility = credibility, Source = rng.NextDouble() < 0.5 ? "SIGINT" : "HUMINT",
                Kind = ReportKind.Intention, Warning = WarningKind.Peak,
            };
            report.Wrong = rng.NextDouble() < WrongByBand[report.Band];
            report.Vague = report.Band >= 3 && rng.NextDouble() < VagueShare;
            double hours = Math.Max(2, (surge.Due - _state.Now).TotalHours * (1 + (rng.NextDouble() - 0.5) * 0.3 * (1 + report.Band)));
            string region = surge.Region;
            if (report.Wrong)
            {
                string wrong = WrongRegion(region, rng, r => !SurgeWrongOutsideHim || OutsideHisCommand(r));
                if (wrong == null)
                    report.Wrong = false;
                else
                    region = wrong;
            }
            int index = _state.Sectors.Index(region);
            report.Place = SeaName(region);
            report.Area = index >= 0 ? _state.Sectors.Labels[index] : (GeoPoint?)null;
            report.Notice = reliability <= 1 && credibility <= 2;
            report.Text = PeakText(_state.Definition, SourceWords(report.Source), report.Place, hours, report.Vague);
            report.WhenText = PeakWhen(hours, report.Vague);
            Keep(report);
        }

        // (A peak warning's time as its sentence words it (IntelReport.WhenText): "within about 12 hours"; a vague
        // one's none.)
        internal static string PeakWhen(double hours, bool vague) => vague ? "" : $"within about {Math.Max(1, (int)Math.Round(hours))} hours";

        // ((Rework P9, F5) A wrong report's region among the true one's neighbours that `keep` lets through; seeded. Null: none.)
        internal string WrongRegion(string region, Random rng, Func<string, bool> keep)
        {
            SectorMap map = _state.Sectors;
            List<string> near = map.Neighbours(map.Index(region)).Select(i => map.SectorIds[i]).Where(id => id != region && keep(id)).ToList();
            return near.Count == 0 ? null : near[rng.Next(near.Count)];
        }

        // ((Rework P9, F5) Whether a region lies outside his command as P7's warnings judge a report naming it (IntelWarnings.OutsideHisCommand).)
        private bool OutsideHisCommand(string region)
        {
            int index = _state.Sectors.Index(region);
            return index >= 0 && IntelWarnings.OutsideHisCommand(_state, new IntelReport { Warning = WarningKind.Peak, Area = _state.Sectors.Labels[index] });
        }

        // (Approved view 1) "Signals intercept: enemy forces are massing against our ships in the Norwegian Sea, expected within about 12 hours."
        // ((The Texts window) Its sentence the campaign's own or the mod's, Intel/IntelTexts.)
        internal static string PeakText(Data.CampaignDefinition definition, string words, string sea, double hours, bool vague)
        {
            string the = sea.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? sea : $"the {sea}";
            return vague ? $"{words}: {IntelTexts.Say(definition, "intel.peakVague", ("sea", the))}"
                : $"{words}: {IntelTexts.Say(definition, "intel.peak", ("sea", the), ("hours", $"{Math.Max(1, (int)Math.Round(hours))}"))}";
        }
    }
}
