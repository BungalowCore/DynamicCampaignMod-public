using System;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI overhaul, package B; the plan: "hold fire to mass (doctrine) unless under attack") While the battle AI's commander
    // masses a salvo at a target, or has one timed or in flight at it, the game's own AI must not dribble single anti-ship missiles at it
    // (AI.AutoAttackSalvoSize is 1 for them), nor may a ship holding for the salvo spend its rounds elsewhere. The lever: a Postfix on
    // the game's own private test AI.ShipAntiShipMissileAutoEngagementBlocked(ap, targetObject), which every one of the AI's automatic
    // anti-ship missile choices goes through (game 0.8.5): AI.SelectLauncherAmmoForAutoEngage (AutoAttackOpponentInRange,
    // BidOnEngagement of the WeaponAllocator, a submarine's FireSubmarineMissileVolley and FireTaskforceCuedMissiles) and
    // AI.SelectAmmunition with aiAutoattack; a blocked ammunition is skipped for that target alone, so the unit's other weapons and other
    // ammunition still choose. The game uses it to keep a player's ships' anti-ship missiles off surface targets unless their doctrine lets
    // them; it is true here only for:
    // - an anti-ship missile (the game's own test: Ammunition.Type.Missile with _targetType ASuW; not a SAM's surface mode, not a gun,
    //   not a torpedo), and
    // - a computer side's salvo shooter (BattleSession.HoldsAntiShipFire: a commanded group's ship or its side's submarine) at a target its
    //   commander holds (massing, or a salvo timed or in flight), or, while it holds for a salvo, at any other ship but one threatening it
    //   (SalvoPlanner.Threatening: able to reach it, or within 20 nm; the planner turns it on such a ship first),
    // - ((Allied battle AI, package 2) any allied object's, salvo shooter or not (a ship, a boat, (an aircraft or
    //   helicopter, a coastal battery: the game asks this test of every unit's auto-engage, AI.SelectLauncherAmmoForAutoEngage, aircraft
    //   included without the mission's ExperimentalAircraftAI, which the mod never writes, AI.cs:818)), at a target the keep-clear rule
    //   holds: one of the player's units its rounds could take within their radius of where its side holds it
    //   (BattleSession.KeepShotsClear), self-defence and an inbound missile included;)
    // - never by a ship that sees a missile coming at it (HasObservedIdentifiedInboundWeapon: it fires what it has, and the commander's
    //   watcher fires its part of the salvo now), nor at a submarine's own defensive target (AI._defensiveMissileTargets: a ship closing on
    //   a submarine that believes itself spotted).
    // SAMs, guns, CIWS, torpedoes and decoys never come here: self-defence is never held. WeaponStatus is left as the game sets it (Free
    // for every computer unit, SceneCreator): Tight would also hold its SAMs. Engage tasks (the commander's salvo, as a player's attack
    // order: ObjectBase.InsertEngageTask) never come here either. The classic battle (no commander) and the player's units: never true.
    // Only in our battles; any failure leaves the game's own for the session, logged once.
    [HarmonyPatch(typeof(AI), "ShipAntiShipMissileAutoEngagementBlocked")]
    internal static class SalvoHoldPatch
    {
        private static bool _failed;
        private static bool? _applied;

        // Whether the hold works (the patch applied, as Harmony has it, and not failed): else the commander doesn't mass (its shooters
        // would dribble meanwhile).
        public static bool Works => !_failed && (_applied ??= Applied());

        private static bool Applied()
        {
            try
            {
                return Harmony.GetPatchInfo(AccessTools.Method(typeof(AI), "ShipAntiShipMissileAutoEngagementBlocked"))?.Postfixes.Any(p => p.owner == Plugin.Guid) == true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Postfix(ref bool __result, AmmunitionParameters ap, ObjectBase targetObject, ObjectBase ____baseObject)
        {
            // ((Allied battle AI, package 2) Or any allied ship's or boat's single shots kept clear of the player's
            // units (BattleSession.KeepsShotsClear: salvo shooter or not). Never true in a battle without allies: as before there.)
            if (__result || _failed || !(BattleSession.SalvoHoldsAny || BattleSession.KeepsShotsClear))
                return;
            try
            {
                if (Holds(ap, targetObject, ____baseObject))
                    __result = true;
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"Battle AI: holding the game's single anti-ship shots failed ({e}); its salvos are fired when ready from now on, none massed.");
            }
        }

        // (Compiled against the game's members at its call, inside the try: NoInlining.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Holds(AmmunitionParameters ap, ObjectBase target, ObjectBase shooter) =>
            ap != null && ap._type == Ammunition.Type.Missile && ap._targetType == Ammunition.Target.ASuW && BattleSession.HoldsAntiShipFire(shooter, target);
    }
}
