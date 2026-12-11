using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25, the audit's batch 1: fog of war on the map) What the player's map, bottom bar and Intelligence panel show of the enemy
// (Core/Intel/ContactMarkers), the formation orders kept to the player's groups (F01), and the deployment screen's submarine hint
// (F58). The sensor sweeps are run directly, in the open Philippine Sea, far from every base's coastal radar.
internal static class MapFogTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(25, 135);

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint position)
    {
        TaskForce taskForce = sim.State.TaskForces.First(t => t.Name == name);
        sim.Orders.Sortie(taskForce);
        taskForce.Position = position;
        return taskForce;
    }

    private static Contact ContactOn(CampaignSim sim, Mover target) =>
        sim.State.IntelOf(sim.State.PlayerSideId).Contacts.TryGetValue(target.Id, out Contact c) ? c : null;

    // Fog on, the player's DESRON 15 and the enemy's Frunze Group alone at sea, `nm` apart (35 nm and less: identified).
    private static (CampaignSim Sim, TaskForce Desron, TaskForce Frunze) Met(double nm)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.IntelOf(sim.State.PlayerSideId).Contacts.Clear();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, nm));
        sim.Detection.Update();
        return (sim, desron, frunze);
    }

    // A sighting keeps what the group is: its side, name, flag, units, and whether it is a convoy (Contact.Remember).
    public static void ContactsRememberWhatTheySaw()
    {
        var (sim, _, frunze) = Met(30);
        Contact contact = ContactOn(sim, frunze);
        Assert.True(contact != null && contact.Identified, "(identified at 30 nm)");
        Assert.True(contact.SideId == "red" && contact.Name == "Frunze Group" && contact.Nation == frunze.Nation && !contact.Convoy, $"what it is ({contact.Name}, {contact.SideId})");
        Assert.True(contact.Units.SequenceEqual(frunze.Ships.Select(s => s.UnitIni)), "its units, for its symbol");
    }

    // (F59) A group sunk, in port or merged unbeknown to the player stays on his map and in his Intelligence panel as last seen
    // (its name kept once identified), until the contact is forgotten: the group the map drew for it, else one made up from
    // its contact (after a load).
    public static void GroupsGoneFromTheSeaStayAsLastSeenUntilForgotten()
    {
        var (sim, desron, frunze) = Met(30);
        CampaignState state = sim.State;
        GeoPoint seenAt = frunze.Position;
        List<string> units = frunze.Ships.Select(s => s.UnitIni).ToList();
        frunze.Position = GeoPoint.Offset(seenAt, 0, 40);
        Assert.True(GeoPoint.DistanceNm(ContactMarkers.ShownAt(state, frunze), seenAt) < 0.01, "shown where last seen, not where it is");

        // Its symbol as last seen: a ship lost out of sight isn't told by it.
        frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        Assert.True(ContactMarkers.UnitsOf(state, frunze).SequenceEqual(units), "the symbol's units as last seen");

        // Sunk (gone from the campaign) out of our sensors' sight: a stand-in from what the contact saw, through the sweeps.
        state.TaskForces.Remove(frunze);
        desron.Position = GeoPoint.Offset(seenAt, 270, 300);
        sim.Detection.Update();
        var shown = ContactMarkers.Enemies(state).Single(e => e.Contact.MoverId == frunze.Id);
        Mover ghost = shown.Group;
        Assert.True(ghost != frunze && ghost is TaskForce stand && stand.Ships.Select(s => s.UnitIni).SequenceEqual(units), "a stand-in with its units");
        Assert.True(ContactMarkers.Enemies(state).Single(e => e.Contact.MoverId == frunze.Id).Group == ghost, "the same stand-in at the next refresh");
        Assert.True(ContactMarkers.NameOf(state, ghost) == "Frunze Group" && ContactMarkers.OnMap(state, ghost) && !state.Movers.Contains(ghost),
            "still on the map by its name (it turned 'Unknown surface contact')");
        Assert.True(GeoPoint.DistanceNm(ContactMarkers.ShownAt(state, ghost), seenAt) < 0.01, "where last seen");
        Assert.True(ContactMarkers.Enemies(state, id => id == frunze.Id ? frunze : null).Single(e => e.Contact.MoverId == frunze.Id).Group == frunze,
            "the group the map drew is kept (its symbol stays)");

        // After a load: the contact's picture is saved with it.
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id, PlayerSideId = state.PlayerSideId }),
            state.Definition, out _, out string refused);
        Mover reloaded = loaded == null ? null : ContactMarkers.Enemies(loaded).FirstOrDefault(e => e.Contact.MoverId == frunze.Id).Group;
        Assert.True(reloaded is TaskForce again && ContactMarkers.NameOf(loaded, again) == "Frunze Group" && again.Ships.Select(s => s.UnitIni).SequenceEqual(units),
            $"after a load too, its units with it ({refused})");

        // Forgotten: gone.
        state.Now = state.Now.AddHours(Detection.ForgetAfterHours + 1);
        sim.Detection.Update();
        Assert.True(ContactMarkers.Enemies(state).All(e => e.Contact.MoverId != frunze.Id) && !ContactMarkers.OnMap(state, ghost), "gone once forgotten");
    }

    // (F59) A group gone into port is shown as last seen at sea, by what the contact saw (not the group in port as it is now).
    public static void AGroupInPortStaysWhereLastSeen()
    {
        var (sim, _, frunze) = Met(60);
        CampaignState state = sim.State;
        Contact contact = ContactOn(sim, frunze);
        Assert.True(contact != null && !contact.Identified, "(seen, not identified, at 60 nm)");
        frunze.PortId = "vladivostok";
        Mover shown = ContactMarkers.Enemies(state).Single(e => e.Contact == contact).Group;
        Assert.True(shown != frunze && shown.Id == frunze.Id && ContactMarkers.NameOf(state, shown) == "Unknown surface contact", "a surface contact still, at sea");
        Assert.True(GeoPoint.DistanceNm(ContactMarkers.ShownAt(state, shown), contact.Position) < 0.01, "where last seen");
    }

    // (F26) An enemy convoy is a convoy's dot only once identified: before, a plain surface contact among the groups. Ours, and all
    // with the fog off, are convoys as they are.
    public static void UnidentifiedConvoysArePlainContacts()
    {
        var (sim, desron, frunze) = Met(60);
        CampaignState state = sim.State;
        frunze.Convoy = new Convoy { FromBaseId = "vladivostok", ToBaseId = "vladivostok", Ships = frunze.Ships.Count };
        sim.Detection.Update();
        Assert.True(!ContactMarkers.IsConvoy(state, frunze) && ContactMarkers.NameOf(state, frunze) == "Unknown surface contact", "unidentified: a surface contact");
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 30);
        sim.Detection.Update();
        Assert.True(ContactMarkers.IsConvoy(state, frunze) && ContactOn(sim, frunze).Convoy, "identified: a convoy");
        state.TaskForces.Remove(frunze);
        Mover gone = ContactMarkers.Enemies(state).Single(e => e.Contact.MoverId == frunze.Id).Group;
        Assert.True(ContactMarkers.IsConvoy(state, gone), "sunk unbeknown to us: still a convoy's dot");

        desron.Convoy = new Convoy { FromBaseId = "yokosuka", ToBaseId = "yokosuka", Ships = desron.Ships.Count };
        Assert.True(ContactMarkers.IsConvoy(state, desron), "ours: a convoy");
        state.Definition.fogOfWar = false;
        try
        {
            state.TaskForces.Add(frunze);
            frunze.Convoy = new Convoy { FromBaseId = "vladivostok", ToBaseId = "vladivostok", Ships = frunze.Ships.Count };
            Assert.True(ContactMarkers.IsConvoy(state, frunze) && ContactMarkers.Enemies(state).Any(e => e.Group == frunze && e.Contact == null), "fog off: as it is");
        }
        finally
        {
            state.Definition.fogOfWar = true;
        }
    }

    // (F01) Escort stations and leaders are the player's groups' to set: an enemy convoy's could be changed from its panel.
    public static void OnlyThePlayersFormationsCanBeChanged()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Assert.True(frunze.Ships.Count >= 2 && !sim.State.IsPlayerSide(frunze.SideId), "(an enemy group of two ships or more)");
        Hull leader = frunze.Ships[0], second = frunze.Ships[1];
        sim.Orders.SetStation(frunze, second, new Station { Ahead = 6 });
        sim.Orders.SetLeader(frunze, second);
        Assert.True(frunze.Ships[0] == leader && !frunze.Stations.ContainsKey(second.Id), "the enemy's formation untouched");
        frunze.Stations[second.Id] = new Station { Ahead = 4 };
        sim.Orders.ResetFormation(frunze);
        Assert.True(frunze.Stations.ContainsKey(second.Id), "nor reset");

        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.SetStation(desron, desron.Ships[1], new Station { Ahead = 6 });
        Assert.True(desron.Stations.ContainsKey(desron.Ships[1].Id), "ours as before");
        sim.Orders.ResetFormation(desron);
        Assert.True(desron.Stations.Count == 0, "ours reset");
    }

    // (F01) What the bottom bar shows a picked group by (its condition is ContactMarkers.OnMap): an enemy group under the fog while
    // we hold a contact on it, whatever became of it; ours while at sea or in the air; the enemy's with the fog off likewise.
    public static void OnMapHoldsWhileAContactIsHeld()
    {
        var (sim, desron, frunze) = Met(60);
        CampaignState state = sim.State;
        Assert.True(ContactMarkers.OnMap(state, desron) && ContactMarkers.OnMap(state, frunze), "ours, and the contact");
        state.IntelOf(state.PlayerSideId).Contacts.Remove(frunze.Id);
        Assert.True(!ContactMarkers.OnMap(state, frunze), "no contact: nothing, at sea as it is");
        desron.PortId = "yokosuka";
        Assert.True(!ContactMarkers.OnMap(state, desron), "ours in port: off the map");
        state.Definition.fogOfWar = false;
        Assert.True(ContactMarkers.OnMap(state, frunze), "fog off: the enemy at sea");
        state.TaskForces.Remove(frunze);
        Assert.True(!ContactMarkers.OnMap(state, frunze), "fog off: sunk, gone");
    }

    // A contact not seen at a sweep is cleared only when our sensors look at its last position closely
    // (within Detection.ClearShare of a sensor's reach) and find it empty, the same whether its group sailed off or is gone: a marker
    // vanishing tells nothing of which. A group last seen near the edge of our reach, sailing on or gone into port, keeps its fading
    // marker alike. The AI's contacts are left as they were.
    public static void EmptySpotsLookedAtCloselyAreCleared()
    {
        // Last seen 60 nm off (near the 70 nm edge): sailing out of reach, or into port, the marker stays either way.
        var (sim, desron, frunze) = Met(60);
        GeoPoint seenAt = frunze.Position;
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 200);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, frunze) != null && !sim.State.IntelOf("blue").Sees(frunze.Id, sim.State.Now.AddHours(1)), "sailed out of reach: kept, fading");
        var (other, _, inPort) = Met(60);
        inPort.PortId = "vladivostok";
        other.Detection.Update();
        Assert.True(ContactOn(other, inPort) != null, "gone into port at the same spot: kept alike");

        // Our group then closes the spot, 20 nm off (share under 0.5): empty, cleared, live or gone alike.
        desron.Position = GeoPoint.Offset(seenAt, 270, 20);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, frunze) == null && sim.State.TaskForces.Contains(frunze), "the live group's last spot looked at closely: cleared");
        TaskForce otherDesron = other.State.TaskForces.First(t => t.Name == "DESRON 15");
        otherDesron.Position = GeoPoint.Offset(seenAt, 270, 20);
        other.Detection.Update();
        Assert.True(ContactOn(other, inPort) == null, "the group in port's: cleared the same");

        // Sunk at that spot, our group 50 nm off it (share over 0.5): kept, as a live group's would be.
        (sim, desron, frunze) = Met(60);
        sim.State.TaskForces.Remove(frunze);
        desron.Position = GeoPoint.Offset(frunze.Position, 270, 50);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, frunze) != null, "sunk, looked at from 50 nm: kept");

        // (Red's contact on DESRON 15, gone into port with the Frunze Group 20 nm from where it was, is the AI's: kept.)
        (sim, desron, frunze) = Met(60);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 20);
        desron.PortId = "yokosuka";
        sim.Detection.Update();
        Assert.True(sim.State.IntelOf("red").Contacts.ContainsKey(desron.Id), "the AI's contact: as before");
    }

    // After a battle, played or auto-resolved, the player's contacts on enemy groups it showed gone: one with a
    // unit our side held a track on (played), or one wiped out that the report names (auto-resolved: held as a contact). A group
    // gone but not wiped out in an auto-resolve (nothing told of it) keeps its contact.
    public static void BattlesDropContactsOnGroupsSeenGone()
    {
        BattlePlan PlanOf(CampaignSim sim, params TaskForce[] groups)
        {
            var plan = new BattlePlan { Engagement = new Engagement { Id = 904, Point = OpenSea, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
            foreach (TaskForce t in groups)
                foreach (Hull hull in t.Ships)
                    plan.Units.Add(new BattleUnit
                    {
                        Tag = $"t{hull.Id}", SideId = t.SideId, UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = t, Hull = hull,
                        GroupName = t.Name, GroupId = t.Id, Position = t.Position,
                    });
            return plan;
        }

        // Played: a ship of it tracked, the group gone after.
        var (sim, desron, frunze) = Met(60);
        BattlePlan played = PlanOf(sim, desron, frunze);
        sim.State.TaskForces.Remove(frunze);
        sim.Detection.BattleSightings(played, new HashSet<string>(), new Dictionary<string, bool> { [$"t{frunze.Ships[0].Id}"] = false });
        Assert.True(ContactOn(sim, frunze) == null, "played: seen in it, gone after: dropped");

        // Auto-resolved: wiped out, held as a contact (the report names it).
        (sim, desron, frunze) = Met(60);
        BattlePlan resolved = PlanOf(sim, desron, frunze);
        sim.State.TaskForces.Remove(frunze);
        sim.Detection.BattleSightings(resolved, new HashSet<string>(frunze.Ships.Select(s => $"t{s.Id}")), null);
        Assert.True(ContactOn(sim, frunze) == null, "auto-resolved: wiped out: dropped");

        // Auto-resolved: one ship lost, the group gone (into port) for another reason: nothing told, kept.
        (sim, desron, frunze) = Met(60);
        resolved = PlanOf(sim, desron, frunze);
        frunze.PortId = "vladivostok";
        sim.Detection.BattleSightings(resolved, new HashSet<string> { $"t{frunze.Ships[0].Id}" }, null);
        Assert.True(ContactOn(sim, frunze) != null, "not wiped out: kept");
    }

    // An air contact out of sight is shown only Detection.GoneAirHours after it was last seen, fading over it, its
    // flight still up or landed alike (a ship's contact lasts until forgotten). Display only: the sweep keeps the contacts.
    public static void AirContactsLastAnHourOnTheMap()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        CampaignState state = sim.State;
        SideIntel intel = state.IntelOf(state.PlayerSideId);
        intel.Contacts.Clear();
        // Far from anything of ours: nothing covers either.
        var nowhere = new GeoPoint(-40, 170);
        Contact Ghost(int id, ContactKind kind, string unit)
        {
            var c = new Contact { MoverId = id, Kind = kind, Position = nowhere, LastSeen = state.Now.AddHours(-0.75), Count = 2, Identified = true, SideId = "red", Name = $"Ghost {id}" };
            c.Units.Add(unit);
            c.Units.Add(unit);
            intel.Contacts[id] = c;
            return c;
        }
        Contact bears = Ghost(990001, ContactKind.Air, "wp_tu-95rt"), ships = Ghost(990002, ContactKind.Surface, "plan_dd_luda1");
        // A flight still up, out of sight, seen as long ago.
        var up = new Flight { Id = state.NextId(), SideId = "red", Name = "Badger 1", UnitIni = "wp_tu-16k", Position = nowhere };
        up.Airframes.Add(new Airframe { UnitIni = up.UnitIni });
        up.Airframes.Add(new Airframe { UnitIni = up.UnitIni });
        state.Flights.Add(up);
        Contact badgers = Ghost(up.Id, ContactKind.Air, up.UnitIni);
        Mover flight = ContactMarkers.Enemies(state).Single(e => e.Contact == bears).Group;
        Assert.True(flight is Flight f && f.Airframes.Count == 2 && ContactMarkers.OnMap(state, flight), "a stand-in flight, shown");
        Assert.True(ContactMarkers.Enemies(state).Single(e => e.Contact == badgers).Group == up && ContactMarkers.OnMap(state, up), "the live one, shown");
        // ((Rework O3) By age step now: an air contact old from 20 min, 35 %.)
        Assert.InRange(ContactMarkers.Visibility(state, flight), 0.34, 0.36, "old at 45 min (stale 5, old 20, gone at 1 h): 35 %");
        Assert.InRange(ContactMarkers.Visibility(state, up), 0.34, 0.36, "the live one alike");

        state.Now = state.Now.AddHours(0.5);
        Assert.True(ContactMarkers.Enemies(state).All(e => e.Contact != bears && e.Contact != badgers) && !ContactMarkers.OnMap(state, flight) && !ContactMarkers.OnMap(state, up),
            "1 h 15 min: neither shown, landed or still up");
        Assert.True(ContactMarkers.Enemies(state).Any(e => e.Contact == ships), "a ship's contact still is");
        state.Flights.Remove(up);
        sim.Detection.Update();
        Assert.True(intel.Contacts.ContainsKey(bears.MoverId) && intel.Contacts.ContainsKey(badgers.MoverId) && intel.Contacts.ContainsKey(ships.MoverId),
            "the sweep keeps them all (display only)");
    }

    // An older save's contact, which saw nothing of its group (no name, no units): a group in port is shown by the group itself, a
    // sunk one not at all (nothing to show it by), as before 0.25.
    public static void OlderContactsFallBackToTheGroup()
    {
        var (sim, desron, frunze) = Met(60);
        CampaignState state = sim.State;
        desron.Position = GeoPoint.Offset(OpenSea, 270, 300);
        Contact contact = ContactOn(sim, frunze);
        contact.Name = contact.SideId = contact.Nation = null;
        contact.Units.Clear();
        contact.Convoy = false;
        frunze.PortId = "vladivostok";
        Assert.True(ContactMarkers.Enemies(state).Single(e => e.Contact == contact).Group == frunze, "in port: the group itself");
        Assert.True(ContactMarkers.UnitsOf(state, frunze).Count == frunze.Ships.Count, "its symbol from its ships");
        state.TaskForces.Remove(frunze);
        Assert.True(ContactMarkers.Enemies(state).All(e => e.Contact != contact), "sunk: nothing to show it by");
    }

    // (F58) A contact at a submarine's close range: the deployment screen names an enemy submarine only once we hold a contact on
    // it (one never detected, whose own sighting made the contact, was told outright); else ours that made it, else neutrally.
    public static void TheSubmarineHintTellsOnlyWhatWeKnow()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        CampaignState state = sim.State;
        state.IntelOf(state.PlayerSideId).Contacts.Clear();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        TaskForce kilos = AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(OpenSea, 90, 20));
        Assert.True(sim.Battles.IsSubmarineGroup(kilos) && !sim.Battles.IsSubmarineGroup(desron), "(the boats, the destroyers)");
        var contact = new Engagement { Id = 7, Point = OpenSea, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea.WithSubmarine() };
        contact.Contacts.Add(desron);
        contact.Contacts.Add(kilos);

        string unseen = ContactBriefing.SubmarineHint(sim, contact);
        Assert.True(!unseen.Contains("submarine") && unseen.Contains("very close"), $"never detected: neutral ({unseen})");
        state.IntelOf(state.PlayerSideId).Contacts[kilos.Id] = new Contact { MoverId = kilos.Id, Kind = ContactKind.Submarine, Position = kilos.Position, LastSeen = state.Now, Count = kilos.Ships.Count };
        Assert.True(ContactBriefing.SubmarineHint(sim, contact).Contains("An enemy submarine"), "heard: told");
        state.IntelOf(state.PlayerSideId).Contacts.Clear();
        state.Definition.fogOfWar = false;
        try
        {
            Assert.True(ContactBriefing.SubmarineHint(sim, contact).Contains("An enemy submarine"), "fog off: told");
        }
        finally
        {
            state.Definition.fogOfWar = true;
        }

        // Our boats against the destroyers' enemy: ours made it.
        TaskForce boats = AtSea(sim, "Submarine Flotilla 1", OpenSea);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 20));
        var ours = new Engagement { Id = 8, Point = OpenSea, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea.WithSubmarine() };
        ours.Contacts.Add(boats);
        ours.Contacts.Add(frunze);
        Assert.True(ContactBriefing.SubmarineHint(sim, ours).Contains("by our submarine"), "ours made it");
        Assert.True(ContactBriefing.SubmarineHint(sim, new Engagement { PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea }) == "", "not a submarine's ranges: nothing");
    }
}
