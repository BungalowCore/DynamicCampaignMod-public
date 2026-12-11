using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;

namespace DynamicCampaignMod.Game.Battle
{
    // (0.25, Battle AI overhaul, package J: the debrief's "enemy intentions") While a played
    // battle with the Battle AI on runs (not a Battle AI test: its own report, package G), the mod's log lines are fed to a Core/BattleAI/
    // EnemyIntentions (the commanders' decision log, "Battle AI: N min: ..."; locked, bounded); at the debrief's exit, once the result is
    // in the campaign (BattleExit.Leave wrote the battle's report), its Summary goes into that report (BattleReport.Intentions: "ENEMY
    // INTENTIONS" in the battle report on the map, UI/Report). A restart starts it afresh; a battle dropped any other way (Reset) leaves
    // nothing. Never in the way of the log itself, nor of the result: each part in its own try.
    internal static partial class BattleSession
    {
        private static readonly object IntentionsLock = new object();
        private static EnemyIntentions _intentions;

        private static void StartIntentions(BattlePlan plan)
        {
            StopIntentions();
            if (_commanded == null || plan == null || AiTestBattles.Owns(plan))
                return;
            lock (IntentionsLock)
                _intentions = new EnemyIntentions();
            Plugin.Log.LogEvent += OnIntentionLog;
        }

        private static void StopIntentions()
        {
            Plugin.Log.LogEvent -= OnIntentionLog;
            lock (IntentionsLock)
                _intentions = null;
        }

        private static void OnIntentionLog(object sender, LogEventArgs e)
        {
            try
            {
                if ((e.Level & LogLevel.Info) == 0)
                    return;
                lock (IntentionsLock)
                    _intentions?.Add(e.Data?.ToString());
            }
            catch
            {
                // (Never in the way of the log itself.)
            }
        }

        // (OnDebriefExit, the result applied) The enemy's intentions into the battle's report; the capture stopped.
        private static void NoteIntentions(BattlePlan plan)
        {
            EnemyIntentions log;
            lock (IntentionsLock)
                log = _intentions;
            StopIntentions();
            if (log == null || log.Count == 0)
                return;
            try
            {
                Core.Data.IUnitCatalog catalog = CampaignSession.Sim.Catalog;
                List<string> lines = log.Summary(plan.Engagement.At, ini => Name(catalog, ini));
                BattleReport report = CampaignSession.Sim.State.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
                if (report == null || lines.Count == 0)
                    return;
                report.Intentions.Clear();
                report.Intentions.AddRange(lines);
                Plugin.Log.LogInfo($"Battle report: the enemy's intentions, {lines.Count} line(s) from {log.Count} decision(s) of its commanders"
                                   + (log.Dropped > 0 ? $" ({log.Dropped} more not kept)" : "") + ".");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle report: the enemy's intentions not written: {e.Message}");
            }
        }

        // A unit or aircraft type's display name (the catalogue's; the type as logged when it has none).
        private static string Name(Core.Data.IUnitCatalog catalog, string ini)
        {
            try
            {
                return catalog?.Aircraft(ini)?.DisplayName ?? catalog?.DisplayName(ini) ?? ini;
            }
            catch (Exception)
            {
                return ini;
            }
        }
    }
}
