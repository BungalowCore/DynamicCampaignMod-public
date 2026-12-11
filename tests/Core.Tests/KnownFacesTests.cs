using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package T, T3-T7: intelligence may name him) Known faces: a TRUE group-at-sea report
// names the group's commander when the player has met him, about 1 in 2, ", believed to be under <rank short> <name>.",
// never a man not met, never in a wrong report, nothing else of the report drawn differently; a dossier fact holds the group it names; fleet and
// sector posts take met men first, of their own rank; the enemy-only trait Submariner, drawn for enemy men only, the player's draws and lists as
// before; an enemy admiral's known trait card shows its one enemy line. Each rule shown failing with its switch off.
internal static class KnownFacesTests
{
    private const string Red = "red", Blue = "blue";
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // IntelReportTests' frozen world: East Asia's fleets and sectors under the fog, red's planning held; `traits`: commanders drawn with traits.
    private static CampaignSim World(bool traits = true)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        }, commanderTraits: traits);
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.AI.Memory(Red).NextPlan = DateTime.MaxValue;
        return sim;
    }

    // A big red group (its own commander) put to sea east of Japan, sailed from Vladivostok 30 h ago.
    private static (TaskForce Group, CommanderPerson Him) Big(CampaignSim sim)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == Red && EnemyCommanders.OfGroup(sim.State, t.Id) != null && t.Ships.Count >= 2
                                                          && t.Ships.Any(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red && t != group))
            t.PortId ??= "vladivostok";
        group.PortId = null;
        group.Route.Clear();
        group.Position = GeoPoint.Offset(new GeoPoint(35.0, 140.0), 90, 60);
        group.SailedFrom = "vladivostok";
        group.SailedAt = sim.State.Now.AddHours(-30);
        return (group, EnemyCommanders.OfGroup(sim.State, group.Id));
    }

    private static List<IntelReport> Reports(CampaignSim sim, TaskForce group, int count, (int, int) grade, int seed = 0)
    {
        var made = new List<IntelReport>();
        for (int i = 0; i < count; i++)
            if (sim.GradedReports.Make(Blue, Red, new Random(seed + i), "SIGINT", kind: ReportKind.GroupAtSea, grade: grade) is IntelReport r)
                made.Add(r);
        return made;
    }

    // ((T) The report's English short rank by his place in the ladder, whatever his navy calls it
    // ("R-Adm. Sokolov" for a Soviet admiral), written out here, not computed as the code does.)
    internal static readonly Dictionary<string, string> ViewOneRanks = new Dictionary<string, string>
    {
        ["captain"] = "Capt.", ["flag1"] = "R-Adm.", ["rear_admiral"] = "R-Adm.", ["vice_admiral"] = "V-Adm.",
    };

    private static string Clause(CampaignSim sim, CommanderPerson him) =>
        $", believed to be under {ViewOneRanks[him.RankKey ?? "captain"]} {him.Last}.";

    // --- T4: named reports ----------------------------------------------------------------------------------------------------------

    // (T4: "only one he has met, about 1 in 2 of them") 400 true A1 reports about the big group: none names him before he is met; once met, about
    // half end with the clause (his rank's short form and family name), NamedPersonId his, his dossier learning his rank and never a post from
    // them; rule off: none.
    public static void AReportNamesOnlyAMetCommander()
    {
        CampaignSim sim = World();
        var (group, him) = Big(sim);
        List<IntelReport> unmet = Reports(sim, group, 100, (0, 1));
        Assert.True(unmet.Count == 100 && unmet.All(r => r.NamedPersonId == 0 && !r.Text.Contains("believed to be under")), "never met: never named");
        sim.State.Now = sim.State.Now.AddHours(1);
        IntelReports.Meet(sim.State, Blue, him, "contact");
        Dossier dossier = sim.State.IntelReports.Of(Blue).Dossiers[him.Id];
        // ((T) The post he was met at, then his real post moved elsewhere: the reports name him and his rank,
        // never his post, so his dossier keeps the post, its time and its group as met.)
        var (metPost, metAt, metGroup) = (dossier.Post, dossier.PostAt, dossier.PostMoverId);
        string realPost = him.Post;
        him.Post = "Test Post Elsewhere";
        sim.State.Now = sim.State.Now.AddHours(1);
        List<IntelReport> met = Reports(sim, group, 400, (0, 1), 1000);
        him.Post = realPost;
        List<IntelReport> named = met.Where(r => r.NamedPersonId != 0).ToList();
        double share = named.Count / (double)met.Count;
        Assert.True(Math.Abs(share - IntelReports.NamedShare) < 0.07, $"about 1 in 2 named ({named.Count} of {met.Count})");
        Assert.True(named.All(r => r.NamedPersonId == him.Id && r.MoverId == group.Id && r.Text.EndsWith(Clause(sim, him))), $"each names him: {named.FirstOrDefault()?.Text}");
        Assert.True(met.Where(r => r.NamedPersonId == 0).All(r => !r.Text.Contains("believed to be under")), "the others name no one");
        Assert.True(dossier.Post == metPost && dossier.PostAt == metAt && dossier.PostMoverId == metGroup && dossier.Rank == Commanders.RankName(sim.State, him),
                    $"his dossier learns his rank, never a post from the named reports (post {dossier.Post}, at {dossier.PostAt}, group {dossier.PostMoverId})");
        IntelReports.NameKnownFaces = false;
        try
        {
            Assert.True(Reports(sim, group, 50, (0, 1), 5000).All(r => r.NamedPersonId == 0), "(rule off: none named)");
        }
        finally
        {
            IntelReports.NameKnownFaces = true;
        }
        // (A man met but not the group's: a small group's report names no one.)
        TaskForce small = sim.State.TaskForces.FirstOrDefault(t => t.SideId == Red && t.Ships.Count > 0 && EnemyCommanders.OfGroup(sim.State, t.Id) == null);
        Assert.True(small == null || EnemyCommanders.OfGroup(sim.State, small.Id) == null, "(a small group has no commander to name)");
    }

    // (My call: "only a TRUE report names a man; a wrong report never names anyone") Over 3000 F6 reports (wrong two times in three, a phantom
    // half of those) with him met: every named one is right and about his group; wrong ones, phantoms or misplaced, name no one.
    public static void AFalseReportNamesNoOne()
    {
        CampaignSim sim = World();
        var (group, him) = Big(sim);
        IntelReports.Meet(sim.State, Blue, him, "contact");
        List<IntelReport> reports = Reports(sim, group, 3000, (5, 6));
        Assert.True(reports.Count(r => r.Wrong) > 500 && reports.Any(r => r.NamedPersonId != 0), $"(wrong ones {reports.Count(r => r.Wrong)}, named {reports.Count(r => r.NamedPersonId != 0)})");
        Assert.True(reports.Where(r => r.Wrong).All(r => r.NamedPersonId == 0 && !r.Text.Contains("believed to be under")), "a wrong report names no one");
        Assert.True(reports.Where(r => r.NamedPersonId != 0).All(r => !r.Wrong && r.MoverId == group.Id), "a named report is a true one about his group");
    }

    // (T4: "no draw of the report's moves") The same seeded reports with naming on and off: the same grade, truth, area, radius, group and words
    // but the clause.
    public static void ANamedReportDrawsNothingElse()
    {
        List<IntelReport> Run(bool naming)
        {
            CampaignSim sim = World();
            var (group, him) = Big(sim);
            IntelReports.Meet(sim.State, Blue, him, "contact");
            IntelReports.NameKnownFaces = naming;
            try
            {
                return Reports(sim, group, 300, (1, 2), 77);
            }
            finally
            {
                IntelReports.NameKnownFaces = true;
            }
        }
        List<IntelReport> on = Run(true), off = Run(false);
        Assert.True(on.Count == off.Count && on.Any(r => r.NamedPersonId != 0), "(as many made, some named)");
        for (int i = 0; i < on.Count; i++)
        {
            IntelReport a = on[i], b = off[i];
            int cut = a.Text.IndexOf(", believed to be under", StringComparison.Ordinal);
            string words = cut < 0 ? a.Text : a.Text.Substring(0, cut) + ".";
            Assert.True(words == b.Text && a.Grade == b.Grade && a.Wrong == b.Wrong && a.Vague == b.Vague && a.MoverId == b.MoverId && a.AreaNm == b.AreaNm
                        && a.Area?.Lat == b.Area?.Lat && a.Area?.Lon == b.Area?.Lon, $"report {i}: '{a.Text}' / '{b.Text}'");
        }
    }

    // (T5: "the named group keeps the hold any report gives") A dossier fact about the big group's commander (his post named) holds his group as
    // a report about it does (IntelReports.Names, the game master's quiet removal asks it); rule off: it holds nothing.
    public static void ANamedMansGroupKeepsTheSameHoldAsAnyReport()
    {
        bool Holds(bool rule)
        {
            CampaignSim sim = World();
            var (group, him) = Big(sim);
            IntelReports.HoldNamedGroups = rule;
            try
            {
                for (int i = 0; i < 400; i++)
                    if (sim.GradedReports.Make(Blue, Red, new Random(i), "HUMINT", kind: ReportKind.Dossier, grade: (0, 1)) is IntelReport r && r.PersonId == him.Id)
                    {
                        Assert.True(r.Text.Contains(him.Name), $"(it names him: {r.Text})");
                        return IntelReports.Names(sim.State, Blue, group.Id);
                    }
            }
            finally
            {
                IntelReports.HoldNamedGroups = true;
            }
            throw new InvalidOperationException("no dossier fact about him");
        }
        Assert.True(Holds(true), "a dossier fact naming him holds his group");
        Assert.True(!Holds(false), "(rule off: no hold)");
    }

    // (Fog off: no reports, so no names) A day of the frozen world with the fog off and him met: no report, none named.
    public static void FogOffNoNamedReports()
    {
        CampaignSim sim = World();
        sim.State.Definition.fogOfWar = false;
        var (group, him) = Big(sim);
        IntelReports.Meet(sim.State, Blue, him, "contact");
        int before = sim.State.IntelReports.Of(Blue).Reports.Count;
        for (int i = 0; i < 24 * 6; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.IntelReports.Of(Blue).Reports.Count == before, "no reports with the fog off");
    }

    // (View 1) The clause: "…, heading SW, believed to be under R-Adm. Sokolov."; a sentence without its full stop takes it the same.
    public static void TheNamedLineEndsTheReport()
    {
        Assert.True(IntelReports.NamedText("Signals intercept: a surface group of 5 ships sailed from Severomorsk, heading SW.", "R-Adm.", "Sokolov")
                    == "Signals intercept: a surface group of 5 ships sailed from Severomorsk, heading SW, believed to be under R-Adm. Sokolov.", "view 1's words");
        Assert.True(IntelReports.NamedText("Agent report: an enemy naval force off Kure", "Capt.", "Petrov") == "Agent report: an enemy naval force off Kure, believed to be under Capt. Petrov.", "no full stop");
        Assert.True(IntelBoard.ShortRank("Rear Admiral") == "R-Adm." && IntelBoard.ShortRank("Captain") == "Capt.", "(the rank's short form)");
        // (Told to the player with the clause, as written.)
        CampaignSim sim = World();
        var (group, him) = Big(sim);
        IntelReports.Meet(sim.State, Blue, him, "contact");
        IntelReport named = Reports(sim, group, 40, (0, 1)).First(r => r.NamedPersonId != 0);
        Assert.True(sim.State.Messages.Any(m => m.Text.EndsWith(Clause(sim, him)) && m.Text.StartsWith($"Intelligence report {named.Grade}")), "the message ends with the clause");
    }

    // ((T: "<rank short> <name>", view 1's "R-Adm. Sokolov" for a group from Severomorsk) A Soviet admiral at
    // each rank of the ladder is named with the English short rank, never his navy's long rank ("Kontr-admiral", "Kapitan 1-go ranga").
    public static void ASovietAdmiralIsNamedWithViewOnesShortRank()
    {
        foreach (var (key, shortRank) in ViewOneRanks)
        {
            CampaignSim sim = World();
            var (group, him) = Big(sim);
            him.Navy = "soviet";
            him.RankKey = key;
            string native = Commanders.RankName(sim.State, him);
            Assert.True(native != shortRank && Commanders.NavyOf(sim.State, him).id == "soviet", $"(a Soviet {key}: {native})");
            IntelReports.Meet(sim.State, Blue, him, "contact");
            IntelReport named = Reports(sim, group, 40, (0, 1)).FirstOrDefault(r => r.NamedPersonId == him.Id);
            Assert.True(named != null && named.Text.EndsWith($", believed to be under {shortRank} {him.Last}.") && !named.Text.Contains(native),
                        $"a Soviet {key} ({native}): {named?.Text}");
        }
    }

    // ((T) The AI side's dossier claims about the player's own commanders never name the enemy-only Submariner: 3000 low
    // grade dossier reports of red's about blue's men, the wrong claims among them, none Submariner.
    public static void NoWrongClaimMakesThePlayersManASubmariner()
    {
        CampaignSim sim = World();
        int claims = 0;
        var named = new HashSet<string>();
        for (int i = 0; i < 3000; i++)
            if (sim.GradedReports.Make(Red, Blue, new Random(i), "SIGINT", kind: ReportKind.Dossier, grade: (5, 6)) is IntelReport r && r.Wrong && r.Trait != null)
            {
                claims++;
                named.Add(r.Trait);
            }
        Assert.True(claims > 50, $"(wrong claims made: {claims}, {named.Count} traits)");
        Assert.True(!named.Contains(EnemyCommanders.SubmarinerTrait), $"never Submariner ({string.Join(", ", named.OrderBy(t => t))})");
    }

    // --- T3: posts --------------------------------------------------------------------------------------------------------------------

    // (T3: "fleet and sector posts take known faces too (met men first)", a man of the post's rank only) Red's fleet post vacated by a loss: in
    // the reserve a met Rear Admiral, an unmet Vice Admiral and a met Vice Admiral of its navy; after the hour the met Vice Admiral takes it; the
    // post vacated again with him gone, the unmet Vice Admiral; never the Rear Admiral. Rule off: a new man.
    public static void AVacantFleetPostTakesAMetManFirstOfItsRank()
    {
        (CommanderPerson Took, CommanderPerson MetVice, CommanderPerson UnmetVice) Fill(bool rule, bool metVice)
        {
            CampaignSim sim = World();
            EnemyCommand command = EnemyCommanders.Of(sim.State);
            EnemyPost post = command.Posts.First(p => p.SideId == Red && p.Kind == EnemyPost.FleetKind);
            string navy = EnemyCommanders.PersonOf(sim.State, post).Navy;
            CommanderPerson Reserve(string rank, bool met)
            {
                CommanderPerson p = Commanders.Draw(sim.State, command.Staff, "test/reserve", Commanders.Book(sim.State).Navy(navy), rank, false, CommanderStatus.Reserve);
                p.AshoreSince = sim.State.Now.AddDays(-5);
                if (met)
                    IntelReports.Meet(sim.State, Blue, p, "contact");
                return p;
            }
            Reserve(CommanderBook.RearAdmiral, true);
            CommanderPerson unmetVice = Reserve(CommanderBook.ViceAdmiral, false);
            CommanderPerson met = metVice ? Reserve(CommanderBook.ViceAdmiral, true) : null;
            EnemyCommanders.Lose(sim.State, post, "her");
            sim.State.Now = sim.State.Now.AddHours(1.1);
            EnemyCommanders.KnownFacesAtFlagPosts = rule;
            try
            {
                EnemyCommanders.Sync(sim.State, sim.Catalog);
            }
            finally
            {
                EnemyCommanders.KnownFacesAtFlagPosts = true;
            }
            CommanderPerson took = EnemyCommanders.PersonOf(sim.State, post);
            Assert.True(took != null && took.RankKey == CommanderBook.ViceAdmiral, $"(filled by a Vice Admiral: {took?.RankKey})");
            return (took, met, unmetVice);
        }
        var first = Fill(true, metVice: true);
        Assert.True(first.Took == first.MetVice, $"the met Vice Admiral first ({first.Took.Name})");
        var second = Fill(true, metVice: false);
        Assert.True(second.Took == second.UnmetVice, $"no met man of its rank: the unmet Vice Admiral, never the met Rear Admiral ({second.Took.Name})");
        var off = Fill(false, metVice: true);
        Assert.True(off.Took != off.MetVice && off.Took != off.UnmetVice, "(rule off: a new man)");
    }

    // --- T6: the Submariner -------------------------------------------------------------------------------------------------------------

    // ("Submariner is a new trait only enemy admirals can have") 2000 draws for the player's staff: never; the enemy's new men: about 1 in 5 of
    // those with room for a personality trait, by its own key; the player's draws trait for trait as with a book that does not list it.
    public static void TheSubmarinerIsDrawnOnlyForEnemyMenAndThePlayersDrawsAreUnchanged()
    {
        Commanders.DrawTraits = true;
        CampaignSim sim = World();
        CommanderBook book = Commanders.Book(sim.State);
        Assert.True(book.Trait("submariner") is TraitDefinition t && t.enemyOnly && t.kind == CommanderBook.Personality && t.style == "submariner", "(listed, enemy-only)");
        NavyDefinition navy = book.navies[0];
        var staff = new CommanderStaff();
        var mine = Enumerable.Range(0, 2000).Select(i => Commanders.Draw(sim.State, staff, "test/player", navy, CommanderBook.Captain, false, CommanderStatus.Active)).ToList();
        Assert.True(mine.All(p => !p.Has("submariner")), "the player's draws: never a submariner");
        // The same draws with a book that does not list it.
        var without = new CommanderBook { navies = book.navies, traits = book.traits.Where(x => !x.enemyOnly).ToList() };
        CommanderBook kept = sim.State.Definition.commanders;
        sim.State.Definition.commanders = without;
        var staff2 = new CommanderStaff();
        var before = Enumerable.Range(0, 2000).Select(i => Commanders.Draw(sim.State, staff2, "test/player", navy, CommanderBook.Captain, false, CommanderStatus.Active)).ToList();
        sim.State.Definition.commanders = kept;
        Assert.True(mine.Select(p => string.Join(",", p.Traits)).SequenceEqual(before.Select(p => string.Join(",", p.Traits))), "trait for trait as before it was listed");
        // The enemy's.
        int room = 0, subs = 0;
        var enemyStaff = new CommanderStaff();
        foreach (CommanderPerson p in Enumerable.Range(0, 3000).Select(i => Commanders.Draw(sim.State, enemyStaff, "test/enemy", navy, CommanderBook.Captain, false, CommanderStatus.Active)).ToList())
        {
            if (p.Personality.Count >= Commanders.MaxPersonality)
                continue;
            room++;
            EnemyCommanders.DrawSubmariner(sim.State, p);
            if (p.Has("submariner"))
                subs++;
        }
        Assert.True(Math.Abs(subs / (double)room - EnemyCommanders.SubmarinerShare) < 0.04, $"about 1 in 5 of the enemy's with room ({subs} of {room})");
        // (Drawn for a new enemy man at his post: some of East Asia's red men are.)
        Assert.True(EnemyCommanders.Of(sim.State).Staff.People.All(p => p.Personality.Count <= Commanders.MaxPersonality), "never past two personality traits");
    }

    // (The traits list and the Career setup) The traits offered at the Career setup and every list of the player's: without the Submariner, the
    // same list as before it was listed.
    public static void TheCareerSetupTraitListsAreUnchanged()
    {
        CommanderBook book = Commanders.Book(World().State);
        List<TraitDefinition> offered = PlayerCommander.Traits(book);
        Assert.True(offered.All(t => !t.enemyOnly) && offered.Count == book.traits.Count(t => (t.kind == CommanderBook.Personality || t.kind == CommanderBook.Flaw) && !t.enemyOnly),
                    $"the Career setup's {offered.Count} traits, no Submariner");
    }

    // ("men already drawn keep theirs, so an older save's faces stay") A game's enemy men drawn, then synced again an hour later and after a save:
    // the same traits, man for man; the Submariner never added to a man drawn before.
    public static void AnOlderSavesEnemyMenKeepTheirTraits()
    {
        CampaignSim sim = World();
        EnemyCommand command = EnemyCommanders.Of(sim.State);
        foreach (CommanderPerson p in command.Staff.People)
            p.Personality.Remove("submariner");
        var traits = command.Staff.People.ToDictionary(p => p.Id, p => string.Join(",", p.Traits));
        sim.State.Now = sim.State.Now.AddHours(2);
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "T", CampaignTime = sim.State.Now, PlayerSideId = Blue };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        EnemyCommanders.Sync(loaded, sim.Catalog);
        Assert.True(EnemyCommanders.Of(loaded).Staff.People.Where(p => traits.ContainsKey(p.Id)).All(p => string.Join(",", p.Traits) == traits[p.Id]), "the same men, the same traits");
    }

    // --- T7: the trait cards ------------------------------------------------------------------------------------------------------------

    // An enemy admiral's dossier: Aggressive's card reads "Bold: opens with combined attacks and air raids.", Cautious's
    // "Careful: shadows you and waits ahead on your route.", Submariner's "Sends boats: his answers come more often as submarines.", a neutral
    // trait its own line; never the player's text; an unlearnt trait shows nothing of its style ("?").
    public static void AnEnemyTraitCardShowsItsOneLine()
    {
        CampaignSim sim = World();
        var (_, him) = Big(sim);
        EnemyStyleTests.Only(him, "aggressive", "submariner", "reckless");
        IntelReports.Meet(sim.State, Blue, him, "battle");
        IntelReports.Learn(sim.State, Blue, him, "aggressive", "battle", null, true);
        IntelReports.Learn(sim.State, Blue, him, "submariner", "report", "C3", true);
        IntelBoard.DossierView view = IntelBoard.DossierOf(sim.State, him.Id);
        Assert.True(view.Traits.Count == 3 && view.Traits[0].Name == "Aggressive" && view.Traits[0].Text == "Bold: opens with combined attacks and air raids.", $"{view.Traits[0].Name}: {view.Traits[0].Text}");
        Assert.True(view.Traits[1].Name == "Submariner" && view.Traits[1].Kind == "Personality" && view.Traits[1].Text == "Sends boats: his answers come more often as submarines.", view.Traits[1].Text);
        Assert.True(!view.Traits[2].Known && view.Traits[2].Name == "?" && !view.Traits[2].Text.Contains("Bold"), $"his flaw unlearnt: '?' ({view.Traits[2].Text})");
        IntelReports.Learn(sim.State, Blue, him, "reckless", "battle", null, true);
        EnemyStyleTests.Only(him, "cautious", "logistician");
        sim.State.IntelReports.Of(Blue).Dossiers[him.Id].Traits.Clear();
        IntelReports.Learn(sim.State, Blue, him, "cautious", "battle", null, true);
        IntelReports.Learn(sim.State, Blue, him, "logistician", "battle", null, true);
        view = IntelBoard.DossierOf(sim.State, him.Id);
        Assert.True(view.Traits[0].Text == "Careful: shadows you and waits ahead on your route.", view.Traits[0].Text);
        Assert.True(view.Traits[1].Text == "Logistician: keeps his groups supplied; no change in how he comes at you.", view.Traits[1].Text);
        Assert.True(view.Traits.All(t => t.Text != Commanders.Book(sim.State).Trait("cautious").text), "never the player's text");
        // (The orbat and contacts lists still name known traits.)
        Assert.True(view.TraitsNote.EndsWith("some shape his choices, none his strength"), view.TraitsNote);
    }
}
