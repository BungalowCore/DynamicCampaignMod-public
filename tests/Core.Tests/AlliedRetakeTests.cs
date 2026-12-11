using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, package B, rule sheet item 7: lost bases retaken. Before, a fallen base was retaken only in
// Career, and only when the fleet's rotation reached 'take a port'. The retake now comes first, and the player is told it is planned; in
// Theatre Commander it is offered to him as an operation.) Sim/AdmiraltyHeld.StartHeld (Career) and Sim/AdmiraltyOperations.OfferBoard
// (Theatre Commander), each test with the rule switched off beside it (Admiralty.RetakeFirst) where the old rule answers differently.
internal static class AlliedRetakeTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static void Run(Action test)
    {
        try
        {
            test();
        }
        finally
        {
            Admiralty.RetakeFirst = true;
        }
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static CommandNode NodeOf(CampaignSim sim, TaskForce group) => sim.State.Command.NodeOf(group.Id);

    private static CommandNode North(CampaignSim sim) => sim.State.Command.FleetNode("7th_fleet_north");

    // The commanders' held round (AlliedOperationsTests.Round).
    private static void Round(CampaignSim sim, double hours = 0.2)
    {
        CommandTree tree = sim.State.Command;
        tree.NextHeldRound = hours <= Admiralty.HeldRoundMinutes / 60 ? default : sim.State.Now.AddHours(Admiralty.HeldRoundMinutes / 60 - hours);
        sim.Admiralty.Update(0);
    }

    // AlliedOperationsTests.CareerWithLanding: Career, his post CVBG Enterprise (another fleet), ARG Tarawa (6 battalions) in the Sea of Japan,
    // 7th Fleet North's other sectors on Defend, only North looking; Niigata (blue's, in the Sea of Japan) taken by red now (Invasions.Capture:
    // "Niigata has fallen to the enemy.", its day kept). `turn`: North's rotation (0 amphibious, 1 sea control, 2 fleet action).
    private static (CampaignSim Sim, BaseDefinition Lost) Career(int turn, bool fall = true, Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
            edit?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        sim.State.Mode = CampaignMode.Career;
        CommandTree tree = sim.State.Command;
        Assert.True(DynamicCampaignMod.Core.Sim.Career.SetPlayerNode(sim.State, NodeOf(sim, Group(sim, "CVBG Enterprise")), tell: false) == null, "(his post, in another fleet)");
        tree.Sync(sim.State);
        tree.AssignToSector(sim.State, Group(sim, "ARG Tarawa").Id, "sea_of_japan");
        CommandNode north = North(sim);
        foreach (CommandNode r in tree.SectorsOf(north).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(north);
        north.OperationsRun = turn;
        BaseDefinition lost = sim.State.Base("niigata");
        Assert.True(Invasions.WasOurs(lost, "blue") && sim.State.Sectors.SectorAt(sim.State.Position(lost)) == "sea_of_japan", "(Niigata: ours, in the Sea of Japan)");
        if (fall)
            sim.Invasions.Capture(lost, "red", new List<GroundUnit>());
        return (sim, lost);
    }

    // Only North looks again (its turn among the automatic fleets).
    private static void NorthsTurn(CampaignSim sim)
    {
        CommandTree tree = sim.State.Command;
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(North(sim));
    }

    private static string Planned(CampaignSim sim, BaseDefinition b) =>
        $"{North(sim).Commander} ({Commanders.TitleOr(sim.State, North(sim))}): planning to retake {b.name}.";

    private static string CalledOff(CampaignSim sim, BaseDefinition b) =>
        $"{North(sim).Commander} ({Commanders.TitleOr(sim.State, North(sim))}): the retake of {b.name} is called off.";

    private static int Said(CampaignSim sim, string line) => sim.State.Messages.Count(m => m.SideId == "blue" && m.Text == line);

    private static string Held(CampaignSim sim) =>
        string.Join("; ", sim.State.Command.Held.Select(h => $"{h.Operation.Name} {h.Operation.Template} {string.Join("/", h.Phases.Select(p => $"{p.Kind}:{p.BaseId}"))}"));

    // --- Career ------------------------------------------------------------------------------------------------------------------

    // North's rotation would next give sea control; Niigata fallen: North plans the retake of Niigata instead (blockade, then the landing,
    // ARG Tarawa promised), said once, and its rotation keeps its turn (sea control comes next). Off: sea control, nothing said.
    public static void ARetakeComesBeforeTheRotation() => Run(() =>
    {
        foreach (bool rule in new[] { false, true })
        {
            Admiralty.RetakeFirst = rule;
            var (sim, lost) = Career(turn: 1);
            CommandTree tree = sim.State.Command;
            Round(sim);
            HeldOperation held = tree.Held.Single(h => h.HolderId == North(sim).Id);
            Console.WriteLine($"RETAKEFIRST rule {(rule ? "on" : "off")}: {Held(sim)}; rotation at {North(sim).OperationsRun}; said {Said(sim, Planned(sim, lost))}");
            if (!rule)
            {
                Assert.True(held.Operation.Template == OperationTemplate.SeaControl && Said(sim, Planned(sim, lost)) == 0, $"rule off: the rotation's sea control, nothing said ({Held(sim)})");
                continue;
            }
            Assert.True(held.Operation.Template == OperationTemplate.Amphibious && held.Phases.Count == 2 && held.Phases[0].Kind == OrderKind.Blockade
                        && held.Phases[1].Kind == OrderKind.CapturePort && held.Phases[1].BaseId == lost.id, $"the retake of Niigata ({Held(sim)})");
            Assert.True(held.Phases[1].LandingGroupId == Group(sim, "ARG Tarawa").Id, "its landing group promised");
            Assert.True(Said(sim, Planned(sim, lost)) == 1, $"said once ({string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(4))})");
            Assert.True(North(sim).OperationsRun == 1, $"the rotation keeps its turn ({North(sim).OperationsRun})");
            SideMessage line = sim.State.Messages.Last(m => m.Text == Planned(sim, lost));
            Assert.True(line.Level == MessageLevel.Routine && line.Stop == FastForwardStop.None, $"routine, no stop ({line.Level}, {line.Stop})");
            Round(sim);
            Assert.True(Said(sim, Planned(sim, lost)) == 1 && tree.Held.Count(h => h.HolderId == North(sim).Id) == 1, "not twice, not a second for the fleet");
            // (Called off (its deadline gone): said once, the 24 h wait begun; then the rotation's own turn, sea control, unless Niigata
            // is still lost: the retake again, said again.)
            held.Phase.Deadline = sim.State.Now;
            Round(sim);
            Assert.True(!tree.Held.Contains(held) && Said(sim, CalledOff(sim, lost)) == 1, $"called off, said once ({Said(sim, CalledOff(sim, lost))})");
            Assert.True(North(sim).NextOperation == sim.State.Now.AddHours(Admiralty.HeldCooldownHours), "the 24 h wait");
            NorthsTurn(sim);
            Round(sim);
            Assert.True(tree.Held.Count(h => h.HolderId == North(sim).Id) == 0, "nothing within the 24 h");
            sim.State.BaseOwner[lost.id] = "blue";
            North(sim).NextOperation = sim.State.Now;
            NorthsTurn(sim);
            Round(sim);
            Assert.True(tree.Held.Single(h => h.HolderId == North(sim).Id).Operation.Template == OperationTemplate.SeaControl, $"Niigata ours again: the rotation's sea control next ({Held(sim)})");
            Assert.True(Said(sim, CalledOff(sim, lost)) == 1, "the called-off line not again");
        }
    });

    // At the cap (five held on the side) no retake is planned, nor said; one fewer, it is.
    public static void TheCapStillHolds() => Run(() =>
    {
        var (sim, lost) = Career(turn: 1);
        CommandTree tree = sim.State.Command;
        for (int i = 0; i < Admiralty.MaxHeldOperations; i++)
            tree.Held.Add(new HeldOperation
            {
                HolderId = tree.Root.Id, Operation = new AdmiraltyOperation { Id = 900 + i, Name = "X", SideId = "blue" },
                Phases = { new AdmiraltyOrder { Status = OrderStatus.Active, Deadline = sim.State.Now.AddDays(9), Kind = OrderKind.Barrier, Required = 24, Title = "X phase 1: hold", Area = new GeoPoint(0, 0), AreaNm = 1 } },
            });
        Round(sim);
        Assert.True(!tree.Held.Any(h => h.HolderId == North(sim).Id) && Said(sim, Planned(sim, lost)) == 0, $"at the cap: none ({Held(sim)})");
        tree.Held.RemoveAt(0);
        NorthsTurn(sim);
        Round(sim);
        Assert.True(tree.Held.Any(h => h.HolderId == North(sim).Id && h.Phases.Last().BaseId == lost.id) && Said(sim, Planned(sim, lost)) == 1, $"below it: the retake ({Held(sim)})");
    });

    // (DECISIONS TAKEN: the existing need for a landing group stays) No landing group of North's at all: no retake is planned and nothing is
    // said; the rotation goes on as before (sea control), on and off alike.
    public static void NoLandingGroupNoRetake() => Run(() =>
    {
        var seen = new List<string>();
        foreach (bool rule in new[] { false, true })
        {
            Admiralty.RetakeFirst = rule;
            var (sim, lost) = Career(turn: 1);
            sim.State.TaskForces.Remove(Group(sim, "ARG Tarawa"));
            sim.State.Command.Sync(sim.State);
            Round(sim);
            string what = $"{string.Join("; ", sim.State.Command.Held.Select(h => h.Operation.Template))}; said {Said(sim, Planned(sim, lost))}";
            Console.WriteLine($"RETAKENOLANDING rule {(rule ? "on" : "off")}: {what}");
            Assert.True(sim.State.Command.Held.Single(h => h.HolderId == North(sim).Id).Operation.Template == OperationTemplate.SeaControl && Said(sim, Planned(sim, lost)) == 0, what);
            seen.Add(what);
        }
        Assert.True(seen[0] == seen[1], $"as before ({string.Join(" / ", seen)})");
    });

    // The other commands' list (his post a fleet's, 7th Fleet South): the retake reads "Retake Niigata" where a landing reads "Take a port";
    // its landing phase with its group lost meanwhile: "Waiting for a landing group", as today. A landing on a port that was never ours: "Take a port".
    public static void TheListNamesTheRetake() => Run(() =>
    {
        var (sim, lost) = Career(turn: 1);
        CommandTree tree = sim.State.Command;
        Round(sim);
        HeldOperation held = tree.Held.Single(h => h.HolderId == North(sim).Id);
        CommandNode south = tree.Fleets.First(f => f != North(sim) && f.Level == CommandLevel.Fleet);
        Assert.True(DynamicCampaignMod.Core.Sim.Career.SetPlayerNode(sim.State, south, tell: false) == null, "(his post: another fleet)");
        tree.Sync(sim.State);
        OtherOperation row = sim.Admiralty.OtherOperations().Single(o => o.Held == held);
        Console.WriteLine($"RETAKELIST: {row.Fleet} | {row.Code} | {row.Type} | {row.PhaseLine} | {row.Doing} | {row.Target} | {row.TargetLine}");
        Assert.True(row.Type == "Retake Niigata", row.Type);
        // (The blockade done, the landing's turn; its group lost meanwhile.)
        held.Phases[0].Status = OrderStatus.Completed;
        held.Current = 1;
        held.Phases[1].Status = OrderStatus.Active;
        held.Phases[1].Deadline = sim.State.Now.AddDays(5);
        sim.State.TaskForces.Remove(Group(sim, "ARG Tarawa"));
        row = sim.Admiralty.OtherOperations().Single(o => o.Held == held);
        Console.WriteLine($"RETAKELIST waiting: {row.Type} | {row.PhaseLine} | {row.Doing}");
        Assert.True(row.Type == "Retake Niigata" && row.Doing == "Waiting for a landing group", $"{row.Type}, {row.Doing}");
        // (A port never ours: as before.)
        held.Phases[1].BaseId = "vladivostok";
        Assert.True(sim.Admiralty.OtherOperations().Single(o => o.Held == held).Type == "Take a port", "a port never ours: \"Take a port\"");
    });

    // Two lost bases, Niigata and Maizuru: the first retake is CaptureOffer's first (its own lost bases, the nearest to a naval base of ours
    // first); retaken ("<base> is ours.", the operation done, no called-off line), the next retake after the 24 h is the other.
    public static void TheSecondLostBaseComesNext() => Run(() =>
    {
        var (sim, niigata) = Career(turn: 1);
        CommandTree tree = sim.State.Command;
        BaseDefinition maizuru = sim.State.Base("maizuru");
        sim.Invasions.Capture(maizuru, "red", new List<GroundUnit>());
        AdmiraltyOrder first = sim.Invasions.CaptureOffer(sim.AI.View("blue"), b => sim.State.Sectors.SectorAt(sim.State.Position(b)) == "sea_of_japan");
        Round(sim);
        HeldOperation held = tree.Held.Single(h => h.HolderId == North(sim).Id);
        BaseDefinition one = sim.State.Base(held.Phases.Last().BaseId), other = one == niigata ? maizuru : niigata;
        Console.WriteLine($"RETAKETWO: first {one.name} (CaptureOffer's first {first?.BaseId}), then {other.name}; {Held(sim)}");
        Assert.True((one == niigata || one == maizuru) && one.id == first?.BaseId, $"CaptureOffer's first ({one.id}, {first?.BaseId})");
        // (The blockade done, its landing's turn; retaken by its landing.)
        held.Phases[0].Status = OrderStatus.Completed;
        held.Current = 1;
        held.Phases[1].Status = OrderStatus.Active;
        held.Phases[1].Deadline = sim.State.Now.AddDays(5);
        sim.Invasions.Capture(one, "blue", new List<GroundUnit>());
        Assert.True(sim.State.Messages.Any(m => m.Text == $"{one.name} is ours."), "\"... is ours.\"");
        Round(sim);
        Assert.True(held.Operation.Status == OrderStatus.Completed && Said(sim, CalledOff(sim, one)) == 0, $"done, nothing called off ({held.Operation.Status})");
        North(sim).NextOperation = sim.State.Now;
        NorthsTurn(sim);
        Round(sim);
        HeldOperation next = tree.Held.Single(h => h.HolderId == North(sim).Id);
        Assert.True(next.Phases.Last().BaseId == other.id && Said(sim, Planned(sim, other)) == 1, $"then the other ({Held(sim)})");
    });

    // Saved and loaded with the retake planned, and with Niigata fallen before the plan: the next rounds the same.
    public static void ARetakeSavesAndLoads() => Run(() =>
    {
        var (sim, lost) = Career(turn: 1);
        CampaignSim again = Reloaded(sim);
        foreach (CampaignSim s in new[] { sim, again })
        {
            NorthsTurn(s);
            Round(s);
        }
        string Of(CampaignSim s) => $"{Held(s)} || {string.Join(" | ", s.State.Messages.Where(m => m.SideId == "blue").Select(m => m.Text).TakeLast(3))} || {North(s).OperationsRun}";
        Console.WriteLine($"RETAKESAVE kept: {Of(sim)}");
        Console.WriteLine($"RETAKESAVE loaded: {Of(again)}");
        Assert.True(Of(sim) == Of(again) && Held(sim).Contains("CapturePort:niigata"), "the same plan after a load");
        CampaignSim third = Reloaded(sim);
        foreach (CampaignSim s in new[] { sim, third })
        {
            s.State.Command.Held.Single(h => h.HolderId == North(s).Id).Phase.Deadline = s.State.Now;
            Round(s);
        }
        Assert.True(Of(sim) == Of(third) && Said(third, CalledOff(third, lost)) == 1, $"the same end after a load ({Of(third)})");
    });

    private static CampaignSim Reloaded(CampaignSim sim)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "B6", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"read ({refused})");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Sectors ??= SectorMap.For(Pacific);
        again.State.Command.Sync(again.State);
        again.Admiralty.BeachChance = sim.Admiralty.BeachChance;
        return again;
    }

    // --- Theatre Commander -------------------------------------------------------------------------------------------------------

    // Theatre Commander, ARG Tarawa (6 battalions) at Sasebo, Niigata taken by red now; no beach in place of a port (BeachChance 0).
    // `rotation`: that many operations of his offered before (ended), so that the board's turn begins further on (Admiralty.InTurn: 2, sea
    // control first, the amphibious operation last).
    private static (CampaignSim Sim, BaseDefinition Lost) Theatre(bool fall = true, bool landingGroup = true, int rotation = 0)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        sim.Admiralty.BeachChance = 0;
        if (!landingGroup)
            sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && sim.Invasions.Battalions(t) > 0);
        for (int i = 0; i < rotation; i++)
            sim.State.Operations.Add(new AdmiraltyOperation { Id = sim.State.NextId(), SideId = "blue", Name = "EARLIER", Template = OperationTemplate.SeaControl, Status = OrderStatus.Completed,
                                                              Offered = sim.State.Now.AddDays(-3), Issued = sim.State.Now.AddDays(-3) });
        BaseDefinition lost = sim.State.Base("niigata");
        if (fall)
            sim.Invasions.Capture(lost, "red", new List<GroundUnit>());
        return (sim, lost);
    }

    private static string Board(CampaignSim sim, List<AdmiraltyOperation> board) =>
        string.Join(" | ", board.Select(o => $"{o.Name} {o.Template} \"{sim.Admiralty.RetakeName(o) ?? OrderBriefing.TemplateName(o.Template)}\": {o.Summary}"));

    // Niigata fallen, the board's turn beginning at sea control (the amphibious operation last): the next board's first offer is "Retake
    // Niigata" (its kind on the card, its landing phase "retake Niigata", its summary with the day it fell); at most three offers, of different
    // kinds, the amphibious one the retake; the board's other offers as the rotation gives them. Off: the amphibious operation at its turn,
    // after sea control. Accepted: the amphibious phases as ever, the blockade first, its pay as the amphibious operation's.
    public static void TheBoardOffersTheRetakeFirst() => Run(() =>
    {
        var boards = new List<List<AdmiraltyOperation>>();
        var sims = new List<CampaignSim>();
        foreach (bool rule in new[] { false, true })
        {
            Admiralty.RetakeFirst = rule;
            var (sim, lost) = Theatre(rotation: 2);
            List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard("blue");
            Console.WriteLine($"RETAKEBOARD rule {(rule ? "on" : "off")}: {Board(sim, board)}");
            Assert.True(board.Count <= Admiralty.BoardSize && board.Select(o => o.Template).Distinct().Count() == board.Count, $"at most three, of different kinds ({Board(sim, board)})");
            boards.Add(board);
            sims.Add(sim);
        }
        List<AdmiraltyOperation> off = boards[0], on = boards[1];
        CampaignSim with = sims[1];
        BaseDefinition niigata = with.State.Base("niigata");
        AdmiraltyOperation offAmphibious = off.FirstOrDefault(o => o.Template == OperationTemplate.Amphibious);
        Assert.True(off.Count > 1 && off[0].Template != OperationTemplate.Amphibious && offAmphibious != null, $"rule off: the amphibious operation at its turn, not first ({Board(sims[0], off)})");
        AdmiraltyOperation retake = on[0];
        List<AdmiraltyOrder> phases = with.Admiralty.PhasesOf(retake).ToList();
        Assert.True(retake.Template == OperationTemplate.Amphibious && with.Admiralty.RetakeName(retake) == "Retake Niigata", $"first: Retake Niigata ({Board(with, on)})");
        Assert.True(phases.Count == 2 && phases[0].Kind == OrderKind.Blockade && phases[1].Kind == OrderKind.CapturePort && phases[1].BaseId == niigata.id
                    && phases[1].Title.EndsWith(": retake Niigata"), string.Join(", ", phases.Select(p => p.Title)));
        string day = TimeText.Day(with.State.CapturedAt[niigata.id]);
        Assert.True(retake.Summary == $"retake Niigata from the sea: the port blockaded, then a landing. Niigata fell to the enemy on {day}.", retake.Summary);
        Assert.True(on.Count(o => o.Template == OperationTemplate.Amphibious) == 1, "the amphibious kind once");
        // (The rest of the board: the rotation's own, less the amphibious turn the retake took.)
        List<OperationTemplate> others = off.Where(o => o.Template != OperationTemplate.Amphibious).Select(o => o.Template).ToList();
        List<OperationTemplate> onOthers = on.Skip(1).Select(o => o.Template).ToList();
        Assert.True(onOthers.SequenceEqual(others.Take(onOthers.Count)) && onOthers.Count == Math.Min(others.Count, Admiralty.BoardSize - 1),
                    $"the others as the rotation gives them ({string.Join(", ", others)} / {string.Join(", ", onOthers)})");
        // (Accepted: the blockade first, as any amphibious operation; pay as ever.)
        Assert.True(with.Admiralty.Accept(retake) == null && phases[0].Status == OrderStatus.Active && phases[1].Status == OrderStatus.Pending, $"under way ({phases[0].Status}, {phases[1].Status})");
        List<AdmiraltyOrder> offPhases = sims[0].Admiralty.PhasesOf(offAmphibious).ToList();
        Assert.True(phases.Select(p => (p.RewardPoints, p.RewardRenown, p.PenaltyRenown, p.DurationHours)).SequenceEqual(offPhases.Select(p => (p.RewardPoints, p.RewardRenown, p.PenaltyRenown, p.DurationHours)))
                    && retake.BonusPoints == offAmphibious.BonusPoints && retake.BonusRenown == offAmphibious.BonusRenown && retake.PenaltyRenown == offAmphibious.PenaltyRenown,
                    "the amphibious operation's pay and times");
        Assert.True(with.State.NextOperation == with.State.Now.AddHours(Admiralty.OperationCooldownHours), "the next board after the cooldown, as ever");
    });

    // Every amphibious offer of his reads one way throughout: on a lost base "retake" (its kind, its landing phase, its summary with
    // the day it fell), whether it comes first (the rule), at the amphibious turn of the rotation (the rule off) or alone (OfferOperation); on a
    // base never ours "take" throughout.
    public static void AnOfferReadsRetakeOrTakeThroughout() => Run(() =>
    {
        void Reads(CampaignSim sim, AdmiraltyOperation op, string how, bool retake)
        {
            Assert.True(op != null && op.Template == OperationTemplate.Amphibious, $"{how}: an amphibious offer ({op?.Template})");
            AdmiraltyOrder capture = sim.Admiralty.PhasesOf(op).Last();
            BaseDefinition port = sim.State.Base(capture.BaseId);
            string kind = sim.Admiralty.RetakeName(op) ?? OrderBriefing.TemplateName(op.Template);
            Console.WriteLine($"RETAKEWORDS {how}: \"{kind}\" | {capture.Title} | {op.Summary}");
            string word = retake ? "retake" : "take";
            Assert.True(kind == (retake ? $"Retake {port.name}" : OrderBriefing.TemplateName(OperationTemplate.Amphibious)) && capture.Title.EndsWith($": {word} {port.name}")
                        && op.Summary.StartsWith($"{word} {port.name} from the sea: the port blockaded, then a landing.")
                        && op.Summary.Contains("fell to the enemy on") == (retake && sim.State.CapturedAt.ContainsKey(port.id)), $"{how}: \"{word}\" throughout");
        }
        // (The rotation's turn: the rule off, the turn beginning at sea control, the amphibious offer after it.)
        Admiralty.RetakeFirst = false;
        var (turn, _) = Theatre(rotation: 2);
        Reads(turn, turn.Admiralty.OfferBoard("blue").First(o => o.Template == OperationTemplate.Amphibious), "the rotation's turn", retake: true);
        Admiralty.RetakeFirst = true;
        var (alone, _) = Theatre();
        Reads(alone, alone.Admiralty.OfferOperation("blue", OperationTemplate.Amphibious), "OfferOperation", retake: true);
        var (never, _) = Theatre(fall: false);
        Reads(never, never.Admiralty.OfferOperation("blue", OperationTemplate.Amphibious), "a base never ours", retake: false);
    });

    // No group of his carries battalions: no retake on the board, nothing said, the board as with the rule off.
    public static void NoLandingGroupNoRetakeOnTheBoard() => Run(() =>
    {
        var seen = new List<string>();
        foreach (bool rule in new[] { false, true })
        {
            Admiralty.RetakeFirst = rule;
            var (sim, _) = Theatre(landingGroup: false);
            List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard("blue");
            string what = string.Join(", ", board.Select(o => $"{o.Template}:{sim.Admiralty.RetakeName(o)}"));
            Console.WriteLine($"RETAKEBOARDNONE rule {(rule ? "on" : "off")}: {what}");
            Assert.True(board.All(o => sim.Admiralty.RetakeName(o) == null), $"no retake ({what})");
            seen.Add(what);
        }
        Assert.True(seen[0] == seen[1], $"as before ({string.Join(" / ", seen)})");
    });

    // The board as it comes in the game: Niigata fallen, his next board (Admiralty.Update, its time come) has the retake first; the time to the
    // next board as ever. Saved and loaded between the fall and the board: the same board.
    public static void TheNextBoardInTheGameAndAcrossASave() => Run(() =>
    {
        var (sim, _) = Theatre();
        CampaignSim again = Reloaded(sim);
        var seen = new List<string>();
        foreach (CampaignSim s in new[] { sim, again })
        {
            s.State.NextOperation = s.State.Now;
            s.Admiralty.Update(0);
            List<AdmiraltyOperation> board = s.State.Operations.Where(o => o.SideId == "blue" && o.Status == OrderStatus.Offered && o.Template != OperationTemplate.CounterLanding).ToList();
            // (The retake compared across the save; the sea control after it reads the lanes, which a sim made from a save has not drawn
            // before its first step: not this rule's.)
            string what = Board(s, board.Take(1).ToList());
            Console.WriteLine($"RETAKEUPDATE: {what}; next board {TimeText.At(s.State.NextOperation)}");
            Assert.True(board.Count > 0 && s.Admiralty.RetakeName(board[0]) == "Retake Niigata", $"the retake first ({what})");
            Assert.True(s.State.NextOperation == s.State.Now.AddHours(Admiralty.OperationCooldownHours), "the next board after the cooldown");
            seen.Add(what);
        }
        Assert.True(seen[0] == seen[1], $"the same across a save ({string.Join(" / ", seen)})");
    });

    // In Career his board is his superior's: no retake offered first by this rule, and none named so.
    public static void InCareerHisBoardIsUnchanged() => Run(() =>
    {
        var seen = new List<string>();
        foreach (bool rule in new[] { false, true })
        {
            Admiralty.RetakeFirst = rule;
            var (sim, _) = Career(turn: 1);
            Assert.True(DynamicCampaignMod.Core.Sim.Career.SetPlayerNode(sim.State, North(sim), tell: false) == null, "(his post: 7th Fleet North)");
            sim.State.Command.Sync(sim.State);
            List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard("blue");
            string what = string.Join(", ", board.Select(o => $"{o.Template}:{sim.Admiralty.RetakeName(o)}:{o.Summary}"));
            Console.WriteLine($"RETAKECAREERBOARD rule {(rule ? "on" : "off")}: {what}");
            Assert.True(board.All(o => sim.Admiralty.RetakeName(o) == null), what);
            seen.Add(what);
        }
        Assert.True(seen[0] == seen[1], $"as before ({string.Join(" / ", seen)})");
    });
}
