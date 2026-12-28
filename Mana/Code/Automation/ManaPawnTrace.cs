using System.Globalization;
using System.Text;
using Mana.Code.Animation;
using Mana.Code.Nodes;

namespace Mana.Code.Automation
{
    /// <summary>
    /// A character's movement written down frame by frame as CSV -- where it is, how fast it goes and faces, the clip it
    /// plays, its feet and the camera -- to find a stutter or a sliding foot that a picture cannot show.
    /// </summary>
    public sealed class ManaPawnTrace
    {
        private const string Header = "dt,x,y,z,speed,velocity_y,yaw,grounded,clip,clip_time,rate,left_x,left_y,left_z,right_x,right_y,right_z,camera_x,camera_y,camera_z";

        private readonly ManaPawnNode _pawn;
        private readonly List<(ManaSceneNode Node, Vector3 Sole)> _soles;
        private readonly StringBuilder _rows = new(Header + "\n");

        public ManaPawnTrace(ManaPawnNode pawn, string path)
        {
            _pawn = pawn;
            Path = path;
            _soles = ManaStrideAnalyzer.FindSoles(pawn);
        }

        public string Path { get; }

        public void Capture()
        {
            var feet = _pawn.Position;
            var camera = _pawn.Context.World.MainCamera?.Owner.Position ?? Vector3.Zero;
            var velocity = _pawn.Body?.Velocity ?? Vector3.Zero;
            var clip = _pawn.Animation.ActiveClip?.Name ?? "";
            var row = new List<object>
            {
                (float)ManaTime.GlobalTime.DeltaTime.TotalSeconds, feet.X, feet.Y, feet.Z, _pawn.CurrentSpeed, velocity.Y,
                _pawn.Rotation.Y, _pawn.IsGrounded, clip, (float)_pawn.Animation.TimeSeconds, _pawn.Animation.PlaybackSpeed
            };
            for (var i = 0; i < 2; i++)
            {
                var sole = Vector3.Zero;
                if (i < _soles.Count)
                {
                    sole = Vector3.Transform(_soles[i].Sole, _soles[i].Node.WorldTransform);
                }
                row.Add(sole.X);
                row.Add(sole.Y);
                row.Add(sole.Z);
            }
            row.Add(camera.X);
            row.Add(camera.Y);
            row.Add(camera.Z);
            _rows.AppendLine(string.Join(",", row.Select(value => string.Format(CultureInfo.InvariantCulture, "{0}", value))));
        }

        public void Save()
        {
            if (System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
            }
            File.WriteAllText(Path, _rows.ToString());
        }
    }
}
