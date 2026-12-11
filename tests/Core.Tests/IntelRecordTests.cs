using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Campaign editor, the Texts window) The intelligence reports' sentences moved
// out of the code into keyed sentences (Intel/IntelTexts, mod/texts/intel.json): every report must read exactly as it did. This test was
// written BEFORE the move and records what the code said then, for fixed seeds, over thousands of reports of every kind (groups at sea, ports
// and airfields, intentions with a plan, without one and gathering, dossier facts, named commanders, the three landing stages, the cable tap,
// the lines told to the player) and every sentence helper over a grid of its inputs (peaks, land offensives, landings on a port and a beach,
// the carrier's sailing, the Career's outside line, the Admiralty's own reports). fixtures/intel-texts.txt holds the record; RECORD_INTEL_TEXTS=1
// writes it again (only ever before a change of wording that is meant). ((Campaign editor 1.1, P0) The record is kept by the shared TextRecord
// helper now; the file and its variable are the same, the file unchanged to the byte.)
internal static class IntelRecordTests
{
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    public static void EveryReportReadsAsItDid()
    {
        var lines = new TextRecord("intel-texts");
        Made(lines);
        NoPlan(lines);
        Stages(lines);
        Tap(lines);
        Helpers(lines);
        lines.Check();
        Assert.True(lines.Count > 5000, $"{lines.Count} lines recorded");
    }

