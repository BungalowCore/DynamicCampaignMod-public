using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Rework P, groups by nation and geography) The groups the game master places follow nation and geography
// (AI/HomeWaters, Cast.Decide): a navy's groups only within 1,000 nm of a harbour flying its flag (the US and Soviet navies anywhere), a navy
// with no harbour its forces' home base, the home waters moved when a harbour is taken; about 1 in 3 groups mixed with one or two escorts of a
// second navy, the lead its own, never a submarine group; each ship under the navy it was drawn as; the draw the same across a save; an older
// save's arrival placed as before. All on the campaigns as the mod ships them.
internal static class HomeWatersTests
{
    private const string Red = "red", Blue = "blue";

    // `id` with its game master side's draws ready: the player's side as given, the intel cleared.
    private static CampaignSim World(string id, string player)
    {
        CampaignSim sim = GameMasterWorlds.Start(id, player);
        sim.State.Intel.Clear();
        return sim;
    }

    // `n` draws of `side` for `at` (its region, `at` the goal), a minute apart (each its own seed), any kind unless `kind`.
    private static List<Arrival> Draws(CampaignSim sim, string side, GeoPoint at, int n, string kind = null, Func<GroupTemplateDefinition, bool> allow = null)
    {
        var drawn = new List<Arrival>();
        DateTime start = sim.State.Now;
        for (int i = 0; i < n; i++)
        {
            sim.State.Now = start.AddMinutes(i);
            Arrival a = sim.AI.Cast.Decide(side, sim.AI.Cast.RegionAt(at), ArrivalPurpose.Peak, kind, at, allow: allow);
            if (a != null)
                drawn.Add(a);
        }
        sim.State.Now = start;
        return drawn;
    }

