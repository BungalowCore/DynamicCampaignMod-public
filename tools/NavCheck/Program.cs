using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// dotnet run --project tools/NavCheck -- <campaign.json> <lowres.raw> <out.png> [fromId:toId ...]
// Prints each base's distance to navigable water, routes the given base pairs (or every naval base
// to every other one) and renders the grid, bases and routes to a PNG.
internal static class Program
{
    private static int Main(string[] args)
    {
        // (In the invariant culture, as the game and the tests run: "4.5 nm", not "4,5 nm".)
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: NavCheck <campaign.json> <lowres.raw> <out.png> [from:to ...]");
            return 2;
        }
        // CampaignDefinition.Load only needs Newtonsoft; Unity is never touched at runtime here.
        CampaignDefinition campaign = CampaignDefinition.Load(args[0]);
        // (0.25) A campaign coming soon is its header alone: no map, no bases to check.
        if (campaign.comingSoon)
        {
            Console.WriteLine($"'{campaign.name}' is coming soon (the header only): nothing to check.");
            return 0;
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Heightmap heightmap = Heightmap.Load(campaign.bounds, args[1]).Carve(campaign.straits);
        var nav = new NavGrid(heightmap, campaign.bounds);
        // (0.25) The game's unit files beside the heightmap (StreamingAssets/original/terrain/data/lowres.raw): the aircraft's squadrons.
        SampleCatalog.Units = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1])), "..", ".."));
        Console.WriteLine($"Grid {nav.Cols}x{nav.Rows} built in {timer.ElapsedMilliseconds} ms");

        int problems = 0;
        Console.WriteLine("\nBases (distance from base to first navigable cell):");
        foreach (BaseDefinition b in campaign.bases)
        {
            var p = new GeoPoint(b.lat, b.lon);
            string where = nav.TryNearestSea(p, out int c, out int r)
                ? $"{GeoPoint.DistanceNm(p, new GeoPoint(campaign.bounds.latMin + (r + 0.5) * NavGrid.CellDeg, campaign.bounds.lonMin + (c + 0.5) * NavGrid.CellDeg)),5:0.0} nm"
                : "NO WATER";
            if (where == "NO WATER" && b.kind != BaseKind.AirBase)
                problems++;
            Console.WriteLine($"  {b.id,-18} {b.kind,-9} {where}");
        }

        // (0.22: land units are on land when the battle starts) Room ashore for each base's whole garrison
        // (Invasions.MostDefenders), on solid land, as a battle places it (Battles.LandSpots).
        Console.WriteLine("\nGarrisons ashore (land units placed / wanted):");
        foreach (BaseDefinition b in campaign.bases)
        {
            int wanted = Invasions.MostDefenders(campaign, b);
            if (wanted == 0)
                continue;
            int placed = Battles.LandSpots(nav, new GeoPoint(b.lat, b.lon), wanted, out bool island).Count;
            if (placed < wanted)
                problems++;
            Console.WriteLine($"  {b.id,-18} {placed,2} / {wanted,2}{(placed < wanted ? "  NO ROOM" : island ? "  on the base (an atoll: checked in battle)" : "")}");
        }

        // (0.22: at the start of a port battle, the ships in port do not spawn on land) Every port's egress
        // (Orders.Egress, where a group sails out to and a port battle starts it) in open water: the heightmap's cell and its
        // eight neighbours NavGrid.OpenWaterDepthM deep (else ShallowWaterDepthM: an enclosed bay), by sea from the port.
        Console.WriteLine("\nShips afloat (each port's egress: sea distance from its water point, depth there):");
        int afloatOpen = 0, afloatShallow = 0;
        foreach (BaseDefinition b in campaign.bases.Where(b => b.kind != BaseKind.AirBase))
        {
            var p = new GeoPoint(b.lat, b.lon);
            GeoPoint? egress = Orders.Egress(nav, p);
            nav.TrySnapToSea(p, out GeoPoint water);
            string state = egress == null ? "NO WATER"
                : nav.IsOpenWater(egress.Value) ? "open"
                : nav.IsOpenWater(egress.Value, NavGrid.ShallowWaterDepthM) ? "shallow (no deeper water within reach)"
                : "NOT AFLOAT";
            if (egress == null || state == "NOT AFLOAT")
                problems++;
            else if (state == "open")
                afloatOpen++;
            else
                afloatShallow++;
            Console.WriteLine(egress == null ? $"  {b.id,-18} {b.kind,-9} NO WATER"
                : $"  {b.id,-18} {b.kind,-9} {GeoPoint.DistanceNm(water, egress.Value),5:0.0} nm out, {nav.DepthM(egress.Value),5} m  {state}");
        }
        Console.WriteLine($"  Ships afloat: {afloatOpen} ports with open water, {afloatShallow} shallow only.");

        // (0.25, Red Tide's forces at sea at H-hour) Every force deployed at the start ("at") on navigable water, in the sea its home
        // port is in (it can sail home).
        Console.WriteLine("\nForces at sea (navigable, same sea as home):");
        foreach (ForceDefinition f in campaign.forces.Where(f => f.at != null))
        {
            var p = new GeoPoint(f.at[0], f.at[1]);
            BaseDefinition home = campaign.Base(f.@base);
            bool ok = nav.IsNavigable(p) && nav.SameSea(p, new GeoPoint(home.lat, home.lon));
            if (!ok)
                problems++;
            Console.WriteLine($"  {f.name,-40} {f.at[0],6:0.0} {f.at[1],6:0.0}  {(ok ? "ok" : nav.IsNavigable(p) ? "NOT IN ITS HOME'S SEA" : "NOT NAVIGABLE")}");
        }

        var pairs = args.Skip(3).Select(a => a.Split(':')).Select(a => (a[0], a[1])).ToList();
        if (pairs.Count == 0)
        {
            var naval = campaign.bases.Where(b => b.kind == BaseKind.NavalBase).ToList();
            for (int i = 0; i < naval.Count; i++)
                for (int j = i + 1; j < naval.Count; j++)
                    pairs.Add((naval[i].id, naval[j].id));
        }

        Console.WriteLine("\nRoutes:");
        var routes = new List<List<GeoPoint>>();
        foreach (var (fromId, toId) in pairs)
        {
            BaseDefinition from = campaign.bases.First(b => b.id == fromId), to = campaign.bases.First(b => b.id == toId);
            timer.Restart();
            List<GeoPoint> path = nav.FindPath(new GeoPoint(from.lat, from.lon), new GeoPoint(to.lat, to.lon));
            long ms = timer.ElapsedMilliseconds;
            if (path == null)
            {
                problems++;
                Console.WriteLine($"  {fromId,-18} -> {toId,-18} NO ROUTE");
                continue;
            }
            routes.Add(path);
            double direct = GeoPoint.DistanceNm(path[0], path[^1]);
            Console.WriteLine($"  {fromId,-18} -> {toId,-18} {NavGrid.LengthNm(path),6:0} nm (direct {direct,5:0}), {path.Count,2} legs, {ms} ms");
        }

        // Patrols (the enemy AI's standing orders): every point reachable by sea, drawn with the routes.
        Console.WriteLine("\nPatrols:");
        var sim = new CampaignSim(StateFactory.Create(campaign, new SampleCatalog()), nav, new SampleCatalog());
        sim.Advance(sim.State.Now.AddMinutes(1));
        // Patrols of the side the AI commands (the player is the first side here).
        foreach (TaskForce patrol in sim.State.TaskForces.Where(t => !sim.State.IsPlayerSide(t.SideId) && campaign.patrols.Any(p => p.force == t.Name)))
        {
            bool ok = Patrolling(sim, patrol) && patrol.Route.Count > 0;
            // (0.25, Red Tide's blue AI: a group its AI has given another task first, an escort called in, is no problem when every point of its
            // patrol is at sea in its own sea.)
            DynamicCampaignMod.Core.AI.AiTask other = ok ? null : sim.AI.Memory(patrol.SideId).TaskOf(patrol.Id);
            bool reachable = campaign.patrols.First(p => p.force == patrol.Name).points
                .All(p => nav.IsNavigable(new GeoPoint(p[0], p[1])) && nav.SameSea(new GeoPoint(p[0], p[1]), patrol.Position));
            if (!ok && !(other != null && reachable))
                problems++;
            Console.WriteLine($"  {patrol.Name,-36} {(ok ? $"{patrol.Route.Count} legs" : other != null && reachable ? $"points at sea; busy first: {other.Describe(sim.State)}" : "NO ROUTE")}");
            if (ok)
                routes.Add(new[] { patrol.Position }.Concat(patrol.Route.Select(p => p.Point)).ToList());
        }

        Render(args[2], campaign, nav, routes);
        // The files the mod generates for the game's campaign engine, for inspection.
        string gameFiles = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[2])), "game_files");
        DynamicCampaignMod.Game.Session.TriassicCampaignFiles.Write(campaign, nav, gameFiles, campaign.sides[0].id);
        string battle = WriteSampleBattle(sim, Path.Combine(gameFiles, "battles"));
        Console.WriteLine($"\nWrote {args[2]}, {gameFiles} and the sample battle {battle}. Problems: {problems}");
        return problems == 0 ? 0 : 1;
    }

    // A sample battle mission: the first player task force sails to 30 nm from the first patrol, at sea (the
    // first bearing from east round that is), and meets it (within contact range in any waters, and within its
    // sensors' reach for the fog of war), with four aircraft from the nearest airfield. (0.25) With an allied squadron of the AI's (Red
    // Tide's), the player's group at sea nearest its field is set 30 nm off it instead and met there (a forced contact), so that the
    // mission writes the allies' flags (their parked aircraft's squadron, Battles: AircraftSpec.SquadronOf); the lines are listed.
    private static string WriteSampleBattle(CampaignSim sim, string folder)
    {
        Squadron allied = sim.State.Squadrons.FirstOrDefault(s => !sim.State.IsPlayerSide(s.SideId) && s.Nation != null && s.Airframes.Count > 0);
        TaskForce ours;
        Engagement contact;
        if (allied != null)
        {
            GeoPoint at = sim.State.Position(sim.State.Base(allied.BaseId));
            ours = sim.State.TaskForces.Where(t => sim.State.IsPlayerSide(t.SideId) && t.AtSea && t.Convoy == null)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, at)).First();
            ours.Position = Enumerable.Range(0, 24).Select(k => GeoPoint.Offset(at, 90 + 15 * k, 30))
                .Where(p => sim.Nav.IsNavigable(p) && sim.Nav.CoastDistanceNm(p) >= 5)
                .DefaultIfEmpty(ours.Position).First();
            ours.Route.Clear();
            contact = new Engagement { Id = 999, Point = ours.Position, PlayerSideId = ours.SideId, EnemySideId = allied.SideId };
            Console.WriteLine($"\nSample battle: {ours.Name} forced 30 nm off {sim.State.Base(allied.BaseId).name} ({allied.Name}, {allied.Nation}).");
        }
        else
        {
            // (0.25: a surface patrol first, a submarine one being found by few.)
            TaskForce enemy = sim.State.TaskForces.Where(t => Patrolling(sim, t)).OrderBy(t => t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)) ? 1 : 0).First();
            ours = sim.State.TaskForces.First(t => sim.State.IsPlayerSide(t.SideId));
            sim.Orders.Sortie(ours);
            ours.Position = Enumerable.Range(0, 24).Select(k => GeoPoint.Offset(enemy.Position, 90 + 15 * k, 30))
                .Where(p => sim.Nav.IsNavigable(p) && sim.Nav.CoastDistanceNm(p) >= 10)
                .DefaultIfEmpty(GeoPoint.Offset(enemy.Position, 90, 30)).First();
            // (Long enough for a sensor sweep under the fog of war.)
            sim.Advance(sim.State.Now.AddMinutes(6));
            contact = sim.State.PendingEngagement;
            if (contact == null)
            {
                Console.WriteLine("\nSample battle: no contact formed (none written).");
                return "(none)";
            }
        }
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        deployment.Placements[ours.Id] = new Placement { Position = ours.Position, Waypoint = GeoPoint.Offset(ours.Position, 270, 20) };
        var field = sim.Battles.AirfieldsInReach(contact, contact.PlayerSideId).FirstOrDefault();
        if (field.Squadron != null)
            deployment.Sorties.Add(new AirfieldSortie { Squadron = field.Squadron, UnitIni = field.UnitIni, LoadoutName = "Default", Count = Math.Min(4, field.Ready) });
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        // (0.25) Its fields, as a played battle places them (the UI's PlayBattle): their parked aircraft, an ally's in its squadron.
        sim.Battles.PlaceFields(plan);
        // (0.22) Its ships' starts in open water (Battles.Afloat).
        int ships = plan.Units.Count(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine);
        Console.WriteLine($"\nSample battle: {ships} ships, {plan.ShipsMovedAfloat.Count} moved into open water, {plan.ShipsNotAfloat.Count} not afloat"
                          + string.Concat(plan.ShipsMovedAfloat.Concat(plan.ShipsNotAfloat).Select(s => $"\n  {s}")));
        string written = DynamicCampaignMod.Game.Battle.MissionWriter.Write(plan, $"Sample: contact {sim.Battles.Where(contact.Point)}", folder);
        // (0.25) The squadrons other than the Default it writes: an allied flight's SquadronReference, a field's parked aircraft by squadron.
        if (File.Exists(written))
            foreach (string line in File.ReadLines(written).Where(l => l.StartsWith("SquadronReference=Squadron") || l.Contains("|Squadron") || l.Contains("=Squadron") && l.EndsWith(",Trained")))
                Console.WriteLine($"  allied squadron: {line}");
        return written;
    }

    private static bool Patrolling(CampaignSim sim, TaskForce taskForce) =>
        sim.AI.Memory(taskForce.SideId).TaskOf(taskForce.Id) is DynamicCampaignMod.Core.AI.PatrolTask;

    private sealed class SampleCatalog : IUnitCatalog
    {
        // (0.25) The game's unit files (StreamingAssets/original), for the aircraft's squadrons: their nations (AircraftSpec.Squadrons), as
        // the game's catalogue reads them, so that the sample battle writes an allied squadron as the game would.
        public static string Units;

        public AircraftSpec Aircraft(string unitIni)
        {
            var spec = new AircraftSpec { IniName = unitIni, DisplayName = unitIni, Loadouts = { new LoadoutSpec { Name = "Default" } } };
            string path = Units == null ? null : Path.Combine(Units, "aircraft", unitIni + "_squadrons.ini");
            if (path == null || !File.Exists(path))
                return spec;
            string section = null;
            var nations = new Dictionary<string, string>();
            int count = 0;
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Split(new[] { "//", "#" }, StringSplitOptions.None)[0].Trim();
                if (line.StartsWith("[") && line.Contains("]"))
                    nations.TryAdd(section = line.Substring(1, line.IndexOf(']') - 1), "");
                else if (section == "General" && line.StartsWith("NumberOfSquadrons="))
                    int.TryParse(line.Substring(18), out count);
                else if (section != null && line.StartsWith("Nation=") && nations[section] == "")
                    nations[section] = line.Substring(7).Trim();
            }
            // (By index, as the game's catalogue and flight deck read them, [Default] then Squadron1 to NumberOfSquadrons;
            // a file's sections can outnumber it, usn_fa-18a's 20 for 9.)
            if (nations.TryGetValue("Default", out string main))
                spec.Squadrons.Add(("Default", main));
            for (int i = 1; i <= count; i++)
                spec.Squadrons.Add(($"Squadron{i}", nations.TryGetValue($"Squadron{i}", out string nation) ? nation : ""));
            return spec;
        }
        public string DisplayName(string unitIni) => unitIni;
        public double ShipSpeedKnots(string unitIni) => 16;
        public bool IsSubmarine(string unitIni) => unitIni.Contains("_ss");
        // ((0.25) The game's airbases take 48 aircraft, as the tests' catalogue has them: a field's parked aircraft in the sample battle.)
        // ((0.25.0's follow-ups) Its roles from the vessel's ini, the first Role= line, as the game's catalogue and the tests' GameHulls read
        // them: since carrier air item 3, StateFactory refuses a "startingWingStrength" on a ship that is neither Carrier nor CVS.)
        public ShipSpec Ship(string unitIni)
        {
            var spec = new ShipSpec { IniName = unitIni, FuelT = 1000, EnduranceNm = 5000, AircraftCapacity = FieldDefinition.Airbases.ContainsKey(unitIni) ? 48 : 0 };
            spec.Roles.AddRange(RolesOf(unitIni));
            return spec;
        }

        private readonly Dictionary<string, List<string>> _roles = new Dictionary<string, List<string>>();

        private List<string> RolesOf(string unitIni)
        {
            if (_roles.TryGetValue(unitIni, out List<string> known))
                return known;
            var roles = new List<string>();
            string path = Units == null ? null : Path.Combine(Units, "vessels", unitIni + ".ini");
            if (path != null && File.Exists(path))
                foreach (string raw in File.ReadLines(path))
                {
                    string line = raw.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
                    if (!line.StartsWith("Role="))
                        continue;
                    roles.AddRange(line.Substring(5).Split(',').Select(r => r.Trim()).Where(r => r.Length > 0));
                    break;
                }
            return _roles[unitIni] = roles;
        }
        public string AmmoName(string ammo) => ammo;
        public AmmoCategory AmmoCategory(string ammo) => DynamicCampaignMod.Core.Data.AmmoCategory.Other;
        // (The tool hadn't followed IUnitCatalog since 0.17's weapon exchange.)
        public WeaponSpec Weapon(string ammo) => new WeaponSpec { Key = ammo };
    }

    // 8 pixels per cell would be huge; 3 keeps the whole theatre readable.
    private const int Scale = 3;

    private static void Render(string path, CampaignDefinition campaign, NavGrid nav, List<List<GeoPoint>> routes)
    {
        int w = nav.Cols * Scale, h = nav.Rows * Scale;
        var px = new byte[w * h * 3];
        void Set(int x, int y, byte r, byte g, byte b)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            int i = (y * w + x) * 3;
            px[i] = r; px[i + 1] = g; px[i + 2] = b;
        }
        for (int row = 0; row < nav.Rows; row++)
            for (int col = 0; col < nav.Cols; col++)
            {
                bool sea = nav.IsSea(col, row);
                // Land tinted by whose home country it is (campaign.json territories): the first side blue, the second red.
                double lat = campaign.bounds.latMin + (row + 0.5) * NavGrid.CellDeg, lon = campaign.bounds.lonMin + (col + 0.5) * NavGrid.CellDeg;
                bool home0 = !sea && campaign.IsHomeOf(campaign.sides[0].id, lat, lon), home1 = !sea && campaign.IsHomeOf(campaign.sides[1].id, lat, lon);
                var (r, g, b) = sea ? (30, 60, 100) : home0 && home1 ? (255, 0, 255) : home0 ? (70, 120, 170) : home1 ? (170, 80, 70) : (90, 110, 70);
                for (int dy = 0; dy < Scale; dy++)
                    for (int dx = 0; dx < Scale; dx++)
                        Set(col * Scale + dx, (nav.Rows - 1 - row) * Scale + dy, (byte)r, (byte)g, (byte)b);
            }
        (int X, int Y) ToPx(GeoPoint p) => (
            (int)((p.Lon - campaign.bounds.lonMin) / NavGrid.CellDeg * Scale),
            (int)((campaign.bounds.latMax - p.Lat) / NavGrid.CellDeg * Scale));
        foreach (List<GeoPoint> route in routes)
            for (int i = 1; i < route.Count; i++)
            {
                var (x0, y0) = ToPx(route[i - 1]);
                var (x1, y1) = ToPx(route[i]);
                int steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
                for (int s = 0; s <= steps; s++)
                {
                    double t = steps == 0 ? 0 : (double)s / steps;
                    Set((int)(x0 + (x1 - x0) * t), (int)(y0 + (y1 - y0) * t), 255, 220, 60);
                }
            }
        foreach (BaseDefinition b in campaign.bases)
        {
            var (x, y) = ToPx(new GeoPoint(b.lat, b.lon));
            bool blue = b.side == campaign.sides[0].id;
            for (int dy = -3; dy <= 3; dy++)
                for (int dx = -3; dx <= 3; dx++)
                    if (dx * dx + dy * dy <= 9)
                        Set(x + dx, y + dy, (byte)(blue ? 70 : 230), (byte)(blue ? 140 : 60), (byte)(blue ? 240 : 60));
        }
        WritePng(path, w, h, px);
    }

    private static void WritePng(string path, int w, int h, byte[] rgb)
    {
        using var raw = new MemoryStream();
        for (int y = 0; y < h; y++)
        {
            raw.WriteByte(0);
            raw.Write(rgb, y * w * 3, w * 3);
        }
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            raw.WriteTo(z);

        using var file = File.Create(path);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBE(header, 0, w);
        WriteBE(header, 4, h);
        header[8] = 8; header[9] = 2; // 8-bit RGB
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", compressed.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBE(len, 0, data.Length);
        s.Write(len);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = new byte[4];
        WriteBE(crc, 0, (int)Crc(typeBytes.Concat(data).ToArray()));
        s.Write(crc);
    }

    private static void WriteBE(byte[] b, int offset, int v)
    {
        b[offset] = (byte)(v >> 24); b[offset + 1] = (byte)(v >> 16); b[offset + 2] = (byte)(v >> 8); b[offset + 3] = (byte)v;
    }

    private static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFF;
    }
}
