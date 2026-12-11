using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- Whose kill (Allied battle AI, package 4) ----------------
        // The battle report lists the allies' kills under their own names; they do not count for the player's medals and service record;
        // the battle is won or lost together and the side's renown and points stay as before. The readback says which units were
        // destroyed, never by whom; the game itself credits each kill to one side (game 0.9.3):
        // - a ship, a submarine, a unit ashore: to the side that did it most damage (ObjectBase.Info._damageByTaskforce, filled by every
        //   hit, the game's Blastzone), which its kill score takes as the unit is flagged destroyed (ObjectBase.setDestroyedFlag)
        //   and its debrief too (the game's MissionManager). Read here at that same moment (Patches/AlliedKillPatch:
        //   setDestroyedFlag), since a unit destroyed leaves the game's lists (ObjectsManager.removeObject) before the battle is left, and
        //   again at the exit for one still sinking there;
        // - an aircraft: no damage is kept for it (setDestroyedFlag: `if (!IsAirUnit)`); the kill score goes to the side of the hit that
        //   brought it down, by one of three ways: a warhead's blast (Blastzone.OnHitUnit: notifyOfHit, then `_taskforce._killScore`), a
        //   gun's or cannon's round (Projectile.ProcessCollision, with no blast) or a CIWS mount (WeaponSystemCIWS.InterceptAirTarget).
        //   Noted here at that hit (Patches/AlliedKillPatch: the aircraft not falling before it and falling after); one that falls with no
        //   hit (out of fuel, into the sea) is no one's. Every other caller of notifyOfHit, notifyOfExternalDestruction and setDestroyedFlag
        //   in the game's code is a weapon intercepted, a crash or fuel out, a save's load, a trigger, the developer's tools, an animal, or an
        //   ASROC rocket striking a unit itself (the game's ASROC: no kill score, no damage by side; no one's, as the game has it).
        // Each campaign unit's tag: true the allied taskforce's kill, false the player's own (Taskforce1); another side's or no one's, not
        // listed. Into the exit's readback (BattleExit.Readback.KilledByAllies, BattlePlan.KilledByAllies), which Sim/Awards reads for his
        // medals and record, and Sim/Recaps for the kill log, the battle report's Kills credited and the honours (BattleSides.KillSides). Only in a battle with an allied side (_alliedWritten): in any other nothing is noted nor read, the patch's
        // gate the first test, and the readback's list stays null (his awards as before this package).
        private const string CreditPart = "whose kills (the allies' told from the player's)";

        // The kills noted in this battle, by tag (true: the allies'). Cleared as a battle starts and at a restart (ResetCredit).
        private static readonly Dictionary<string, bool> KillsNoted = new Dictionary<string, bool>();

        // ((Allied battle AI, package 4) The aircraft with no campaign tag (a carrier's
        // or a field's own, launched in the battle) brought down, counted by their home deck's campaign tag and their type, the way the
        // wings' watch counts their losses (WatchWings: WingAircraft, the home it first saw; Wings, DeckTally: the readback's WingLost by host
        // tag and type): how many the allies' side and how many the player's taskforce brought down. Counts, not identity, as the losses are.
        private static readonly Dictionary<(string HostTag, string UnitIni), (int Allies, int His)> WingKillsNoted = new Dictionary<(string, string), (int, int)>();

        private static void ResetCredit()
        {
            KillsNoted.Clear();
            WingKillsNoted.Clear();
        }

        // The patch's gate: a campaign battle with an allied side, the game's members there, the watch not failed. Touches no game member.
        public static bool CreditOn => Active && _alliedWritten && !HasFailed(CreditPart) && GameFacts.Has(GameFacts.AlliedKills);

        // A campaign unit flagged destroyed (Patches/AlliedKillPatch, before the game scores it): a ship, a submarine or a unit ashore
        // credited to the side that did it most damage, the game's own pick (the first of the largest, as setDestroyedFlag picks it).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void UnitDestroyed(ObjectBase unit)
        {
            try
            {
                string tag = unit._campaignTag;
                if (string.IsNullOrEmpty(tag) || unit.IsAirUnit)
                    return;
                Taskforce most = null;
                float damage = -1f;
                foreach (KeyValuePair<Taskforce, float> by in unit.Info?._damageByTaskforce ?? new Dictionary<Taskforce, float>())
                    if (by.Value > damage)
                    {
                        damage = by.Value;
                        most = by.Key;
                    }
                Note(tag, most);
            }
            catch (Exception e)
            {
                CreditFailed(e);
            }
        }

        // An aircraft brought down by a hit of `shooter`'s side (Patches/AlliedKillPatch: a blast, a gun's round, a CIWS mount).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AircraftDowned(ObjectBase unit, Taskforce shooter)
        {
            try
            {
                string tag = unit._campaignTag;
                if (!string.IsNullOrEmpty(tag))
                    Note(tag, shooter);
                else
                    NoteWing(unit, shooter);
            }
            catch (Exception e)
            {
                CreditFailed(e);
            }
        }

        // ((Answer B) One with no campaign tag: by its home deck's tag and its type, the wings' watch's own record of it first (the home it had
        // as first seen, WingAircraft), else its home now; with neither, not counted (no loss line could be told apart for it). Only a kill
        // of the player's taskforce or the allies' is counted, as Note lists only those.)
        private static void NoteWing(ObjectBase unit, Taskforce by)
        {
            bool his = by != null && by == Globals._playerTaskforce, allies = !his && by != null && by == AlliedSide();
            if (!his && !allies)
                return;
            string host, ini;
            if (WingAircraft.TryGetValue(unit.GetInstanceID(), out var seen))
                (host, ini) = (seen.CarrierTag, seen.Ini);
            else
                (host, ini) = (unit._homeBase?._campaignTag, unit._obp?._objectIniName);
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(ini))
                return;
            WingKillsNoted.TryGetValue((host, ini), out var had);
            WingKillsNoted[(host, ini)] = allies ? (had.Allies + 1, had.His) : (had.Allies, had.His + 1);
        }

        // Noted once a unit, as the game scores it (the patch reads a unit only as it is first flagged destroyed; an aircraft only on the
        // hit that brought it down); a kill of another side's, or of no side, is not listed.
        private static void Note(string tag, Taskforce by)
        {
            if (by != null && by == Globals._playerTaskforce)
                KillsNoted[tag] = false;
            else if (by != null && by == AlliedSide())
                KillsNoted[tag] = true;
            else
                KillsNoted.Remove(tag);
        }

        public static void CreditFailed(Exception e)
        {
            if (FailedOnce.Add(CreditPart))
                Plugin.Log.LogWarning($"Battle: {CreditPart} failed; this battle's kills are shared by the rounds fired, as before ({e}).");
        }

        // At the exit: the kills noted of the campaign units destroyed in the battle (`destroyed`). The last read of a unit still in the game's
        // lists, flagged destroyed and not noted, matters only if the setDestroyedFlag patch was not applied (then only for one still sinking).
        // Null without an allied side, the game's members, or once the watch failed: the kills then shared by the rounds fired, as before.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, bool> KilledByAllies(ICollection<string> destroyed)
        {
            if (!_alliedWritten || !GameFacts.Has(GameFacts.AlliedKills) || HasFailed(CreditPart) || AlliedSide() == null)
                return null;
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits.ToList())
                if (unit != null && unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && destroyed.Contains(unit._campaignTag) && !KillsNoted.ContainsKey(unit._campaignTag))
                    UnitDestroyed(unit);
            if (HasFailed(CreditPart))
                return null;
            Dictionary<string, bool> by = KillsNoted.Where(k => destroyed.Contains(k.Key)).ToDictionary(k => k.Key, k => k.Value);
            Plugin.Log.LogInfo($"Battle: kills by side, as the game credits them: {by.Count(k => !k.Value)} the player's, {by.Count(k => k.Value)} the allies' "
                               + $"(of {destroyed.Count} campaign units destroyed, ours among them).");
            return by;
        }

        // ((Answer B) At the exit, with the list above: the aircraft with no campaign tag brought down, by host deck and type. Null as it is.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<(string HostTag, string UnitIni), (int Allies, int His)> WingKilledBy()
        {
            if (!_alliedWritten || !GameFacts.Has(GameFacts.AlliedKills) || HasFailed(CreditPart) || AlliedSide() == null)
                return null;
            var by = new Dictionary<(string HostTag, string UnitIni), (int Allies, int His)>(WingKillsNoted);
            if (by.Count > 0)
                Plugin.Log.LogInfo($"Battle: aircraft off decks and fields brought down, as the game credits them: {by.Values.Sum(v => v.His)} by the player's, {by.Values.Sum(v => v.Allies)} by the allies'.");
            return by;
        }

        // --- A ship's own helicopters' rounds (1.0.3, B12) ------------------------------------------------------------------------------
        // (AeonCypher on the forum, 23 Nov: the Berkeley lent to him got every kill, two of them made by other ships' helicopters' torpedoes)
        // A ship's own helicopters, launched in the battle, have no campaign tag (Patches/BattleTagPatch tags only the mission's units), so the
        // readback's Fired never had their rounds and the kills went to whoever else fired a fitting weapon (Core/Sim/Recaps.CreditByKind).
        // Each look, every aircraft with no tag whose home deck (ObjectBase._homeBase) is a ship of the plan, not a carrier with a kept wing
        // (her wing is the wings' watch's, WatchWings), has what it let go since the look before (its rounds down, Count; more is a rearm, not
        // counted) added to that ship's tag (DeckSpent). Not one despawning as it lands (its spawn time at the end of time). Into the readback
        // as DeckFired (BattlePlan.DeckFired), for the kill credit only: never charged to the ship's stock, which the readback's Fired is.
        private const string DeckFirePart = "counting the ships' own helicopters' rounds";
        private static readonly Dictionary<int, (string Host, Dictionary<string, int> Last)> DeckAircraft = new Dictionary<int, (string, Dictionary<string, int>)>();
        private static readonly Dictionary<string, Dictionary<string, int>> DeckSpent = new Dictionary<string, Dictionary<string, int>>();
        private static HashSet<string> _deckHosts;
        private static BattlePlan _deckHostsPlan;

        private static void ResetDeckFire()
        {
            DeckAircraft.Clear();
            DeckSpent.Clear();
            _deckHosts = null;
            _deckHostsPlan = null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchDeckFire()
        {
            BattlePlan plan = Plan;
            if (plan == null || CampaignSession.Sim == null)
                return;
            if (!ReferenceEquals(_deckHostsPlan, plan))
            {
                _deckHostsPlan = plan;
                _deckHosts = new HashSet<string>(plan.Units.Where(u => u.Kind == BattleUnitKind.Ship && u.Hull != null && u.Tag != null
                                                                       && !Core.Sim.CarrierWings.Tracked(CampaignSession.Sim.Catalog.Ship(u.UnitIni), u.Hull))
                                                       .Select(u => u.Tag));
            }
            if (_deckHosts.Count == 0)
                return;
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
            {
                if (aircraft == null || !string.IsNullOrEmpty(aircraft._campaignTag))
                    continue;
                int id = aircraft.GetInstanceID();
                bool tracked = DeckAircraft.TryGetValue(id, out var seen);
                if (aircraft.IsDestroyed || aircraft._spawnTime >= double.MaxValue)
                {
                    if (tracked)
                        DeckAircraft.Remove(id);
                    continue;
                }
                if (!tracked)
                {
                    string host = aircraft._homeBase?._campaignTag;
                    if (!string.IsNullOrEmpty(host) && _deckHosts.Contains(host))
                        DeckAircraft[id] = (host, Count(aircraft));
                    continue;
                }
                Dictionary<string, int> now = Count(aircraft);
                foreach (KeyValuePair<string, int> before in seen.Last)
                {
                    int spent = before.Value - (now.TryGetValue(before.Key, out int left) ? left : 0);
                    if (spent <= 0)
                        continue;
                    if (!DeckSpent.TryGetValue(seen.Host, out Dictionary<string, int> rounds))
                        DeckSpent[seen.Host] = rounds = new Dictionary<string, int>();
                    rounds[before.Key] = (rounds.TryGetValue(before.Key, out int had) ? had : 0) + spent;
                }
                DeckAircraft[id] = (seen.Host, now);
            }
        }

        // At the exit: what the ships' own helicopters fired, by their ship's tag (none: empty).
        private static Dictionary<string, Dictionary<string, int>> DeckFired()
        {
            var fired = DeckSpent.ToDictionary(e => e.Key, e => new Dictionary<string, int>(e.Value));
            foreach (var entry in fired)
                Plugin.Log.LogInfo($"Fired by {entry.Key}'s own helicopters: {string.Join(", ", entry.Value.Select(r => $"{r.Value} {r.Key}"))}");
            return fired;
        }
    }
}
