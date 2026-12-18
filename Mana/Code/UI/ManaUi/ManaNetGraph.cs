using Mana.Code.Networking;
using ManaUI;

namespace Mana.Code.UI.ManaUi
{
    /// <summary>
    /// The multiplayer traffic graph (<c>net_graph</c>, <see cref="Mana.Code.GameModes.ManaPlaySession.ShowNetGraph"/>):
    /// bytes a second each way and the round trip over the last <see cref="Seconds"/>, sampled ten times a second.
    /// </summary>
    public sealed class ManaNetGraph
    {
        public const int Samples = 120;
        public const double Interval = 0.1;
        public const double Seconds = Samples * Interval;

        private readonly float[] _sent = new float[Samples];
        private readonly float[] _received = new float[Samples];
        private readonly float[] _ping = new float[Samples];
        private int _cursor;
        private double _sampledAt = double.NaN;
        private long _sentBytes;
        private long _receivedBytes;
        private ManaNetSession? _session;

        public IReadOnlyList<float> SentKilobytes => _sent;
        public IReadOnlyList<float> ReceivedKilobytes => _received;
        public IReadOnlyList<float> PingMilliseconds => _ping;
        public int Cursor => _cursor;

        /// <summary>Called every frame while shown; takes a sample each <see cref="Interval"/> of the frame clock.</summary>
        public void Sample(ManaNetSession? session, double now)
        {
            if (!ReferenceEquals(session, _session))
            {
                // A new session restarts the counters: its byte totals start from zero again.
                _session = session;
                Array.Clear(_sent);
                Array.Clear(_received);
                Array.Clear(_ping);
                _sampledAt = double.NaN;
            }
            if (session == null)
            {
                return;
            }
            if (double.IsNaN(_sampledAt))
            {
                _sampledAt = now;
                _sentBytes = session.SentBytes;
                _receivedBytes = session.ReceivedBytes;
                return;
            }
            var elapsed = now - _sampledAt;
            if (elapsed < Interval)
            {
                return;
            }
            _sent[_cursor] = (float)((session.SentBytes - _sentBytes) / elapsed / 1024.0);
            _received[_cursor] = (float)((session.ReceivedBytes - _receivedBytes) / elapsed / 1024.0);
            _ping[_cursor] = (float)(session.RoundTrip * 1000.0);
            _cursor = (_cursor + 1) % Samples;
            _sampledAt = now;
            _sentBytes = session.SentBytes;
            _receivedBytes = session.ReceivedBytes;
        }

        private float Newest(float[] series) => series[(_cursor + Samples - 1) % Samples];

        private static float Peak(float[] series)
        {
            var peak = 0.0f;
            foreach (var value in series)
            {
                peak = MathF.Max(peak, value);
            }
            return peak;
        }

        /// <summary>The panel: frosted, top right, under whatever the mode puts in the corner.</summary>
        public UiElement Build(UiTheme theme)
        {
            Sparkline Graph(float[] series, float? maximum, float? threshold)
            {
                var graph = new Sparkline
                {
                    Samples = series,
                    Minimum = 0.0f,
                    Maximum = maximum,
                    Threshold = threshold,
                    Width = 230.0f,
                    Height = 28.0f,
                    MaximumColumnWidth = 2.0f
                };
                graph.BindPolled(el => el.WriteCursor, () => (int?)_cursor);
                return graph;
            }

            UiElement Titled(string title, Sparkline graph, Func<string> summary)
            {
                return new StackPanel().Vertical(2.0f).Children(
                    new Grid().Columns("*, Auto", theme.Spacing).Rows("Auto").Children(
                        new TextBlock().Text(title).Foreground(theme.TextMuted).FontSize(theme.FontSizeSmall).GridColumn(0),
                        new TextBlock().BindTextPolled(summary).FontFamily(theme.FontFamilyMono).FontSize(theme.FontSizeSmall).GridColumn(1)),
                    graph);
            }

            // Ping is drawn against a fixed 300 ms so a bad link looks bad; traffic follows its own peak.
            var content = new StackPanel().Vertical(theme.Spacing).Children(
                new TextBlock().BindTextPolled(() =>
                {
                    if (_session == null)
                    {
                        return "Offline";
                    }
                    return $"Player {_session.LocalId}, {_session.Peers.Count} online, host {_session.HostId}";
                }).FontSize(theme.FontSizeSmall),
                Titled("Sent", Graph(_sent, null, null), () => $"{Newest(_sent):0.0} KB/s, peak {Peak(_sent):0.0}"),
                Titled("Received", Graph(_received, null, null), () => $"{Newest(_received):0.0} KB/s, peak {Peak(_received):0.0}"),
                Titled("Round trip", Graph(_ping, 300.0f, 100.0f), () => $"{Newest(_ping):0} ms"));

            return new Border()
                .Fill(theme.Frosted(theme.Surface))
                .Blur(theme.BackdropBlur)
                .Outline(theme.Border, 1.0f)
                .Rounded(theme.CornerRadius)
                .PaddingOf(10.0f)
                .Content(content)
                .Width(252.0f)
                .Right()
                .Top()
                .Margin(0, 14, 14, 0);
        }
    }
}
