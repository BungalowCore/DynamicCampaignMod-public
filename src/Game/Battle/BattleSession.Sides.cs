using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The allied side (Allied battle AI, package 1) --------------------------------------------
        // In Career, with the battle AI on, the units of the player's side outside his command (BattleUnit.Allied, Core/Sim/BattleSides)
        // are a third side of the game, Taskforce3 (MissionWriter), friendly to his and sharing its sensor picture with him, hostile to
        // the enemy's. Until this package a battle had two sides and the code here said so in three ways; each now means one thing:
        // - "ours" in the game is the player's taskforce or the allied one (Ours, OurTables): who is in the battle, whose weapons and
        //   wing aloft the no-enemy question waits for, whose rafts and rescuers are ours, whose civilian kills are ours, which tables
        //   hold our side's contacts on the enemy;
        // - "the enemy" stays the game's Globals._enemyTaskforce (Enemy): the mission names it ([Mission] EnemyTaskforce), and an allied
        //   side, though an AI side of the game (Taskforce.IsAI, ObjectBase.IsEnemyObject true for it), is never taken for it;
        // - "the player's own" is a unit he commands (Players): what he is told of (joker, bingo, a flight gone home or diverted, a
        //   runway out) and what is his to order. An allied unit is neither told of nor steered: in this package the game's own unit AI
        //   runs it (package 2: the mod's battle commander).
        // What the campaign reads back goes by campaign tag and by home base, whatever the taskforce: an allied unit's loss, damage and
        // rounds fired (the tagged units' readback), an allied carrier's and field's own aircraft lost and what her magazine gave
        // (WatchWings, Wings: each untagged aircraft by the deck it is homed on), a field's parked aircraft launched by its deck AI
        // (ParkedLaunching, LookParked), all as the enemy's AI-run decks and fields are read.
        // The allied taskforce is found by its name once a mission load (the game makes its taskforces anew with every load, a debrief's
        // Restart too: kept for the player's taskforce it was found beside), never per frame; none in a battle written without one.
        private const string AlliedSidePart = "the allied side (the taskforce of the units under other commanders)";
        // Whether this battle's mission was written with an allied side (WriteMission); the taskforce found, and the player's taskforce
        // it was looked up beside.
        private static bool _alliedWritten;
        private static Taskforce _alliedSide, _alliedFor;

        // (WriteMission) Whether the mission about to be written has an allied side: Core's one answer (BattleSides.Settle, AlliedSide: the
        // battle AI on, `commanded` not null; a marked unit the writer writes, `stores` its catalogue, MissionWriter.Writes), and the game
        // able to hold one (GameFacts.AlliedSide). Without one the markers come off the plan there: every unit of the player's side is
        // then his, in the mission and for everything that reads the plan here. Marked again from the campaign first: a plan whose
        // mission is written a second time (Play again after a failure, the Battle AI option changed meanwhile) is settled as if for the
        // first. The writer asks the same question of the settled plan (MissionWriter.Text), so the two cannot differ.
        // ((Allied battle AI, package 2) All of it Core's one call: BattleSides.Settle marks from the campaign, decides, takes the markers
        // off or gives the allied groups their battle orders from their campaign orders (BattleOrders.Allies), and says what it came to
        // for the line below. The game's named sides are asked for only with a marked unit and the battle AI on.)
        private static void SettleAllies(BattlePlan plan, bool commanded, MissionWriter.IShipStores stores)
        {
            _alliedSide = _alliedFor = null;
            BattleSides.Settled settled = BattleSides.Settle(CampaignSession.Sim, plan, commanded, () => GameFacts.Has(GameFacts.AlliedSide), unit => MissionWriter.Writes(unit, stores));
            _alliedWritten = settled.Allied;
            // ((1.0.1 package 7, item 9) The Options' "Disable friendly AI in battle": nothing was marked.)
            if (BattleSides.FriendlyAiOff && plan != null && !plan.TestBattle)
                Plugin.Log.LogInfo("Battle: friendly AI disabled in Options: every unit of ours is under your orders.");
            else if (settled.Marked > 0)
                Plugin.Log.LogInfo(settled.Allied
                    ? $"Battle: {settled.Units} units of ours under other commanders fight as an allied side ({MissionWriter.Allied}), on their own battle orders: "
                      + (settled.Orders.Count > 0 ? string.Join(" | ", settled.Orders) : "no group of ships among them") + "."
                    : $"Battle: {settled.Marked} units of ours under other commanders are under your orders in this battle ("
                      + $"{(settled.Why == BattleSides.NoAllies.BattleAiOff ? "the Battle AI is off" : settled.Why == BattleSides.NoAllies.GameHasNoSides ? "this game version has no allied sides" : "the game has none of them: left out of the battle")}).");
        }

        // The allied side's taskforce in the game; null in a battle without one, or before the mission's sides are made.
        private static Taskforce AlliedSide()
        {
            if (!_alliedWritten)
                return null;
            Taskforce player = Globals._playerTaskforce;
            if (player == null)
                return null;
            if (ReferenceEquals(player, _alliedFor))
                return _alliedSide;
            if (HasFailed(AlliedSidePart))
                return null;
            try
            {
                _alliedSide = FindAlliedSide();
                _alliedFor = player;
                if (_alliedSide == null)
                    Plugin.Log.LogWarning($"Battle: the mission's allied side ({MissionWriter.Allied}) was not found in the game: its units are read by their tags alone.");
            }
            catch (Exception e)
            {
                // (Looked up for this load, found nothing: not asked again till the next.)
                _alliedSide = null;
                _alliedFor = player;
                Failed(AlliedSidePart, e);
            }
            return _alliedSide;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Taskforce FindAlliedSide() => Singleton<TaskforceManager>.Instance.FindByName(MissionWriter.Allied);

        // One of our side's taskforces in the game: the player's, or the allies'.
        private static bool Ours(Taskforce taskforce) => taskforce != null && (taskforce == Globals._playerTaskforce || taskforce == AlliedSide());

        // The plotting tables of our side: the player's, and the allies' (their tracks are shared with his, a moment later).
        private static Taskforce[] OurTables() => AlliedSide() is Taskforce allied ? new[] { Globals._playerTaskforce, allied } : new[] { Globals._playerTaskforce };

        // A unit of the player's own in the battle: of his side and under his command, not an ally's.
        private static bool Players(BattleUnit planned) => planned != null && Plan != null && planned.SideId == Plan.Engagement.PlayerSideId && !planned.Allied;

        // --- The allied side's commander (Allied battle AI, package 2) ---------
        // The mod's battle commander runs for the allied key as for the enemy's side id (BattleSession.Commander: one more side in its
        // staged look, its own CommanderMemory). The one rule, "friend and foe by campaign side, command by the key", in the four
        // helpers every partial of the commander goes by (tests/Core.Tests/AdapterAuditTests pins that none compares a side itself):
        // - Commands(key, unit): the unit is the commander's own (its picture's own ships, boats, decks, strobes, raids, CAP);
        // - Foe(key, unit): a campaign unit it may hold as a contact, a target or a threat: of another campaign side, never the
        //   player's, whoever commands it;
        // - Foe(key, object): a game object that is no campaign unit (an untagged aircraft, a weapon): for the allied key only one of
        //   a taskforce HOSTILE to the allied taskforce by the game's own relation (Taskforce.RelationshipTo), never by what a track
        //   believes; for an enemy's key every such object passes, as before this package (its reads' own tests are unchanged);
        // - AiRun(unit): a unit the computer steers (the enemy's and the allies': not the player's own), for the helm, the keel watch
        //   and the convoys, which mean "a ship the battle AI or the game's AI drives".
        // "The enemy" stays what it was wherever it means the enemy (the groups in the fight for the exit, the fire watch, the classic
        // triggers, the 0.24.3 carrier watchers, the raids sent home): BattleSession.cs and CarrierAir.cs say so at each.

        // The key of the commander a unit is under in this battle: with an allied side, Core's (BattleSides.KeyOf); without one every
        // unit is of its campaign side, as before.
        private static string CommandKey(BattleUnit unit) => unit == null ? null : _alliedWritten ? BattleSides.KeyOf(unit) : unit.SideId;

        private static bool Commands(string key, BattleUnit unit) => unit != null && CommandKey(unit) == key;

        private static bool Foe(string key, BattleUnit unit) => unit != null && unit.SideId != BattleSides.CampaignSide(key);

        private static bool AiRun(BattleUnit unit) => unit != null && !Players(unit);

        // A unit of the enemy's: of another campaign side than the player's (never an ally: an ally is of his side).
        private static bool EnemyUnit(BattleUnit unit) => unit != null && Plan != null && unit.SideId != Plan.Engagement.PlayerSideId;

        // The allied key of this battle (null: no allied side).
        private static string AlliedKeyNow => _alliedWritten && Plan != null ? BattleSides.AlliedKey(Plan.Engagement.PlayerSideId) : null;

        // One of the allied taskforce's objects in the game (a ship, an aircraft off an allied deck, a weapon).
        private static bool Allies(ObjectBase unit) => _alliedWritten && (object)unit != null && unit._taskforce != null && unit._taskforce == AlliedSide();

        private const string RelationPart = "the game's relation between two sides (who is hostile to whom)";

        // Whether `a` is hostile to `b` by the game's own relation; a read that fails: not hostile (nothing is then prosecuted on it).
        private static bool HostileSides(Taskforce a, Taskforce b)
        {
            if (a == null || b == null || HasFailed(RelationPart))
                return false;
            try
            {
                return ReadHostile(a, b);
            }
            catch (Exception e)
            {
                FailedOnce.Add(RelationPart);
                Plugin.Log.LogWarning($"Battle: {RelationPart} failed; nothing more is taken for hostile to the allied side in this battle ({e}).");
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadHostile(Taskforce a, Taskforce b) => a.RelationshipTo(b) == RelationsState.Hostile;

        // (The rule above) A game object that is no campaign unit, as another side's in `key`'s picture.
        private static bool Foe(string key, ObjectBase unit) =>
            !BattleSides.IsAlliedKey(key) || (object)unit != null && HostileSides(AlliedSide(), unit._taskforce);

        // The last guard on every engage order the battle AI gives for a commanded unit (a salvo's engage task on its target, a
        // torpedo shot, a SEAD shot, an attack order on an aircraft or a contact, an air strike's target): the target must be of a
        // taskforce Hostile to the shooter's by the game's own relation, else the order is not given, told once a battle. Fire at a
        // datum (no target object) is not checked: it names no one.
        // Without an allied side it refuses nothing, by its first test: such a battle has the player's side and the enemy's, each
        // the other's enemy, and every order is given exactly as before this package (an order on a neutral included, should the
        // game's own pick ever hand one in). With one, the enemy's commander's targets are campaign units of the player's campaign
        // side and aircraft off their decks (Taskforce1 or Taskforce3: both Hostile to Taskforce2 in the mission's [Relations]), so
        // it passes them all; an allied shooter's target must be the enemy's. (The one order of the enemy's it could refuse there:
        // an intercept of an untagged aircraft of the NEUTRAL side its table shows unknown. The mod writes no such aircraft: its
        // airliners are tagged and never an air track. In a battle without allies that order is given, as before.)
        private static bool _engageRefusedTold;

        private static bool MayEngage(ObjectBase shooter, ObjectBase target, string what)
        {
            if (!_alliedWritten || (object)target == null)
                return true;
            if ((object)shooter != null && HostileSides(shooter._taskforce, target._taskforce))
                return true;
            // (The game's relation unreadable (RelationPart failed, told there): the enemy's commander is given its orders as before,
            // an allied shooter none on a target object.)
            if (HasFailed(RelationPart) && !Allies(shooter))
                return true;
            if (!_engageRefusedTold)
            {
                _engageRefusedTold = true;
                Plugin.Log.LogWarning($"{Ai(shooter)}{what} refused: {NameOrTag(target)} is not of a side hostile to {NameOrTag(shooter)}'s by the game's relation "
                                      + "(no order is given against a friend or a neutral; told once a battle).");
            }
            return false;
        }

        private static string NameOrTag(ObjectBase unit)
        {
            if ((object)unit == null)
                return "nobody";
            try { return unit.getUIDAndName(); } catch (Exception) { return unit._campaignTag ?? "a unit"; }
        }

        // What a line of the commander's starts with in the log, by the side it is written for: the enemy's "Battle AI: " as ever,
        // the allied commander's "Allied battle AI: " (BattleSides.LogPrefix), which the battle report's enemy intentions and the AI
        // test report never read. By its key, or by a unit of that side (one of the allied taskforce's).
        private static string Ai(string key) => BattleSides.LogPrefix(key);

        private static string Ai(ObjectBase unit) => Allies(unit) ? BattleSides.AlliedLogPrefix : BattleSides.EnemyLogPrefix;

        private static string Ai(BattleUnit unit) => Ai(CommandKey(unit));

        // (By one of its groups.)
        private static string AiGroup(int groupId) => _alliedWritten && Plan != null ? Ai(Plan.Units.FirstOrDefault(u => u.GroupId == groupId)) : BattleSides.EnemyLogPrefix;

        // --- The allies' fire kept clear of the player's units (Allied battle AI, package 2) ------------------------
        // Core's rule (Core/BattleAI/KeepClear: no anti-ship missile, ASW weapon or torpedo released with one of the player's units
        // it could take within the keep-clear radius of the aim) is asked where the shots are planned, on the look's picture. Here it
        // is asked again as each such shot is GIVEN, with the player's units where they are at that moment (FriendsNow): a salvo's
        // shot at its time, minutes after it was planned, and the rest of a salvo re-issued at its datum once its track is stale
        // (BattleSession.Salvo), a strike's datum shot (AirOps), an ASW aircraft's attack (Asw), a boat's torpedo (Submarines); and
        // for an offensive jam order (KeepClear.Jam: BattleSession.Ew, the game jams whatever is in the cone but the jammer's own
        // taskforce). Only for the allied key: an enemy side has no friends, every function here answers null for it at once.
        private static List<KeepClear.Friend> _friendsNow, _friendsNowAir;
        private static float _friendsNowAt = -1;

        // The player's ships and boats afloat now (`aircraft`: and his aircraft aloft, for a jam), as Core's rule takes them; read once a
        // quarter second at most.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<KeepClear.Friend> FriendsNow(string key, bool aircraft = false)
        {
            var none = new List<KeepClear.Friend>();
            if (!BattleSides.IsAlliedKey(key) || Plan == null || !_alliedWritten)
                return none;
            if (_friendsNow == null || MissionTime < _friendsNowAt || MissionTime - _friendsNowAt > 0.25f)
            {
                var friends = new List<KeepClear.Friend>();
                Dictionary<string, BattleUnit> theirs = Plan.Units.Where(u => !Foe(key, u) && !Commands(key, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                    .GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
                foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                    if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && theirs.TryGetValue(unit._campaignTag, out BattleUnit planned))
                        friends.Add(new KeepClear.Friend(planned.Hull?.Name ?? planned.GroupName ?? planned.Tag, GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude),
                                                         unit is Submarine, !(unit is Submarine) || -unit.transform.position.y * MetresPerUnity <= KeepClear.SurfacedM));
                _friendsNow = friends;
                _friendsNowAir = null;
                _friendsNowAt = MissionTime;
            }
            if (!aircraft)
                return _friendsNow;
            // (With his aircraft: read once for the same quarter second (the jammers are asked again every
            // half second, each of them: AlliedJamLook).)
            if (_friendsNowAir != null)
                return _friendsNowAir;
            List<KeepClear.Friend> all = _friendsNow.ToList();
            foreach (ObjectBase flying in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (flying != null && !flying.IsDestroyed && flying._taskforce != null && flying._taskforce == Globals._playerTaskforce && AswInFlight(flying))
                    all.Add(new KeepClear.Friend(flying._obp?._objectIniName ?? "an aircraft of yours", GameGeo.FromGame(flying._geoPosition._latitude, flying._geoPosition._longitude), false, true));
            return _friendsNowAir = all;
        }

        // An anti-ship missile at `aim`, an ASW weapon dropped there, a torpedo fired there: the friend that holds it, null: clear.
        // (An anti-ship missile's radius the round's own: `radiusNm`, AntiShipClearNm's or, a strike's,
        // KeepClear.AntiShipRadiusNm of its weapon.)
        private static KeepClear.Held HeldClearAntiShip(string key, GeoPoint aim, double radiusNm) => BattleSides.IsAlliedKey(key) ? KeepClear.AntiShip(FriendsNow(key), aim, radiusNm) : null;

        // ((Allied battle AI, package 2) The radius a round of `ammo` aboard `shooter` keeps clear of its aim
        // (at its target or, `atPoint`, at a point), by Core's rule (KeepClear.AntiShipRadiusNm) on the round's own parameters as the
        // game has them (AmmunitionParameters): where its seeker switches on (SeekerOnNm); the larger of _seekerActiveRange and
        // _seekerPassiveRange, what its seeker sees (ActiveRadarSeeker.cs); _maxLaunchRangeInMiles, its reach. Not readable (no such
        // round aboard, or its read failing): unbounded, the stricter side: the shot is held while one of the player's units it could
        // take is in the battle. Logged once an ammunition.
        private static readonly HashSet<string> ClearUnread = new HashSet<string>();

        private static double AntiShipClearNm(ObjectBase shooter, string ammo, bool atPoint)
        {
            string why = "no such round aboard";
            try
            {
                if (ReadClearNm(shooter, ammo, atPoint) is double nm)
                    return nm;
            }
            catch (Exception e)
            {
                why = e.GetBaseException().Message;
            }
            if (ClearUnread.Add(ammo ?? ""))
                Plugin.Log.LogWarning($"{BattleSides.AlliedLogPrefix}the seeker of {ammo ?? "a round"} could not be read ({why}): its shots are held while one of your ships is in the battle.");
            return double.PositiveInfinity;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double? ReadClearNm(ObjectBase shooter, string ammo, bool atPoint)
        {
            AmmunitionParameters ap = (object)shooter == null || ammo == null ? null : shooter.getAmmunitionByName(ammo)?._ap;
            if (ap == null)
                return null;
            return KeepClear.AntiShipRadiusNm(SeekerOnNm(ap), SeekerRangeNm(ap), ap._maxLaunchRangeInMiles, atPoint);
        }

        // ((Allied battle AI, package 2) How far from its aim a round switches its seeker on (nm), as the
        // game does it (0.9.3): its terminal phase begins within _terminalApproachDistMiles of its aim (the game's Missile:
        // `magnitude < missile._ap._terminalApproachDist`, then `_seeker.setActive(active: true)`), a lofting round's too: the raw
        // figure, not the one LaunchersOf zeroes for the flight's timing (float.MaxValue without the key: on from its launch, kept
        // as 10,000). A round its launcher guides on its way (_midCourseCorrection.AllowsLauncherGuidance: radio command, datalink)
        // switches it on earlier, within its seeker's range of its aim (BearingLaunchPrediction.ShouldActivateMissileSeeker:
        // `distanceToAimPoint < ap._seekerActiveRange`, else `< ap._seekerPassiveRange`; a TV-homing one at once): an SS-N-3b 50 nm
        // out, not 20. Units/UnitCatalog reads the same rule from the files for Core.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double SeekerOnNm(AmmunitionParameters ap)
        {
            double on = Math.Min(10000, ap._terminalApproachDistMiles);
            if (ap._midCourseCorrection != null && ap._midCourseCorrection.AllowsLauncherGuidance)
                on = ap._guidanceType == AmmunitionParameters.GuidanceType.TVHoming ? 10000 : Math.Max(on, SeekerRangeNm(ap));
            return on;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double SeekerRangeNm(AmmunitionParameters ap) => Math.Max(ap._seekerActiveRange, ap._seekerPassiveRange) / UnityPerNm;

        // (AirOps, StrikeOf) A strike's weapon given its round's own seeker figures, read off an aircraft carrying it (as ReadClearNm
        // reads them); its read failing, it keeps the catalogue's.
        private static void SeekerOnto(WeaponPicture weapon, AmmunitionParameters ap)
        {
            try
            {
                ReadSeeker(weapon, ap);
            }
            catch (Exception)
            {
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadSeeker(WeaponPicture weapon, AmmunitionParameters ap)
        {
            weapon.SeekerOnNm = SeekerOnNm(ap);
            weapon.SeekerNm = SeekerRangeNm(ap);
        }

        private static KeepClear.Held HeldClearAsw(string key, GeoPoint aim) => BattleSides.IsAlliedKey(key) ? KeepClear.Asw(FriendsNow(key), aim) : null;

        private static KeepClear.Held HeldClearTorpedo(string key, GeoPoint aim, bool takesShips) => BattleSides.IsAlliedKey(key) ? KeepClear.Torpedo(FriendsNow(key), aim, takesShips) : null;

        // (Whether a torpedo of `ammo` also takes ships, as Core counts it (the catalogue's WeaponSpec.Asuw,
        // which is WeaponPicture.AtShips; not known: it does).)
        private static bool TorpedoTakesShips(string ammo) => CampaignSession.Sim.Catalog.Weapon(ammo)?.Asuw ?? true;

        // The allied commander's log prefix, for the partials that do not name Core.Sim.
        private static string AlliedPrefix => BattleSides.AlliedLogPrefix;

        // --- The allied commander given up (Allied battle AI, package 2) ------------------------------------------------------------------
        // An allied group has no classic battle to fall back to (no trigger of the mission is its own: MissionWriter). Should the
        // allied commander fail (anything thrown, or any part of the commander reporting a failure, while its look is at the allied
        // key: Failed), the allied side alone is given back: the allied key is looked at no more, everything the commander holds of
        // it is let go (ways and courses, radars, stations, salvos, its decks and aircraft, its boats' helm, its hunts), and its units
        // sail on along the ways they have under the game's own unit AI. The enemy's commander carries on, no lever of its is marked
        // failed. Logged once; nothing on screen (the allies' notices are package 3's). The whole battle's fallback (FallBack: the
        // enemy's commander failing) takes the allied side with it, through the same releases as the enemy's.
        private static bool _alliedLook, _alliesReleased;
        private static (string What, Exception Error)? _alliedFailure;

        // (Failed, while the look is at the allied side) What stops the stage: caught by the look's frame (CommanderFrame).
        private sealed class AlliedLookFailed : Exception
        {
            public AlliedLookFailed(string what, Exception inner) : base($"{what} failed in the allied side's look", inner) { }
        }

        private static void ResetAllies()
        {
            _alliedLook = _alliesReleased = _engageRefusedTold = _alliesHomeFailed = _alliesHomeDone = false;
            _alliedFailure = null;
            _alliesReleasedAt = 0;
            _friendsNow = _friendsNowAir = null;
            _friendsNowAt = -1;
            ClearUnread.Clear();
            // ((Allied battle AI, package 3) The player's requests' picture, looks asked and ships held weapons tight.)
            ResetRequests();
        }

        // Whether the allied key is still looked at.
        private static bool AlliesCommanded => _alliedWritten && !_alliesReleased;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseAllies(string why, Exception error)
        {
            if (_alliesReleased || !_alliedWritten || Plan == null)
                return;
            _alliesReleased = true;
            string key = AlliedKeyNow;
            Plugin.Log.LogWarning($"{BattleSides.AlliedLogPrefix}handed back to the game's own unit AI: the allied side ({why}); its groups sail on along the ways they have, "
                                  + $"the enemy's commander carries on{(error != null ? $" ({error})" : "")}.");
            var groups = new HashSet<int>(Plan.Units.Where(u => Commands(key, u)).Select(u => u.GroupId));
            void Part(string what, Action release)
            {
                try { release(); }
                catch (Exception e) { Plugin.Log.LogWarning($"{BattleSides.AlliedLogPrefix}giving back {what} failed ({e.GetBaseException().Message})."); }
            }
            Part("its salvos", () =>
            {
                PendingShots.RemoveAll(p => p.Side == key);
                foreach (IssuedShot issued in IssuedShots.Where(i => i.Side == key).ToList())
                {
                    IssuedShots.Remove(issued);
                    Withdraw(issued);
                }
                foreach (ObjectBase shooter in SalvoShooters.Where(s => s.Value == key).Select(s => s.Key).ToList())
                {
                    SalvoShooters.Remove(shooter);
                    SalvoThreats.Remove(shooter);
                }
                // (Every allied unit's single shots no longer kept clear: the game's own fire from here.)
                // ((Nor refreshed: its shooters and targets forgotten.))
                SalvoClear.Clear();
                ShotRadii.Clear();
                ShotTargets.Clear();
                ShotKnown.Clear();
                // ((Self-defence) Its attackers and switch-on distances forgotten with them.)
                ShotSwitchOn.Clear();
                AttackersSeen.Clear();
                FiringBack.Clear();
                SalvoHeld.Remove(key);
                SalvoHolding.Remove(key);
                foreach (SalvoOrder order in AirSalvos.Where(s => s.Value.Side == key).Select(s => s.Key).ToList())
                    AirSalvos.Remove(order);
            });
            Part("its groups' helm", () =>
            {
                foreach (int group in PendingHelm.Where(p => p.Value.Side == key).Select(p => p.Key).ToList())
                    PendingHelm.Remove(group);
                // ((1.0.1 aswflank) Its hunts' ships no longer held in the game's chase.)
                foreach (ObjectBase chaser in ChaseCaps.Where(c => c.Value.Side == key).Select(c => c.Key).ToList())
                    ChaseCaps.Remove(chaser);
                foreach (HelmPlan plan in HelmPlans.Values.Where(p => Allies(p.Unit)).ToList())
                    Forget(plan);
                foreach (var narrowed in HelmNarrowed.Where(n => n.Key != null && n.Key._taskforce == AlliedSide()).ToList())
                {
                    RestoreNarrowing(narrowed.Value, null);
                    HelmNarrowed.Remove(narrowed.Key);
                }
                foreach (var held in AirOpsCourses.Where(c => Allies(c.Key)).ToList())
                {
                    if (!held.Key.IsDestroyed && ReferenceEquals(held.Key.CourseCommand.Value, held.Value))
                        held.Key.CourseCommand.Value = null;
                    AirOpsCourses.Remove(held.Key);
                }
                foreach (var held in CommanderCourses.Where(c => Allies(c.Key)).ToList())
                {
                    if (!held.Key.IsDestroyed && ReferenceEquals(held.Key.CourseCommand.Value, held.Value))
                        held.Key.CourseCommand.Value = null;
                    CommanderCourses.Remove(held.Key);
                }
                foreach (ObjectBase leader in DefendHeld.Keys.Concat(DefendPrevious.Keys).Where(Allies).Distinct().ToList())
                {
                    DefendHeld.Remove(leader);
                    DefendPrevious.Remove(leader);
                }
                foreach (int group in groups)
                {
                    DefendLeaderOf.Remove(group);
                    HelmTaken.Remove(group);
                }
            });
            Part("its radars", () =>
            {
                Dictionary<string, ObjectBase> alive = AliveByTag();
                foreach (int group in groups)
                    EmconHeld.Remove(group);
                foreach (BattleUnit unit in Plan.Units.Where(u => Commands(key, u) && u.Kind == BattleUnitKind.Ship))
                    if (alive.TryGetValue(unit.Tag, out ObjectBase ship) && ship._ai != null && ship._ai._excludeFromAIRadarRoutine)
                    {
                        ship._ai._excludeFromAIRadarRoutine = false;
                        ship.setEMCON(emcon: false);
                    }
            });
            Part("its decoys, stations and sonars", () =>
            {
                foreach (int group in groups)
                {
                    ReleaseDecoy(group);
                    RestoreStations(group);
                    if (SonarsOn.TryGetValue(group, out List<ObjectBase> pinging))
                    {
                        foreach (ObjectBase ship in pinging.Where(s => (object)s != null && !s.IsDestroyed))
                            ship.DisableActiveSonars(excludeTowed: true, voiceover: false, formationCheck: false);
                        SonarsOn.Remove(group);
                    }
                }
                foreach (ObjectBase jammer in JamOn.Where(Allies).ToList())
                    JamOff(jammer);
                // (And its jam orders held or asked again (AlliedJams) forgotten: none is started again.)
                AlliedJams.Clear();
            });
            Part("its decks", () =>
            {
                foreach (ObjectBase deck in CommandedDecks.Where(Allies).ToList())
                {
                    CommandedDecks.Remove(deck);
                    FlightDeck fd = deck.IsDestroyed ? null : deck._obp?._flightDeck;
                    if (fd == null)
                        continue;
                    // (As ReleaseDecks: the commander's launches still on the deck aborted, aircraft and load back aboard.)
                    foreach (PendingLaunchTask task in fd.FlightDeckTasks.OfType<PendingLaunchTask>().Where(t => DeckLaunches.Any(l => l.Side == key && l.Ltp == t._ltp)).ToList())
                        fd.abortLaunchTask(task._uid);
                }
                DeckLaunches.RemoveAll(l => l.Side == key);
                // (Every allied deck's own strikes kept held off: the game's AirStrike fires its run through
                // engage tasks of its own (the game's AirStrikeStates.MissileAttack, 0.9.3), which no keep-clear rule sees.)
                foreach (ObjectBase deck in StoppedDecks.Where(Allies).ToList())
                    StoppedDecks.Remove(deck);
                foreach (ObjectBase deck in DeckObjects.Values.Where(Allies).ToList())
                    if ((object)deck != null && !deck.IsDestroyed && deck._ai != null)
                        deck._ai._airstrikeAllowedTime = GameTime.missionElapsedTime + GameStrikesHeldSeconds;
                foreach (ObjectBase deck in CapDecks.Where(Allies).ToList())
                {
                    CapDecks.Remove(deck);
                    if (!deck.IsDestroyed && deck._obp?._flightDeck != null)
                        deck._obp._flightDeck._recalculateThreatBearing = true;
                }
                foreach (var saved in SavedMpaRadius.Where(s => Allies(s.Key)).ToList())
                {
                    SavedMpaRadius.Remove(saved.Key);
                    if (!saved.Key.IsDestroyed && saved.Key._obp?._flightDeck != null)
                        saved.Key._obp._flightDeck._currentMPARadius = saved.Value;
                }
            });
            Part("its aircraft", () =>
            {
                foreach (var ordered in AirOrdered.Where(o => Allies(o.Value.Fighter)).ToList())
                {
                    AirOrdered.Remove(ordered.Key);
                    if (!ordered.Value.Fighter.IsDestroyed && AttackOn(ordered.Value.Fighter, ordered.Value.Target) && !Evading(ordered.Value.Fighter))
                        ordered.Value.Fighter.CeaseFire(report: false, clearOrder: true, formationCheck: false);
                }
                foreach (var wing in CapWingmen.Where(w => Allies(w.Value.Wingman)).ToList())
                {
                    CapWingmen.Remove(wing.Key);
                    if (!wing.Value.Wingman.IsDestroyed && AttackOn(wing.Value.Wingman, wing.Value.Target) && !Evading(wing.Value.Wingman))
                        wing.Value.Wingman.CeaseFire(report: false, clearOrder: true, formationCheck: false);
                }
                foreach (ObjectBase fighter in CapPoliced.Where(p => p.Value == key).Select(p => p.Key).ToList())
                {
                    CapPoliced.Remove(fighter);
                    CapLone.Remove(fighter);
                }
                CapRefused.Remove(key);
                CapInterceptNm.Remove(key);
                foreach (ObjectBase aircraft in IdentifyGiven.Keys.Where(Allies).ToList())
                    LetGoIdentify(aircraft);
                foreach (ObjectBase scout in FleeingStations.Keys.Concat(FleeingWays.Keys).Where(Allies).Distinct().ToList())
                    if (!scout.IsDestroyed)
                        Return(scout, null);
                foreach (JamHold hold in JamHolds.Values.Where(h => h.Side == key))
                    hold.Released = true;
                foreach (var held in ScoutRadarHeld.Where(h => Allies(h.Value.Aircraft)).ToList())
                {
                    ScoutRadarHeld.Remove(held.Key);
                    if (ScoutRadarWas.TryGetValue(held.Key, out var was))
                    {
                        ScoutRadarWas.Remove(held.Key);
                        if (!was.Aircraft.IsDestroyed && was.Aircraft is Aircraft { _isInFlight: true })
                            RestoreRadars(was.Aircraft, was.Was, was.Emcon);
                    }
                }
                SeadShots.RemoveAll(s => s.Side == key);
                foreach (ObjectBase shooter in SeadEngaged.Keys.Where(Allies).ToList())
                    SeadEngaged.Remove(shooter);
                // (As ReleaseAirOps and ReleaseAsw, for the allied decks alone: its escorts', searches', SEAD shooters', jammers' and hunts'
                // launches still waiting on a deck aborted, aircraft and load back aboard; those the deck has already made an aircraft
                // for noted by their launch; then every one of them in the air sent home, once. (Those still
                // taxiing or taking off then are found and sent home once up, for PendingLaunchMinutes: AlliesHomeLook, as the enemy's
                // HomeAfterRelease and HomeAswAfterRelease. Its strikes under way are the game's AirStrike's to finish, still aimed at
                // its side's own track: AimMadeStrikes.)
                _alliesReleasedAt = _startTime < 0 ? 0 : (MissionTime - _startTime) / 60.0;
                foreach (ObjectBase deck in Singleton<ObjectsManager>.Instance._listOfAllUnits.Where(u => u != null && !u.IsDestroyed && Allies(u) && u._obp?._flightDeck != null))
                {
                    FlightDeck fd = deck._obp._flightDeck;
                    foreach (FlightDeckTask task in fd.FlightDeckTasks.Concat(fd._flightDeckTasksToAdd).ToList())
                    {
                        if (task?._ltp == null)
                            continue;
                        int air = AirLaunches.FindIndex(l => l.Side == key && l.Ltp == task._ltp), asw = AswLaunches.FindIndex(l => l.Side == key && l.Ltp == task._ltp);
                        bool hunting = asw >= 0 || task.Vehicle != null && AswTasked.TryGetValue(task.Vehicle.GetInstanceID(), out AswTask on) && on.Side == key;
                        if (air < 0 && !hunting)
                            continue;
                        if (task is PendingLaunchTask pending && fd.FlightDeckTasks.Contains(task))
                        {
                            fd.abortLaunchTask(pending._uid);
                            if (air >= 0)
                                AirLaunches.RemoveAt(air);
                            if (asw >= 0)
                                AswLaunches.RemoveAt(asw);
                        }
                        else if (task.Vehicle != null && air >= 0)
                        {
                            AirTasked[task.Vehicle.GetInstanceID()] = (key, AirLaunches[air].Mission, AirLaunches[air].Strike);
                            AirLaunches.RemoveAt(air);
                        }
                    }
                }
                // (Its EW aircraft leave JamOwned as each lands (AlliesHome), all of them once the sweep is over
                // (AlliesHomeLook): not at the release itself. The enemy's release keeps its own the same way (ReleaseAirEw): taken out
                // while still up, the game's jammer AI would turn them from their way home at the nearest hostile ship, jamming whatever
                // is in the cone but its own taskforce, the player's units among it.)
                AlliesHome(key, _alliesReleasedAt);
            });
            Part("its submarines", () =>
            {
                foreach (ObjectBase boat in SubHelms.Keys.Where(Allies).ToList())
                    SubHelms.Remove(boat);
                foreach (BattleUnit unit in Plan.Units.Where(u => Commands(key, u) && u.Kind == BattleUnitKind.Submarine))
                    SubPending.Remove(unit.Tag);
            });
            // ((Allied battle AI, package 3) The player's requests with its memory: answered "no answer" from here; its ships held back
            // weapons tight given their status back at the next half second (WeaponsTightLook).)
            _alliedPicture = null;
            TightWanted.Clear();
            // (Its memory and its side's reads: no half-second watcher finds anything of the allied key from here but AlliesHomeLook.)
            Commanders.Remove(key);
            EwUnits.Remove(key);
            StrobeLog.Remove(key);
        }

        // (The allied commander's own launches after its release, as the enemy's are swept after theirs
        // (HomeAfterRelease, HomeAswAfterRelease): for PendingLaunchMinutes, at the watcher's half second (AirLook), each escort, search,
        // spotter, SEAD shooter, jammer and hunt aircraft that was still on an allied deck then is found on the deck's tasks and sent home
        // once in the air, each once; an allied EW aircraft back on its deck leaves JamOwned. After that the launches not found are
        // forgotten. A failure stops the sweep alone, logged once.)
        private static double _alliesReleasedAt;
        private static bool _alliesHomeFailed, _alliesHomeDone;

        private static void AlliesHomeLook()
        {
            if (!_alliesReleased || !_alliedWritten || _alliesHomeFailed || _alliesHomeDone || _startTime < 0 || Plan == null)
                return;
            string key = AlliedKeyNow;
            double minutes = (MissionTime - _startTime) / 60.0;
            try
            {
                if (minutes - _alliesReleasedAt > PendingLaunchMinutes)
                {
                    _alliesHomeDone = true;
                    AirLaunches.RemoveAll(l => l.Side == key);
                    AswLaunches.RemoveAll(l => l.Side == key);
                    foreach (int id in AswTasked.Where(t => t.Value.Side == key).Select(t => t.Key).ToList())
                        AswTasked.Remove(id);
                    JamOwned.RemoveWhere(Allies);
                    return;
                }
                AlliesHome(key, minutes);
            }
            catch (Exception e)
            {
                _alliesHomeFailed = true;
                Plugin.Log.LogWarning($"{BattleSides.AlliedLogPrefix}sending the allied commander's aircraft home after its release failed ({e.GetBaseException().Message}); they fly on to their own bingo.");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AlliesHome(string key, double minutes)
        {
            if (AirLaunches.Any(l => l.Side == key) || AswLaunches.Any(l => l.Side == key))
                foreach (ObjectBase deck in Singleton<ObjectsManager>.Instance._listOfAllUnits.Where(u => u != null && !u.IsDestroyed && Allies(u) && u._obp?._flightDeck != null))
                {
                    FlightDeck fd = deck._obp._flightDeck;
                    foreach (FlightDeckTask task in fd.FlightDeckTasks.Concat(fd._flightDeckTasksToAdd).ToList())
                    {
                        if (task?._ltp == null || task.Vehicle == null)
                            continue;
                        int air = AirLaunches.FindIndex(l => l.Side == key && l.Ltp == task._ltp);
                        if (air >= 0)
                        {
                            AirTasked[task.Vehicle.GetInstanceID()] = (key, AirLaunches[air].Mission, AirLaunches[air].Strike);
                            AirLaunches.RemoveAt(air);
                            continue;
                        }
                        int asw = AswLaunches.FindIndex(l => l.Side == key && l.Ltp == task._ltp);
                        if (asw < 0)
                            continue;
                        AswTasked[task.Vehicle.GetInstanceID()] = new AswTask { Side = key, Hunt = AswLaunches[asw].Hunt, Helo = AswLaunches[asw].Helo, At = minutes };
                        AswLaunches.RemoveAt(asw);
                    }
                }
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
            {
                if (aircraft == null || aircraft.IsDestroyed || !Allies(aircraft) || !AswInFlight(aircraft))
                    continue;
                int id = aircraft.GetInstanceID();
                bool ours = AirTasked.TryGetValue(id, out var tasked) && tasked.Side == key && SentHomeOnRelease(tasked.Mission)
                            || AswTasked.TryGetValue(id, out AswTask hunt) && hunt.Side == key;
                if (ours && !AirSentHome.Contains(id) && SendAirHome(aircraft))
                    Plugin.Log.LogInfo($"{BattleSides.AlliedLogPrefix}{minutes:0.0} min: air: {NameOf(aircraft)}, the allied commander's, sent home (the allied side given back to the game's AI).");
            }
            JamOwned.RemoveWhere(u => Allies(u) && !(u is Aircraft { _isInFlight: true }) && JamSeenFlying.Contains(u));
        }
    }
}
