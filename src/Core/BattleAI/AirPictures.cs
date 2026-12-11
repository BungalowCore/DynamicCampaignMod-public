using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package C) A side's air picture (AirPicture) from what the Game layer reads of its own decks and its own
    // plotting table (BattleSession.AirOps), with the catalogue's knowledge of each type (its loadouts' weapons and range: the campaign's
    // own AircraftSpec, as auto-resolve arms a wing).
    internal static class AirPictures
    {
        // A deck as the game has it now: its kind, where, working, running the game's own air ops, and what it has aboard by type.
        internal sealed class DeckRead
        {
            public string Tag, Name, Nation;
            public DeckKind Kind;
            public GeoPoint Position;
            public bool Working = true, RunsAirOps = true, Sinking;
            public readonly List<AboardRead> Aboard = new List<AboardRead>();
        }

        // A type aboard: how many (VehicleTypeOnBoard.Numbers), and per loadout (its Loadouts) how many could fly it now (the fewer of
        // the aircraft aboard and the loadout's Available, the deck's magazine), of those how many its deck lets fly a strike or a CAP
        // (the game's FlightDeckGetUnitAndNumberForLoadout with PermittedUsage Airstrike or CAP), and whether it sees at night.
        internal sealed class AboardRead
        {
            public string Type;
            public int Count;
            public readonly List<LoadoutRead> Loadouts = new List<LoadoutRead>();
        }

        internal sealed class LoadoutRead
        {
            public string Name;
            public int Ready, StrikeReady, CapReady;
            public bool Night = true, NightAir = true;
        }

        // A deck's picture: its types with the catalogue's knowledge of them (a type the catalogue doesn't know is left out: nothing to
        // weigh it by).
        public static DeckPicture Deck(IUnitCatalog catalog, DeckRead read)
        {
            var deck = new DeckPicture
            {
                Tag = read.Tag, Name = read.Name ?? read.Tag, Nation = read.Nation, Kind = read.Kind, Position = read.Position, Working = read.Working, RunsAirOps = read.RunsAirOps,
                Sinking = read.Sinking,
            };
            foreach (AboardRead type in read.Aboard.Where(a => a.Count > 0))
            {
                AircraftSpec spec = catalog.Aircraft(type.Type);
                if (spec == null)
                    continue;
                var aboard = new AboardPicture { Type = type.Type, Count = type.Count, Helicopter = spec.Helicopter, Large = spec.Large, Fighter = IsFighter(catalog, spec) };
                aboard.Roles.AddRange(spec.Roles);
                // ((Package K) A stand-off jammer: the EW role, as the game's own jammer positioning takes it (never a helicopter), and an
                // offensive jammer aboard (AircraftSpec.Jammer: not the KA-3B tanker, EW by role, with none).)
                aboard.Jammer = !spec.Helicopter && aboard.HasRole("EW") && spec.Jammer;
                foreach (LoadoutRead read_ in type.Loadouts)
                {
                    LoadoutSpec loadout = spec.Loadouts.FirstOrDefault(l => string.Equals(l.Name, read_.Name, StringComparison.OrdinalIgnoreCase));
                    var picture = new LoadoutPicture
                    {
                        Name = read_.Name, Ready = Math.Min(type.Count, read_.Ready), StrikeReady = Math.Min(type.Count, read_.StrikeReady), CapReady = Math.Min(type.Count, read_.CapReady),
                        Night = read_.Night, NightAir = read_.NightAir, Role = AirRoles.Of(read_.Name),
                    };
                    if (loadout != null)
                    {
                        picture.ReadyUpMinutes = loadout.ReadyUpMinutes;
                        // (Half its range out and back; a VTOL off a ship's deck takes off vertically: its range cut as the game's
                        // VTOLTakeOff cuts it, VTOL_RangeMultiplier: the Yak-38's 0.64.)
                        picture.RadiusNm = spec.RangeNm(loadout) / 2 * (spec.Vtol && read.Kind != DeckKind.Airfield ? spec.VtolRangeFactor : 1);
                        foreach (var (ammo, count) in loadout.Weapons.Where(w => w.Value > 0))
                        {
                            WeaponSpec weapon = catalog.Weapon(ammo);
                            if (weapon == null)
                                continue;
                            // ((Package J) Its weapons for targets ashore: bombs (the game's Bomb strike takes any), a land-attack missile (not an
                            // ARM) able to strike an installation, as the game's AirStrike.IsRelevantAttackWeapon asks for a field (not one
                            // for mobile targets only, nor one for targets near the shore only: whether a field is near the
                            // shore, LandUnit.isNearShore, is the game's own, not known here).)
                            if (weapon.Category == AmmoCategory.Bomb && weapon.Land)
                                picture.LandBombs += count;
                            else if (weapon.Missile && weapon.Land && weapon.LandInstallation && !weapon.ShoreTargetsOnly && !weapon.AntiRadiation && weapon.RangeNm > 0
                                     && (picture.LandMissile == null || count > picture.LandMissile.Rounds))
                                picture.LandMissile = new WeaponPicture
                                {
                                    Ammo = ammo, Kind = WeaponKind.AntiShip, AtShips = weapon.Asuw, RangeNm = weapon.RangeNm, SpeedKn = weapon.SpeedKnots,
                                    MinRangeNm = weapon.MinRangeNm, Rounds = count, Full = count,
                                };
                            if (weapon.Category == AmmoCategory.Bomb && (weapon.Asuw || weapon.Land))
                                picture.Bombs += count;
                            // ((Package J) An anti-radiation missile: its SEAD weapon (the one it carries most of), never its anti-ship one: it
                            // homes only on a radar that radiates.)
                            else if (weapon.AntiRadiation && weapon.Missile && weapon.RangeNm > 0)
                            {
                                if (picture.Arm == null || count > picture.Arm.Rounds)
                                    picture.Arm = new WeaponPicture
                                    {
                                        Ammo = ammo, Kind = WeaponKind.AntiShip, AtShips = weapon.Asuw, RangeNm = weapon.RangeNm, SpeedKn = weapon.SpeedKnots,
                                        MinRangeNm = weapon.MinRangeNm, Rounds = count, Full = count,
                                    };
                            }
                            else if (BattlePictures.WeaponOf(catalog, ammo) is WeaponPicture w && w.Kind == WeaponKind.AntiShip && w.AtShips && w.RangeNm > 0)
                            {
                                // (Its anti-ship missile: the one it carries most of.)
                                if (picture.AntiShip == null || count > picture.AntiShip.Rounds)
                                {
                                    w.Rounds = w.Full = count;
                                    picture.AntiShip = w;
                                }
                            }
                            else if (weapon.Aaw && weapon.Missile && !weapon.Asuw)
                                picture.AirToAir += count;
                        }
                    }
                    aboard.Loadouts.Add(picture);
                }
                deck.Aboard.Add(aboard);
            }
            return deck;
        }

        // A fighter: a fixed-wing aircraft, not a large one, with a loadout armed for air superiority (an F-14, an F/A-18, a Yak-38, a
        // MiG-23; not a Tu-22M, which carries air-to-air missiles too).
        public static bool IsFighter(IUnitCatalog catalog, AircraftSpec spec) =>
            spec != null && !spec.Helicopter && !spec.Large && spec.Loadouts.Any(l => AirRoles.For(l, AirRole.AirSuperiority, catalog));

        // A striker: one with an anti-ship or strike loadout armed for it that isn't a fighter (a bomber, an attack aircraft).
        public static bool IsStriker(IUnitCatalog catalog, AircraftSpec spec) =>
            spec != null && !spec.Helicopter && !IsFighter(catalog, spec)
            && spec.Loadouts.Any(l => AirRoles.For(l, AirRole.AntiShip, catalog) || AirRoles.For(l, AirRole.Strike, catalog));

        // The fighters of a carrier class's air group (identified: what its side knows of the class).
        public static int FightersOf(IUnitCatalog catalog, ShipSpec spec, string variant, string hullName) =>
            spec.AirGroupOf(variant, hullName).Where(g => g.Count > 0 && IsFighter(catalog, catalog.Aircraft(g.Aircraft))).Sum(g => g.Count);

        // One of the other side's aircraft its table holds that isn't a campaign unit (a carrier's wing launched in the battle), as a
        // contact: where, live or since when stale, classified, identified and then its type (a fighter or a striker).
        public static ContactPicture AirTrack(IUnitCatalog catalog, string key, string unitIni, BattlePictures.TrackRead track, double minutes)
        {
            var contact = new ContactPicture
            {
                Key = key, Kind = TrackKind.Air, Position = track.Position, AgeMinutes = track.Live ? 0 : Math.Max(0, minutes - track.SeenMinutes),
                Classified = track.Classified, Identified = track.Identified, CourseDeg = track.CourseDeg, SpeedKn = track.SpeedKn, Role = ContactRole.Unknown, Name = "air contact",
            };
            Identify(catalog, contact, unitIni);
            return contact;
        }

        // An air contact identified: its type, a fighter or a striker.
        public static void Identify(IUnitCatalog catalog, ContactPicture contact, string unitIni)
        {
            if (!contact.Identified || string.IsNullOrEmpty(unitIni) || !(catalog.Aircraft(unitIni) is AircraftSpec spec))
                return;
            contact.UnitIni = unitIni;
            contact.Name = spec.DisplayName ?? unitIni;
            contact.AirFighter = IsFighter(catalog, spec);
            contact.AirStriker = IsStriker(catalog, spec);
            // ((Package D) An ASW aircraft: a helicopter, a patrol aircraft (MPA or ASW role), or one with an ASW loadout:
            // what hunts a submarine (a CAP fighter or an AEW aircraft doesn't).)
            contact.AirAsw = spec.Helicopter || spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase) || r.Equals("ASW", StringComparison.OrdinalIgnoreCase))
                             || spec.Loadouts.Any(l => AirRoles.Of(l.Name) == AirRole.Asw);
            contact.AirScout = IsScout(catalog, spec);
        }

        // ((Package E, "kill the archer") A scout: fixed-wing, not a fighter, with the game's MPA or a reconnaissance role, or a
        // reconnaissance loadout (the Tu-95RT, the Il-38, the Tu-16R, an RF-4; an Orion), as the campaign's own reconnaissance test.
        public static bool IsScout(IUnitCatalog catalog, AircraftSpec spec) =>
            spec != null && !spec.Helicopter && !IsFighter(catalog, spec)
            && (spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase) || r.StartsWith("Recon", StringComparison.OrdinalIgnoreCase))
                || spec.Loadouts.Any(l => AirRoles.Of(l.Name) == AirRole.Recon));
    }
}
