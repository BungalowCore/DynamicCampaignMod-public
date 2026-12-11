using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package T: the style shapes the moves; the group's commander's style, else the area's admiral's)
// The game master's style from its admirals' traits on East Asia 1985 as the mod ships it (AI/EnemyStyle): whose style counts (a big group's own
// commander, else the sector's Rear Admiral, else the fleet's Vice Admiral, else today's choice; a flaw only without a personality style), and
// each choice point it turns, only after a roll fired as today: a careful man's attack roll waits ahead (Commander.SendToShare, Rhythm.Draw), a
// bold man's ambush roll forms the timed attack, the raid-or-boat coin, a submariner's counter, a bold known group skipping its shadow, the kind
// of P6's distraction. Every rule shown failing with its switch off (EnemyStyle.Enabled), then restored; the count of moves never changes.
internal static class EnemyStyleTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    internal static string TraitOf(EnemyStyle.Kind style) => style switch
    {
        EnemyStyle.Kind.Bold => "aggressive",
        EnemyStyle.Kind.Careful => "cautious",
        EnemyStyle.Kind.Submariner => "submariner",
        _ => "logistician",
    };

    // Red's commanders drawn (EnemyCommanders.Sync), every man's traits cleared, then `style`'s trait given to every red man at a post (the
    // sectors', fleets' and big groups'): whatever area or group acts, that style.
    internal static void StyleAll(CampaignSim sim, EnemyStyle.Kind style)
    {
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        foreach (EnemyPost post in EnemyCommanders.Of(sim.State).Posts.Where(p => p.SideId == Red))
            if (EnemyCommanders.PersonOf(sim.State, post) is CommanderPerson man)
            {
                man.Personality.Clear();
                man.Flaws.Clear();
                man.Personality.Add(TraitOf(style));
            }
    }

    // The special moves made: timed attacks formed and plain ambushes set (an attack's submarine arm waits on his slot as an Ambush record too:
    // RhythmState.Ambushes; that one is the attack's, not a move of its own).
    internal static int Moves(SideAiState ai) =>
        ai.Rhythm.AttacksMade + ai.Rhythm.Ambushes.Count(x => !ai.Rhythm.Attacks.Any(a => x.GroupId != 0 && a.SubArm == x.GroupId || x.ArrivalId != 0 && a.SubArrivalId == x.ArrivalId));

    private static CommanderPerson Man(CampaignSim sim, string key) => EnemyCommanders.PersonOf(sim.State, EnemyCommanders.Of(sim.State).Post(key));

    private static readonly HashSet<string> FlawIds = new HashSet<string> { "reckless", "hesitant", "glory_seeker", "poor_planner", "political", "rigid", "old_guard", "craven", "caustic" };

    // His traits set to `traits` (a flaw to his flaws, in order).
    internal static void Only(CommanderPerson man, params string[] traits)
    {
        man.Personality.Clear();
        man.Flaws.Clear();
        foreach (string t in traits)
            (FlawIds.Contains(t) ? man.Flaws : man.Personality).Add(t);
    }

    // The test with the rules switched off, then back on (EnemyStyle.Enabled).
    private static T Off<T>(Func<T> run)
    {
        EnemyStyle.Enabled = false;
        try
        {
            return run();
        }
        finally
        {
            EnemyStyle.Enabled = true;
        }
    }

    // --- Whose style --------------------------------------------------------------------------------------------------------------------

    // A red sector of East Asia whose sector post and fleet post are both held; a big red group and a small one.
    private static (CampaignSim Sim, string Region, string SectorKey, string FleetKey) Area()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        foreach (EnemyPost post in EnemyCommanders.Of(sim.State).Posts.Where(p => p.SideId == Red))
            if (EnemyCommanders.PersonOf(sim.State, post) is CommanderPerson man)
                Only(man);
        foreach (SectorDefinition s in sim.State.Definition.sectors.OrderBy(s => s.id, StringComparer.Ordinal))
            if (s.FleetOf(Red) is string fleet && Man(sim, $"sector:{Red}:{s.id}") != null && Man(sim, $"fleet:{fleet}") != null)
                return (sim, s.id, $"sector:{Red}:{s.id}", $"fleet:{fleet}");
        throw new InvalidOperationException("no red sector with both posts held");
    }

    // (T2 of the rules: "a big group acts in its own commander's style") A big red group (a post of its own) with an aggressive commander acts
    // bold in a sector whose admiral is cautious; the same group's commander with no style: None (his, not the area's).
    public static void ABigGroupFollowsItsOwnCommander()
    {
        var (sim, region, sectorKey, _) = Area();
        Only(Man(sim, sectorKey), "cautious");
        EnemyPost post = EnemyCommanders.Of(sim.State).Posts.First(p => p.SideId == Red && p.Kind == EnemyPost.TaskForceKind && EnemyCommanders.PersonOf(sim.State, p) != null);
        TaskForce big = sim.State.TaskForces.First(t => t.Id == post.MoverId);
        Assert.True(EnemyCommanders.Big(sim.State, sim.Catalog, big), "(a big group)");
        Only(EnemyCommanders.PersonOf(sim.State, post), "aggressive");
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region, big) == EnemyStyle.Kind.Bold, "its own commander's: bold");
        Only(EnemyCommanders.PersonOf(sim.State, post), "logistician");
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region, big) == EnemyStyle.Kind.None, "his traits give none: none (not the area's)");
        Only(EnemyCommanders.PersonOf(sim.State, post), "aggressive");
        Assert.True(Off(() => EnemyStyle.Of(sim.State, sim.Catalog, Red, region, big)) == EnemyStyle.Kind.None, "(rule off: none)");
    }

    // (T2: "submarines and small groups follow the admiral of the sea area") A small red group (no post of its own) and no group at all: the
    // sector admiral's style.
    public static void ASmallGroupFollowsTheAreasAdmiral()
    {
        var (sim, region, sectorKey, _) = Area();
        Only(Man(sim, sectorKey), "cautious");
        TaskForce small = sim.State.TaskForces.First(t => t.SideId == Red && t.Ships.Count > 0 && t.Convoy == null && !EnemyCommanders.Big(sim.State, sim.Catalog, t));
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region, small) == EnemyStyle.Kind.Careful, "a small group: the sector's admiral, careful");
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region) == EnemyStyle.Kind.Careful, "no group yet: the same");
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Blue, region) == EnemyStyle.Kind.None, "the player's side: none");
    }

    // (My call: "with no sector admiral the fleet's Vice Admiral decides") The sector's man with no style, then his post vacant: the fleet's
    // man's style.
    public static void NoSectorAdmiralTheFleetsDecides()
    {
        var (sim, region, sectorKey, fleetKey) = Area();
        Only(Man(sim, fleetKey), "submariner");
        Only(Man(sim, sectorKey), "night_fighter");
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region) == EnemyStyle.Kind.Submariner, "the sector's man gives none: the fleet's, a submariner");
        EnemyCommanders.Of(sim.State).Post(sectorKey).PersonId = 0;
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region) == EnemyStyle.Kind.Submariner, "the sector's post vacant: the fleet's");
    }

    // ("with neither today's seeded choice") Neither post with a style, both vacant, no region: None.
    public static void NoAdmiralAtAllIsTodaysChoice()
    {
        var (sim, region, sectorKey, fleetKey) = Area();
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region) == EnemyStyle.Kind.None, "no style in either: none");
        EnemyCommanders.Of(sim.State).Post(sectorKey).PersonId = 0;
        EnemyCommanders.Of(sim.State).Post(fleetKey).PersonId = 0;
        Only(EnemyCommanders.Of(sim.State).Staff.People.First(), "aggressive");
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, region) == EnemyStyle.Kind.None, "both vacant: none");
        Assert.True(EnemyStyle.Of(sim.State, sim.Catalog, Red, "") == EnemyStyle.Kind.None, "no region: none");
    }

    // ("a flaw counts only when his personality traits give no style") Cautious with the flaw Reckless: careful; a style-less personality with
    // Reckless: bold; the first personality that gives a style decides (Logistician, then Aggressive: bold).
    public static void AFlawDecidesOnlyWithoutAPersonality()
    {
        var (sim, region, sectorKey, _) = Area();
        CommanderPerson man = Man(sim, sectorKey);
        Only(man, "cautious", "reckless");
        Assert.True(EnemyStyle.OfPerson(sim.State, man) == EnemyStyle.Kind.Careful, "a personality style beats the flaw's");
        Only(man, "logistician", "reckless");
        Assert.True(EnemyStyle.OfPerson(sim.State, man) == EnemyStyle.Kind.Bold, "no personality style: the flaw's");
        Only(man, "logistician", "aggressive", "hesitant");
        Assert.True(EnemyStyle.OfPerson(sim.State, man) == EnemyStyle.Kind.Bold, "the first personality trait with a style decides");
        // (The map is the data's: every personality and flaw trait either steers or has its own neutral line.)
        foreach (TraitDefinition t in Commanders.Book(sim.State).traits.Where(t => t.kind == CommanderBook.Personality || t.kind == CommanderBook.Flaw))
            Assert.True(!string.IsNullOrEmpty(t.enemyText), $"{t.id}: an enemy line");
    }

    // (A known submariner never sent boats) Submariner is drawn last (EnemyCommanders.DrawSubmariner appends it), yet it
    // decides first: Aggressive then Submariner is a submariner, as the view 7 admiral; a flaw before it changes nothing either.
    public static void TheSubmarinerDecidesFirst()
    {
        var (sim, _, sectorKey, _) = Area();
        CommanderPerson man = Man(sim, sectorKey);
        Only(man, "aggressive", "submariner");
        Assert.True(EnemyStyle.OfPerson(sim.State, man) == EnemyStyle.Kind.Submariner, "Aggressive, then Submariner: a submariner");
        Only(man, "cautious", "reckless", "submariner");
        Assert.True(EnemyStyle.OfPerson(sim.State, man) == EnemyStyle.Kind.Submariner, "Cautious and Reckless, then Submariner: a submariner");
        Only(man, "aggressive");
        Assert.True(EnemyStyle.OfPerson(sim.State, man) == EnemyStyle.Kind.Bold, "(without it: bold)");
    }

    // (Rolls seeded, decided once, saved: a reload replays the same game) The style read from a loaded save is the same: it is the men's saved
    // traits and posts, nothing cached.
    public static void TheStyleReplaysAcrossASave()
    {
        var (sim, region, sectorKey, fleetKey) = Area();
        Only(Man(sim, sectorKey), "methodical");
        Only(Man(sim, fleetKey), "aggressive");
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        Assert.True(EnemyStyle.Of(loaded, sim.Catalog, Red, region) == EnemyStyle.Kind.Careful, "the same style after the load");
        EnemyCommanders.Of(loaded).Post(sectorKey).PersonId = 0;
        Assert.True(EnemyStyle.Of(loaded, sim.Catalog, Red, region) == EnemyStyle.Kind.Bold, "and its fleet's man as saved");
    }

    // --- (a) and (b): the share's timed attack and ambush (Commander.SendToShare) ----------------------------------------------------------

    private static void RollAttack(CampaignSim sim, TaskForce his, bool want)
    {
        DateTime start = sim.State.Now;
        int minute = 0;
        while (Rhythm.AttackRoll(sim.State, Red, his.Id, Rhythm.Of(sim.State).Counter) != want)
            sim.State.Now = start.AddMinutes(++minute);
    }

    // The share's scene (TimedAttackTests: Midway in open ocean, a free red surface group and a free boat in reach), its plan at the minute when
    // the attack roll is `attack` and (with `ambush`) every free group's ambush roll fired.
    private static TimedAttackTests.Scene Share(EnemyStyle.Kind style, bool attack, bool ambush, bool boat = true, Action<TimedAttackTests.Scene> setUp = null)
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: boat);
        StyleAll(s.Sim, style);
        setUp?.Invoke(s);
        var groups = s.Surface.Concat(new[] { s.Boat }.Where(g => g != null)).ToList();
        DateTime start = s.Sim.State.Now;
        for (int m = 0; m < 5000; m++)
        {
            s.Sim.State.Now = start.AddMinutes(m);
            if (Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Rhythm.Of(s.Sim.State).Counter) == attack
                && (!ambush || groups.All(g => Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"g{g.Id}", Rhythm.Of(s.Sim.State).Counter))))
            {
                TimedAttackTests.PlanAt(s.Sim, s.Sim.State.Now);
                return s;
            }
        }
        throw new InvalidOperationException("no such minute");
    }

    private static string Show(TimedAttackTests.Scene s) =>
        $"attacks {Ai(s.Sim).Rhythm.Attacks.Count}, ambushes {Ai(s.Sim).Rhythm.Ambushes.Count}; "
        + string.Join("; ", Ai(s.Sim).Tasks.Where(t => s.Surface.Any(g => g.Id == t.MoverId) || t.MoverId == s.Boat?.Id).Select(t => t.Describe(s.Sim.State)));

    // (T2 (a): "a Careful man turns a timed attack into waiting ahead where an ambush can be set") On the attack roll at Midway, the area's
    // admiral careful: no timed attack, one of the groups waits ahead on her route (her slot used), the other chases. Rule off: the attack.
    public static void ACarefulAdmiralTurnsAnAttackRollIntoAWait()
    {
        TimedAttackTests.Scene s = Share(EnemyStyle.Kind.Careful, attack: true, ambush: false);
        SideAiState ai = Ai(s.Sim);
        Assert.True(Rhythm.AttackOn(ai, s.His) == null && ai.Rhythm.Ambushes.Count(a => a.TaskForceId == s.His.Id) == 1
                    && ai.Tasks.OfType<InterceptTask>().Count(t => t.TargetId == s.His.Id && t.WaitAt != null) == 1,
                    $"careful: no attack, one waits ahead of her ({Show(s)})");
        TimedAttackTests.Scene off = Off(() => Share(EnemyStyle.Kind.Careful, attack: true, ambush: false));
        Assert.True(Rhythm.AttackOn(Ai(off.Sim), off.His) != null, $"(rule off: the attack forms: {Show(off)})");
        // (The same moves made: one special move at her either way.)
        Assert.True(Moves(ai) == 1 && Moves(Ai(off.Sim)) == 1, $"one special move either way ({Moves(ai)} against {Moves(Ai(off.Sim))})");
    }

    // (A big group acts in its own commander's style) The attack roll at Midway in a careful admiral's area, the group that
    // would wait (the nearer surface group) made a big one with a bold commander of its own: it acts in his style, the attack forms; with its
    // commander careful in a bold area, it waits ahead. One special move every time.
    public static void TheCarefulTurnFollowsTheGroupThatWouldWait()
    {
        void Big(TimedAttackTests.Scene s, string trait)
        {
            TaskForce surface = s.Surface[0];
            surface.Ships[0].Wing = new CarrierWing();
            EnemyCommanders.Aboard(s.Sim.State, s.Sim.Catalog, surface);
            Assert.True(EnemyCommanders.Big(s.Sim.State, s.Sim.Catalog, surface) && EnemyCommanders.OfGroup(s.Sim.State, surface.Id) is CommanderPerson, "(a big group with its own commander)");
            Only(EnemyCommanders.OfGroup(s.Sim.State, surface.Id), trait);
        }
        TimedAttackTests.Scene bold = Share(EnemyStyle.Kind.Careful, attack: true, ambush: false, setUp: s => Big(s, "aggressive"));
        Assert.True(Rhythm.AttackOn(Ai(bold.Sim), bold.His) != null, $"its own commander bold in a careful area: the attack forms ({Show(bold)})");
        TimedAttackTests.Scene careful = Share(EnemyStyle.Kind.Bold, attack: true, ambush: false, setUp: s => Big(s, "cautious"));
        Assert.True(Rhythm.AttackOn(Ai(careful.Sim), careful.His) == null && Ai(careful.Sim).Tasks.OfType<InterceptTask>().Any(t => t.MoverId == careful.Surface[0].Id && t.WaitAt != null),
                    $"its own commander careful in a bold area: it waits ahead ({Show(careful)})");
        Assert.True(Moves(Ai(bold.Sim)) == 1 && Moves(Ai(careful.Sim)) == 1, $"one special move either way ({Moves(Ai(bold.Sim))}, {Moves(Ai(careful.Sim))})");
    }

    // (The count of moves never changes) The attack roll in a careful area where the only group that could wait is one the
    // send loop holds back (a typhoon on its way: Paced): nobody can wait, so the attack forms as today, never no move at all.
    public static void ACarefulTurnNobodyCanMakeKeepsTheAttack()
    {
        TimedAttackTests.Scene Held(EnemyStyle.Kind style) => Share(style, attack: true, ambush: false, boat: false, setUp: s =>
        {
            // (Halfway to her, clear of where the group is, so that it is held, not turned for home.)
            GeoPoint centre = GeoPoint.Offset(s.Surface[0].Position, GeoPoint.BearingDeg(s.Surface[0].Position, s.His.Position), GeoPoint.DistanceNm(s.Surface[0].Position, s.His.Position) / 2);
            s.Sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, centre) <= 40
                ? new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = "Typhoon Test", Rain = true, HeavyRain = true, CloudIndex = 7 }
                : new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
        });
        TimedAttackTests.Scene off = Off(() => Held(EnemyStyle.Kind.Careful));
        Assert.True(Rhythm.AttackOn(Ai(off.Sim), off.His) != null, $"(styles off: the attack forms: {Show(off)})");
        TimedAttackTests.Scene s = Held(EnemyStyle.Kind.Careful);
        Assert.True(Rhythm.AttackOn(Ai(s.Sim), s.His) != null, $"careful, nobody free to wait: the attack as today ({Show(s)})");
        Assert.True(Moves(Ai(s.Sim)) == 1 && Moves(Ai(off.Sim)) == 1, $"one special move either way ({Moves(Ai(s.Sim))} against {Moves(Ai(off.Sim))})");
    }

    // (T2 (b): "a Bold one turns an ambush into a timed attack where one can form") Off the attack roll, every group's ambush roll on: the bold
    // admiral forms a timed attack at Midway with them as its arms; rule off: an ambush, no attack.
    public static void ABoldAdmiralTurnsAnAmbushRollIntoAnAttack()
    {
        TimedAttackTests.Scene off = Off(() => Share(EnemyStyle.Kind.Bold, attack: false, ambush: true));
        Assert.True(Rhythm.AttackOn(Ai(off.Sim), off.His) == null && Ai(off.Sim).Rhythm.Ambushes.Count(a => a.TaskForceId == off.His.Id) == 1,
                    $"(rule off: an ambush at her, no attack: {Show(off)})");
        // ((The trade: Bold attacks instead of an ambush; an air raid more or fewer can come with it) The attack stands
        // in the game as the ambush's trade, its raid the one raid more the trade carries. (Rewritten: under the guard's old raid rule this
        // checked that the turn was refused here.))
        TimedAttackTests.Scene s = Share(EnemyStyle.Kind.Bold, attack: false, ambush: true);
        SideAiState ai = Ai(s.Sim);
        TimedAttack a = Rhythm.AttackOn(ai, s.His);
        Assert.True(a != null && !a.Peak && a.Raid && Rhythm.Arms(ai, a) >= 2, $"bold: a timed attack at her with its raid, two arms or more ({Show(s)})");
        Assert.True(Moves(ai) == 1 && Moves(Ai(off.Sim)) == 1, $"one special move either way ({Moves(ai)} against {Moves(Ai(off.Sim))})");
        // (Careful leaves an ambush roll as it is.)
        TimedAttackTests.Scene careful = Share(EnemyStyle.Kind.Careful, attack: false, ambush: true);
        Assert.True(Rhythm.AttackOn(Ai(careful.Sim), careful.His) == null && Ai(careful.Sim).Rhythm.Ambushes.Count == 1, $"careful: the ambush as today ({Show(careful)})");
    }

    // --- (c): the everyday arrival (Rhythm.Draw) ---------------------------------------------------------------------------------------

    // Midway in red's waters, a field of red's reaching her (TimedAttackTests.Find), red busy; an everyday arrival drawn at her at the first minute
    // whose attack roll is `attack` and whose ambush roll for the arrival is `ambush`.
    private static (TimedAttackTests.Scene Scene, Arrival Drawn) Everyday(EnemyStyle.Kind style, bool attack, bool ambush, Action<TimedAttackTests.Scene> setUp = null)
    {
        TimedAttackTests.Scene s = TimedAttackTests.Find("CVBG Midway");
        CampaignSim sim = s.Sim;
        RhythmTests.Busy(sim);
        StyleAll(sim, style);
        setUp?.Invoke(s);
        DateTime start = sim.State.Now;
        for (int m = 0; m < 5000; m++)
        {
            sim.State.Now = start.AddMinutes(m);
            if (Rhythm.AttackRoll(sim.State, Red, s.His.Id, Rhythm.Of(sim.State).Counter) == attack
                && Rhythm.AmbushRoll(sim.State, Red, s.His.Id, $"a{Ai(sim).ArrivalsMade + 1}", Rhythm.Of(sim.State).Counter) == ambush)
                break;
        }
        RhythmOf(sim).Measure(Red, Ai(sim));
        RegionPace pace = RhythmTests.Pace(sim, s.Region);
        Assert.True(RhythmOf(sim).RaidToBeHad(Red, Ai(sim), s.His), "(a field reaches her)");
        return (s, RhythmOf(sim).Draw(Red, Ai(sim), pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(s.His.Id), 0));
    }

    // (T2 (c)) The everyday arrival's two rolls: careful turns a fired attack roll into this arrival waiting ahead (no attack); bold turns a
    // fired ambush roll into the attack's arm with the raid. Each rule off: today's. One arrival every time.
    public static void TheEverydayArrivalsStyleTurnsItsRolls()
    {
        var (c, careful) = Everyday(EnemyStyle.Kind.Careful, attack: true, ambush: false);
        Assert.True(careful != null && careful.WaitAt != null && careful.AttackId == 0 && Rhythm.AttackOn(Ai(c.Sim), c.His) == null,
                    $"careful, the attack roll: it waits ahead ({careful?.TemplateId}, wait {careful?.WaitAt}, attack {careful?.AttackId})");
        var (co, carefulOff) = Off(() => Everyday(EnemyStyle.Kind.Careful, attack: true, ambush: false));
        Assert.True(carefulOff != null && carefulOff.AttackId != 0 && Rhythm.AttackOn(Ai(co.Sim), co.His) != null, "(rule off: the attack's arm)");

        // ((The trade) The bold turn stands in the game: the attack's arm with the raid, the one raid more the trade carries. (Rewritten: under
        // the guard's old raid rule this checked that the turn was refused and the arrival waited ahead.))
        var (b, bold) = Everyday(EnemyStyle.Kind.Bold, attack: false, ambush: true);
        TimedAttack a = Rhythm.AttackOn(Ai(b.Sim), b.His);
        Assert.True(bold != null && a != null && bold.AttackId == a.Id && a.Raid, $"bold, the ambush roll: the attack's arm with the raid ({bold?.TemplateId}, attack {bold?.AttackId})");
        var (bo, boldOff) = Off(() => Everyday(EnemyStyle.Kind.Bold, attack: false, ambush: true));
        Assert.True(boldOff != null && boldOff.WaitAt != null && Rhythm.AttackOn(Ai(bo.Sim), bo.His) == null, "(rule off: it waits ahead)");
        // (The same rolls fired, one arrival each time; the count of special moves the same.)
        Assert.True(Ai(c.Sim).ArrivalsMade == Ai(co.Sim).ArrivalsMade && Ai(b.Sim).ArrivalsMade == Ai(bo.Sim).ArrivalsMade, "one arrival either way");
        Assert.True(Moves(Ai(c.Sim)) == Moves(Ai(co.Sim)) && Moves(Ai(b.Sim)) == Moves(Ai(bo.Sim)),
                    $"one special move either way ({Moves(Ai(c.Sim))}/{Moves(Ai(co.Sim))}, {Moves(Ai(b.Sim))}/{Moves(Ai(bo.Sim))})");
    }

    // (The careful turn of the everyday arrival where its wait cannot be set: a typhoon over every
    // wait point ahead of Midway (WaitArrival's sea test refuses each; WaitPoints does not read the weather). The arrival comes as the attack's
    // arm, as with no style, never a plain chase. Fallback off (Rhythm.FallBackFromStyles): no attack at all.
    public static void ACarefulEverydayTurnThatCannotWaitKeepsTheArm()
    {
        (TimedAttackTests.Scene, Arrival) Stormy(EnemyStyle.Kind style) => Everyday(style, attack: true, ambush: false, setUp: s =>
        {
            RhythmOf(s.Sim).Measure(Red, Ai(s.Sim));
            List<GeoPoint> points = RhythmOf(s.Sim).WaitPoints(Red, Ai(s.Sim), s.His, null).Select(p => p.At).ToList();
            Assert.True(points.Count > 0, "(wait points ahead of her)");
            s.Sim.Weather.Sample = (p, utc) => points.Any(w => GeoPoint.DistanceNm(p, w) <= 25)
                ? new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = "Typhoon Test", Rain = true, HeavyRain = true, CloudIndex = 7 }
                : new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
        });
        var (o, today) = Off(() => Stormy(EnemyStyle.Kind.Careful));
        Assert.True(today != null && today.AttackId != 0 && Rhythm.AttackOn(Ai(o.Sim), o.His) != null, $"(styles off: the attack's arm: {today?.TemplateId}, attack {today?.AttackId})");
        var (c, careful) = Stormy(EnemyStyle.Kind.Careful);
        Assert.True(careful != null && careful.WaitAt == null && careful.AttackId != 0 && Rhythm.AttackOn(Ai(c.Sim), c.His) != null,
                    $"careful, no wait to be had: the attack's arm as today ({careful?.TemplateId}, wait {careful?.WaitAt}, attack {careful?.AttackId})");
        Assert.True(Moves(Ai(c.Sim)) == 1 && Moves(Ai(o.Sim)) == 1, $"one special move either way ({Moves(Ai(c.Sim))} against {Moves(Ai(o.Sim))})");
    }

    // (The second arrival at his carrier group comes on a counter draw that is no attack's arm;
    // a careful turn makes the arm a wait, which must not unlock it: Midway at sea in red's waters, a careful admiral, each minute whose lean
    // roll and attack roll both fire: where the arrival was turned into a wait, it is the only arrival at her (with no style it was the arm,
    // which takes no second). Rule off (the careful turn's guard removed in the code): two arrivals at her.
    // ((T) In open ocean: in red's own waters the carrier row's missile submarine is no arm at all (no attack forms on the roll), so the
    // careful wait there would be a move made out of nothing, which the guard now refuses (EnemyStyle.Stands); in open ocean the boat is the
    // attack's submarine arm, the wait one move for one, and the turn stands.)
    public static void ACarefulTurnBringsNoSecondArrival()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Find("CVBG Midway", openOcean: true);
        CampaignSim sim = s.Sim;
        RhythmTests.Busy(sim);
        StyleAll(sim, EnemyStyle.Kind.Careful);
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        string region = s.Region;
        TaskForce midway = s.His;
        double counter = Rhythm.Of(sim.State).Counter;
        DateTime start = sim.State.Now;
        int turned = 0;
        for (int minute = 0; minute < 20000 && turned < 3; minute++)
        {
            sim.State.Now = start.AddMinutes(minute);
            if (!Rhythm.LeanRoll(sim.State, Red, region, midway.Id, 0, counter) || !Rhythm.AttackRoll(sim.State, Red, midway.Id, counter))
                continue;
            ai.Arrivals.Clear();
            ai.Rhythm.Ambushes.Clear();
            ai.Rhythm.Attacks.Clear();
            rhythm.Measure(Red, ai);
            RegionPace pace = RhythmTests.Pace(sim, region);
            Arrival first = rhythm.Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(midway.Id), 0);
            if (first == null || first.WaitAt == null || first.AttackId != 0)
                continue;
            turned++;
            int atHer = ai.Arrivals.Count(a => a.TargetId == midway.Id && a.Decided == sim.State.Now);
            Assert.True(atHer == 1, $"minute {minute}: the careful turn's wait is the only arrival at her ({atHer}: {string.Join(", ", ai.Arrivals.Select(a => a.TemplateId))})");
        }
        Assert.True(turned > 0, $"(careful turns seen: {turned})");
    }

    // ((The bold turn's twin) Red's templates only submarines, Midway in red's own waters: the bold
    // turn's arrival is a submarine, which in own waters is no arm (no surface group, no submarine arm at sea). It waits ahead as the ambush the
    // roll gave, as with no style, never a plain chase.
    public static void ABoldEverydayTurnWithNoArmKeepsTheAmbush()
    {
        var struck = new List<(List<GroupTemplateDefinition> Templates, List<GroupTemplateDefinition> All)>();
        (TimedAttackTests.Scene, Arrival) Boats(EnemyStyle.Kind style) => Everyday(style, attack: false, ambush: true, setUp: s =>
        {
            List<GroupTemplateDefinition> templates = s.Sim.State.Definition.groupTemplates;
            struck.Add((templates, templates.ToList()));
            templates.RemoveAll(t => t.side == Red && t.kind != "submarine");
        });
        try
        {
            var (o, today) = Off(() => Boats(EnemyStyle.Kind.Bold));
            Assert.True(today != null && today.WaitAt != null && Rhythm.AttackOn(Ai(o.Sim), o.His) == null, $"(styles off: it waits ahead: {today?.TemplateId}, wait {today?.WaitAt})");
            var (b, bold) = Boats(EnemyStyle.Kind.Bold);
            Assert.True(bold != null && (bold.WaitAt != null || bold.AttackId != 0), $"bold, a boat in his own waters: still a move ({bold?.TemplateId}, wait {bold?.WaitAt}, attack {bold?.AttackId})");
            Assert.True(Moves(Ai(b.Sim)) == 1 && Moves(Ai(o.Sim)) == 1, $"one special move either way ({Moves(Ai(b.Sim))} against {Moves(Ai(o.Sim))})");
        }
        finally
        {
            // (The definition may be shared by the tests' worlds: put back, the first copy last.)
            for (int i = struck.Count - 1; i >= 0; i--)
            {
                struck[i].Templates.Clear();
                struck[i].Templates.AddRange(struck[i].All);
            }
        }
    }

    // (T2: "no new roll, no number moves, the order of rolls untouched") Over 24 seeded minutes of the share's scene, for each style against
    // none: a minute where a move was made (a timed attack or an ambush at Midway) is one for every style, with the same number of moves.
    // ((The trade) The groups sent at her about the same strength (within EnemyStyle.TradeTolerance; their number may differ), and at most
    // one air raid more or fewer. (Rewritten: it compared the number of groups sent and showed the raids only, under the old rule.))
    public static void TheStyleNeverChangesWhichRollsFire()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: true);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int moves = 0;
        for (int minute = 0; minute < 24; minute++)
        {
            var seen = new List<(EnemyStyle.Kind Style, int Moves, int Sent, double Strength, int Raids)>();
            foreach (EnemyStyle.Kind style in new[] { EnemyStyle.Kind.None, EnemyStyle.Kind.Bold, EnemyStyle.Kind.Careful, EnemyStyle.Kind.Submariner })
            {
                CampaignState state = CampaignSave.Read(saved, s.Sim.State.Definition, out _, out _);
                // ((1.0.1 package 5, item 19) The world's cap switch is never saved: kept across the copy.)
                state.NoShipCap = s.Sim.State.NoShipCap;
                state.NoFarSea = s.Sim.State.NoFarSea;
                var sim = new CampaignSim(state, RhythmTests.Nav("east_asia_1985"), s.Sim.Catalog);
                sim.Weather.Sample = (p, utc) => default;
                StyleAll(sim, style);
                TimedAttackTests.PlanAt(sim, start.AddMinutes(37 * minute));
                SideAiState ai = sim.AI.Memory(Red);
                List<InterceptTask> sent = ai.Tasks.OfType<InterceptTask>().Where(t => t.TargetId == s.His.Id).ToList();
                double strength = sent.Sum(t => state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce g ? RhythmTests.Strength(sim, g) : 0);
                seen.Add((style, Moves(ai), sent.Count, strength, ai.Rhythm.Attacks.Count(a => a.Raid) + ai.Rhythm.LeanRaids.Count));
            }
            moves += seen[0].Moves;
            Assert.True(seen.All(x => x.Moves == seen[0].Moves && EnemyStyle.Move.AboutTheSameSize(seen[0].Strength, x.Strength) && Math.Abs(x.Raids - seen[0].Raids) <= 1),
                        $"minute {37 * minute}: {string.Join(", ", seen.Select(x => $"{x.Style} {x.Moves} moves {x.Sent} sent ({x.Strength:0.0}) {x.Raids} raids"))}");
        }
        Assert.True(moves > 0, $"(some minutes made a move: {moves})");
    }

    // --- (d) and (e): the answers -----------------------------------------------------------------------------------------------------

    private static void SankRedShip(CampaignSim sim, TaskForce midway, GeoPoint at, DateTime when)
    {
        sim.State.Now = when;
        TaskForce red = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni));
        var plan = new BattlePlan();
        plan.Units.Add(new BattleUnit { Tag = "red-1", SideId = Red, Kind = BattleUnitKind.Ship, Hull = red.Ships[0], TaskForce = red, UnitIni = red.Ships[0].UnitIni });
        plan.Units.Add(new BattleUnit { Tag = "blue-1", SideId = Blue, Kind = BattleUnitKind.Ship, Hull = midway.Ships[0], TaskForce = midway, UnitIni = midway.Ships[0].UnitIni });
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, at, plan, new List<string> { "red-1" }, enemyLost: true);
    }

    // The answers to "he sank its surface group" at Midway in red's waters over 40 battles' minutes (the coin keyed by each): raids and boats.
    private static (int Raids, int Boats) Answers(EnemyStyle.Kind style)
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (region, at) = RhythmTests.RedWaters(sim);
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", at);
        StyleAll(sim, style);
        DateTime start = sim.State.Now;
        int raids = 0, boats = 0;
        for (int i = 0; i < 40; i++)
        {
            Ai(sim).Rhythm.LastMove.Clear();
            SankRedShip(sim, midway, at, start.AddMinutes(7 * i));
            Rhythm.CounterAnswer answer = RhythmOf(sim).Answer(Red, Ai(sim), region, midway, commit: false);
            Assert.True(answer.Why.StartsWith("he sank"), answer.Why);
            if (answer.Raid)
                raids++;
            else
                boats++;
        }
        return (raids, boats);
    }

    // (T2 (d): "the raid-or-boat coin leans by style without a new roll") After he sank a red surface group, where both can be had: the coin
    // gives both over 40 battles; a bold admiral always the raid, a submariner always the boat; rule off, the coin's. Every battle answered.
    public static void ABoldAdmiralAnswersWithARaidASubmarinerWithABoat()
    {
        var none = Answers(EnemyStyle.Kind.None);
        Assert.True(none.Raids > 0 && none.Boats > 0, $"(the coin gives both: {none.Raids} raids, {none.Boats} boats)");
        var bold = Answers(EnemyStyle.Kind.Bold);
        Assert.True(bold.Raids == 40, $"bold: the raid every time ({bold.Raids})");
        var sub = Answers(EnemyStyle.Kind.Submariner);
        Assert.True(sub.Boats == 40, $"a submariner: the boat every time ({sub.Boats})");
        var careful = Answers(EnemyStyle.Kind.Careful);
        Assert.True(careful == none, "careful: the coin's");
        var boldOff = Off(() => Answers(EnemyStyle.Kind.Bold));
        Assert.True(boldOff == none, $"(rule off: the coin's, {boldOff.Raids} raids)");
    }

    // (T2 (e): "a Submariner's counter is the boat where the table allows a boat") A surface group of his in red's waters: the table's surface
    // action group, for a submariner a submarine (the extra raid kept); the same group in Yokosuka harbour, where no boat sails: the table's.
    public static void ASubmarinerCounterIsABoatOnlyWhereOneCanSail()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (region, at) = RhythmTests.RedWaters(sim);
        TaskForce his = RhythmTests.AtSea(sim, CounterTests.SurfaceGroup(sim), at);
        Assert.True(RhythmOf(sim).CounterOf(Red, his, region).Kind == "surfaceAction", "(no style: the table's surface action group)");
        StyleAll(sim, EnemyStyle.Kind.Submariner);
        Rhythm.CounterAnswer boat = RhythmOf(sim).CounterOf(Red, his, region);
        Assert.True(boat.Kind == "submarine" && boat.Raid, $"a submariner: a submarine, the raid kept ({boat.Kind}, {boat.Why})");
        Assert.True(Off(() => RhythmOf(sim).CounterOf(Red, his, region)).Kind == "surfaceAction", "(rule off: the table's)");
        his.Position = sim.State.Position(sim.State.Base("yokosuka"));
        Assert.True(sim.AI.Cast.WaterRefusal(his.Position, submarine: true) != null, "(no boat sails in the harbour)");
        Assert.True(RhythmOf(sim).CounterOf(Red, his, region).Kind == "surfaceAction", "where no boat can sail: the table's");
        StyleAll(sim, EnemyStyle.Kind.Bold);
        his.Position = at;
        Assert.True(RhythmOf(sim).CounterOf(Red, his, region).Kind == "surfaceAction", "bold: the table's");
    }

    // --- (f): the known group ------------------------------------------------------------------------------------------------------------

    private static GeoPoint OpenFrom(CampaignSim sim, GeoPoint from, double nm)
    {
        for (int i = 0; i < 24; i++)
        {
            GeoPoint p = GeoPoint.Offset(from, 15 * i, nm);
            if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM))
                return p;
        }
        throw new InvalidOperationException("no open water");
    }

    // (AfterTheFightTests' known group) Midway at sea in open ocean (the share's scene, so that a raid reaches her), a strong red surface group
    // 200 nm off her whose chase just ended, held by him; a timed attack forming at her with no surface arm; red's next plan.
    // ((The trade, R6) `attack` false: no attack forming anywhere, so no join can be made.)
    private static (CampaignSim Sim, TaskForce His, TaskForce Red, TimedAttack Attack) Known(EnemyStyle.Kind style, bool attack = true)
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: false, share: 0.6);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        TaskForce red = s.Surface[0];
        red.Position = OpenFrom(sim, s.His.Position, 200);
        sim.State.IntelOf(Blue).Contacts[red.Id] = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = red.Position, LastSeen = sim.State.Now, Count = red.Ships.Count };
        ai.Rhythm.JobDone[red.Id] = sim.State.Now;
        StyleAll(sim, style);
        RhythmOf(sim).Measure(Red, ai);
        TimedAttack a = attack ? RhythmOf(sim).Form(Red, ai, s.His, null, raid: true) : null;
        TimedAttackTests.PlanAt(sim, sim.State.Now.AddMinutes(30));
        return (sim, s.His, red, a);
    }

    // ((The trade, R6: "it stands where the join really happens now ... Otherwise it shadows as with no style") No attack forming, so no join to
    // be had: a bold known group shadows Midway, as with no style. KnownGuarded off (the bold group skipping its shadow whatever comes of the
    // join): no shadow, a lane raid or nothing.)
    public static void ABoldKnownGroupWithNoJoinShadowsAsWithNoStyle()
    {
        var off = Off(() => Known(EnemyStyle.Kind.Bold, attack: false));
        Assert.True(Ai(off.Sim).TaskOf(off.Red.Id) is InterceptTask { Shadow: true }, $"(styles off: the shadow: {Ai(off.Sim).TaskOf(off.Red.Id)?.Describe(off.Sim.State)})");
        var bold = Known(EnemyStyle.Kind.Bold, attack: false);
        Assert.True(Ai(bold.Sim).TaskOf(bold.Red.Id) is InterceptTask { Shadow: true }, $"bold, no join to be had: the shadow ({Ai(bold.Sim).TaskOf(bold.Red.Id)?.Describe(bold.Sim.State)})");
        EnemyStyle.KnownGuarded = false;
        try
        {
            var bare = Known(EnemyStyle.Kind.Bold, attack: false);
            Assert.True(!(Ai(bare.Sim).TaskOf(bare.Red.Id) is InterceptTask { Shadow: true }),
                        $"(the rule off: no shadow: {Ai(bare.Sim).TaskOf(bare.Red.Id)?.Describe(bare.Sim.State) ?? "no task"})");
        }
        finally
        {
            EnemyStyle.KnownGuarded = true;
        }
    }

    // (T2 (f): "a Bold known group skipping its shadow") Bold: it joins the attack forming at Midway as its surface arm at once, no shadow first;
    // none and careful: it shadows her first (as built). Rule off: the shadow.
    public static void ABoldKnownGroupSkipsTheShadow()
    {
        var bold = Known(EnemyStyle.Kind.Bold);
        SideAiState ai = Ai(bold.Sim);
        Assert.True(ai.TaskOf(bold.Red.Id) is InterceptTask { AttackId: var id, Shadow: false } && id == bold.Attack.Id
                    && ai.Rhythm.KnownMoves.Any(m => m.GroupId == bold.Red.Id && m.Step == KnownMove.AttackStep) && !ai.Rhythm.KnownMoves.Any(m => m.Step == KnownMove.ShadowStep),
                    $"bold: it joins the attack, no shadow ({ai.TaskOf(bold.Red.Id)?.Describe(bold.Sim.State)})");
        foreach (var known in new[] { Known(EnemyStyle.Kind.Careful), Off(() => Known(EnemyStyle.Kind.Bold)) })
            Assert.True(Ai(known.Sim).TaskOf(known.Red.Id) is InterceptTask { Shadow: true }, $"careful or the rule off: the shadow first ({Ai(known.Sim).TaskOf(known.Red.Id)?.Describe(known.Sim.State)})");
    }

    // --- (g): the distraction's kind ---------------------------------------------------------------------------------------------------

    private static readonly Dictionary<EnemyStyle.Kind, string[]> Halves = new Dictionary<EnemyStyle.Kind, string[]>
    {
        [EnemyStyle.Kind.Bold] = new[] { EnemyLanding.SmallLanding, EnemyLanding.Offensive },
        [EnemyStyle.Kind.Careful] = new[] { EnemyLanding.Feint, EnemyLanding.Demonstration },
        [EnemyStyle.Kind.Submariner] = new[] { EnemyLanding.Offensive },
    };

    // (T2 (g): "the kind of P6's distraction by style among the kinds possible there") The week's distraction on East Asia: the kinds that can be
    // had now, the one decided with no style; for each style whose half holds a kind to be had, that half's kind; one decided every time.
    // A style whose half does not hold today's pick: rule off, today's (so the rule bites).
    public static void TheStylePicksTheDistractionKind()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue);
        sim.State.Intel.Clear();
        SideAiState ai = sim.AI.Memory(Red);
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength(Red);
        ai.NextPlan = DateTime.MaxValue;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.AI.Cast.Run(Red, ai);
        string Decide(string kind = null)
        {
            EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, ai, null, sim.State.Now, kind);
            if (d != null)
                ai.Distractions.Remove(d);
            return d?.Kind;
        }
        var possible = new[] { EnemyLanding.SmallLanding, EnemyLanding.Feint, EnemyLanding.Offensive, EnemyLanding.Demonstration }.Where(k => Decide(k) != null).ToList();
        StyleAll(sim, EnemyStyle.Kind.None);
        string today = Decide();
        Assert.True(today != null && possible.Count >= 2, $"(today's pick {today} among {string.Join(", ", possible)})");
        bool bit = false;
        foreach (var half in Halves)
        {
            StyleAll(sim, half.Key);
            string styled = Decide();
            bool had = possible.Any(half.Value.Contains);
            Assert.True(styled != null && (had ? half.Value.Contains(styled) : styled == today), $"{half.Key}: {styled} (its half {string.Join("/", half.Value)}, possible {string.Join(", ", possible)})");
            if (had && !half.Value.Contains(today))
            {
                Assert.True(Off(() => Decide()) == today, $"(rule off, {half.Key}: today's {today})");
                bit = true;
            }
        }
        Assert.True(bit, "(some style's half holds a kind other than today's pick)");
    }

    // ((The trade: the distraction tally) The long run counts a style's distraction kind as a trade only where the seeded order
    // without the style would really have made another kind: not where its first kind had no place to be had and it fell through to the
    // style's kind all the same. East Asia's week's distraction, decided again and again (the distraction's number moved on by a closed record
    // each time, which reseeds its order, and its day moved on), for each style against none: told as a trade exactly where the kind differs
    // from the one decided with no style. The old count (any kind but the seeded first) switched back in the code: told where they agree.
    public static void ADistractionKindIsToldOnlyWhereThePlainPickDiffers()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue);
        sim.State.Intel.Clear();
        SideAiState ai = sim.AI.Memory(Red);
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength(Red);
        ai.NextPlan = DateTime.MaxValue;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.AI.Cast.Run(Red, ai);
        var told = new List<string>();
        (string Kind, bool Told) Decide(DateTime due)
        {
            told.Clear();
            EnemyStyle.Turned = (side, style, what, key) => told.Add(what);
            try
            {
                EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, ai, null, due);
                if (d != null)
                    ai.Distractions.Remove(d);
                return (d?.Kind, told.Any(w => w.StartsWith("a distraction's kind", StringComparison.Ordinal)));
            }
            finally
            {
                EnemyStyle.Turned = null;
            }
        }
        int differ = 0, same = 0;
        for (int i = 0; i < 24; i++)
        {
            DateTime due = sim.State.Now.AddHours(9 * i);
            StyleAll(sim, EnemyStyle.Kind.None);
            string plain = Decide(due).Kind;
            foreach (EnemyStyle.Kind style in new[] { EnemyStyle.Kind.Bold, EnemyStyle.Kind.Careful, EnemyStyle.Kind.Submariner })
            {
                StyleAll(sim, style);
                var (kind, trade) = Decide(due);
                if (kind == null || plain == null)
                    continue;
                Assert.True(trade == (kind != plain), $"try {i}, {style}: {kind} against {plain} with no style, {(trade ? "told" : "not told")} as a trade");
                if (kind != plain)
                    differ++;
                else
                    same++;
            }
            ai.Distractions.Add(new EnemyLanding { Key = $"{Red}:distraction:{ai.Distractions.Count + 1}", Kind = EnemyLanding.Demonstration, Outcome = EnemyLanding.Lapsed, DecidedAt = sim.State.Now });
        }
        Assert.True(differ > 0 && same > 0, $"(kinds that differ {differ}, that agree {same})");
    }

    // ((The trade: the long run's game must not drift from the real one) The tally's trial of the plain pick
    // (EnemyLandings.PlainPick) leaves the game as it found it. East Asia's week's distraction decided again and again for each style, a
    // player's operation under way (so an offensive's peak forecast, Rhythm.NextPeak, writes RhythmState.OffensiveAt when asked) and that mark
    // cleared before each decision: with the long run listening (EnemyStyle.Turned) the same distraction is made and the same mark left as
    // with nobody listening. PlainPick's putting back of OffensiveAt taken out: some decision leaves another mark while listened to.
    public static void TheDistractionTallyLeavesTheGameAsItFoundIt()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue);
        sim.State.Intel.Clear();
        SideAiState ai = sim.AI.Memory(Red);
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength(Red);
        ai.NextPlan = DateTime.MaxValue;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.AI.Cast.Run(Red, ai);
        sim.State.Operations.Add(new AdmiraltyOperation { Id = sim.State.NextId(), SideId = Blue, Name = "TEST", Status = OrderStatus.Active, Offered = sim.State.Now });
        (string Kind, DateTime Show, DateTime OffensiveAt) Decide(DateTime due, bool listen)
        {
            ai.Rhythm.Peak = null;
            ai.Rhythm.OffensiveAt = default;
            if (listen)
                EnemyStyle.Turned = (side, style, what, key) => { };
            try
            {
                EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, ai, null, due);
                if (d != null)
                    ai.Distractions.Remove(d);
                return (d?.Kind, d?.ShowAt ?? default, ai.Rhythm.OffensiveAt);
            }
            finally
            {
                EnemyStyle.Turned = null;
            }
        }
        int made = 0, marked = 0;
        for (int i = 0; i < 24; i++)
        {
            DateTime due = sim.State.Now.AddHours(9 * i);
            foreach (EnemyStyle.Kind style in new[] { EnemyStyle.Kind.Bold, EnemyStyle.Kind.Careful, EnemyStyle.Kind.Submariner })
            {
                StyleAll(sim, style);
                var game = Decide(due, listen: false);
                var listened = Decide(due, listen: true);
                Assert.True(game == listened, $"try {i}, {style}: listened to {listened}, in the game {game}");
                if (game.Kind != null)
                    made++;
                if (game.OffensiveAt != default)
                    marked++;
            }
            ai.Distractions.Add(new EnemyLanding { Key = $"{Red}:distraction:{ai.Distractions.Count + 1}", Kind = EnemyLanding.Demonstration, Outcome = EnemyLanding.Lapsed, DecidedAt = sim.State.Now });
        }
        Assert.True(made > 0, $"(distractions made: {made}; offensive marks left in the game: {marked})");
    }
}
