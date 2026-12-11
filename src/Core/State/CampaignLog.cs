using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.State
{
    // (0.25, Batch 10: a detailed, separate sub-panel in the Victory panel: the loss log, the kill log and the unit honours
    // table) The campaign's record unit by unit, for the player's side, written where a result is applied (Sim/CampaignLogs: a battle
    // played or auto-resolved and a landing's, Battles.Apply; an air strike on a base, BaseStrikes; and our units lost outside a
    // battle: run dry, with no carrier or airfield left, trapped in a port that fell, aloft when their carrier sank). Every unit of
    // ours is kept by its own id, never by its name (the campaign stats lost a sunk unit when a
    // unit was respawned with the exact same name: the recap's top units were kept by name, so a rebuilt Knox FF-1052 took over the
    // sunk one's kills and she left the list): a ship by her hull's id ("S12"), a squadron by its id ("Q40"), a carrier's air wing by
    // her hull's id ("W12"). An older save starts it empty (Counted against the war's figures says so), as the recap does.
    internal sealed class CampaignLog
    {
        // The most entries each log keeps (a long campaign destroys thousands of units, though each entry is one event's units of a
        // kind and class: "4 × MiG-23"); the oldest go first, counted in Dropped.
        public const int MaxEntries = 2000;

        // Our units lost, and the enemy's destroyed by us, oldest first.
        public readonly List<LogEntry> Losses = new List<LogEntry>();
        public readonly List<LogEntry> Kills = new List<LogEntry>();
        public int LossesDropped, KillsDropped;
        // Our ships and squadrons (and carriers' air wings) that fought or scored, by their key (UnitHonours.Key).
        public readonly Dictionary<string, UnitHonours> Honours = new Dictionary<string, UnitHonours>();
        // How many results (battles and air strikes of ours) are in it: fewer than the war's figures in an older save.
        public int Counted;
        // Numbers each entry (LogEntry.Seq: the panel keeps a row by it) and goes up at each change (the panel's signature).
        public int Next = 1, Version;

        public const string ShipKey = "S", SquadronKey = "Q", WingKey = "W";

        // (Batch 10) While a battle's result is applied (Sim/CampaignLogs.Begin, Battles.Apply): its name and
        // place, and our losses it brings about outside the battle itself (aircraft run dry after it, flights aloft with a carrier
        // sunk in it), held to be written after the battle's own lines and named after it (CampaignLogs.End). Not saved.
        [NonSerialized] public string DuringEvent;
        [NonSerialized] public List<LogEntry> Held;
        // ((Rework Q1.4) And its engagement's id, for those losses' Report. Not saved.)
        [NonSerialized] public int DuringEngagement;

        public void Add(List<LogEntry> into, LogEntry entry)
        {
            entry.Seq = Next++;
            into.Add(entry);
            if (into.Count > MaxEntries)
            {
                int over = into.Count - MaxEntries;
                into.RemoveRange(0, over);
                if (into == Losses)
                    LossesDropped += over;
                else
                    KillsDropped += over;
            }
            Version++;
        }
    }

    // One line of a log: an event's units of one kind and class (a ship is a line of her own; aircraft "2 × F-14A (VF-21)").
    internal sealed class LogEntry
    {
        public int Seq;
        public DateTime When;
        public RecapKind Kind;
        public int Count = 1;
        // Ours: the ship's name, or the aircraft's or land unit's type. The enemy's: as the battle's report named it, its type once
        // identified, "Unidentified aircraft" under the fog (Scoring.UnidentifiedName); a ship or submarine sunk
        // always her type, whatever the report showed (Recaps.SunkIsKnown).
        public string Name;
        // Its class (a ship's: "Knox"); empty where Name is the type already, or under the fog.
        public string Class;
        // Ours: whose it was ("VF-21", "Enterprise air wing", "DESRON 15", "Sasebo defences", "parked at Misawa AB"); empty for none.
        public string Unit;
        // Ours: the honours key of the unit it was (UnitHonours.Key), null for none (a land unit, a field's parked aircraft).
        public string UnitKey;
        // Where ("40 nm from Sasebo", "Longtian") and what cost it ("Battle", "Our air strike on Longtian", "Ran out of fuel").
        public string Place, Event;
        // The enemy's: who of ours got the kills of that kind in that event ("Knox FF-1052 × 2, VF-84"); empty for none.
        public string Credit;
        // ((Rework Q1.4, the Victory window's log tables: the game's profile and flag per line, Report where its battle's report is kept) The
        // unit file of what was lost or destroyed and its nation (the enemy's: only where its name is its type, so once identified, or a
        // ship or submarine sunk; null for an aircraft or land unit under the fog, and in an older save's lines: the table's placeholder),
        // and the battle or strike it was in (its engagement's id, BattleReport.EngagementId; 0 outside one, and in an older save's lines).
        public string UnitIni, Nation;
        public int Engagement;
        // ((Sunk enemies become identified in the stats for the kills) The enemy's: what the battle's report
        // called it, where that is not Name: a ship or submarine sunk without being identified ("Unidentified ship"). The report's own
        // kill rows show this, so the report never names what its losses column doesn't (UI/Report/BattleReportViewModel); null where the
        // two are the same, and in an older save's lines.
        public string SeenAs;
    }

    // One of our ships, squadrons or carriers' air wings: its kills (credited as the recap shares them: Sim/Recaps.Credit), the
    // weapons it fired, the battles and strikes it was in, and whether it was lost.
    internal sealed class UnitHonours
    {
        public string Key;
        public RecapKind Kind;
        public string Name;
        // Its class (a ship) or the aircraft types it flew ("F-14A, F/A-18A").
        public string Class;
        public int Kills, Battles;
        // The weapons it fired or let go, by name (missiles, torpedoes, bombs and rockets: Recaps.Counted).
        public readonly Dictionary<string, int> Weapons = new Dictionary<string, int>();
        // The last few battles and strikes it was in ("12 May: Battle, 40 nm from Sasebo"), newest last (FoughtKept).
        public readonly List<string> Fought = new List<string>();
        // When and how it was lost (a ship sunk, a squadron or air wing gone with its field or carrier); null while it stands.
        public DateTime? LostAt;
        public string LostIn;
        // The engagement it was last counted in, so that a battle counts once.
        public int LastEvent;
        // ((Rework Q1.4) Its picture and flag in the honours table: a ship's unit file, a squadron's or air wing's first type; its nation.
        // Null in an older save's records until it fights again: the table's placeholder.)
        public string UnitIni, Nation;

        public const int FoughtKept = 12;
    }
}
