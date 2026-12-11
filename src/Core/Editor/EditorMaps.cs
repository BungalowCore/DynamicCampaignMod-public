using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Editor
{
    // The baked land and sea sectors as the page draws them (/api/land, /api/sectors): what tools/EditorExport wrote for the flat page
    // (Cells, Borders, Sectors), with the rasters whole instead of a Mercator picture, so the globe looks a place up as the game does.
    internal sealed partial class EditorApi
    {
        // (The last answer of each kind, kept while the files it was made from stay as they are: the land of a Pacific campaign is 15 MB
        // of JSON, made in about a second.)
        private readonly Dictionary<string, (string Stamp, byte[] Bytes)> _maps = new Dictionary<string, (string, byte[])>(StringComparer.OrdinalIgnoreCase);

        // (The stamp is taken before `make` reads any file: an answer made from files a save replaces meanwhile is kept under the older
        // stamp, which no longer matches, never under the newer one. `make` gives the answer's text, or null and why in `error` (a 422).)
        private delegate string Maker(out string error);

        private EditorResponse Cached(string key, string dir, string[] files, Maker make)
        {
            string stamp = string.Join("|", files.Select(f => Path.Combine(dir, f)).Select(f => File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks + ":" + new FileInfo(f).Length : "-"));
            lock (_maps)
                if (_maps.TryGetValue(key + dir, out var kept) && kept.Stamp == stamp)
                    return new EditorResponse { Bytes = kept.Bytes };
            string made = make(out string error);
            if (made == null)
                return Error(422, error);
            byte[] bytes = Utf8.GetBytes(made);
            lock (_maps)
                _maps[key + dir] = (stamp, bytes);
            return new EditorResponse { Bytes = bytes };
        }

        private static CampaignDefinition LoadForMaps(string dir, out string error)
        {
            error = null;
            try
            {
                return CampaignDefinition.Load(Path.Combine(dir, CampaignFile));
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                error = e.Message;
                return null;
            }
        }

        // The land cells: their ids, hexes, countries, centres, neighbours, coasts and start owners (the game's own rule, LandFronts.StartOwnerOf,
        // as tools/EditorExport's Cells), the countries' borders, and the raster: each 0.05° pixel's cell index + 1 (0 none), 16 bits.
        private EditorResponse LandAnswer(string dir, bool mine)
        {
            if (!File.Exists(Path.Combine(dir, LandMap.TableFile)) || !File.Exists(Path.Combine(dir, LandMap.RasterFile)))
                return JsonText("{\"none\":true}");
            return Cached("land:", dir, new[] { CampaignFile, LandMap.TableFile, LandMap.RasterFile, LandBorders.File }, (out string error) =>
            {
                CampaignDefinition campaign = LoadForMaps(dir, out error);
                return campaign == null ? null : LandJson(LandMap.Load(dir), campaign);
            });
        }

        internal static string LandJson(LandMap map, CampaignDefinition campaign)
        {
            if (map.Cells.Count >= ushort.MaxValue)
                throw new InvalidDataException($"{map.Cells.Count} land cells: more than the page's 16-bit raster holds.");
            string[] owners = new string[map.Cells.Count];
            if (campaign.landWar != null)
            {
                // (Without the painted cells, "startCells": the page lays those over these owners itself, so that its brush can put a hex
                // back as it was before anybody painted it.)
                Dictionary<string, string> painted = campaign.landWar.startCells;
                campaign.landWar.startCells = new Dictionary<string, string>();
                try
                {
                    var state = new CampaignState { Definition = campaign };
                    state.Fronts.Started = true;
                    var land = new LandFronts(state, map);
                    foreach (LandCell cell in map.Cells)
                        owners[cell.Index] = land.StartOwnerOf(cell);
                }
                finally
                {
                    campaign.landWar.startCells = painted;
                }
            }
            var countries = map.Cells.Select(c => c.Country).Distinct().ToList();
            var index = countries.Select((c, i) => (c, i)).ToDictionary(p => p.c, p => p.i);
            GeoBounds b = campaign.bounds;
            var text = new StringBuilder(64 * map.Cells.Count + 4 * map.Rows * map.Cols / 3 + 1024);
            text.Append("{\"hash\":").Append(EditorJson.Quote(map.CampaignHash)).Append(",\"stale\":").Append(map.CampaignHash != LandMap.CampaignInputsHash(campaign) ? "true" : "false");
            text.Append(",\"origin\":[").Append(R(map.Grid.OriginLat)).Append(',').Append(R(map.Grid.OriginLon)).Append(']');
            text.Append(",\"window\":{\"row0\":").Append(map.Row0).Append(",\"col0\":").Append(map.Col0).Append(",\"rows\":").Append(map.Rows).Append(",\"cols\":").Append(map.Cols)
                .Append(",\"pixelDeg\":").Append(R(LandMap.PixelDeg)).Append('}');
            text.Append(",\"countries\":[").Append(string.Join(",", countries.Select(EditorJson.Quote))).Append(']');
            text.Append(",\"cells\":{\"ids\":[");
            Join(text, map.Cells, c => text.Append('"').Append(c.Id).Append('"'));
            text.Append("],\"q\":[");
            Join(text, map.Cells, c => text.Append(c.Q));
            text.Append("],\"r\":[");
            Join(text, map.Cells, c => text.Append(c.R));
            text.Append("],\"country\":[");
            Join(text, map.Cells, c => text.Append(index[c.Country]));
            text.Append("],\"centres\":[");
            Join(text, map.Cells, c => text.Append(F(c.Centre.Lat)).Append(',').Append(F(b.Continuous(c.Centre.Lon))));
            text.Append("],\"neighbours\":[");
            Join(text, map.Cells, c =>
            {
                text.Append('[');
                for (int k = 0; k < c.Neighbours.Length; k++)
                    text.Append(k > 0 ? "," : "").Append(c.Neighbours[k].Index);
                text.Append(']');
            });
            text.Append("],\"coast\":[");
            Join(text, map.Cells, c => text.Append(c.Coast ? '1' : '0'));
            text.Append("],\"owner\":[");
            Join(text, map.Cells, c => text.Append(EditorJson.Quote(owners[c.Index] ?? "")));
            text.Append("]},\"borders\":[");
            for (int k = 0; k < map.Borders.Count; k++)
            {
                LandBorder border = map.Borders[k];
                text.Append(k > 0 ? ",[" : "[");
                int points = border.X2.Length + (border.Closed && border.X2.Length > 0 ? 1 : 0);
                for (int i = 0; i < points; i++)
                {
                    int p = i % border.X2.Length;
                    double lon = b.Continuous((border.X2[p] / 2.0 + map.Col0) * LandMap.PixelDeg - 180), lat = 90 - (border.Y2[p] / 2.0 + map.Row0) * LandMap.PixelDeg;
                    text.Append(i > 0 ? "," : "").Append(F(lat)).Append(',').Append(F(lon));
                }
                text.Append(']');
            }
            var raster = new byte[2 * map.Rows * map.Cols];
            for (int row = 0, at = 0; row < map.Rows; row++)
                for (int col = 0; col < map.Cols; col++, at += 2)
                {
                    int value = map.RasterValue(row, col);
                    raster[at] = (byte)value;
                    raster[at + 1] = (byte)(value >> 8);
                }
            text.Append("],\"raster\":\"").Append(Convert.ToBase64String(raster)).Append("\"}");
            return text.ToString();
        }

        // The sea sectors: each one's id, name and label place, their borders as the map draws them (SectorMap.BordersOf, as tools/EditorExport's
        // Sectors), and the raster: each 0.1° pixel's byte (low 7 bits the sector's index + 1, 0x80 sea).
        private EditorResponse SectorsAnswer(string dir, bool mine)
        {
            if (!File.Exists(Path.Combine(dir, SectorMap.File)))
                return JsonText("{\"none\":true}");
            // (The regions file named by the text, for the stamp: read before the campaign is loaded, whose own read may be newer.)
            string regions = RegionsFileOf(File.ReadAllText(Path.Combine(dir, CampaignFile)));
            var files = new List<string> { CampaignFile, SectorMap.File };
            if (regions != null && ValidFolderName(regions))
                files.Add(Path.Combine("..", regions));
            return Cached("sectors:", dir, files.ToArray(), (out string error) =>
            {
                CampaignDefinition campaign = LoadForMaps(dir, out error);
                return campaign == null ? null : SectorsJson(SectorMap.Load(dir), campaign);
            });
        }

        internal static string SectorsJson(SectorMap map, CampaignDefinition campaign)
        {
            GeoBounds b = campaign.bounds;
            var text = new StringBuilder(map.Raster.Length * 4 / 3 + 65536);
            text.Append("{\"hash\":").Append(EditorJson.Quote(map.CampaignHash)).Append(",\"stale\":").Append(map.CampaignHash != SectorMap.InputsHash(campaign) ? "true" : "false");
            text.Append(",\"window\":{\"row0\":").Append(map.Row0).Append(",\"col0\":").Append(map.Col0).Append(",\"rows\":").Append(map.Rows).Append(",\"cols\":").Append(map.Cols)
                .Append(",\"pixelDeg\":").Append(R(SectorMap.PixelDeg)).Append('}');
            text.Append(",\"sectors\":[");
            for (int i = 0; i < map.SectorIds.Length; i++)
            {
                string id = map.SectorIds[i];
                string name = campaign.sectors.FirstOrDefault(s => s.id == id)?.name ?? id;
                text.Append(i > 0 ? "," : "").Append("{\"id\":").Append(EditorJson.Quote(id)).Append(",\"name\":").Append(EditorJson.Quote(name))
                    .Append(",\"lat\":").Append(F(map.Labels[i].Lat)).Append(",\"lon\":").Append(F(b.Continuous(map.Labels[i].Lon))).Append('}');
            }
            text.Append("],\"lines\":[");
            List<LandBorders.Line> lines = SectorMap.BordersOf(map).All;
            for (int k = 0; k < lines.Count; k++)
            {
                LandBorders.Line line = lines[k];
                text.Append(k > 0 ? ",[" : "[");
                for (int i = 0; i < line.Lat.Length; i++)
                    text.Append(i > 0 ? "," : "").Append(F(line.Lat[i])).Append(',').Append(F(b.Continuous(line.Lon[i])));
                text.Append(']');
            }
            text.Append("],\"raster\":\"").Append(Convert.ToBase64String(map.Raster)).Append("\"}");
            return text.ToString();
        }

        private static void Join<T>(StringBuilder text, IReadOnlyList<T> items, Action<T> each)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0)
                    text.Append(',');
                each(items[i]);
            }
        }

        // A place to a thousandth of a degree (about 100 m: finer than any pixel of either raster).
        private static string F(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

        private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    }
}
