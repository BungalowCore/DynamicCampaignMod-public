using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Game.Session
{
    // Writes a campaign definition in the format of the game's own (hidden) campaign engine, so its map
    // screen, city panels and movement run our theatre. See CampaignMain.LoadScenario / InitialiseSpawns.
    //
    // Notes on that format:
    // - Data files are opened as Path.Combine(streamingAssets, "original", entry); an absolute entry wins,
    //   so we point at the generated files directly.
    // - Any file key left out falls back to Triassic's Atlantic test data (map labels, patrol areas), so
    //   every key is written, unused ones pointing at an empty file.
    // - The campaign.ini path must contain "campaigns" (CampaignMain.Initialise splits on it).
    internal static class TriassicCampaignFiles
    {
        public static string PortRef(BaseDefinition b) => "Port " + b.name;
        public static string AirportRef(BaseDefinition b) => "AB " + b.name;

        // Writes everything to <folder> and returns the path of the generated campaign.ini. The player commands
        // `playerSideId` (the game colours bases friendly or enemy by the sides' nations).
        public static string Write(CampaignDefinition campaign, NavGrid nav, string folder, string playerSideId)
        {
            Directory.CreateDirectory(folder);
            string P(string file) => Path.Combine(folder, file).Replace('\\', '/');

            File.WriteAllText(P("empty.ini"), "");
            File.WriteAllText(P("ports.ini"), Ports(campaign, nav));
            File.WriteAllText(P("airports.ini"), Airports(campaign));
            File.WriteAllText(P("cities.ini"), Cities(campaign));
            File.WriteAllText(P("map_labels.ini"), Labels(campaign));

            var ini = new StringBuilder();
            ini.AppendLine("[Campaign]");
            ini.AppendLine("Difficulty=4");
            ini.AppendLine("BackgroundTraffic=Disabled");
            ini.AppendLine($"MapLabelsFiles={P("map_labels.ini")}");
            ini.AppendLine($"PatrolAreasFiles={P("empty.ini")}");
            ini.AppendLine($"PortsFiles={P("ports.ini")}");
            ini.AppendLine($"SeaPointsFiles={P("empty.ini")}");
            ini.AppendLine($"SeaLinksFiles={P("empty.ini")}");
            ini.AppendLine($"AirportsFiles={P("airports.ini")}");
            ini.AppendLine($"AirPointsFiles={P("empty.ini")}");
            ini.AppendLine($"AirLinksFiles={P("empty.ini")}");
            ini.AppendLine($"InstallationsFiles={P("empty.ini")}");
            ini.AppendLine($"CitiesFiles={P("cities.ini")}");
            ini.AppendLine($"LandPointsFiles={P("empty.ini")}");
            ini.AppendLine($"LandLinksFiles={P("empty.ini")}");
            ini.AppendLine();
            ini.AppendLine("[Language_en]");
            // (One line each, nothing the game takes for a comment: 0.22, IniText. The description's paragraphs were lines of
            // their own, where a "[" or "=" would have made a section or a key.)
            ini.AppendLine($"Name={IniText.Value(campaign.name)}");
            ini.AppendLine($"Description={IniText.Value(campaign.description)}");
            ini.AppendLine();
            ini.AppendLine("[Environment]");
            ini.AppendLine($"StartYear={campaign.start.Year}");
            ini.AppendLine($"StartMonth={campaign.start.Month}");
            ini.AppendLine($"StartDay={campaign.start.Day}");
            ini.AppendLine($"StartHour={campaign.start.Hour}");
            ini.AppendLine($"StartMinutes={campaign.start.Minute}");
            ini.AppendLine();

            SideDefinition player = campaign.Side(playerSideId), enemy = campaign.sides.First(s => s.id != playerSideId);
            ini.AppendLine("[PlayerSide]");
            ini.AppendLine($"PlayerNation={player.nations.First()}");
            ini.AppendLine($"FriendlyNations={string.Join(",", player.nations.Skip(1))}");
            ini.AppendLine();
            ini.AppendLine("[EnemySide]");
            ini.AppendLine($"EnemyNations={string.Join(",", enemy.nations)}");
            ini.AppendLine();

            // Forces live in the mod's campaign state (Core/State) and are put on the map by Game/Mirror, so
            // the game spawns none, and its mission, event and objective systems stay unused.
            foreach (string section in new[] { "PlayerSurfaceGroups", "PlayerAirGroups", "PlayerLandGroups", "EnemySurfaceGroups", "EnemyAirGroups", "EnemyLandGroups" })
                ini.AppendLine($"[{section}]\nNumberOfGroups=0\n");
            ini.AppendLine("[Missions]\nNumberOfMissionFiles=0\n");
            ini.AppendLine("[Events]\nNumberOfEventFiles=0\n");
            ini.AppendLine("[Objectives]\nNumberOfObjectives=0");

            string path = P("campaign.ini");
            File.WriteAllText(path, ini.ToString());
            return path;
        }

        private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        private static string Loc(double lat, double lon) => $"{F(lat)}, {F(GeoPoint.Lon180(lon))}";

        private static string Ports(CampaignDefinition campaign, NavGrid nav)
        {
            var sb = new StringBuilder();
            foreach (BaseDefinition b in campaign.bases.Where(b => b.kind != BaseKind.AirBase))
            {
                // Ships leaving port appear at the egress point: the port's open water, as our groups sail out to (Orders.Egress, 0.22).
                GeoPoint egress = Core.Sim.Orders.Egress(nav, new GeoPoint(b.lat, b.lon)) ?? new GeoPoint(b.lat, b.lon);
                sb.AppendLine($"[{PortRef(b)}]");
                sb.AppendLine("Role=Military");
                sb.AppendLine($"Location={Loc(b.lat, b.lon)}");
                sb.AppendLine($"EgressPointLocation={Loc(egress.Lat, egress.Lon)}");
                sb.AppendLine($"Nation={b.nation}");
                sb.AppendLine("Movements=0");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static string Airports(CampaignDefinition campaign)
        {
            var sb = new StringBuilder();
            // Airfields next to their port (or marked colocated) are shown with it (CampaignDefinition.ColocatedPort): no marker of their own.
            foreach (BaseDefinition b in campaign.bases.Where(b => b.kind == BaseKind.AirBase && campaign.ColocatedPort(b) == null))
            {
                sb.AppendLine($"[{AirportRef(b)}]");
                sb.AppendLine("Role=Military");
                sb.AppendLine($"Location={Loc(b.lat, b.lon)}");
                sb.AppendLine($"Nation={b.nation}");
                sb.AppendLine("Movements=0");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        // Cities are what the map shows and what opens the base panel; each base is its own city.
        private static string Cities(CampaignDefinition campaign)
        {
            var sb = new StringBuilder();
            foreach (BaseDefinition b in campaign.bases.Where(b => campaign.ColocatedPort(b) == null))
            {
                bool air = b.kind == BaseKind.AirBase;
                sb.AppendLine($"[{b.name}]");
                sb.AppendLine($"Location={Loc(b.lat, b.lon)}");
                sb.AppendLine($"Nation={b.nation}");
                sb.AppendLine(air ? $"Airports={AirportRef(b)}" : $"Ports={PortRef(b)}");
                sb.AppendLine(air ? "ShowAs=Airport" : "ShowAs=Port");
                sb.AppendLine("StartingLogistics=0");
                sb.AppendLine($"LogisticsGrowthPerDay={F(b.income)}");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static string Labels(CampaignDefinition campaign)
        {
            var sb = new StringBuilder();
            foreach (MapLabelDefinition label in campaign.labels)
            {
                sb.AppendLine($"[{label.text}]");
                sb.AppendLine($"Location={Loc(label.lat, label.lon)}");
                sb.AppendLine("Colour=180,255,255,255");
                sb.AppendLine($"FontSize={label.fontSize}");
                sb.AppendLine();
            }
            return sb.ToString();
        }
    }
}
