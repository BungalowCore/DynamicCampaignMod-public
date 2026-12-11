using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.State
{
    // (Rework M1e, Career mode) The player's commander's service record, saved with
    // the campaign (CampaignState.Service; empty in an older save): his awards (each with its date, deed, battle and the units it went to), the
    // posts he held, the promotions and reliefs (M1b fills them: Sim/Awards.Promoted, Relieved), and his battles' figures (his command's only).
    // Kept in Theatre Commander too (role-play and record), where its points unlock nothing. Sim/Awards writes it.
    internal sealed class ServiceRecord
    {
        public readonly List<Award> Awards = new List<Award>();
        public int NextAwardId = 1;
        public readonly List<PostHeld> Posts = new List<PostHeld>();
        public readonly List<ServiceEvent> Events = new List<ServiceEvent>();
        // His command's battles (air strikes not counted), and what it sank, shot down and lost in them.
        public int Battles, Won, Lost, ShipsSunk, AircraftDowned, ShipsLost, AircraftLost;
        // (The rules' running counts, Sim/Awards.Tick.) Hours of service counted towards the next service ribbon (at sea for a task force post),
        // when they were last counted; the start of the run of days engaged without a ship lost (the Meritorious Service Medal), his command's
        // battles in it; the enemy's shipping his command sank on the lanes towards the next Achievement Medal (t); when an award limited in
        // time was last given ("ally:<nation>": each ally's, "held:<base>": a base held against a landing).
        public double ServiceHours;
        public DateTime Counted;
        public DateTime StreakFrom;
        public int StreakBattles;
        public double RaidTonnes;
        public readonly Dictionary<string, DateTime> LastGiven = new Dictionary<string, DateTime>();
        // (Opened: seen once by Sim/Awards.Open. Inherited: opened in a war already under way (an older save), so its first
        // battle is not the career's first: no Combat Action Ribbon.)
        public bool Opened, Inherited;
        // ((Rework SAR) The survivors his command picked up in played battles (each battle's promotion points counted
        // afresh from its own: Rescues.Credit). 0 in an older save.)
        public int Rescued;

        // The awards not yet shown (the citation pop-up: oldest first).
        public Award NextUnshown => Awards.FirstOrDefault(a => !a.Shown);
        // ((Rework SAR) His awards' points, and the points his rescues brought (each a ServiceEvent "rescue" with its Points).)
        public int Points => Awards.Sum(a => a.Points) + Events.Sum(e => e.Points);
    }

    // One award: what (its AwardBook id and kind), its name in his navy and points as given, when, for what (the citation's deed text, the
    // place or battle), his title then, the citation's wording, and the task forces a unit award went to (by id and name, for the task force's
    // details). Shown: its citation has been read.
    internal sealed class Award
    {
        public int Id;
        public string AwardId, Kind, Name;
        public int Points;
        public DateTime At;
        public string Deed, Where;
        // The battle it was for (BattleReport.EngagementId), 0 for none.
        public int Battle;
        public string Recipient;
        public string NavyId, Issuer, Issuance, Signatory;
        // ((Signatures on medals and ribbons: the lesser ones by his direct superior, the top
        // ones by the office) His direct superior when it was given, for the awards he signs (Sim/Awards.SuperiorSigns): "RADM Eugene Dorsey",
        // "Commander Northern South China Sea sector". Null: the office signs (Signatory), an older save's award too.
        public string SignedBy, SignedAs;
        public readonly List<int> UnitIds = new List<int>();
        public string UnitNames;
        public bool Shown;
    }

    // A post he held, from when to when (To null: his post now).
    internal sealed class PostHeld
    {
        public int NodeId;
        public string Name;
        public CommandLevel Level;
        public string Rank;
        public DateTime From;
        public DateTime? To;
    }

    // (M1b's hooks) A promotion or a relief, with its date and line.
    internal sealed class ServiceEvent
    {
        public DateTime At;
        public string Kind, Text;
        // ((Rework SAR) The promotion points it brought: a "rescue" line's (Sim/Rescues.Credit); 0 for any other, and in an
        // older save.)
        public int Points;
    }

    // ((Rework M1g-2) One line of the Career panel's service log (Sim/Awards.Log, not saved): when, what, the points an award
    // brought (0 else) and the award itself (its citation opens from the line).
    internal sealed class ServiceLogEntry
    {
        public const string AwardKind = "award", Post = "post", Event = "event";
        public DateTime At;
        public string Kind, Text;
        public int Points;
        public Award Award;
    }
}
