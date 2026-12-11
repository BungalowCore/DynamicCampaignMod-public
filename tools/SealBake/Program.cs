using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;

// (Rework G8, open point 4 (a): "bake what never moves") The SEAL insertion's spots, worked out once:
//   dotnet run --project tools/SealBake -- <campaign.json> <terrain data folder> [out.json]
// The terrain folder is the game's StreamingAssets/original/terrain/data (lowres.raw and the sea bed tiles). Each base's place (a port, or an airfield with no port beside it)
// gets its ring off the coast (SealInsertions.RingNear) or none; written as { "placeId": [ringLat, ringLon, beachLat, beachLon], "inland": [] } to out.json, by default
// seal_spots.json beside campaign.json, which Admiralty.SpotOf reads at load. Bake again when a base moves.
internal static class Program
{
    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: SealBake <campaign.json> <terrain data folder> [out.json]");
            return 2;
        }
        CampaignDefinition campaign = CampaignDefinition.Load(args[0]);
        if (campaign.comingSoon)
        {
            Console.WriteLine($"'{campaign.name}' is coming soon: nothing to bake.");
            return 0;
        }
        string folder = args[1];
        string output = args.Length > 2 ? args[2] : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0])) ?? "", Admiralty.SealSpotsFile);
        var nav = new NavGrid(Heightmap.Load(campaign.bounds, Path.Combine(folder, "lowres.raw")).Carve(campaign.straits), campaign.bounds);
        var seabed = new SeabedFiles(folder, p => nav.DepthM(p));
        var spots = new SortedDictionary<string, double[]>(StringComparer.Ordinal);
        var timer = Stopwatch.StartNew();
        foreach (BaseDefinition b in campaign.bases.OrderBy(x => campaign.ColocatedPort(x) != null ? 1 : 0).ThenBy(x => x.id, StringComparer.Ordinal))
        {
            BaseDefinition place = campaign.ColocatedPort(b) ?? b;
            if (spots.ContainsKey(place.id))
                continue;
            var at = new GeoPoint(place.lat, place.lon);
            Seabed bed = seabed.Around(at);
            if (bed == null)
            {
                Console.Error.WriteLine($"{place.id}: the sea bed can't be read ({seabed.Failure}).");
                return 1;
            }
            long started = timer.ElapsedMilliseconds;
            SealInsertions.Spot spot = SealInsertions.RingNear(bed, at);
            spots[place.id] = spot == null ? new double[0] : new[] { Round(spot.Ring.Lat), Round(spot.Ring.Lon), Round(spot.Beach.Lat), Round(spot.Beach.Lon) };
            Console.WriteLine($"  {place.id,-20} {(spot == null ? "no ring" : $"ring {spot.ToLandNm:0.0} nm off land, {spot.ToBaseNm:0.0} nm from the base")} ({timer.ElapsedMilliseconds - started} ms)");
        }
        File.WriteAllText(output, JsonConvert.SerializeObject(spots, Formatting.Indented) + Environment.NewLine);
        Console.WriteLine($"{spots.Count} places, {spots.Values.Count(v => v.Length > 0)} with a ring, in {timer.ElapsedMilliseconds} ms ({seabed.Loads} sea bed windows read): {output}");
        return 0;
    }

    private static double Round(double value) => Math.Round(value, 5);
}
