using System;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.Game.Units;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // ((1.0.1 package 7: CALCM allowed) The campaign's own loadout years (campaign.json "loadoutDates", Core/Data/LoadoutDates)
        // given to the game's loadouts aboard every deck and field once the mission is loaded: its deck panel lists a loadout of the
        // mission's year or before (FlightDeckViewModel: Loadout.ServiceEntryYear), so the B-52G's LandAttack is offered in 1985 there too, as
        // AIR OPS offers it.
        // ((1.0.3) Every loadout's year as the campaign has it (the unit catalogue's: the
        // game's LoadoutDate, Core/Data/WeaponDates' weapons, "loadoutDates"), and one not in service by the campaign's year (AircraftSpec.
        // LaterLoadouts) cannot be armed on that deck at all: the game's own deck AI (ObjectBase.FlightDeckLaunchCAP, FlightDeckLaunchUnit, its
        // strikes) and the battle commander (its picture's Ready, Loadout.Available) never looked at the year, so a 1972 field's P-3Cs could take
        // off with their AntiShip's Harpoons when its magazine held the rounds, and the deck panel listed a loadout the game doesn't date though
        // its weapons came later (a 1972 MiG-27's Kh-29s). It is made to need a store no deck holds (NotInService among its accountable
        // ammunition): FlightDeck.CanLaunchVehicle refuses it, UpdateLoadoutsAvailability gives it 0 (game 1.0.x, FlightDeck.cs). Each deck once:
        // as its unit comes into the battle (EnterUnits), when the mission's load is over, or when the commander first reads it (AirOps).
        // (Copies: each deck's VehicleTypeOnBoard is built as its unit
        // loads (FlightDeck.LoadAircraftData) with Utils.GetLoadouts, which hands out `new Loadout(cached)` for every entry of its cache (game 0.9.3,
        // Utils.cs 3023-3027; the copy constructor, Loadout.cs 209-221), or a new "Default". The game's cache and the next mission's decks never
        // see the year set here, so nothing to restore.)
        private const string NotInService = "DCM_NotInService";

        private static readonly ConditionalWeakTable<FlightDeck, object> YearsGiven = new ConditionalWeakTable<FlightDeck, object>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyLoadoutYears()
        {
            int set = 0, refused = 0;
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits.Where(u => u != null && u._obp?._flightDeck != null))
            {
                var (s, r) = ApplyLoadoutYears(unit._obp._flightDeck);
                set += s;
                refused += r;
            }
            if (set + refused > 0)
                Plugin.Log.LogInfo($"Battle: {set} loadout(s) aboard given the campaign's year, {refused} not in service by {CampaignSession.Sim?.State?.Now.Year} refused (WeaponDates, LoadoutDate).");
        }

        // ((1.0.3) A unit's deck as it comes into the battle (EnterUnits: every campaign unit, the player's too) or as the
        // commander reads it (AirOps): the same, guarded, its own line when anything changed. Already done: nothing.
        // (Its own flag, not Failed: called in the allied commander's look too, where Failed throws to end the look.)
        private static bool _deckYearsFailed;

        private static void DeckYears(ObjectBase unit)
        {
            if (_deckYearsFailed)
                return;
            try
            {
                if (unit?._obp?._flightDeck == null)
                    return;
                var (set, refused) = ApplyLoadoutYears(unit._obp._flightDeck);
                if (set + refused > 0)
                    Plugin.Log.LogInfo($"Battle: {unit._campaignTag}'s deck: {set} loadout(s) given the campaign's year, {refused} not in service refused.");
            }
            catch (Exception e)
            {
                _deckYearsFailed = true;
                Plugin.Log.LogWarning($"Battle: the campaign's loadout years not given to a deck ({e}); left out for this session.");
            }
        }

        // One deck's (once): how many loadouts were given another year, and how many refused.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (int Set, int Refused) ApplyLoadoutYears(FlightDeck deck)
        {
            if (deck == null || YearsGiven.TryGetValue(deck, out _) || !(CampaignSession.Sim?.Catalog is UnitCatalog catalog))
                return (0, 0);
            YearsGiven.Add(deck, new object());
            int set = 0, refused = 0;
            foreach (VehicleTypeOnBoard vehicle in deck._vehiclesOnBoard.Where(v => v != null && !string.IsNullOrEmpty(v._fileName)
                                                                                   && (v._objectType == ObjectBase.ObjectType.Aircraft || v._objectType == ObjectBase.ObjectType.Helicopter)))
            {
                AircraftSpec spec = catalog.Aircraft(vehicle._fileName);
                foreach (Loadout loadout in vehicle.Loadouts.Where(l => l != null && !string.IsNullOrEmpty(l.Name)))
                {
                    if (spec.Loadouts.FirstOrDefault(l => string.Equals(l.Name, loadout.Name, StringComparison.OrdinalIgnoreCase)) is LoadoutSpec offered)
                    {
                        if (offered.Year != loadout.ServiceEntryYear)
                        {
                            loadout.ServiceEntryYear = offered.Year;
                            set++;
                        }
                    }
                    else if (spec.LaterLoadouts.FirstOrDefault(l => string.Equals(l.Name, loadout.Name, StringComparison.OrdinalIgnoreCase)) is LoadoutSpec later)
                    {
                        loadout.ServiceEntryYear = later.Year;
                        loadout._accountableAmmunition[NotInService] = 1;
                        refused++;
                    }
                }
            }
            if (refused > 0)
                deck.UpdateLoadoutsAvailability();
            return (set, refused);
        }
    }
}
