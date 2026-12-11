using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, audit F11, F12, F38) A panel's list of rows brought up to date in place: the row of each item is kept while its key
    // is still listed (its figures read again: `fill`), a row made only for a new key (`make`), the rows of keys gone removed,
    // and a kept row moved to its new place. So a panel refreshed while the clock runs no longer replaces its rows, and the
    // buttons in them, under the mouse (a click whose press and release fall either side of a rebuild was lost, a tooltip
    // closed mid-read): 0.22 did it for the Fleet and Logistics panels with a signature; the Intelligence and Admiralty panels,
    // the Shipyard's orders, the messages and the bottom bar's fields and buttons still made every row anew at each change.
    // Pure (any IList: the UI's ObservableCollection raises one change per insert, remove or move; Noesis makes the
    // containers of those rows only). Keys may repeat (the bottom bar's unlabelled fields): each is matched in order. Keys are
    // never null.
    internal static class RowSync
    {
        // Brings `rows` to `items`, in their order. `fill` (may be null) runs on each kept row, not on one just made. True when a
        // row was added, removed or moved (the list's shape changed: a "none" line or a count bound to it may need telling).
        public static bool Sync<TRow, TItem, TKey>(IList<TRow> rows, IReadOnlyList<TItem> items, Func<TRow, TKey> keyOfRow, Func<TItem, TKey> keyOfItem,
                                                   Func<TItem, TRow> make, Action<TRow, TItem> fill)
        {
            EqualityComparer<TKey> same = EqualityComparer<TKey>.Default;
            bool changed = false;
            // First the rows of keys no longer listed (or listed fewer times) go, so that one gone from the top doesn't move every
            // row after it.
            var wanted = new Dictionary<TKey, int>(same);
            foreach (TItem item in items)
            {
                TKey key = keyOfItem(item);
                // ((Rework Q1.1) Said plainly: a null key (a nullable "All") threw the dictionary's bare ArgumentNullException.)
                if (key == null)
                    throw new ArgumentException($"RowSync: an item of {typeof(TItem).Name} has a null key; give every row a non-null key (e.g. -1 for \"All\").", nameof(keyOfItem));
                wanted[key] = wanted.TryGetValue(key, out int n) ? n + 1 : 1;
            }
            for (int j = 0; j < rows.Count;)
            {
                TKey key = keyOfRow(rows[j]);
                if (wanted.TryGetValue(key, out int n) && n > 0)
                {
                    wanted[key] = n - 1;
                    j++;
                    continue;
                }
                rows.RemoveAt(j);
                changed = true;
            }
            for (int i = 0; i < items.Count; i++)
            {
                TKey key = keyOfItem(items[i]);
                // Its row, if any, at its place or after it (those before are already taken by earlier items).
                int found = -1;
                for (int j = i; j < rows.Count; j++)
                    if (same.Equals(keyOfRow(rows[j]), key))
                    {
                        found = j;
                        break;
                    }
                if (found < 0)
                {
                    rows.Insert(i, make(items[i]));
                    changed = true;
                    continue;
                }
                TRow row = rows[found];
                if (found != i)
                {
                    // (Moved as a remove and an insert, which every items control takes: only this row's container is made again.)
                    rows.RemoveAt(found);
                    rows.Insert(i, row);
                    changed = true;
                }
                fill?.Invoke(row, items[i]);
            }
            while (rows.Count > items.Count)
            {
                rows.RemoveAt(rows.Count - 1);
                changed = true;
            }
            return changed;
        }
    }
}
