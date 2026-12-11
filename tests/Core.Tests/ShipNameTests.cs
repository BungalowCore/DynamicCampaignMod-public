using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P7, package F, warnings and intelligence: plausible names of extra hulls once the
// real ones are used) The names of the game master's new hulls (Shipyards.NameHull): a class's real names never given, then one whose bearer
// was only taken off the map, then its navy's extra names of the kind (hull_names.json "extras"), then numbers. A name he sank never returns, on
// any class (CampaignState.HullNamesSunk, written where enemy kills are logged); a removed ship's name may (HullNamesRemoved, Cast.RemoveQuietly).
// The player's side as before. Both sets cross a save; an older save loads with them empty.
internal static class ShipNameTests
{
    private const string Kiev = "wp_takr_kiev", Kirov = "wp_rkr_kirov";

    // East Asia from its start, red taken over by the game master, the player blue, the fog's intel cleared, calm weather.
    private static CampaignSim EastAsia()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        var sim = new CampaignSim(StateFactory.Create(GameMasterWorlds.Def("east_asia_1985"), catalog), GameMasterWorlds.Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        sim.AI.Memory("red").TakenOver = true;
        return sim;
    }

    // A class's real names for a hull of the side (its list, else the game's hulls), as NameHull gives them.
    private static List<string> Real(CampaignSim sim, string side, string unit)
    {
        var hull = new Hull { UnitIni = unit };
        return HullNames.ListFor(sim.State, sim.Catalog, side, hull)?.Select(n => n.Trim()).ToList()
               ?? sim.Catalog.Ship(unit).Hulls.Select(h => h.Name).ToList();
    }

    private static List<string> Extras(CampaignSim sim, string side, string unit) =>
        HullNames.ExtrasFor(sim.State, sim.Catalog, side, new Hull { UnitIni = unit }) ?? new List<string>();

