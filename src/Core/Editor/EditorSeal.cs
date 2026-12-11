using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Editor
{
    // ((Campaign editor 1.1, P1, breakage 9) seal_spots.json, the SEAL insertion's rings baked beside a campaign by tools/SealBake, kept true
    // by the save. The game reads a place's ring from the file first (Admiralty.SpotOf: by LandSites.PlaceKey, an airfield's colocated port
    // or the base itself) and surveys one into the save only for a place the file lacks. So a ring left for a place the save moved, renamed
    // or deleted would stand for good. The save works the file out again for exactly the places it changed, with the game's own code as
    // tools/SealBake runs it (SealInsertions.RingNear on the sea bed round the place, the campaign's carved heights beneath), inside the same
    // all-or-nothing save as the land and sector bakes: a place gone loses its entry, a place new or moved gets its ring again, every other
    // entry is kept as it is. A changed theatre or strait changes the heights under every ring: then every place is done again. Where the sea
    // bed can't be read (a host without the game's terrain files) the changed places' entries are dropped instead, and the game's own survey
    // takes them over in play. A campaign with no file gets none (the game surveys every place), and Copy carries a true file.)
    internal sealed partial class EditorApi
    {
        // The new text of the campaign's seal_spots.json after a save of `now` over the campaign as the folder has it, or null when the
        // file needs no change (or there is none). `dropped`: the places left to the game's survey.
        // ((Campaign editor 1.1, P2a) `sent`: the file's text as the page sends it with the save (EditorSea.Sidecars has read it as the game
        // does), taken in place of the folder's: the same places worked out again over it, and always written.)
        internal string SealSpotsAfter(string dir, CampaignDefinition now, out int baked, out int dropped, string sent = null)
        {
            baked = dropped = 0;
            string file = Path.Combine(dir, Admiralty.SealSpotsFile);
            if (sent == null && !File.Exists(file))
                return null;
            Dictionary<string, double[]> spots;
            try
            {
                spots = JsonConvert.DeserializeObject<Dictionary<string, double[]>>(sent ?? File.ReadAllText(file)) ?? new Dictionary<string, double[]>();
            }
            catch (JsonException)
            {
                // (A file the game can't read is no spots to it either, AdmiraltySeal.ReadBakedSpots, which surveys every place in play.
                // Only the places new since the folder's campaign.json are worked out below; with none, the file is left as it is.)
                spots = new Dictionary<string, double[]>();
            }
            CampaignDefinition before = null;
            try
            {
                before = CampaignDefinition.Load(Path.Combine(dir, CampaignFile));
            }
            catch (Exception e) when (e is InvalidDataException || e is IOException || e is JsonException || e is UnauthorizedAccessException)
            {
                // (The file on disk doesn't load: every place counts as changed.)
            }
            Dictionary<string, GeoPoint> placesNow = PlacesOf(now), placesBefore = before == null ? new Dictionary<string, GeoPoint>() : PlacesOf(before);
            bool everywhere = before == null || JsonConvert.SerializeObject(before.bounds) != JsonConvert.SerializeObject(now.bounds)
                              || StraitPoints(before) != StraitPoints(now);
            var result = new SortedDictionary<string, double[]>(StringComparer.Ordinal);
            var redo = new List<string>();
            foreach (var spot in spots)
            {
                if (!placesNow.TryGetValue(spot.Key, out GeoPoint at))
                    continue;                                   // (a place gone: its ring with it)
                if (everywhere || !placesBefore.TryGetValue(spot.Key, out GeoPoint was) || was.Lat != at.Lat || was.Lon != at.Lon)
                    redo.Add(spot.Key);
                else
                    result[spot.Key] = spot.Value;
            }
            // (A place the save made, or one renamed into being: worked out as SealBake would have.)
            foreach (string id in placesNow.Keys)
                if (!placesBefore.ContainsKey(id) && !spots.ContainsKey(id))
                    redo.Add(id);
            if (redo.Count == 0 && result.Count == spots.Count && sent == null)
                return null;
            if (redo.Count > 0)
            {
                var nav = new NavGrid(Heightmap.Load(now.bounds, Options.HeightmapPath).Carve(now.straits), now.bounds);
                var seabed = new SeabedFiles(Path.GetDirectoryName(Path.GetFullPath(Options.HeightmapPath)) ?? "", p => nav.DepthM(p));
                foreach (string id in redo.Distinct().OrderBy(x => x, StringComparer.Ordinal))
                {
                    GeoPoint at = placesNow[id];
                    Seabed bed = seabed.Around(at);
                    if (bed == null)
                    {
                        dropped++;
                        continue;
                    }
                    SealInsertions.Spot spot = SealInsertions.RingNear(bed, at);
                    result[id] = spot == null ? new double[0] : new[] { Round(spot.Ring.Lat), Round(spot.Ring.Lon), Round(spot.Beach.Lat), Round(spot.Beach.Lon) };
                    baked++;
                }
            }
            // (tools/SealBake's own writing: sorted by place, indented, a line end after.)
            return JsonConvert.SerializeObject(result, Formatting.Indented) + Environment.NewLine;
        }

        // Each place a ring is kept for and where it stands: a base, or for an airfield beside its port ("colocated") the port (SealBake's
        // places, LandSites.PlaceKey).
        private static Dictionary<string, GeoPoint> PlacesOf(CampaignDefinition definition)
        {
            var places = new Dictionary<string, GeoPoint>(StringComparer.Ordinal);
            foreach (BaseDefinition b in definition.bases)
            {
                BaseDefinition place = definition.ColocatedPort(b) ?? b;
                places[place.id] = new GeoPoint(place.lat, place.lon);
            }
            return places;
        }

        private static double Round(double value) => Math.Round(value, 5);

        // ((Campaign editor 1.1, P1, review) What of the straits changes a height under a ring: Heightmap.Carve reads each strait's points
        // and nothing else, so a strait renamed or its land link ticked leaves every ring as it is.)
        private static string StraitPoints(CampaignDefinition definition) =>
            JsonConvert.SerializeObject((definition.straits ?? new List<StraitDefinition>()).Select(s => s?.points));
    }
}
