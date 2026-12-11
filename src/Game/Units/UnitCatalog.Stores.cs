using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using SeaPower;

namespace DynamicCampaignMod.Game.Units
{
    // (Custom weapons, CS-rules R1, R2) A ship class's pools and prices a round, read from the game for each of its
    // loadouts (its default one and each named one) as the class is first read (Ship): the slots and weapon systems of ShipStores, the weapons the
    // game's campaign rule allows on each system, their packing, and the game's value of a round and of her air hosting. The rules are Core's
    // (Core/Data/StoreLayout.Pools, Price); this only reads the game.
    // - When: the game fills its UnitMetadataProvider under the load screen before the main menu (BackgroundSceneController.OnStart queues
    //   LoadUnitMetadata; its PointValueCalculator.EnsureValues prices every unit and round at its end, the cache's ammo_prices.csv), so by a
    //   campaign's start it is ready, and Find's EnsureStart is then nothing. Its table of the weapons each launcher takes is made on its first
    //   use (BuildLauncherCompatibleAmmo: every unit file's weapon systems and every ammunition file, all read already and cached by the game):
    //   once a session, inside the first class read, timed apart in the log line (StoresLine). Nothing is forced earlier.
    // - Guarded: each game call in a method of its own (NoInlining: one an update took away fails at its call), each failure caught, told once
    //   (WarnOnce) and given its fallback: no extra weapon allowed, a round's value by its supply class, no air hosting. A class whose pools can't
    //   be made at all keeps none (priced and refitted as before custom weapons).
    // - Cost: once per class and session (the catalogue keeps its specs; SetWeaponsYear makes them again), nothing per frame or hour.
    internal sealed partial class UnitCatalog
    {
        // The work's time and what it made, this catalogue's (StoresLine), and the game's launcher table's first build, this session's.
        private long _storesTicks;
        private int _storesClasses, _storesPools, _storesShared, _storesHeavy, _storesMoved;
        private readonly List<string> _storesFloored = new List<string>();
        private static long _gameTableMs = -1;

