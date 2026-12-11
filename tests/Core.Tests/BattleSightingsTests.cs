using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, players (F6; nothing seen in a battle reached the campaign map). What our units see in a played battle
// becomes campaign contacts, at campaign positions, with the battle's time, identified if identified in it; the battle report
// names what we saw.
internal static class BattleSightingsTests
{
    // Open sea, the Philippine Sea far from land (AiInBattleTests.FarOut).
    private static readonly GeoPoint FarOut = new GeoPoint(25, 135);

    // DESRON 15 against four enemy groups at sea, none of them held as a contact: the Frunze Group, the East Sea Fleet Destroyer
    // Flotilla, the Kamchatka submarines and the Minsk Group. Lost: Frunze's second ship, East Sea's first, a Kamchatka submarine
    // and a DESRON ship.
    private sealed class Fight
    {
        public CampaignSim Sim;
        public BattlePlan Plan;
        public HashSet<string> Destroyed;
        public TaskForce Desron, Frunze, EastSea, Kamchatka, Minsk;
    }

    private static Fight Battle()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        TaskForce AtSea(string name, double bearing)
        {
            TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
            if (!group.AtSea)
                sim.Orders.Sortie(group);
            group.Position = GeoPoint.Offset(FarOut, bearing, 30);
            group.Route.Clear();
            return group;
        }
        var f = new Fight
        {
            Sim = sim, Desron = AtSea("DESRON 15", 0), Frunze = AtSea("Frunze Group", 90), EastSea = AtSea("East Sea Fleet Destroyer Flotilla", 135),
            Kamchatka = AtSea("Kamchatka Submarine Flotilla", 180), Minsk = AtSea("Minsk Group", 225),
        };
        f.Plan = new BattlePlan { Engagement = new Engagement { Id = 903, Point = FarOut, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (TaskForce t in new[] { f.Desron, f.Frunze, f.EastSea, f.Kamchatka, f.Minsk })
            foreach (Hull hull in t.Ships)
                f.Plan.Units.Add(new BattleUnit
                {
                    Tag = $"t{hull.Id}", SideId = t.SideId, UnitIni = hull.UnitIni, Kind = sim.Catalog.IsSubmarine(hull.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
                    TaskForce = t, Hull = hull, GroupName = t.Name, GroupId = t.Id, Position = t.Position,
                });
        f.Destroyed = new HashSet<string> { Tag(f.Frunze, 1), Tag(f.EastSea, 0), Tag(f.Kamchatka, 0), Tag(f.Desron, 0) };
        sim.State.IntelOf("blue").Contacts.Clear();
        return f;
    }

    private static string Tag(TaskForce group, int ship) => $"t{group.Ships[ship].Id}";

    // What our side held on its plot in the battle: Frunze's first ship (not identified) and its second (identified, then sunk);
    // East Sea's second ship; the Kamchatka submarine it sank; the Minsk Group's carrier (identified) and second ship.
    private static Dictionary<string, bool> Seen(Fight f) => new Dictionary<string, bool>
    {
        [Tag(f.Frunze, 0)] = false, [Tag(f.Frunze, 1)] = true, [Tag(f.EastSea, 1)] = false, [Tag(f.Kamchatka, 0)] = false,
        [Tag(f.Minsk, 0)] = true, [Tag(f.Minsk, 1)] = false,
    };

    // The report lists what our side saw in the battle, unit by unit: the Frunze Group by name (one of it identified), its two ships
    // seen; East Sea as its contact reads, the ship seen and the one sunk; the submarine sunk; the Minsk Group by name, the two seen.
    // The identified ship lost by its type, the others by their kind. Then the contacts: each group with a ship seen still afloat,
    // where it is on the map, now, identified as it was in the battle (an identified one with all its ships, the other as many as
    // were seen); none on the Kamchatka submarines, whose only one seen was sunk. ((0.26, 10d F) Where it ended the
    // battle: seen there, not where its retreat put it after, Battles.Retreat.)
    public static void BattleSightingsNameWhatWasSeen()
    {
        Fight f = Battle();
        string frunzeLost = f.Frunze.Ships[1].UnitIni;
        Dictionary<string, bool> sighted = Seen(f);
        var ended = new[] { f.Frunze, f.EastSea, f.Minsk }.ToDictionary(g => g, g => g.Position);
        f.Sim.Battles.Apply(f.Plan, f.Destroyed, 1, sighted: sighted);
        BattleReport report = f.Sim.State.Reports.Last();
        Assert.True(report.Enemy.Present.SequenceEqual(new[] { $"{f.Frunze.Name}: 2 ships", "Unidentified surface group, 2 ships", "Submarine contact", $"{f.Minsk.Name}: 2 ships" }),
                    $"what was seen: {string.Join(" / ", report.Enemy.Present)}");
        Assert.True(report.Enemy.Lost.SequenceEqual(new[] { frunzeLost, "Unidentified ship", "Unidentified submarine" }) && report.Fog,
                    $"the losses: {string.Join(" / ", report.Enemy.Lost)}");

        SideIntel intel = f.Sim.State.IntelOf("blue");
        Assert.True(intel.Contacts.Count == 3 && !intel.Contacts.ContainsKey(f.Kamchatka.Id) && !intel.Contacts.ContainsKey(f.Desron.Id),
                    $"a contact on each group with a ship seen still afloat ({string.Join(", ", intel.Contacts.Keys)})");
        Contact frunze = intel.Contacts[f.Frunze.Id], eastSea = intel.Contacts[f.EastSea.Id], minsk = intel.Contacts[f.Minsk.Id];
        foreach (var (contact, group) in new[] { (frunze, f.Frunze), (eastSea, f.EastSea), (minsk, f.Minsk) })
            Assert.True(contact.Position.Equals(ended[group]) && contact.LastSeen == f.Sim.State.Now && contact.Kind == ContactKind.Surface
                        && contact.Source == Detection.BattleSource && f.Sim.State.IntelOf("blue").Sees(group.Id, f.Sim.State.Now),
                        $"{group.Name}: where it ended the battle, now, from the battle");
        Assert.True(frunze.Identified && frunze.Count == f.Frunze.Ships.Count && f.Frunze.Ships.Count == 3, $"Frunze identified, all it has left ({frunze.Count})");
        Assert.True(!eastSea.Identified && eastSea.Count == 1, $"East Sea not identified, the one seen still afloat ({eastSea.Count})");
        Assert.True(minsk.Identified && minsk.Count == 4, $"Minsk identified ({minsk.Count})");
    }

    // An older contact is brought up to the battle: where the group is now, seen now, identified once identified (seen in the battle
    // unidentified, it stays so), and not fewer than it had. Without the fog no contact is made.
    public static void AnOlderContactIsBroughtUpToTheBattle()
    {
        Fight f = Battle();
        SideIntel intel = f.Sim.State.IntelOf("blue");
        DateTime then = f.Sim.State.Now.AddHours(-6);
        intel.Contacts[f.EastSea.Id] = new Contact { MoverId = f.EastSea.Id, Kind = ContactKind.Surface, Count = 4, LastSeen = then, FixTime = then, Position = new GeoPoint(30, 125), FixPosition = new GeoPoint(30, 125) };
        intel.Contacts[f.Minsk.Id] = new Contact { MoverId = f.Minsk.Id, Kind = ContactKind.Surface, Count = 4, Identified = true, LastSeen = then, FixTime = then, Position = new GeoPoint(40, 133), FixPosition = new GeoPoint(40, 133) };
        var sighted = new Dictionary<string, bool> { [Tag(f.EastSea, 1)] = false, [Tag(f.Minsk, 1)] = false };
        GeoPoint eastSeaEnded = f.EastSea.Position, minskEnded = f.Minsk.Position;
        f.Sim.Battles.Apply(f.Plan, f.Destroyed, 1, sighted: sighted);
        Contact eastSea = intel.Contacts[f.EastSea.Id], minsk = intel.Contacts[f.Minsk.Id];
        Assert.True(eastSea.Position.Equals(eastSeaEnded) && eastSea.LastSeen == f.Sim.State.Now && !eastSea.Identified && eastSea.Count == 4,
                    $"East Sea: here, now, still not identified, 4 as before ({eastSea.Count})");
        Assert.True(minsk.Position.Equals(minskEnded) && minsk.LastSeen == f.Sim.State.Now && minsk.Identified, "the Minsk Group: identified as before");

        Fight clear = Battle();
        clear.Sim.State.Definition.fogOfWar = false;
        clear.Sim.Battles.Apply(clear.Plan, clear.Destroyed, 1, sighted: Seen(clear));
        Assert.True(clear.Sim.State.IntelOf("blue").Contacts.Count == 0, "without the fog, no contact");
    }

    // None read (the watch failed, or an auto-resolved battle) or none seen: the report from the campaign's intel and our kills alone,
    // and no contact.
    public static void NoSightingsGiveTheReportFromIntelAlone()
    {
        foreach (bool read in new[] { false, true })
        {
            Fight f = Battle();
            f.Sim.Battles.Apply(f.Plan, f.Destroyed, 1, sighted: read ? new Dictionary<string, bool>() : null);
            BattleReport report = f.Sim.State.Reports.Last();
            Assert.True(report.Enemy.Present.SequenceEqual(new[] { "Unidentified surface group, 1 ship", "Unidentified surface group, 1 ship", "Submarine contact" }),
                        $"{(read ? "none seen" : "none read")}: only what we sank ({string.Join(" / ", report.Enemy.Present)})");
            Assert.True(f.Sim.State.IntelOf("blue").Contacts.Count == 0, "no contact");
        }
    }

    // Leaving a played battle: what was seen in it (Readback.Sighted) goes to the report and becomes a contact where the group ended
    // the battle (the groups go on from where their lead ship ended it), not where it was before; none read, neither.
    public static void LeavePassesSightingsToTheReport()
    {
        foreach (bool read in new[] { true, false })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            TaskForce AtSea(string name, GeoPoint at)
            {
                TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
                if (!group.AtSea)
                    sim.Orders.Sortie(group);
                group.Position = at;
                group.Route.Clear();
                return group;
            }
            TaskForce desron = AtSea("DESRON 15", FarOut), frunze = AtSea("Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
            sim.State.TaskForces.RemoveAll(t => t.AtSea && t != desron && t != frunze);
            sim.State.Flights.Clear();
            var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(desron.Position, frunze.Position), At = sim.State.Now,
                                              PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea };
            engagement.Contacts.Add(desron);
            engagement.Contacts.Add(frunze);
            var deployment = new Deployment();
            deployment.TaskForces.Add(desron);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            sim.State.IntelOf("blue").Contacts.Clear();
            GeoPoint before = frunze.Position;
            // Each ship ended the battle 10 nm east of its start; ours where they began. Frunze's lead held identified, the rest seen.
            var ended = plan.Units.Where(u => u.Hull != null).ToDictionary(u => u.Tag, u => u.TaskForce == frunze ? GeoPoint.Offset(u.Position, 90, 10) : u.Position);
            List<BattleUnit> theirs = plan.Units.Where(u => u.TaskForce == frunze).OrderBy(u => u.ShipIndex).ToList();
            Dictionary<string, bool> sighted = theirs.ToDictionary(u => u.Tag, u => u == theirs[0]);
            BattleExit.Result result = BattleExit.Leave(sim, plan, new BattleExit.Readback
            {
                Hours = 2, Alive = ended, Destroyed = new HashSet<string>(), Ended = ended, Sighted = read ? sighted : null,
            });
            Assert.True(result.Settled == null, "(left as it was)");
            BattleReport report = sim.State.Reports.Last();
            sim.State.IntelOf("blue").Contacts.TryGetValue(frunze.Id, out Contact contact);
            if (!read)
            {
                Assert.True(report.Enemy.Present.SequenceEqual(new[] { Scoring.NoneSeen }) && contact == null, $"none read: none seen, no contact ({string.Join(" / ", report.Enemy.Present)})");
                continue;
            }
            Assert.True(report.Enemy.Present.SequenceEqual(new[] { $"{frunze.Name}: {theirs.Count} ships" }), $"the report names it: {string.Join(" / ", report.Enemy.Present)}");
            Assert.True(contact != null && contact.Identified && contact.LastSeen == sim.State.Now && contact.Position.Equals(frunze.Position)
                        && GeoPoint.DistanceNm(contact.Position, ended[theirs[0].Tag]) < 0.01 && GeoPoint.DistanceNm(contact.Position, before) > 9,
                        "a contact where it ended the battle, identified, now");
        }
    }

    // The battle's watch (BattleSession, at each look): each enemy unit our side holds a live track on, identified once identified;
    // not one only stale on the plot, not ours, not a field (on the other side's plot from the start); none read, nothing.
    public static void TheWatchNotesLiveTracksOfTheEnemy()
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = 904, Point = FarOut, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "b1", SideId = "blue", Kind = BattleUnitKind.Ship });
        foreach (string tag in new[] { "r1", "r2", "r3" })
            plan.Units.Add(new BattleUnit { Tag = tag, SideId = "red", Kind = BattleUnitKind.Ship });
        plan.Units.Add(new BattleUnit { Tag = "f1", SideId = "red", Kind = BattleUnitKind.Field });
        BattleExit.Sighting Live(bool identified) => new BattleExit.Sighting { Held = true, Identified = identified };
        var sighted = new Dictionary<string, bool>();
        BattleExit.NoteSightings(plan, new Dictionary<string, BattleExit.Sighting>
        {
            ["b1"] = Live(true), ["r1"] = Live(false), ["r2"] = new BattleExit.Sighting { Held = true, Stale = true, Identified = true }, ["f1"] = Live(true),
        }, sighted);
        Assert.True(sighted.Count == 1 && sighted["r1"] == false, $"the enemy's live track only: {string.Join(", ", sighted.Keys)}");
        BattleExit.NoteSightings(plan, new Dictionary<string, BattleExit.Sighting> { ["r1"] = Live(true), ["r2"] = Live(false) }, sighted);
        BattleExit.NoteSightings(plan, new Dictionary<string, BattleExit.Sighting> { ["r1"] = Live(false) }, sighted);
        BattleExit.NoteSightings(plan, null, sighted);
        Assert.True(sighted.Count == 2 && sighted["r1"] && !sighted["r2"] && !sighted.ContainsKey("r3"), "identified once identified; the others as seen");
    }

    // The Guide says what becomes of what our units see in a battle.
    public static void TheGuideSaysBattleSightingsBecomeContacts()
    {
        string guide = GuideText.Code();
        Assert.True(!guide.Contains("isn't counted yet") && guide.Contains("each enemy group your side tracked there and still afloat is a contact where it is"),
                    "the Guide's report and intel after a battle");
    }
}
