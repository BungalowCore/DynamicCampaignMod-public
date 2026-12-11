using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework P2/P3, F7: add an enemy group at the selected enemy base (kind chips; in port or off the base; a
    // second row places it whatever the test says, for testing), remove the selected enemy group (says why when refused), plan a peak now, set
    // the difficulty, and a readout: per region ours, committed, the day's share and top; the next peak; the arrivals due) The game master's
    // rows of F7's "Forces and bases" card, pure (UI/Cheats/CheatsViewModel binds them; Core: GameMasterExerciseTests). Each gives back what it
    // did, or why not, for the exercise log. Everything goes through the cast and the rhythm as the game does it: an added group is an arrival
    // of purpose Test (Cast.Decide, then Cast.Place), a removal is Cast.RemoveQuietly, a peak is the rhythm's own Peak.
    internal static partial class ExerciseControl
    {
        // The kinds a group may be added as (the templates' coarse kinds, GroupTemplateDefinition.Kinds), with their chips' words.
        public static readonly string[] EnemyKinds = GroupTemplateDefinition.Kinds;

        public static string KindWords(string kind) => kind switch
        {
            "surfaceAction" => "surface action group",
            "asw" => "ASW group",
            "capital" => "capital group",
            "patrol" => "patrol group",
            "submarine" => "submarine group",
            _ => kind,
        };

        // A sea region's name (its sector's, campaign.json's sea regions), "the whole map" without regions.
        public static string RegionName(CampaignState state, string region) =>
            string.IsNullOrEmpty(region) ? "the whole map" : state.Definition.sectors.FirstOrDefault(s => s.id == region)?.name ?? region;

        // One group of `kind` added at enemy base `b` (a port of a side the game master runs for), in port or `atSea` off it: an arrival of
        // purpose Test decided by the cast (a template of that kind by weight, its classes per slot; open ocean takes submarines only) and put
        // at that base through the cast's test (Cast.Refusal: the port test, or the sea test at the first of the eight points off it that passes);
        // `force` (the second row): put there whatever the test says, the test's answer said. Refused, nothing is kept.
        public static string AddEnemyGroup(CampaignState state, CampaignAI ai, BaseDefinition b, string kind, bool atSea, bool force)
        {
            string side = b == null ? null : state.OwnerOf(b.id);
            if (b == null || side == null || state.IsPlayerSide(side))
                return "Select an enemy port on the map first.";
            if (b.kind == BaseKind.AirBase)
                return $"{b.name} is an airfield: select an enemy port.";
            if (!Cast.GameMasterSide(state, side))
                return $"The game master doesn't run for {side} in this campaign.";
            Cast cast = ai.Cast;
            string region = cast.RegionAt(state.Position(b));
            Arrival arrival = cast.Decide(side, region, ArrivalPurpose.Test, kind, inPort: !atSea);
            if (arrival == null)
                return $"{side} has no {KindWords(kind)} that can come to {b.name}"
                       + (kind != "submarine" && !cast.OwnWaters(side, region) ? $" ({RegionName(state, region)} is open ocean to it: submarines only)." : ".");
            List<Cast.Spot> spots = atSea
                ? cast.OffBasePoints(b, cast.KindOf(arrival.Classes) == ContactKind.Submarine).Select(p => new Cast.Spot { At = p, FromId = b.id }).ToList()
                : new List<Cast.Spot> { new Cast.Spot { PortId = b.id } };
            string refused = spots.Count == 0 ? $"no open water {Cast.OffBaseNm:0} nm off {b.name}" : null;
            Cast.Spot? pick = null;
            foreach (Cast.Spot spot in spots)
            {
                string why = cast.Refusal(arrival, spot);
                if (why == null)
                {
                    pick = spot;
                    refused = null;
                    break;
                }
                refused ??= why;
            }
            if (pick == null && force && spots.Count > 0)
                pick = spots[0];
            if (pick == null)
            {
                ai.Memory(side).Arrivals.Remove(arrival);
                return $"Refused at {b.name}: {refused}.";
            }
            arrival.PortId = pick.Value.PortId;
            arrival.At = pick.Value.At;
            arrival.FromId = pick.Value.FromId;
            TaskForce group = cast.Place(arrival, force);
            if (group == null)
            {
                ai.Memory(side).Arrivals.Remove(arrival);
                return $"Refused at {b.name}: {(refused ?? "the group could not be made")}.";
            }
            string where = group.AtSea ? $"at sea {GeoPoint.DistanceNm(group.Position, state.Position(b)):0} nm off {b.name}" : $"in port at {b.name}";
            string ships = string.Join(", ", group.Ships.Select(s => s.Name));
            return $"{group.Name} ({group.Ships.Count} ship{(group.Ships.Count == 1 ? "" : "s")}: {ships}) arrived {where}"
                   + (refused != null ? $", placed past the test (it said: {refused})." : ".");
        }

        // The selected enemy group taken off quietly (Cast.RemoveQuietly: nothing paid, logged or told), or why it stays.
        public static string RemoveEnemyGroup(CampaignState state, CampaignAI ai, Mover selected)
        {
            if (!(selected is TaskForce group) || state.IsPlayerSide(group.SideId))
                return "Select an enemy task force on the map first.";
            string refused = ai.Cast.RemoveQuietly(group);
            return refused == null ? $"{group.Name} left quietly." : $"{group.Name} stays: {refused}.";
        }

        // A peak of every side the game master runs for, due now for its 24 h in the sea region of `at` (the selected group or base): the rhythm's
        // own Peak (its factor from the difficulty, the warned flag rolled as Rhythm.Peaks rolls it), the one planned before dropped; the enemy plans
        // at the next step. Not while talks are open (none then), nor before a side's takeover (the rhythm doesn't run yet).
        public static string PlanPeakNow(CampaignState state, CampaignAI ai, GeoPoint? at)
        {
            if (at == null)
                return "Select a group or a base on the map first: the peak is for its sea region.";
            if (!Rhythm.Paced(state))
                return "This campaign has no sea regions: the rhythm doesn't run in it.";
            if (state.WarWill.TalksOpen)
                return "Talks are open: no peak while they are.";
            string region = Rhythm.RegionKey(state, at.Value);
            Rhythm.Pace pace = Rhythm.Of(state);
            var said = new List<string>();
            foreach (SideDefinition side in state.Definition.sides)
            {
                if (!Cast.GameMasterSide(state, side.id))
                    continue;
                SideAiState memory = ai.Memory(side.id);
                if (!memory.TakenOver)
                {
                    said.Add($"{side.id}: not taken over yet (its opening landings are under way)");
                    continue;
                }
                RhythmState r = memory.Rhythm;
                var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{side.id}:peak:{r.Peaks}:warned"));
                r.Peak = new Peak
                {
                    Due = state.Now, Region = region, Factor = pace.PeakFactor, Warned = rng.NextDouble() < pace.Warned, PlannedAt = state.Now, Why = "F7",
                };
                memory.NextPlan = state.Now;
                said.Add($"{side.id}: a peak in {RegionName(state, region)} from now for {Rhythm.PeakHours:0} h, x{pace.PeakFactor:0.#}, {(r.Peak.Warned ? "warned" : "unwarned")}");
            }
            return said.Count == 0 ? "The game master runs for no side in this campaign." : string.Join("; ", said) + ". The enemy plans at the next step.";
        }

        // ((Rework P6, B9: F7's "Enemy landing on the selected base") A game master's keyed big landing on base `b` of the player's side, decided at
        // once through the game master's own path: its record (EnemyLandings.Decide: twice his garrison; the warned flag given here, kept for P7),
        // its force made whole in its starting port (EnemyLandings.MakeForce: landing ships of a navy with lift, escorts by the
        // defence it knows, the nearest of its ports in reach that passes the cast's port test); `force` (the second row): the nearest port
        // whatever the test says, what it said told. Refused with the reason, nothing kept. No peak, no distraction. Not before its side's
        // takeover (the openings are under way).
        // ((Rework P7, package G: a big landing by the new rules, the force made in its port and sailing 4 hours later) The
        // force sails EnemyLandings.CreateAheadHours after it is made, as the plan's own landings do, so that a warned one's "landing warning" at
        // its making ready (IntelReports.KeyedLanding) and an unwarned one's silence until 12 h out can be tried. Said in the log's words:
        // "warned · 4 battalions, 6 escorts made at Polyarny, sails 21:36Z" (the row's log names it "Enemy landing on {port}").
        public static string EnemyLandingOn(CampaignState state, CampaignAI ai, BaseDefinition b, bool warned, bool force)
        {
            if (b == null || state.OwnerOf(b.id) == null || !state.IsPlayerSide(state.OwnerOf(b.id)))
                return "Select a port or island airfield of your side on the map first.";
            if (!Invasions.Landable(b))
                return $"{b.name} is an airfield that falls with its port: select the port.";
            string side = state.Definition.sides.FirstOrDefault(s => !state.IsPlayerSide(s.id) && Cast.GameMasterSide(state, s.id))?.id;
            if (side == null)
                return "The game master runs for no side in this campaign.";
            SideAiState memory = ai.Memory(side);
            if (!memory.TakenOver)
                return $"{side}: not taken over yet (its opening landings are under way).";
            EnemyLanding landing = EnemyLandings.Decide(state, memory, b, warned);
            TaskForce group = EnemyLandings.MakeForce(state, ai, landing, state.Now.AddHours(EnemyLandings.CreateAheadHours), force, out string refused);
            if (group == null)
            {
                memory.Landings.Remove(landing);
                return $"No enemy landing on {b.name}: {refused}.";
            }
            BaseDefinition port = state.Base(landing.PortId);
            return $"{(landing.Warned ? "warned" : "unwarned")} · {landing.Battalions} battalions, {landing.Escorts} escorts made at {port?.name}, sails {TimeText.At(landing.SailAt, state.Now)}"
                   + (refused != null ? $" · placed past the test (it said: {refused})" : "");
        }

        // ((Rework P7, package G) The game master's warnings in the readout, for `side` (a side it runs for) as the player's reports hold them:
        // each open keyed landing (big, retry, a distraction's small landing or feint: EnemyLanding) with its port, sailing time and roll, and
        // what of it was told or is held back (warned: its warning made, or due when its force is made ready; unwarned: held back until 12 h
        // out; the imminent report once made); the warnings made in the last 24 h, wrong and vague counted. With the fog off: none are made.
        // Read only: nothing is kept or changed (the book's sides are read, never made).
        private static void WarningsReadout(CampaignState state, CampaignAI ai, string side, SideAiState memory, StringBuilder text)
        {
            if (!state.Definition.fogOfWar)
            {
                text.AppendLine("  Fog off: no reports, so no warnings are made.");
                return;
            }
            SideReports book = state.PlayerSideId != null && state.IntelReports?.Sides.TryGetValue(state.PlayerSideId, out SideReports b) == true ? b : null;
            List<IntelReport> warnings = book?.Reports.Where(r => r.AboutSideId == side && r.Warning != WarningKind.None).ToList() ?? new List<IntelReport>();
            string Told(IntelReport r) => $"{TimeText.At(r.At, state.Now)}, {r.Grade}{(r.Wrong ? $", wrong: names {r.Place ?? state.Base(r.BaseId)?.name ?? "elsewhere"}" : r.Vague ? ", vague" : "")}";
            bool Weighed(string key) => book != null && book.LandingsWeighed.ContainsKey(key);
            foreach (EnemyLanding l in memory.Landings.Concat(memory.Distractions.Where(d => d.Kind == EnemyLanding.SmallLanding || d.Kind == EnemyLanding.Feint))
                         .Where(l => l.Outcome == null).OrderBy(l => l.DecidedAt).ThenBy(l => l.Key, StringComparer.Ordinal))
            {
                string target = l.CellId != null ? ai.Context.Invasions?.BeachPlace(l.CellId) ?? "a beach" : state.Base(l.TargetId)?.name ?? l.TargetId;
                string made = l.GroupId != 0 ? $"made at {state.Base(l.PortId)?.name}, sails {TimeText.At(l.SailAt, state.Now)}" : $"not made yet (decided {TimeText.At(l.DecidedAt, state.Now)})";
                IntelReport ready = warnings.FirstOrDefault(r => r.LandingKey == l.Key && r.LandingStage == 2);
                IntelReport imminent = warnings.FirstOrDefault(r => r.LandingKey == l.Key && r.LandingStage == 3);
                string told = ready != null ? $"its warning made {Told(ready)}"
                    : Weighed($"landing/{l.Key}/ready") ? "its warning weighed, none made"
                    : l.Warned ? "its warning due at the first report hour after its force is made ready"
                    : imminent != null ? "held back until it was 12 h out"
                    : "held back: nothing until it is within 12 h of its target";
                if (imminent != null)
                    told += $"; landing imminent made {Told(imminent)}";
                text.AppendLine($"  Landing {l.Key} ({l.Kind}) on {target}: {made}, {(l.Warned ? "warned" : "unwarned")}; {told}.");
            }
            if (memory.Rhythm?.Peak is Peak peak)
            {
                string key = Intel.IntelReports.PeakKey(side, peak);
                IntelReport report = book != null && book.LandingsWeighed.TryGetValue(key, out DateTime at)
                    ? warnings.FirstOrDefault(r => r.Warning == WarningKind.Peak && r.At == at) : null;
                string told = peak.FixedAt != default || peak.EnemyLandingKey != null ? "anchored to its landing: no warning of its own"
                    : peak.Why == "F7" ? "F7's: never warned"
                    : !peak.Warned ? "held back (unwarned)"
                    : report != null ? $"its warning made {Told(report)}"
                    : Weighed(key) ? "its warning weighed, none made"
                    : peak.Begun || state.Now >= peak.Due ? "begun before its warning: none"
                    : peak.AimedAt == default ? $"its warning at the aim, about {TimeText.At(peak.Due.AddHours(-Rhythm.WarnAheadHours), state.Now)}"
                    : "its warning at the next report hour";
                text.AppendLine($"  The peak's warning: {told}.");
            }
            List<IntelReport> recent = warnings.Where(r => (state.Now - r.At).TotalHours < 24).OrderByDescending(r => r.At).ThenByDescending(r => r.Id).ToList();
            text.AppendLine($"  Warnings in the last 24 h: {recent.Count}" + (recent.Count == 0 ? "." : $" ({recent.Count(r => r.Warning == WarningKind.Peak)} peak, "
                            + $"{recent.Count(r => r.Warning == WarningKind.Landing)} landing; {recent.Count(r => r.Wrong)} wrong, {recent.Count(r => r.Vague)} vague):"));
            foreach (IntelReport r in recent)
                text.AppendLine($"    {TimeText.At(r.At, state.Now)} {r.Grade} {(r.Warning == WarningKind.Peak ? "peak" : "landing")}{(r.Wrong ? " (wrong)" : r.Vague ? " (vague)" : "")}: {r.Text}");
        }

        // ((Rework P8, package H: with a test switch, no automatic wake-up of any kind) F7's "Lift the enemy's hold", tutorial
        // only: the fronts the hold kept closed open now with their surprise, the game master takes over at the next step on Easy (AI/Hold.Lift);
        // elsewhere, or once lifted, why not. ((Tutorial lessons) While the lessons run it ends them too (Lessons.Finish, which lifts the
        // hold as Free play does), so the lock never stays on with the enemy awake.)
        public static string LiftHold(CampaignState state, LandFronts fronts)
        {
            if (!Lessons.Running(state))
                return Hold.Lift(state, fronts);
            string lifted = Lessons.Finish(state, fronts);
            return $"{lifted} The lessons are over too: nothing is locked.";
        }

        // The difficulty set (CampaignState.Difficulty: fixed at the start in a real game, chosen on the start screen's Difficulty row), its row of
        // the rhythm's table said.
        public static string SetDifficulty(CampaignState state, Difficulty difficulty)
        {
            state.Difficulty = difficulty;
            Rhythm.Pace p = Rhythm.Of(difficulty);
            return $"Difficulty {difficulty}: everyday {p.Low:0.0#}-{p.High:0.0#} of your strength in a region, peaks {p.PeakFactor:0.#}x every {p.PeakEveryDays:0} days "
                   + $"({p.Warned:P0} warned), Back {p.BackHours:0} h, the counter {p.Counter:P0} of the draws.";
        }

        // The game master's readout, a line each: per side it runs for, whether it has taken over and its strength against the takeover's; per sea
        // region where the player has something at sea (the last plan's numbers, RhythmState.Pace): ours, committed, the day's share and the top,
        // a quiet or the peak there; the peak under way or planned, else the next one's due time and why (Rhythm.NextPeak, nothing kept); the
        // arrivals not yet placed.
        public static string GameMasterReadout(CampaignState state, CampaignAI ai)
        {
            var text = new StringBuilder();
            foreach (SideDefinition side in state.Definition.sides)
            {
                if (state.IsPlayerSide(side.id))
                    continue;
                // ((Rework P8, package H) The tutorial's hold.)
                if (Hold.Holds(state, side.id))
                {
                    text.AppendLine($"{side.id}: held (the tutorial): it attacks nothing and still defends, its fronts wait; no game master until F7's \"Lift the enemy's hold\".");
                    continue;
                }
                if (!Cast.GameMasterSide(state, side.id))
                {
                    text.AppendLine(Hold.InData(state) ? $"{side.id}: no hold in this game (started before the hold existed): no game master, as before."
                                        : $"{side.id}: no game master in this campaign.");
                    continue;
                }
                SideAiState memory = ai.Memory(side.id);
                if (!memory.TakenOver)
                {
                    text.AppendLine($"{side.id}: not taken over yet (its opening landings are under way).");
                    continue;
                }
                RhythmState r = memory.Rhythm;
                text.AppendLine($"{side.id}, game master since {TimeText.At(memory.TakeoverAt)} ({(Hold.Lifted(state) ? "Easy, the tutorial lifted" : state.Difficulty.ToString())}): strength {ai.Cast.SideStrength(side.id):N0} "
                                + $"({memory.TakeoverStrength:N0} at the takeover).");
                if (!Rhythm.Paced(state))
                    text.AppendLine("  No sea regions: the rhythm doesn't run.");
                List<RegionPace> regions = r.Pace.Values.Where(p => p.Ours > 0).OrderByDescending(p => p.Ours).ThenBy(p => p.Region, StringComparer.Ordinal).ToList();
                if (Rhythm.Paced(state) && regions.Count == 0)
                    text.AppendLine("  Nothing of yours at sea at its last plan: nothing paced.");
                foreach (RegionPace p in regions)
                {
                    string quiet = Rhythm.Quiet(state, memory, p.Region) && r.QuietUntil.TryGetValue(p.Region, out DateTime until) ? $", quiet until {TimeText.At(until, state.Now)}" : "";
                    string peak = p.Factor != 1 ? $", peak x{p.Factor:0.#}" : "";
                    // ((1.0.1 package 7, the far-sea rule) His groups there counted at their far-sea factor (Rhythm.FarFactor): shown when under 1.)
                    double farLeast = p.Groups.Count > 0 ? p.Groups.Min(Rhythm.FarOf) : 1, farMost = p.Groups.Count > 0 ? p.Groups.Max(Rhythm.FarOf) : 1;
                    string far = farLeast < 1 ? (farMost - farLeast < 0.005 ? $", far sea x{farLeast:0.00}" : $", far sea x{farLeast:0.00}-{farMost:0.00}") : "";
                    text.AppendLine($"  {RegionName(state, p.Region)}: ours {p.Ours:N0}{(p.Submarines > 0 ? $" ({p.Submarines:N0} submarines)" : "")}, committed {p.Committed:N0}, "
                                    + $"share {p.Share:N0} ({(p.Ours > 0 ? p.Share / p.Ours : 0):0.00}), top {p.Top:N0}{quiet}{peak}{far}.");
                }
                if (r.Peak is Peak planned)
                    text.AppendLine($"  Peak {(state.Now >= planned.Due ? "under way since" : "due")} {TimeText.At(planned.Due, state.Now)}, {RegionName(state, planned.Region)}, "
                                    + $"x{planned.Factor:0.#}, {(planned.Warned ? "warned" : "unwarned")} ({planned.Why}; {planned.Arrivals} arrived{(planned.CapitalSent ? ", its capital group among them" : "")}"
                                    + $"{(planned.PutOff > 0 ? $"; put off {planned.PutOff}x" : "")}).");
                else if (Rhythm.Paced(state))
                {
                    // (NextPeak notes his offensive when first seen: read only here, so that is put back.)
                    DateTime offensive = r.OffensiveAt;
                    var (due, why) = ai.Rhythm.NextPeak(side.id, memory);
                    r.OffensiveAt = offensive;
                    // ((P7) The aim as it now is: a warned peak's sea area fixed 12 h ahead, an unwarned one's at its due time.)
                    text.AppendLine($"  Next peak: due about {TimeText.At(due, state.Now)} ({why}), planned a day ahead; aimed at the region of your strongest force at sea "
                                    + $"{Rhythm.WarnAheadHours:0} h before it is due if warned (due at least {Rhythm.WarnAheadHours:0} h after that aim), at its due time if not.");
                }
                // ((Rework P7, package G) The warnings made and held back.)
                WarningsReadout(state, ai, side.id, memory, text);
                List<Arrival> due0 = memory.Arrivals.Where(a => a.GroupId == 0).OrderBy(a => a.Due).ThenBy(a => a.Id).ToList();
                if (due0.Count == 0)
                    text.AppendLine("  No arrivals due.");
                foreach (Arrival a in due0)
                {
                    string place = a.PortId != null ? $"in port at {state.Base(a.PortId)?.name}" : a.FromId != null ? $"at sea off {state.Base(a.FromId)?.name}" : "no place yet";
                    text.AppendLine($"  Arrival {a.Id}: {a.Purpose}, {a.TemplateId ?? "landing ship"} ({a.Classes.Count} ship{(a.Classes.Count == 1 ? "" : "s")}, "
                                    + $"strength {ai.Cast.StrengthOf(a.Classes):N0}) for {RegionName(state, a.Region)}, due {TimeText.At(a.Due, state.Now)}, {place}.");
                }
            }
            return text.ToString().TrimEnd();
        }
    }
}
