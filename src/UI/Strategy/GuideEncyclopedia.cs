using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A button that goes somewhere: a See also, a key beside a step (Live false: drawn, not pressed).
    public sealed class GuideLink
    {
        public string Text { get; internal set; }
        public System.Windows.Input.ICommand Command { get; internal set; }
        public bool Live { get; internal set; } = true;
    }

    // An entry of the Encyclopedia: its title, its subject, its lines (GuideBlock) and the entries to read next.
    public sealed class GuideEntry
    {
        public string Title { get; internal set; }
        public string Subject { get; internal set; }
        public List<GuideBlock> Blocks { get; internal set; } = new List<GuideBlock>();
        public List<GuideLink> SeeAlso { get; internal set; } = new List<GuideLink>();
        public Visibility SeeAlsoVisibility => SeeAlso.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        internal string[] SeeAlsoTitles = new string[0];
        internal string Words;

        // Everything a search looks through, in lower case: made once.
        internal string Searched => Words ??= (Title + " " + Subject + " " + string.Join(" ", Blocks.SelectMany(BlockWords))).ToLowerInvariant();

        private static IEnumerable<string> BlockWords(GuideBlock block) =>
            new[] { block.Label, block.Text }.Concat(block.Cells).Concat(block.Chips.Select(c => c.Text)).Where(s => !string.IsNullOrEmpty(s));
    }

    // A row of the entries' column.
    public sealed class GuideEntryRow : Observable
    {
        private bool _chosen;
        public string Title => Entry.Title;
        public string Subject => Entry.Subject;
        public System.Windows.Input.ICommand Command { get; internal set; }
        public Visibility BarVisibility => _chosen ? Visibility.Visible : Visibility.Hidden;
        internal GuideEntry Entry;

        internal void Choose(bool chosen)
        {
            if (_chosen == chosen)
                return;
            _chosen = chosen;
            OnChanged(nameof(BarVisibility));
        }
    }

    // A subject's switch over the entries; "All" is the first.
    public sealed class GuideSubject : Observable
    {
        private bool _on;
        public string Name { get; internal set; }
        public System.Windows.Input.ICommand Command { get; internal set; }
        public bool On
        {
            get => _on;
            internal set => Set(ref _on, value);
        }
    }

    // (The new Guide: the in-depth part is the searchable encyclopedia) Every rule and figure, by entry: search as you type through every
    // line of every entry (titles first), or browse by subject; See also and a topic card's link open an entry. Filled the first time it is shown.
    public sealed class GuideEncyclopedia : ViewModel
    {
        internal const string All = "All";
        private static readonly GuideEntry None = new GuideEntry { Title = "", Subject = "" };

        private readonly Func<List<GuideEntry>> _build;
        private readonly Action _changed;
        private List<GuideEntry> _entries;
        private string _find = "";
        private string _subject = All;
        private GuideEntry _entry = None;
        private List<GuideEntryRow> _rows = new List<GuideEntryRow>();

        // `build`: the entries, made once; `changed`: another entry is shown (the panel's scroll back to its top).
        internal GuideEncyclopedia(Func<List<GuideEntry>> build, Action changed)
        {
            _build = build;
            _changed = changed;
        }

        public override void Refresh() { }

        public List<GuideSubject> Subjects { get; private set; } = new List<GuideSubject>();
        public List<GuideEntryRow> Rows
        {
            get => _rows;
            private set
            {
                _rows = value;
                OnChanged(nameof(Rows));
                OnChanged(nameof(CountText));
                OnChanged(nameof(EmptyText));
                OnChanged(nameof(EmptyVisibility));
            }
        }

        public GuideEntry Entry
        {
            get => _entry;
            private set
            {
                if (_entry == value)
                    return;
                _entry = value;
                OnChanged(nameof(Entry));
                foreach (GuideEntryRow row in _rows)
                    row.Choose(row.Entry == value);
                _changed?.Invoke();
            }
        }

        public string CountText => _rows.Count == 1 ? "1 entry" : $"{_rows.Count} entries";
        public string EmptyText => $"Nothing found for \"{_find.Trim()}\".";
        public Visibility EmptyVisibility => _rows.Count == 0 && _entries != null ? Visibility.Visible : Visibility.Collapsed;

        public string Find
        {
            get => _find;
            set
            {
                if (Set(ref _find, value ?? ""))
                    Filter();
            }
        }

        internal List<GuideEntry> Entries => _entries;

        internal void Load()
        {
            if (_entries != null)
                return;
            _entries = _build();
            var byTitle = _entries.ToDictionary(e => e.Title, StringComparer.OrdinalIgnoreCase);
            foreach (GuideEntry entry in _entries)
                entry.SeeAlso = entry.SeeAlsoTitles.Where(byTitle.ContainsKey).Select(t => Link(byTitle[t].Title)).ToList();
            Subjects = new[] { All }.Concat(_entries.Select(e => e.Subject).Distinct())
                .Select(name => new GuideSubject { Name = name, On = name == All, Command = Command($"Guide subject {name}", () => ChooseSubject(name)) }).ToList();
            OnChanged(nameof(Subjects));
            Filter();
        }

        internal GuideLink Link(string title) => new GuideLink { Text = title + " ›", Command = Command($"Guide entry {title}", () => Open(title)) };

        // An entry opened by name: the search and the subject cleared so that it is listed. False when there is no such entry.
        internal bool Open(string title)
        {
            Load();
            GuideEntry entry = _entries.FirstOrDefault(e => string.Equals(e.Title, title, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return false;
            if (!_rows.Any(r => r.Entry == entry))
            {
                _subject = All;
                foreach (GuideSubject subject in Subjects)
                    subject.On = subject.Name == All;
                _find = "";
                OnChanged(nameof(Find));
                Filter();
            }
            Entry = entry;
            return true;
        }

        private void ChooseSubject(string name)
        {
            _subject = name;
            foreach (GuideSubject subject in Subjects)
                subject.On = subject.Name == name;
            Filter();
        }

        // What the search and the subject leave, the entries whose title holds a searched word first; the entry shown kept if it is still there,
        // else the first.
        private void Filter()
        {
            if (_entries == null)
                return;
            string[] words = _find.ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            IEnumerable<GuideEntry> found = _entries.Where(e => (_subject == All || e.Subject == _subject) && words.All(e.Searched.Contains));
            if (words.Length > 0)
                found = found.OrderByDescending(e => words.Count(e.Title.ToLowerInvariant().Contains));
            GuideEntry keep = _entry;
            Rows = found.Select(e => new GuideEntryRow { Entry = e, Command = Command($"Guide entry {e.Title}", () => Entry = e) }).ToList();
            GuideEntry next = _rows.Any(r => r.Entry == keep) ? keep : _rows.FirstOrDefault()?.Entry ?? None;
            foreach (GuideEntryRow row in _rows)
                row.Choose(row.Entry == next);
            Entry = next;
        }
    }
}
