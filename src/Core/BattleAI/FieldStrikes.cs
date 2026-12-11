using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package J: strikes on the other side's bases)
    // The other side's airfields in a played battle (BattleFields: every air base of either side within the contact's air join range, a
    // port's own field beside it included; the ports themselves are no battle units) as strike targets of the air commander
    // (AirCommander.Strike), by doctrine (Doctrine.Fields):
    // - what its side knows: a field is a known place (the campaign's map; the mission marks it SpottedBy the other side, so its track is
    //   live from the start); what is on it only as its campaign intel last saw it (SideIntel.Bases: aircraft on the ground, ForcesAt,
    //   seen within SeenHours) and as its own table shows over it (the other side's aircraft identified and live within OverNm); its air
    //   defence only the land SAM sites its own table holds within SamNm (identified: the class's reach and AAW, Invasions' land ratings;
    //   unidentified but radiating: a medium site), never the base's truth;
    // - it threatens the fleet when aircraft were seen on it (or strike aircraft over it) and it lies within the doctrine's FieldThreatNm of
    //   one of its groups or decks: the VMF's anti-airfield raids (ThreatOnly: after the carrier), the US Navy's alpha strikes (Alpha: a
    //   threatening field among the ships, a quiet one once no ship can be struck), the PLAN's and the coastal navies' rare ones (Rarely: a
    //   threatening field once no ship can be struck);
    // - the package (AirCommander.PackageFor with the field): a loadout with bombs for targets ashore (else a land-attack missile), its
    //   strikers sized to the field's known air defence (BaseStrikers at least, BombersPerAaw a point of its known SAMs' AAW and
    //   BaseStrikersPerSam a site on top), escorts as for a ship against the fighters its side reckons there (identified ones near it,
    //   FighterShareSeen of the aircraft seen on it). The game's AirStrike flies it (Bomb type: its BombingRun drops on the field when its
    //   table holds it live; Missile with a land-attack missile), aimed at the side's own position of it.
    // What it does comes back through the battle's readback as any damage to a field (Battles.ApplyFields: its runway out by BaseStrikes'
    // rule as that window's raid, destroyed out for BattleFields.DestroyedHours with what is aboard; parked aircraft the game takes off its
    // deck counted by the wing tally, DeckTally/SettleParked; SAM sites destroyed as the base's defences lost, BattleExit): nothing new is
    // modelled.
    internal static class FieldStrikes
    {
        // Aircraft within OverNm of a field fly from it (or over it); SAM sites within SamNm of it defend it; intel on its aircraft counts
        // SeenHours; a strike takes BaseStrikers at least, BaseStrikersPerSam more a known SAM site; FighterShareSeen of the aircraft
        // seen on it reckoned its fighters; with no SAM site known, its defence taken for UnknownDefence (guns and short-range missiles
        // round any 1985 field).
        public const double OverNm = 30, SamNm = 30, SeenHours = 48, FighterShareSeen = 0.25, UnknownDefence = 2;
        public const int BaseStrikers = 4, BaseStrikersPerSam = 2;

        // A field of the other side in the battle as `sideId` knows it (BattlePictures.Of).
        public static BasePicture BaseOf(CampaignState state, BattlePicture picture, BattleUnit field, string sideId)
        {
            BaseDefinition b = state?.Base(field.BaseId);
            var known = new BasePicture
            {
                BaseId = field.BaseId, Name = field.GroupName ?? b?.name ?? field.Tag,
                Port = b != null && state.Definition.ColocatedPort(b) != null,
                Track = new ContactPicture
                {
                    Key = field.Tag, Kind = TrackKind.Land, Position = field.Position, Classified = true, Identified = true, Role = ContactRole.Unknown,
                    Name = field.GroupName ?? b?.name ?? "an airfield",
                },
            };
            // (Its campaign intel on it: the place's sighting, the airfield's or its port's, made while its side saw it held by the other side
            // (the sighting's own Holder, its side's record; never compared with the base's true holder now).)
            // ((1.0.1, game master takeover, package 4, row 58) A side whose units sweep thin (Knowledge.Thin): the aircraft on the ground there as
            // they are (its plan's truth; no base looks are made for it), seen now.)
            string campaignSide = BattleSides.CampaignSide(sideId);
            string holder = b == null ? null : state.OwnerOf(b.id);
            if (holder != null && holder != campaignSide && Intel.Knowledge.Thin(state, campaignSide))
            {
                var place = new HashSet<string> { b.id };
                if ((state.Definition.ColocatedAirfield(b) ?? state.Definition.ColocatedPort(b)) is BaseDefinition other)
                    place.Add(other.id);
                known.AircraftSeen = state.Squadrons.Where(s => s.SideId == holder && s.AirliftOf == null && place.Contains(s.BaseId))
                    .Sum(s => s.Airframes.Count(a => a.Status != AirframeStatus.Airborne));
                known.SeenHoursAgo = 0;
            }
            else if (b != null && state.IntelOf(sideId).Bases.TryGetValue((state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting seen)
                && seen.Holder != null && seen.Holder != sideId && seen.ForcesAt is DateTime at)
            {
                known.AircraftSeen = seen.Aircraft;
                known.SeenHoursAgo = Math.Max(0, (state.Now - at).TotalHours);
            }
            return known;
        }

        // Each field's look: the aircraft its side's table holds over it, the SAM sites near it, its track's SAM reach (the farthest known
        // site's ring from it), its known AAW; (a field ever held with aircraft over it in this battle
        // remembered as in use, AirMemory.FieldsInUse).
        public static void Look(BattlePicture picture, AirMemory air = null)
        {
            foreach (BasePicture b in picture.Bases)
            {
                List<ContactPicture> over = AirCommander.AirContacts(picture)
                    .Where(c => c.Identified && c.AgeMinutes <= 1e-9 && GeoPoint.DistanceNm(c.Position, b.Position) <= OverNm).ToList();
                b.AirOver = over.Count;
                b.StrikersOver = over.Count(c => c.AirStriker);
                if (b.AirOver > 0)
                    air?.FieldsInUse.Add(b.Key);
                b.UsedInBattle = air?.FieldsInUse.Contains(b.Key) == true;
                b.Sams.Clear();
                b.Sams.AddRange(picture.LandTracks.Where(t => t.AawReachNm > 0 && GeoPoint.DistanceNm(t.Position, b.Position) <= SamNm)
                                    .OrderBy(t => t.Key, StringComparer.Ordinal));
                b.Track.AawReachNm = b.Sams.Select(s => GeoPoint.DistanceNm(s.Position, b.Position) + s.AawReachNm).DefaultIfEmpty(0).Max();
                b.Track.Aaw = Defence(b);
            }
        }

        // What it takes to get through: its known SAM sites' AAW, UnknownDefence with none known.
        public static double Defence(BasePicture b) => b.Sams.Count == 0 ? UnknownDefence : b.Sams.Sum(s => s.Aaw);

        // ((No strike on an empty field) Its side knows the field is in use: aircraft its intel saw on it within
        // SeenHours, aircraft its table holds over it now, or held over it earlier in this battle (BasePicture.UsedInBattle).
        public static bool Known(BasePicture b) => b.AircraftSeen > 0 && b.SeenHoursAgo <= SeenHours || b.StrikersOver > 0 || b.AirOver > 0 || b.UsedInBattle;

        // Whether it threatens the fleet: known in use (Known), within the doctrine's FieldThreatNm of one of its groups or decks.
        public static bool Threatens(BattlePicture picture, Doctrine d, BasePicture b)
        {
            if (!Known(b))
                return false;
            IEnumerable<GeoPoint> ours = picture.Groups.Where(g => g.Units.Count > 0).Select(g => g.Position).Concat(picture.Decks.Select(x => x.Position));
            return ours.Any(p => GeoPoint.DistanceNm(p, b.Position) <= d.FieldThreatNm + 1e-9);
        }

        // Its fields as targets at this look and their weight (the doctrine's priority over which the air commander's distance discount
        // goes), each with whether it waits until no ship can be struck (`AfterShips`); none for a field it doesn't strike.
        public static List<(BasePicture Base, double Weight, bool AfterShips, string Why)> Candidates(BattlePicture picture, Doctrine d)
        {
            var found = new List<(BasePicture, double, bool, string)>();
            foreach (BasePicture b in picture.Bases.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                bool threat = Threatens(picture, d, b);
                // (A quiet field is struck only when its side knows it is in use (Known): never an empty one.)
                if (!threat && !Known(b))
                    continue;
                string use = b.StrikersOver > 0 ? $"{b.StrikersOver} strike aircraft over it" : b.AirOver > 0 ? $"{b.AirOver} aircraft over it"
                    : b.AircraftSeen > 0 && b.SeenHoursAgo <= SeenHours ? $"{b.AircraftSeen} aircraft seen on it {b.SeenHoursAgo:0} h ago" : "aircraft seen over it earlier in the battle";
                string why = threat ? $"it threatens the fleet ({use})" : $"a field in use beyond {d.FieldThreatNm:0} nm ({use})";
                switch (d.Fields)
                {
                    case FieldHabit.Rarely when threat && d.FieldThreatPriority > 0:
                        found.Add((b, d.FieldThreatPriority, true, why));
                        break;
                    case FieldHabit.ThreatOnly when threat && d.FieldThreatPriority > 0:
                    case FieldHabit.Alpha when threat && d.FieldThreatPriority > 0:
                        found.Add((b, d.FieldThreatPriority, false, why));
                        break;
                    case FieldHabit.Alpha when !threat && d.FieldPriority > 0:
                        found.Add((b, d.FieldPriority, true, why));
                        break;
                }
            }
            return found;
        }

        // The fighters its side reckons over a field: identified ones near it (AirCommander.EnemyFighters), or a share of the aircraft its
        // intel saw on it, whichever is more.
        public static int EnemyFighters(BattlePicture picture, Doctrine d, BasePicture b) =>
            Math.Max(AirCommander.EnemyFighters(picture, d, b.Track),
                     b.AircraftSeen > 0 && b.SeenHoursAgo <= SeenHours ? (int)Math.Ceiling(b.AircraftSeen * FighterShareSeen - 1e-9) : 0);

        // The strikers a field's known air defence calls for.
        public static int StrikersFor(Doctrine d, BasePicture b) =>
            Math.Max(BaseStrikers, (int)Math.Ceiling(d.BombersPerAaw * Defence(b) - 1e-9) + BaseStrikersPerSam * b.Sams.Count);

        public static BasePicture Of(BattlePicture picture, string key) => picture.Bases.FirstOrDefault(b => b.Key == key);
    }
}