        private void AddPools(ShipSpec spec, string unitIni)
        {
            if (unitIni == null || unitIni.StartsWith("civ_"))
                return;
            long start = Stopwatch.GetTimestamp();
            try
            {
                IniHandler ini = OpenShip(unitIni);
                if (ini == null)
                    return;
                var dated = new List<string>();
                // Its default loadout (the one of the year: ShipStores.Read's null), then each named one; each under its name in Pools.
                var loadouts = new List<(string Key, string Read, string GameName)>
                {
                    (spec.DefaultLoadout, null, Stores(unitIni).Loadout ?? "Default"),
                };
                foreach (ShipLoadout l in spec.Loadouts)
                    if (l.Name != spec.DefaultLoadout)
                        loadouts.Add((l.Name, l.Name, l.Name));
                foreach (var (key, read, gameName) in loadouts)
                {
                    ShipStores stores = Stores(unitIni, read);
                    List<StorePool> pools = StoreLayout.Pools(stores.Systems, stores.Slots, Rules(unitIni, ini, gameName));
                    if (pools.Count > 0)
                        spec.Pools[key] = pools;
                    foreach (StoreSlot slot in stores.Slots)
                        if (slot.Dated != null)
                            dated.AddRange(slot.Dated);
                }
                // ((Custom weapons, prices as the game's, P1) The game's cost of each named loadout over its "Default" one
                // (_taskForceLoadoutCosts: the game prices a loadout at BaseCost + its entry, 0 when unlisted; the campaign's value of a class is
                // its "Default" price, BaseCost + LoadoutCosts["Default"]), her default loadout of the year included; and its split by weapon.
                // Read by the game's names of the loadouts, kept by ours; for a class without pools too (her price is that of her fit).)
                var costs = new Dictionary<string, int>();
                var shares = new Dictionary<string, Dictionary<string, int>>();
                SimpleObjectParameters sop = GameFacts.Has(GameFacts.StoresLoadoutCosts) || GameFacts.Has(GameFacts.StoresCostShares) ? Parameters(unitIni) : null;
                int gameDefault = LoadoutCost(sop, "Default");
                foreach (var (key, _, gameName) in loadouts)
                {
                    costs[key] = LoadoutCost(sop, gameName) - gameDefault;
                    if (CostShares(sop, gameName) is Dictionary<string, int> own)
                        shares[key] = own;
                }
                if (costs.TryGetValue(spec.DefaultLoadout, out int moved) && moved != 0)
                    _storesMoved++;
                if (spec.Pools.Count == 0)
                {
                    spec.LoadoutCost.Clear();
                    foreach (KeyValuePair<string, int> e in costs)
                        if (e.Value != 0)
                            spec.LoadoutCost[e.Key] = e.Value;
                    return;
                }
                bool submarine = IsSubmarine(unitIni);
                if (shares.Count > 0)
                    _storesShared++;
                StoreLayout.Price(spec, new PriceRules
                {
                    Value = RoundValue,
                    Torpedo = ammo => AmmoCategory(ammo) == Core.Data.AmmoCategory.Torpedo,
                    Submarine = submarine,
                    Price = Core.Sim.Scoring.ShipValue(spec),
                    AirHosting = AirHosting(unitIni, submarine),
                    LoadoutCost = costs,
                    Shares = shares,
                    Target = TargetOf,
                    Premium = Premium,
                    Dated = dated,
                });
                _storesClasses++;
                _storesPools += spec.Pools.Values.Sum(p => p.Count);
                // ((Custom weapons, prices as the game's, P7) How common it is that her standard weapons outweigh her price (the empty
                // price's 1-point floor bites: a standard ship costs more than today), or three quarters of it (information only), default loadout.)
                if (Core.Sim.Fits.HasPools(spec, null))
                {
                    double price = Core.Sim.Scoring.ShipValue(spec) + spec.CostOver(null);
                    int standard = Core.Sim.Fits.StandardValue(spec, null);
                    if (standard >= price)
                        _storesFloored.Add(unitIni);
                    if (standard > 0.75 * price)
                        _storesHeavy++;
                }
            }
            catch (Exception e)
            {
                // (A class whose pools can't be made keeps none: today's price and refit.)
                spec.Pools.Clear();
                spec.RoundPrice.Clear();
                spec.LoadoutRoundPrice.Clear();
                spec.LoadoutCost.Clear();
                spec.Premium.Clear();
                WarnOnce("stores:" + unitIni, $"Custom weapons: no magazines or launchers to edit on {unitIni} ({e.GetBaseException().Message}).");
            }
            finally
            {
                _storesTicks += Stopwatch.GetTimestamp() - start;
            }
        }

        // (One line a campaign's start or load: CampaignSession.) What the work cost and made so far.
        // ((Prices as the game's, P7) With the classes whose standard weapons are worth their price or more (the empty price's 1-point floor
        // bites, a standard ship costs more than today), named once in a warning, and those over three quarters of it.)
        public string StoresLine()
        {
            if (_storesFloored.Count > 0)
                WarnOnce("stores-floored", $"Custom weapons: standard weapons worth their price or more, so a standard ship costs more than today: {string.Join(", ", _storesFloored)}.");
            return $"Custom weapons: {_storesClasses} classes with {_storesPools} magazines and launchers to edit ({_storesShared} with the game's cost shares; "
                   + $"standard weapons worth over three quarters of the price in {_storesHeavy}, their price or more in {_storesFloored.Count}; "
                   + $"{_storesMoved} ship classes whose fit of the year costs more or less than the game's \"Default\"), read in {_storesTicks * 1000 / Stopwatch.Frequency} ms"
                   + (_gameTableMs >= 0 ? $" (the game's table of launchers' weapons, made once a session at its first use, took {_gameTableMs} ms)." : ".");
        }

        // The game's answers for one loadout of a class (Core/Data/PoolRules).
        private PoolRules Rules(string unitIni, IniHandler ini, string gameLoadout) => new PoolRules
        {
            Allowed = (system, carried) => Allowed(unitIni, ini, system, gameLoadout, carried),
            Density = Density,
            Value = RoundValue,
            Usable = ammo => !string.IsNullOrWhiteSpace(AmmoName(ammo)) && SupplyClasses.Of(Weapon(ammo)) != SupplyClass.None,
            Countermeasure = ammo => AmmoCategory(ammo) == Core.Data.AmmoCategory.Countermeasure,
            Target = TargetOf,
            SlotLimit = SlotLimit,
            Year = _weaponsYear,
        };

