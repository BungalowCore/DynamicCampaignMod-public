using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Input;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.23, B1a: every RTB counts, both sides) Return to base for a campaign aircraft in a battle
    // (BattleSession.SendHome): its field is never on the battle's map, and the game's own did nothing without one. The unit's and
    // the formation's menus: their Return to base item runs ours first, the game's own when ours doesn't take it (an aircraft with a
    // home there, or not a campaign one). The item is known by its text (the game's "Orders_ReturnToBase", under Orders in the
    // unit's menu, at the top of the formation's): logged once when not found. Any failure leaves the game's own.
    internal static class ReturnToBaseMenu
    {
        private static bool _missingLogged, _failedLogged;

        public static void Wrap(TrulyObservableCollection<ContextMenuItem> items, string menu, Func<bool> ours)
        {
            if (items == null || !GameFacts.Has(GameFacts.ReturnToBaseMenus))
                return;
            string label = Singleton<LanguageResourceHandler>.Instance.getText("ContextMenu", "Orders_ReturnToBase", logError: false);
            ContextMenuItem item = Find(items, label);
            if (item == null)
            {
                if (!_missingLogged)
                    Plugin.Log.LogWarning($"Return to base: no \"{label}\" in the {menu} menu; campaign aircraft can't be sent home from it.");
                _missingLogged = true;
                return;
            }
            ICommand original = item.Command;
            item.Command = new DelegateCommand(p =>
            {
                bool taken = false;
                try
                {
                    taken = ours();
                }
                catch (Exception e)
                {
                    Log(e);
                }
                if (!taken)
                    original?.Execute(p);
            });
        }

        // The item, anywhere in the menu.
        private static ContextMenuItem Find(IEnumerable<ContextMenuItem> items, string label)
        {
            foreach (ContextMenuItem item in items)
            {
                if (item == null)
                    continue;
                if (item.Label is string text && text == label && item.Command != null)
                    return item;
                if (item.Items != null && Find(item.Items, label) is ContextMenuItem inside)
                    return inside;
            }
            return null;
        }

        public static void Log(Exception e)
        {
            if (!_failedLogged)
                Plugin.Log.LogWarning($"Return to base for campaign aircraft: {e}; the game's own instead.");
            _failedLogged = true;
        }
    }

    // A unit's menu: the aircraft (and, leading its formation, the formation's campaign aircraft with it).
    [HarmonyPatch(typeof(ObjectBaseViewModel), nameof(ObjectBaseViewModel.GetContextMenuItems))]
    internal static class UnitReturnToBasePatch
    {
        private static void Postfix(ObjectBaseViewModel __instance, TrulyObservableCollection<ContextMenuItem> __result)
        {
            try
            {
                ObjectBase unit = __instance?._objectBase;
                if (BattleSession.CampaignAircraft(unit))
                    ReturnToBaseMenu.Wrap(__result, "unit's", () => BattleSession.MenuReturnToBase(unit));
            }
            catch (Exception e)
            {
                ReturnToBaseMenu.Log(e);
            }
        }
    }

    // A formation's menu: its campaign aircraft (a campaign flight flies as one formation).
    [HarmonyPatch(typeof(UnitFormation), nameof(UnitFormation.GetContextMenuItems))]
    internal static class FormationReturnToBasePatch
    {
        private static void Postfix(UnitFormation __instance, TrulyObservableCollection<ContextMenuItem> __result)
        {
            try
            {
                if (BattleSession.CampaignAircraft(__instance?.LeaderStation?.UnitObject))
                    ReturnToBaseMenu.Wrap(__result, "formation's", () => BattleSession.FormationReturnToBase(__instance));
            }
            catch (Exception e)
            {
                ReturnToBaseMenu.Log(e);
            }
        }
    }

    // The game's ReturnToBase state, which with no home drops its order (onEnter: Order None): entered by the T key (InputHandler sets
    // it by name), by an RTB order kept with no target (Order.setOrder: one aimed at another task force's unit, and no home found), or
    // as the game's Winchester (a subclass: weapons expended). Told apart by the order it came in with (CurrentOrder, read before
    // onEnter drops it) and its class (BattleFuel.StateReason).
    [HarmonyPatch(typeof(AircraftStates.ReturnToBase), nameof(AircraftStates.ReturnToBase.onEnter))]
    internal static class ReturnToBaseStatePatch
    {
        private static void Prefix(AircraftStates.ReturnToBase __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (BattleSession.CampaignAircraft(__instance?._aircraft) && GameFacts.Has(GameFacts.ReturnToBaseGame))
                    __state = __instance._aircraft.CurrentOrder.Value?.OrderType == Order.Type.ReturnToBase;
            }
            catch (Exception e)
            {
                ReturnToBaseMenu.Log(e);
            }
        }

        private static void Postfix(AircraftStates.ReturnToBase __instance, bool __state)
        {
            try
            {
                if (BattleSession.CampaignAircraft(__instance?._aircraft) && GameFacts.Has(GameFacts.ReturnToBaseGame))
                    BattleSession.ReturnToBaseState(__instance._aircraft, __instance is AircraftStates.Winchester, __state);
            }
            catch (Exception e)
            {
                ReturnToBaseMenu.Log(e);
            }
        }
    }

    // The player's attack on a campaign aircraft sent home calls it off (BattleSession.AttackOrdered). The game's
    // AttackTask (from the map, AttackingState; the keyboard, InputHandler; a sonobuoy line) is the player's alone: no AI makes one.
    // It runs at the next tick, engages and finishes at once (its order back to None, the route as it was), so neither the order
    // nor the route shows it: hence a postfix on its OnExecute. Looked up by name (its base types are NodeCanvas's), its unit by
    // ExtActionTask._baseObject.
    [HarmonyPatch]
    internal static class AttackCallsOffPatch
    {
        private static readonly FieldInfo BaseObject = GameTypes.ByName("SeaPower.ExtActionTask") is Type t ? AccessTools.Field(t, "_baseObject") : null;

        private static MethodBase TargetMethod() =>
            GameTypes.ByName("SeaPower.AttackTask") is Type t ? AccessTools.Method(t, "OnExecute", Type.EmptyTypes) : null;

        private static bool Prepare() => TargetMethod() != null && BaseObject != null;

        private static void Postfix(object __instance)
        {
            try
            {
                if (GameFacts.Has(GameFacts.ReturnToBaseAttack) && BaseObject.GetValue(__instance) is ObjectBase unit && BattleSession.CampaignAircraft(unit))
                    BattleSession.AttackOrdered(unit);
            }
            catch (Exception e)
            {
                ReturnToBaseMenu.Log(e);
            }
        }
    }

    // An RTB order the game gives (its strike retreat, intercept timeout, patrol end): with no live home to go to, Order.setOrder
    // turns it into no order at once, and the ReturnToBase state is never entered. (A waypoint's RTB, set in the
    // mission editor's air operations, isn't one: with its target gone and no home, VisualActionTask gives no order at all.)
    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.setOrder), new[] { typeof(Order.Type), typeof(ObjectBase), typeof(bool) })]
    internal static class ReturnToBaseOrderPatch
    {
        private static void Postfix(ObjectBase __instance, Order.Type type)
        {
            if (type != Order.Type.ReturnToBase)
                return;
            try
            {
                if (BattleSession.CampaignAircraft(__instance) && GameFacts.Has(GameFacts.ReturnToBaseGame))
                    BattleSession.ReturnToBaseDropped(__instance);
            }
            catch (Exception e)
            {
                ReturnToBaseMenu.Log(e);
            }
        }
    }
}
