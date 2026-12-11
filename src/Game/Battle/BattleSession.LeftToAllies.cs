using System;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    // (1.0.4: in Career the player may leave a battle he has nothing more to do in because the AI does the fighting, also once his
    // command is out of it) In a Career battle with allied commanders
    // (BattleUnit.Allied), once nothing of his own command is in the fight while theirs still is (BattleExit.LeaveToAllies: nothing of his
    // left in the battle, or what is left out of reach of the enemy and not attacked, after the first half hour or once it has been in the
    // fight), the game's own message box asks: Leave battle goes to the debrief as the pause menu's exit does, and the leave is settled as
    // left to the allied commanders (their groups fight on to close range, BattleExit.Verdict; never "withdrew under fire"). Stay and watch
    // stays: he is asked again only once his command has been in the fight and out of it again, and not within AskAgainSeconds (as the
    // no-enemy question). Never while he still acts: a weapon of his in flight, an enemy
    // weapon in flight at a unit of his, his carrier's own aircraft aloft and not going home. It never ends the battle by itself, and it
    // gives way to the no-enemy question. Looked at every AlliesLookSeconds of the battle's clock, with the Exit's own read (ReadNow).
    internal static partial class BattleSession
    {
        private const string AlliesPart = "asking to leave the battle to the allied commanders";
        private const float AlliesLookSeconds = 2;
        private static object _alliesBox;
        private static BattleExit.AlliedLeave _alliesAsked;
        private static bool _alliesDeclined, _alliesBackIn, _alliesHidden, _ownWasIn;
        private static float _alliesNext = -1, _alliesDeclinedAt = -1;

        private static void ResetLeftToAllies()
        {
            _alliesBox = null;
            _alliesAsked = BattleExit.AlliedLeave.No;
            _alliesDeclined = _alliesBackIn = _alliesHidden = _ownWasIn = false;
            _alliesNext = _alliesDeclinedAt = -1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckLeftToAllies()
        {
            if (Plan == null || _ending || _promptUnavailable || _promptMissing || _startTime < 0 || MissionTime - _startTime < FirstCheckSeconds
                || MessageBox == null || !GameFacts.Has(GameFacts.Prompt) || !BattleSides.HasAllies(Plan) || AiTestBattles.Owns(Plan))
                return;
            // (The no-enemy question first: with the enemy gone there is nothing to leave to anyone.)
            if (_endBox != null || _endPromptAt >= 0)
            {
                CloseAlliesPrompt();
                return;
            }
            // (Under the game's menus the box is taken down, and put back after if it still holds.)
            if (Singleton<InputHandler>.InstanceExists() && Singleton<InputHandler>.Instance.menuOpen)
            {
                if (_alliesBox != null)
                {
                    CloseAlliesPrompt();
                    _alliesHidden = true;
                }
                return;
            }
            float now = MissionTime;
            if (now < _alliesNext && !_alliesHidden)
                return;
            _alliesNext = now + AlliesLookSeconds;
            BattleExit.Readback read = ReadNow(null, null);
            BattleExit.LeaveVerdict verdict = BattleExit.Verdict(Plan, read);
            bool ownIn = BattleExit.OwnInTheFight(Plan, verdict);
            BattleExit.AlliedLeave ask = ownIn || OwnStillActing() ? BattleExit.AlliedLeave.No : BattleExit.LeaveToAllies(Plan, read, verdict, _ownWasIn);
            if (ownIn)
            {
                _ownWasIn = true;
                // (After Stay and watch: back in the fight, so a later way out of it is asked again.)
                if (_alliesDeclined)
                    _alliesBackIn = true;
            }
            if (ask == BattleExit.AlliedLeave.No)
            {
                if (_alliesBox != null)
                    Plugin.Log.LogInfo("Left to the allies: his command is in the fight again, the question withdrawn.");
                CloseAlliesPrompt();
                _alliesHidden = false;
                return;
            }
            if (_alliesDeclined)
            {
                if (!_alliesBackIn || now - _alliesDeclinedAt < AskAgainSeconds)
                    return;
                _alliesDeclined = _alliesBackIn = false;
            }
            if (_alliesBox != null && !_alliesHidden)
                return;
            _alliesHidden = false;
            _alliesAsked = ask;
            // (Time compression back to x1: the question is his to read.)
            if (GameTime.TimeCompression > 1)
                GameTime.StopTimeCompression();
            Plugin.Log.LogInfo($"Left to the allies: asked ({(ask == BattleExit.AlliedLeave.NothingLeft ? "nothing of his command left in the battle" : "his command out of the fight")}; "
                               + $"{verdict.OursFighting} allied unit(s) in {verdict.Groups.Count} group(s) still fighting, {BattleHours() * 60:0} min in).");
            ShowAlliesPrompt();
        }

        // Whether he still acts in the battle though no unit of his is in reach of the enemy: a weapon of his in flight, an enemy weapon in
        // flight at a unit of his, or his carrier's own aircraft (not campaign units; not helicopters) aloft and not going home.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool OwnStillActing()
        {
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            Taskforce mine = Globals._playerTaskforce;
            if (mine == null)
                return false;
            bool targets = GameFacts.Has(GameFacts.InFlight);
            foreach (WeaponBase weapon in objects._listOfAllWeapons)
            {
                if (weapon == null || weapon.IsDestroyed || weapon._ap == null || !IsShot(weapon._ap._type))
                    continue;
                if (weapon._taskforce == mine)
                    return true;
                if (!targets || !Enemy(weapon._taskforce))
                    continue;
                try
                {
                    ObjectBase target = weapon.CurrentIntendedTargetObject ?? weapon.CurrentTarget;
                    if (target != null && !target.IsDestroyed && target._taskforce == mine)
                        return true;
                }
                catch (Exception)
                {
                    // (A weapon whose target can't be read goes for nothing, as in InFlight.)
                }
            }
            return objects._listOfAllAircraftObjects.Any(a => a != null && !a.IsDestroyed && string.IsNullOrEmpty(a._campaignTag) && a._taskforce == mine
                                                              && BattleExit.AircraftCounts(InFlight(a), a is Helicopter) && !GoingOut(a) && !LeaderGoingOut(a));
        }

        private static void ShowAlliesPrompt()
        {
            try
            {
                object box = Activator.CreateInstance(MessageBox);
                Traverse t = Traverse.Create(box);
                t.Property("MessageBoxType").SetValue(MessageBoxType.Info);
                t.Property("Header").SetValue("Your command is out of the fight");
                t.Property("Message").SetValue(
                    (_alliesAsked == BattleExit.AlliedLeave.NothingLeft
                        ? "Nothing of your command is left in this battle."
                        : "No unit of your command is within reach of the enemy or under attack.")
                    + " The allied commanders fight on.\n\nLeave the battle to them, and their fight is auto-resolved to its end, or stay and watch.");
                t.Property("AcknowledgeCommandLabel").SetValue("Leave battle");
                t.Property("CancelCommandLabel").SetValue("Stay and watch");
                t.Property("AcknowledgeCommand").SetValue(new DelegateCommand(_ =>
                {
                    Plugin.Log.LogInfo("Left to the allies: he leaves the battle.");
                    CloseAlliesPrompt();
                    EndBattle();
                }));
                t.Property("CancelCommand").SetValue(new DelegateCommand(_ =>
                {
                    Plugin.Log.LogInfo("Left to the allies: he stays and watches.");
                    _alliesDeclined = true;
                    _alliesBackIn = false;
                    _alliesDeclinedAt = MissionTime;
                    CloseAlliesPrompt();
                }));
                _alliesBox = box;
                WindowHostCommands.OpenWindowCommand.Execute(box, MainGameView.Instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"The question to leave the battle to the allies not shown ({e.Message}): it is left from the pause menu only.");
                _alliesBox = null;
                // (Not asked again in this battle, as a no-enemy question that failed to show.)
                _alliesDeclined = true;
                _alliesBackIn = false;
                _alliesDeclinedAt = float.MaxValue;
            }
        }

        private static void CloseAlliesPrompt()
        {
            object box = _alliesBox;
            _alliesBox = null;
            if (box == null)
                return;
            try
            {
                WindowHostCommands.CloseWindowCommand.Execute(box, MainGameView.Instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"The question to leave the battle to the allies not closed: {e.Message}");
            }
        }
    }
}