        // (A weapon's target type as the game's slot limits take it (AmmunitionSimpleParameters._targetType); null when unknown.)
        private static string TargetOf(string ammo)
        {
            if (string.IsNullOrEmpty(ammo) || !GameFacts.Has(GameFacts.StoresAllowed))
                return null;
            try
            {
                return GameTarget(ammo);
            }
            catch (Exception e)
            {
                WarnOnce("stores-target", $"Custom weapons: the game's target types not read ({e.GetBaseException().Message}); no slot limits.");
                return null;
            }
        }

        // (A system's slot limit for a target type (the game's GetLauncherTargetSlotLimit, WeaponSystemRecord.MaxSlots_*): -1 none,
        // 0 that type not taken (Core/Data/StoreLayout.AddLimits drops its allowed weapons). Failing: none.)
        private static int SlotLimit(string system, string target)
        {
            if (string.IsNullOrEmpty(system) || string.IsNullOrEmpty(target) || !GameFacts.Has(GameFacts.StoresAllowed))
                return -1;
            try
            {
                return GameSlotLimit(system, target);
            }
            catch (Exception e)
            {
                WarnOnce("stores-slots", $"Custom weapons: the game's launcher slot limits not read ({e.GetBaseException().Message}); none applied.");
                return -1;
            }
        }

        // (R1) The weapons the game's campaign rule allows on `system` (fits the launcher, in service by the campaign's year now or already aboard,
        // the class's AllowedAmmunition list where it has one, data-link weapons only with the radar for them). Its slot limits: SlotLimit. Failing:
        // none.
        private List<string> Allowed(string unitIni, IniHandler ini, string system, string loadout, IReadOnlyCollection<string> carried)
        {
            if (string.IsNullOrEmpty(system) || !GameFacts.Has(GameFacts.StoresAllowed))
                return new List<string>();
            try
            {
                long start = _gameTableMs < 0 ? Stopwatch.GetTimestamp() : 0;
                List<string> allowed = GameAllowed(system, ini, loadout, _weaponsYear, carried.ToList());
                if (_gameTableMs < 0)
                    _gameTableMs = (Stopwatch.GetTimestamp() - start) * 1000 / Stopwatch.Frequency;
                // ((1.0.1 1972 anachronisms) Never one the campaign holds back before its year (Core/Data/WeaponDates): the game's rule lets a
                // class's AllowedAmmunition list name any year.)
                return (allowed ?? new List<string>()).Where(a => !string.IsNullOrEmpty(a) && WeaponDates.InService(a, _weaponsYear)).ToList();
            }
            catch (Exception e)
            {
                WarnOnce("stores-allowed", $"Custom weapons: the game's allowed weapons not read ({e.GetBaseException().Message}); ships keep their standard weapons only.");
                return new List<string>();
            }
        }

        private int Density(string system, string ammo)
        {
            if (!GameFacts.Has(GameFacts.StoresAllowed))
                return 1;
            try
            {
                return Math.Max(1, GameDensity(system, ammo));
            }
            catch (Exception e)
            {
                WarnOnce("stores-density", $"Custom weapons: the game's packing of rounds not read ({e.GetBaseException().Message}); one round a cell.");
                return 1;
            }
        }

        private readonly Dictionary<string, double> _roundValues = new Dictionary<string, double>();

        // (R2) The game's value of a round of `ammo` (its PointValueAmmoPricer, as the base game's stores prices start from); failing, by its
        // supply class (StoreLayout.FallbackValue).
        private double RoundValue(string ammo)
        {
            if (string.IsNullOrEmpty(ammo))
                return 0;
            if (_roundValues.TryGetValue(ammo, out double value))
                return value;
            value = -1;
            if (GameFacts.Has(GameFacts.StoresPrices))
                try
                {
                    double game = GameRoundValue(ammo);
                    if (!double.IsNaN(game) && !double.IsInfinity(game))
                        value = Math.Max(0, game);
                }
                catch (Exception e)
                {
                    WarnOnce("stores-value", $"Custom weapons: the game's value of a round not read ({e.GetBaseException().Message}); rounds valued by their supply class.");
                }
            if (value < 0)
                value = StoreLayout.FallbackValue(SupplyClasses.Of(Weapon(ammo)));
            _roundValues[ammo] = value;
            return value;
        }