    // No hull of the class afloat on the side.
    private static void Clear(CampaignSim sim, string side, string unit)
    {
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == side))
            t.Ships.RemoveAll(s => s.UnitIni == unit);
    }

    // A group of the side in one of its ports with hulls of `unit` under `names`.
    private static TaskForce Group(CampaignSim sim, string side, string unit, params string[] names)
    {
        string port = sim.State.TaskForces.First(t => t.SideId == side && t.PortId != null).PortId;
        var group = new TaskForce { Id = sim.State.NextId(), Name = $"Test {sim.State.NextId()}", SideId = side, PortId = port, Position = sim.State.Position(sim.State.Base(port)) };
        foreach (string name in names)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = name };
            Logistics.Fill(hull, sim.Catalog.Ship(unit));
            group.Ships.Add(hull);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    private static Hull Named(CampaignSim sim, string side, string unit, bool preview = false)
    {
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit };
        Shipyards.NameHull(sim.State, sim.Catalog, hull, side, preview);
        return hull;
    }

    // A ship of his sinks `their` in a battle, its result applied (Battles.Apply: the kill log).
    private static void Sink(CampaignSim sim, TaskForce theirGroup, Hull their)
    {
        TaskForce ourGroup = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0 && t.Convoy == null);
        Hull our = ourGroup.Ships[0];
        var plan = new BattlePlan { Engagement = new Engagement { Id = sim.State.NextId(), Point = theirGroup.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = $"o{our.Id}", SideId = "blue", UnitIni = our.UnitIni, Kind = BattleUnitKind.Ship, Hull = our, TaskForce = ourGroup,
                                        GroupName = ourGroup.Name, GroupId = ourGroup.Id, Position = ourGroup.Position });
        plan.Units.Add(new BattleUnit { Tag = $"e{their.Id}", SideId = "red", UnitIni = their.UnitIni, Kind = BattleUnitKind.Ship, Hull = their, TaskForce = theirGroup,
                                        GroupName = theirGroup.Name, GroupId = theirGroup.Id, Position = theirGroup.Position });
        sim.Battles.Apply(plan, new HashSet<string> { $"e{their.Id}" }, 1);
    }

    // His sinking of an enemy ship is kept where the kill is logged (CampaignLogs.Result: a battle's result; ShipLost: caught where he took her
    // port); his own side's loss is not (HullNamesGiven keeps those, as before).
    public static void AKillIsKeptAsSunkWhereItIsLogged()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        TaskForce red = state.TaskForces.First(t => t.SideId == "red" && t.Ships.Count >= 2);
        Hull first = red.Ships[0], second = red.Ships[1];
        Assert.True(state.HullNamesSunk.Count == 0, "(none at the start)");
        Sink(sim, red, first);
        Assert.True(HullNames.WasSunk(state, "red", first.Name), $"{first.Name} sunk in a battle: kept ({string.Join(", ", state.HullNamesSunk)})");
        CampaignLogs.ShipLost(state, sim.Catalog, red, second, "Caught in port", "here");
        Assert.True(HullNames.WasSunk(state, "red", second.Name), $"{second.Name} caught in port: kept");
        TaskForce blue = state.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0);
        CampaignLogs.ShipLost(state, sim.Catalog, blue, blue.Ships[0], "Caught in port", "here");
        Assert.True(state.HullNamesSunk.All(k => k.StartsWith("red|")), "his own side's loss not in it");
    }

    // (Sink the Minsk, use up the list: the next carrier is not Minsk.) Minsk sunk in a battle; every other Kiev name given before and
    // only taken off the map: those return, never Minsk; with them afloat an extra name; an extra sunk on a Kiev is never given to a Kirov (the
    // same kind).
    public static void ASunkNameNeverReturnsOnAnyClass()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        List<string> real = Real(sim, "red", Kiev);
        string minsk = real.FirstOrDefault(n => n.Contains("Minsk"));
        Assert.True(minsk != null && real.Count >= 2, $"(the Kiev's names: {string.Join(", ", real)})");
        Clear(sim, "red", Kiev);
        TaskForce group = Group(sim, "red", Kiev, minsk);
        HullNames.Given(state, "red", group.Ships[0]);
        Sink(sim, group, group.Ships[0]);
        Assert.True(HullNames.WasSunk(state, "red", minsk), "(Minsk sunk)");
        List<string> others = real.Where(n => n != minsk).ToList();
        foreach (string name in others)
        {
            HullNames.Given(state, "red", new Hull { UnitIni = Kiev, Name = name });
            HullNames.Removed(state, "red", new Hull { UnitIni = Kiev, Name = name });
        }
        HullNames.Removed(state, "red", new Hull { UnitIni = Kiev, Name = minsk });
        Assert.True(!HullNames.MayReturn(state, "red", minsk), "a name he sank is never kept as removed");
        TaskForce afloat = Group(sim, "red", Kiev);
        foreach (string _ in others)
        {
            Hull next = Named(sim, "red", Kiev);
            Assert.True(others.Contains(next.Name) && !HullNames.Same(next.Name, minsk), $"a removed one returns ({next.Name}), not {minsk}");
            afloat.Ships.Add(next);
        }
        List<string> extras = Extras(sim, "red", Kiev);
        Assert.True(extras.Count >= 2, "(the Soviet capital ships' extras)");
        Hull extra = Named(sim, "red", Kiev);
        Assert.True(extra.Name == extras[0] && !HullNames.Same(extra.Name, minsk), $"the list used up: the first extra ({extra.Name}), not {minsk}");
        TaskForce sunkExtra = Group(sim, "red", Kiev, extra.Name);
        Sink(sim, sunkExtra, sunkExtra.Ships[0]);
        Clear(sim, "red", Kirov);
        Group(sim, "red", Kirov, Real(sim, "red", Kirov).ToArray());
        Assert.True(Extras(sim, "red", Kirov).SequenceEqual(extras), "(a Kirov is of the same kind)");
        Hull kirov = Named(sim, "red", Kirov);
        Assert.True(kirov.Name == extras[1], $"{extras[0]} sunk on a Kiev: a Kirov is not given it ({kirov.Name}, {extras[1]} expected)");
    }

    // (A name of a ship only taken off the map may return) A red group the game master takes off the map (Cast.RemoveQuietly): its
    // ships' names kept as removed; its class's other names given and gone, the removed name returns; given again, it leaves the set.
    public static void ARemovedShipsNameMayReturn()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory("red");
        TaskForce leaving = null;
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == "red" && t.Ships.Count > 0 && t.PortId != null).ToList())
        {
            ai.Tasks.RemoveAll(k => k.MoverId == t.Id);
            if (sim.AI.Cast.RemoveRefusal(t) == null)
            {
                leaving = t;
                break;
            }
        }
        Assert.True(leaving != null, "(a red group may leave)");
        Hull hull = leaving.Ships[0];
        string unit = hull.UnitIni, name = hull.Name;
        Assert.True(sim.AI.Cast.RemoveQuietly(leaving) == null, "it leaves");
        Assert.True(HullNames.MayReturn(state, "red", name), $"{name}: kept as removed");
        Clear(sim, "red", unit);
        foreach (string other in Real(sim, "red", unit))
            HullNames.Given(state, "red", new Hull { UnitIni = unit, Name = other });
        Hull preview = Named(sim, "red", unit, preview: true);
        Assert.True(HullNames.Same(preview.Name, name), $"the class's names all given: the removed one returns ({preview.Name}, {name})");
        Assert.True(HullNames.MayReturn(state, "red", name), "(a preview keeps it in the set)");
        Hull back = Named(sim, "red", unit);
        Assert.True(HullNames.Same(back.Name, name) && !HullNames.MayReturn(state, "red", name), $"given again: out of the set ({back.Name})");
    }

    // The order: a real name never given; then a real one only taken off the map; then the extras, in their order.
    public static void ExtraNamesComeAfterTheRealOnes()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        List<string> real = Real(sim, "red", Kiev), extras = Extras(sim, "red", Kiev);
        Clear(sim, "red", Kiev);
        foreach (string name in real.Skip(1))
            HullNames.Given(state, "red", new Hull { UnitIni = Kiev, Name = name });
        Assert.True(Named(sim, "red", Kiev, preview: true).Name == real[0], "a real name never given first");
        HullNames.Given(state, "red", new Hull { UnitIni = Kiev, Name = real[0] });
        HullNames.Removed(state, "red", new Hull { UnitIni = Kiev, Name = real[1] });
        Assert.True(Named(sim, "red", Kiev, preview: true).Name == real[1], "then one whose bearer was only taken off the map");
        state.HullNamesRemoved.Clear();
        Hull extra = Named(sim, "red", Kiev, preview: true);
        Assert.True(extra.Name == extras[0] && extra.Renamed && extra.Variant == null, $"then the extras ({extra.Name}, the class's Default under it)");
    }

    // The extras used up (every one afloat on the side): a number never given; one of them only taken off the map returns before it.
    public static void NumbersComeAfterTheExtras()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        List<string> real = Real(sim, "red", Kiev), extras = Extras(sim, "red", Kiev);
        Clear(sim, "red", Kiev);
        Group(sim, "red", Kiev, real.ToArray());
        TaskForce extraGroup = Group(sim, "red", Kiev, extras.ToArray());
        foreach (Hull h in extraGroup.Ships)
            HullNames.Given(state, "red", h);
        Hull numbered = Named(sim, "red", Kiev, preview: true);
        string type = sim.Catalog.DisplayName(Kiev);
        Assert.True(numbered.Name.StartsWith(type) && !extras.Contains(numbered.Name), $"a number after the extras ({numbered.Name})");
        Hull gone = extraGroup.Ships.Last();
        extraGroup.Ships.Remove(gone);
        Assert.True(Named(sim, "red", Kiev, preview: true).Name.StartsWith(type), $"{gone.Name} given and gone, not removed: never again");
        HullNames.Removed(state, "red", gone);
        Assert.True(Named(sim, "red", Kiev, preview: true).Name == gone.Name, $"{gone.Name} only taken off the map: before the numbers");
    }

    // Extras are shared by the classes of a kind: one afloat on a Kiev is not given to a Kirov at the same time.
    public static void AnExtraNameIsNeverAfloatTwice()
    {
        CampaignSim sim = EastAsia();
        List<string> extras = Extras(sim, "red", Kiev);
        Clear(sim, "red", Kiev);
        Clear(sim, "red", Kirov);
        Group(sim, "red", Kiev, Real(sim, "red", Kiev).ToArray());
        Group(sim, "red", Kirov, Real(sim, "red", Kirov).ToArray());
        TaskForce afloat = Group(sim, "red", Kiev);
        Hull kiev = Named(sim, "red", Kiev);
        afloat.Ships.Add(kiev);
        Hull kirov = Named(sim, "red", Kirov);
        Assert.True(kiev.Name == extras[0] && kirov.Name == extras[1], $"one name each ({kiev.Name}, {kirov.Name})");
    }

    // The player's side as before: no extras (blue's US has some in East Asia's file), no removed name returning, a number once his list is used.
    public static void ThePlayersNamesAreUnchanged()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        Hull one = state.TaskForces.Where(t => t.SideId == "blue").SelectMany(t => t.Ships)
            .First(s => HullNames.ListFor(state, sim.Catalog, "blue", s) is List<string> list && list.Count >= 2
                        && HullNames.ExtrasFor(state, sim.Catalog, "blue", s) != null);
        string unit = one.UnitIni;
        List<string> real = Real(sim, "blue", unit);
        Clear(sim, "blue", unit);
        foreach (string name in real)
        {
            HullNames.Given(state, "blue", new Hull { UnitIni = unit, Name = name });
            HullNames.Removed(state, "blue", new Hull { UnitIni = unit, Name = name });
        }
        Assert.True(state.HullNamesRemoved.Count == 0, "his side's names are never kept as removed");
        Hull next = Named(sim, "blue", unit, preview: true);
        Assert.True(next.Name.StartsWith(sim.Catalog.DisplayName(unit)) && !HullNames.ExtrasFor(state, sim.Catalog, "blue", one).Contains(next.Name),
                    $"his list used: a number ({next.Name})");
    }

    // Saved and loaded with the game, both sets; an older save (neither field) loads with them empty and names hulls.
    public static void SunkNamesCrossASave()
    {
        CampaignSim sim = EastAsia();
        CampaignState state = sim.State;
        HullNames.Sunk(state, "red", new Hull { UnitIni = Kiev, Name = "TAVKR Minsk" });
        HullNames.Removed(state, "red", new Hull { UnitIni = Kiev, Name = "TAVKR Kiev" });
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 13), CampaignTime = state.Now };
        string saved = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
        Assert.True(loaded != null && HullNames.WasSunk(loaded, "red", "TAVKR Minsk") && HullNames.MayReturn(loaded, "red", "TAVKR Kiev")
                    && loaded.HullNamesSunk.Count == 1 && loaded.HullNamesRemoved.Count == 1, $"saved ({refused})");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        string older = saved.Replace("\"HullNamesSunk\"", "\"HullNamesSunkGone\"").Replace("\"HullNamesRemoved\"", "\"HullNamesRemovedGone\"");
        CampaignState old = CampaignSave.Read(older, state.Definition, out _, out string oldRefused);
        Assert.True(old != null && old.HullNamesSunk.Count == 0 && old.HullNamesRemoved.Count == 0, $"an older save: both empty ({oldRefused})");
        var hull = new Hull { Id = old.NextShipId(), UnitIni = Kiev };
        Shipyards.NameHull(old, sim.Catalog, hull, "red", preview: true);
        Assert.True(!string.IsNullOrEmpty(hull.Name), $"and names a hull ({hull.Name})");
    }

    // The data: each campaign's extras load (hull_names.json, checked at load against its lists), none a name of the game's hulls of that year
    // (the unit snapshot) or of the lists, about a dozen each, none twice in a navy; the navies and kinds the game master places have theirs.
    // ((Rework P7) A carrier takes her navy's "carrier" names where it has them (US: presidents), a battleship the
    // "capital" ones (US: states); a navy with no carrier list (Soviet) names its carriers from "capital".)
    public static void ACarrierTakesHerNavysCarrierNames()
    {
        CampaignSim sim = EastAsia();
        HullNamesDefinition names = sim.State.Definition.hullNames;
        List<string> carrier = names.ExtrasFor("US", "carrier"), capital = names.ExtrasFor("US", "capital");
        Assert.True(carrier != null && capital != null && !carrier.Intersect(capital).Any(), "(the US has both lists, apart)");
        Assert.True(HullNames.KindOf(sim.State, sim.Catalog, "usn_cvn_nimitz") == "capital" && HullNames.KindOf(sim.State, sim.Catalog, "usn_bb_iowa") == "capital", "(both capital ships)");
        Assert.True(Extras(sim, "blue", "usn_cvn_nimitz").SequenceEqual(carrier), $"a carrier: {string.Join(", ", Extras(sim, "blue", "usn_cvn_nimitz").Take(2))}");
        Assert.True(Extras(sim, "blue", "usn_bb_iowa").SequenceEqual(capital), $"a battleship: {string.Join(", ", Extras(sim, "blue", "usn_bb_iowa").Take(2))}");
        Assert.True(names.ExtrasFor("Soviet", "carrier") == null && Extras(sim, "red", Kiev).SequenceEqual(names.ExtrasFor("Soviet", "capital")), "no Soviet carrier list: the capital one");
    }

    public static void NoExtraNameIsARealOne()
    {
        var wanted = new Dictionary<string, string[]>
        {
            ["east_asia_1985"] = new[] { "Soviet|capital", "Soviet|escort", "Soviet|patrol", "Soviet|submarine", "Soviet|landing", "China|escort", "China|patrol", "China|submarine", "China|landing" },
            ["pacific_1985_red_tide"] = new[] { "US|capital", "US|carrier", "US|escort", "US|patrol", "US|submarine", "US|landing", "Japan|escort", "Japan|submarine", "Australia|escort", "Australia|submarine" },
            ["atlantic_1972_hold_the_gap"] = new[] { "Soviet|capital", "Soviet|escort", "Soviet|patrol", "Soviet|submarine", "Soviet|landing", "Egypt|escort", "Egypt|patrol", "Egypt|submarine",
                                                     "Bulgaria|patrol", "DDR|patrol", "Poland|patrol", "Romania|patrol", "Syria|patrol" },
            ["atlantic_1972_red_storm_rising"] = new[] { "US|capital", "US|carrier", "US|escort", "US|submarine", "UK|escort", "UK|submarine", "Canada|escort", "Canada|submarine", "Denmark|escort",
                                                         "Denmark|patrol", "Denmark|submarine", "France|escort", "France|submarine", "Germany|escort", "Germany|patrol", "Germany|submarine",
                                                         "Greece|escort", "Greece|submarine", "Italy|escort", "Italy|submarine", "Netherlands|escort", "Netherlands|submarine", "Norway|escort",
                                                         "Norway|patrol", "Norway|submarine", "Portugal|escort", "Portugal|submarine", "Turkey|escort", "Turkey|submarine" },
        };
        foreach (var campaign in wanted)
        {
            CampaignDefinition definition = GameMasterWorlds.Def(campaign.Key);
            HullNamesDefinition names = definition.hullNames;
            SnapshotCatalog catalog = RatingsTests.CatalogOf(definition.start.Year < 1980 ? 1972 : 1985);
            var real = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ShipSpec spec in catalog.Data.Ships.Values)
                foreach (var h in spec.Hulls)
                {
                    real.Add(h.Name ?? "");
                    real.Add(h.Short ?? "");
                }
            foreach (string name in names.classes.Values.SelectMany(c => c.names))
                real.Add(Hull.ShortName(name.Trim()));
            foreach (string pair in campaign.Value)
            {
                string[] p = pair.Split('|');
                List<string> extras = names.ExtrasFor(p[0], p[1]);
                Assert.True(extras != null && extras.Count >= 10, $"{campaign.Key}: {pair} has its extras ({extras?.Count ?? 0})");
            }
            foreach (var navy in names.extras)
            {
                List<string> all = navy.Value.Values.SelectMany(v => v).Select(n => n.Trim()).ToList();
                Assert.True(all.Distinct(StringComparer.OrdinalIgnoreCase).Count() == all.Count, $"{campaign.Key}: {navy.Key}'s extras once each");
                string clash = all.FirstOrDefault(n => real.Contains(n) || real.Contains(Hull.ShortName(n)));
                Assert.True(clash == null, $"{campaign.Key}: {navy.Key}'s extra \"{clash}\" is a real name");
            }
        }
    }
}
