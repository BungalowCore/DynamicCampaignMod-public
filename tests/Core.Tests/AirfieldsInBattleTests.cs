using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, airfields in battles (the airbases in the battle, from the game's own assets):
// every field of either side within 300 nm placed in a played
// battle (Sim/BattleFields, Battles.PlaceFields), the aircraft homed on it, its magazine from the base's stocks, fields holding no
// battle (BattleExit), and what the battle read of them carried back (Battles.Apply): landings, damage, a field destroyed.
internal static class AirfieldsInBattleTests
{
    // The point in the Sea of Japan the battles are about: Misawa AB (about 180 nm), Chitose AB (about 205 nm) and Knevichi AB (red,
    // about 265 nm) within 300 nm; Sokol AB (red) and NAF Atsugi beyond.
    private static readonly GeoPoint Point = new GeoPoint(41.5, 137.5);

    // A battle at Point: two F/A-18As of Atsugi's squadron (Ripper 1, 1,500 nm full, 1,200 left, 8 "aam" aboard) and two F-4EJs of
    // Chitose's (Eagle 1) in the air there, and two F-4Es off Misawa (AirToAir); the plan as deployed, its fields not yet placed.
    // On `catalog` (the fixed one by default), the campaign changed by `edit`.
    internal static (CampaignSim Sim, BattlePlan Plan, Flight Ripper, Flight Eagle) World(IUnitCatalog catalog = null, Action<CampaignDefinition> edit = null)
    {
        catalog ??= new FixedCatalog();
        CampaignDefinition campaign = TestWorld.Campaign;
        if (edit != null)
        {
            campaign = CampaignDefinition.Load(TestPaths.Fixture);
            edit(campaign);
        }
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.State.AiSides.Clear();
        Flight Up(string baseId, string name, string unit, double fuelNm)
        {
            Squadron squadron = sim.State.Squadrons.First(s => s.BaseId == baseId);
            var flight = new Flight
            {
                Id = sim.State.NextId(), Name = name, SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = unit, LoadoutName = "AirToAir",
                Position = GeoPoint.Offset(Point, 200, 10), SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = fuelNm,
            };
            for (int i = 0; i < 2; i++)
            {
                var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = unit, Status = AirframeStatus.Airborne };
                squadron.Airframes.Add(airframe);
                flight.Airframes.Add(airframe);
            }
            sim.State.Flights.Add(flight);
            return flight;
        }
        Flight ripper = Up("atsugi", "Ripper 1", "usn_fa-18a", 1200);
        ripper.Weapons["aam"] = 8;
        Flight eagle = Up("chitose", "Eagle 1", "jasdf_f-4ej", 1200);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = Point, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.Add(ripper);
        deployment.Flights.Add(eagle);
        deployment.Sorties.Add(new AirfieldSortie { Squadron = sim.State.Squadrons.First(s => s.BaseId == "misawa"), UnitIni = "usaf_f-4e", LoadoutName = "AirToAir", Count = 2 });
        return (sim, sim.Battles.Plan(engagement, deployment), ripper, eagle);
    }

    private static BattleUnit FieldOf(BattlePlan plan, string baseId) => plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == baseId);

    private static bool Same(GeoPoint? a, GeoPoint b) => a.HasValue && GeoPoint.DistanceNm(a.Value, b) < 1e-6;

    // Every air base of either side whose field is within 300 nm of the contact is placed, once, as a field unit (no unit of the
    // plan before: auto-resolve has none), nearest first: Misawa and Chitose (blue), Knevichi (red), as their holders', on their
    // place, under their names; not Sokol, farther off. ((Source bases) Atsugi, 375 nm off, as well, last: Ripper 1, in
    // the battle, flies from it.) The sorties off Misawa and the flight bound for Chitose have their field as home (HomeTag, HomeField its
    // place); Ripper 1 Atsugi's; the enemy's off Knevichi theirs.
    public static void EveryFieldOfEitherSideWithin300NmIsPlaced()
    {
        var (sim, plan, ripper, eagle) = World();
        Assert.True(!plan.Units.Any(u => u.Kind == BattleUnitKind.Field), "no field in a plan as made (an auto-resolved battle's)");
        sim.Battles.PlaceFields(plan);
        List<BattleUnit> fields = plan.Units.Where(u => u.Kind == BattleUnitKind.Field).ToList();
        Assert.True(fields.Select(f => f.BaseId).SequenceEqual(new[] { "misawa", "chitose", "knevichi", "atsugi" }),
                    $"the fields within 300 nm and Ripper 1's own, nearest first ({string.Join(", ", fields.Select(f => $"{f.BaseId} {GeoPoint.DistanceNm(f.Position, Point):0} nm"))})");
        foreach (BattleUnit field in fields)
        {
            BaseDefinition b = sim.State.Base(field.BaseId);
            Assert.True(field.SideId == sim.State.OwnerOf(b.id) && field.GroupName == b.name && GeoPoint.DistanceNm(field.Position, sim.State.Position(b)) < 0.01
                        && field.Nation == b.nation && field.Tag.StartsWith($"dcm{plan.Engagement.Id}-field"), $"{b.name}: its holder's, where it is, under its name ({field.SideId}, {field.Nation})");
        }
        Assert.True(plan.Units.Select(u => u.Tag).Distinct().Count() == plan.Units.Count, "unique tags");
        BattleUnit misawa = FieldOf(plan, "misawa"), chitose = FieldOf(plan, "chitose"), knevichi = FieldOf(plan, "knevichi");
        List<BattleUnit> sorties = plan.Units.Where(u => u.Flight == null && u.Squadron?.BaseId == "misawa").ToList();
        Assert.True(sorties.Count == 2 && sorties.All(u => u.HomeTag == misawa.Tag && Same(u.HomeField, misawa.Position)), "the sorties off Misawa: home to its field");
        Assert.True(plan.Units.Where(u => u.Flight == eagle).All(u => u.HomeTag == chitose.Tag && Same(u.HomeField, chitose.Position)), "the flight bound for Chitose: home to it");
        BattleUnit atsugi = FieldOf(plan, "atsugi");
        Assert.True(plan.Units.Where(u => u.Flight == ripper).All(u => u.HomeTag == atsugi.Tag && Same(u.HomeField, atsugi.Position)),
                    "the flight bound for Atsugi, beyond 300 nm: its own field in the battle, home to it");
        Assert.True(plan.Units.Where(u => u.Squadron?.BaseId == "knevichi").All(u => u.HomeTag == knevichi.Tag), "the enemy's off Knevichi: home to it");
        int count = plan.Units.Count;
        sim.Battles.PlaceFields(plan);
        Assert.True(plan.Units.Count == count, "placed once");

        // ((1.0.4 contact rings, S4: "A flight's home field beyond 250 nm is placed only when its side has no other field in the battle") The
        // same contact ringed (its ends Point and 30 nm off, ring 50): Atsugi, beyond 250 nm with Misawa and Chitose his in it, not placed.
        var (ringedSim, ringedPlan, _, _) = World();
        Engagement ringed = ringedPlan.Engagement;
        ringed.RingNm = 50;
        ringed.HisAt = Point;
        ringed.TheirAt = GeoPoint.Offset(Point, 0, 30);
        ringed.ShipJoinNm = ContactRings.ShipJoinNm(50);
        ringed.AirJoinNm = ContactRings.AirJoinNm;
        ringedSim.Battles.PlaceFields(ringedPlan);
        List<string> ringedFields = ringedPlan.Units.Where(u => u.Kind == BattleUnitKind.Field).Select(u => u.BaseId).ToList();
        Assert.True(!ringedFields.Contains("atsugi") && ringedFields.Contains("misawa"), $"ringed: Atsugi not placed ({string.Join(", ", ringedFields)})");
    }

    // ((1.0.3, B10; a player: the airbase he had destroyed stood whole in his landing battle, his troops making for it) In a landing's battle a
    // field whose runway is out is not placed, nor anything homed on it; in any other battle it is, with its runway out, as before.
    public static void AWreckedFieldStaysOutOfALandingsBattle()
    {
        foreach (bool landing in new[] { true, false })
        {
            var (sim, plan, _, _) = World();
            sim.State.RunwayDamagedUntil["knevichi"] = sim.State.Now.AddHours(24);
            if (landing)
                plan.Engagement.Landing = new Landing { BaseId = "knevichi", AttackerSideId = "blue" };
            sim.Battles.PlaceFields(plan);
            BattleUnit knevichi = plan.Units.FirstOrDefault(u => u.Kind == BattleUnitKind.Field && u.BaseId == "knevichi");
            if (landing)
                Assert.True(knevichi == null && plan.Units.Any(u => u.Kind == BattleUnitKind.Field && u.BaseId == "misawa")
                            && plan.Units.All(u => u.HomeTag == null || plan.Units.Any(f => f.Kind == BattleUnitKind.Field && f.Tag == u.HomeTag) || !u.HomeTag.Contains("-field")),
                            "a landing: Knevichi's wreck not placed, the others are, none homed on it");
            else
                Assert.True(knevichi != null && knevichi.RunwayOut, "another battle: placed, its runway out");
        }
    }

    // The game's airbase each field stands as (the mapping by nation; campaign.json's "field" first): the small field
    // for the US (Default) and Japan (Variant5), for China in its PLAAF version (Variant3), PLAN's (Variant4) where naval aviation
    // is based (Qingdao-Liuting's SH-5s); a Soviet base the large field, the small fighter field where only small aircraft are
    // (Sokol's Su-15s; Knevichi's Backfires are large). A base given its own: that unit (Default, or its variant), its runway
    // heading and place. A base held by the other side: its model, its holder's flag.
    public static void FieldsStandAsTheirNationsAirbase()
    {
        CampaignSim sim = TestWorld.NewSim();
        (string, string) Of(string id) => BattleFields.ModelOf(sim.State, sim.Catalog, sim.State.Base(id));
        Assert.True(Of("misawa") == ("airfield_small_1", "Default") && Of("chitose") == ("airfield_small_1", "Variant5"), $"US and Japan ({Of("misawa")}, {Of("chitose")})");
        Assert.True(Of("dachang") == ("airfield_small_1", "Variant3") && Of("liuting") == ("airfield_small_1", "Variant4"), $"PLAAF and PLAN ({Of("dachang")}, {Of("liuting")})");
        Assert.True(Of("knevichi") == ("wp_airbase_4", "Default") && Of("sokol") == ("wp_airbase_3", "Default"), $"Soviet, large and fighters only ({Of("knevichi")}, {Of("sokol")})");

        var (own, plan, _, _) = World(edit: c =>
        {
            c.Base("misawa").field = new FieldDefinition { unit = "nato_small_airbase", heading = 100, lat = 40.68, lon = 141.40 };
            c.Base("chitose").field = new FieldDefinition { variant = "Variant1" };
        });
        own.State.BaseOwner["chitose"] = "red";
        own.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa"), chitose = FieldOf(plan, "chitose");
        Assert.True(misawa.UnitIni == "nato_small_airbase" && misawa.Variant == "Default" && Math.Abs(misawa.HeadingDeg - 100) < 1e-9
                    && GeoPoint.DistanceNm(misawa.Position, new GeoPoint(40.68, 141.40)) < 0.01, "campaign.json's own: its unit, heading and place");
        Assert.True(chitose.UnitIni == "airfield_small_1" && chitose.Variant == "Variant1" && chitose.SideId == "red" && chitose.Nation == "Soviet",
                    $"its variant; held by red, red's flag ({chitose.SideId}, {chitose.Nation})");
        Assert.True(plan.Units.Where(u => u.Flight?.Name == "Eagle 1").All(u => u.HomeTag == misawa.Tag && Same(u.HomeField, misawa.Position)),
                    "no home on a field the enemy holds: Eagle 1, bound for the nearest of ours instead, has Misawa's, where it stands");
    }

    // A catalogue with the wing catalogue's weapons (CarrierWingTests: "aam" 400 points, "asm" a Harpoon) and the game's small
    // field's magazine (1,000,000 points; air torpedoes 48, Ovods 96, Harpoons 96).
    private sealed class FieldCatalog : IUnitCatalog
    {
        private readonly CarrierWingTests.WingCatalog _wings = new CarrierWingTests.WingCatalog();
        public AircraftSpec Aircraft(string unitIni) => _wings.Aircraft(unitIni);
        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _wings.Ship(unitIni);
            if (unitIni == "airfield_small_1")
                spec.Deck = new DeckMagazine { Points = 1000000, Stores = { ["AirTorpedo"] = 48, ["Ovod"] = 96, ["Harpoon"] = 96 } };
            return spec;
        }
        public WeaponSpec Weapon(string ammo) => _wings.Weapon(ammo);
        public string DisplayName(string unitIni) => _wings.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _wings.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _wings.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _wings.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _wings.AmmoCategory(ammo);
    }

    // (A field's magazine is written from the base's campaign stocks, so rearming isn't free) A field's magazine
    // is the base's stock as the game's flight deck counts it (the points of its aircraft's weapons, each accountable category's
    // rounds), never more than the field holds, written as a carrier's always (a field without it would arm from the unit's own,
    // full and free); in a battle, what the sorties off it take is no longer in it; what it gives the aircraft it launches comes
    // off the stock after the battle (FieldUse, drawn in Battles.Apply).
    public static void AFieldsMagazineIsItsBasesStock()
    {
        var catalog = new FieldCatalog();
        var stock = new BaseStock();
        stock.Add("AirToAir", 50);
        stock.Add("AntiShip", 120);
        FieldMagazine magazine = BattleFields.Magazine(catalog, stock, catalog.Ship("airfield_small_1").Deck, new[] { "usn_a-7e", "usn_a-7e" });
        Assert.True(Math.Abs(magazine.Points - 50 * 400) < 1e-6 && Math.Abs(magazine.FullPoints - 1000000) < 1e-6, $"the points: 50 Sparrows at 400 ({magazine.Points:0})");
        Assert.True(magazine.Stores["Harpoon"] == 96 && magazine.FullStores["Harpoon"] == 96 && magazine.Stores["Ovod"] == 0 && magazine.Stores["AirTorpedo"] == 0,
                    "the Harpoons, held to what the field holds; none of the categories it has no stock for");
        List<(string Key, string Value)> keys = BattleFields.Keys(magazine);
        Assert.True(keys.SequenceEqual(new[]
                    {
                        ("FlightDeck_AmmoCapacity", "20000/1000000"), ("FlightDeck_NumberOfAccountableAmmunitionCategories", "3"),
                        ("FlightDeck_AccountableAmmunitionCategory_1", "AirTorpedo,0/48"), ("FlightDeck_AccountableAmmunitionCategory_2", "Harpoon,96/96"),
                        ("FlightDeck_AccountableAmmunitionCategory_3", "Ovod,0/96"),
                    }), $"the game's keys: {string.Join("; ", keys.Select(k => $"{k.Key}={k.Value}"))}");
        FieldMagazine bare = BattleFields.Magazine(catalog, stock, null, new[] { "usaf_f-4e" });
        Assert.True(BattleFields.Keys(bare).SequenceEqual(new[] { ("FlightDeck_AmmoCapacity", "20000/20000") }), "no magazine known: as much as the stock gives");

        var (sim, plan, _, _) = World(catalog);
        int had = sim.State.StockOf("misawa").AmmoOf("AirToAir");
        double fuel = sim.State.StockOf("misawa").JetFuelT;
        sim.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa");
        Assert.True(had > 8 && Math.Abs(misawa.Magazine.Points - Math.Min((had - 8) * 400.0, 1000000)) < 1e-6, $"less the two sorties' 8 Sparrows ({misawa.Magazine.Points:0} of {had} at 400)");
        var use = new FieldUse();
        use.Launched(catalog, "usaf_f-4e", "AirToAir", 2);
        Assert.True(use.Weapons["aam"] == 8 && Math.Abs(use.FuelT - 12) < 1e-9, "two F-4Es launched: 8 Sparrows, 12 t of fuel");
        sim.Battles.Apply(plan, new HashSet<string>(), 1, fieldUsed: new Dictionary<string, FieldUse> { [misawa.Tag] = use });
        BaseStock after = sim.State.StockOf("misawa");
        Assert.True(after.AmmoOf("AirToAir") == had - 8 && Math.Abs(after.JetFuelT - (fuel - 12 - 12)) < 1e-6,
                    $"drawn after the battle, as the sorties' own fuel ({after.AmmoOf("AirToAir")} of {had}, {after.JetFuelT:0.0} of {fuel:0.0} t)");
    }

    // The field catalogue with a Maverick, an AntiShip missile counted by points (300 a round), the A-7E carrying 2 of them beside 2
    // Harpoons in a "Mixed" loadout.
    private sealed class MixedCatalog : IUnitCatalog
    {
        private readonly FieldCatalog _field = new FieldCatalog();
        // ((1.0.1 loadouts) The Mixed loadout's year.)
        public int MixedYear;
        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _field.Aircraft(unitIni);
            if (unitIni == "usn_a-7e")
                spec.Loadouts.Add(new LoadoutSpec { Name = "Mixed", ReadyUpMinutes = 30, CoolDownMinutes = 120, Weapons = { ["asm"] = 2, ["maverick"] = 2 }, FuelKg = 6000, Year = MixedYear });
            return spec;
        }
        public ShipSpec Ship(string unitIni) => _field.Ship(unitIni);
        public WeaponSpec Weapon(string ammo)
        {
            if (ammo != "maverick")
                return _field.Weapon(ammo);
            WeaponSpec maverick = new FixedCatalog().Weapon("asm");
            maverick.Key = "maverick";
            maverick.SupplyCategory = null;
            maverick.AmmoPoints = 300;
            return maverick;
        }
        public string DisplayName(string unitIni) => _field.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _field.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _field.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _field.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _field.AmmoCategory(ammo);
    }

    // (0.23) A supply class that both an accountable category and points draw on (Harpoons and Mavericks, both
    // AntiShip) is shared between them by the rounds the field's types' loadouts carry, not offered whole to each: 120 rounds in
    // stock gave 96 Harpoons and 120 Mavericks' points before.
    public static void ASupplyClassIsOfferedOnce()
    {
        var catalog = new MixedCatalog();
        Assert.True(SupplyClasses.Of(catalog.Weapon("maverick")) == SupplyClasses.Of(catalog.Weapon("asm")) && catalog.Weapon("asm").SupplyCategory == "Harpoon",
                    "(the same class, one counted by category, the other by points)");
        var stock = new BaseStock();
        stock.Add("AntiShip", 120);
        FieldMagazine magazine = BattleFields.Magazine(catalog, stock, catalog.Ship("airfield_small_1").Deck, new[] { "usn_a-7e" });
        double mavericks = magazine.Points / 300;
        Assert.True(magazine.Stores["Harpoon"] > 0 && mavericks > 0 && magazine.Stores["Harpoon"] + mavericks <= 120 + 1e-6,
                    $"both, 120 in all: {magazine.Stores["Harpoon"]} Harpoons, {mavericks:0.0} Mavericks");
    }

    // ((1.0.1, stug41: a loadout armable in AIR OPS, not in the battle) The battle's magazine holds at least what the campaign lets the
    // field arm with any one loadout: ten A-7Es, 40 AntiShip rounds in stock, the Mixed loadout's 2 Harpoons and 2 Mavericks arm all ten
    // by the campaign's rule (Logistics.CanArm), so the game's deck arms ten too. The class's share for the Mavericks' points (by the
    // rounds the loadouts carry, a third) gave 4,000 points: six.
    public static void TheBattleMagazineArmsWhatTheCampaignArms()
    {
        var catalog = new MixedCatalog();
        var stock = new BaseStock { JetFuelT = 1000 };
        stock.Add("AntiShip", 40);
        string[] types = Enumerable.Repeat("usn_a-7e", 10).ToArray();
        LoadoutSpec mixed = catalog.Aircraft("usn_a-7e").Loadout("Mixed");
        Assert.True(Logistics.CanArm(stock, catalog, mixed, 10) == 10, "(the campaign arms ten)");
        FieldMagazine magazine = BattleFields.Magazine(catalog, stock, catalog.Ship("airfield_small_1").Deck, types);
        int deck = Math.Min((int)(magazine.Points / 600), magazine.Stores["Harpoon"] / 2);
        Assert.True(deck >= 10, $"the battle's deck arms ten ({magazine.Points:0} points, {magazine.Stores["Harpoon"]} Harpoons: {deck})");
        Assert.True(magazine.Points <= 40 * 300 + 1e-6, "never more than the stock's rounds at the dearest");
        // ((1.0.1 loadouts) A loadout not in service by the campaign's year is no loadout the campaign arms: not covered.)
        catalog.MixedYear = 1986;
        WingDraw then = BattleFields.Cover(catalog, stock, types, 1985), later = BattleFields.Cover(catalog, stock, types, 1986);
        Assert.True(then.Points < later.Points - 1e-6 && Math.Abs(later.Points - BattleFields.Cover(catalog, stock, types).Points) < 1e-6,
                    $"the Mixed of 1986 not covered in 1985 ({then.Points:0} points), covered from 1986 ({later.Points:0})");
    }

    // (0.23) A port's squadron flies from the airfield beside it (FieldOf) but is armed from the port's stock: its sorties
    // have that field as their home, and the field's magazine is the airfield's stock whole (before, the port's sorties were reserved
    // against it too). The F-4Es of Misawa based at Ominato for the test, Misawa its port's field.
    public static void APortsSortiesFlyFromItsFieldOnThePortsStock()
    {
        var (sim, _, _, _) = World(new FieldCatalog(), c =>
        {
            c.Base("misawa").port = "ominato";
            c.Base("misawa").colocated = true;
        });
        Squadron tfw = sim.State.Squadrons.First(s => s.BaseId == "misawa");
        tfw.BaseId = "ominato";
        sim.State.StockOf("ominato").Add("AirToAir", 50);
        sim.State.StockOf("ominato").JetFuelT += 100;
        int had = sim.State.StockOf("misawa").AmmoOf("AirToAir");
        var engagement = new Engagement { Id = sim.State.NextId(), Point = Point, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = tfw, UnitIni = "usaf_f-4e", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa");
        List<BattleUnit> sorties = plan.Units.Where(u => u.Squadron == tfw && u.Flight == null).ToList();
        Assert.True(sorties.Count == 2 && sorties.All(u => u.HomeTag == misawa.Tag), "the port's sorties: home to the field beside it");
        Assert.True(had > 0 && Math.Abs(misawa.Magazine.Points - Math.Min(had * 400.0, 1000000)) < 1e-6,
                    $"its magazine the airfield's stock whole ({misawa.Magazine.Points:0} of {had} at 400)");
    }

    // (Counted as our survivors, our own fields would let any enemy within 110 nm of one keep the battle going.)
    // Fields hold no battle, either side's: an enemy fighter 20 nm from our field and 200 nm from our frigate, and the enemy's field
    // 10 nm from our frigate. Left after the first half hour: free, the enemy gone; nothing fought, the frigate the nearest; nor
    // does the enemy's untagged aircraft near our field keep "No enemy forces remain" away. With only the enemy's field left, free.
    public static void FieldsHoldNoBattle()
    {
        var engagement = new Engagement { Id = 9701, Point = Point, PlayerSideId = "blue", EnemySideId = "red" };
        GeoPoint frigate = Point, ourField = GeoPoint.Offset(Point, 90, 220), theirField = GeoPoint.Offset(Point, 0, 10);
        GeoPoint fighter = GeoPoint.Offset(ourField, 270, 20);
        var plan = new BattlePlan { Engagement = engagement };
        plan.Units.Add(new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = frigate, GroupName = "Knox" });
        plan.Units.Add(new BattleUnit { Tag = "misawa", SideId = "blue", UnitIni = "airfield_small_1", Kind = BattleUnitKind.Field, Position = ourField, GroupName = "Misawa AB" });
        plan.Units.Add(new BattleUnit { Tag = "flogger", SideId = "red", UnitIni = "wp_mig-23mld", Kind = BattleUnitKind.Aircraft, Position = fighter, GroupName = "Red 1", LoadoutName = "AirToAir" });
        plan.Units.Add(new BattleUnit { Tag = "knevichi", SideId = "red", UnitIni = "wp_airbase_4", Kind = BattleUnitKind.Field, Position = theirField, GroupName = "Knevichi AB" });
        var alive = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        var readback = new BattleExit.Readback { Hours = 1, Alive = alive };
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, readback);
        Assert.True(verdict.Free && verdict.EnemyGone && verdict.Groups.Count == 0 && verdict.OurTag == "knox" && Math.Abs(verdict.Nm.Value - GeoPoint.DistanceNm(frigate, fighter)) < 1e-6,
                    $"free, the enemy gone: neither field holds it ({verdict.Free}, {verdict.EnemyGone}, {verdict.Groups.Count} groups, {verdict.OurTag} {verdict.Nm:0} nm)");
        Assert.True(BattleExit.EnemyGone(plan, alive, new HashSet<string>()) && Math.Abs(BattleExit.Closest(plan, alive).Value - GeoPoint.DistanceNm(frigate, fighter)) < 1e-6,
                    "the enemy gone; the closest pair the frigate and the fighter");
        Assert.True(BattleExit.Settle(plan, readback, new FixedCatalog()).Settled == null, "nothing settled");
        Assert.True(!BattleExit.AircraftAbout(plan, alive, new[] { GeoPoint.Offset(ourField, 0, 30) }), "an air wing's aircraft by our field keeps nothing away");
        var onlyTheirField = new BattleExit.Readback { Hours = 1, Alive = alive, Destroyed = new HashSet<string> { "flogger" } };
        BattleExit.LeaveVerdict left = BattleExit.Verdict(plan, onlyTheirField);
        Assert.True(left.Free && left.EnemyGone && !left.NothingOfOurs, "only the enemy's field left: free, the enemy gone");
        Assert.True(BattleExit.Fights(plan.Units[0]) && !BattleExit.Fights(plan.Units[1]), "a field doesn't fight");
    }

    // (0.23: a battle whose mission failed to launch is auto-resolved on its plan, its fields placed) The odds have no
    // field in them, under the fog or not: none in the order of battle, none standing as the enemy's median warship (Assumed), no
    // rating; the fight itself never had them (WeaponExchange).
    public static void AFailedBattlesFieldsAreNoPartOfItsOdds()
    {
        var (sim, plan, _, _) = World(edit: c => c.fogOfWar = true);
        sim.Battles.PlaceFields(plan);
        List<BattleUnit> fields = plan.Units.Where(u => u.Kind == BattleUnitKind.Field).ToList();
        Assert.True(fields.Any(f => f.SideId == "red"), "(the enemy's Knevichi placed)");
        BattlePlan assumed = AutoResolve.Assumed(plan, sim.State, sim.Catalog);
        Assert.True(!assumed.Units.Any(u => u.Kind != BattleUnitKind.Field && fields.Any(f => f.Tag == u.Tag)), "no field stands as a warship");
        var names = new HashSet<string>(fields.Select(f => sim.Catalog.DisplayName(f.UnitIni)));
        foreach (BattlePlan odds in new[] { assumed, plan })
        {
            AutoResolve.Estimate estimate = AutoResolve.EstimateOf(odds, sim.Catalog, 1);
            List<string> listed = estimate.Sides.Values.SelectMany(s => s.OrderOfBattle).ToList();
            Assert.True(!listed.Any(l => names.Any(n => l.EndsWith($" × {n}"))), $"none in the order of battle: {string.Join(", ", listed)}");
        }
        Assert.True(AutoResolve.RatingOf(sim.Catalog, fields[0]).Value == 0, "no rating");
    }

    // (Fly home, land in battle only if short) The field a campaign aircraft has as its home in the battle: its own there
    // while its fuel gets it home; one whose field is beyond the battle none (it flies home); once its fuel can't get it home (its
    // reserve gone), the nearest field of its side it can reach, never the enemy's; with none in reach, its own (or none). Told as
    // it turns for it.
    public static void AFlightFromBeyondLandsInTheBattleOnlyWhenShort()
    {
        GeoPoint at = Point, home = GeoPoint.Offset(Point, 180, 400);
        var near = new BattleUnit { Tag = "near", SideId = "blue", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 90, 50) };
        var theirs = new BattleUnit { Tag = "theirs", SideId = "red", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 0, 20) };
        var own = new BattleUnit { Tag = "own", SideId = "blue", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 270, 150) };
        BattleUnit Aircraft(string homeTag, GeoPoint? homeAt) =>
            new BattleUnit { Tag = "a", SideId = "blue", Kind = BattleUnitKind.Aircraft, FullFuelNm = 1500, ReserveNm = 120, HomeField = homeAt, HomeTag = homeTag };
        var fields = new List<BattleUnit> { near, theirs, own };
        BattleUnit far = Aircraft(null, home);
        Assert.True(BattleFuel.FieldHome(far, at, 600 / 1500.0, fields) == null, "home beyond the battle, its fuel enough: none, it flies home");
        Assert.True(BattleFuel.FieldHome(far, at, 400 / 1500.0, fields) == "near", "its reserve gone: the nearest field of ours it reaches, not the enemy's nearer one");
        Assert.True(BattleFuel.FieldHome(far, at, 40 / 1500.0, fields) == null, "none in reach: none");
        BattleUnit homed = Aircraft("own", own.Position);
        Assert.True(BattleFuel.FieldHome(homed, at, 600 / 1500.0, fields) == "own", "its own field in the battle");
        Assert.True(BattleFuel.FieldHome(homed, at, 140 / 1500.0, fields) == "near", "short of its own: the nearer one");
        Assert.True(BattleFuel.FieldHome(homed, at, 600 / 1500.0, new[] { near, theirs }) == null, "its own destroyed: none while it can get home");
        Assert.True(BattleFuel.FieldHome(Aircraft(null, null), at, 600 / 1500.0, fields) == "near", "no field of its side to go home to: the nearest there");
        Assert.True(BattleFuel.DivertingText("Ripper 1", "Misawa AB", "NAF Atsugi") == "Ripper 1 short of fuel for NAF Atsugi: landing at Misawa AB, to be based there.", "told");
    }

    // (After the battle, aircraft that landed on a field are landed there in the campaign, no fuel charge) Those
    // aboard a field of their side as the battle ends land at that base: one of Ripper 1 at Misawa (based there now, its four
    // Sparrows and its fly-away kit into Misawa's stock, told on the report), the other flying on as Ripper 1 with its own; Eagle 1
    // at Chitose, its own field (its 8 Sparrows into the stock, no word); the sorties off Misawa, one back there (into maintenance),
    // one at Chitose (based there now, its Sparrows and its kit into Chitose's stock).
    public static void AircraftAboardAFieldLandThere()
    {
        var (sim, plan, ripper, eagle) = World();
        eagle.Weapons["aam"] = 8;
        sim.Battles.PlaceFields(plan);
        string misawa = FieldOf(plan, "misawa").Tag, chitose = FieldOf(plan, "chitose").Tag;
        List<BattleUnit> rippers = plan.Units.Where(u => u.Flight == ripper).ToList(), eagles = plan.Units.Where(u => u.Flight == eagle).ToList();
        List<BattleUnit> sorties = plan.Units.Where(u => u.Flight == null && u.Squadron?.BaseId == "misawa").ToList();
        Airframe landed = rippers[0].Airframe, stayed = rippers[1].Airframe, rebased = sorties[1].Airframe;
        var flights = new Dictionary<string, FlightExit>
        {
            [rippers[0].Tag] = new FlightExit { LandedOn = misawa, Left = FlightLeft.Landed },
            [rippers[1].Tag] = new FlightExit { FuelShare = 0.6, LastPosition = ripper.Position },
            [eagles[0].Tag] = new FlightExit { LandedOn = chitose, Left = FlightLeft.Landed },
            [eagles[1].Tag] = new FlightExit { LandedOn = chitose, Left = FlightLeft.Landed },
            [sorties[0].Tag] = new FlightExit { LandedOn = misawa },
            [sorties[1].Tag] = new FlightExit { LandedOn = chitose },
        };
        int misawaHad = sim.State.StockOf("misawa").AmmoOf("AirToAir"), chitoseHad = sim.State.StockOf("chitose").AmmoOf("AirToAir");
        // (A flight based at another field brings its kit, Logistics.MoveKit: two sorties' Sparrows, 8 an aircraft, as far as its old
        // field has them; Ripper 1's from Atsugi to Misawa first, then the F-4E's from Misawa to Chitose.)
        int kitFromAtsugi = Math.Min(Logistics.KitSorties * 4, sim.State.StockOf("atsugi").AmmoOf("AirToAir"));
        int kitFromMisawa = Math.Min(Logistics.KitSorties * 4, misawaHad + 4 + kitFromAtsugi - 4);
        sim.Battles.Apply(plan, new HashSet<string>(), 2, flights: flights);
        Assert.True(sim.State.Flights.Contains(ripper) && ripper.Airframes.SequenceEqual(new[] { stayed }) && ripper.Weapons["aam"] == 4 && Math.Abs(ripper.FuelNm - 900) < 1e-6,
                    $"Ripper 1 flies on with the other, its Sparrows and fuel ({ripper.Airframes.Count}, {ripper.Weapons["aam"]}, {ripper.FuelNm:0} nm)");
        Squadron atMisawa = sim.State.Squadrons.FirstOrDefault(s => s.BaseId == "misawa" && s.Airframes.Contains(landed));
        Assert.True(atMisawa != null && atMisawa.Name == sim.State.Squadrons.First(s => s.BaseId == "atsugi").Name + " det." && atMisawa.ParentId == sim.State.Squadrons.First(s => s.BaseId == "atsugi").Id && landed.Status == AirframeStatus.Maintenance
                    && !sim.State.Squadrons.Any(s => s.BaseId == "atsugi" && s.Airframes.Contains(landed)), "the one landed at Misawa: based there now, in maintenance");
        Assert.True(!sim.State.Flights.Contains(eagle) && eagle.Airframes.All(a => a.Status == AirframeStatus.Maintenance
                    && sim.State.Squadrons.First(s => s.BaseId == "chitose").Airframes.Contains(a)), "Eagle 1 landed at Chitose, its own");
        Assert.True(sorties[0].Airframe.Status == AirframeStatus.Maintenance && sorties[0].Squadron.Airframes.Contains(sorties[0].Airframe), "the sortie back at Misawa: maintenance");
        Assert.True(!sorties[1].Squadron.Airframes.Contains(rebased) && rebased.Status == AirframeStatus.Maintenance
                    && sim.State.Squadrons.Any(s => s.BaseId == "chitose" && s.Name == sorties[1].Squadron.Name + " det." && s.Airframes.Contains(rebased)), "the one at Chitose: based there now");
        int misawaNow = sim.State.StockOf("misawa").AmmoOf("AirToAir"), chitoseNow = sim.State.StockOf("chitose").AmmoOf("AirToAir");
        Assert.True(misawaNow == misawaHad + 4 + kitFromAtsugi - 4 - kitFromMisawa && chitoseNow == chitoseHad + 8 + 4 + kitFromMisawa,
                    $"the Sparrows where they landed: Misawa Ripper 1's 4 and its kit ({kitFromAtsugi}), less the F-4E's 4 and kit gone to Chitose ({kitFromMisawa}); "
                    + $"Chitose Eagle 1's 8 and the F-4E's ({misawaNow - misawaHad}, {chitoseNow - chitoseHad})");
        List<string> after = sim.State.Reports.Last().AfterBattle;
        Assert.True(after.Contains("Ripper 1 landed at Misawa AB in the battle: based there now.") && after.Contains($"{sorties[1].Squadron.Name} landed at Chitose AB in the battle: based there now.")
                    && !after.Any(l => l.StartsWith("Eagle 1")), $"told on the report: {string.Join(" / ", after)}");
    }

    // (0.23) A flight that came in short of its loadout shares what it has between those that land and those that fly
    // on: Ripper 1 with 4 Sparrows (its loadout's 8), neither aircraft firing, one landing at Misawa: that one takes 2 into Misawa's
    // stock, the other flies on with 2 (before, the one landed took all 4, and the other went home "weapons expended"). With 6, the
    // one flying on firing 2: 3 and 1, in proportion to the 4 and 2 each had left. A full flight is not shared out: the one landing
    // having fired none, the other all 4, the one landing takes its 4 (the first share gave it 2, the other flying on with 2 it had
    // fired).
    public static void AFlightShortOfItsLoadoutSharesWhatItHas()
    {
        (int FlyingOn, int Landed, bool Home) Land(int sparrows, int flyerFired)
        {
            var (sim, plan, ripper, _) = World();
            ripper.Weapons["aam"] = sparrows;
            sim.Battles.PlaceFields(plan);
            string misawa = FieldOf(plan, "misawa").Tag;
            List<BattleUnit> rippers = plan.Units.Where(u => u.Flight == ripper).ToList();
            var flights = new Dictionary<string, FlightExit>
            {
                [rippers[0].Tag] = new FlightExit { LandedOn = misawa, Left = FlightLeft.Landed },
                [rippers[1].Tag] = new FlightExit { FuelShare = 0.6, LastPosition = ripper.Position },
            };
            var fired = new Dictionary<string, Dictionary<string, int>> { [rippers[1].Tag] = new Dictionary<string, int> { ["aam"] = flyerFired } };
            int had = sim.State.StockOf("misawa").AmmoOf("AirToAir");
            // (Its kit from Atsugi too, as AircraftAboardAFieldLandThere.)
            int kit = Math.Min(Logistics.KitSorties * 4, sim.State.StockOf("atsugi").AmmoOf("AirToAir"));
            sim.Battles.Apply(plan, new HashSet<string>(), 2, fired, flights: flights);
            Assert.True(sim.State.Flights.Contains(ripper) && ripper.Airframes.Count == 1, $"{sparrows} Sparrows, {flyerFired} fired: one flies on");
            return (ripper.Weapons["aam"], sim.State.StockOf("misawa").AmmoOf("AirToAir") - had - kit, ripper.Returning);
        }
        var short4 = Land(4, 0);
        Assert.True(short4 == (2, 2, false), $"4 held, none fired: 2 each ({short4.FlyingOn} flying on, {short4.Landed} landed at Misawa, home {short4.Home})");
        var short6 = Land(6, 2);
        Assert.True(short6 == (1, 3, false), $"6 held, 2 fired by the one flying on: 3 and 1 ({short6.FlyingOn} flying on, {short6.Landed} landed)");
        var full = Land(8, 4);
        Assert.True(full == (0, 4, true), $"8 held, all 4 fired by the one flying on: the one landing takes its 4, the other goes home "
                                          + $"({full.FlyingOn} flying on, {full.Landed} landed, home {full.Home})");
    }

    // (The same holds for aircraft that land on carriers.) A flight all aboard a carrier of ours
    // as a 3-hour battle ends is refuelled there, not charged the hours on station, and flies home from where the carrier is now
    // (told on the report); before, 600 nm less 3 hours on station sent it home on 600 nm from where the battle began.
    public static void AFlightAboardACarrierIsRefuelledThere()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.AiSides.Clear();
        var at = new GeoPoint(36, 150);
        TaskForce hawk = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        if (!hawk.AtSea)
            sim.Orders.Sortie(hawk);
        hawk.Position = at;
        Squadron squadron = sim.State.Squadrons.First(s => s.BaseId == "atsugi");
        var ripper = new Flight { Id = sim.State.NextId(), Name = "Ripper 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = "usn_fa-18a",
                                  LoadoutName = "AirToAir", Position = GeoPoint.Offset(at, 0, 30), SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = 600 };
        for (int i = 0; i < 2; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            squadron.Airframes.Add(airframe);
            ripper.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(ripper);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(hawk);
        deployment.Flights.Add(ripper);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BattleUnit carrier = plan.Units.First(u => u.Hull?.UnitIni == "usn_cv_kitty_hawk");
        GeoPoint ended = GeoPoint.Offset(at, 90, 20);
        sim.Battles.Apply(plan, new HashSet<string>(), 3, flights: plan.Units.Where(u => u.Flight == ripper).ToDictionary(u => u.Tag, u => new FlightExit { LandedOn = carrier.Tag, Left = FlightLeft.Landed }),
                          ended: new Dictionary<string, GeoPoint> { [carrier.Tag] = ended });
        Assert.True(sim.State.Flights.Contains(ripper) && ripper.Airframes.Count == 2 && Math.Abs(ripper.FuelNm - ripper.MaxFuelNm) < 1e-6
                    && GeoPoint.DistanceNm(ripper.Position, hawk.Position) < 0.01 && GeoPoint.DistanceNm(hawk.Position, ended) < 5
                    && ripper.Returning && ripper.ReturnReason == BattleFields.AboardReason(carrier.Hull.Name),
                    $"refuelled aboard, home from the carrier where it is now ({ripper.FuelNm:0} nm, {GeoPoint.DistanceNm(ripper.Position, hawk.Position):0.0} nm from her, {ripper.ReturnReason})");
        Assert.True(sim.State.Reports.Last().AfterBattle.Contains(BattleFields.AboardText("Ripper 1", carrier.Hull.Name)), "told on the report");
    }

    // (Never all, landed aircraft too.) A flight landed on a field destroyed in the battle, nothing parked there: a strike's
    // share of two is none, both down at the field. (Aboard a ship sunk, all lost as before: Battles.LostAboard's unchanged branch.)
    public static void AircraftLandedOnADestroyedFieldAreNeverAllLost()
    {
        var (sim, plan, ripper, _) = World();
        sim.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa");
        misawa.ParkedIds.Clear();
        List<BattleUnit> rippers = plan.Units.Where(u => u.Flight == ripper).ToList();
        sim.Battles.Apply(plan, new HashSet<string> { misawa.Tag }, 1, flights: rippers.ToDictionary(u => u.Tag, u => new FlightExit { LandedOn = misawa.Tag, Left = FlightLeft.Landed }));
        Assert.True(rippers.All(u => sim.State.Squadrons.Any(s => s.Airframes.Contains(u.Airframe))), "both down at Misawa");
        Assert.True(sim.State.Reports.Last().AfterBattle.Any(l => l.StartsWith("Misawa AB (ours) was destroyed in the battle: its runway out for 48 h.")),
                    string.Join(" / ", sim.State.Reports.Last().AfterBattle));
    }

    // (Battle damage becomes runway-out hours and counts as that window's raid, and a destroyed field is out for 48 h.)
    // Misawa destroyed with both of Ripper 1 aboard: out for 48 h, as a strike of the window's whole weight, and ((never
    // all, landed aircraft too) the two landed on it lose the field's share as its parked ones do, over the whole field with them) what is
    // lost counted on the battle's line as aircraft, the field as no ship; the report's losses list no field. Chitose half
    // damaged: out for 30 h (BaseStrikes' 12 + 36 × half), its window's weight 500, one strike; Knevichi, the enemy's, a quarter:
    // 21 h, "the enemy's" on the report; a scratch puts nothing out.
    public static void FieldDamageIsRunwayOutAndADestroyedFieldLosesItsAircraft()
    {
        var (sim, plan, ripper, _) = World();
        sim.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa");
        List<BattleUnit> rippers = plan.Units.Where(u => u.Flight == ripper).ToList();
        Squadron squadron = sim.State.Squadron(ripper.SquadronId);
        var flights = rippers.ToDictionary(u => u.Tag, u => new FlightExit { LandedOn = misawa.Tag, Left = FlightLeft.Landed });
        int messages = sim.State.Messages.Count;
        sim.Battles.Apply(plan, new HashSet<string> { misawa.Tag }, 1, flights: flights);
        // ((Never all, landed aircraft too) Of 2 landed and 10 parked, a full-weight strike's share (about 12 %) rounded over
        // the whole field: 1, a parked one; both of Ripper 1 were lost with it before.)
        Assert.True(!sim.State.Flights.Contains(ripper) && rippers.All(u => sim.State.Squadrons.Any(s => s.Airframes.Contains(u.Airframe))),
                    "Ripper 1 down at Misawa, not lost with it");
        Assert.True(sim.State.RunwayDamagedUntil.TryGetValue("misawa", out DateTime until) && Math.Abs((until - sim.State.Now).TotalHours - 48) < 1e-6
                    && sim.State.StrikesTaken["misawa"].Strikes == 1 && Math.Abs(sim.State.StrikesTaken["misawa"].Weight - BaseStrikes.FullPower) < 1e-6,
                    "out for 48 h, as that window's raid of its whole weight");
        BattleReport report = sim.State.Reports.Last();
        // ((0.23: the maintenance done on leaving the battle) With the 10 F-4Es parked there: AFieldsParkedAircraftAreSettledAfterTheBattle.) ((1.0.1 d2-parked)
        // Of those 10, a full-weight strike's share (about 12 %): 1; they were all lost before. ((Never all, landed
        // aircraft too) Ripper 1's two in the same tally, none of them lost: 1 in all, where 3 were.)
        Assert.True(report.AfterBattle.Contains("Misawa AB (ours) was destroyed in the battle: its runway out for 48 h, 1 aircraft aboard lost with it.")
                    && report.Player.Lost.Count == 1 && !report.Player.Present.Any(p => p.StartsWith("Misawa AB")), $"on the report: {string.Join(" / ", report.AfterBattle)}; {string.Join(", ", report.Player.Lost)}");
        Assert.True(sim.State.Messages.Skip(messages).Any(m => m.Text.Contains("ours 0 ships and 1 aircraft lost"))
                    && sim.State.Messages.Skip(messages).Any(m => m.Text == "Misawa AB was destroyed in the battle: its runway out for 48 h, 1 aircraft aboard lost with it."),
                    $"the battle's line counts the field as no ship; told ({string.Join(" / ", sim.State.Messages.Skip(messages).Select(m => m.Text).Take(6))})");

        (sim, plan, _, _) = World();
        sim.Battles.PlaceFields(plan);
        var damage = new Dictionary<string, double> { [FieldOf(plan, "chitose").Tag] = 0.5, [FieldOf(plan, "knevichi").Tag] = 0.25, [FieldOf(plan, "misawa").Tag] = 0.001 };
        sim.Battles.Apply(plan, new HashSet<string>(), 1, damage: damage);
        double Out(string id) => sim.State.RunwayDamagedUntil.TryGetValue(id, out DateTime end) ? (end - sim.State.Now).TotalHours : 0;
        // ((Review AIR-1) Hours from 0 by weight: 500 is 24 h, 250 is 12 h.)
        Assert.True(Math.Abs(Out("chitose") - 24) < 1e-6 && sim.State.StrikesTaken["chitose"].Strikes == 1 && Math.Abs(sim.State.StrikesTaken["chitose"].Weight - 500) < 1e-6,
                    $"half damaged: 24 h, a strike of 500 in its window ({Out("chitose"):0.0} h)");
        Assert.True(Math.Abs(Out("knevichi") - 12) < 1e-6 && Out("misawa") == 0, $"a quarter: 12 h; a scratch: nothing ({Out("knevichi"):0.0}, {Out("misawa"):0.0} h)");
        List<string> lines = sim.State.Reports.Last().AfterBattle;
        Assert.True(lines.Contains("Chitose AB (ours) was hit in the battle: its runway out for 24 h.") && lines.Contains("Knevichi AB (the enemy's) was hit in the battle: its runway out for 12 h."),
                    $"on the report: {string.Join(" / ", lines)}");
    }

    // (0.23, the game side: fly home, land in battle only if short) A campaign aircraft's home in the battle. The game's pick
    // (the nearest deck or field in its range, as the battle loads and whenever its home is lost) is put right: the field it is to
    // have, else none; a ship's deck kept, as before. At any other look one with no field is given the one it wants, and one with a
    // field (the player's, or one it diverted to) keeps it while it can reach it; out of its reach, it goes to the one it wants if it
    // reaches that; with none it wants and its fuel still enough for its campaign home, it has none (it flies home
    // the mod's way); else keeps it.
    public static void TheGamesPickOfAHomeFollowsTheFarRtbRule()
    {
        BattleFields.HomeChange Pick(string has, bool onShip, string wanted) => BattleFields.Rehome(has, onShip, wanted, gamePick: true, reachesField: true, reachesWanted: true, goesHome: true);
        BattleFields.HomeChange Look(string has, string wanted, bool reachesField = true, bool reachesWanted = true, bool goesHome = false) =>
            BattleFields.Rehome(has, false, wanted, gamePick: false, reachesField, reachesWanted, goesHome);
        Assert.True(Pick("near", false, null) == BattleFields.HomeChange.Unbase, "its field beyond the battle, its fuel enough: the nearest field dropped");
        Assert.True(Pick("near", false, "own") == BattleFields.HomeChange.Rebase && Pick("own", false, "own") == BattleFields.HomeChange.Keep, "its own field there: that one");
        Assert.True(Pick(null, false, "own") == BattleFields.HomeChange.Rebase && Pick(null, false, null) == BattleFields.HomeChange.Keep, "none found: its own given, else none");
        Assert.True(Pick(null, true, null) == BattleFields.HomeChange.Keep && Look(null, null) == BattleFields.HomeChange.Keep
                    && BattleFields.Rehome(null, true, "near", gamePick: false, reachesField: false, reachesWanted: true, goesHome: true) == BattleFields.HomeChange.Keep, "a carrier's deck kept, as before");
        Assert.True(Look(null, "own") == BattleFields.HomeChange.Rebase && Look(null, "near") == BattleFields.HomeChange.Rebase, "no field at a look: the one it wants");
        Assert.True(Look("player's", "own") == BattleFields.HomeChange.Keep && Look("player's", null) == BattleFields.HomeChange.Keep
                    && Look("player's", "near") == BattleFields.HomeChange.Keep, "a field the player gave it, in its reach: kept, short for its campaign home or not");
        Assert.True(Look("own", "near", reachesField: false) == BattleFields.HomeChange.Rebase && Look("player's", "near", reachesField: false) == BattleFields.HomeChange.Rebase
                    && Look("player's", "own", reachesField: false) == BattleFields.HomeChange.Rebase, "out of its reach: diverted to the one it wants");
        Assert.True(Look("player's", "own", reachesField: false, reachesWanted: false) == BattleFields.HomeChange.Keep
                    && Look("player's", null, reachesField: false, reachesWanted: false) == BattleFields.HomeChange.Keep, "none it wants in reach either, short of its campaign home: kept");
        Assert.True(Look("player's", null, reachesField: false, reachesWanted: false, goesHome: true) == BattleFields.HomeChange.Unbase
                    && Look("player's", null, goesHome: true) == BattleFields.HomeChange.Keep,
                    "out of its reach, none it wants, its fuel still enough for its campaign home: none, it flies home; in its reach: kept");
    }

    // (0.23: each look, a field the player chose for a flight was dropped as soon as the flight was short of fuel for its
    // campaign home, even when the player's field was in reach) A flight from beyond the battle, 400 nm from home with 400 nm of fuel
    // (its reserve gone: short), sent by the player to "chosen" 80 nm off; "near", 50 nm off, is what it would divert to. In its
    // reach, the player's field stays its home; at 420 nm, out of it, the flight diverts to "near".
    public static void AFieldThePlayerChoseStaysWhileItReachesIt()
    {
        GeoPoint at = Point;
        var near = new BattleUnit { Tag = "near", SideId = "blue", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 90, 50) };
        var chosen = new BattleUnit { Tag = "chosen", SideId = "blue", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 0, 80) };
        var far = new BattleUnit { Tag = "chosen", SideId = "blue", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 0, 420) };
        var flight = new BattleUnit { Tag = "a", SideId = "blue", Kind = BattleUnitKind.Aircraft, FullFuelNm = 1500, ReserveNm = 120, HomeField = GeoPoint.Offset(at, 180, 400) };
        double share = 400 / 1500.0;
        BattleFields.HomeChange Look(BattleUnit has)
        {
            string wanted = BattleFuel.FieldHome(flight, at, share, new[] { near, has });
            return BattleFields.Rehome(has.Tag, false, wanted, gamePick: false, BattleFuel.Reaches(flight, at, share, has.Position),
                                       wanted != null && BattleFuel.Reaches(flight, at, share, (wanted == near.Tag ? near : has).Position),
                                       !BattleFuel.ShortOfHome(flight, at, share));
        }
        Assert.True(BattleFuel.FieldHome(flight, at, share, new[] { near, chosen }) == "near", "short for its campaign home: it would divert to the nearest");
        Assert.True(Look(chosen) == BattleFields.HomeChange.Keep, "the player's field 80 nm off, in its reach: kept");
        Assert.True(Look(far) == BattleFields.HomeChange.Rebase, "the player's field 420 nm off, out of its reach: diverted to the nearest");
        Assert.True(BattleFuel.Reaches(flight, at, share, near.Position, burnFactor: 2) && !BattleFuel.Reaches(flight, at, 50 / 1500.0, near.Position),
                    "the reach: the way there at its burn and the margin");
    }

    // (0.23, the game side: rearming isn't free) Only the aircraft that landed on a field launch from it (none is
    // parked there), and the game's flight deck takes what a landing aircraft carries into its magazine: a launch is drawn net of what
    // its landing brought back (FieldUse.Returned); a weapon got back on balance goes back into the stock (Draw). An F-4E (AirToAir, 4
    // Sparrows "aam") fired 2, landed with 2 and was launched again with 4: the field gave 2 on balance. A Badger (AirToAir) landed with
    // its 4 Sparrows and was launched again in its AntiShip loadout (2 "asm"): the field got 4 Sparrows back and gave 2 missiles. The
    // stock ends as the field's magazine would: Sparrows +2, missiles -2, the fuel of both launches. (What each carries afterwards its
    // flight brings back as its own: AnAircraftLaunchedAgainCarriesOnWhatItHas.)
    public static void ALaunchFromAFieldIsDrawnNetOfItsLanding()
    {
        var catalog = new FixedCatalog();
        var use = new FieldUse();
        use.Launched(catalog, "usaf_f-4e", "AirToAir");
        use.Returned(new Dictionary<string, int> { ["aam"] = 2, ["gun"] = 640 }, new HashSet<string> { "aam" });
        Assert.True(use.Weapons["aam"] == 2 && !use.Weapons.ContainsKey("gun") && Math.Abs(use.FuelT - 6) < 1e-9, $"the Phantom: 2 Sparrows on balance, 6 t of fuel ({use.Weapons["aam"]})");
        use.Launched(catalog, "wp_tu-16k", "AntiShip");
        use.Returned(new Dictionary<string, int> { ["aam"] = 4 }, new HashSet<string> { "aam", "asm" });
        Assert.True(use.Weapons["aam"] == -2 && use.Weapons["asm"] == 2 && Math.Abs(use.FuelT - 26) < 1e-9, $"with the Badger: Sparrows got back, missiles given ({use.Weapons["aam"]}, {use.Weapons["asm"]})");
        var stock = new BaseStock { JetFuelT = 100 };
        stock.Add("AirToAir", 10);
        stock.Add("AntiShip", 10);
        BattleFields.Draw(stock, catalog, use);
        Assert.True(stock.AmmoOf("AirToAir") == 12 && stock.AmmoOf("AntiShip") == 8 && Math.Abs(stock.JetFuelT - 74) < 1e-9,
                    $"the stock as the field's magazine: Sparrows {stock.AmmoOf("AirToAir")}, missiles {stock.AmmoOf("AntiShip")}, fuel {stock.JetFuelT:0}");
    }

    // (0.23: a campaign aircraft that relaunches from a field with another loadout must not read as having fired its whole
    // first loadout, and its Flight's loadout/weapons follow the new load) One launched again from a deck in the battle carries on what
    // it has (FlightExit.Loadout, Carries), its share of its flight's loadout gone (fired, or taken into the deck's magazine as it
    // landed). Both of Ripper 1 (AirToAir, 8 Sparrows) launched again from Misawa in Strike (2 "asm"), 1 and 2 left: Ripper 1 flies
    // Strike now, 3 missiles and no Sparrows, its range Strike's and its fuel as read (filled at Misawa: not held to what it came in
    // with). One of them only: Ripper 1 keeps AirToAir, the other's 4 Sparrows less the 2 it fired, the 2 missiles in its count. A
    // sortie off Misawa launched again there with 3 Sparrows left, having fired 2 in all, brings those 3 back into the stock.
    public static void AnAircraftLaunchedAgainCarriesOnWhatItHas()
    {
        FixedCatalog.ExtraLoadouts = unit => unit == "usn_fa-18a"
            ? new[] { new LoadoutSpec { Name = "Strike", ReadyUpMinutes = 30, CoolDownMinutes = 120, RangeFactor = 1, Weapons = { ["asm"] = 2 }, FuelKg = 6000 } }
            : new LoadoutSpec[0];
        try
        {
            var (sim, plan, ripper, _) = World();
            sim.Battles.PlaceFields(plan);
            List<BattleUnit> rippers = plan.Units.Where(u => u.Flight == ripper).ToList();
            FlightExit Rearmed(int left) => new FlightExit { Loadout = "Strike", Carries = new Dictionary<string, int> { ["asm"] = left }, FuelShare = 0.9, LastPosition = ripper.Position };
            var fired = new Dictionary<string, Dictionary<string, int>> { [rippers[0].Tag] = new Dictionary<string, int> { ["aam"] = 1, ["asm"] = 1 } };
            sim.Battles.Apply(plan, new HashSet<string>(), 1, fired, flights: new Dictionary<string, FlightExit> { [rippers[0].Tag] = Rearmed(1), [rippers[1].Tag] = Rearmed(2) });
            AircraftSpec hornet = sim.Catalog.Aircraft("usn_fa-18a");
            double strikeNm = hornet.RangeNm(hornet.Loadout("Strike"));
            Assert.True(sim.State.Flights.Contains(ripper) && ripper.LoadoutName == "Strike" && ripper.Weapons.Count == 1 && ripper.Weapons["asm"] == 3
                        && Math.Abs(ripper.MaxFuelNm - strikeNm) < 1e-6 && Math.Abs(ripper.FuelNm - 0.9 * strikeNm) < 1e-6,
                        $"both launched again in Strike: Ripper 1 flies it ({ripper.LoadoutName}, {string.Join(", ", ripper.Weapons.Select(w => $"{w.Value} {w.Key}"))}, "
                        + $"{ripper.FuelNm:0} of {ripper.MaxFuelNm:0} nm)");

            (sim, plan, ripper, _) = World();
            sim.Battles.PlaceFields(plan);
            rippers = plan.Units.Where(u => u.Flight == ripper).ToList();
            List<BattleUnit> sorties = plan.Units.Where(u => u.Flight == null && u.Squadron?.BaseId == "misawa").ToList();
            int had = sim.State.StockOf("misawa").AmmoOf("AirToAir");
            fired = new Dictionary<string, Dictionary<string, int>>
            {
                [rippers[1].Tag] = new Dictionary<string, int> { ["aam"] = 2 },
                [sorties[0].Tag] = new Dictionary<string, int> { ["aam"] = 2 },
            };
            var exits = new Dictionary<string, FlightExit>
            {
                [rippers[0].Tag] = Rearmed(2),
                [rippers[1].Tag] = new FlightExit { FuelShare = 0.6, LastPosition = ripper.Position },
                [sorties[0].Tag] = new FlightExit { Loadout = "AirToAir", Carries = new Dictionary<string, int> { ["aam"] = 3 } },
            };
            sim.Battles.Apply(plan, new HashSet<string>(), 1, fired, flights: exits);
            Assert.True(ripper.LoadoutName == "AirToAir" && ripper.Weapons["aam"] == 2 && ripper.Weapons["asm"] == 2 && Math.Abs(ripper.FuelNm - 900) < 1e-6,
                        $"one launched again: Ripper 1 keeps its loadout ({ripper.LoadoutName}, {string.Join(", ", ripper.Weapons.Select(w => $"{w.Value} {w.Key}"))}, {ripper.FuelNm:0} nm)");
            int now = sim.State.StockOf("misawa").AmmoOf("AirToAir");
            Assert.True(now - had == -8 + 3 + 4, $"the sorties' Sparrows: 8 out, the one launched again's 3 back and the other's 4 ({now - had})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // (0.23: defences move off the runway) A field's ground (OnField) is the game's airbase's reach about its point,
    // along its Heading and across it, and ClearNm round it: Andersen's NATO airbase on its 64° runway takes in a point 0.45 nm along
    // the runway, not one 0.45 nm across it, nor one 0.6 nm along it. In a battle, a SAM site of Misawa's 0.3 nm up its north-south
    // runway moves to the nearest spot off it on land, its other defences 2 nm off staying where they are; logged.
    public static void DefencesStandOffTheRunway()
    {
        var andersen = new BattleUnit { Tag = "f", Kind = BattleUnitKind.Field, UnitIni = "nato_small_airbase", Position = new GeoPoint(13.58, 144.93), HeadingDeg = 64 };
        Assert.True(BattleFields.OnField(andersen, andersen.Position) && BattleFields.OnField(andersen, GeoPoint.Offset(andersen.Position, 64, 0.45))
                    && BattleFields.OnField(andersen, GeoPoint.Offset(andersen.Position, 244, 0.45)), "along its runway: on it");
        Assert.True(!BattleFields.OnField(andersen, GeoPoint.Offset(andersen.Position, 154, 0.45)) && !BattleFields.OnField(andersen, GeoPoint.Offset(andersen.Position, 64, 0.6)),
                    "across it, or beyond its end: off it");

        var (sim, plan, _, _) = World();
        GeoPoint misawa = BattleFields.PlaceOf(sim.State.Base("misawa"));
        var sam = new BattleUnit { Tag = "sam", SideId = "blue", UnitIni = "usa_sam_site_nike_hercules", Kind = BattleUnitKind.Land, Position = GeoPoint.Offset(misawa, 0, 0.3), GroupName = "Misawa AB defences", BaseId = "misawa" };
        GeoPoint off = GeoPoint.Offset(misawa, 90, 2);
        var gun = new BattleUnit { Tag = "gun", SideId = "blue", UnitIni = "usa_sam_site_nike_hercules", Kind = BattleUnitKind.Land, Position = off, GroupName = "Misawa AB defences", BaseId = "misawa" };
        plan.Units.Add(sam);
        plan.Units.Add(gun);
        sim.Battles.PlaceFields(plan);
        BattleUnit field = FieldOf(plan, "misawa");
        Assert.True(BattleFields.OnField(field, GeoPoint.Offset(misawa, 0, 0.3)) && !BattleFields.OnField(field, sam.Position) && GeoPoint.DistanceNm(sam.Position, misawa) < 1
                    && TestWorld.Nav.IsSolidLand(sam.Position, Battles.LandSpotMinM, around: false) && Same(gun.Position, off),
                    $"the SAM site off the runway, on land, near ({GeoPoint.DistanceNm(sam.Position, misawa):0.00} nm off its point); the other where it was");
        Assert.True(plan.LandUnitsOffFields.Count == 1 && plan.LandUnitsOffFields[0].StartsWith("Misawa AB defences: usa_sam_site_nike_hercules") && plan.LandUnitsOffFields[0].EndsWith("off Misawa AB"),
                    $"logged ({string.Join("; ", plan.LandUnitsOffFields)})");
    }

    // A game ini as its reader takes it: its sections ("[LaunchPoint3] #Airstrip center" is LaunchPoint3), each key's first
    // value, every line cut at its first comment mark (IniText.AsGameReads).
    internal static Dictionary<string, Dictionary<string, string>> Ini(string path)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> section = null;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = IniText.AsGameReads(raw).Trim();
            int equals = line.IndexOf('=');
            if (line.StartsWith("[") && line.Contains("]"))
            {
                string name = line.Substring(1, line.IndexOf(']') - 1).Trim();
                if (!sections.TryGetValue(name, out section))
                    sections[name] = section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else if (section != null && equals > 0 && !section.ContainsKey(line.Substring(0, equals).Trim()))
                section[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
        }
        return sections;
    }

    private static string Value(Dictionary<string, Dictionary<string, string>> ini, string section, string key) =>
        ini.TryGetValue(section, out var keys) && keys.TryGetValue(key, out string value) ? value : null;

    private static string LandUnitIni(string unit) => Path.Combine(TestPaths.Units, "land_units", unit + ".ini");

    // (0.23: the game has assets for it) The game's airbases a field may stand as (FieldDefinition.Airbases) are its 13
    // land units of LandUnitSubType Airbase, all of them; each takes large aircraft where one of its launch points and one of its
    // recovery points for planes does (SupportsLarge, true unless set: only the small fighter field's never do), and its
    // runway is turned as its first plane launch point faces (Rotation, either way along the runway: east-west for the large PVO
    // field and Keflavik, north-south for the others).
    public static void TheAirbasesAreTheGamesOwn()
    {
        List<string> airbases = Directory.GetFiles(Path.Combine(TestPaths.Units, "land_units"), "*.ini")
            .Where(f => !f.EndsWith("_variants.ini", StringComparison.OrdinalIgnoreCase))
            .Where(f => string.Equals(Value(Ini(f), "General", "LandUnitSubType"), "Airbase", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension).OrderBy(u => u, StringComparer.Ordinal).ToList();
        // (Game 0.9) The game has airbases the campaigns field none of (the Falklands' three strips, new in 0.9): every model the mod
        // fields is the game's still, and the game's others are named, not refused. One of them in a campaign needs its line in
        // FieldDefinition.Airbases first (its runway, its reach, whether it takes large aircraft: checked below for those that have one).
        List<string> known = FieldDefinition.Airbases.Keys.OrderBy(u => u, StringComparer.Ordinal).ToList();
        Assert.True(known.Count == 13 && known.All(airbases.Contains), $"the mod's airbases are the game's ({string.Join(", ", known.Where(k => !airbases.Contains(k)))} missing from it)");
        List<string> unfielded = airbases.Where(a => !FieldDefinition.Airbases.ContainsKey(a)).ToList();
        if (unfielded.Count > 0)
            Console.WriteLine($"  note: the game's airbases the mod fields none of: {string.Join(", ", unfielded)}");
        foreach (var model in FieldDefinition.Airbases)
        {
            var ini = Ini(LandUnitIni(model.Key));
            bool Planes(string kind, out List<Dictionary<string, string>> points)
            {
                points = ini.Where(s => s.Key.StartsWith(kind, StringComparison.OrdinalIgnoreCase) && char.IsDigit(s.Key[s.Key.Length - 1])
                                        && (Value(ini, s.Key, "AllowedType") ?? "").Split(',').Any(t => t.Trim() == "Plane"))
                    .OrderBy(s => int.Parse(s.Key.Substring(kind.Length))).Select(s => s.Value).ToList();
                return points.Any(p => !p.TryGetValue("SupportsLarge", out string large) || !large.Equals("False", StringComparison.OrdinalIgnoreCase));
            }
            bool takes = Planes("LaunchPoint", out List<Dictionary<string, string>> launches) & Planes("RecoveryPoint", out _);
            Assert.True(takes == model.Value.TakesLarge && FieldDefinition.TakesLarge(model.Key) == takes, $"{model.Key}: takes large aircraft {takes}");
            double faces = double.Parse(launches.First()["Rotation"], System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(((faces - model.Value.RunwayTurnDeg) % 180 + 180) % 180 < 1e-9, $"{model.Key}: its runway turned {model.Value.RunwayTurnDeg} (its launch points face {faces})");
            // (0.23: defences move off the runway) Its reach along and across: the farthest of its pads', launch,
            // recovery and taxi points' positions (the game's units, 1/27.559496 nm, as its deck's circuits count them).
            double along = 0, across = 0;
            foreach (var point in ini.Where(s => new[] { "Elevator", "LaunchPoint", "RecoveryPoint", "TaxiPoint" }.Any(k => s.Key.StartsWith(k, StringComparison.OrdinalIgnoreCase))
                                                 && char.IsDigit(s.Key[s.Key.Length - 1])))
                foreach (var key in point.Value.Where(k => k.Key.EndsWith("Position", StringComparison.OrdinalIgnoreCase)))
                {
                    double[] xyz = key.Value.Split(',').Select(v => double.Parse(v.Trim(), System.Globalization.CultureInfo.InvariantCulture) * 1852 / 27.559496).ToArray();
                    across = Math.Max(across, Math.Abs(xyz[0]));
                    along = Math.Max(along, Math.Abs(xyz[2]));
                }
            Assert.True(Math.Abs(along - model.Value.AlongM) < 1.5 && Math.Abs(across - model.Value.AcrossM) < 1.5,
                        $"{model.Key}: reaches {model.Value.AlongM} m along, {model.Value.AcrossM} m across (its points: {along:0}, {across:0})");
        }
    }

    // (0.23) Every air base of the real campaign has its field (campaign.json's "field"): one of the game's airbases in a variant
    // the game has, standing on land by the heightmap's water (NavGrid.IsWater), which an atoll's field (Wake, Midway, Kwajalein:
    // islands too small for the heightmap's 0.05° pixels) is not, logged rather than failed, the game's finer terrain having
    // them; able to take the largest aircraft based there at the start (the aircraft ini's [General] Size Large or VeryLarge) and as
    // many as are. Its runway heading where the real runway's is known.
    public static void EveryRealFieldStandsAsTheGamesAirbaseOnLand()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(real.bounds, TestPaths.Heightmap), real.bounds);
        var atolls = new List<string>();
        List<BaseDefinition> fields = real.bases.Where(b => b.kind == BaseKind.AirBase).ToList();
        Assert.True(fields.Count == 28, $"the 28 air bases ({fields.Count})");
        foreach (BaseDefinition b in fields)
        {
            string unit = b.field?.unit, variant = b.field?.variant ?? "Default";
            Assert.True(unit != null && FieldDefinition.Airbases.ContainsKey(unit) && File.Exists(LandUnitIni(unit)), $"{b.name}: one of the game's airbases ({unit})");
            Assert.True(Ini(Path.Combine(TestPaths.Units, "land_units", unit + "_variants.ini")).ContainsKey(variant), $"{b.name}: {unit} has a {variant}");
            GeoPoint at = BattleFields.PlaceOf(b);
            if (nav.IsWater(at))
            {
                atolls.Add(b.id);
                Console.WriteLine($"  note: {b.name}'s field ({at.Lat:0.0000}, {at.Lon:0.0000}) is water on the heightmap, an atoll smaller than its pixels; the game's terrain has it");
            }
            var based = real.forces.Where(f => f.@base == b.id && f.type == ForceType.Air).SelectMany(f => f.units.Select(ForceDefinition.ParseUnit)).ToList();
            List<string> large = based.Select(u => u.Unit).Distinct()
                .Where(t => Value(Ini(Path.Combine(TestPaths.Units, "aircraft", t + ".ini")), "General", "Size") is string size && (size == "Large" || size == "VeryLarge")).ToList();
            Assert.True(large.Count == 0 || FieldDefinition.TakesLarge(unit), $"{b.name}: {unit} takes its {string.Join(", ", large)}");
            int capacity = int.Parse(Value(Ini(LandUnitIni(unit)), "FlightDeck", "AircraftCapacity"));
            Assert.True(based.Sum(u => u.Count) <= capacity, $"{b.name}: room for its {based.Sum(u => u.Count)} aircraft ({capacity})");
        }
        Assert.True(atolls.All(id => new[] { "wake", "midway", "kwajalein" }.Contains(id)), $"only the atolls' fields on water ({string.Join(", ", atolls)})");
        Assert.True(fields.Count(b => b.field.heading.HasValue) >= 23, "the runway's heading where it is known");
    }

    // (0.23) campaign.json's "field" is checked at load: one of the game's airbases (a battle with another would place none), a
    // heading of 0-360 (its runway's true bearing), a place with both lat and lon within 10 nm of its base, on an air base only (a
    // port's field is its airfield's). The test campaign's own (Andersen's NATO airbase, Yelizovo's large PVO field) load.
    public static void AFieldsKeysAreCheckedAtLoad()
    {
        CampaignDefinition fixture = CampaignDefinition.Load(TestPaths.Fixture);
        Assert.True(fixture.Base("andersen").field?.unit == "nato_small_airbase" && fixture.Base("yelizovo").field?.heading == 155, "the test campaign's own load");
        string Refused(string from, string to)
        {
            string text = File.ReadAllText(TestPaths.Fixture);
            Assert.True(text.Contains(from), $"(the test campaign has {from})");
            string path = Path.Combine(Path.GetTempPath(), $"dcm_field_{Guid.NewGuid():N}.json");
            File.WriteAllText(path, text.Replace(from, to));
            try
            {
                CampaignDefinition.Load(path);
                return null;
            }
            catch (InvalidDataException e)
            {
                return e.Message;
            }
            finally
            {
                File.Delete(path);
            }
        }
        const string andersen = "\"field\": { \"unit\": \"nato_small_airbase\", \"heading\": 64, \"lat\": 13.5839, \"lon\": 144.9300 }";
        string unknown = Refused(andersen, "\"field\": { \"unit\": \"airbase_big\" }");
        Assert.True(unknown != null && unknown.Contains("none of the game's airbases") && unknown.Contains("wp_airbase_3"), unknown ?? "an unknown unit accepted");
        string heading = Refused(andersen, "\"field\": { \"unit\": \"nato_small_airbase\", \"heading\": 400 }");
        Assert.True(heading != null && heading.Contains("0 to 360"), heading ?? "heading 400 accepted");
        string north = Refused(andersen, "\"field\": { \"unit\": \"nato_small_airbase\", \"heading\": 360 }");
        Assert.True(north == null, $"(0.23) 360 accepted, as the message says: {north}");
        string half = Refused(andersen, "\"field\": { \"unit\": \"nato_small_airbase\", \"lat\": 13.5839 }");
        Assert.True(half != null && half.Contains("both"), half ?? "a lat alone accepted");
        string far = Refused(andersen, "\"field\": { \"unit\": \"nato_small_airbase\", \"lat\": 14.2, \"lon\": 144.93 }");
        Assert.True(far != null && far.Contains("within 10 nm"), far ?? "a place 37 nm off accepted");
        string port = Refused("\"lon\": 144.65, \"income\": 15, \"shipyard\": false }", "\"lon\": 144.65, \"income\": 15, \"shipyard\": false, \"field\": { \"unit\": \"airfield_small_1\" } }");
        Assert.True(port != null && port.Contains("only an air base"), port ?? "a port's field accepted");
    }

    // (0.23) A field stands on its runway's heading, the game's Heading being its true bearing less how far its unit's runway is
    // turned (HeadingOf): Andersen's NATO airbase 64, Yelizovo's large PVO field (east-west at 0) 155 as 65, a field with none
    // 0; in the battle too (Misawa as the PVO field on a 30° runway: 300). The small fighter field where only fighters are based
    // (Sokol's Su-15s); with a Badger based there too, the large Soviet field, which takes it.
    public static void AFieldStandsOnItsRunwayAndTakesItsLargeAircraft()
    {
        CampaignSim sim = TestWorld.NewSim();
        (string, string) Of(CampaignSim s, string id) => BattleFields.ModelOf(s.State, s.Catalog, s.State.Base(id));
        Assert.True(Of(sim, "andersen") == ("nato_small_airbase", "Default") && Of(sim, "yelizovo") == ("wp_large_pvo_airbase", "Default"),
                    $"the test campaign's own ({Of(sim, "andersen")}, {Of(sim, "yelizovo")})");
        double andersen = BattleFields.HeadingOf(sim.State.Base("andersen"), "nato_small_airbase"), yelizovo = BattleFields.HeadingOf(sim.State.Base("yelizovo"), "wp_large_pvo_airbase");
        Assert.True(Math.Abs(andersen - 64) < 1e-9 && Math.Abs(yelizovo - 65) < 1e-9 && BattleFields.HeadingOf(sim.State.Base("misawa"), "airfield_small_1") == 0,
                    $"the runway's bearing less the unit's turn ({andersen}, {yelizovo})");

        var (own, plan, _, _) = World(edit: c =>
        {
            c.Base("sokol").field = new FieldDefinition { unit = "wp_airbase_3" };
            c.Base("misawa").field = new FieldDefinition { unit = "wp_large_pvo_airbase", heading = 30 };
        });
        Assert.True(Of(own, "sokol") == ("wp_airbase_3", "Default"), $"the fighter field where only fighters are ({Of(own, "sokol")})");
        own.State.Squadrons.First(s => s.BaseId == "sokol").Airframes.Add(new Airframe { Id = own.State.NextId(), UnitIni = "wp_tu-16k" });
        Assert.True(Of(own, "sokol") == (BattleFields.SovietField, "Default") && FieldDefinition.TakesLarge(BattleFields.SovietField),
                    $"a Badger based there: the large field ({Of(own, "sokol")})");
        own.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa");
        Assert.True(misawa.UnitIni == "wp_large_pvo_airbase" && Math.Abs(misawa.HeadingDeg - 300) < 1e-9, $"in the battle: 30 less 90 ({misawa.HeadingDeg})");
    }

    // (0.23) A fighter field (Misawa as wp_airbase_3 for the test) stands as the one that takes large aircraft when a
    // large one is homed on it in the battle though not based there (a B-52 flight bound for it: before, it found no deck), and when
    // a port's squadron beside it has some (B-52s at Ominato, Misawa its port's field).
    public static void AFieldTakesTheLargeAircraftHomedOnItOrAtItsPort()
    {
        void Edit(CampaignDefinition c)
        {
            c.Base("misawa").field = new FieldDefinition { unit = BattleFields.SovietFighterField };
            c.Base("misawa").port = "ominato";
            c.Base("misawa").colocated = true;
        }
        var (sim, plan, _, _) = World(edit: Edit);
        Assert.True(BattleFields.ModelOf(sim.State, sim.Catalog, sim.State.Base("misawa")).Unit == BattleFields.SovietFighterField, "(fighters only there: the fighter field)");
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        Airframe buff = wing.Airframes.First();
        buff.Status = AirframeStatus.Airborne;
        var bound = new Flight { Id = sim.State.NextId(), Name = "Buff 1", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = buff.UnitIni, LoadoutName = "StrikeHeavy",
                                 Position = Point, SpeedKnots = 450, MaxFuelNm = 4000, FuelNm = 3000, Returning = true, LandingBaseId = "misawa" };
        bound.Airframes.Add(buff);
        sim.State.Flights.Add(bound);
        plan.Units.Add(new BattleUnit { Tag = "buff", SideId = "blue", UnitIni = buff.UnitIni, Kind = BattleUnitKind.Aircraft, Position = Point, Flight = bound, Airframe = buff,
                                        Squadron = wing, GroupName = bound.Name, GroupId = bound.Id });
        sim.Battles.PlaceFields(plan);
        Assert.True(FieldOf(plan, "misawa").UnitIni == BattleFields.SovietField && plan.Units.Single(u => u.Tag == "buff").HomeTag == FieldOf(plan, "misawa").Tag,
                    $"a B-52 homed on it: the field that takes it ({FieldOf(plan, "misawa").UnitIni})");
        wing.BaseId = "ominato";
        Assert.True(BattleFields.ModelOf(sim.State, sim.Catalog, sim.State.Base("misawa")).Unit == BattleFields.SovietField, "B-52s based at its port: the same");
    }

    // (0.23: allied aircraft rearm during the battle as in the normal game, the maintenance done exiting the
    // battle) Each field parks its holder's Ready aircraft there, by type (BattleUnit.ParkedIds): Misawa the F-4Es of 432nd TFW
    // flying no sortie and not in maintenance (9: 2 sortie, 1 in maintenance), Chitose its 12 F-4EJs (Eagle 1's own, in the air, are
    // not), Knevichi the Backfires its sorties left. Within its airbase's 48 less the aircraft homed on it, the biggest squadron
    // first: 40 F-15Cs based at Misawa besides go first, then 6 F-4Es (48, less the 2 sorties homed there).
    public static void AFieldParksItsReadyAircraftUpToItsCapacity()
    {
        var (sim, plan, _, _) = World();
        Squadron phantoms = sim.State.Squadrons.First(s => s.BaseId == "misawa");
        var flying = new HashSet<Airframe>(plan.Units.Where(u => u.Airframe != null).Select(u => u.Airframe));
        Airframe resting = phantoms.Airframes.First(a => a.Status == AirframeStatus.Ready && !flying.Contains(a));
        resting.Status = AirframeStatus.Maintenance;
        sim.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa"), chitose = FieldOf(plan, "chitose"), knevichi = FieldOf(plan, "knevichi");
        List<int> parked = misawa.ParkedIds.TryGetValue("usaf_f-4e", out List<int> ids) ? ids : new List<int>();
        Assert.True(misawa.ParkedIds.Count == 1 && parked.Count == 9 && parked.Distinct().Count() == 9
                    && parked.All(id => phantoms.Airframes.Any(a => a.Id == id && a.Status == AirframeStatus.Ready && !flying.Contains(a))) && !parked.Contains(resting.Id),
                    $"Misawa: its 9 F-4Es ready and flying no sortie ({string.Join(", ", misawa.ParkedIds.Select(p => $"{p.Value.Count} {p.Key}"))})");
        Assert.True(chitose.ParkedIds.Count == 1 && chitose.ParkedIds["jasdf_f-4ej"].Count == 12, $"Chitose: its 12 F-4EJs ({string.Join(", ", chitose.ParkedIds.Select(p => $"{p.Value.Count} {p.Key}"))})");
        int sortied = plan.Units.Count(u => u.Squadron?.BaseId == "knevichi" && u.Flight == null);
        Assert.True(knevichi.ParkedIds.Values.Sum(v => v.Count) == 12 - sortied && sortied > 0, $"Knevichi: the Backfires its {sortied} sorties left");

        (sim, plan, _, _) = World();
        var eagles = new Squadron { Id = sim.State.NextId(), Name = "Eagles", SideId = "blue", BaseId = "misawa" };
        for (int i = 0; i < 40; i++)
            eagles.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_f-15c", Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(eagles);
        sim.Battles.PlaceFields(plan);
        misawa = FieldOf(plan, "misawa");
        // (A field of the player's: its limit of 32, FieldLimits.InBattle.)
        Assert.True(plan.Units.Count(u => u.HomeTag == misawa.Tag) == 2 && misawa.ParkedIds["usaf_f-15c"].Count == 30 && !misawa.ParkedIds.ContainsKey("usaf_f-4e"),
                    $"within its limit of 32 less the 2 homed there, the biggest squadron first ({string.Join(", ", misawa.ParkedIds.Select(p => $"{p.Value.Count} {p.Key}"))})");
    }

    // (0.23) A deck's own aircraft read back as a carrier's wing (DeckTally.Losses; a field's parked ones the same): what it came in
    // with less what it has; a surplus of the type on another deck of the same side (one diverted there) credited to the one short of
    // it; never fewer than seen destroyed; the other side's surplus nothing to it.
    public static void ADecksLossesAreWhatItCameWithLessWhatItHas()
    {
        var tallies = new List<DeckTally>
        {
            new DeckTally { HostTag = "misawa", SideId = "blue", Type = "usaf_f-4e", Came = 10, Have = 7 },
            new DeckTally { HostTag = "chitose", SideId = "blue", Type = "usaf_f-4e", Came = 5, Have = 6 },
            new DeckTally { HostTag = "knevichi", SideId = "red", Type = "usaf_f-4e", Came = 0, Have = 3 },
            new DeckTally { HostTag = "knevichi", SideId = "red", Type = "wp_tu-22m2", Came = 12, Have = 12, Seen = 1 },
        };
        List<(string SideId, string HostTag, string UnitIni)> lost = DeckTally.Losses(tallies);
        Assert.True(lost.Count(l => l == ("blue", "misawa", "usaf_f-4e")) == 2 && !lost.Any(l => l.HostTag == "chitose"),
                    $"Misawa short 3, one at Chitose credited ({string.Join(", ", lost)})");
        Assert.True(lost.Count(l => l == ("red", "knevichi", "wp_tu-22m2")) == 1 && lost.Count == 3, $"one seen destroyed counts ({string.Join(", ", lost)})");
        // ((Audit L31) One surplus aircraft credited once: three decks, Chitose one over, Misawa and Komatsu one short each, none seen lost:
        // one lost, not none.)
        lost = DeckTally.Losses(new List<DeckTally>
        {
            new DeckTally { HostTag = "misawa", SideId = "blue", Type = "usaf_f-4e", Came = 4, Have = 3 },
            new DeckTally { HostTag = "komatsu", SideId = "blue", Type = "usaf_f-4e", Came = 4, Have = 3 },
            new DeckTally { HostTag = "chitose", SideId = "blue", Type = "usaf_f-4e", Came = 4, Have = 5 },
        });
        Assert.True(lost.Count == 1, $"the surplus spent once: {lost.Count} lost ({string.Join(", ", lost)})");
    }

    // (Audit L29) A flight's weapon left dealt to its aircraft by their place: the shares add up to what it has, the first ones one more.
    public static void AFlightsWeaponsAreDealtNotRoundedUp()
    {
        Assert.True(Enumerable.Range(0, 4).Sum(i => WeaponExchange.FlightShare(1, 4, i)) == 1 && WeaponExchange.FlightShare(1, 4, 0) == 1, "4 aircraft, 1 left: one has it");
        Assert.True(Enumerable.Range(0, 4).Select(i => WeaponExchange.FlightShare(6, 4, i)).SequenceEqual(new[] { 2, 2, 1, 1 }), "6 among 4: 2, 2, 1, 1");
        Assert.True(WeaponExchange.FlightShare(6, 4, -1) == 1 && WeaponExchange.FlightShare(0, 4, 0) == 0, "not in the flight: the least share; none left: none");
    }

    // (End to end, Battles.ApplyLosses.) Ripper 1 of 4 F/A-18s (4 Sparrows each, 16) with 8 left, one lost: it takes
    // down its share (2), 6 left (before, a full loadout: 4). The one lost having fired its 2 and another 1: its share once (what it fired is
    // in it), the other's 1: 5 left.
    public static void AnAircraftLostTakesDownItsShareOnce()
    {
        int Left(int lostFired, int otherFired)
        {
            var (sim, _, ripper, _) = World();
            Squadron squadron = sim.State.Squadrons.First(s => s.Id == ripper.SquadronId);
            for (int i = 0; i < 2; i++)
            {
                var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = ripper.UnitIni, Status = AirframeStatus.Airborne };
                squadron.Airframes.Add(airframe);
                ripper.Airframes.Add(airframe);
            }
            ripper.Weapons["aam"] = 8;
            var engagement = new Engagement { Id = sim.State.NextId(), Point = Point, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            var deployment = new Deployment();
            deployment.Flights.Add(ripper);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            List<BattleUnit> rippers = plan.Units.Where(u => u.Flight == ripper).ToList();
            Assert.True(rippers.Count == 4, $"(4 in the battle: {rippers.Count})");
            var fired = new Dictionary<string, Dictionary<string, int>>
            {
                [rippers[3].Tag] = new Dictionary<string, int> { ["aam"] = lostFired },
                [rippers[0].Tag] = new Dictionary<string, int> { ["aam"] = otherFired },
            };
            sim.Battles.Apply(plan, new HashSet<string> { rippers[3].Tag }, 1, fired);
            Assert.True(sim.State.Flights.Contains(ripper) && ripper.Airframes.Count == 3, $"(3 fly on: {ripper.Airframes.Count})");
            return ripper.Weapons["aam"];
        }
        int none = Left(0, 0);
        Assert.True(none == 6, $"8 of 16 left, one lost having fired none: 6 left ({none})");
        int firing = Left(2, 1);
        Assert.True(firing == 5, $"the one lost having fired its 2, another 1: 5 left ({firing})");
    }

    // ((1.0.1 d2-parked) (a) The share over the whole field: ten groups of one at 12 % lose one between them (each alone would
    // round to none), twelve of a type at 12 % one, never all (a share under one half: one of one none, two of two one at 40 %). (b) A battle after
    // a map strike in the same window takes only the remainder: a full strike's window destroyed already, a destroyed field nothing more; a 500
    // strike's, then a half-damaged field (the window at 1000), what brings it from 7 % to 12 %; alone, as before.)
    public static void AHitsShareIsTheFieldsAndTheWindows()
    {
        var spread = new BattleFields.ParkedHitTally(BaseStrikes.ParkedShare(BaseStrikes.FullPower));
        Assert.True(Enumerable.Range(0, 10).Sum(_ => spread.Take(1)) == 1 && spread.Lost == 1, "ten groups of one: one between them");
        Assert.True(new BattleFields.ParkedHitTally(BaseStrikes.ParkedShare(BaseStrikes.FullPower)).Take(12) == 1, "twelve of a type: one");
        Assert.True(new BattleFields.ParkedHitTally(0.4).Take(1) == 0 && new BattleFields.ParkedHitTally(0.4).Take(2) == 1, "never all");

        var (sim, _, _, _) = World();
        BaseDefinition knevichi = sim.State.Base("knevichi");
        double full = BaseStrikes.ParkedShare(BaseStrikes.FullPower), half = BaseStrikes.ParkedShare(500);
        Assert.True(Math.Abs(BattleFields.ParkedWindowShare(sim.State, knevichi, true, 0) - full) < 1e-12, "alone in its window: a full strike's share");
        (sim, _, _, _) = World();
        BaseStrikeWindow window = BaseStrikes.Window(sim.State, knevichi);
        window.Strikes = 1;
        window.Weight = BaseStrikes.FullPower;
        window.Killed = full;
        Assert.True(BattleFields.ParkedWindowShare(sim.State, knevichi, true, 0) == 0, "after a full strike: a destroyed field nothing more");
        (sim, _, _, _) = World();
        window = BaseStrikes.Window(sim.State, knevichi);
        window.Strikes = 1;
        window.Weight = 500;
        window.Killed = half;
        double rest = BattleFields.ParkedWindowShare(sim.State, knevichi, false, 0.5);
        Assert.True(Math.Abs(rest - (1 - (1 - full) / (1 - half))) < 1e-12 && Math.Abs(window.Killed - full) < 1e-12 && rest < full,
                    $"after a 500 strike, half damaged: {100 * rest:0.0} % more, the window at {100 * window.Killed:0.0} %");
    }

    // (0.23: the maintenance done exiting the battle) After the battle a field's parked aircraft read lost (by its tag, among
    // the wings' losses) come off its squadron, valued on the report "(parked at Misawa AB)" and counted on the battle's line; as many
    // as flew of the rest (4 launched, one of them landed back and launched again, 2 lost: 1) go to maintenance for their loadout's cool-down; what the launches took is drawn from
    // the base's stocks (6 t of fuel each, with the 2 sorties' 12 t). The enemy's Knevichi destroyed: every aircraft parked there and
    // its airframe in maintenance lost with it, told; its sorties, flying, settled as before (one of them in maintenance not lost with it).
    public static void AFieldsParkedAircraftAreSettledAfterTheBattle()
    {
        var (sim, plan, _, _) = World();
        sim.Battles.PlaceFields(plan);
        BattleUnit misawa = FieldOf(plan, "misawa");
        Squadron phantoms = sim.State.Squadrons.First(s => s.BaseId == "misawa");
        List<int> parked = misawa.ParkedIds["usaf_f-4e"].ToList();
        var use = new FieldUse();
        for (int i = 0; i < 3; i++)
            use.Sortie(sim.Catalog, "usaf_f-4e", "AirToAir");
        use.Sortie(sim.Catalog, "usaf_f-4e", "AirToAir", again: true);
        double fuel = sim.State.StockOf("misawa").JetFuelT;
        int messages = sim.State.Messages.Count;
        sim.Battles.Apply(plan, new HashSet<string>(), 1, airWingLost: new List<(string, string, string)> { ("blue", misawa.Tag, "usaf_f-4e"), ("blue", misawa.Tag, "usaf_f-4e") },
                          fieldUsed: new Dictionary<string, FieldUse> { [misawa.Tag] = use });
        List<Airframe> left = phantoms.Airframes.Where(a => parked.Contains(a.Id)).ToList();
        List<Airframe> resting = left.Where(a => a.Status == AirframeStatus.Maintenance).ToList();
        Assert.True(left.Count == 8 && resting.Count == 1 && Math.Abs((resting[0].Until - sim.State.Now).TotalMinutes - 120) < 1e-6,
                    $"2 lost, 1 of the 3 that flew (4 launches) in maintenance for 2 h ({left.Count} left, {resting.Count} in maintenance)");
        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.Player.Lost.Count(l => l == "usaf_f-4e (parked at Misawa AB)") == 2 && report.Player.ValueLost > 0,
                    $"on the report: {string.Join(", ", report.Player.Lost)}");
        Assert.True(sim.State.Messages.Skip(messages).Any(m => m.Text.Contains("ours 0 ships and 2 aircraft lost")), "counted on the battle's line");
        Assert.True(Math.Abs(fuel - sim.State.StockOf("misawa").JetFuelT - 36) < 1e-6, $"the launches drawn from the stock ({fuel - sim.State.StockOf("misawa").JetFuelT:0.#} t)");

        (sim, plan, _, _) = World();
        Squadron backfires = sim.State.Squadrons.First(s => s.BaseId == "knevichi");
        sim.Battles.PlaceFields(plan);
        BattleUnit knevichi = FieldOf(plan, "knevichi");
        var down = new Airframe { Id = sim.State.NextId(), UnitIni = "wp_tu-22m2", Status = AirframeStatus.Maintenance, Until = sim.State.Now.AddHours(1) };
        backfires.Airframes.Add(down);
        int aboard = knevichi.ParkedIds.Values.Sum(v => v.Count);
        List<Airframe> sorties = plan.Units.Where(u => u.Squadron == backfires && u.Airframe != null).Select(u => u.Airframe).ToList();
        sorties[0].Status = AirframeStatus.Maintenance;
        // ((1.0.1 d2-parked) Destroyed: a full-weight strike's share of its parked aircraft (about 12 %), rounded, never all; the one in
        // maintenance (12 % of 1) stays. It lost every one before.)
        Assert.True(knevichi.ParkedIds.Keys.SequenceEqual(new[] { "wp_tu-22m2" }) && aboard >= 5, $"(its parked Backfires, enough for one lost: {aboard})");
        int hit = BattleFields.HitLost(BattleFields.ParkedHit(true, 0), aboard);
        int before = backfires.Airframes.Count;
        sim.Battles.Apply(plan, new HashSet<string> { knevichi.Tag }, 1);
        Assert.True(hit >= 1 && hit < aboard && backfires.Airframes.Count == before - hit && sorties.All(backfires.Airframes.Contains) && backfires.Airframes.Contains(down),
                    $"Knevichi destroyed: {hit} of its {aboard} parked lost, not the one in maintenance nor its {sorties.Count} sorties ({backfires.Airframes.Count} of {before} left)");
        report = sim.State.Reports.Last();
        Assert.True(report.Sides["red"].Lost.Count(l => l == "wp_tu-22m2 (parked at Knevichi AB)") == hit
                    && report.AfterBattle.Contains($"Knevichi AB (the enemy's) was destroyed in the battle: its runway out for 48 h, {hit} aircraft aboard lost with it."),
                    $"on the report: {string.Join(" / ", report.AfterBattle)}; {string.Join(", ", report.Sides["red"].Lost)}");
        Assert.True(Math.Abs(sim.State.StrikesTaken["knevichi"].Killed - BattleFields.ParkedHit(true, 0)) < 1e-9, "its window counts that share, as a strike's");

        // Hit, not destroyed: half its damage points, the share of a 500 strike (about 7 %) of what is parked.
        (sim, plan, _, _) = World();
        backfires = sim.State.Squadrons.First(s => s.BaseId == "knevichi");
        sim.Battles.PlaceFields(plan);
        knevichi = FieldOf(plan, "knevichi");
        aboard = knevichi.ParkedIds.Values.Sum(v => v.Count);
        hit = BattleFields.HitLost(BaseStrikes.ParkedShare(500), aboard);
        before = backfires.Airframes.Count;
        sim.Battles.Apply(plan, new HashSet<string>(), 1, damage: new Dictionary<string, double> { [knevichi.Tag] = 0.5 });
        Assert.True(Math.Abs(BattleFields.ParkedHit(false, 0.5) - BaseStrikes.ParkedShare(500)) < 1e-12 && backfires.Airframes.Count == before - hit,
                    $"half damaged: {hit} of {aboard} parked lost ({backfires.Airframes.Count} of {before} left)");
    }

    // The Guide says it: fields of both sides within 300 nm in the battle, landing there, a destroyed field's aircraft lost, runway
    // hours, fields keeping no battle going, and the game's 30x cap while a field launches or lands aircraft; (0.23, the game side)
    // fields known to the other side, a diversion to one told, a field the player sends a flight to kept; out of its
    // reach and not short, home; an aircraft launched again carrying on what it has; the defences off the runway, a field on its own
    // ground.
    public static void TheGuideStatesAirfieldsInBattles()
    {
        // ((The Guide's rewrite) The Encyclopedia's Airfields in a battle, short: each field's model and runway, a relaunch's loadout
        // and the maintenance after the battle were cut as detail; "the enemy's stay parked" no longer holds, its fields launch.)
        string guide = GuideText.All();
        // A flight short of fuel for its own field lands at a field of its side in the battle: Flights home.
        Assert.True(guide.Contains("diverts to a field of its side in the battle, and you are told"), "the diversion to a field in the battle");
        // ((1.0.4 contact rings, S4) "fields within 250 nm (was 300)".)
        Assert.True(guide.Contains("Airfields stand only in a played battle: every field of either side within 250 nm of the contact"), "fields in the battle");
        // ((1.0.1 d2-parked, option 3) A strike's share of the parked aircraft, never all of them.)
        Assert.True(guide.Contains("destroyed, for 48 hours. Hit or destroyed, it loses the share of its parked aircraft a strike of that weight would, about ")
                    && guide.Contains("BattleFields.ParkedHit(true, 1)))} % destroyed, never all of them") && Math.Round(100 * BattleFields.ParkedHit(true, 1)) == 12, "a destroyed field");
        Assert.True(guide.Contains("The game caps time compression at 30x while one launches or lands aircraft"), "the 30x cap");
        Assert.True(guide.Contains("Fields never keep a battle going"), "no battle held");
        Assert.True(guide.Contains("Their side's ready aircraft are parked on them, 48 to 96 by size") && guide.Contains("their base's defences stand round them"),
                    "the parked aircraft, the defences off the runway");
        // ((Review TACTICAL-7) Helicopters and VTOL types still launch from it.)
        Assert.True(guide.Contains("A field whose runway is out launches only helicopters and VTOL types, either side") && guide.Contains("The enemy's fields launch their parked aircraft"),
                    "a cratered field; the enemy's fields launch");
    }

    // (1.0.1 d2-loadouts; HSTVL: "F-5s with AA at a task force") A field's air-to-air sortie heads for the nearest of our aircraft; with none
    // of ours in the air it holds over its own field, never at our ships (into their SAMs); an anti-ship sortie still goes for our nearest ship.
    public static void AnAirToAirSortieWithNoAircraftToChaseHoldsOverItsField()
    {
        var field = new GeoPoint(35, 135);
        var ship = new BattleUnit { Tag = "ff", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(field, 90, 80) };
        var ours = new List<BattleUnit> { ship };
        GeoPoint contact = GeoPoint.Offset(field, 90, 70);
        Assert.True(GeoPoint.DistanceNm(Battles.SortieWaypoint(ours, field, air: true, contact), field) < 0.01, "air-to-air, none of ours in the air: over its own field");
        Assert.True(GeoPoint.DistanceNm(Battles.SortieWaypoint(ours, field, air: false, contact), ship.Position) < 0.01, "anti-ship: at our nearest ship");
        var hornet = new BattleUnit { Tag = "f18", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(field, 0, 40) };
        ours.Add(hornet);
        Assert.True(GeoPoint.DistanceNm(Battles.SortieWaypoint(ours, field, air: true, contact), hornet.Position) < 0.01, "with one of ours in the air: at it");
    }

    // (1.0.1 d2-loadouts: a fighter sortie must not just sit over its own base) Air-to-air sorties with none of our
    // aircraft to chase: one escorts the strike starting 5 nm from its field, in its formation, at its waypoint; a Backfire raid 200 nm
    // off is never joined; one whose fuel's third doesn't reach even the near strike (FullFuelNm 9: 3 nm) patrols a station instead.
    public static void AnIdleFighterSortieEscortsItsSidesStrike()
    {
        var field = new GeoPoint(35, 135);
        List<BattleUnit> Sortie(string tag, int group, GeoPoint at, string mission, GeoPoint? waypoint) =>
            Enumerable.Range(0, 2).Select(i => new BattleUnit { Tag = $"{tag}{i}", GroupName = tag, GroupId = group, Kind = BattleUnitKind.Aircraft, Position = at, MissionType = mission, Waypoint = waypoint }).ToList();
        GeoPoint targetA = GeoPoint.Offset(field, 90, 150), targetB = GeoPoint.Offset(field, 120, 160);
        List<BattleUnit> strikeA = Sortie("Badgers", 1, GeoPoint.Offset(field, 0, 5), "AntiShip", targetA), strikeB = Sortie("Backfires", 2, GeoPoint.Offset(field, 0, 200), "AntiShip", targetB);
        List<BattleUnit> f1 = Sortie("Flankers", 3, field, "AntiAir", field), f2 = Sortie("Fishbeds", 4, field, "AntiAir", field);
        f2.ForEach(u => u.FullFuelNm = 9);
        var known = new Battles.KnownOurs();
        known.Threats.Add(GeoPoint.Offset(field, 90, 160));
        var notes = new List<string>();
        Battles.PlaceFighters(new List<List<BattleUnit>> { f1, f2 }, new List<BattleUnit>(), strikeA.Concat(strikeB).Concat(f1).Concat(f2).ToList(), known, targetA, notes);
        Assert.True(f1.All(u => u.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, targetA) < 0.01 && u.Loop == null && u.EscortOf == 1),
                    $"with the strike starting near its field, in its formation ({string.Join("; ", notes)})");
        Assert.True(f2.All(u => u.EscortOf == null && u.Loop?.Count == 4), $"too short of fuel to join it: a station, never the Backfires 200 nm off ({string.Join("; ", notes)})");
        Assert.True(notes.Count == 2 && notes[0].Contains("escorts Badgers"), $"told ({string.Join("; ", notes)})");

        // ((Fighters fly with allied bombers to protect them) The mission's aircraft formations: each strike's own aircraft first (its
        // leader leads), its escorts after them in it, set round that leader as the battle starts; the escorts no formation of their own.
        // A lone striker gets one with its escort; an escort whose strike isn't there flies as its own sortie.)
        var lone = new BattleUnit { Tag = "lone", GroupId = 5, Kind = BattleUnitKind.Aircraft, Position = field, MissionType = "AntiShip", Waypoint = targetA };
        List<BattleUnit> f3 = Sortie("Farmers", 6, field, "AntiAir", targetA), orphan = Sortie("Fitters", 7, field, "AntiAir", targetA);
        f3.ForEach(u => u.EscortOf = 5);
        orphan.ForEach(u => u.EscortOf = 99);
        List<BattleUnit> written = strikeA.Concat(f1).Concat(strikeB).Concat(f2).Concat(new[] { lone }).Concat(f3).Concat(orphan).ToList();
        List<List<int>> formations = DynamicCampaignMod.Game.Battle.MissionWriter.AircraftFormations(written);
        string Names(List<int> g) => string.Join(",", g.Select(i => written[i].Tag));
        Assert.True(formations.Count == 5 && Names(formations[0]) == "Badgers0,Badgers1,Flankers0,Flankers1" && Names(formations[1]) == "Backfires0,Backfires1"
                    && Names(formations[2]) == "Fishbeds0,Fishbeds1" && Names(formations[3]) == "lone,Farmers0,Farmers1" && Names(formations[4]) == "Fitters0,Fitters1",
                    $"the escorts in their strikes' formations, after them ({string.Join(" / ", formations.Select(Names))})");
    }

    // (1.0.1 d2-loadouts) No strike of its side near: each idle fighter sortie patrols a station on the
    // threat axis toward our nearest unit its side knows, outside our known SAMs: a ship 150 nm off (SAMs 25 nm): 40 nm out on the axis,
    // the next turned 30 degrees one way, then the other, each a box flown round and round (BattleUnit.Loop, no way before it). With no
    // SAM known 50 nm off: its edge toward it 0.6 of the way (centre 24 nm out). A ship 30 nm off, and one 15 nm off, with 25 nm SAMs: no
    // room on the axis outside them (+10 nm), so abeam of the field 35 nm out, every corner outside the SAMs, never over the field.
    public static void AnIdleFighterSortiePatrolsAStationOnTheThreatAxis()
    {
        var field = new GeoPoint(35, 135);
        GeoPoint Centre(List<GeoPoint> box) => GeoPoint.Offset(box[0], GeoPoint.BearingDeg(box[0], box[2]), GeoPoint.DistanceNm(box[0], box[2]) / 2);
        double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
        GeoPoint far = GeoPoint.Offset(field, 90, 150);
        var known = new Battles.KnownOurs();
        known.Threats.Add(far);
        known.Sams.Add((far, 25));
        List<List<BattleUnit>> idle = Enumerable.Range(0, 3)
            .Select(k => new List<BattleUnit> { new BattleUnit { Tag = $"mig{k}", GroupId = 10 + k, Kind = BattleUnitKind.Aircraft, Position = field, MissionType = "AntiAir", Waypoint = field } })
            .ToList();
        var notes = new List<string>();
        Battles.PlaceFighters(idle, new List<BattleUnit>(), idle.SelectMany(s => s).ToList(), known, far, notes);
        BattleUnit first = idle[0][0], second = idle[1][0], third = idle[2][0];
        Assert.True(first.Loop?.Count == 4 && first.Path?.Count == 0 && Math.Abs(GeoPoint.DistanceNm(field, Centre(first.Loop)) - Battles.CapStationNm) < 0.5
                    && Off(GeoPoint.BearingDeg(field, Centre(first.Loop)), 90) < 1, $"40 nm out toward the ship, a box ({string.Join("; ", notes)})");
        Assert.True(Off(GeoPoint.BearingDeg(field, Centre(second.Loop)), 120) < 1 && Off(GeoPoint.BearingDeg(field, Centre(third.Loop)), 60) < 1,
                    $"the next ones spread 30 degrees either side ({string.Join("; ", notes)})");

        GeoPoint near = GeoPoint.Offset(field, 90, 50);
        List<GeoPoint> open = Battles.CapStation(field, near, new List<(GeoPoint, double)>(), 0);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(field, Centre(open)) - 24) < 0.5 && open.All(p => GeoPoint.DistanceNm(p, near) >= 20 - 0.5),
                    $"no SAM known 50 nm off: 24 nm out, its edge 20 nm short of it ({GeoPoint.DistanceNm(field, Centre(open)):0.0})");
        foreach (double nm in new double[] { 30, 15 })
        {
            GeoPoint ship = GeoPoint.Offset(field, 90, nm);
            List<GeoPoint> box = Battles.CapStation(field, ship, new List<(GeoPoint, double)> { (ship, 25) }, 0);
            GeoPoint centre = Centre(box);
            Assert.True(GeoPoint.DistanceNm(centre, ship) >= 25 + DynamicCampaignMod.Core.BattleAI.AirCommander.CapSamMarginNm - 0.01 && box.All(p => GeoPoint.DistanceNm(p, ship) > 25)
                        && Math.Abs(GeoPoint.DistanceNm(field, centre) - Battles.CapFallbackNm) < 0.5 && Off(GeoPoint.BearingDeg(field, centre), 90) > 60,
                        $"a ship {nm:0} nm off with 25 nm SAMs: abeam, 35 nm out, outside them ({GeoPoint.DistanceNm(centre, ship):0} nm from it, bearing {GeoPoint.BearingDeg(field, centre):000})");
        }

        // (Never a box over the field: a ship 25 nm off with no SAM known leaves its axis no room 2 x 6 nm out (0.6 of the
        // way less 6 nm: 9 nm): abeam. A ring reaching over the field's front and sides (55 nm round a ship 25 nm off): behind it, stepped out
        // to the first clear point (41 nm, 2 nm a step from 35: 66 nm from the ship, 65 needed); with its fuel's third only 36 nm, the farthest point behind, still inside
        // (the note says so: PlaceFighters).)
        List<GeoPoint> close = Battles.CapStation(field, GeoPoint.Offset(field, 90, 25), new List<(GeoPoint, double)>(), 0);
        Assert.True(GeoPoint.DistanceNm(field, Centre(close)) >= 2 * Battles.CapLegNm - 0.01 && Off(GeoPoint.BearingDeg(field, Centre(close)), 90) > 60,
                    $"a ship 25 nm off, no SAM known: abeam, the box not over the field ({GeoPoint.DistanceNm(field, Centre(close)):0.0} nm, {GeoPoint.BearingDeg(field, Centre(close)):000})");
        GeoPoint big = GeoPoint.Offset(field, 90, 25);
        var ring = new List<(GeoPoint, double)> { (big, 55) };
        List<GeoPoint> behind = Battles.CapStation(field, big, ring, 0);
        Assert.True(Off(GeoPoint.BearingDeg(field, Centre(behind)), 270) < 1 && Math.Abs(GeoPoint.DistanceNm(field, Centre(behind)) - 41) < 0.5,
                    $"behind the field, stepped out to clear the ring ({GeoPoint.DistanceNm(field, Centre(behind)):0.0} nm, {GeoPoint.BearingDeg(field, Centre(behind)):000})");
        List<GeoPoint> shortOf = Battles.CapStation(field, big, ring, 0, farthestNm: 36);
        Assert.True(Off(GeoPoint.BearingDeg(field, Centre(shortOf)), 270) < 1 && Math.Abs(GeoPoint.DistanceNm(field, Centre(shortOf)) - 35) < 0.5,
                    $"its fuel's third short of it: the farthest it may go behind ({GeoPoint.DistanceNm(field, Centre(shortOf)):0.0} nm)");
        var inside = new Battles.KnownOurs();
        inside.Threats.Add(big);
        inside.Sams.Add((big, 55));
        var shortFighter = new List<BattleUnit> { new BattleUnit { Tag = "mig21", GroupId = 30, Kind = BattleUnitKind.Aircraft, Position = field, MissionType = "AntiAir", FullFuelNm = 108 } };
        var told = new List<string>();
        Battles.PlaceFighters(new List<List<BattleUnit>> { shortFighter }, new List<BattleUnit>(), shortFighter, inside, big, told);
        Assert.True(told.Single().Contains("as far from our known SAMs as it can reach"), $"told honestly ({told.Single()})");
    }

    // (1.0.1 d2-loadouts: F-5s with AA sent at a task force) A fighter sortie whose aircraft of ours to go for is a helicopter
    // over our ships (inside their known SAMs + 10 nm) patrols a station outside them on that axis instead; one going for an aircraft of
    // ours well clear of them heads for it as before.
    public static void AFighterSortieKeepsOutOfOurShipsSamsAfterAHelicopter()
    {
        var field = new GeoPoint(35, 135);
        GeoPoint ships = GeoPoint.Offset(field, 90, 80);
        var known = new Battles.KnownOurs();
        known.Threats.Add(ships);
        known.Sams.Add((ships, 25));
        var helo = new BattleUnit { Tag = "sh60", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(ships, 0, 5) };
        // (An Orion beyond the ships: the way to it crosses their SAMs; one to the north: clear.)
        var farOrion = new BattleUnit { Tag = "p3far", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(field, 90, 130) };
        var orion = new BattleUnit { Tag = "p3", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(field, 0, 100) };
        List<BattleUnit> Sortie(string tag) => new List<BattleUnit> { new BattleUnit { Tag = tag, GroupId = 1, Kind = BattleUnitKind.Aircraft, Position = field, MissionType = "AntiAir" } };
        bool Outside(List<BattleUnit> s) =>
            s[0].Loop?.Count == 4 && s[0].Loop.All(p => GeoPoint.DistanceNm(p, ships) > 25)
            && !known.InsideSams(GeoPoint.Offset(s[0].Loop[0], GeoPoint.BearingDeg(s[0].Loop[0], s[0].Loop[2]), GeoPoint.DistanceNm(s[0].Loop[0], s[0].Loop[2]) / 2));
        var notes = new List<string>();
        List<BattleUnit> f5s = Sortie("f5a");
        Battles.PlaceFighters(new List<List<BattleUnit>> { f5s }, new List<BattleUnit> { helo }, f5s, known, ships, notes);
        Assert.True(Outside(f5s), $"only a helicopter over our ships: a station outside their SAMs ({string.Join("; ", notes)})");
        List<BattleUnit> beyond = Sortie("f5b");
        Battles.PlaceFighters(new List<List<BattleUnit>> { beyond }, new List<BattleUnit> { helo, farOrion }, beyond, known, ships, notes);
        Assert.True(Outside(beyond), $"an Orion beyond the ships, the way to it through their SAMs: still a station ({string.Join("; ", notes)})");
        List<BattleUnit> mig = Sortie("mig");
        Battles.PlaceFighters(new List<List<BattleUnit>> { mig }, new List<BattleUnit> { helo, orion }, mig, known, ships, notes);
        Assert.True(mig[0].Loop == null && mig[0].Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, orion.Position) < 0.01, "an Orion clear of them to the north: at it, the helicopter nearer or not");
    }
}
