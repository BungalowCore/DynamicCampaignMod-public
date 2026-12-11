using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    // (Rework G8, G8b) The SEAL insertion's hold in the battle: what the mission file can't say (a condition latches, so "left the ring" is not
    // expressible). At each look the boats' place against the ring goes to the pure clock (Core/Sim/SealHold), its lines to the player in the message log, and when
    // the 5 minutes are up the written "SEAL team away" trigger, disabled and with no conditions, is let go (MissionWriter.Insertion). Everything else is the
    // mission's own triggers: the ring, the way out, the patrol's loop, the helicopter, the boat lost, and the detection that blows it ("SEAL compromised").
    // In the ring as the game's own ring has it (Condition's UnityDistance, unscaled degrees), so that the clock and the ring on the map never disagree.
    internal static partial class BattleSession
    {
        private const string SealPart = "watching the SEAL insertion's hold";
        private static SealHold _sealHold;
        // ((1.0.1) The team's raft once it is away, watched until it reaches the beach (null: none, or settled).)
        private static ObjectBase _sealRaft;
        // ((1.0.1 seal) Its way in, when it counts as ashore (Core/Sim/RaftWatch: at the beach, stalled on the coast or long enough).)
        private static RaftWatch _raftWatch;
        // How far astern of the boat the raft is put in the water (nm).
        private const float RaftAsternNm = 0.1f;

        private static void ResetSeal()
        {
            _sealHold = Plan?.Engagement?.Insertion != null ? new SealHold() : null;
            _sealRaft = null;
            _raftWatch = null;
            // ((1.0.1 seal) A Restart from the debrief: the abandoned attempt's team away, blown, raft lost or underway gone.)
            Plan?.Engagement?.Insertion?.Restart();
        }

        // (Watcher, each look; compiled against none of the game's members, so that it can say so when they are gone.)
        private static void SealWatch()
        {
            if (_sealHold == null || HasFailed(SealPart))
                return;
            if (!GameFacts.Has(GameFacts.SealHold))
            {
                Failed(SealPart, new MissingMemberException("the mission's triggers can't be read with this game version"));
                TellInBattle(null, "The team's clock can't run with this version of the game. Leave the battle: the order stays open.");
                return;
            }
            try
            {
                SealLook();
            }
            catch (Exception e)
            {
                Failed(SealPart, e);
                // ((1.0.1 seal) The raft no longer watched: its way in not held against the team, the way out open; only
                // once the team is away and the run in not blown: before, the team's away trigger opens it (SealGaveUp); blown, the blown way out is the one.)
                if (Plan?.Engagement?.Insertion is Insertion job)
                {
                    job.RaftUnderway = false;
                    if (job.TeamAway && !job.Blown)
                        try { HoldWayOut(false); } catch (Exception) { }
                }
                try { SealGaveUp(); } catch (Exception) { }
            }
        }

        private static SeaPower.Trigger SealTrigger(string name) => Singleton<MissionManager>.Instance._triggers.FirstOrDefault(t => t != null && t.Name == name);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SealLook()
        {
            Insertion job = Plan.Engagement.Insertion;
            WatchRaft(job);
            var tags = new HashSet<string>(job.Boats);
            List<ObjectBase> boats = Singleton<ObjectsManager>.Instance._listOfAllUnits
                .Where(u => u != null && !u.IsDestroyed && !string.IsNullOrEmpty(u._campaignTag) && tags.Contains(u._campaignTag)).ToList();
            // (All lost: the mission's own trigger ends it.)
            if (boats.Count == 0)
                return;
            GeoPosition ring = GameGeo.Position(job.Ring);
            ObjectBase inRing = boats.FirstOrDefault(b => b._geoPosition.UnityDistance(ring) <= SealInsertions.RingNm * GameUnitsPerNm);
            bool wasBlown = _sealHold.Blown, wasAway = _sealHold.Away;
            var (teamGoes, lines) = _sealHold.Look(MissionTime, (object)inRing != null, SealTrigger(MissionWriter.SealCompromised)?._completed == true);
            foreach (string line in lines)
                TellInBattle(boats[0], line);
            // ((Rework G8, the campaign side) What the campaign reads as the battle is applied: Admiralty.SealResult.)
            job.Blown |= _sealHold.Blown;
            job.TeamAway |= _sealHold.Away;
            if (_sealHold.Blown && !wasBlown)
                Plugin.Log.LogInfo($"SEAL insertion: compromised {MissionTime / 60:0.0} min in, {_sealHold.HeldSeconds:0} s held.");
            if (teamGoes && !wasAway)
            {
                Plugin.Log.LogInfo($"SEAL insertion: the {job.Team} is away, {MissionTime / 60:0.0} min in.");
                if (SealTrigger(MissionWriter.SealTeamAway) is SeaPower.Trigger away)
                {
                    // (The raft beside the boat that is there, not the group's first.)
                    away._actionPositionRelativeToObject = inRing;
                    // ((1.0.1: the raft capsized under time compression) Put in the water RaftAsternNm astern of her, not 0.1 nm
                    // east whatever her heading (the trigger's offset is the map's east, up, north, in nm, not turned with the boat); its
                    // speed is the mission's (MissionWriter.Insertion: Ahead Half).)
                    Vector3 ahead = inRing.transform.forward;
                    ahead.y = 0;
                    if (ahead.sqrMagnitude > 1e-6f)
                        away._actionRelativePositionNM = -ahead.normalized * RaftAsternNm;
                    _sealRaft = away._actionUnits.FirstOrDefault(u => (object)u != null);
                    _raftWatch = new RaftWatch();
                    job.RaftUnderway = (object)_sealRaft != null;
                    away.Disabled = false;
                }
            }
        }

        // ((1.0.1: a raft capsized with the SEALs lost still counted the op a success) The team's raft from the moment it
        // goes until it reaches the beach (within RaftWatch.BeachNm of it; or stalled on the coast short of it, or on its way
        // RaftWatch.MostMinutes): lost before that, the insertion failed (Insertion.TeamLost, read by Admiralty.SealResult), told once. Settled
        // either way, not watched again.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchRaft(Insertion job)
        {
            if ((object)_sealRaft == null || !job.TeamAway || job.TeamLost)
                return;
            if (_sealRaft == null || _sealRaft.IsDestroyed)
            {
                job.TeamLost = true;
                job.RaftUnderway = false;
                _sealRaft = null;
                HoldWayOut(false);
                Plugin.Log.LogInfo($"SEAL insertion: the {job.Team}'s raft lost before the beach, {MissionTime / 60:0.0} min in: the insertion failed.");
                TellInBattle(null, $"The {job.Team}'s raft is lost before it reached the beach: the insertion has failed. Get out.");
                return;
            }
            double toBeach = _sealRaft._geoPosition.UnityDistance(GameGeo.Position(job.Beach)) / GameUnitsPerNm;
            if ((_raftWatch ??= new RaftWatch()).Ashore(MissionTime, toBeach))
            {
                Plugin.Log.LogInfo($"SEAL insertion: the {job.Team} is ashore, {MissionTime / 60:0.0} min in, the raft {toBeach:0.00} nm from the beach's mark.");
                job.RaftUnderway = false;
                _sealRaft = null;
                HoldWayOut(false);
                TellInBattle(null, $"The {job.Team} is ashore: make for the ring marked WAY OUT.");
                return;
            }
            // ((1.0.1 seal: a battle left with the raft still on its way counts as no landing, Admiralty.SealResult) The way out
            // ending the battle stays shut until the team is ashore (the away trigger opened it).
            HoldWayOut(true);
        }

        // ((1.0.1 seal) The mission's way out (MissionWriter.SealWayOut, which ends the battle) shut or open.)
        // ((1.0.3, B4: no exit ring while the raft went in) Its marker, MissionWriter.SealWayOutShown, the other way: live while the way out
        // is shut, so that the ring stays on the map; gone once the way out opens and draws its own.)
        private static void HoldWayOut(bool shut)
        {
            if (SealTrigger(MissionWriter.SealWayOut) is SeaPower.Trigger wayOut && wayOut.Disabled != shut)
                wayOut.Disabled = shut;
            if (SealTrigger(MissionWriter.SealWayOutShown) is SeaPower.Trigger shown && shown.Disabled == shut)
                shown.Disabled = !shut;
        }

        // The look failed: the player, told to hold, would wait for ever, so the team goes now and the way out opens.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SealGaveUp()
        {
            if (_sealHold.Blown || _sealHold.Away)
                return;
            // ((Rework G8, the campaign side) The team goes: so the campaign reads it (Admiralty.SealResult), or it would read that they never went.)
            _sealHold.Away = true;
            if (Plan?.Engagement?.Insertion is Insertion job)
                job.TeamAway = true;
            TellInBattle(null, "The team's clock has failed: the team goes now.");
            if (SealTrigger(MissionWriter.SealTeamAway) is SeaPower.Trigger away)
                away.Disabled = false;
        }
    }
}
