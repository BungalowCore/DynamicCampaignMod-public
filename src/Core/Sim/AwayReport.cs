using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework E3: the "While you were away" report; chains only where the simulation records them) What a fast-forward
    // went through (FastForwardRecord), read as the player sees it when it stops (UI/Report/AwayReport.xaml), in this order:
    // - why it stopped (where: the window's Show on map), and how bad that is (Severity: the headline's colour);
    // - both sides' war will, start → end, and what moved it (the war-will log since the start, WarWillChange.CauseFor: an enemy change only
    //   as our side knows it), the same causes summed, war weariness one line a side;
    // - the battles, a line each (BattleLogs.OneLine), with what the simulation itself recorded of their consequences on the report: a
    //   landing's result, a strike's damage, airliners shot down, weapons still in flight, what a battle left early came to, and what became
    //   of our flights after it (the first AfterBattleShown), the full report a click away;
    // - the losses of both sides, as cards (BattleLogs.Losses: ours from our reports, the enemy's as those reports list them, under the fog
    //   only what we saw), the first LossesShown each, their totals by kind, and the shipping the lanes' attacks sank (FastForwardRecord:
    //   ours, and the enemy's that our groups sank and were told of);
    // - the bases that changed hands, each its changes in turn ("lost 3 May 06:00Z, retaken 5 May 11:00Z");
    // - supply as it stops: our lanes under Lanes.InterdictedBelow (30 %), our bases under LowStock of the fuel or weapons they should hold;
    // - the deliveries (new ships, aircraft, troops, airlifts: the news marked so).
    // No cause is guessed: a line is there only when the record or the state holds it. A run with nothing to tell is Quiet (a compact report).
    internal sealed class AwayReport
    {
        public const double LowStock = 0.3;
        public const int CausesShown = 8, SupplyShown = 8, LossesShown = 10, AfterBattleShown = 2;

        // A base's stock as the report reads it against what it should hold (Logistics.TargetFor): its fuel (ship and jet together) and its
        // weapons (the average share over each kind it should hold), each 0-1; 1 when it should hold none. ((1.0.5, B4) Also the base
        // commanders' low-stock mark: AI/BaseCommand.Settings.)
        internal static (double Fuel, double Weapons) Levels(CampaignState state, string baseId)
        {
            BaseStock stock = state.StockOf(baseId), target = Logistics.TargetFor(state, baseId);
            double fuelTarget = target.ShipFuelT + target.JetFuelT;
            double fuel = fuelTarget > 0 ? Math.Min(1, (stock.ShipFuelT + stock.JetFuelT) / fuelTarget) : 1;
            List<double> shares = target.Ammo.Where(a => a.Value > 0).Select(a => Math.Min(1.0, (double)stock.AmmoOf(a.Key) / a.Value)).ToList();
            return (fuel, shares.Count == 0 ? 1 : shares.Average());
        }

        internal enum Severity
        {
            Neutral,
            Warning,
            Bad,
            Good,
        }

        public string Span, Target, Stop, StopHeadline;
        public FastForwardStop StopKind;
        public Severity StopSeverity;
        public GeoPoint? StopWhere;
        public int StopMoverId;
        public bool WarWillShown;
        public readonly List<AwayWill> WarWill = new List<AwayWill>();
        public readonly List<string> WillCauses = new List<string>();
        public readonly List<AwayBattle> Battles = new List<AwayBattle>();
        public readonly List<BattleLogs.LossCard> OurCards = new List<BattleLogs.LossCard>(), TheirCards = new List<BattleLogs.LossCard>();
        public int OurMore, TheirMore, OurCount, TheirCount;
        public string OurTotal, TheirTotal;
        public double OurShippingT, TheirShippingT;
        public readonly List<string> Bases = new List<string>();
        public readonly List<string> Supply = new List<string>();
        public readonly List<string> Deliveries = new List<string>();
        // ((Rework F4: while-you-were-away lines use names) What happened to the player's commanders in the run, by name (taken
        // over, relieved, lost, a grade reached, a trait earned: Sim/Commanders' events), the first CommandersShown; shown by the window from F4b.)
        public readonly List<string> CommanderLines = new List<string>();
        public const int CommandersShown = 8;

        // ((Rework M1a) In Career, the battles fought by other commanders meanwhile, counted (OthersLine).)
        public int OthersBattles;
        public string OthersLine => OthersBattles == 0 ? null
            : $"{OthersBattles} battle{(OthersBattles == 1 ? "" : "s")} fought by other commanders (the Victory panel's Battles tab).";

        public bool Quiet => Battles.Count == 0 && OurCount + TheirCount == 0 && !(OurShippingT > 0) && !(TheirShippingT > 0) && Bases.Count == 0
                             && Deliveries.Count == 0 && WillCauses.Count == 0 && OthersBattles == 0;

        private static string Pct(double share) => (100 * share).ToString("0", CultureInfo.InvariantCulture) + " %";

        public static AwayReport Of(CampaignSim sim, FastForwardRecord record)
        {
            CampaignState state = sim.State;
            string player = state.PlayerSideId;
            var report = new AwayReport
            {
                StopKind = record.Stop, Stop = record.StopText, StopWhere = record.StopWhere, StopMoverId = record.StopMoverId,
                StopHeadline = Headline(record.Stop),
                // ((Rework H4) A front stop on our own gain (our troops took a city, a front won): green.)
                StopSeverity = record.Stop == FastForwardStop.FrontMoved && record.StopGain ? Severity.Good : SeverityOf(state, record.Stop),
                Target = record.Target switch
                {
                    FastForwardTarget.Date => $"until {TimeText.At(record.Until ?? record.Started)}",
                    FastForwardTarget.Operation => $"until {record.OperationName ?? "the operation"} is ready",
                    _ => "until something needs you",
                },
            };
            TimeSpan gone = record.Ended - record.Started;
            report.Span = $"{TimeText.At(record.Started)} → {TimeText.At(record.Ended)} · "
                          + (gone.TotalHours >= 48 ? $"{gone.TotalDays.ToString("0.#", CultureInfo.InvariantCulture)} days" : $"{gone.TotalHours.ToString("0.#", CultureInfo.InvariantCulture)} hours");

            // War will.
            report.WarWillShown = Sim.WarWill.On(state);
            if (report.WarWillShown)
            {
                foreach (SideDefinition side in state.Definition.sides.OrderBy(s => s.id == player ? 0 : 1))
                {
                    record.WillAtStart.TryGetValue(side.id, out double start);
                    double end = record.WillAtEnd.TryGetValue(side.id, out double e) ? e : Sim.WarWill.Of(state, side.id);
                    report.WarWill.Add(new AwayWill
                    {
                        Ours = side.id == player, Side = side.name, Start = start, End = end,
                        StartShare = WarWillView.At(state, start), EndShare = WarWillView.At(state, end),
                    });
                }
                report.WillCauses.AddRange(Causes(state, record.WillChanges(state)));
            }

            // ((Rework F4) The commanders' events in the run.)
            report.CommanderLines.AddRange(Commanders.EventsBetween(state, record.Started, record.Ended).Take(CommandersShown));

            // Battles, oldest first, and what each recorded of its consequences.
            // ((Rework M1a) In Career, those fought by other commanders (BattleReport.OtherCommanders) as one count, not a line
            // each, nor among the losses' cards.)
            List<BattleReport> ours = record.Battles.Where(b => b.PlayerSideId == player && !b.OtherCommanders).OrderBy(b => b.At).ToList();
            report.OthersBattles = record.Battles.Count(b => b.PlayerSideId == player && b.OtherCommanders);
            foreach (BattleReport battle in ours)
            {
                var line = new AwayBattle { Report = battle, Line = BattleLogs.OneLine(battle) ?? battle.Where, At = TimeText.At(battle.At) };
                line.Consequences.AddRange(Consequences(battle));
                report.Battles.Add(line);
            }

            // Losses, as cards: the reports' own lists.
            List<BattleLogs.LossCard> ourCards = ours.SelectMany(b => BattleLogs.Losses(b.Player)).ToList();
            List<BattleLogs.LossCard> theirCards = ours.SelectMany(b => BattleLogs.Losses(b.Enemy)).ToList();
            report.OurCount = ourCards.Count;
            report.TheirCount = theirCards.Count;
            report.OurCards.AddRange(ourCards.Take(LossesShown));
            report.TheirCards.AddRange(theirCards.Take(LossesShown));
            report.OurMore = Math.Max(0, ourCards.Count - LossesShown);
            report.TheirMore = Math.Max(0, theirCards.Count - LossesShown);
            report.OurShippingT = record.OurShippingT;
            report.TheirShippingT = record.TheirShippingT;
            report.OurTotal = Total(ourCards, record.OurShippingT);
            report.TheirTotal = Total(theirCards, record.TheirShippingT);

            // Bases that changed hands: each its changes in turn.
            foreach (IGrouping<string, FastForwardBaseChange> changes in record.BaseChanges.GroupBy(c => c.BaseId))
            {
                var told = new List<string>();
                bool wasOurs = false;
                foreach (FastForwardBaseChange change in changes.OrderBy(c => c.At))
                {
                    if (change.From == player)
                    {
                        told.Add($"lost {TimeText.At(change.At)}");
                        wasOurs = true;
                    }
                    else if (change.To == player)
                        told.Add($"{(wasOurs ? "retaken" : "taken")} {TimeText.At(change.At)}");
                }
                if (told.Count > 0)
                    report.Bases.Add($"{state.Base(changes.Key)?.name ?? changes.Key}: {string.Join(", ", told)}");
            }

            // Supply as it stops.
            if (sim.Lanes?.Network != null)
                foreach (SupplyLane lane in sim.Lanes.Network.Lanes.Where(l => l.SideId == player))
                {
                    double quality = sim.Lanes.QualityOf(lane).Quality;
                    if (quality < Lanes.InterdictedBelow)
                        report.Supply.Add($"The {lane.Name} lane at {quality.ToString("0", CultureInfo.InvariantCulture)} %: interdicted");
                }
            foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) == player))
            {
                var (fuel, weapons) = Levels(state, b.id);
                var low = new List<string>();
                if (fuel < LowStock)
                    low.Add($"fuel {Pct(fuel)}");
                if (weapons < LowStock)
                    low.Add($"weapons {Pct(weapons)}");
                if (low.Count > 0)
                    report.Supply.Add($"{b.name}: {string.Join(", ", low)} of what it should hold");
            }
            if (report.Supply.Count > SupplyShown)
            {
                int more = report.Supply.Count - SupplyShown;
                report.Supply.RemoveRange(SupplyShown, more);
                report.Supply.Add($"and {more} more (the Logistics panel)");
            }

            // Deliveries.
            report.Deliveries.AddRange(record.Messages.Where(m => m.Stop == FastForwardStop.DeliveryArrived).Select(m => m.Text).Distinct());

            // ((Rework P7, package U) A warning that stopped it: its own sentence under ENEMY WARNING.)
            if (record.Stop == FastForwardStop.IntelWarning && record.StopReport != 0
                && IntelWarnings.ReportOf(state, new SideMessage { SideId = player, IntelReport = record.StopReport }) is IntelReport stopped)
                report.Stop = IntelWarnings.StopSentence(stopped);
            Intelligence(state, record, report);
            return report;
        }

        // ((Rework P7, package U: "5. INTELLIGENCE (n)") The player's reports made in the run: the warnings first, then the
        // others, each newest first; IntelShown rows, the rest counted ("And n more: all of them are under Intelligence, Reports."). None with the
        // fog of war off (no reports). Not saved: read as it stops.
        public const int IntelShown = 6;
        public readonly List<AwayIntel> Intel = new List<AwayIntel>();
        public int IntelCount;
        public string IntelMore => IntelCount > Intel.Count ? $"And {IntelCount - Intel.Count} more: all of them are under Intelligence, Reports." : null;

        private static void Intelligence(CampaignState state, FastForwardRecord record, AwayReport report)
        {
            if (!state.Definition.fogOfWar || state.IntelReports == null || state.PlayerSideId == null
                || !state.IntelReports.Sides.TryGetValue(state.PlayerSideId, out SideReports ours))
                return;
            List<IntelReport> run = ours.Reports.Where(r => r.At >= record.Started && r.At <= record.Ended).ToList();
            report.IntelCount = run.Count;
            foreach (IntelReport r in run.OrderBy(r => r.Warning == WarningKind.None ? 1 : 0).ThenByDescending(r => r.At).ThenByDescending(r => r.Id).Take(IntelShown))
                report.Intel.Add(new AwayIntel
                {
                    Grade = r.Grade, Band = IntelBoard.GradeBand(r.Reliability, r.Credibility), Time = IntelWarnings.Dtg(r.At),
                    Text = IntelWarnings.Short(state, r), Warning = r.Warning != WarningKind.None,
                });
        }

        // The war-will log's changes since it began, summed by side and cause as our side knows them; war weariness one line a side
        // ("War weariness (10 days)"); the largest CausesShown, the rest one line.
        internal static List<string> Causes(CampaignState state, List<WarWillChange> changes)
        {
            string player = state.PlayerSideId;
            var lines = new List<(bool Ours, string Cause, double Sum)>();
            foreach (var side in changes.GroupBy(c => c.SideId == player))
            {
                List<WarWillChange> weariness = side.Where(c => c.Kind == WarWillCause.Weariness).ToList();
                if (weariness.Count > 0)
                {
                    int days = weariness.Select(c => c.When.Date).Distinct().Count();
                    lines.Add((side.Key, $"War weariness ({days} day{(days == 1 ? "" : "s")})", weariness.Sum(c => c.Amount)));
                }
                foreach (var cause in side.Where(c => c.Kind != WarWillCause.Weariness).GroupBy(c => c.CauseFor(player)))
                    lines.Add((side.Key, cause.Count() > 1 ? $"{cause.Key} (×{cause.Count()})" : cause.Key, cause.Sum(c => c.Amount)));
            }
            List<(bool Ours, string Cause, double Sum)> shown = lines.Where(l => Math.Abs(l.Sum) >= 0.05).OrderByDescending(l => Math.Abs(l.Sum)).ToList();
            var told = shown.Take(CausesShown).Select(l => $"{(l.Ours ? "Ours" : "Enemy")} {Sim.WarWill.Signed(Math.Round(l.Sum, 1))}: {l.Cause}").ToList();
            if (shown.Count > CausesShown)
            {
                var rest = shown.Skip(CausesShown).ToList();
                told.Add($"and {rest.Count} more: ours {Sim.WarWill.Signed(Math.Round(rest.Where(c => c.Ours).Sum(c => c.Sum), 1))}, "
                         + $"enemy {Sim.WarWill.Signed(Math.Round(rest.Where(c => !c.Ours).Sum(c => c.Sum), 1))}");
            }
            return told;
        }

        // What the report itself recorded of the battle's consequences.
        internal static List<string> Consequences(BattleReport battle)
        {
            var lines = new List<string>();
            void Add(string line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    lines.Add(line);
            }
            Add(battle.Landing);
            Add(battle.Strike);
            foreach (string airliner in battle.Airliners)
                Add(airliner);
            Add(battle.InFlight);
            Add(battle.Settled);
            List<string> after = battle.AfterBattle.Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
            lines.AddRange(after.Take(AfterBattleShown));
            if (after.Count > AfterBattleShown)
                lines.Add($"and {after.Count - AfterBattleShown} more after the battle (its report)");
            return lines;
        }

        // "1 ship, 1 submarine, 2 aircraft · ~6,000 t shipping", by the cards' kinds (SideResult.LostKinds: S ship, U submarine, A aircraft,
        // L ashore).
        internal static string Total(List<BattleLogs.LossCard> cards, double shippingT)
        {
            int ships = cards.Count(c => c.Kind == 'S'), submarines = cards.Count(c => c.Kind == 'U'), aircraft = cards.Count(c => c.Kind == 'A'),
                ashore = cards.Count(c => c.Kind == 'L');
            var parts = new List<string>();
            if (ships > 0)
                parts.Add($"{ships} ship{(ships == 1 ? "" : "s")}");
            if (submarines > 0)
                parts.Add($"{submarines} submarine{(submarines == 1 ? "" : "s")}");
            if (aircraft > 0)
                parts.Add($"{aircraft} aircraft");
            if (ashore > 0)
                parts.Add($"{ashore} ashore");
            string units = parts.Count == 0 ? "nothing" : string.Join(", ", parts);
            return shippingT > 0 ? $"{units} · ~{Lanes.AboutTonnes(shippingT)} shipping" : units;
        }

        private static string Headline(FastForwardStop kind) => kind switch
        {
            FastForwardStop.ImportantBattle => "IMPORTANT BATTLE",
            FastForwardStop.AnyContact => "CONTACT",
            FastForwardStop.AdmiraltyOffer => "ADMIRALTY OFFER",
            FastForwardStop.AdmiraltyPhase => "ADMIRALTY",
            FastForwardStop.BaseAttacked => "BASE ATTACKED",
            FastForwardStop.RaidInbound => "RAID INBOUND",
            FastForwardStop.ConvoyAttacked => "CONVOY ATTACKED",
            FastForwardStop.LaneAttacked => "SEA LANE ATTACKED",
            FastForwardStop.GroupIdle => "GROUP IDLE",
            FastForwardStop.LowFuel => "LOW ON FUEL",
            FastForwardStop.OutOfFuel => "OUT OF FUEL",
            FastForwardStop.LowAmmo => "LOW ON AMMUNITION",
            FastForwardStop.DeliveryArrived => "DELIVERY",
            FastForwardStop.FrontMoved => "THE FRONT MOVES",
            FastForwardStop.BaseThreatened => "BASE THREATENED",
            FastForwardStop.CommanderNeedsOrders => "NEEDS ORDERS",
            FastForwardStop.WarWillThreshold => "WAR WILL",
            FastForwardStop.PeaceOffer => "PEACE OFFER",
            FastForwardStop.BaseLost => "BASE LOST",
            FastForwardStop.LandingAshore => "LANDING ASHORE",
            FastForwardStop.LandingBeaten => "LANDING BEATEN",
            FastForwardStop.Award => "DECORATED",
            FastForwardStop.Career => "YOUR CAREER",
            FastForwardStop.DateReached => "DATE REACHED",
            FastForwardStop.OperationReady => "OPERATION READY",
            FastForwardStop.WarDecided => "THE WAR IS DECIDED",
            FastForwardStop.ClockHeld => "WAITING FOR YOU",
            FastForwardStop.Failed => "STOPPED: AN ERROR",
            // ((Rework P7, package D) A warning stopped it; amber, as what calls for him.)
            FastForwardStop.IntelWarning => "ENEMY WARNING",
            _ => "STOPPED",
        };

        // Red what went against us (a base lost, our landing beaten, the war decided for the enemy, an error); green ours ashore or the war
        // won; amber what calls for the player (a battle, an attack, an offer); else neutral.
        private static Severity SeverityOf(CampaignState state, FastForwardStop kind) => kind switch
        {
            FastForwardStop.BaseLost or FastForwardStop.LandingBeaten or FastForwardStop.Failed => Severity.Bad,
            FastForwardStop.WarDecided => state.Victor == null ? Severity.Warning : state.Victor == state.PlayerSideId ? Severity.Good : Severity.Bad,
            FastForwardStop.LandingAshore or FastForwardStop.Award => Severity.Good,
            FastForwardStop.ImportantBattle or FastForwardStop.AnyContact or FastForwardStop.ConvoyAttacked or FastForwardStop.LaneAttacked
                or FastForwardStop.BaseAttacked or FastForwardStop.RaidInbound or FastForwardStop.PeaceOffer or FastForwardStop.WarWillThreshold
                or FastForwardStop.LowFuel or FastForwardStop.OutOfFuel or FastForwardStop.LowAmmo or FastForwardStop.BaseThreatened or FastForwardStop.FrontMoved
                or FastForwardStop.CommanderNeedsOrders or FastForwardStop.IntelWarning => Severity.Warning,
            _ => Severity.Neutral,
        };
    }

    internal sealed class AwayWill
    {
        public bool Ours;
        public string Side;
        public double Start, End, StartShare, EndShare;
    }

    // ((Rework P7, package U) One row of the away report's Intelligence block: the grade chip (its colour band, IntelBoard.GradeBand),
    // the date-time group, the short text.)
    internal sealed class AwayIntel
    {
        public string Grade, Time, Text;
        public int Band;
        public bool Warning;
    }

    internal sealed class AwayBattle
    {
        public BattleReport Report;
        public string Line, At;
        public readonly List<string> Consequences = new List<string>();
    }
}
