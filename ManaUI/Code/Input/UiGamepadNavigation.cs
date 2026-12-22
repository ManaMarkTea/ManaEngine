namespace ManaUI;

/// <summary>Rows follow the menu layout. Only the frontmost visible panel receives gamepad input.</summary>
public sealed class UiGamepadNavigation
{
    private sealed record Panel(UiElement Owner, Action Back, Control[][] Rows,
        Func<Control>? Initial, Action<Control>? Preview)
    {
        public Control? Remembered { get; set; }
    }

    private readonly List<Panel> _panels = [];
    private Panel? _active;
    public Control? Current { get; private set; }
    public Action<TextBox>? Edit { get; set; }

    /// <summary>Discover controls once after building a menu. Controls in a horizontal
    /// StackPanel share a row. Other controls get a row each, in visual tree order.</summary>
    public void Add(UiElement owner, Action back)
    {
        var rows = new List<Control[]>();
        Visit(owner, null);
        Add(owner, back, rows.ToArray());

        void Visit(UiElement element, List<Control>? row)
        {
            if (element is Control { Focusable: true, TabIndex: >= 0 } control)
            {
                if (row != null)
                {
                    row.Add(control);
                }
                else
                {
                    rows.Add([control]);
                }
                return;
            }
            if (row == null && element is StackPanel { Orientation: Orientation.Horizontal })
            {
                var group = new List<Control>();
                foreach (var child in element.VisualChildren)
                {
                    Visit(child, group);
                }
                if (group.Count != 0)
                {
                    rows.Add(group.ToArray());
                }
                return;
            }
            foreach (var child in element.VisualChildren)
            {
                Visit(child, row);
            }
        }
    }

    /// <summary>Register panels in paint order. The last visible panel owns input. Each row
    /// lists its controls from left to right. Initial can resolve a current selection on entry
    /// and preview runs after moving focus, before confirmation.</summary>
    public void Add(UiElement owner, Action back, Control[][] rows,
        Func<Control>? initial = null, Action<Control>? preview = null)
    {
        _panels.Add(new Panel(owner, back, rows, initial, preview));
    }

    private static bool CanSelect(Control control) => control.Focusable && Available(control);

    private static bool Available(UiElement element)
    {
        if (!element.IsEffectivelyEnabled || element.Root == null)
        {
            return false;
        }
        for (var node = element; node != null; node = node.Parent)
        {
            if (node.Visibility != Visibility.Visible)
            {
                return false;
            }
        }
        return true;
    }

    public void Release()
    {
        if (Current is { IsFocused: true } current)
        {
            current.Root?.FocusManager.Focus(null);
        }
        Current = null;
        _active = null;
    }

    public void MoveTo(Control item)
    {
        if (_active != null && _active.Rows.Any(row => Array.IndexOf(row, item) >= 0) && CanSelect(item) && item.Focus())
        {
            Current = item;
        }
    }

    /// <summary>Call every frame, including None, to track visibility and disabled controls.
    /// Returns true when a menu consumed the press. Release when switching to another input device.</summary>
    public bool Handle(UiNavigationKey key)
    {
        var panel = _panels.FindLast(p => Available(p.Owner));
        if (panel == null)
        {
            Release();
            return false;
        }
        if (_active != panel || Current == null || !Current.IsFocused || !CanSelect(Current))
        {
            if (_active != null && _active != panel && Available(_active.Owner))
            {
                _active.Remembered = Current;
            }
            _active = panel;
            var first = panel.Remembered ?? panel.Initial?.Invoke();
            panel.Remembered = null;
            if (first == null || !CanSelect(first) || !panel.Rows.Any(row => Array.IndexOf(row, first) >= 0))
            {
                first = panel.Rows.SelectMany(row => row).FirstOrDefault(CanSelect);
            }
            Current = first;
            first?.Focus();
        }
        if (key == UiNavigationKey.Back)
        {
            Release();
            panel.Back();
            return true;
        }
        if (key == UiNavigationKey.None)
        {
            return false;
        }
        if (Current == null)
        {
            // An empty modal still owns input while its contents are loading.
            return true;
        }
        if (key == UiNavigationKey.Accept)
        {
            if (Current is TextBox field && Edit != null)
            {
                Edit(field);
            }
            else if (Current.Root is { } root && Current.IsFocused)
            {
                root.Input.InjectKeyDown(UiKey.Enter);
                root.Input.InjectKeyUp(UiKey.Enter);
            }
            return true;
        }
        var rows = panel.Rows;
        var y = Array.FindIndex(rows, row => Array.IndexOf(row, Current) >= 0);
        var x = Array.IndexOf(rows[y], Current);
        var vertical = key is UiNavigationKey.Up or UiNavigationKey.Down;
        var step = 1;
        if (key is UiNavigationKey.Up or UiNavigationKey.Left)
        {
            step = -1;
        }
        for (var i = 1; i <= rows.Length; i++)
        {
            if (vertical)
            {
                y = (y + step + rows.Length) % rows.Length;
            }
            var row = rows[y];
            var start = Math.Min(x, row.Length - 1);
            if (vertical && panel.Initial?.Invoke() is { } selected)
            {
                // Return from the action row to the selected item.
                start = Math.Max(0, Array.IndexOf(row, selected));
            }
            if (!vertical)
            {
                start += step;
            }
            for (var j = 0; j < row.Length; j++)
            {
                var item = row[(start + j * step + row.Length) % row.Length];
                if (CanSelect(item) && item.Focus())
                {
                    Current = item;
                    panel.Preview?.Invoke(item);
                    return true;
                }
            }
            if (!vertical)
            {
                break;
            }
        }
        return true;
    }

    /// <summary>Place last in a Grid over the registered panels.</summary>
    public UiElement FocusRing(Vector4 color)
    {
        var ring = new Border { BorderColor = color, BorderThickness = 3, IsHitTestVisible = false }.Left().Top();
        ring.BindPolled(el => el.Visibility, () => Current is { IsFocused: true } ? Visibility.Visible : Visibility.Collapsed);
        ring.BindPolled(el => el.Width, () => (Current?.Bounds.Width ?? 0) + 8);
        ring.BindPolled(el => el.Height, () => (Current?.Bounds.Height ?? 0) + 8);
        ring.BindPolled(el => el.Margin, () =>
        {
            if (Current is not { } item || ring.Parent is not { } parent)
            {
                return Thickness.Zero;
            }
            return new Thickness(item.Bounds.X - parent.Bounds.X - 4, item.Bounds.Y - parent.Bounds.Y - 4, 0, 0);
        });
        return ring;
    }
}
