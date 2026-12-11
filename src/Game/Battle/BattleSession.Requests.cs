using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The player's requests to the allies (Allied battle AI, package 3) ---------------------------------------------------------------------------
        // In a battle written with an allied side, the battle map's right-click menu on a unit (the game's MapUnitViewModel menu:
        // Patches/AllyRequestsPatch) gets, under the game's own rows:
        // - on a ship of an allied surface group the allied commander drives (its campaign tag a ship of the plan's, Allied, its group
        //   commanded; never a submarine, a field, an aircraft: a group's aircraft follow their group): a header with the group's name
        //   and its commander's title, then Ask to join me, Ask to hold back, Ask to withdraw, Own judgement, the group's current one
        //   ticked (AllyRequests.Current: Own judgement until asked);
        // - on a track the player's own table holds as hostile (his override counting) and the game draws as a surface ship: Ask the
        //   allies to attack this, to every allied group the commander drives, each answering for itself, refusals included. (Never by the unit behind the track: the fog
        //   of war; AllyMenuRows.)
        // The rows are shown while the mission has an allied side (_alliedWritten), its commander given back or not: a request to a
        // side whose commander is gone (given back to the game, the battle fallen back, no look of it yet) is answered "No answer from
        // <group>", so that the player learns why nothing happens. A click asks Core (AllyRequests.Answer: the rank rule, the escort's
        // and the landing's job, the track, the keep-clear rule on where his ships are now, FriendsNow) on the allied commander's last
        // look's picture (_alliedPicture), stores a request taken in the allied memory (AllyRequests.Ask), asks for an allied look at
        // once (_alliedLookAsked: WatchCommander), and tells the answer as the game's alert line about the group's leader, which the
        // event log keeps (TellInBattle). Each click has its own try: a failure there is logged once and answered "No answer from ...",
        // and marks no part of either commander failed.
        // Hold back's weapons tight (WeaponsTightLook): the group's ships set to the game's WeaponStatus.Tight, under which the game's
        // own unit AI fires only at what threatens the ship (AI.cs: a target not Free must be among its _threats; hostile aircraft by the
        // doctrine's own rule); the game's alert sets a ship Free again (AI.CheckForRaiseAlert), so it is set again every half second;
        // its status before put back on any other request, a group's request ended, the allied side given back or fallen back, and
        // (the surface commander stopping its plans (its part released, its helm failing): the requests are dropped then,
        // DropAlliedRequests). Nothing of it reaches the campaign (no readback reads a weapon status).
        private static BattlePicture _alliedPicture;
        private static bool _alliedLookAsked, _requestFailedTold, _tightFailed;
        // The ships held weapons tight, with their status before; those the allied memory wants so (refreshed at each allied look and
        // at a click).
        private static readonly Dictionary<ObjectBase, ObjectBase.WeaponStatus> TightShips = new Dictionary<ObjectBase, ObjectBase.WeaponStatus>();
        private static readonly HashSet<ObjectBase> TightWanted = new HashSet<ObjectBase>();

        private static void ResetRequests()
        {
            _alliedPicture = null;
            _alliedLookAsked = _requestFailedTold = _tightFailed = false;
            TightShips.Clear();
            TightWanted.Clear();
        }

        // Whether this battle has an allied side whose rows the map's menu may show (the patch's first, cheap test).
        internal static bool AllyMenuOn => _alliedWritten && Plan != null && GameFacts.Has(GameFacts.AllyRequests);

        // One row of the allied rows (the patch makes the game's ContextMenuItem of it): its words, the header (the group's name and its
        // commander's title, not a request), ticked or not, greyed (Disabled: no click), what a click does.
        internal sealed class AllyRow
        {
            public string Text;
            public bool Header, Ticked, Disabled;
            public Action Click;
        }

        private static readonly (AllyRequestKind Kind, string Text)[] GroupRows =
        {
            (AllyRequestKind.JoinMe, "Ask to join me"), (AllyRequestKind.HoldBack, "Ask to hold back"), (AllyRequestKind.Withdraw, "Ask to withdraw"),
            (AllyRequestKind.OwnJudgement, "Own judgement"),
        };

        // The allied rows for a map unit (`vehicle`: the player's table's track on it); null: none (the class comment's rules).
        // ((The fog of war)The attack row by his own track alone (AttackRowOffered): his table's relation to it (Hostile,
        // his own override counting) and the symbol the game draws for it (a surface track); never the side, kind or class of the unit
        // behind it. The click carries that unit's campaign tag as its identity only (the key the allied table holds a track under):
        // what the allies' own table believes decides the answer (AllyRequests.Answer: "No track on that contact yet" for what it does
        // not hold as a target). The group rows are an ally's, whose own reports his table holds (the mission shares the sensor
        // picture): by the unit itself.)
        // (While the group carries out his Attack this: a greyed,
        // ticked row "Attacking track N" above the four, none of them ticked; gone once the attack ends (AllyRequests.AttackingRow).)
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static List<AllyRow> AllyMenuRows(Vehicle vehicle)
        {
            if (!AllyMenuOn || vehicle == null)
                return null;
            if (AttackRowOffered(vehicle))
            {
                string target = TrackTag(vehicle);
                int track = vehicle.Id;
                return new List<AllyRow> { new AllyRow { Text = "Ask the allies to attack this", Click = () => AskAttack(target, track) } };
            }
            ObjectBase unit = vehicle.BaseObject;
            if ((object)unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || unit is Submarine)
                return null;
            string tag = unit._campaignTag;
            BattleUnit planned = Plan.Units.FirstOrDefault(u => u.Tag == tag);
            if (planned == null || planned.Kind != BattleUnitKind.Ship)
                return null;
            if (Allies(unit) && planned.Allied && planned.TaskForce != null && _commanded != null && _commanded.Contains(planned.GroupId))
            {
                int group = planned.GroupId;
                string name = planned.GroupName ?? planned.TaskForce.Name;
                CommanderMemory memory = Commanders.TryGetValue(AlliedKeyNow ?? "", out CommanderMemory allied) ? allied : null;
                AllyRequestKind current = AllyRequests.Current(memory, group);
                var rows = new List<AllyRow> { new AllyRow { Text = AllyRequests.Header(CampaignSession.Sim?.State, planned.TaskForce, name), Header = true } };
                if (AllyRequests.AttackingRow(memory, group) is string attacking)
                    rows.Add(new AllyRow { Text = attacking, Ticked = true, Disabled = true });
                foreach (var (kind, text) in GroupRows)
                {
                    AllyRequestKind asked = kind;
                    rows.Add(new AllyRow { Text = text, Ticked = kind == current, Click = () => AskAlly(group, asked) });
                }
                return rows;
            }
            return null;
        }

        // The attack row's test: the player's own track alone.
        private static bool AttackRowOffered(Vehicle track) => track.CurrentRelationship() == RelationsState.Hostile && track.GetMapType() == SeapowerUI.MapVisualType.Surface;

        // The campaign tag a track stands for: an identity for the allies' table, never read for a side.
        private static string TrackTag(Vehicle track) => track.BaseObject?._campaignTag;

        private static double RequestMinutes => _startTime < 0 ? 0 : (MissionTime - _startTime) / 60.0;

        // The allied groups the commander drives, by group id (their first unit of the plan, the leader of each first).
        private static List<BattleUnit> AlliedGroups() =>
            Plan == null || _commanded == null ? new List<BattleUnit>()
                : Plan.Units.Where(u => u.Allied && u.Kind == BattleUnitKind.Ship && u.TaskForce != null && _commanded.Contains(u.GroupId))
                    .GroupBy(u => u.GroupId).Select(g => g.OrderBy(u => u.ShipIndex).First()).OrderBy(u => u.GroupId).ToList();

        // (The menu's group rows) One request to one allied group.
        private static void AskAlly(int groupId, AllyRequestKind kind)
        {
            BattleUnit first = null;
            try
            {
                first = AlliedGroups().FirstOrDefault(u => u.GroupId == groupId);
                if (first != null)
                    Answer(first, new AllyRequest { Kind = kind });
            }
            catch (Exception e)
            {
                RequestFailed(e, first);
            }
        }

        // (The menu's contact row) Attack this, to every allied group the commander drives, each answering for itself (its own try).
        private static void AskAttack(string targetTag, int track)
        {
            List<BattleUnit> groups;
            try
            {
                groups = AlliedGroups();
            }
            catch (Exception e)
            {
                RequestFailed(e, null);
                return;
            }
            foreach (BattleUnit first in groups)
                try
                {
                    Answer(first, new AllyRequest { Kind = AllyRequestKind.Attack, TargetKey = targetTag, Track = track });
                }
                catch (Exception e)
                {
                    RequestFailed(e, first);
                }
        }

        // A group's answer to a request, told and stored. No allied commander to ask (given back, fallen back, the surface groups' helm
        // given back, no look of it yet, the group gone from its picture): "No answer from <group>".
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Answer(BattleUnit first, AllyRequest request)
        {
            string name = first.GroupName ?? first.TaskForce.Name, key = AlliedKeyNow;
            CampaignState state = CampaignSession.Sim?.State;
            GroupPicture group = _alliedPicture?.Group(first.GroupId);
            ObjectBase leader = LeaderOf(first.GroupId, group);
            if (key == null || !AlliesCommanded || _fellBack || !CommanderOn || state == null || group == null || group.Units.Count == 0 || !Commanders.TryGetValue(key, out CommanderMemory memory))
            {
                TellInBattle(leader, AllyRequests.Words(AllyReply.NoAnswer, name, name));
                Plugin.Log.LogInfo($"{AlliedPrefix}{RequestMinutes:0} min: the player asks {name}: {request.Kind}; no answer (no allied commander to take it).");
                return;
            }
            Seniority rank = AllyRequests.Seniority(state, first.TaskForce);
            AllyAnswer answer = AllyRequests.Answer(request, _alliedPicture, group, rank, FriendsNow(key), memory, memory.PlayerFlagship, memory.PlayerFlagshipGroup);
            if (answer.Accepted)
            {
                AllyRequests.Ask(memory, first.GroupId, request);
                // (Carried out within seconds: an allied look now, and its ships' weapon status at once.)
                _alliedLookAsked = true;
                RefreshTight(memory);
            }
            string words = AllyRequests.Words(answer.Reply, AllyRequests.Speaker(state, first.TaskForce, name), name, request.Track);
            TellInBattle(leader, words);
            Plugin.Log.LogInfo($"{AlliedPrefix}{RequestMinutes:0} min: the player asks {name}: {request.Kind}{(request.TargetKey != null ? $" on {request.TargetKey}" : "")} "
                               + $"(its commander {rank.ToString().ToLowerInvariant()} to him): {(answer.Accepted ? "taken" : "refused")}: \"{words}\".");
        }

        // The group's leader in the game (the picture's, else the first of its ships afloat), for the alert line; null: none.
        private static ObjectBase LeaderOf(int groupId, GroupPicture group)
        {
            var tags = new HashSet<string>(group?.Leader != null ? new[] { group.Leader.Tag } : Plan.Units.Where(u => u.GroupId == groupId).OrderBy(u => u.ShipIndex).Select(u => u.Tag));
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (unit != null && !unit.IsDestroyed && unit._campaignTag != null && tags.Contains(unit._campaignTag))
                    return unit;
            return null;
        }

        // A request's failure: logged once, "No answer from <group>" (no part of either commander marked failed).
        private static void RequestFailed(Exception e, BattleUnit first)
        {
            if (!_requestFailedTold)
                Plugin.Log.LogWarning($"{AlliedPrefix}a request of the player's to the allies failed ({e}); answered \"no answer\".");
            _requestFailedTold = true;
            string name = first?.GroupName ?? first?.TaskForce?.Name;
            if (name != null)
                try { TellInBattle(null, AllyRequests.Words(AllyReply.NoAnswer, name, name)); } catch (Exception) { }
        }

        // (The allied side's look, stage 0) Its picture kept for the answers between two looks; the player's Career flagship read once.
        private static void NoteAlliedPicture(BattlePicture picture, CommanderMemory memory)
        {
            _alliedPicture = picture;
            if (memory.PlayerFlagship != null || memory.PlayerFlagshipGroup != 0)
                return;
            (string Tag, int GroupId)? flagship = AllyRequests.FlagshipOf(CampaignSession.Sim?.State, Plan);
            // (None in this battle: -1, not looked for again.)
            (memory.PlayerFlagship, memory.PlayerFlagshipGroup) = flagship.HasValue ? (flagship.Value.Tag, flagship.Value.GroupId) : ((string)null, -1);
        }

        // --- Hold back's weapons tight -------------------------------------------------------------------------------------------------

        private const string TightPart = "holding the allies' ships weapons tight (the player's Hold back)";

        // (The allies' requests dropped wherever the surface commander stops planning (GiveBackSurface: the surface
        // part released, its helm failing, the whole battle falling back; CommanderOn false from then): no plan carries a request out
        // any more, so none is kept. The menu ticks Own judgement again, the salvo planner counts the groups held back as shooters
        // again, and their ships are given their weapon status back at once (and by WeaponsTightLook should that fail). Its own try.)
        private static void DropAlliedRequests(string why)
        {
            try
            {
                TightWanted.Clear();
                if (AlliedKeyNow is string key && Commanders.TryGetValue(key, out CommanderMemory memory) && memory.Requests.Count > 0)
                {
                    memory.Requests.Clear();
                    Plugin.Log.LogInfo($"{AlliedPrefix}the player's requests to the allies dropped ({why}): each group on its own judgement.");
                }
                HoldTight();
            }
            catch (Exception e)
            {
                if (!_requestFailedTold)
                    Plugin.Log.LogWarning($"{AlliedPrefix}dropping the player's requests failed ({e.GetBaseException().Message}).");
                _requestFailedTold = true;
            }
        }

        // The ships the allied memory wants weapons tight: those afloat of every group held back (none once the surface commander has
        // stopped planning: CommanderOn).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RefreshTight(CommanderMemory memory)
        {
            TightWanted.Clear();
            if (_tightFailed || !AlliesCommanded || !CommanderOn || memory == null || !GameFacts.Has(GameFacts.AllyWeaponsTight))
                return;
            var held = new HashSet<string>(Plan.Units.Where(u => u.Allied && u.Kind == BattleUnitKind.Ship && AllyRequests.HoldsFire(memory, u.GroupId)).Select(u => u.Tag));
            if (held.Count == 0)
                return;
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (unit != null && !unit.IsDestroyed && unit._campaignTag != null && held.Contains(unit._campaignTag))
                    TightWanted.Add(unit);
        }

        // (The Watcher, every half second) The wanted ships set Tight again (the game's alert sets them Free), the others given back
        // their status. Nothing without either. Its own failure: given back, logged once, no weapons tight for the battle.
        private static void WeaponsTightLook()
        {
            if (TightShips.Count == 0 && TightWanted.Count == 0)
                return;
            try
            {
                if (!AlliesCommanded || _fellBack || !CommanderOn)
                    TightWanted.Clear();
                HoldTight();
            }
            catch (Exception e)
            {
                _tightFailed = true;
                TightWanted.Clear();
                if (!HasFailed(TightPart))
                    Plugin.Log.LogWarning($"{AlliedPrefix}{TightPart} failed ({e.GetBaseException().Message}): the ships held back fire as the game's AI lets them.");
                FailedOnce.Add(TightPart);
                try { HoldTight(); } catch (Exception) { TightShips.Clear(); }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldTight()
        {
            foreach (ObjectBase ship in TightWanted)
            {
                if ((object)ship == null || ship.IsDestroyed)
                    continue;
                // (Its status as it was, Tight included: given back as it was.)
                if (!TightShips.ContainsKey(ship))
                    TightShips[ship] = ship._weaponStatus;
                if (ship._weaponStatus != ObjectBase.WeaponStatus.Tight)
                    ship.SetWeaponStatus(ObjectBase.WeaponStatus.Tight);
            }
            foreach (KeyValuePair<ObjectBase, ObjectBase.WeaponStatus> was in TightShips.Where(s => !TightWanted.Contains(s.Key)).ToList())
            {
                TightShips.Remove(was.Key);
                if ((object)was.Key != null && !was.Key.IsDestroyed && was.Key._weaponStatus != was.Value)
                    was.Key.SetWeaponStatus(was.Value);
            }
        }
    }
}
