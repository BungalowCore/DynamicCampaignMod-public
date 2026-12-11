using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Player-bought SAM sites, radars, missile batteries and guns at the base) A base's real defences:
    // - each place (Place, one list: CampaignState.Defenders, by its main base, PlaceKey) stores its SAM sites, radars, batteries and guns, each with its own id. The automatic set
    //   is stored once, at the war's start, on both sides: the batteries by that day's stock level, then fixed (retiring 0.22's "based on the amount of supplies"; missile batteries
    //   still reload from the base's stocks). Troops stay derived (Standing), and back LandLossHours after a loss. A stored defender destroyed is gone until bought again.
    // - who holds a place's store: the holder of its main base (a front can split a place, Capture). A base held apart from its main base has only troops.
    // - in a battle: AddDefences as ever within 25 nm (50 for a landing); and a field placed in a played battle brings its place's stored units (Battles.PlaceFields).
    // - bought from the base screen by whoever commands the base (Career.CommandsBase), for the player's points, by the Shipyard's order path (BuildOrder.Defence).
    // - a place that falls: its defenders and those on order are destroyed (LoseStores); the taker has only troops until it buys. The AI doesn't buy until package P.
    // A Hawk battery is one stored defender, one place, one SAM site: its launchers need its radar within 0.5 nm (the game's ExternalGuidingSystemSearchRadius) and LandSpots' ring
    // neighbours are 0.55 nm apart, so its parts stand CompanionNm round one spot and move together (BattleFields.OffFields); it is lost with its guidance radar or last launcher.
    internal sealed partial class Invasions
    {
        public const string HawkLauncher = "usa_mim-23_launcher", HawkGuidance = "usa_mim-23_fcr", HawkSearch = "usa_mim-23_radar";
        public const double CompanionNm = 0.15;
        private static readonly string[] HawkParts = { HawkLauncher, HawkLauncher, HawkGuidance, HawkSearch };
        private static readonly string[] NoParts = new string[0];
        private static readonly BaseDefender[] NoDefenders = new BaseDefender[0];

        // The land units that stand with this one in a battle, a spot of its own for none (only Hawk needs it).
        public static IReadOnlyList<string> Companions(string unitIni) => unitIni == HawkLauncher ? HawkParts : NoParts;

        // How many land units a stored defender is in a battle.
        public static int LandUnitsOf(string unitIni) => 1 + Companions(unitIni).Count;

        // ((Cheap, read as often as Standing was: a dictionary read and one list.)) A place's stored defenders standing now, batteries first; none for a base its store's side doesn't
        // hold (a place split by a front: Capture).
        public IReadOnlyList<BaseDefender> StoredAt(BaseDefinition b) => StoredAt(_state, b);

        public static IReadOnlyList<BaseDefender> StoredAt(CampaignState state, BaseDefinition b)
        {
            if (b == null || state.OwnerOf(b.id) is not string holder)
                return NoDefenders;
            return StoredAt(state, (state.Definition.ColocatedPort(b) ?? b).id, holder);
        }

        // (By a place's key, its holder's: nothing made, for what walks it four times a second, UI/Base/BaseDefencesPanel.)
        public static IReadOnlyList<BaseDefender> StoredAt(CampaignState state, string key, string holder) =>
            state.Defenders.TryGetValue(key, out List<BaseDefender> list) && list.Count > 0 && list[0].SideId == holder ? list : NoDefenders;

        // Whether a base has a radar standing (Intel/Detection: one read a base a sweep).
        public static bool RadarStands(CampaignState state, BaseDefinition b)
        {
            IReadOnlyList<BaseDefender> stored = StoredAt(state, b);
            for (int i = 0; i < stored.Count; i++)
                if (stored[i].Kind == DefenderKind.Radar)
                    return true;
            return false;
        }

        // A base's air sight on the campaign map now: down to LandSites.RadarAirNm while its radar site is struck, else 250 nm with a radar standing, else 200.
        public double AirSightNm(BaseDefinition b) =>
            LandSites.AirSightOut(_state, b) ? LandSites.RadarAirNm : RadarStands(_state, b) ? Intel.SensorProfile.BaseWithRadar.AirNm : Intel.SensorProfile.Base.AirNm;

        // What a land unit is (its stored kind).
        public static DefenderKind KindOf(string unitIni)
        {
            if (LandRadar(unitIni))
                return DefenderKind.Radar;
            if (SamSite(unitIni))
                return DefenderKind.Sam;
            if (LandGun(unitIni))
                return DefenderKind.CoastalGun;
            return LandRating(unitIni).Asuw > 0 ? DefenderKind.AntiShip : DefenderKind.AaGun;
        }

        // Its place in the standing order: batteries, SAM sites, guns, radars (Battles.DefenceUnit and BatterySpent go by the batteries coming first).
        private static int OrderOf(DefenderKind kind) =>
            kind == DefenderKind.AntiShip || kind == DefenderKind.CoastalGun ? 0 : kind == DefenderKind.Sam ? 1 : kind == DefenderKind.AaGun ? 2 : 3;

        private static void Insert(List<BaseDefender> list, BaseDefender defender)
        {
            int at = list.Count;
            while (at > 0 && OrderOf(list[at - 1].Kind) > OrderOf(defender.Kind))
                at--;
            list.Insert(at, defender);
        }

        // --- Seeding --------------------------------------------------------------------------------------------

        // Every place's automatic set stored. The new campaign's, as its stocks stand (StateFactory.Create).
        public static void SeedDefenders(CampaignState state)
        {
            foreach (BaseDefinition b in state.Definition.bases)
                SeedPlace(state, b);
        }

        // One place's automatic set stored (today's derivation), unless it has its store; `lost` by type: land units of it down lately, left out (and taken off it as used).
        public static void SeedPlace(CampaignState state, BaseDefinition b, Dictionary<string, int> lost = null)
        {
            BaseDefinition main = state.Definition.ColocatedPort(b) ?? b;
            string holder = state.OwnerOf(main.id);
            if (holder == null || state.Defenders.ContainsKey(main.id))
                return;
            // (By the place's first base in the campaign's order, as Battles.DefendingBases picks it and whose nation the set has always been: a game with no purchases
            // has what it had. By the port, Lajes Field's Nike Hercules would have become its port's M42.)
            // (Only a base its holder holds: in an older save's place split by a front, the other side's field would give it its nation's units.)
            BaseDefinition first = FirstOfPlace(state, main);
            if (state.OwnerOf(first.id) != holder)
                first = main;
            GroundDefinition ground = state.Definition.ground;
            lost ??= new Dictionary<string, int>();
            var list = new List<BaseDefender>();
            foreach (string unit in Survivors(First(state, ground.garrisons, first, Batteries(state, first)), lost).Concat(Survivors(First(state, ground.airDefence, first, GarrisonOf(state, first).AirDefence), lost)))
                Insert(list, new BaseDefender { Id = state.NextDefenderId(), SideId = holder, UnitIni = unit, Kind = KindOf(unit) });
            state.Defenders[main.id] = list;
        }

        // The first base of the campaign's list whose main base is `main` (itself with none before it).
        internal static BaseDefinition FirstOfPlace(CampaignState state, BaseDefinition main)
        {
            List<BaseDefinition> bases = state.Definition.bases;
            for (int i = 0; i < bases.Count; i++)
                if ((state.Definition.ColocatedPort(bases[i]) ?? bases[i]) == main)
                    return bases[i];
            return main;
        }

        // ((An older save, once it is read) Each place's set as today's derivation has it, less its land units down lately: the rule of the 48 h is now only the troops'. A loss taken
        // into the store comes off the list, or it would count against the troops as well.)
        public void SeedAfterLoad()
        {
            var seen = new HashSet<string>();
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (!seen.Add(PlaceKey(b)) || _state.OwnerOf(_state.Definition.Base(PlaceKey(b)).id) == null)
                    continue;
                BaseDefinition main = _state.Definition.Base(PlaceKey(b));
                // (`b`: the place's first base, as this walks them in the campaign's order.)
                Dictionary<string, int> lost = LostAt(b), before = new Dictionary<string, int>(lost);
                SeedPlace(_state, main, lost);
                var place = new HashSet<string>(Place(b).Select(x => x.id));
                foreach (var type in before)
                {
                    int taken = type.Value - (lost.TryGetValue(type.Key, out int left) ? left : 0);
                    for (int i = _state.LandUnitsLost.Count - 1; i >= 0 && taken > 0; i--)
                    {
                        LandUnitLoss loss = _state.LandUnitsLost[i];
                        if (loss.UnitIni == type.Key && loss.Until > _state.Now && place.Contains(loss.BaseId))
                        {
                            _state.LandUnitsLost.RemoveAt(i);
                            taken--;
                        }
                    }
                }
            }
            _state.DefendersSeeded = true;
        }

        // --- Lost -----------------------------------------------------------------------------------------------

        // ((OnFought, a battle's or a strike's) The stored defenders destroyed taken off their stores, by id, once: a Hawk battery once its guidance radar or last launcher is gone, the
        // rest of it with it. `destroyed`, with those left of a battery lost, for what is decided after.)
        private ICollection<string> LoseDefenders(BattlePlan plan, ICollection<string> destroyed)
        {
            HashSet<string> all = null;
            foreach (var team in plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.DefenderId != 0).GroupBy(u => u.DefenderId))
            {
                List<BattleUnit> units = team.ToList();
                if (!Lost(units, destroyed))
                    continue;
                if (_state.Base(units[0].BaseId) is BaseDefinition b && _state.Defenders.TryGetValue(PlaceKey(b), out List<BaseDefender> list))
                    list.RemoveAll(d => d.Id == team.Key);
                _state.DefendersVersion++;
                foreach (BattleUnit unit in units.Where(u => !destroyed.Contains(u.Tag)))
                    (all ??= new HashSet<string>(destroyed)).Add(unit.Tag);
            }
            return (ICollection<string>)all ?? destroyed;
        }

        // A team of one: destroyed. A Hawk battery: its guidance radar or last launcher gone. Anything else: any part of it destroyed.
        private static bool Lost(List<BattleUnit> units, ICollection<string> destroyed)
        {
            bool anyLauncher = false, launcherLeft = false;
            foreach (BattleUnit unit in units)
            {
                if (unit.UnitIni == HawkLauncher)
                {
                    anyLauncher = true;
                    launcherLeft |= !destroyed.Contains(unit.Tag);
                }
            }
            if (units.Count == 1 || !anyLauncher)
                return units.Any(u => destroyed.Contains(u.Tag));
            return !launcherLeft || units.Any(u => u.UnitIni == HawkGuidance && destroyed.Contains(u.Tag));
        }

        // ((Battles.ApplyResult, before anything counts them) A Hawk battery all or none of it among the destroyed: lost, every part; a launcher hit while it stands, none (it is
        // whole again next time, and "1 lost" would be untrue).
        internal static ICollection<string> WholeBatteries(BattlePlan plan, ICollection<string> destroyed)
        {
            HashSet<string> all = null;
            foreach (var team in plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.DefenderId != 0).GroupBy(u => u.DefenderId))
            {
                List<BattleUnit> units = team.ToList();
                if (units.Count == 1)
                    continue;
                bool lost = Lost(units, destroyed);
                foreach (BattleUnit unit in units)
                    if (destroyed.Contains(unit.Tag) != lost)
                    {
                        all ??= new HashSet<string>(destroyed);
                        if (lost)
                            all.Add(unit.Tag);
                        else
                            all.Remove(unit.Tag);
                    }
            }
            return (ICollection<string>)all ?? destroyed;
        }

        // ((Capture) The loser's defenders and orders on the way, of each place whose main base fell. A field a front took apart from its port (a place split, `front.Place`) takes
        // nothing: the store stands with the side still holding the main base, and that field has only troops.)
        private void LoseStores(List<BaseDefinition> place, HashSet<string> ids, string loser, BaseDefinition target)
        {
            int lost = 0, ordered = 0;
            foreach (BaseDefinition b in place)
            {
                string key = PlaceKey(b);
                if (!ids.Contains(key))
                    continue;
                if (_state.Defenders.TryGetValue(key, out List<BaseDefender> list))
                {
                    lost += list.Count;
                    list.Clear();
                }
                ordered += _state.BuildOrders.RemoveAll(o => o.Defence && o.BaseId == key && o.SideId == loser);
            }
            _state.DefendersVersion++;
            if (loser != null && lost + ordered > 0)
                _state.Tell(loser, $"{target.name} fell: {lost} of its defences destroyed{(ordered > 0 ? $", {ordered} more on the way lost" : "")}.", MessageKind.Landing, MessageLevel.Routine, _state.Position(target));
        }

        // --- Buying ---------------------------------------------------------------------------------------------

        // ((Troops not counted) A place's most stored units, its starting set and orders on the way counted, and its most SAM sites, by
        // its kind (a depot's first).)
        public static (int Places, int Sams) LimitsOf(BaseKind kind, bool depot) =>
            depot ? (16, 6) : kind == BaseKind.NavalBase ? (12, 5) : kind == BaseKind.AirBase ? (8, 4) : (8, 3);

        public (int Places, int Sams) LimitsOf(BaseDefinition b)
        {
            BaseDefinition main = _state.Definition.ColocatedPort(b) ?? b;
            return LimitsOf(main.kind, _state.IsDepot(main));
        }

        // Price and days by tier (DefenceOffer.tier).
        public static (int Points, double Days) PriceOf(string tier)
        {
            switch (tier)
            {
                case "hawk": return (60, 4);
                case "long": case "antiship": return (40, 3);
                case "short": return (20, 2);
                case "radar": return (15, 2);
                case "aa": return (10, 1);
                case "coastal": return (15, 1.5);
                default: return (40, 3);
            }
        }

        // A place's name for "full": "Port", "Air base", "Naval base", "Depot".
        private string KindLabel(BaseDefinition b)
        {
            BaseDefinition main = _state.Definition.ColocatedPort(b) ?? b;
            return _state.IsDepot(main) ? "Depot" : main.kind == BaseKind.NavalBase ? "Naval base" : main.kind == BaseKind.AirBase ? "Air base" : "Port";
        }

        // The automatic troops wanting land at a place (those down for 48 h too: they come back).
        private int TroopsOf(BaseDefinition b) => First(Ground.troops, b, GarrisonOf(b).Troops).Count;

        // Defences on the way to a place, its holder's.
        private int OnOrderAt(BaseDefinition b, Func<BuildOrder, bool> also = null)
        {
            string key = PlaceKey(b), holder = _state.OwnerOf(b.id);
            int n = 0;
            List<BuildOrder> orders = _state.BuildOrders;
            for (int i = 0; i < orders.Count; i++)
                if (orders[i].Defence && orders[i].BaseId == key && orders[i].SideId == holder && (also == null || also(orders[i])))
                    n++;
            return n;
        }

        // The places used at a place now: its stored units (orders apart; troops aren't counted).
        public int PlacesUsed(BaseDefinition b) => StoredAt(b).Count;

        public int SamSitesAt(BaseDefinition b)
        {
            int n = 0;
            IReadOnlyList<BaseDefender> stored = StoredAt(b);
            for (int i = 0; i < stored.Count; i++)
                if (stored[i].Kind == DefenderKind.Sam)
                    n++;
            return n;
        }

        // The offers of the nation that holds it (ground.defences), or none.
        public List<DefenceOffer> OffersAt(BaseDefinition b) =>
            NationWith(_state, b, Ground.defences) is string nation ? Ground.defences[nation] : new List<DefenceOffer>();

        // A catalogue's name for a land unit, else the game's.
        private Dictionary<string, string> _defenceNames;

        public string DefenceName(string unitIni)
        {
            if (_defenceNames == null)
            {
                _defenceNames = new Dictionary<string, string>();
                foreach (List<DefenceOffer> list in Ground.defences.Values)
                    foreach (DefenceOffer offer in list)
                        if (offer.unit != null && offer.name != null)
                            _defenceNames[offer.unit] = offer.name;
            }
            return _defenceNames.TryGetValue(unitIni, out string name) ? name : _catalog.DisplayName(unitIni);
        }

        // Why the player can't buy for this base at all (null: he can): another side's now, outside his command, held apart from its main base.
        public string BuyingClosed(BaseDefinition b)
        {
            if (b == null || !_state.IsPlayerSide(_state.OwnerOf(b.id)))
                return $"{b?.name ?? "That base"} is no longer ours.";
            if (!Career.CommandsBase(_state, b.id))
                return "This base is outside your command. Its defences are bought by whoever commands it.";
            return _state.OwnerOf(PlaceKey(b)) != _state.OwnerOf(b.id)
                ? $"{_state.Definition.Base(PlaceKey(b))?.name} beside it is the enemy's, and the place's defences go with it: none can be bought here."
                : null;
        }

        // Why this one can't be bought (null: it can): the place full, its SAM sites full, no land to stand it on, short of points. As the Defences tab says it.
        public string DefenceRefused(BaseDefinition b, DefenceOffer offer)
        {
            if (BuyingClosed(b) is string closed)
                return closed;
            var (places, sams) = LimitsOf(b);
            int used = PlacesUsed(b) + OnOrderAt(b);
            if (used >= places)
                return $"{KindLabel(b)} full";
            if (KindOf(offer.unit) == DefenderKind.Sam)
            {
                int sites = SamSitesAt(b) + OnOrderAt(b, o => KindOf(o.UnitIni) == DefenderKind.Sam);
                if (sites >= sams)
                    return $"SAM sites full ({sites} of {sams})";
            }
            // (Troops aren't counted against the limit, but they stand on the land.)
            if (used + TroopsOf(b) >= _battles.LandRoom(b))
                return "No room ashore";
            int points = _state.PointsOf(_state.OwnerOf(b.id)), cost = PriceOf(offer.tier).Points;
            return points < cost ? $"{cost - points} points short" : null;
        }

        // Bought for the player's points, paid at the order as at the Shipyard, in its days: null when done, or why not.
        public string BuyDefence(BaseDefinition b, DefenceOffer offer)
        {
            if (offer == null || !OffersAt(b).Contains(offer))
                return "That isn't for sale here.";
            if (DefenceRefused(b, offer) is string refused)
                return refused;
            string side = _state.OwnerOf(b.id);
            var (cost, days) = PriceOf(offer.tier);
            _state.Points[side] = _state.PointsOf(side) - cost;
            _state.BuildOrders.Add(new BuildOrder
            {
                Id = _state.NextId(), SideId = side, UnitIni = offer.unit, BaseId = PlaceKey(b), Defence = true, Cost = cost, Days = days, Ordered = _state.Now, Started = _state.Now,
            });
            return null;
        }

        // ((Shipyards.Update) A defence on order arrives: into its place's store, its holder told. Its place lost meanwhile, the order went with it (LoseStores).)
        public void DefenceArrived(BuildOrder order)
        {
            BaseDefinition b = _state.Base(order.BaseId);
            if (b == null || _state.OwnerOf(b.id) != order.SideId)
                return;
            if (!_state.Defenders.TryGetValue(b.id, out List<BaseDefender> list))
                _state.Defenders[b.id] = list = new List<BaseDefender>();
            Insert(list, new BaseDefender { Id = _state.NextDefenderId(), SideId = order.SideId, UnitIni = order.UnitIni, Kind = KindOf(order.UnitIni), Bought = true });
            _state.DefendersVersion++;
            _state.Tell(order.SideId, $"{DefenceName(order.UnitIni)} ready at {b.name}.", MessageKind.Production, MessageLevel.Routine, _state.Position(b));
        }

        // --- The Defences tab's reading ---------------------------------------------------------------------------

        public string StandingSub(string unitIni, string tier = null)
        {
            switch (KindOf(unitIni))
            {
                case DefenderKind.Radar: return "early warning";
                case DefenderKind.Sam: return (tier ?? TierOf(unitIni)) == "short" ? $"short range · {SamRangeNm(unitIni):0} nm" : $"reach {SamRangeNm(unitIni):0} nm";
                case DefenderKind.CoastalGun: return $"coastal gun · {GunRangeNm:0} nm";
                case DefenderKind.AaGun: return $"anti-aircraft gun · {AaaRangeNm:0} nm";
                default: return $"anti-ship missile · {MissileReachNm(unitIni):0} nm";
            }
        }

        public string OfferSub(DefenceOffer offer)
        {
            switch (offer.tier)
            {
                case "hawk": return $"medium · {SamRangeNm(offer.unit):0} nm · launchers and radar as one";
                case "long": return $"long range · {SamRangeNm(offer.unit):0} nm";
                case "short": return $"short range · {SamRangeNm(offer.unit):0} nm";
                case "radar": return "early warning";
                case "aa": return $"anti-aircraft · {AaaRangeNm:0} nm";
                case "coastal": return $"coastal · {GunRangeNm:0} nm";
                default: return $"anti-ship missile · {MissileReachNm(offer.unit):0} nm";
            }
        }

        private string TierOf(string unitIni) => SamSite(unitIni) && SamRangeNm(unitIni) < 10 ? "short" : "long";

        private double MissileReachNm(string unitIni)
        {
            double reach = BatteryReachNm(unitIni, BatteryAboard(unitIni, null));
            return reach > 0 ? reach : MissileRangeNm;
        }

        // Why no anti-ship missile is on sale here, for its row group: "the game has none for the United States"; null with some on sale.
        public string NoAntiShipNote(BaseDefinition b)
        {
            List<DefenceOffer> offers = OffersAt(b);
            for (int i = 0; i < offers.Count; i++)
                if (offers[i].tier == "antiship")
                    return null;
            string nation = NationWith(_state, b, Ground.defences);
            string name = nation == null ? null : CareerRecord.NationName(nation);
            bool the = name != null && (name.StartsWith("United ", StringComparison.Ordinal) || name.StartsWith("Republic of", StringComparison.Ordinal) || name == "Soviet Union" || name == "Netherlands");
            return name == null ? null : $"the game has none for {(the ? "the " : "")}{name}";
        }

        // The base screen's line and the map's: "Defences: 3 SAM sites (Nike Hercules, Hawk), 1 radar, 3 coastal guns, 3 ground units. Air sight 250 nm."
        public string DefencesLine(BaseDefinition b)
        {
            var (batteries, sams, others, troops) = Standing(b);
            return $"Defences: {DescribeUnits(batteries.Concat(sams).Concat(others), troops.Count, radarNames: false, commas: true)}. Air sight {AirSightNm(b):0} nm.";
        }
    }
}
