using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.23: airbases in battles; a flight from a field beyond the battle flies home and lands in the battle only if short) The game
    // gives an aircraft with no home the nearest deck or field of its side in its range (as the battle loads, and whenever its home is
    // lost: ObjectBase.SearchForHomeBase), and then sends it there at its Winchester or bingo. A campaign aircraft's pick is put right at
    // once (BattleSession.HomeSearched: the field the far-RTB rule gives it, else (0.25, battle fixes item 3: a land-based
    // aircraft never lands on a carrier) a carrier's flight her own deck, none other's, else none ((decks and fields) but
    // a land aircraft may keep a carrier of its side as its home when her class carries its type and she has room: BattleFields.MayBoard,
    // BattleSession.OwnDecks); with no field in the battle too:
    // the game's members are the fields' own, GameFacts.Fields), before the game can send it to land at a field or deck it isn't to
    // land at. Only a real pick, made for one with no home
    // (the search returns at once for one with a home, as one launched from a deck has: a flight launched again from the
    // field it diverted to, or one the player sent there, lost that field as its home). Any failure leaves the game's own.
    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.SearchForHomeBase))]
    internal static class FieldHomePatch
    {
        private static bool _failedLogged;

        // Whether the game picks a home this time: a campaign aircraft with none.
        private static void Prefix(ObjectBase __instance, out bool __state)
        {
            __state = false;
            try
            {
                __state = GameFacts.Has(GameFacts.Fields) && BattleSession.CampaignAircraft(__instance) && NoHome(__instance);
            }
            catch (Exception e)
            {
                Failure(e);
            }
        }

        private static void Postfix(ObjectBase __instance, bool __state)
        {
            if (!__state)
                return;
            try
            {
                BattleSession.HomeSearched(__instance);
            }
            catch (Exception e)
            {
                Failure(e);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool NoHome(ObjectBase unit) => unit._homeBase == null;

        private static void Failure(Exception e)
        {
            if (!_failedLogged)
                Plugin.Log.LogWarning($"Fields: a campaign aircraft's home not put right ({e}); the game's own instead.");
            _failedLogged = true;
        }
    }
}