        // (R2) Her air hosting in points, as the base game takes it off her price before pricing her stock (LinearCampaignTaskForceStoresStore.
        // HostingPointValue): its role scorer's air hosting x its Scale x its ship's (or a submarine's) cost multiplier. Failing: none.
        private static double AirHosting(string unitIni, bool submarine)
        {
            if (!GameFacts.Has(GameFacts.StoresPrices))
                return 0;
            try
            {
                SimpleObjectParameters sop = Find(unitIni).Parameters;
                return sop == null ? 0 : Math.Max(0, GameAirHosting(sop, submarine));
            }
            catch (Exception e)
            {
                WarnOnce("stores-hosting", $"Custom weapons: the game's value of air hosting not read ({e.GetBaseException().Message}); none taken off.");
                return 0;
            }
        }

        // ((Custom weapons, prices as the game's) The class's parameters as the game read them (its UnitMetadataProvider's); null when none.)
        private static SimpleObjectParameters Parameters(string unitIni)
        {
            try
            {
                return Find(unitIni).Parameters;
            }
            catch (Exception e)
            {
                WarnOnce("stores-sop", $"Custom weapons: the game's parameters of {unitIni} not read ({e.GetBaseException().Message}); no loadout costs nor cost shares.");
                return null;
            }
        }

        // ((Custom weapons, prices as the game's, P1) The game's cost of a named loadout over its class's (SimpleObjectParameters._taskForceLoadoutCosts,
        // the unit file's [TaskForce] LoadoutCost_<name>); 0 when it lists none, as the game counts only one above 0. Failing: 0, every loadout at
        // the class's price.)
        private static int LoadoutCost(SimpleObjectParameters sop, string gameLoadout)
        {
            if (sop == null || string.IsNullOrEmpty(gameLoadout) || !GameFacts.Has(GameFacts.StoresLoadoutCosts))
                return 0;
            try
            {
                return Math.Max(0, GameLoadoutCost(sop, gameLoadout));
            }
            catch (Exception e)
            {
                WarnOnce("stores-loadout-costs", $"Custom weapons: the game's cost of each named fit not read ({e.GetBaseException().Message}); every fit priced as the default one.");
                return 0;
            }
        }

