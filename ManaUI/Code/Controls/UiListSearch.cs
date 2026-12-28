namespace ManaUI
{
    /// <summary>A row a <see cref="UiListSearch"/> can light up, as the one Enter picks.</summary>
    internal interface IUiSearchRow
    {
        bool IsSearchPick { get; set; }
    }

    /// <summary>
    /// A search box over a list that is already built: typing hides the rows that do not match, the arrow keys move
    /// between those left, and Enter picks one. Used by long drop-downs and menus.
    /// </summary>
    internal sealed class UiListSearch
    {
        private readonly List<(Control Row, string Words)> _rows = new();
        private readonly Action<Control> _pick;
        private Control? _current;

        public UiListSearch(string placeholder, Action<Control> pick)
        {
            _pick = pick;
            Box = new TextBox { Placeholder = placeholder };
            Box.TextChanged += (_, text) => Apply(text);
            // Before the box sees them: its own Enter only commits text.
            Box.PreviewKeyDown += OnKey;
        }

        public TextBox Box { get; }

        public void Add(Control row, string words) => _rows.Add((row, words));

        /// <summary>Whether every word typed is somewhere in <paramref name="text"/>, whatever the case or order.</summary>
        public static bool Matches(string text, string query)
        {
            foreach (var word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!text.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private void Apply(string query)
        {
            foreach (var (row, words) in _rows)
            {
                if (Matches(words, query))
                {
                    row.Visibility = Visibility.Visible;
                }
                else
                {
                    row.Visibility = Visibility.Collapsed;
                }
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                Light(null);
            }
            else
            {
                Light(Shown().FirstOrDefault());
            }
        }

        private List<Control> Shown() =>
            _rows.Where(entry => entry.Row.Visibility == Visibility.Visible && entry.Row.IsEnabled).Select(entry => entry.Row).ToList();

        private void Light(Control? row)
        {
            if (_current is IUiSearchRow before)
            {
                before.IsSearchPick = false;
                _current.InvalidateVisual();
            }

            _current = row;
            if (row is IUiSearchRow now)
            {
                now.IsSearchPick = true;
                row.InvalidateVisual();
            }
        }

        private void OnKey(object? sender, UiKeyEventArgs e)
        {
            switch (e.Key)
            {
                case UiKey.Down:
                    Step(1);
                    break;
                case UiKey.Up:
                    Step(-1);
                    break;
                case UiKey.Enter:
                    if (_current != null)
                    {
                        _pick(_current);
                    }

                    break;
                default:
                    return;
            }

            e.Handled = true;
        }

        private void Step(int by)
        {
            var shown = Shown();
            if (shown.Count == 0)
            {
                return;
            }

            var at = -1;
            if (_current != null)
            {
                at = shown.IndexOf(_current);
            }

            if (at < 0 && by < 0)
            {
                at = 0;
            }

            var next = shown[(at + by + shown.Count) % shown.Count];
            Light(next);
            BringIntoView(next);
        }

        private static void BringIntoView(Control row)
        {
            for (var parent = row.Parent; parent != null; parent = parent.Parent)
            {
                if (parent is ScrollViewer viewer)
                {
                    viewer.ScrollIntoView(row);
                    return;
                }
            }
        }
    }
}
