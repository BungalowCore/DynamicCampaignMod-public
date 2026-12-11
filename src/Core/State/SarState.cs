using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.State
{
    // (Rework SAR: SAR rewards in battle) What the battles' search and rescue left in the campaign, saved with it
    // (CampaignState.Sar; empty in an older save, which loads as before): the prisoners each side took (one record a crew: one unit's crew, an
    // aircraft's or a ship's, its people summed over every lift), the pending intelligence they gave (one record a battle at most: package O5
    // turns these into graded reports; until then they are only kept), and the commanders taken with their flagship's survivors. Sim/Rescues
    // writes it, after each played battle. The campaign-map rescue (the missions package J) is not here.
    internal sealed class SarState
    {
        public readonly List<Prisoner> Prisoners = new List<Prisoner>();
        public readonly List<PendingIntel> PendingIntel = new List<PendingIntel>();
        public readonly List<CapturedCommander> Commanders = new List<CapturedCommander>();
        public int NextPrisonerId = 1;
    }

    // One crew taken prisoner: who holds it (CaptorSideId) and whose it was, what it came from (the unit's ini and its class, when the raft's
    // origin was seen), how many (every lift of it summed), in which battle (BattleReport.EngagementId) and when, whether the battle's
    // intelligence roll covered it (IntelRolled) and whether it is the crew that gave the battle's intelligence (Intel: a PendingIntel made).
    internal sealed class Prisoner
    {
        public int Id;
        public string CaptorSideId, FromSideId;
        public string SourceIni, SourceName;
        public bool Aircrew;
        public int People;
        public int Battle;
        public DateTime At;
        public bool IntelRolled, Intel;
    }

    // (A minimal pending-intel record: side, source unit class, battle, time, rolled) What a battle's prisoners may tell: the side
    // that holds them (SideId), the side it is about, the class of unit the crew came from, the battle, when, the roll that made it, the
    // prisoner's id. Used: package O5 has turned it into a report (never set before O5).
    internal sealed class PendingIntel
    {
        public string SideId, AboutSideId;
        public string SourceClass;
        public int Battle;
        public DateTime At;
        public double Roll;
        public int PrisonerId;
        public bool Used = false;
        // ((Rework O5) The hours it was tried for a report that found no subject (Used once one is made, or after
        // IntelReports.PrisonerTries). 0 in an older save.)
        public int Tries;
    }

    // A commander taken with his flagship's survivors: by whom, from whom, as the record names him (an enemy group's commander has no name
    // before package O's dossiers: "the commander of the Kirov group"; the player's own named commander his title), his group (its campaign id
    // and name) and flagship, the player's commander's staff id (0: an enemy commander), the battle and when. ((Rework O5) An enemy
    // big group's named commander: his person's id in State/EnemyCommand's staff (the captor the player's side), his title in Title; 0 for an
    // unnamed one, and in an older save's records, which load as they were.)
    internal sealed class CapturedCommander
    {
        public string CaptorSideId, FromSideId;
        public string Title, Group, Flagship;
        public int TaskForceId;
        public int PersonId;
        public int Battle;
        public DateTime At;
    }

    // One pick-up in a played battle, as the game made it (ObjectBase.CheckForRaftPickUp, read by Game/Battle/BattleSession.
    // Rescue): which raft (the game's object id), which crew (one unit's crew, CrewId the id of the aircraft or ship it came from;
    // the raft's own id when its spawn wasn't seen), its ini, how many were taken from it, whose raft it was and whose the rescuer (the player's
    // side or not), the rescuer's campaign tag (an air wing's helicopter: its ship's; none: not a campaign unit), what the raft came from (by
    // campaign tag and ini; none when its spawning wasn't seen), whether it held aircrew, whether the pick-up was made under fire (Sim/Rescues.
    // UnderFireNm). The game's own count gives the battle's totals (BattlePlan.GameRescuedOurs, GameRescuedTheirs); these say only what the
    // game doesn't know.
    internal sealed class RaftPickup
    {
        public int RaftId, CrewId;
        public string RaftIni;
        public int People;
        public bool RaftOurs, RescuerOurs;
        public string RescuerTag;
        public string OriginTag, OriginIni;
        public bool Aircrew, UnderFire;
    }

    // ((Rework G11, CSAR) One crew a rescue order is about (AdmiraltyOrder.RescueCrews): an aircraft's or a ship's, as its briefing names it ("A-6E Intruder crew",
    // "Knox FF-1052"), its aircraft's flight or "ship's survivors", and what saving it pays in points.)
    internal sealed class RescueCrew
    {
        public bool Aircrew;
        public string Name, Whose;
        public int Points;
    }

    // A raft still holding people as the battle ended (its crew left behind, if the enemy holds the area: Sim/Rescues.EnemyHolds).
    internal sealed class RaftAdrift
    {
        public int RaftId, CrewId;
        public string RaftIni;
        public int People;
        public bool Ours;
        public string OriginTag, OriginIni;
        public bool Aircrew;
    }
}
