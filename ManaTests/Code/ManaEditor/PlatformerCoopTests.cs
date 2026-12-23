using Mana.Code.Networking;
using ManaEditor.Code.Gameplay.Course;
using ManaUI;
using System.Numerics;

namespace ManaTests;

public static class PlatformerCoopChecks
{
    public static void Run(ManaFontManager fonts, Action<string, bool, string> check)
    {
        var relay = new ManaNetRelay("course");
        ManaNetSession Join(string name) => new(new ManaLoopbackTransport(relay), "course", name);
        using var a = Join("Fern");
        using var b = Join("Pip");
        using var host = new PlatformerNetwork(a, "grass", 70);
        using var guest = new PlatformerNetwork(b, "grass", 70);
        static void Pump(params PlatformerNetwork[] games)
        {
            for (var i = 0; i < 8; ++i)
            {
                foreach (var game in games)
                {
                    game.World.Session.Poll();
                    game.Tick();
                }
            }
        }
        Pump(host, guest);
        check("each player owns exactly one avatar", host.Players.Count() == 2 && guest.Players.Count() == 2 &&
            host.Players.Single(p => p.IsOwner).Player == a.LocalId && guest.Players.Single(p => p.IsOwner).Player == b.LocalId, "");
        var self = guest.Players.Single(p => p.IsOwner);
        self.Publish(1, 1, new Vector2(39, 2), CoursePlayer.Right | CoursePlayer.Moving);
        self.Publish(1.1, 1, self.Feet, self.Pose);
        check("unchanged sprites skip redundant position updates", self.Stamp == 1, "");
        Pump(host, guest);
        var view = host.Players.Single(p => !p.IsOwner);
        check("the other machine samples the airborne sprite", view.Sample(1, 1, out var feet) &&
            feet == self.Feet && view.Pose == self.Pose, "");
        self.Publish(1.1, 1, new Vector2(40, 2), CoursePlayer.Right | CoursePlayer.Drawn | CoursePlayer.AimUp);
        self.Fired = 1.1;
        self.ArrowTip = new Vector2(41, 3);
        self.ArrowVelocity = new Vector2(14, 14);
        Pump(host, guest);
        check("nearby snapshots interpolate at the delayed sample time",
            view.Sample(1.15, 1, out var between) && Math.Abs(between.X - 39.5f) < 0.01f, "");
        check("draw, aim and arrow launch reach the observer", view.Pose == self.Pose &&
            view.Fired == self.Fired && view.ArrowTip == self.ArrowTip && view.ArrowVelocity == self.ArrowVelocity, "");
        self.Publish(1.2, 1, new Vector2(250, 7), CoursePlayer.Right);
        Pump(host, guest);
        check("a respawn snaps instead of flying across the course", view.Sample(1.21, 1, out var snap) &&
            snap == self.Feet && !view.Sample(1.21, 2, out _), "");
        CoursePage Page(PlatformerNetwork game, int index = 0) => game.Pages.Single(p => p.Index == index);
        Page(host).Report(3);
        Page(guest).Report(5 | long.MinValue);
        Page(guest, 1).Report(1);
        Pump(host, guest);
        check("simultaneous and duplicate touches merge across page boundaries", Page(host).Taken == (7 | long.MinValue)
            && Page(guest).Taken == Page(host).Taken && Page(host, 1).Taken == 1, "");
        guest.Run!.SendFinish(1);
        Pump(host, guest);
        using var c = Join("Ivy");
        using var late = new PlatformerNetwork(c, "grass", 70);
        Pump(host, guest, late);
        check("a late join sees the team time, progress and winner", late.Run!.Finished > 0 &&
            late.Run.Finished == host.Run!.Finished && late.Run.Started == host.Run.Started &&
            Page(late).Taken == Page(host).Taken && Page(late, 1).Taken == 1 && late.Players.Count() == 3, "");
        guest.Restart();
        check("a guest cannot reset team progress", guest.Run.Round == 1, "");
        host.Restart();
        Page(guest).SendClaim(1, 128);
        guest.Run.SendFinish(1);
        Pump(host, guest, late);
        check("old claims and finishes cannot leak into a new round", late.Run.Round == 2 && guest.Run.Finished == 0 &&
            late.Pages.All(p => p.Taken == 0) && host.Pages.All(p => p.Taken == 0), "");
        Page(guest).Report(1);
        Pump(host, guest, late);
        check("the same coin can be collected in a new round", Page(late).Taken == 1, "");
        late.Dispose();
        Pump(host, guest);
        check("leaving only the level removes that avatar", guest.Players.Count() == 2 && host.Players.Count() == 2, "");
        a.Dispose();
        Pump(guest);
        check("a successor retains the run without a ghost of the departed host", guest.World.IsHost &&
            guest.Players.Single().Player == b.LocalId && Page(guest).Taken == 1, "");
        using var other = new PlatformerNetwork(c, "snow", 70);
        Pump(guest, other);
        check("a different course stays separate in the same room", guest.Players.Count() == 1 && guest.World.Members.Count == 0, "");
    }
}