        // ((Custom weapons, prices as the game's, P5) The game's split of a named loadout's cost by weapon (SimpleObjectParameters._taskForceAmmoCostShares),
        // a copy that ignores case as the game's does; null when it has none. Failing: none, every weapon at the class's own multiplier.)
        private static Dictionary<string, int> CostShares(SimpleObjectParameters sop, string gameLoadout)
        {
            if (sop == null || string.IsNullOrEmpty(gameLoadout) || !GameFacts.Has(GameFacts.StoresCostShares))
                return null;
            try
            {
                Dictionary<string, int> shares = GameCostShares(sop, gameLoadout);
                return shares == null || shares.Count == 0 ? null : new Dictionary<string, int>(shares, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                WarnOnce("stores-cost-shares", $"Custom weapons: the game's cost shares not read ({e.GetBaseException().Message}); weapons priced by the class's own multiplier.");
                return null;
            }
        }

        // ((Custom weapons, prices as the game's, P6) A weapon's premium at the campaign's year (UnitMetadataProvider.IsAmmoPreIocAtYear: 4,
        // IsAmmoScarceAtYear: 2; Core/Sim/Fits.Premium). Failing: 1, no premium.)
        private double Premium(string ammo)
        {
            // (No campaign year yet: none; the game always asks at a real year. Note its IsAmmoScarceAtYear: a weapon with a service-entry date but no
            // full-production date is scarce for ever, so its premium of 2 stays whatever the year, as in the game.)
            if (string.IsNullOrEmpty(ammo) || _weaponsYear <= 0 || !GameFacts.Has(GameFacts.StoresPremium))
                return 1;
            try
            {
                return Core.Sim.Fits.Premium(GamePreService(ammo, _weaponsYear), GameScarce(ammo, _weaponsYear));
            }
            catch (Exception e)
            {
                WarnOnce("stores-premium", $"Custom weapons: the game's premium for weapons not yet in full production not read ({e.GetBaseException().Message}); none charged.");
                return 1;
            }
        }

        // ((Custom weapons, for the screens) A weapon's year of service as the game takes it (UnitMetadataProvider.ReadAmmoServiceDates: its
        // ammunition file's [General] IOCDate, else FOCDate, else ServiceEntryDate), read from its file; 0 when none.
        private readonly Dictionary<string, int> _ammoYears = new Dictionary<string, int>();

        public int AmmoYear(string ammo)
        {
            if (string.IsNullOrEmpty(ammo))
                return 0;
            if (_ammoYears.TryGetValue(ammo, out int year))
                return year;
            year = 0;
            try
            {
                IniHandler ini = Utils.openIniFile("/ammunition", "/" + ammo + ".ini", logErrors: false);
                if (ini != null)
                {
                    int ioc = ini.readValue("General", "IOCDate", 0, performLogging: false), foc = ini.readValue("General", "FOCDate", 0, performLogging: false);
                    year = ioc > 0 ? ioc : foc > 0 ? foc : Math.Max(0, ini.readValue("General", "ServiceEntryDate", 0, performLogging: false));
                }
            }
            catch (Exception e)
            {
                WarnOnce("ammo-year", $"Weapons' years of service not read ({e.GetBaseException().Message}).");
            }
            _ammoYears[ammo] = year;
            return year;
        }

        // --- The game's calls, each in a method of its own (an update taking one away fails at its call, caught above) -----------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<string> GameAllowed(string system, IniHandler ini, string loadout, int year, ICollection<string> carried) =>
            Singleton<UnitMetadataProvider>.Instance.GetCampaignCompatibleAmmo(system, ini, loadout, year, carried);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int GameDensity(string system, string ammo) => Singleton<UnitMetadataProvider>.Instance.GetLauncherCompatibleAmmoDensity(system, ammo);

        // A weapon's target type ("AAW", "ASuW", "ASW"; null for any other or one the game hasn't read).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string GameTarget(string ammo)
        {
            UnitMetadataProvider provider = Singleton<UnitMetadataProvider>.Instance;
            if (provider.AmmunitionData == null || !provider.AmmunitionData.TryGetValue(ammo, out AmmunitionSimpleParameters p) || p == null)
                return null;
            return p._targetType switch
            {
                Ammunition.Target.AAW => "AAW",
                Ammunition.Target.ASuW => "ASuW",
                Ammunition.Target.ASW => "ASW",
                _ => null,
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int GameSlotLimit(string system, string target) =>
            Singleton<UnitMetadataProvider>.Instance.GetLauncherTargetSlotLimit(system,
                target == "AAW" ? Ammunition.Target.AAW : target == "ASW" ? Ammunition.Target.ASW : Ammunition.Target.ASuW);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double GameRoundValue(string ammo) => PointValueAmmoPricer.GetPerRoundValue(ammo);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int GameLoadoutCost(SimpleObjectParameters sop, string loadout) =>
            sop._taskForceLoadoutCosts != null && sop._taskForceLoadoutCosts.TryGetValue(loadout, out int cost) ? cost : 0;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, int> GameCostShares(SimpleObjectParameters sop, string loadout) =>
            sop._taskForceAmmoCostShares != null && sop._taskForceAmmoCostShares.TryGetValue(loadout, out Dictionary<string, int> shares) ? shares : null;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GamePreService(string ammo, int year) => Singleton<UnitMetadataProvider>.Instance.IsAmmoPreIocAtYear(ammo, year);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GameScarce(string ammo, int year) => Singleton<UnitMetadataProvider>.Instance.IsAmmoScarceAtYear(ammo, year);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double GameAirHosting(SimpleObjectParameters sop, bool submarine) =>
            PointValueRoleScorers.ScoreAirHosting(sop) * PointValueTuning.Scale * (submarine ? PointValueTuning.SubCostMult : PointValueTuning.ShipCostMult);
    }
}