    // IntelReportTests' frozen world: East Asia's fleets and sectors under the fog, red's planning held.
    private static CampaignSim World(bool traits = false)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        }, commanderTraits: traits);
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static TaskForce AtSea(CampaignSim sim, int index, double hoursAgo)
    {
        List<TaskForce> red = sim.State.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null && t.Ships.Count >= 2).ToList();
        TaskForce group = red[index % red.Count];
        group.PortId = null;
        group.Route.Clear();
        group.Position = GeoPoint.Offset(new GeoPoint(35.0, 140.0 + index), 90, 60);
        group.SailedFrom = "vladivostok";
        group.SailedAt = sim.State.Now.AddHours(-hoursAgo);
        return group;
    }

    private static void Told(TextRecord lines, CampaignSim sim, string section)
    {
        foreach (SideMessage m in sim.State.Messages.Where(m => m.SideId == "blue"))
            lines.Add($"{section} told", m.Text);
    }

    // Reports of every kind with groups at sea (sailed lately or long ago, with and without a heading), a landing under way, commanders with
    // traits; red's reports on blue too.
    private static void Made(TextRecord lines)
    {
        CampaignSim sim = World(traits: true);
        for (int i = 0; i < 6; i++)
        {
            TaskForce t = AtSea(sim, i, i % 2 == 0 ? 3 : 40);
            if (i % 3 != 0)
                t.Route.Add(new RoutePoint { Point = GeoPoint.Offset(t.Position, 60 * i, 200) });
        }
        BaseDefinition target = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase);
        sim.State.AiSides["red"].Tasks.Add(new InvasionTask { Id = 99001, MoverId = AtSea(sim, 0, 3).Id, BaseId = target.id });
        string[] sources = { "SIGINT", "HUMINT", "Interrogation" };
        foreach (var grade in new[] { (0, 1), (1, 2), (2, 3), (3, 4), (4, 5), (5, 6) })
            for (int i = 0; i < 500; i++)
                if (sim.GradedReports.Make("blue", "red", new Random(grade.Item1 * 100000 + i), sources[i % 3], grade: grade) is IntelReport r)
                    lines.Add($"made {r.Grade} {r.Kind}", r.Text);
        for (int i = 0; i < 300; i++)
            if (sim.GradedReports.Make("red", "blue", new Random(700000 + i), sources[i % 3]) is IntelReport r)
                lines.Add($"red {r.Grade} {r.Kind}", r.Text);
        Told(lines, sim, "made");
    }

    // Intentions with no plan (no signs, a D-F guess) and with a landing gathering in port.
    private static void NoPlan(TextRecord lines)
    {
        CampaignSim sim = World();
        // (Ships come into a red port within the day: "ships gathering at".)
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "red" && t.PortId != null && t.Convoy == null).Take(2))
            t.InPortSince = sim.State.Now.AddHours(-2);
        foreach (var grade in new[] { (0, 1), (2, 3), (4, 5) })
            for (int i = 0; i < 100; i++)
                if (sim.GradedReports.Make("blue", "red", new Random(200000 + grade.Item1 * 1000 + i), "SIGINT", kind: ReportKind.BaseActivity, grade: grade) is IntelReport r)
                    lines.Add($"port {r.Grade}", r.Text);
        foreach (var grade in new[] { (0, 1), (2, 3), (3, 4), (4, 5), (5, 6) })
            for (int i = 0; i < 200; i++)
                if (sim.GradedReports.Make("blue", "red", new Random(300000 + grade.Item1 * 1000 + i), "HUMINT", kind: ReportKind.Intention, grade: grade) is IntelReport r)
                    lines.Add($"none {r.Grade}", r.Text);
        sim.State.AiSides["red"].EscortWait["vladivostok"] = sim.State.Now;
        foreach (var grade in new[] { (0, 1), (3, 4), (5, 6) })
            for (int i = 0; i < 200; i++)
                if (sim.GradedReports.Make("blue", "red", new Random(400000 + grade.Item1 * 1000 + i), "SIGINT", kind: ReportKind.Intention, grade: grade) is IntelReport r)
                    lines.Add($"gathering {r.Grade}", r.Text);
        Told(lines, sim, "none");
    }

    // The three landing stages (IntelReportTests.ALandingIsWarnedOfInThreeStages) over a few seeds: their reports and the lines told.
    private static void Stages(TextRecord lines)
    {
        double[] chances = IntelReports.LandingChances.ToArray();
        for (int i = 0; i < chances.Length; i++)
            IntelReports.LandingChances[i] = 1;
        try
        {
            for (int seed = 1; seed <= 25; seed++)
            {
                CampaignSim sim = World();
                sim.State.GroupSeed = seed;
                foreach (TaskForce t in sim.State.TaskForces)
                {
                    t.SailedAt = default;
                    t.InPortSince = default;
                }
                sim.AI.Memory("red").NextReact = DateTime.MaxValue;
                sim.AI.Memory("red").Tasks.Clear();
                sim.State.IntelReports ??= new ReportBook();
                BaseDefinition gathering = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.NavalBase);
                sim.State.AiSides["red"].EscortWait[gathering.id] = sim.State.Now;
                sim.GradedReports.Update();
                TaskForce landing = AtSea(sim, 0, 30);
                BaseDefinition target = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase).ElementAt(seed % 3);
                landing.Position = GeoPoint.Offset(sim.State.Position(target), 90, 2000);
                sim.State.AiSides["red"].Tasks.Add(new InvasionTask { Id = 99002, MoverId = landing.Id, BaseId = target.id });
                sim.State.IntelReports.NextTick = default;
                sim.GradedReports.Update();
                landing.Position = GeoPoint.Offset(sim.State.Position(target), 90, 60);
                sim.State.IntelReports.NextTick = default;
                sim.GradedReports.Update();
                foreach (IntelReport r in sim.State.IntelReports.Of("blue").Reports)
                    lines.Add($"stages {seed} {r.Grade}", r.Text);
                Told(lines, sim, $"stages {seed}");
            }
        }
        finally
        {
            chances.CopyTo(IntelReports.LandingChances, 0);
        }
    }

    // The cable tap live: a group sent after ours, and its daily report over a fortnight.
    private static void Tap(TextRecord lines)
    {
        CampaignSim sim = World(traits: true);
        for (int i = 0; i < 3; i++)
            AtSea(sim, i, 3 + 20 * i);
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        sim.State.CableTap.LiveUntil = sim.State.Now.AddDays(14);
        TaskForce ours = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0);
        sim.State.AiSides["red"].Tasks.Add(new InterceptTask { Id = 90001, TargetId = ours.Id });
        for (int h = 0; h < 24 * 14; h++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.GradedReports.Update();
        }
        foreach (IntelReport r in sim.State.IntelReports.Of("blue").Reports)
            lines.Add($"tap {r.Grade}", r.Text);
        Told(lines, sim, "tap");
    }

    // A sentence helper by name, called with these arguments; a campaign parameter first, when it has one, given none (the mod's sentences).
    private static string Call(Type type, object target, string name, params object[] args)
    {
        foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance).Where(m => m.Name == name))
        {
            ParameterInfo[] ps = m.GetParameters();
            bool withCampaign = ps.Length > 0 && ps[0].ParameterType == typeof(CampaignDefinition);
            object[] given = withCampaign ? new object[] { null }.Concat(args).ToArray() : args;
            if (given.Length > ps.Length || ps.Skip(given.Length).Any(p => !p.IsOptional))
                continue;
            object[] full = given.Concat(ps.Skip(given.Length).Select(p => p.DefaultValue)).ToArray();
            return (string)m.Invoke(m.IsStatic ? null : target, full);
        }
        throw new Exception($"no {type.Name}.{name} for {args.Length} arguments");
    }

    private static void Helpers(TextRecord lines)
    {
        Type reports = typeof(IntelReports);
        double[] hours = { 0.4, 5, 13, 30, 50, 90 };
        foreach (string words in new[] { "Signals intercept", "Cable tap" })
            foreach (double h in hours)
                foreach (bool vague in new[] { false, true })
                {
                    foreach (string sea in new[] { "Norwegian Sea", "the Sea of Japan" })
                        lines.Add("peak", Call(reports, null, "PeakText", words, sea, h, vague));
                    foreach (LandPlanKind kind in Enum.GetValues(typeof(LandPlanKind)))
                        lines.Add($"landplan {kind}", Call(reports, null, "LandPlanText", words, kind, "Hamburg", h, vague));
                    for (int stage = 1; stage <= 3; stage++)
                        foreach (bool beach in new[] { false, true })
                            lines.Add($"landing {stage} {beach}", Call(reports, null, "LandingText", words, stage, beach ? "the coast south of Den Helder" : "Sasebo", h, vague, beach));
                    foreach (bool gathering in new[] { false, true })
                        lines.Add($"intention {gathering}", Call(reports, null, "IntentionText", words, gathering, "Sasebo", h, vague));
                }
        foreach (string body in new[] { "Signals intercept: a surface group of 4 ships sailed from Vladivostok, heading SW.", "Agent report: a surface group of 1 ship off Sasebo" })
            lines.Add("named", Call(reports, null, "NamedText", body, "R-Adm.", "Sokolov"));
        lines.Add("named", Call(reports, null, "NamedText", "Agent report: an enemy naval force off Sasebo.", "", "Sokolov"));
        lines.Add("sailed", Call(reports, null, "SailedText", "Norfolk"));

        CampaignSim sim = World();
        BaseDefinition port = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase);
        foreach (var (warning, stage, baseId, place) in new[]
                 {
                     (WarningKind.Peak, 0, (string)null, "Norwegian Sea"), (WarningKind.Peak, 0, null, "the Sea of Japan"), (WarningKind.Peak, 0, null, (string)null),
                     (WarningKind.Landing, 2, port.id, null), (WarningKind.Landing, 3, port.id, null), (WarningKind.Landing, 2, null, "the coast south of Den Helder"),
                     (WarningKind.Landing, 3, null, "the coast south of Den Helder"), (WarningKind.Landing, 2, null, null), (WarningKind.Landing, 3, null, null),
                 })
            lines.Add("outside", IntelWarnings.OutsideLine(sim.State, new IntelReport { Warning = warning, LandingStage = stage, BaseId = baseId, Place = place, Reliability = 2, Credibility = 3 }));

        // (The Admiralty's own reports, Sim/AdmiraltyIntel: each source, submarines or not, right or wrong, one ship or several.)
        TaskForce surface = sim.State.TaskForces.First(t => t.SideId == "red" && t.Ships.Count >= 2 && t.Ships.All(s => !sim.Catalog.IsSubmarine(s.UnitIni)));
        TaskForce boats = sim.State.TaskForces.FirstOrDefault(t => t.SideId == "red" && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni))) ?? surface;
        foreach (string source in new[] { "our sensors", "agent", "satellite", "SOSUS", "signals" })
            foreach (bool subs in new[] { false, true })
                foreach (bool wrong in new[] { false, true })
                    foreach (int count in new[] { 1, 4 })
                        lines.Add($"admiralty {source}", Call(typeof(Admiralty), sim.Admiralty, "ReportText", source, subs ? boats : surface, subs, new GeoPoint(36.5, 131.0), count, wrong));
    }
}
