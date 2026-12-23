using Mana.Code.Networking;
using ManaUI;
using Button = ManaUI.Button;

namespace ManaEditor.Code.Gameplay.Course;

public sealed partial class PlatformerCoop
{
    private bool _open;
    private string _room = "";
    private string _error = "";

    private void Join(string name, string code)
    {
        if (_session.Net != null)
        {
            return;
        }
        try
        {
            code = code.Trim();
            name = name.Trim();
            if (name.Length == 0)
            {
                name = "Player";
            }
            var connection = ManaNetSession.Join(ManaNetLaunch.RoomAddress(code), ManaNetLaunch.AppGame, name);
            connection.ReconnectAttempts = 3;
            _session.ReplaceNetwork(connection);
            _room = code;
            _error = "";
            _open = false;
        }
        catch (ArgumentException ex)
        {
            _error = ex.Message;
        }
    }

    private void Leave()
    {
        StopSharing();
        _session.ReplaceNetwork(null);
        _session.ShowNetGraph = false;
        _room = "";
        _error = "";
        _open = false;
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static readonly Vector4 Ink = new(0.055f, 0.14f, 0.21f, 1);
    private static readonly Vector4 Sky = new(0.53f, 0.93f, 1, 1);
    private static TextBlock Label(string text) => new TextBlock().Text(text).FontSize(15).Foreground(Vector4.One);
    private static Button ActionButton(string text, Action click) =>
        new Button(text) { Width = 266, Height = 34, CornerRadius = new CornerRadius(10) }.OnClick(click);

    private string Status()
    {
        if (_session.Net is not { } net)
        {
            return "Co-op";
        }
        if (net.Closed)
        {
            return "Disconnected";
        }
        if (_net?.World.Ready != true)
        {
            return "Connecting...";
        }
        return $"Co-op   {1 + _views.Count}P   {net.RoundTrip * 1000:0} ms";
    }

    public override UiElement BuildHud(UiTheme theme)
    {
        var hud = new Grid();
        hud.Children.Add(Tags());
        var menu = new Button { CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 8, 14, 8) }
            .OnClick(() => _open = true).Variant(ButtonVariant.Primary);
        menu.BindPolled(el => el.Text, Status);
        menu.BindPolled(el => el.Visibility, () => Show(!_open));
        hud.Children.Add(menu.Left().Top().Margin(16, 68, 0, 0));

        var panel = new StackPanel { Width = 266 }.Vertical(10);
        panel.Children.Add(Label("PLAY TOGETHER").FontSize(20).Foreground(Sky).CenterH());
        var name = new TextBox { Placeholder = "Your name", MaxLength = 18, MinimumFieldHeight = 32 };
        var room = new TextBox { Placeholder = "Room code", MaxLength = 32, MinimumFieldHeight = 32 };
        var error = Label("").Foreground(new Vector4(1, 0.75f, 0.46f, 1));
        error.BindPolled(el => el.Text, () => _error);
        error.BindPolled(el => el.Visibility, () => Show(_error != ""));
        var join = new StackPanel().Vertical(9).Children(
            Label("Share coins and beat the course together.").FontSize(14),
            name, room, error,
            ActionButton("Join room", () => Join(name.Text, room.Text)).Variant(ButtonVariant.Primary),
            ActionButton("Create a new room", () =>
            {
                room.Text = Guid.NewGuid().ToString("N")[..8];
                Join(name.Text, room.Text);
                _open = _session.Net != null;
            }),
            Label("Anyone with the code can join.").FontSize(13).CenterH(),
            Label("Team progress replaces your solo run.").FontSize(13).CenterH());
        join.BindPolled(el => el.Visibility, () => Show(_session.Net == null));
        panel.Children.Add(join);
        var team = new StackPanel().Vertical(8);
        team.BindPolled(el => el.Visibility, () => Show(_session.Net != null));
        var title = Label("").Foreground(Sky);
        title.TextWrapping = TextWrapping.Wrap;
        title.BindPolled(el => el.Text, () => _room.Length > 0 ? "Room  " + _room : Status());
        team.Children.Add(title);
        var roster = Label("");
        roster.TextWrapping = TextWrapping.Wrap;
        roster.BindPolled(el => el.Text, Roster);
        team.Children.Add(roster);
        var restart = ActionButton("Restart for everyone", () =>
        {
            Restart();
            _open = false;
        });
        restart.BindPolled(el => el.Visibility, () => Show(_net?.World.IsHost == true));
        team.Children.Add(restart);
        team.Children.Add(ActionButton("Leave session", Leave));
        panel.Children.Add(team);
        panel.Children.Add(ActionButton("Close", () => _open = false));
        var card = new Border().Fill(Ink).Outline(Sky, 2).Rounded(16).PaddingOf(18)
            .Shadow(12, new Vector4(0, 0, 0, 0.35f)).Content(panel).Center();
        card.BindPolled(el => el.Visibility, () => Show(_open));
        hud.Children.Add(card);
        return hud;
    }

    private string Roster()
    {
        if (_net is not { } net || !net.World.Ready)
        {
            return _session.Net?.Error ?? _net?.World.Error ?? Status();
        }
        return string.Join("\n", net.Players.Select(p =>
        {
            var name = net.World.Session.Peer(p.Player)?.Name ?? "";
            if (p.Player == net.World.HostId)
            {
                name += "  (host)";
            }
            return name;
        }));
    }

    private Canvas Tags()
    {
        var layer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        for (byte index = 1; index <= ManaNetProtocol.MaxPeers; index++)
        {
            var id = index;
            var name = Label("").FontSize(14);
            name.BindPolled(el => el.Text, () =>
            {
                var value = _session.Net?.Peer(id)?.Name ?? "";
                return value[..Math.Min(18, value.Length)];
            });
            var tag = new Border().Fill(Ink).Rounded(6).PaddingOf(7, 3).Content(name);
            tag.BindPolled(el => el.Visibility, () => Show(Tag(id) != null));
            tag.BindPolled(el => el.Margin, () =>
            {
                if (Tag(id) is not { } point)
                {
                    return Thickness.Zero;
                }
                var x = Math.Clamp(point.X * layer.Bounds.Width - tag.Bounds.Width / 2, 0, Math.Max(0, layer.Bounds.Width - tag.Bounds.Width));
                return new Thickness(x, Math.Max(0, point.Y * layer.Bounds.Height - tag.Bounds.Height), 0, 0);
            });
            layer.Children.Add(tag);
        }
        return layer;
    }

    private Vector2? Tag(byte id)
    {
        if (!_views.TryGetValue(id, out var view) || _session.Context.World.MainCamera is not { } camera)
        {
            return null;
        }
        var clip = Vector4.Transform(new Vector4(view.Position + Vector3.UnitY * 2.1f, 1), camera._ViewMatrix * camera._ProjectionMatrix);
        if (clip.W <= 0 || Math.Abs(clip.X) > clip.W || Math.Abs(clip.Y) > clip.W)
        {
            return null;
        }
        return new Vector2(0.5f + clip.X / (2 * clip.W), 0.5f - clip.Y / (2 * clip.W));
    }
}
