using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DynamicCampaignMod.Core.Geo
{
    // (Rework H1b) A small reader of ESRI shapefiles, enough for Natural Earth's admin-0 countries: the .shp's Polygon records (type 5, each
    // its rings of [lon, lat] points, outer rings and holes alike: an even-odd fill sorts them), and the .dbf's text fields (ADM0_A3, ADMIN,
    // NAME ...). ((Campaign editor on the globe) Out of tools/LandBake into Core: the game bakes a campaign the editor saved, so
    // the Natural Earth files (public domain) ship with the mod, in mod/editor/world.)
    internal sealed class ShapeFeature
    {
        public int Record;
        public readonly Dictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Each ring's points, [lon, lat].
        public readonly List<double[][]> Rings = new List<double[][]>();

        public string this[string field] => Fields.TryGetValue(field, out string v) ? v : null;

        public override string ToString() => $"{this["ADM0_A3"]} {this["ADMIN"]} ({Rings.Count} rings)";
    }

    internal static class Shapefile
    {
        // The features of <path>.shp with their <path>.dbf fields, in the files' order.
        public static List<ShapeFeature> Read(string shpPath)
        {
            string dbfPath = Path.ChangeExtension(shpPath, ".dbf");
            List<Dictionary<string, string>> records = ReadDbf(dbfPath);
            var features = new List<ShapeFeature>();
            using var reader = new BinaryReader(File.OpenRead(shpPath));
            // (The header: file code 9994 big-endian, the length in 16-bit words, the shape type at 32.)
            if (BigEndian(reader.ReadInt32()) != 9994)
                throw new InvalidDataException($"{shpPath} is not a shapefile.");
            reader.BaseStream.Position = 24;
            long length = 2L * BigEndian(reader.ReadInt32());
            reader.BaseStream.Position = 100;
            while (reader.BaseStream.Position < length)
            {
                int number = BigEndian(reader.ReadInt32());
                int words = BigEndian(reader.ReadInt32());
                long next = reader.BaseStream.Position + 2L * words;
                int type = reader.ReadInt32();
                var feature = new ShapeFeature { Record = number };
                if (number - 1 < records.Count)
                    foreach (var field in records[number - 1])
                        feature.Fields[field.Key] = field.Value;
                if (type == 5)
                {
                    reader.BaseStream.Position += 32;
                    int parts = reader.ReadInt32(), points = reader.ReadInt32();
                    var starts = new int[parts];
                    for (int i = 0; i < parts; i++)
                        starts[i] = reader.ReadInt32();
                    var all = new double[points][];
                    for (int i = 0; i < points; i++)
                        all[i] = new[] { reader.ReadDouble(), reader.ReadDouble() };
                    for (int i = 0; i < parts; i++)
                    {
                        int end = i + 1 < parts ? starts[i + 1] : points;
                        feature.Rings.Add(all.Skip(starts[i]).Take(end - starts[i]).ToArray());
                    }
                }
                else if (type != 0)
                    throw new InvalidDataException($"{shpPath}: record {number} is of shape type {type}; only polygons (5) are read.");
                features.Add(feature);
                reader.BaseStream.Position = next;
            }
            return features;
        }

        private static int BigEndian(int v) =>
            (int)(((uint)v & 0xFF) << 24 | ((uint)v & 0xFF00) << 8 | ((uint)v & 0xFF0000) >> 8 | ((uint)v & 0xFF000000) >> 24);

        // dBase III: a 32-byte header (records, header and record lengths), 32-byte field descriptors up to 0x0D, then fixed-width records,
        // each led by its deletion flag. Text as UTF-8 (Natural Earth's .cpg says so).
        private static List<Dictionary<string, string>> ReadDbf(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            int count = BitConverter.ToInt32(data, 4), headerLength = BitConverter.ToInt16(data, 8), recordLength = BitConverter.ToInt16(data, 10);
            var fields = new List<(string Name, int Length)>();
            for (int at = 32; at + 32 <= headerLength && data[at] != 0x0D; at += 32)
            {
                string name = Encoding.ASCII.GetString(data, at, 11).TrimEnd('\0', ' ');
                fields.Add((name, data[at + 16]));
            }
            var records = new List<Dictionary<string, string>>();
            for (int i = 0; i < count; i++)
            {
                int at = headerLength + i * recordLength + 1;
                var record = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, fieldLength) in fields)
                {
                    record[name] = Encoding.UTF8.GetString(data, at, fieldLength).Trim().Trim('\0').Trim();
                    at += fieldLength;
                }
                records.Add(record);
            }
            return records;
        }
    }
}
