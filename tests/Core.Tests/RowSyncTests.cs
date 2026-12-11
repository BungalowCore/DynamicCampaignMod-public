using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using DynamicCampaignMod.Core.Sim;

// (0.25, audit F11, F12, F38) The panels' rows brought up to date in place (Core/Sim/RowSync): a row kept while its key is listed,
// its figures read again, so the buttons in it aren't made anew under the mouse; made only for a new key, gone with its key.
internal static class RowSyncTests
{
    private sealed class Row
    {
        public string Key;
        public int Value;
        public int Fills;
    }

    private static List<Row> Rows(params string[] keys) => keys.Select(k => new Row { Key = k }).ToList();

    private static bool Sync(IList<Row> rows, params (string Key, int Value)[] items) =>
        RowSync.Sync(rows, items, r => r.Key, i => i.Key, i => new Row { Key = i.Key, Value = i.Value }, (r, i) => { r.Value = i.Value; r.Fills++; });

    // The same keys in the same order: every row kept (the same objects), its figures filled in, nothing added or moved.
    public static void TheSameKeysKeepEveryRow()
    {
        List<Row> rows = Rows("a", "b", "c");
        List<Row> before = rows.ToList();
        bool changed = Sync(rows, ("a", 1), ("b", 2), ("c", 3));
        Assert.True(!changed && rows.SequenceEqual(before) && rows.Select(r => r.Value).SequenceEqual(new[] { 1, 2, 3 }) && rows.All(r => r.Fills == 1),
                    $"kept and filled: {string.Join(",", rows.Select(r => $"{r.Key}{r.Value}/{r.Fills}"))}");
    }

    // A new key gets a new row at its place (not filled: made with its figures); a key gone loses its row; the others stay the same
    // objects, none moved.
    public static void NewKeysAreMadeAndGoneOnesRemoved()
    {
        var rows = new ObservableCollection<Row>(Rows("a", "b", "c"));
        Row a = rows[0], c = rows[2];
        var changes = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => changes.Add(e.Action);
        bool changed = Sync(rows, ("a", 1), ("x", 9), ("c", 3));
        Assert.True(changed && rows.Select(r => r.Key).SequenceEqual(new[] { "a", "x", "c" }) && rows[0] == a && rows[2] == c && rows[1].Value == 9 && rows[1].Fills == 0,
                    string.Join(",", rows.Select(r => r.Key)));
        // (One remove, one insert: the rows kept weren't touched.)
        Assert.True(changes.SequenceEqual(new[] { NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Add }), string.Join(",", changes));
    }

    // One gone from the top doesn't move every row after it: one remove, the rest kept where they are.
    public static void OneGoneFromTheTopMovesNothing()
    {
        var rows = new ObservableCollection<Row>(Rows("a", "b", "c", "d"));
        var changes = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => changes.Add(e.Action);
        Assert.True(Sync(rows, ("b", 0), ("c", 0), ("d", 0)) && rows.Select(r => r.Key).SequenceEqual(new[] { "b", "c", "d" })
                    && changes.SequenceEqual(new[] { NotifyCollectionChangedAction.Remove }), string.Join(",", changes));
    }

    // A row moved (a lost contact seen again goes to the top): the same object at its new place, the others untouched.
    public static void AMovedRowIsTheSameRow()
    {
        var rows = new ObservableCollection<Row>(Rows("a", "b", "c"));
        Row c = rows[2];
        var changes = new List<NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => changes.Add(e.Action);
        Assert.True(Sync(rows, ("c", 3), ("a", 1), ("b", 2)) && rows.Select(r => r.Key).SequenceEqual(new[] { "c", "a", "b" }) && rows[0] == c && c.Fills == 1,
                    string.Join(",", rows.Select(r => r.Key)));
        Assert.True(changes.Count == 2, $"one move (a remove and an insert): {string.Join(",", changes)}");
    }

    // Repeated keys (the bottom bar's unlabelled fields) are matched in order; more or fewer of them made or removed at the end.
    public static void RepeatedKeysMatchInOrder()
    {
        List<Row> rows = Rows("", "Fuel", "");
        Row first = rows[0], last = rows[2];
        Assert.True(!Sync(rows, ("", 1), ("Fuel", 2), ("", 3)) && rows[0] == first && rows[2] == last && first.Value == 1 && last.Value == 3, "the same two");
        Assert.True(Sync(rows, ("", 1), ("Fuel", 2)) && rows.Count == 2 && rows[0] == first, "one fewer: the last one goes");
        Assert.True(Sync(rows, ("", 1), ("Fuel", 2), ("", 4), ("", 5)) && rows.Count == 4 && rows[0] == first && rows[2].Value == 4 && rows[3].Value == 5, "two more");
        Assert.True(Sync(rows) && rows.Count == 0, "none");
    }
}

// (0.25, audit F42) The Fleet panel's Aircraft summary (Core/Sim/FleetSummary): the airborne counted from our flights, all of them.
internal static class FleetSummaryTests
{
    public static void TheAirborneAreTheFlights()
    {
        Assert.True(FleetSummary.Air(34, 6, 4, "20 ready, 2 armed", 6, 3) == "34 aircraft in 6 squadrons at 4 airfields: 20 ready, 2 armed; 6 airborne in 3 flights",
                    FleetSummary.Air(34, 6, 4, "20 ready, 2 armed", 6, 3));
        Assert.True(FleetSummary.Air(1, 1, 1, "", 1, 1) == "1 aircraft in 1 squadron at 1 airfield; 1 airborne in 1 flight", FleetSummary.Air(1, 1, 1, "", 1, 1));
        // (A carrier's CAP alone up, no field aircraft: not "No aircraft." over the flight's row.)
        Assert.True(FleetSummary.Air(0, 0, 0, "", 2, 1) == "No aircraft at the airfields; 2 airborne in 1 flight" && FleetSummary.Air(0, 0, 0, "", 0, 0) == "No aircraft.",
                    "none at the fields");
        Assert.True(FleetSummary.Air(12, 2, 1, "12 ready", 0, 0) == "12 aircraft in 2 squadrons at 1 airfield: 12 ready", "none up");
    }
}
