namespace ManaUI;

/// <summary>Gamepad text entry for a TextBox. Host Content in a themed panel and call Attach
/// with that panel. Only Done commits the draft. Back or Cancel discards it.</summary>
public sealed class UiGamepadKeyboard
{
    private TextBox? _field;
    private string _draft = "";
    private bool _upper;
    public UiElement Content { get; }
    public bool IsOpen => _field != null;
    public void Cancel() => _field = null;

    public void Attach(UiGamepadNavigation navigation, UiElement panel)
    {
        navigation.Edit = Open;
        navigation.Add(panel, Cancel);
    }

    public void Open(TextBox target)
    {
        _field = target;
        _draft = target.Text;
        _upper = false;
    }

    public UiGamepadKeyboard(TextBlock? preview = null)
    {
        preview ??= new TextBlock();
        preview.BindPolled(t => t.Text, () => _draft[Math.Max(0, _draft.Length - 34)..] + "_");
        var column = new StackPanel().Vertical(10).Children(preview);
        foreach (var letters in new[] { "1234567890", "qwertyuiop", "asdfghjkl-", "zxcvbnm._:", "/@[]?&=+#%" })
        {
            var line = new StackPanel().Horizontal(8);
            foreach (var letter in letters)
            {
                var key = new Button { Width = 40, Height = 34 };
                key.BindPolled(el => el.Text, () =>
                {
                    if (_upper)
                    {
                        return char.ToUpperInvariant(letter).ToString();
                    }
                    return letter.ToString();
                });
                key.OnClick(() => Add(key.Text));
                line.Children.Add(key);
            }
            column.Children.Add(line);
        }
        var shift = new Button { Width = 88 }.Label("SHIFT").OnClick(() => _upper = !_upper);
        var space = new Button { Width = 88 }.Label("SPACE").OnClick(() => Add(" "));
        var erase = new Button { Width = 88 }.Label("DELETE").OnClick(() =>
        {
            if (_draft.Length > 0)
            {
                _draft = _draft[..System.Globalization.StringInfo.ParseCombiningCharacters(_draft)[^1]];
            }
        });
        var done = new Button { Width = 88 }.Label("DONE").Variant(ButtonVariant.Primary).OnClick(() =>
        {
            if (_field != null)
            {
                _field.Text = _draft;
                _field = null;
            }
        });
        var cancel = new Button { Width = 88 }.Label("CANCEL").OnClick(() => _field = null);
        column.Children.Add(new StackPanel().Horizontal(8).Children(shift, space, erase, done, cancel));
        Content = column;
    }

    private void Add(string value)
    {
        if (_field != null && _draft.Length + value.Length <= _field.MaxLength)
        {
            _draft += value;
        }
    }
}