    private static string Show(IEnumerable<Arrival> drawn) =>
        string.Join(", ", drawn.GroupBy(a => $"{a.Nation}{(a.AnyWaters ? " (last resort)" : "")}").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));

    // (No Australian ships in Japan and vice versa) Red Tide, the game master runs blue: for the Sea of Japan no Australian group, for
    // the Timor Sea no Japanese one, none a last resort; a US group drawn for both.
    public static void NoAustralianGroupOffJapanNorJapaneseOffTimor()
    {
        CampaignSim tide = World("pacific_1985_red_tide", Red);
        var seaOfJapan = new GeoPoint(40, 135);
        var timor = new GeoPoint(-11, 127);
        List<Arrival> north = Draws(tide, Blue, seaOfJapan, 120), south = Draws(tide, Blue, timor, 120);
        Assert.True(north.Count > 60 && south.Count > 60, $"draws made ({north.Count}, {south.Count})");
        Assert.True(!north.Any(a => a.Nation == "Australia" || a.Navies.Contains("Australia")) && !north.Any(a => a.AnyWaters),
                    $"Sea of Japan: no Australian group nor ship ({Show(north)})");
        Assert.True(!south.Any(a => a.Nation == "Japan" || a.Navies.Contains("Japan")) && !south.Any(a => a.AnyWaters),
                    $"Timor Sea: no Japanese group nor ship ({Show(south)})");
        Assert.True(north.Any(a => a.Nation == "US") && south.Any(a => a.Nation == "US"), $"a US group both ways ({Show(north)} / {Show(south)})");
        Assert.True(north.Any(a => a.Nation == "Japan") && south.Any(a => a.Nation == "Australia"), $"each at home: Japanese off Japan, Australian off Darwin ({Show(north)} / {Show(south)})");
        // (Placed: where it appears is in its navy's home waters too.)
        foreach (Arrival a in north.Concat(south).Where(a => !HomeWaters.Superpower(a.Nation)).Take(40))
        {
            GeoPoint where = a.At ?? tide.State.Position(tide.State.Base(a.PortId));
            Assert.True(tide.AI.Cast.Home.NearestNm(Blue, a.Nation, where) <= HomeWaters.RangeNm, $"{a.Nation} {a.TemplateId} appears at {a.PortId ?? where.ToString()}, in its home waters");
        }
    }

    // Hold the Gap, the game master runs red: for the Norwegian Sea no Egyptian or Syrian group; a Soviet group there, off Alexandria
    // and in the Baltic.
    public static void NoEgyptianOrSyrianGroupInTheNorwegianSea()
    {
        CampaignSim gap = World("atlantic_1972_hold_the_gap", Blue);
        var norwegian = new GeoPoint(68, 5);
        List<Arrival> north = Draws(gap, Red, norwegian, 120);
        Assert.True(north.Count > 60, $"draws made ({north.Count})");
        Assert.True(!north.Any(a => a.Nation is "Egypt" or "Syria" || a.Navies.Any(n => n is "Egypt" or "Syria")) && !north.Any(a => a.AnyWaters),
                    $"Norwegian Sea: no Egyptian or Syrian group ({Show(north)})");
        // (The DDR and Poland hold Kiel and Frederikshavn in this campaign, within 1,000 nm of it: their boats may come; Bulgaria's and
        // Romania's Black Sea never.)
        Assert.True(north.All(a => a.Nation is "Soviet" or "DDR" or "Poland") && north.Any(a => a.Nation == "Soviet"),
                    $"Norwegian Sea: Soviet, and the Baltic navies holding Kiel and Frederikshavn ({Show(north)})");
        foreach (GeoPoint p in new[] { GeoPoint.Offset(gap.State.Position(gap.State.Base("alexandria")), 0, 120), new GeoPoint(55.5, 17) })
        {
            List<Arrival> there = Draws(gap, Red, p, 60);
            Assert.True(there.Any(a => a.Nation == "Soviet"), $"a Soviet group at {p} ({Show(there)})");
        }
        Assert.True(!gap.AI.Cast.Home.Allows(Red, "Egypt", norwegian) && gap.AI.Cast.Home.Allows(Red, "Soviet", norwegian), "the rule itself");
    }

    // East Asia, the game master runs red: a Chinese group may be drawn for the Sea of Japan, a Chinese-flag harbour being within
    // 1,000 nm (Chinhae, taken from South Korea, and Qingdao: the data's own flags).
    public static void AChineseGroupMayComeToTheSeaOfJapan()
    {
        CampaignSim asia = World("east_asia_1985", Blue);
        var seaOfJapan = new GeoPoint(40, 135);
        HomeWaters home = asia.AI.Cast.Home;
        double nm = home.NearestNm(Red, "China", seaOfJapan);
        string nearest = asia.State.Definition.bases.Where(b => b.nation == "China" && b.kind != BaseKind.AirBase && asia.State.OwnerOf(b.id) == Red)
            .OrderBy(b => GeoPoint.DistanceNm(asia.State.Position(b), seaOfJapan)).First().id;
        Console.WriteLine($"    the nearest Chinese-flag harbour to the Sea of Japan (40N 135E): {nearest}, {nm:0} nm");
        Assert.True(nm <= HomeWaters.RangeNm && home.Allows(Red, "China", seaOfJapan), $"China at home in the Sea of Japan ({nearest} {nm:0} nm)");
        List<Arrival> drawn = Draws(asia, Red, seaOfJapan, 150, allow: t => t.nations.Contains("China") && t.kind != "patrol");
        Assert.True(drawn.Any(a => a.Nation == "China" && !a.AnyWaters), $"a Chinese group drawn for the Sea of Japan ({Show(drawn)})");
        // (And not for the Philippine Sea east of the Marianas: no Chinese harbour within 1,000 nm.)
        var marianas = new GeoPoint(15, 152);
        Assert.True(!home.Allows(Red, "China", marianas), $"China not at home east of the Marianas ({home.NearestNm(Red, "China", marianas):0} nm)");
    }

    // (My call: "a nation with no harbour of its own on the map counts the base its starting forces are homed at") Hold the Gap's Romanian Navy
    // (homed at Varna, a Bulgarian port): at home in the Black Sea, not in the Baltic; Red Storm Rising's Volksmarine (Kaliningrad, Soviet, since
    // 1.0.1 package 7 took Świnoujście off the map).
    public static void ANavyWithoutAHarbourCountsItsForcesHomeBase()
    {
        CampaignSim gap = World("atlantic_1972_hold_the_gap", Blue);
        HomeWaters home = gap.AI.Cast.Home;
        GeoPoint varna = gap.State.Position(gap.State.Base("varna"));
        Assert.True(home.Harbours(Red, "Romania").Count == 1 && GeoPoint.DistanceNm(home.Harbours(Red, "Romania")[0], varna) < 1, "Romania's home: Varna");
        Assert.True(home.Allows(Red, "Romania", new GeoPoint(43.5, 33)) && !home.Allows(Red, "Romania", new GeoPoint(60, 3)), "Romania: the Black Sea, not the North Sea");
        List<Arrival> blackSea = Draws(gap, Red, new GeoPoint(43.5, 31), 120, kind: "patrol");
        Assert.True(blackSea.Any(a => a.Nation == "Romania" && !a.AnyWaters), $"a Romanian group drawn for the Black Sea ({Show(blackSea)})");
        CampaignSim storm = World("atlantic_1972_red_storm_rising", Blue);
        GeoPoint swin = storm.State.Position(storm.State.Base("kaliningrad"));
        Assert.True(storm.AI.Cast.Home.Harbours(Red, "DDR").Count == 1 && GeoPoint.DistanceNm(storm.AI.Cast.Home.Harbours(Red, "DDR")[0], swin) < 1, "the DDR's home: Kaliningrad");
    }

    // (Held by its side now) Red Tide: the Timor Sea is Australia's while blue holds Darwin; Darwin taken, it is not (Port Moresby,
    // Cairns and Stirling all beyond 1,000 nm), and the cache is made again only then.
    public static void ACapturedHarbourMovesTheHomeWaters()
    {
        CampaignSim tide = World("pacific_1985_red_tide", Red);
        HomeWaters home = tide.AI.Cast.Home;
        var timor = new GeoPoint(-11, 127);
        Assert.True(home.Allows(Blue, "Australia", timor), "Darwin held: the Timor Sea is Australia's");
        int builds = home.Builds;
        for (int i = 0; i < 50; i++)
            home.Allows(Blue, "Australia", timor);
        Assert.True(home.Builds == builds, $"asked again: no new cache ({home.Builds - builds})");
        tide.State.SetOwner("darwin", Red);
        Assert.True(!home.Allows(Blue, "Australia", timor), $"Darwin taken: not Australia's ({home.NearestNm(Blue, "Australia", timor):0} nm to the nearest)");
        Assert.True(home.Builds == builds + 1, $"made again once after the capture ({home.Builds - builds})");
        List<Arrival> drawn = Draws(tide, Blue, timor, 60);
        Assert.True(!drawn.Any(a => a.Nation == "Australia"), $"no Australian group drawn for it now ({Show(drawn)})");
    }

    // (About 1 in 3) Red Tide off Yokosuka (US and Japanese waters), 600 seeded draws: of the surface groups of two ships or more
    // about a third mixed; each mixed group's lead its own navy's, its flag its larger part's (at exactly half, the lead's), one or two of a
    // second navy, never more than half.
    public static void AboutOneGroupInThreeIsMixed()
    {
        CampaignSim tide = World("pacific_1985_red_tide", Red);
        GeoPoint off = GeoPoint.Offset(tide.State.Position(tide.State.Base("yokosuka")), 150, 150);
        List<Arrival> drawn = Draws(tide, Blue, off, 600);
        var could = drawn.Where(a => a.Classes.Count >= 2 && !a.Classes.All(u => tide.Catalog.IsSubmarine(u)) && GroupTemplates.ById(tide.State, a.TemplateId).kind != "submarine").ToList();
        var mixed = could.Where(a => a.Navies.Distinct().Count() > 1).ToList();
        double share = (double)mixed.Count / Math.Max(1, could.Count);
        Console.WriteLine($"    mixed {mixed.Count} of {could.Count} ({share:0.000}): "
                          + string.Join(", ", mixed.GroupBy(a => $"{a.Nation}+{a.Navies.First(n => n != a.Nation)}").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}")));
        Assert.InRange(share, 0.27, 0.40, "the mixed share");
        Assert.True(drawn.Where(a => !could.Contains(a)).All(a => a.Navies.Distinct().Count() == 1), "a group of one or a submarine group never mixed");
        foreach (Arrival a in mixed)
        {
            int seconds = a.Navies.Count(n => n != a.Nation);
            Assert.True(seconds >= 1 && seconds <= 2 && seconds * 2 <= a.Classes.Count, $"{a.TemplateId}: {seconds} of {a.Classes.Count} a second navy's");
            Assert.True(a.Navies.Where(n => n != a.Nation).Distinct().Count() == 1, $"{a.TemplateId}: one second navy");
        }
        // (Made: the lead her own navy's, the flag the larger part's, each ship under her own.)
        foreach (Arrival a in mixed.Take(15))
        {
            TaskForce group = tide.AI.Cast.Place(a, force: true);
            Assert.True(group != null, $"{a.TemplateId} made");
            string lead = Flags.OfShip(tide.State, tide.Catalog, Blue, group.Ships[0], null);
            GroupTemplateDefinition template = GroupTemplates.ById(tide.State, a.TemplateId);
            Assert.True(lead == a.Nation && group.Nation == a.Nation && template.slots[0].classes.ContainsKey(group.Ships[0].UnitIni),
                        $"{group.Name}: lead {group.Ships[0].UnitIni} {lead} (its template's core: {string.Join("/", template.slots[0].classes.Keys)}), flag {group.Nation}, drawn as {a.Nation}");
            for (int i = 0; i < a.Classes.Count; i++)
                Assert.True(group.Ships.Any(h => h.UnitIni == a.Classes[i] && h.Nation == a.Navies[i]), $"{group.Name}: a {a.Classes[i]} under {a.Navies[i]}");
        }
    }

    // (Mixed groups dissolve in port) Red Tide, blue's mixed groups placed in Yokosuka with no task: after his
    // commander's plan with its reorganising (CommanderGroups.LoosenToTemplate), each still holds its second navy's ships, none sent off alone.
    public static void AMixedGroupInPortStaysMixed()
    {
        CampaignSim tide = World("pacific_1985_red_tide", Red);
        GeoPoint yokosuka = tide.State.Position(tide.State.Base("yokosuka"));
        List<Arrival> mixed = Draws(tide, Blue, GeoPoint.Offset(yokosuka, 150, 150), 300).Where(a => a.Navies.Distinct().Count() > 1).Take(8).ToList();
        Assert.True(mixed.Count >= 5, $"mixed draws ({mixed.Count})");
        SideAiState ai = tide.AI.Memory(Blue);
        var groups = new List<(TaskForce Group, Hull Lead, List<Hull> Seconds)>();
        foreach (Arrival a in mixed)
        {
            TaskForce group = tide.AI.Cast.Place(a, force: true);
            Assert.True(group != null, $"{a.TemplateId} made");
            // (Brought into Yokosuka with no task: what the doctrine makes over.)
            group.PortId = "yokosuka";
            group.Position = yokosuka;
            group.Route.Clear();
            ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
            groups.Add((group, group.Ships[0], group.Ships.Where(h => h.Nation != group.Nation).ToList()));
        }
        Assert.True(groups.All(g => g.Seconds.Count > 0), "(each with a second navy's ship)");
        ai.Reorganised = DateTime.MinValue;
        ai.NextPlan = tide.State.Now;
        tide.State.PendingEngagement = null;
        tide.AI.Update();
        Assert.True(ai.Reorganised == tide.State.Now, "(his groups were made over this plan)");
        var lost = new List<string>();
        foreach (var (group, lead, seconds) in groups)
        {
            TaskForce now = tide.State.TaskForces.FirstOrDefault(t => t.Ships.Contains(lead));
            foreach (Hull h in seconds)
                if (now == null || !now.Ships.Contains(h))
                    lost.Add($"{group.Name}: {h.UnitIni} ({h.Nation}) now in {tide.State.TaskForces.FirstOrDefault(t => t.Ships.Contains(h))?.Name ?? "nothing"}");
        }
        Assert.True(lost.Count == 0, $"every mixed group still mixed after his plan: {string.Join("; ", lost)}");
    }

    // (No Australian ships in Japan and vice versa) A second navy's ship is at home both where the group is drawn for
    // and where it appears: Red Tide, blue's groups drawn for points out towards the edge of Japan's home waters, placed wherever the cast
    // puts them; every Japanese or Australian ship among a US group's is within 1,000 nm of a harbour of her navy where the group appears.
    public static void ASecondNavyIsAtHomeWhereTheGroupAppears()
    {
        CampaignSim tide = World("pacific_1985_red_tide", Red);
        HomeWaters home = tide.AI.Cast.Home;
        var wrong = new List<string>();
        int seconds = 0;
        foreach (GeoPoint goal in new[] { new GeoPoint(24, 142), new GeoPoint(20, 138), new GeoPoint(28, 150), new GeoPoint(15, 145), new GeoPoint(-2, 135), new GeoPoint(5, 128) })
            foreach (Arrival a in Draws(tide, Blue, goal, 150).Where(x => x.Navies.Distinct().Count() > 1))
            {
                GeoPoint where = a.At ?? tide.State.Position(tide.State.Base(a.PortId));
                foreach (string n in a.Navies.Where(n => n != a.Nation && !HomeWaters.Superpower(n)).Distinct())
                {
                    seconds++;
                    if (!home.Allows(Blue, n, where))
                        wrong.Add($"{a.TemplateId} ({a.Nation}) with {n} at {a.PortId ?? where.ToString()}, {home.NearestNm(Blue, n, where):0} nm");
                }
            }
        Console.WriteLine($"    second navies (not US) checked: {seconds}");
        Assert.True(seconds > 0, "(second navies drawn)");
        Assert.True(wrong.Count == 0, $"each second navy at home where the group appears: {string.Join("; ", wrong.Take(8))} ({wrong.Count})");
    }

    // (B: the last resort) Red Storm Rising, the game master runs blue: Gibraltar's home stock asks patrol craft first, and no navy at
    // home there has any (the Norwegian, Danish and German boats are 1,200 nm and more away). Asked with a wider ask to follow (`lastResort`
    // false: HomeStock's first ask) nothing comes; the next ask (any surface group) brings one of a navy at home; asked alone, the last resort:
    // any patrol template, marked AnyWaters.
    public static void TheLastResortComesOnlyWhenNothingAtHomeFits()
    {
        CampaignSim storm = World("atlantic_1972_red_storm_rising", Red);
        Cast cast = storm.AI.Cast;
        string region = cast.RegionAt(storm.State.Position(storm.State.Base("gibraltar")));
        bool Small(GroupTemplateDefinition t) => t.coastal || t.kind == "patrol";
        Assert.True(cast.Decide(Blue, region, ArrivalPurpose.Home, inPort: true, allow: Small, portId: "gibraltar", lastResort: false) == null,
                    "no patrol craft at home at Gibraltar, none asked with a wider ask to follow");
        Arrival surface = cast.Decide(Blue, region, ArrivalPurpose.Home, inPort: true, allow: t => t.kind != "submarine" && t.kind != "capital", fit: 1e-3, portId: "gibraltar");
        Assert.True(surface != null && !surface.AnyWaters && cast.Home.Allows(Blue, surface.Nation, storm.State.Position(storm.State.Base("gibraltar"))),
                    $"the next ask: a surface group of a navy at home there ({surface?.TemplateId} {surface?.Nation})");
        Arrival last = cast.Decide(Blue, region, ArrivalPurpose.Home, inPort: true, allow: Small, portId: "gibraltar");
        Assert.True(last != null && last.AnyWaters && Small(GroupTemplates.ById(storm.State, last.TemplateId)), $"asked alone: the last resort, marked ({last?.TemplateId} {last?.Nation} {last?.AnyWaters})");
    }

    // (My call: "submarine groups are never mixed") 200 submarine draws off Yokosuka: each one navy's.
    public static void SubmarineGroupsAreNeverMixed()
    {
        CampaignSim tide = World("pacific_1985_red_tide", Red);
        GeoPoint off = GeoPoint.Offset(tide.State.Position(tide.State.Base("yokosuka")), 150, 150);
        List<Arrival> boats = Draws(tide, Blue, off, 200, kind: "submarine");
        Assert.True(boats.Count > 100 && boats.Count(a => a.Classes.Count >= 2) > 20, $"submarine groups of two drawn ({boats.Count}, {boats.Count(a => a.Classes.Count >= 2)})");
        Assert.True(boats.All(a => a.Navies.Distinct().Count() == 1), "every submarine group one navy's");
    }

    // (C: the flag of a stand-in hull is its group's navy) Hold the Gap's Egyptian destroyer group (a Royal Navy Z-class hull for
    // the El Nasser, Soviet boats): every ship of it flies Egypt's flag, and the group too.
    public static void AStandInHullFliesItsGroupsNavy()
    {
        CampaignSim gap = World("atlantic_1972_hold_the_gap", Blue);
        GeoPoint off = GeoPoint.Offset(gap.State.Position(gap.State.Base("alexandria")), 330, 80);
        Arrival a = Draws(gap, Red, off, 40, allow: t => t.id == "egy_destroyer").First(x => x.Navies.All(n => n == "Egypt"));
        TaskForce group = gap.AI.Cast.Place(a, force: true);
        Assert.True(group != null, "made");
        string ships = string.Join(", ", group.Ships.Select(h => $"{h.UnitIni} {Flags.OfShip(gap.State, gap.Catalog, Red, h, null)}"));
        Assert.True(group.Ships.Any(h => !h.UnitIni.StartsWith("wp_")), $"a stand-in hull among them ({ships})");
        Assert.True(group.Ships.All(h => Flags.OfShip(gap.State, gap.Catalog, Red, h, null) == "Egypt") && group.Nation == "Egypt", $"all under Egypt: {ships}, group {group.Nation}");
    }

    // (E) A landing ship's class is one of a navy at home at its port: East Asia, at Surabaya (a Soviet-flag port taken, no Chinese
    // harbour within 1,000 nm) a Soviet class only; at Shanghai both.
    public static void ALandingShipIsOfANavyAtHomeAtItsPort()
    {
        CampaignSim asia = World("east_asia_1985", Blue);
        var classes = new List<string> { "plan_lst_yukan", "wp_bdk_ivan_rogov", "wp_bdk_ropucha" };
        Cast cast = asia.AI.Cast;
        string Of(string u) => cast.Home.NationOfClass(Red, u);
        Assert.True(Of("plan_lst_yukan") == "China" && Of("wp_bdk_ropucha") == "Soviet", $"the classes' navies ({Of("plan_lst_yukan")}, {Of("wp_bdk_ropucha")})");
        List<string> surabaya = cast.LandingClassesAt(Red, classes, asia.State.Position(asia.State.Base("surabaya")));
        List<string> shanghai = cast.LandingClassesAt(Red, classes, asia.State.Position(asia.State.Base("shanghai")));
        Assert.True(!surabaya.Contains("plan_lst_yukan") && surabaya.Count == 2, $"Surabaya: {string.Join(", ", surabaya)}");
        Assert.True(shanghai.Count == 3, $"Shanghai: {string.Join(", ", shanghai)}");
    }

    // (A reload replays it.) The draw is the same across a save: East Asia, an arrival decided, saved and loaded, the same minute's
    // next draw on both made alike (template, classes, navies, nation, place).
    public static void TheDrawReplaysTheSameAcrossASave()
    {
        CampaignSim sim = World("pacific_1985_red_tide", Red);
        GeoPoint off = GeoPoint.Offset(sim.State.Position(sim.State.Base("yokosuka")), 150, 150);
        Draws(sim, Blue, off, 30);
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        loaded.NoShipCap = sim.State.NoShipCap;
        loaded.NoFarSea = sim.State.NoFarSea;
        var again = new CampaignSim(loaded, GameMasterWorlds.Nav("pacific_1985_red_tide"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        string Key(Arrival a) => $"{a.TemplateId} [{string.Join("+", a.Classes)}] [{string.Join("+", a.Navies)}] {a.Nation} {a.AnyWaters} {a.PortId ?? a.At?.ToString()} {a.FromId}";
        var savedA = sim.AI.Memory(Blue).Arrivals.Select(Key).ToList();
        var savedB = again.AI.Memory(Blue).Arrivals.Select(Key).ToList();
        Assert.True(savedA.SequenceEqual(savedB), "the saved arrivals as they were (navies and nation kept)");
        Assert.True(savedA.Any(k => k.Contains("Japan") && k.Contains("US")) || sim.AI.Memory(Blue).Arrivals.Any(a => a.Navies.Distinct().Count() > 1),
                    "(a mixed one among them, or at least two navies)");
        List<string> nextA = Draws(sim, Blue, off, 20).Select(Key).ToList(), nextB = Draws(again, Blue, off, 20).Select(Key).ToList();
        Assert.True(nextA.SequenceEqual(nextB), $"the next draws alike: {nextA.Zip(nextB, (x, y) => x == y ? null : $"{x} / {y}").FirstOrDefault(d => d != null)}");
    }

    // --- (Groups appear and work within 1,000 nm) The enemy commander's orders held to its groups' home waters ---------------

    // A group of `side` flying `navy`'s flag (surface, two ships or more, not a convoy), put at sea at `at`.
    private static TaskForce Navy(CampaignSim sim, string side, string navy, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.FirstOrDefault(t => t.SideId == side && t.Convoy == null && t.Ships.Count > 1 && !t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni))
                                                                   && Flags.OfTaskForce(sim.State, sim.Catalog, t, t.Nation) == navy);
        Assert.True(group != null, $"(a {navy} group of {side})");
        group = RhythmTests.AtSea(sim, group.Name, at);
        sim.AI.Memory(side).Tasks.RemoveAll(t => t.MoverId == group.Id);
        return group;
    }

    // Red Tide with blue the game master's, taken over now.
    private static CampaignSim TideTakenOver()
    {
        CampaignSim tide = World("pacific_1985_red_tide", Red);
        SideAiState blue = tide.AI.Memory(Blue);
        blue.TakenOver = true;
        blue.TakeoverAt = tide.State.Now;
        blue.TakeoverStrength = tide.AI.Cast.SideStrength(Blue);
        return tide;
    }

    // `give` handed to the commander for `group` (its old task dropped first): the task it holds after.
    private static AiTask Given(CampaignSim sim, string side, TaskForce group, AiTask give)
    {
        SideAiState ai = sim.AI.Memory(side);
        ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
        give.MoverId = group.Id;
        sim.AI.Commander.Assign(ai, give);
        return ai.TaskOf(group.Id);
    }

    private static void RuleOff(Action run)
    {
        Commander.HoldsToHomeWaters = false;
        try
        {
            run();
        }
        finally
        {
            Commander.HoldsToHomeWaters = true;
        }
    }

    // East Asia, red the game master's: a Chinese group is not sent to chase his group off Darwin (no task, and the reach test refuses it), a
    // Soviet one is; a station off Darwin given the Chinese group is a way home to a Chinese harbour instead. With the hold off, the Chinese
    // group chases.
    public static void NoChineseGroupIsSentOffDarwinWhileASovietOneIs()
    {
        CampaignSim asia = GameMasterWorlds.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        Commander commander = asia.AI.Commander;
        GeoPoint qingdao = GameMasterWorlds.OpenWater(asia, state.Position(state.Base("qingdao")), 150);
        TaskForce chinese = Navy(asia, Red, "China", qingdao), soviet = Navy(asia, Red, "Soviet", GameMasterWorlds.OpenWater(asia, qingdao, 60));
        GeoPoint darwin = GameMasterWorlds.OpenWater(asia, state.Position(state.Base("darwin")), 120);
        TaskForce his = RhythmTests.AtSea(asia, state.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 1).Name, darwin);
        AiTask Chase(TaskForce g) => Given(asia, Red, g, new InterceptTask { TargetId = his.Id, Why = "a test" });
        Assert.True(!commander.MayGo(ai, chinese, darwin) && commander.MayGo(ai, soviet, darwin), "the rule: China not at home off Darwin, the Soviet Navy everywhere");
        Assert.True(Chase(chinese) == null && Chase(soviet) is InterceptTask, $"off Darwin: no chase for the Chinese group, one for the Soviet ({ai.TaskOf(chinese.Id)?.Describe(state)})");
        AiTask station = Given(asia, Red, chinese, new StationTask { Point = darwin });
        Assert.True(station is ReturnTask { PortId: string port } && state.Base(port).nation == "China",
                    $"a station off Darwin: home to a Chinese harbour instead ({station?.Describe(state) ?? "none"})");
        Assert.True(commander.MayGo(ai, chinese, GameMasterWorlds.OpenWater(asia, qingdao, 100)), "near Qingdao: it may go");
        RuleOff(() => Assert.True(Chase(chinese) is InterceptTask, "(the hold off: the Chinese group chases off Darwin)"));
    }

    // Red Tide, blue the game master's: a Japanese group is given no box in the Timor Sea, an Australian one no chase in the Sea of Japan; each
    // is given them at home. With the hold off, both are given.
    public static void NoJapaneseGroupToTimorNorAustralianToTheSeaOfJapan()
    {
        CampaignSim tide = TideTakenOver();
        CampaignState state = tide.State;
        var seaOfJapan = new GeoPoint(40, 135);
        var timor = new GeoPoint(-11, 127);
        TaskForce japanese = Navy(tide, Blue, "Japan", GameMasterWorlds.OpenWater(tide, state.Position(state.Base("maizuru")), 60));
        TaskForce australian = Navy(tide, Blue, "Australia", GameMasterWorlds.OpenWater(tide, state.Position(state.Base("darwin")), 60));
        TaskForce red = state.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 1);
        AiTask Box(TaskForce g, GeoPoint at)
        {
            var box = new LaneTask { Kind = LaneTask.Scout, Lane = "test", Name = "a test", Center = at };
            box.Points.Add(at);
            return Given(tide, Blue, g, box);
        }
        AiTask ChaseAt(TaskForce g, GeoPoint at)
        {
            RhythmTests.AtSea(tide, red.Name, at);
            return Given(tide, Blue, g, new InterceptTask { TargetId = red.Id, Why = "a test" });
        }
        Assert.True(Box(japanese, timor) == null && ChaseAt(australian, seaOfJapan) == null,
                    $"no Japanese box off Timor, no Australian chase in the Sea of Japan ({tide.AI.Memory(Blue).TaskOf(japanese.Id)?.Describe(state)}, {tide.AI.Memory(Blue).TaskOf(australian.Id)?.Describe(state)})");
        Assert.True(Box(japanese, seaOfJapan) is LaneTask && ChaseAt(australian, timor) is InterceptTask, "at home: each given");
        RuleOff(() => Assert.True(Box(japanese, timor) is LaneTask && ChaseAt(australian, seaOfJapan) is InterceptTask, "(the hold off: both given)"));
    }

    // East Asia: a Chinese group chasing his group near Qingdao; he runs east of the Marianas, beyond China's home waters: at the next plan the
    // chase is given up there (remembered as given up), the group not left hovering: its new task's goal at home (a station or a way home).
    // With the hold off, it chases on.
    public static void AChaseOfHisGroupIsGivenUpAtTheLine()
    {
        foreach (bool on in new[] { true, false })
        {
            CampaignSim asia = GameMasterWorlds.EastAsia();
            CampaignState state = asia.State;
            SideAiState ai = asia.AI.Memory(Red);
            GeoPoint qingdao = GameMasterWorlds.OpenWater(asia, state.Position(state.Base("qingdao")), 150);
            TaskForce chinese = Navy(asia, Red, "China", qingdao);
            TaskForce his = RhythmTests.AtSea(asia, state.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 1).Name, GameMasterWorlds.OpenWater(asia, qingdao, 120));
            Assert.True(Given(asia, Red, chinese, new InterceptTask { TargetId = his.Id, Why = "a test" }) is InterceptTask, "(the chase given near Qingdao)");
            his.Position = new GeoPoint(15, 152);
            Assert.True(!asia.AI.Cast.Home.Allows(Red, "China", his.Position), "(he is beyond China's home waters)");
            Commander.HoldsToHomeWaters = on;
            try
            {
                ai.NextPlan = state.Now;
                state.PendingEngagement = null;
                asia.AI.Update();
            }
            finally
            {
                Commander.HoldsToHomeWaters = true;
            }
            AiTask now = ai.TaskOf(chinese.Id);
            if (!on)
            {
                Assert.True(now is InterceptTask { TargetId: var t } && t == his.Id, $"(the hold off: it chases on: {now?.Describe(state) ?? "none"})");
                continue;
            }
            GeoPoint? goal = now switch
            {
                StationTask s => s.Point,
                ReturnTask { PortId: string p } => state.Position(state.Base(p)),
                InterceptTask i => state.Mover(i.TargetId)?.Position,
                LaneTask l => l.Center,
                _ => (GeoPoint?)null,
            };
            // (A way home with no port named: where it sails, once it sails, within China's waters too.)
            if (now is ReturnTask { PortId: null } && state.Base(chinese.DestinationPortId) is BaseDefinition bound)
                goal = state.Position(bound);
            Assert.True(!(now is InterceptTask { TargetId: var chased } && chased == his.Id) && InterceptTask.GaveUp(ai, state, chinese.Id, his.Id),
                        $"the chase given up at the line ({now?.Describe(state) ?? "none"})");
            Assert.True(goal is GeoPoint g && asia.AI.Cast.Home.Allows(Red, "China", g) || now is ReturnTask { PortId: null } && chinese.DestinationPortId == null,
                        $"back to its station or home within China's waters, not hovering ({now?.Describe(state) ?? "none"}, bound for {chinese.DestinationPortId ?? "nothing yet"})");
        }
    }

    // Red Tide: an Australian group in the Timor Sea off Darwin; Darwin taken, the Timor Sea is beyond Australia's home waters: at the next plan
    // it is sent to Australia's nearest harbour. With the hold off, it is not.
    public static void ACapturedHarbourSendsItsGroupsHome()
    {
        foreach (bool on in new[] { true, false })
        {
            CampaignSim tide = TideTakenOver();
            CampaignState state = tide.State;
            SideAiState ai = tide.AI.Memory(Blue);
            TaskForce australian = Navy(tide, Blue, "Australia", new GeoPoint(-11, 127));
            state.SetOwner("darwin", Red);
            Assert.True(!tide.AI.Cast.Home.Allows(Blue, "Australia", australian.Position), "(Darwin taken: beyond Australia's home waters)");
            int held = tide.AI.Commander.HeldToHome;
            Commander.HoldsToHomeWaters = on;
            try
            {
                ai.NextPlan = state.Now;
                state.PendingEngagement = null;
                tide.AI.Update();
            }
            finally
            {
                Commander.HoldsToHomeWaters = true;
            }
            AiTask now = ai.TaskOf(australian.Id);
            bool home = now is ReturnTask { PortId: string port } && state.Base(port).nation == "Australia" && state.OwnerOf(port) == Blue;
            if (on)
                Assert.True(home && tide.AI.Commander.HeldToHome > held, $"sent to Australia's nearest harbour ({now?.Describe(state) ?? "none"})");
            else
                Assert.True(!home, $"(the hold off: not sent home: {now?.Describe(state) ?? "none"})");
        }
    }

    // --- The gate where the commander chooses, boxes, landings, port calls, the way home ---------------

    // The point `nm` out from `from` on `bearing` where China's home waters (red's) end, by 5 nm steps.
    private static double Edge(CampaignSim sim, GeoPoint from, double bearing) =>
        Enumerable.Range(0, 600).Select(i => i * 5.0).First(d => !sim.AI.Cast.Home.Allows(Red, "China", GeoPoint.Offset(from, bearing, d)));

    // A warship group of `side` flying `navy`'s flag (a surface action or ASW group, no landing ships), put at sea at `at`, no task.
    private static TaskForce Warships(CampaignSim sim, string side, string navy, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.Where(t => t.SideId == side && t.Convoy == null && t.Ships.Count > 1 && !t.Ships.Any(h => sim.Invasions.LiftOf(h) > 0)
                                                          && Commander.KindOf(sim.State, sim.Catalog, t) is Commander.GroupKind.SurfaceAction or Commander.GroupKind.Asw
                                                          && Flags.OfTaskForce(sim.State, sim.Catalog, t, t.Nation) == navy).OrderBy(t => t.Id).FirstOrDefault();
        Assert.True(group != null, $"(a {navy} warship group of {side})");
        group = RhythmTests.AtSea(sim, group.Name, at);
        sim.AI.Memory(side).Tasks.RemoveAll(t => t.MoverId == group.Id);
        return group;
    }

    // A group of red's in port at `portId` of these units, filled (ready to sail).
    private static TaskForce Docked(CampaignSim sim, string name, string portId, string nation, params string[] units)
    {
        var t = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = Red, Nation = nation, PortId = portId, Position = sim.State.Position(sim.State.Base(portId)) };
        foreach (string u in units)
        {
            var h = new Hull { Id = sim.State.NextShipId(), UnitIni = u, Name = $"{name} {t.Ships.Count + 1}", Fuel = 1, HomeId = portId };
            Logistics.Fill(h, sim.Catalog.Ship(u));
            t.Ships.Add(h);
        }
        sim.State.TaskForces.Add(t);
        return t;
    }

    // ("The CanReach gate is untested") East Asia, red the game master's: his weakest group just beyond China's home waters off Singapore (a
    // red base: its defence, Defend), a Chinese surface group within its waters nearer him than a Soviet one, red's others busy. The commander's
    // own choice passes over the Chinese group (the reach test: another is picked instead) and sends the Soviet one. (Shown failing with the
    // reach test's gate taken out: the Chinese group is picked, the order's gate refuses it, and nobody defends.)
    public static void TheDefencePassesOverTheNearerChineseGroupForASovietOne()
    {
        CampaignSim asia = RhythmTests.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        HomeWaters home = asia.AI.Cast.Home;
        GeoPoint singapore = state.Position(state.Base("singapore"));
        GeoPoint yulin = state.Position(state.Base("yulin"));
        Assert.True(state.OwnerOf("singapore") == Red, "(Singapore red's)");
        // (Him: open water beyond the line within 200 nm of Singapore; the Chinese group on his way towards Yulin, inside it.)
        GeoPoint? him = null, near = null;
        foreach (int d in Enumerable.Range(6, 15).Select(i => i * 10))
            foreach (int b in Enumerable.Range(0, 24).Select(i => i * 15))
            {
                if (him != null)
                    break;
                GeoPoint p = GeoPoint.Offset(singapore, b, d);
                if (!asia.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) || home.Allows(Red, "China", p))
                    continue;
                GeoPoint? q = Enumerable.Range(4, 16).Select(k => GeoPoint.Offset(p, GeoPoint.BearingDeg(p, yulin), k * 10.0))
                    .Where(x => asia.Orders.Nav.IsOpenWater(x, NavGrid.OpenWaterDepthM) && home.Allows(Red, "China", x)).Cast<GeoPoint?>().FirstOrDefault();
                if (q != null)
                    (him, near) = (p, q);
            }
        Assert.True(him != null, "(a point beyond the line off Singapore, open water within it towards Yulin)");
        RhythmTests.Busy(asia);
        TaskForce his = state.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0 && !asia.Catalog.IsSubmarine(t.Ships[0].UnitIni)
                                                    && !t.Ships.Any(h => asia.Invasions.LiftOf(h) > 0))
            .OrderBy(t => Commander.StrengthOf(asia.Catalog, t)).ThenBy(t => t.Id).First();
        his = RhythmTests.AtSea(asia, his.Name, him.Value);
        double need = Commander.StrengthOf(asia.Catalog, his) * Commander.InterceptShare;
        TaskForce Pick(string navy) => state.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 1
                                                                   && Commander.KindOf(state, asia.Catalog, t) is Commander.GroupKind.SurfaceAction or Commander.GroupKind.Asw
                                                                   && Commander.StrengthOf(asia.Catalog, t) >= need && Flags.OfTaskForce(state, asia.Catalog, t, t.Nation) == navy
                                                                   && !t.Ships.Any(h => asia.Invasions.LiftOf(h) > 0) && !state.Definition.patrols.Any(p => p.force == t.Name))
            // (The strongest: strong enough for what red reckons of his group from its contact, which may be more than he has.)
            .OrderByDescending(t => Commander.StrengthOf(asia.Catalog, t)).ThenBy(t => t.Id).First();
        TaskForce chinese = Pick("China"), soviet = Pick("Soviet");
        double nearNm = GeoPoint.DistanceNm(near.Value, him.Value);
        // (The Soviet group well outside the nearest's window of the missions' preference, CommanderMissions.Near: not picked for its template.)
        GeoPoint far = GameMasterWorlds.OpenWater(asia, him.Value, Math.Max(nearNm * 2, nearNm + 120));
        // (Each waiting on a station at home, free for a job: an idle group's new station off Singapore would send the Chinese one home first.)
        foreach (var (g, at, anchor) in new[] { (chinese, near.Value, "yulin"), (soviet, far, "cam_ranh") })
        {
            ai.Tasks.RemoveAll(t => t.MoverId == g.Id);
            RhythmTests.AtSea(asia, g.Name, at);
            ai.Tasks.Add(new StationTask { Id = state.NextId(), MoverId = g.Id, AnchorId = anchor, Point = at, Since = state.Now });
        }
        Assert.True(!asia.AI.Commander.MayGo(ai, chinese, his.Position) && asia.AI.Commander.MayGo(ai, chinese, chinese.Position),
                    $"(the Chinese group within its waters, he beyond: {home.NearestNm(Red, "China", chinese.Position):0} / {home.NearestNm(Red, "China", his.Position):0} nm)");
        // (Red's depots each guarded already by another group: GuardDepots takes neither of these.)
        foreach (BaseDefinition depot in state.Definition.bases.Where(b => state.IsDepot(b) && b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red))
            if (state.TaskForces.FirstOrDefault(t => t.SideId == Red && t != chinese && t != soviet && t.Convoy == null && t.Ships.Count > 0
                                                     && !ai.Tasks.Any(x => x is StationTask { Guard: true } && x.MoverId == t.Id)) is TaskForce guard)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == guard.Id);
                ai.Tasks.Add(new StationTask { Id = state.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = state.Position(depot), Since = state.Now });
            }
        ai.Reorganised = state.Now;
        ai.NextPlan = state.Now;
        state.PendingEngagement = null;
        asia.AI.Update();
        bool Defends(TaskForce g) => ai.TaskOf(g.Id) is InterceptTask { Why: "intercepting a threat to our bases" or "defending a depot" or "intercepting a landing force", TargetId: var t }
                                     && t == his.Id;
        string Doing(TaskForce g) => ai.TaskOf(g.Id)?.Describe(state) ?? "none";
        Assert.True(!Defends(chinese) && Defends(soviet),
                    $"the Soviet group defends, the nearer Chinese one passed over (Chinese {GeoPoint.DistanceNm(chinese.Position, his.Position):0} nm: {Doing(chinese)}; "
                    + $"Soviet {GeoPoint.DistanceNm(soviet.Position, his.Position):0} nm: {Doing(soviet)})");
    }

    // ("Commander.Invade: landing targets are chosen without the home-waters gate") ((Rework P6, A2: rewritten to the new rule) A game master's
    // side lands only by its own plan (EnemyLandings.Plan), whose force's navy must be allowed at the target: Commander.Invade no longer runs
    // for it.) East Asia, red the game master's, its lift China's alone (the Soviet landing ships' lift taken out), its list used up (its own
    // picks). Its landing goes for a target within China's waters; with every such target red's, none is decided (none beyond); with the
    // cast's home waters off, one beyond is.
    public static void AChineseLandingSailsOnlyForATargetInItsWaters()
    {
        foreach (int run in new[] { 0, 1, 2 })
        {
            CampaignSim asia = GameMasterWorlds.Start("east_asia_1985", "blue", d =>
            {
                foreach (string unit in d.ground.lift.Keys.Where(u => !u.StartsWith("plan_", StringComparison.Ordinal)).ToList())
                    d.ground.lift.Remove(unit);
            });
            CampaignState state = asia.State;
            SideAiState ai = asia.AI.Memory(Red);
            ai.TakenOver = true;
            ai.TakeoverAt = state.Now;
            ai.LandingList.OpeningsChecked = true;
            ai.LandingList.Next = EnemyLandingPlaces.List(state.Definition, Red).Count;
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == "blue" && t.AtSea).ToList())
                GameMasterWorlds.Home(asia, t);
            HomeWaters home = asia.AI.Cast.Home;
            var inside = state.Definition.bases.Where(b => asia.Invasions.Invadable(b, Red) && Invasions.Landable(b) && home.Allows(Red, "China", state.Position(b))).ToList();
            Assert.True(inside.Count > 0 && state.Definition.bases.Any(b => asia.Invasions.Invadable(b, Red) && !home.Allows(Red, "China", state.Position(b))),
                        "(targets both within China's waters and beyond)");
            if (run > 0)
                foreach (BaseDefinition b in inside)
                    state.BaseOwner[b.id] = Red;
            asia.AI.Cast.HomeWatersOn = run < 2;
            EnemyLandings.Plan(state, asia.AI, ai);
            EnemyLanding landing = ai.Landings.FirstOrDefault(EnemyLandings.OpenBig);
            BaseDefinition target = state.Base(landing?.TargetId);
            string seen = target == null ? "none" : $"{target.name}, {home.NearestNm(Red, "China", state.Position(target)):0} nm from a Chinese harbour";
            if (run == 0)
                Assert.True(target != null && home.Allows(Red, "China", state.Position(target)), $"for a target within China's waters ({seen})");
            else if (run == 1)
                Assert.True(target == null, $"none within China's waters left: none beyond either ({seen})");
            else
                Assert.True(target != null && !home.Allows(Red, "China", state.Position(target)), $"(the cast's home waters off: one beyond: {seen})");
        }
    }

    // ("AssignBox ... the group stops at sea with no task, counted as sent") East Asia: a Chinese group on its course towards the line that runs
    // between White Beach and Guam. A box 5 nm beyond the line, its ends along it (beyond, both): no box, its course kept. A box 20 nm inside, its
    // ends across the line (one 20 nm beyond): given with the end within only. (Shown failing with the box's points not held: the first stops it
    // and gives nothing, the second gives nothing.)
    public static void ABoxIsGivenOnlyWithinItsWaters()
    {
        CampaignSim asia = GameMasterWorlds.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        HomeWaters home = asia.AI.Cast.Home;
        GeoPoint wb = state.Position(state.Base("white_beach"));
        double outward = GeoPoint.BearingDeg(wb, state.Position(state.Base("guam")));
        double edge = Edge(asia, wb, outward);
        GeoPoint over = GeoPoint.Offset(wb, outward, edge + 5), within = GeoPoint.Offset(wb, outward, edge - 20);
        Assert.True(asia.Orders.Nav.IsOpenWater(over, NavGrid.OpenWaterDepthM) && asia.Orders.Nav.IsOpenWater(within, NavGrid.OpenWaterDepthM), $"(open water at the line, {edge:0} nm out)");
        TaskForce chinese = Warships(asia, Red, "China", GeoPoint.Offset(wb, outward, edge - 100));
        Assert.True(asia.Orders.SetCourse(chinese, GeoPoint.Offset(wb, outward, edge - 60), append: false, enterPort: false) == null, "(its course)");
        int route = chinese.Route.Count;
        LaneTask none = asia.AI.Commander.AssignBox(ai, chinese, LaneTask.Scout, "test-over", "a test", over, outward, Commander.ScoutBarrierNm, Commander.ScoutHours);
        Assert.True(none == null && ai.TaskOf(chinese.Id) == null && chinese.Route.Count == route && route > 0,
                    $"beyond the line: no box, its course kept ({ai.TaskOf(chinese.Id)?.Describe(state) ?? "none"}, route {chinese.Route.Count} of {route})");
        LaneTask box = asia.AI.Commander.AssignBox(ai, chinese, LaneTask.Scout, "test-in", "a test", within, outward - 90, 40, Commander.ScoutHours);
        Assert.True(box != null && ai.TaskOf(chinese.Id) == box && box.Points.Count >= 1 && box.Points.All(p => home.Allows(Red, "China", p)),
                    $"20 nm inside: the box given, its points within ({(box == null ? "none" : string.Join(", ", box.Points.Select(p => $"{home.NearestNm(Red, "China", p):0} nm")))})");
    }

    // ("Port calls the hold refuses get no fallback") East Asia: a Chinese group at sea called in to Tanjung Priok (beyond China's waters) sails
    // for a Chinese harbour instead; in port, the call is not given and marked failed (tried again later, not at every plan). With the hold off,
    // the call is given.
    public static void APortCallBeyondItsWatersIsAWayHomeInstead()
    {
        CampaignSim asia = GameMasterWorlds.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        HomeWaters home = asia.AI.Cast.Home;
        Assert.True(!home.Allows(Red, "China", state.Position(state.Base("tanjung_priok"))), "(Tanjung Priok beyond China's waters)");
        TaskForce chinese = Warships(asia, Red, "China", GameMasterWorlds.OpenWater(asia, state.Position(state.Base("qingdao")), 150));
        AiTask given = Given(asia, Red, chinese, new ReturnTask { PortId = "tanjung_priok" });
        Assert.True(given is ReturnTask { PortId: string port } && state.Base(port).nation == "China" && home.Allows(Red, "China", state.Position(state.Base(port))),
                    $"at sea: home to a Chinese harbour instead ({given?.Describe(state) ?? "none"})");
        GameMasterWorlds.Home(asia, chinese);
        ai.HomeFailed.Remove(chinese.Id);
        given = Given(asia, Red, chinese, new ReturnTask { PortId = "tanjung_priok" });
        Assert.True(given == null && ai.HomeFailed.ContainsKey(chinese.Id), $"in port: not given, marked failed ({given?.Describe(state) ?? "none"})");
        RuleOff(() => Assert.True(Given(asia, Red, chinese, new ReturnTask { PortId = "tanjung_priok" }) is ReturnTask { PortId: "tanjung_priok" }, "(the hold off: the call given)"));
    }

    // ("GoHome ... can sail to a far Soviet depot beyond its waters, arrive, and then be sent home again") East Asia: a Chinese group within its
    // waters off Cam Ranh on its way home, bound for Tanjung Priok (beyond): at the next plan it turns for a Chinese harbour. With the hold off,
    // it sails on.
    public static void AWayHomeToAPortBeyondTurnsForAHarbourOfItsOwn()
    {
        foreach (bool on in new[] { true, false })
        {
            CampaignSim asia = GameMasterWorlds.EastAsia();
            CampaignState state = asia.State;
            SideAiState ai = asia.AI.Memory(Red);
            HomeWaters home = asia.AI.Cast.Home;
            GeoPoint off = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(state.Position(state.Base("cam_ranh")), 150 + i * 5, 120))
                .First(p => asia.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && home.Allows(Red, "China", p));
            TaskForce chinese = Warships(asia, Red, "China", off);
            Assert.True(asia.Orders.SetCourse(chinese, state.Position(state.Base("tanjung_priok")), append: false) == null && chinese.DestinationPortId == "tanjung_priok",
                        $"(bound for Tanjung Priok: {chinese.DestinationPortId})");
            ai.Tasks.Add(new ReturnTask { Id = state.NextId(), MoverId = chinese.Id, Ordered = true, Since = state.Now });
            Commander.HoldsToHomeWaters = on;
            try
            {
                ai.NextPlan = state.Now;
                state.PendingEngagement = null;
                asia.AI.Update();
            }
            finally
            {
                Commander.HoldsToHomeWaters = true;
            }
            AiTask now = ai.TaskOf(chinese.Id);
            if (on)
                Assert.True(now is ReturnTask { PortId: string port } && state.Base(port).nation == "China", $"it turns for a Chinese harbour ({now?.Describe(state) ?? "none"})");
            else
                Assert.True(now is ReturnTask { PortId: null } && chinese.DestinationPortId == "tanjung_priok", $"(the hold off: it sails on: {now?.Describe(state) ?? "none"}, {chinese.DestinationPortId})");
        }
    }

    // ("A 5 nm overshoot ... a 1,000 nm trip home") East Asia: a Chinese group 5 nm beyond the line between White Beach and Guam, chasing his
    // group further out: at the next plan the chase is given up and the group goes back to a station within China's waters, not to a harbour.
    // (Shown failing with the over-the-line chase sent home as before.)
    public static void AFewMilesOverTheLineItGoesBackToItsStation()
    {
        CampaignSim asia = GameMasterWorlds.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        HomeWaters home = asia.AI.Cast.Home;
        GeoPoint wb = state.Position(state.Base("white_beach"));
        double outward = GeoPoint.BearingDeg(wb, state.Position(state.Base("guam")));
        double edge = Edge(asia, wb, outward);
        TaskForce chinese = Warships(asia, Red, "China", GeoPoint.Offset(wb, outward, edge + 5));
        TaskForce his = RhythmTests.AtSea(asia, state.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 1).Name, GeoPoint.Offset(wb, outward, edge + 120));
        ai.Tasks.Add(new InterceptTask { Id = state.NextId(), MoverId = chinese.Id, TargetId = his.Id, Why = "a test", Since = state.Now });
        ai.NextPlan = state.Now;
        state.PendingEngagement = null;
        asia.AI.Update();
        AiTask now = ai.TaskOf(chinese.Id);
        // ((1.0.1, game master takeover, package 3, row 24) On a side the game master owns an idle group holds no station: it goes home idle
        // (ReturnTask.Idle), free for the share on its way.)
        Assert.True(InterceptTask.GaveUp(ai, state, chinese.Id, his.Id) && (now is ReturnTask { Idle: true } || now is StationTask { Homeward: false } s && home.Allows(Red, "China", s.Point)),
                    $"the chase given up, home idle or back to a station within China's waters ({now?.Describe(state) ?? "none"})");
    }

    // --- No harbour left, a way home after a battle, the hunt moved, an arrival's chase refused --------------------------

    // Hold the Gap, the Pact the game master's: the Syrian Navy at sea 80 nm off Tartus; Tartus taken, Syria has no harbour left (its forces'
    // home base, Tartus, not held either): its waters are nowhere. At the next plan it is given the plain way home (no port named: the side's best
    // port), not left stopped at sea with every order refused; a later plan leaves that way home be. (Shown failing with the no-harbour rule
    // taken out: no task, or a station.)
    public static void ANavyWithNoHarbourLeftGoesHomeThePlainWay()
    {
        CampaignSim gap = World("atlantic_1972_hold_the_gap", Blue);
        CampaignState state = gap.State;
        SideAiState ai = gap.AI.Memory(Red);
        ai.TakenOver = true;
        ai.TakeoverAt = state.Now;
        ai.TakeoverStrength = gap.AI.Cast.SideStrength(Red);
        TaskForce syrian = Navy(gap, Red, "Syria", GameMasterWorlds.OpenWater(gap, state.Position(state.Base("tartus")), 80));
        state.SetOwner("tartus", Blue);
        Assert.True(gap.AI.Cast.Home.HarbourIds(Red, "Syria").Count == 0 && !gap.AI.Cast.Home.Allows(Red, "Syria", syrian.Position)
                    && gap.AI.Commander.HeldNavy(ai, syrian) == "Syria", "(Tartus taken: Syria has no harbour left, its waters nowhere)");
        int held = gap.AI.Commander.HeldToHome;
        for (int plan = 0; plan < 2; plan++)
        {
            ai.NextPlan = state.Now;
            state.PendingEngagement = null;
            gap.AI.Update();
            AiTask now = ai.TaskOf(syrian.Id);
            Assert.True(now is ReturnTask { PortId: null } && syrian.AtSea && gap.AI.Commander.HeldToHome == held + 1,
                        $"plan {plan + 1}: the plain way home, given once ({now?.Describe(state) ?? "none"}, bound for {syrian.DestinationPortId ?? "nothing yet"}, held {gap.AI.Commander.HeldToHome - held})");
            state.Now = state.Now.AddMinutes(30);
        }
    }

    // East Asia, red the game master's: a Chinese group in the East China Sea within its waters, sent home after a battle to Tanjung Priok
    // (beyond them) with the enemies it fought towards its nearest Chinese harbour: at the next plan it turns for a Chinese harbour whose bearing is
    // more than a right angle off the enemies', not the nearest, and is not left stopped at sea. Rhythm.SendHome keeps where the enemies were on
    // the way home. (Shown failing with the turn taken out (the task dropped, the group stopped) and with the bearing not weighed (the nearest).)
    public static void AWayHomeAfterABattleTurnsForItsOwnHarbourAwayFromTheEnemy()
    {
        CampaignSim asia = GameMasterWorlds.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        HomeWaters home = asia.AI.Cast.Home;
        GeoPoint at = GameMasterWorlds.OpenWater(asia, new GeoPoint(27.5, 123), 20);
        TaskForce chinese = Warships(asia, Red, "China", at);
        string nearest = home.NearestHarbourId(Red, "China", at);
        GeoPoint enemy = GeoPoint.Offset(at, GeoPoint.BearingDeg(at, state.Position(state.Base(nearest))), 60);
        bool Away(string id) => Math.Abs(((GeoPoint.BearingDeg(at, state.Position(state.Base(id))) - GeoPoint.BearingDeg(at, enemy)) % 360 + 540) % 360 - 180) > 90;
        string expected = home.HarbourIds(Red, "China").Where(Away).OrderBy(id => GeoPoint.DistanceNm(at, state.Position(state.Base(id)))).First();
        Assert.True(home.Allows(Red, "China", at) && !home.Allows(Red, "China", state.Position(state.Base("tanjung_priok"))) && expected != nearest,
                    $"(within China's waters, Tanjung Priok beyond; nearest {nearest}, away from the enemy {expected})");
        Rhythm.SendHome(state, ai, chinese, enemy);
        Assert.True(ai.TaskOf(chinese.Id) is ReturnTask { Away: GeoPoint kept } && GeoPoint.DistanceNm(kept, enemy) < 0.01, "sent home after a battle: where the enemies were kept");
        ai.Tasks.RemoveAll(t => t.MoverId == chinese.Id);
        chinese.Route.Clear();
        chinese.DestinationPortId = null;
        ai.Tasks.Add(new ReturnTask { Id = state.NextId(), MoverId = chinese.Id, PortId = "tanjung_priok", Away = enemy, Since = state.Now });
        ai.NextPlan = state.Now;
        state.PendingEngagement = null;
        asia.AI.Update();
        AiTask now = ai.TaskOf(chinese.Id);
        Assert.True(now is ReturnTask { PortId: string port } && port == expected,
                    $"it turns for {state.Base(expected).name}, away from the enemy ({now?.Describe(state) ?? "none"}; nearest {state.Base(nearest).name})");
    }

    // East Asia: a Chinese group searching for one of his boats; a fresher lead 5 nm inside China's waters on the line between White Beach and
    // Guam, the group off to one side along the line, so that its new box runs across the line: the box moves there with only its points within
    // China's waters, as AssignBox gives them. With the hold off, a point beyond.
    public static void AHuntMovedToAFresherLeadKeepsToItsWaters()
    {
        CampaignSim asia = GameMasterWorlds.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        HomeWaters home = asia.AI.Cast.Home;
        GeoPoint wb = state.Position(state.Base("white_beach"));
        double outward = GeoPoint.BearingDeg(wb, state.Position(state.Base("guam")));
        double edge = Edge(asia, wb, outward);
        GeoPoint lead = GeoPoint.Offset(wb, outward, edge - 5);
        TaskForce chinese = Warships(asia, Red, "China", GameMasterWorlds.OpenWater(asia, GeoPoint.Offset(lead, outward + 90, 60), 0));
        LaneTask Box()
        {
            var box = new LaneTask { Id = state.NextId(), MoverId = chinese.Id, Kind = LaneTask.Hunt, Lane = LaneTask.Hunt + ":99001", Name = "a submarine", Center = chinese.Position, Since = state.Now };
            box.Points.Add(chinese.Position);
            return box;
        }
        var fresh = new SubLead { MoverId = 99001, At = lead, RadiusNm = Commander.HuntBoxNm, Learnt = state.Now, Source = "a test" };
        LaneTask moved = Box();
        Assert.True(asia.AI.Commander.MoveHunt(ai, moved, chinese, fresh) && moved.Points.Count > 0 && moved.Points.All(p => home.Allows(Red, "China", p)),
                    $"moved, its points within China's waters ({string.Join(", ", moved.Points.Select(p => $"{home.NearestNm(Red, "China", p):0} nm"))})");
        RuleOff(() =>
        {
            LaneTask loose = Box();
            asia.AI.Commander.MoveHunt(ai, loose, chinese, fresh);
            Assert.True(loose.Points.Any(p => !home.Allows(Red, "China", p)), "(the hold off: a point beyond)");
        });
    }

    // East Asia: an arrival of red's, a Chinese group placed 2 nm inside China's waters to wait on his route at a point 2 nm beyond the line
    // (the ambush's wait, which the order's gate refuses), the group holding a station with its course: its chase is not given, and it keeps its
    // station and its course, the arrival not marked sent. With the hold off, the waiting chase is given. (Shown failing with the course dropped
    // before the chase is given, as before.)
    public static void AnArrivalsRefusedChaseKeepsItsOldTaskAndCourse()
    {
        CampaignSim asia = GameMasterWorlds.EastAsia();
        CampaignState state = asia.State;
        SideAiState ai = asia.AI.Memory(Red);
        GeoPoint wb = state.Position(state.Base("white_beach"));
        double outward = GeoPoint.BearingDeg(wb, state.Position(state.Base("guam")));
        double edge = Edge(asia, wb, outward);
        GeoPoint wait = GeoPoint.Offset(wb, outward, edge + 2);
        TaskForce chinese = Warships(asia, Red, "China", GeoPoint.Offset(wb, outward, edge - 2));
        TaskForce his = RhythmTests.AtSea(asia, state.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 1 && !asia.Catalog.IsSubmarine(t.Ships[0].UnitIni)).Name,
                                          GeoPoint.Offset(wb, outward, edge - 200));
        Assert.True(asia.Orders.SetCourse(his, GeoPoint.Offset(wb, outward, edge + 300), append: false, enterPort: false) == null && his.Route.Count > 0, "(his course out past the line)");
        double? hours = Rhythm.HoursNear(his, wait, Rhythm.AmbushTurnNm);
        Assert.True(hours != null, "(his route passes the wait point)");
        GeoPoint stationAt = GeoPoint.Offset(wb, outward, edge - 60);
        AiTask Setup()
        {
            ai.Tasks.RemoveAll(t => t.MoverId == chinese.Id);
            ai.Arrivals.RemoveAll(a => a.Id == 9001);
            ai.Rhythm.Ambushes.RemoveAll(a => a.ArrivalId == 9001);
            chinese.Position = GeoPoint.Offset(wb, outward, edge - 2);
            Assert.True(asia.Orders.SetCourse(chinese, stationAt, append: false, enterPort: false) == null && chinese.Route.Count > 0, "(its course to its station)");
            var station = new StationTask { Id = state.NextId(), MoverId = chinese.Id, Point = stationAt, Since = state.Now };
            ai.Tasks.Add(station);
            ai.Arrivals.Add(new Arrival { Id = 9001, SideId = Red, Purpose = ArrivalPurpose.Everyday, Decided = state.Now, Due = state.Now, At = wait, WaitAt = wait, TargetId = his.Id, GroupId = chinese.Id,
                                          Region = Rhythm.RegionKey(state, his.Position) });
            ai.Rhythm.Ambushes.Add(new Ambush { Id = state.NextId(), ArrivalId = 9001, TaskForceId = his.Id, Point = wait, SetAt = state.Now, Until = state.Now.AddHours(hours.Value + Rhythm.AmbushOverHours) });
            return station;
        }
        AiTask before = Setup();
        int route = chinese.Route.Count;
        Assert.True(!asia.AI.Cast.Home.Allows(Red, "China", wait) && asia.AI.Commander.MayGo(ai, chinese, his.Position), "(the wait point beyond China's waters, he within)");
        asia.AI.Commander.SendArrivals(asia.AI.View(Red), ai);
        Arrival arrival = ai.Arrivals.First(a => a.Id == 9001);
        Assert.True(ai.TaskOf(chinese.Id) == before && chinese.Route.Count == route && route > 0 && !arrival.Sent,
                    $"the chase refused: its station and course kept, not sent ({ai.TaskOf(chinese.Id)?.Describe(state) ?? "none"}, route {chinese.Route.Count} of {route})");
        RuleOff(() =>
        {
            Setup();
            asia.AI.Commander.SendArrivals(asia.AI.View(Red), ai);
            Assert.True(ai.TaskOf(chinese.Id) is InterceptTask { WaitAt: not null } && ai.Arrivals.First(a => a.Id == 9001).Sent,
                        $"(the hold off: the waiting chase given: {ai.TaskOf(chinese.Id)?.Describe(state) ?? "none"})");
        });
    }

    // (Saves from before must load) An arrival saved before home waters (no nation, no navies, no AnyWaters) loads and is placed as before: its
    // ships under their classes' flags, nothing held to home waters.
    public static void AnOlderSavesArrivalLoadsAndIsPlaced()
    {
        CampaignSim sim = World("pacific_1985_red_tide", Red);
        GeoPoint off = GeoPoint.Offset(sim.State.Position(sim.State.Base("yokosuka")), 150, 150);
        Arrival a = Draws(sim, Blue, off, 10).First(x => x.Classes.Count >= 2);
        a.Nation = null;
        a.Navies.Clear();
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        string old = Regex.Replace(Regex.Replace(json, ",\\s*\"Navies\"\\s*:\\s*\\[[^\\]]*\\]", ""), ",\\s*\"AnyWaters\"\\s*:\\s*(true|false)", "");
        Assert.True(!old.Contains("\"Navies\"") && !old.Contains("\"AnyWaters\""), "the new fields taken out, as an older save has none");
        CampaignState loaded = CampaignSave.Read(old, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"an older save loads ({refused})");
        var again = new CampaignSim(loaded, GameMasterWorlds.Nav("pacific_1985_red_tide"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        Arrival back = again.AI.Memory(Blue).Arrivals.First(x => x.Id == a.Id);
        Assert.True(back.Nation == null && back.Navies.Count == 0 && !back.AnyWaters, "its new fields read as empty");
        TaskForce group = again.AI.Cast.Place(back, force: true);
        Assert.True(group != null && group.Ships.All(h => h.Nation == null), $"placed, its ships under their classes' flags ({group?.Name})");
    }
}
