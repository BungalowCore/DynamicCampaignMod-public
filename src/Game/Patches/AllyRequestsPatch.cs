using System;
using System.Collections.Generic;
using DynamicCampaignMod.Game.Battle;
using DynamicCampaignMod.UI.Kit;
using HarmonyLib;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UniRx;

namespace DynamicCampaignMod.Game.Patches
{
    // (Allied battle AI, package 3) The player's requests to the
    // allies, under the game's own rows of the battle map's right-click menu on a unit (the game's MapUnitViewModel.GetContextMenuItems,
    // 0.9.3: Information, the Friendly/Neutral/Hostile overrides, Contact information, Request
    // identify). The game opens that menu on a map unit with nothing selected (DefaultInteractionState), with an ally selected, and with
    // one of his own selected on a unit of another side that is no enemy (an ally: UnitSelectedState.HandleUnit) or, Ctrl held, on an
    // enemy (without Ctrl a right-click there is the game's attack). Which rows, and what a click does: BattleSession.Requests
    // (AllyMenuRows). Here only the game's items made of them, after a line: the header (the group's name and its commander's title,
    // in the game's emphasis colour: Brush.Foreground.Emphasis, its sand) as a disabled row whose label is a TextBlock (the menu's
    // label is any object its item template presents, as the game's own colour preset selector is), the requests as the game's own
    // items with a plain label, a command and a tick (ContextMenuItem.IsChecked: the request the group is on). The line: a disabled
    // row whose label is a one-pixel rule in the theme's border colour (the game's menu has no separator item of its own).
    // Nothing per frame: the rows are made when the menu opens. A failure leaves the game's rows as they were, logged once.
    [HarmonyPatch(typeof(MapUnitViewModel), nameof(MapUnitViewModel.GetContextMenuItems))]
    internal static class AllyRequestsPatch
    {
        private static bool _failedLogged;

        private static void Postfix(MapUnitViewModel __instance, TrulyObservableCollection<ContextMenuItem> __result)
        {
            if (__result == null || !BattleSession.AllyMenuOn)
                return;
            try
            {
                List<BattleSession.AllyRow> rows = BattleSession.AllyMenuRows(__instance?.Unit);
                if (rows == null || rows.Count == 0)
                    return;
                // (Every item made first, then added: a failure in the making leaves the game's rows as they were.)
                var items = new List<ContextMenuItem> { Line() };
                foreach (BattleSession.AllyRow row in rows)
                    items.Add(row.Header ? Header(row.Text) : Item(row));
                foreach (ContextMenuItem item in items)
                    __result.Add(item);
            }
            catch (Exception e)
            {
                if (!_failedLogged)
                    Plugin.Log.LogWarning($"{Core.Sim.BattleSides.AlliedLogPrefix}the requests' rows in the map's menu failed ({e.GetBaseException().Message}); the game's own rows only.");
                _failedLogged = true;
            }
        }

        private static ReadOnlyReactiveProperty<bool> Flag(bool value) => new ReactiveProperty<bool>(value).ToReadOnlyReactiveProperty();

        // (A greyed row (Disabled: "Attacking track N", ticked) takes no click.)
        private static ContextMenuItem Item(BattleSession.AllyRow row)
        {
            Action click = row.Click;
            return row.Disabled
                ? new ContextMenuItem(label: row.Text, enabled: Flag(false), isChecked: Flag(row.Ticked))
                : new ContextMenuItem(label: row.Text, command: new DelegateCommand(_ => click?.Invoke()), isChecked: Flag(row.Ticked));
        }

        private static ContextMenuItem Header(string text) =>
            new ContextMenuItem(label: text, enabled: Flag(false))
            {
                Label = new TextBlock { Text = text, Foreground = GameTheme.Of("Brush.Foreground.Emphasis"), FontWeight = FontWeight.Medium },
            };

        private static ContextMenuItem Line() =>
            new ContextMenuItem(label: "", enabled: Flag(false))
            {
                Label = new Border { Height = 1, MinWidth = 120, Background = GameTheme.Of("Brush.Border.Normal"), VerticalAlignment = VerticalAlignment.Center },
            };
    }
}
