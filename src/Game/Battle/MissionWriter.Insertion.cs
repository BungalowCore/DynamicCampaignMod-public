using System.Collections.Generic;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Game.Battle
{
    // (Rework G8) A SEAL insertion in the mission file, as the probe played it (user/missions, "DCM G8 SEAL insertion probe"): the ring and its label, the
    // popup on station, the way-out ring, the local patrol on its line, the helicopter held back until the boat is detected, and the raft held back until the team
    // goes. The 5 minutes in the ring can't be written (a condition latches): BattleSession.Seal counts them and lets the "SEAL team away" trigger go.
    // A detection before the team goes blows it (the game's own UnitDetected, any boat of the list, once): the ring and the team's trigger disabled, the way out
    // opened without a victory in it. Popups only for the first and the last word, since a popup pauses the game.
    internal static partial class MissionWriter
    {
        internal const string SealTeamAway = "SEAL team away", SealCompromised = "SEAL compromised", SealWayOut = "SEAL way out";
        // ((1.0.3, B4: no exit ring after the team went) The WAY OUT ring shown while the raft is under way: the game draws a
        // ring only for a live trigger, and the way out itself is shut until the team is ashore (BattleSession.Seal, HoldWayOut). Its area and
        // label are the way out's, with no action: it only shows the ring, live from the team's going until the way out opens.)
        internal const string SealWayOutShown = "SEAL way out, shown";
        private const string SealRing = "SEAL ring", SealWayOutBlown = "SEAL way out, blown", SealHelicopter = "SEAL helicopter", SealBoatLost = "SEAL boat lost", SealBoatLostAfter = "SEAL boat lost, team away";
        private const string SealInsertObjective = "Insert", SealExfilObjective = "Exfil";
        // ((1.0.1) The raft's speed to the beach: Ahead Half.)
        internal const int RaftTelegraph = 2;
        private const string SealRingLabel = "SealRingLabel", SealWayOutLabel = "SealWayOutLabel", SealOnStationKey = "SealOnStation", SealAwayKey = "SealTeamAway", SealBlownKey = "SealCompromised";

        private static List<InsertionCraft> InsertionPatrols(Insertion job, IShipStores stores) =>
            job == null ? new List<InsertionCraft>() : job.Patrols.Where(p => stores == null || stores.Known(p.UnitIni)).ToList();

        private static InsertionCraft InsertionHelicopter(Insertion job, IShipStores stores) =>
            job?.Helicopter != null && (stores == null || stores.Known(job.Helicopter.UnitIni)) ? job.Helicopter : null;

        // Its triggers: the ring, the team away, the two ways out, the compromise, the boat lost before and after the team goes, (1.0.3) the way out's
        // ring shown, and the helicopter if it has one.
        private static int InsertionTriggers(Insertion job, IShipStores stores) => job == null ? 0 : InsertionHelicopter(job, stores) != null ? 9 : 8;

        private static void WriteInsertionTexts(StringBuilder ini, Insertion job)
        {
            string team = job.Team;
            ini.AppendLine($"Objective_{SealInsertObjective}={OneLine($"Hold in the ring until the {team} is away")}");
            ini.AppendLine($"Objective_{SealExfilObjective}={OneLine("Get out to the second ring")}");
            ini.AppendLine($"{SealRingLabel}={SealInsertions.RingLabel}");
            ini.AppendLine($"{SealWayOutLabel}={SealInsertions.WayOutLabel}");
            ini.AppendLine($"{SealOnStationKey}={Message("ON STATION", $"The boat is in the ring and the {team} is getting ready. Keep her in the ring for {SealInsertions.HoldMinutes} minutes. If the enemy finds her before they are away, the mission is blown.", "Continue")}");
            ini.AppendLine($"{SealAwayKey}={Message("TEAM AWAY", $"The {team} is away and heading for the beach. Get out: make for the ring marked WAY OUT. The battle ends there once they are ashore.", "Continue")}");
            ini.AppendLine($"{SealBlownKey}={Message("COMPROMISED", $"The enemy has found the boat. The {team} can't land now and the mission is off. Get out: make for the ring marked WAY OUT.", "Continue")}");
        }

        private static string Message(string caption, string text, string button) => $"{OneLine(caption)}|{OneLine(text)}|{OneLine(button)}";

        private static void WritePatrol(StringBuilder ini, string section, InsertionCraft craft, GeoPoint center)
        {
            ini.AppendLine($"[{section}]");
            ini.AppendLine($"Type={craft.UnitIni}");
            ini.AppendLine("VariantReference=Default");
            ini.AppendLine("CrewSkill=Trained");
            ini.AppendLine("WeaponStatus=Free");
            ini.AppendLine($"GeoPosition={F(craft.Start.Lat)},{F(GameLon(craft.Start.Lon))},0");
            ini.AppendLine($"Heading={F(GeoPoint.BearingDeg(craft.Start, craft.End), "0")}");
            ini.AppendLine("Telegraph=2");
            ini.AppendLine($"Waypoints={Point(craft.Start, "0", center)}|{Point(craft.End, "0", center)}|Loop");
            ini.AppendLine();
        }

        // Out of play until the team goes (Disabled; the trigger enables it, beside the boat).
        private static void WriteRaft(StringBuilder ini, string section, Insertion job)
        {
            ini.AppendLine($"[{section}]");
            ini.AppendLine("Type=all_assault_raft");
            ini.AppendLine($"VariantReference={job.RaftVariant}");
            ini.AppendLine($"LoadoutVariant={job.RaftLoadout}");
            ini.AppendLine("Disabled=True");
            ini.AppendLine("Controllable=False");
            ini.AppendLine("Telegraph=0");
            ini.AppendLine("Heading=90");
            ini.AppendLine($"GeoPosition={F(job.Ring.Lat)},{F(GameLon(job.Ring.Lon))},0");
            ini.AppendLine();
        }

        // Out of play until the boat is detected.
        private static void WriteHelicopter(StringBuilder ini, string section, InsertionCraft craft, GeoPoint center)
        {
            ini.AppendLine($"[{section}]");
            ini.AppendLine($"Type={craft.UnitIni}");
            ini.AppendLine($"LoadoutVariant={craft.Loadout}");
            ini.AppendLine("CrewSkill=Trained");
            ini.AppendLine("RadarsActive=True");
            ini.AppendLine("Disabled=True");
            ini.AppendLine($"GeoPosition={F(craft.Start.Lat)},{F(GameLon(craft.Start.Lon))},200");
            ini.AppendLine($"Heading={F(GeoPoint.BearingDeg(craft.Start, craft.End), "0")}");
            ini.AppendLine($"Waypoints={Point(craft.End, "200", center)}");
            ini.AppendLine("UnlimitedFuel=True");
            ini.AppendLine();
        }

        // Numbered from `n`.
        private static void WriteInsertion(StringBuilder ini, Insertion job, IShipStores stores, Dictionary<string, string> sectionOf, string raft, GeoPoint center, int n)
        {
            List<string> sections = job.Boats.Where(sectionOf.ContainsKey).Select(t => sectionOf[t]).ToList();
            string boats = string.Join(",", sections);
            int ring = n, away = n + 1, wayOut = n + 2, wayOutBlown = n + 3, blown = n + 4, lost = n + 5, lostAfter = n + 6, shown = n + 7;

            void Area(string label, GeoPoint at, double radius)
            {
                ini.AppendLine("Condition_Condition1_Type=UnitsInTheArea");
                ini.AppendLine($"Condition_Condition1_PositionNM={Point(at, "0", center)}");
                ini.AppendLine($"Condition_Condition1_AreaRadiusNM={F(radius)}");
                ini.AppendLine($"Condition_Condition1_AreaLabel={label}");
                ini.AppendLine("Condition_Condition1_AreaDisplaySide=Both");
                ini.AppendLine($"Condition_Condition1_Units={boats}");
                // (Any one boat of a group: left out, the game wants every one of them there, and one sunk would shut the way out for good.)
                ini.AppendLine("Condition_Condition1_MinimumUnits=1");
                ini.AppendLine("ConditionsCompleted=<Condition1>");
            }

            void Detected()
            {
                ini.AppendLine("Condition_Condition1_Type=UnitDetected");
                ini.AppendLine($"Condition_Condition1_Taskforce={Enemy}");
                ini.AppendLine($"Condition_Condition1_Units={boats}");
                ini.AppendLine("ConditionsCompleted=<Condition1>");
            }

            ini.AppendLine($"[Trigger{ring}]");
            ini.AppendLine($"Name={SealRing}");
            Area(SealRingLabel, job.Ring, SealInsertions.RingNm);
            ini.AppendLine($"Action_{Player}_Message={SealOnStationKey}");

            // (No condition: it fires once BattleSession.Seal enables it.)
            ini.AppendLine($"[Trigger{away}]");
            ini.AppendLine($"Name={SealTeamAway}");
            ini.AppendLine("Disabled=True");
            ini.AppendLine($"Action_{Player}_Message={SealAwayKey}");
            ini.AppendLine($"Action_ObjectivesCompleted={SealInsertObjective}");
            ini.AppendLine($"Action_DisableTriggers=Trigger{ring},Trigger{blown},Trigger{lost}");
            ini.AppendLine($"Action_EnableTriggers=Trigger{wayOut},Trigger{lostAfter},Trigger{shown}");
            if (raft != null)
            {
                ini.AppendLine($"Action_Units={raft}");
                ini.AppendLine("Action_SetEnabledStatus=True");
                ini.AppendLine("Action_PositionNM=0.1,0,0");
                ini.AppendLine($"Action_PositionRelativeTo={sections[0]}");
                ini.AppendLine("Action_TeleportToPosition=True");
                ini.AppendLine($"Action_UnitWaypoints={Point(job.Beach, "0", center)}");
                // ((1.0.1: the raft capsized at Ahead Full under time compression) Ahead Half; put in astern of the boat at the
                // moment it goes, BattleSession.Seal (the offset above the fallback, the map's east).)
                ini.AppendLine($"Action_UnitTelegraph={RaftTelegraph}");
            }

            ini.AppendLine($"[Trigger{wayOut}]");
            ini.AppendLine($"Name={SealWayOut}");
            ini.AppendLine("Disabled=True");
            Area(SealWayOutLabel, job.WayOut, SealInsertions.WayOutNm);
            ini.AppendLine($"Action_ObjectivesCompleted={SealExfilObjective}");
            ini.AppendLine($"Action_Victory={Player}");
            ini.AppendLine("Action_EndMission=True");

            ini.AppendLine($"[Trigger{wayOutBlown}]");
            ini.AppendLine($"Name={SealWayOutBlown}");
            ini.AppendLine("Disabled=True");
            Area(SealWayOutLabel, job.WayOut, SealInsertions.WayOutNm);
            ini.AppendLine($"Action_ObjectivesCompleted={SealExfilObjective}");
            ini.AppendLine($"Action_Victory={Enemy}");
            ini.AppendLine("Action_EndMission=True");

            ini.AppendLine($"[Trigger{blown}]");
            ini.AppendLine($"Name={SealCompromised}");
            Detected();
            ini.AppendLine($"Action_{Player}_Message={SealBlownKey}");
            ini.AppendLine($"Action_ObjectivesFailed={SealInsertObjective}");
            ini.AppendLine($"Action_DisableTriggers=Trigger{ring},Trigger{away}");
            ini.AppendLine($"Action_EnableTriggers=Trigger{wayOutBlown}");

            // (Two, as failing an objective overrides its having been done: the team's stays done once it has gone.)
            void Lost(int number, string name, string failed, bool disabled)
            {
                ini.AppendLine($"[Trigger{number}]");
                ini.AppendLine($"Name={name}");
                if (disabled)
                    ini.AppendLine("Disabled=True");
                ini.AppendLine("Condition_Condition1_Type=UnitDestroyed");
                ini.AppendLine($"Condition_Condition1_Units={boats}");
                ini.AppendLine("ConditionsCompleted=<Condition1>");
                ini.AppendLine($"Action_ObjectivesFailed={failed}");
                ini.AppendLine($"Action_Victory={Enemy}");
                ini.AppendLine("Action_EndMission=True");
            }

            Lost(lost, SealBoatLost, $"{SealInsertObjective},{SealExfilObjective}", disabled: false);
            Lost(lostAfter, SealBoatLostAfter, SealExfilObjective, disabled: true);

            // ((1.0.3, B4) The way out's ring, shown while the raft is under way: a marker as the game's own missions write one (pacific-strike-task-force
            // "03A Run Silent Run Deep", "Jackson Atoll marker": a Generic condition with an area and its label, no action), which nothing completes.)
            ini.AppendLine($"[Trigger{shown}]");
            ini.AppendLine($"Name={SealWayOutShown}");
            ini.AppendLine("Disabled=True");
            ini.AppendLine("Condition_Condition1_Type=Generic");
            ini.AppendLine($"Condition_Condition1_PositionNM={Point(job.WayOut, "0", center)}");
            ini.AppendLine($"Condition_Condition1_AreaRadiusNM={F(SealInsertions.WayOutNm)}");
            ini.AppendLine($"Condition_Condition1_AreaLabel={SealWayOutLabel}");
            ini.AppendLine("Condition_Condition1_AreaDisplaySide=Both");
            ini.AppendLine("ConditionsCompleted=<Condition1>");

            if (InsertionHelicopter(job, stores) != null)
            {
                ini.AppendLine($"[Trigger{shown + 1}]");
                ini.AppendLine($"Name={SealHelicopter}");
                Detected();
                ini.AppendLine($"Action_Units={Enemy}Helicopter1");
                ini.AppendLine("Action_SetEnabledStatus=True");
            }
        }
    }
}
