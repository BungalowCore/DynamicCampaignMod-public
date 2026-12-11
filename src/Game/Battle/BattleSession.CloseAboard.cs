using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Sim;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- Ships close aboard (ships were ramming and sinking each other; Core/Sim/CloseAboard) -----------------------------
        // Evidence only, for the next battles' log; it orders nothing. Every CloseAboard.LookSeconds of the battle's clock.
        private static CloseAboard _closeAboard = new CloseAboard();
        private static float _closeNext = -1;
        private static readonly Dictionary<ObjectBase, (string Name, float At)> AboardLately = new Dictionary<ObjectBase, (string, float)>();

        private static void ResetCloseAboard()
        {
            _closeAboard = new CloseAboard();
            _closeNext = -1;
            AboardLately.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchCloseAboard()
        {
            if (Plan == null || _startTime < 0 || MissionTime < _closeNext)
                return;
            _closeNext = MissionTime + (float)CloseAboard.LookSeconds;
            var ships = new Dictionary<string, ObjectBase>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (unit is Vessel && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag))
                    ships[unit._campaignTag] = unit;
            foreach (var (a, b, nm) in _closeAboard.NewPairs(ships.ToDictionary(s => s.Key, s => PointOf(s.Value))))
            {
                Plugin.Log.LogInfo($"Close aboard at {BattleHours():0.00} h: {AboardLine(ships[a])} and {AboardLine(ships[b])}, {nm * 1852:0} m apart.");
                AboardLately[ships[a]] = (ships[a].getUIDAndName(), MissionTime);
                AboardLately[ships[b]] = (ships[b].getUIDAndName(), MissionTime);
            }
            foreach (KeyValuePair<ObjectBase, (string Name, float At)> ship in AboardLately.ToList())
            {
                bool lost = ship.Key == null || ship.Key.IsDestroyed;
                if (lost)
                    Plugin.Log.LogInfo($"Close aboard: {ship.Value.Name} destroyed {MissionTime - ship.Value.At:0} s after it came close aboard.");
                if (lost || MissionTime - ship.Value.At > CloseAboard.WatchSeconds)
                    AboardLately.Remove(ship.Key);
            }
        }

        private static string AboardLine(ObjectBase ship)
        {
            float damage = ship._totalDamagePoints < 0.1f ? 0 : 100 * ship._overallDamage / ship._totalDamagePoints;
            string side = Enemy(ship._taskforce) ? "enemy" : "ours";
            return $"{ship.getUIDAndName()} ({side}, {ship._velocityInKnots:0} kn, heading {ship.transform.eulerAngles.y:000}, {ship.StateMachine?.CurrentStateName ?? "no state"}, {damage:0} % damaged)";
        }
    }
}
