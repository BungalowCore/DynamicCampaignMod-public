using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package U: views 8, 7 and 9) What the INTELLIGENCE window's boards give for
// them (Core/Intel/IntelBoard, Sim/EnemyCommanders, Intel/SatelliteWatch):
// - (a) an enemy admiral lost with his flagship: his dossier closed (LOST, "Lost with <ship>, <date>", the reason, "closed <date>", the loss as
//   his career's last line with who sank her and where, kept in the save; an older save's loss without that note), struck through as LOST in
//   the order of battle;
// - (b) the traits note: "some shape his choices, none his strength";
// - (c) SATELLITES: no EMCON advice, the ELINT row's shorter words.
internal static class LostAdmiralTests
{
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        }, commanderTraits: true);
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    // A battle against a red group with a commander, its flagship sunk by our group: he is met in it (IntelReports.BattleEvidence) and lost.
    private static (CampaignSim Sim, CommanderPerson Him, TaskForce Ours, string Ship, GeoPoint Where, TaskForce Enemy) SinkHisFlagship()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        TaskForce enemy = state.TaskForces.First(t => t.SideId == "red" && EnemyCommanders.OfGroup(state, t.Id) != null && t.Ships.Count >= 2);
        TaskForce ours = state.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count >= 1);
        CommanderPerson him = EnemyCommanders.OfGroup(state, enemy.Id);
        state.IntelReports.Of("blue").Dossiers.Remove(him.Id);
        EnemyPost post = EnemyCommanders.Of(state).PostOfGroup(enemy.Id);
        Hull flagship = enemy.Ships.First(h => h.Id == post.FlagshipHullId);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 88001, Point = enemy.Position, PlayerSideId = "blue", EnemySideId = "red", At = state.Now } };
        plan.Units.Add(new BattleUnit { Tag = "e1", SideId = "red", TaskForce = enemy, Hull = flagship, UnitIni = flagship.UnitIni, Kind = BattleUnitKind.Ship });
        plan.Units.Add(new BattleUnit { Tag = "o1", SideId = "blue", TaskForce = ours, Hull = ours.Ships[0], UnitIni = ours.Ships[0].UnitIni, Kind = BattleUnitKind.Ship, GroupName = ours.Name });
        EnemyCommanders.AfterBattle(state, sim.Catalog, plan, new HashSet<string> { "e1" });
        string ship = flagship.Name ?? sim.Catalog.DisplayName(flagship.UnitIni) ?? flagship.UnitIni;
        return (sim, him, ours, ship, plan.Engagement.Point, enemy);
    }

    // (View 8: "his dossier keeps saying NOT CAPTURED and 'Whereabouts unknown' ... It becomes a closed record") His flagship sunk
    // by our group: LOST, the status line "Lost with <ship>, <date>", the reason in one line, "closed <date>" for his record (frozen: a later
    // battle against his old group counts nothing for him), the loss first in his career with "sunk by <our group>, <where>", the traits note
    // closed, the first unknown trait card "The record is closed: nothing more will be learnt.", the others empty.
    public static void ALostAdmiralsDossierIsClosed()
    {
        var (sim, him, ours, ship, where, group) = SinkHisFlagship();
        CampaignState state = sim.State;
        Assert.True(him.Status == CommanderStatus.Lost, "(lost with his flagship)");
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, him.Id, sim.Catalog);
        string day = TimeText.Day(state.Now);
        Assert.True(view != null && view.Lost && !view.Captured && view.Status == "LOST", $"LOST ({view?.Status})");
        Assert.True(view.StatusLine == $"Lost with {ship}, {day} {state.Now.Year}", view.StatusLine);
        Assert.True(view.CaptureNote == "his flagship was sunk and he was not among the survivors we picked up", view.CaptureNote);
        Assert.True(view.Closed == $"closed {day}", view.Closed);
        var last = view.Career[0];
        string place = CampaignLogs.Place(state, where);
        Assert.True(last.When == day && last.What == $"Lost with {ship}" && last.Note == $"sunk by {ours.Name}, {place}", $"{last.When} | {last.What} | {last.Note}");
        Assert.True(view.Career.Count == 3 && view.Career[2].What == "?", "then the post we knew him at, then the unknown before");
        Assert.True(view.TraitsNote.EndsWith("learnt from evidence; the record is closed") && !view.TraitsNote.Contains("shape"), view.TraitsNote);
        List<IntelBoard.TraitCard> unknown = view.Traits.Where(t => !t.Known).ToList();
        Assert.True(unknown.Count > 0 && unknown[0].Text == "The record is closed: nothing more will be learnt." && unknown.Skip(1).All(t => t.Text == ""),
            $"the unknown cards ({unknown.Count}: {unknown.FirstOrDefault()?.Text})");
        Assert.True(view.Traits.All(t => !t.Text.Contains("Fight his forces")), "no hint to learn more");
        // His record frozen: his old group fights us again, nothing more counted for him.
        Dossier d = state.IntelReports.Of("blue").Dossiers[him.Id];
        int battles = d.Battles;
        var again = new BattlePlan { Engagement = new Engagement { Id = 88002, Point = group.Position, PlayerSideId = "blue", EnemySideId = "red", At = state.Now } };
        again.Units.Add(new BattleUnit { Tag = "e2", SideId = "red", TaskForce = group, Hull = group.Ships[0], UnitIni = group.Ships[0].UnitIni, Kind = BattleUnitKind.Ship });
        EnemyCommanders.RecordAgainstUs(state, again, new HashSet<string> { "e2" });
        Assert.True(d.Battles == battles, $"his record closed ({battles} -> {d.Battles})");
    }

    // (View 8: "In the list he is struck through with a LOST tag, like a captured one") His line in the order of battle, under
    // "Other commanders met": Lost, not Captured; taken from her survivors after all, CAPTURED wins in the list and the dossier.
    public static void ALostAdmiralIsStruckThroughAsLost()
    {
        var (sim, him, _, ship, _, _) = SinkHisFlagship();
        CampaignState state = sim.State;
        IntelBoard.OrbatLine line = IntelBoard.Orbat(state).Single(l => l.PersonId == him.Id);
        Assert.True(line.Met && line.Lost && !line.Captured && line.Rest, $"struck through as LOST ({line.Name}: lost {line.Lost}, captured {line.Captured}, rest {line.Rest})");
        Assert.True(IntelBoard.Orbat(state).Where(l => l.PersonId != him.Id && l.Met).All(l => !l.Lost), "no other line LOST");
        EnemyCommanders.Capture(state, him, "blue", ship);
        line = IntelBoard.Orbat(state).Single(l => l.PersonId == him.Id);
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, him.Id, sim.Catalog);
        Assert.True(line.Captured && !line.Lost && view.Status == "CAPTURED" && !view.Lost && view.Closed == "", $"captured after all: CAPTURED ({view.Status})");
    }

    // (Save rule) The "sunk by" note kept through a save; an older save's loss (Lose without it, as the post was ended before P8) shows the
    // loss alone: "Lost with <ship>", no note.
    public static void ALostAdmiralFromAnOlderSaveHasNoSunkByNote()
    {
        var (sim, him, ours, _, _, _) = SinkHisFlagship();
        CampaignState state = sim.State;
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Test", PlayerSideId = state.PlayerSideId };
        string saved = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
        CommanderPost kept = loaded?.EnemyCommand?.Staff.Person(him.Id)?.Career.LastOrDefault();
        Assert.True(kept != null && kept.SunkBy == ours.Name && kept.SunkWhere != null && kept.Ended.StartsWith("lost with"), $"kept through a save ({refused}; {kept?.SunkBy})");
        // An older save's: a loss with no note.
        CampaignSim other = World();
        CampaignState s = other.State;
        EnemyPost post = EnemyCommanders.Of(s).Posts.First(p => p.Kind == EnemyPost.TaskForceKind && EnemyCommanders.PersonOf(s, p) != null);
        CommanderPerson man = EnemyCommanders.PersonOf(s, post);
        IntelReports.Meet(s, "blue", man, "report B2", post.Title);
        EnemyCommanders.Lose(s, post, "Kirov");
        IntelBoard.DossierView view = IntelBoard.DossierOf(s, man.Id, other.Catalog);
        Assert.True(view.Lost && view.Career[0].What == "Lost with Kirov" && view.Career[0].Note == "" && view.StatusLine.StartsWith("Lost with Kirov, "),
            $"the loss alone ({view.Career[0].What} | {view.Career[0].Note} | {view.StatusLine})");
    }

    // ((b): "...some shape his choices, none his strength") A commander met and not lost: the traits note no longer says none of them
    // steers the enemy.
    public static void TheDossierNoteSaysSomeTraitsShapeChoices()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        EnemyPost fleet = EnemyCommanders.Of(state).Posts.First(p => p.Kind == EnemyPost.FleetKind);
        CommanderPerson admiral = EnemyCommanders.PersonOf(state, fleet);
        IntelReports.Meet(state, "blue", admiral, "report B2", fleet.Title);
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, admiral.Id, sim.Catalog);
        Assert.True(view.TraitsNote.EndsWith("known · learnt from evidence; some shape his choices, none his strength") && !view.TraitsNote.Contains("steers"), view.TraitsNote);
        Assert.True(!view.Lost && view.Status == "NOT CAPTURED" && view.Closed == "" && view.Traits.Where(t => !t.Known).Take(1).All(t => t.Text.StartsWith("Fight his forces")),
            "not lost: the dossier as before");
    }

    // ((c), view 9: "the EMCON advice box and its buttons go; the ELINT row's 'sees' text becomes 'hears radiating groups and radar
    // sites'; the 'our groups under it' note becomes 'radiating groups are heard'") An enemy ELINT pass over our radiating group: those words, no
    // EMCON advice anywhere in the timetable, and the board has no hint to give any more.
    public static void TheSatellitesTabGivesNoEmconAdvice()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = new GeoPoint(25, 135);
        desron.Emcon = EmconSetting.Full;
        SatellitePass Over(Satellite sat, double hours, bool player)
        {
            var track = Enumerable.Range(-5, 11).Select(i => GeoPoint.Offset(desron.Position, 0, 120 * i)).ToList();
            return SatelliteOrbits.PassAlong(sat, track, sim.State.Now.AddHours(hours), player);
        }
        List<Satellite> red = SatelliteOrbits.SetOf(sim.State, sim.State.Definition.Side("red"));
        var passes = new List<SatellitePass> { Over(red.First(s => s.Kind == SatelliteKind.Elint), 1, false), Over(red.First(s => s.Kind == SatelliteKind.Radar), 2, false) };
        List<IntelBoard.PassLine> lines = IntelBoard.Passes(sim, passes);
        IntelBoard.PassLine elint = lines.Single(l => l.Kind == SatelliteKind.Elint);
        Assert.True(elint.Warn && elint.Sees == "hears radiating groups and radar sites" && elint.OverNote == "radiating groups are heard", $"{elint.Sees} | {elint.OverNote}");
        foreach (IntelBoard.PassLine l in lines)
            Assert.True(!l.Sees.Contains("EMCON Off") && !l.OverNote.Contains("EMCON Off"), $"{l.Name}: no EMCON advice ({l.Sees} | {l.OverNote})");
        Assert.True(typeof(IntelBoard).GetMethod("EmconHint", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static) == null, "no EMCON hint left to show");
    }
}
