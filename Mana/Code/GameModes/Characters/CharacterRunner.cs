using Mana.Code.Animation;
using Mana.Code.Nodes;

namespace Mana.Code.GameModes.Characters
{
    /// <summary>What the line-up does.</summary>
    public enum CharacterDrill
    {
        Stand,
        Walk,
        Run,
        Jump,

        /// <summary>Out at a walk, back at a run, with a jump each way.</summary>
        Laps,

        /// <summary>One clip after another, on the spot.</summary>
        Clips
    }

    /// <summary>
    /// One character of the test field's line-up: runs the drill up and down its lane as a player would, and measures
    /// how fast it really goes, how high it jumps and how much its feet slide while they are on the ground.
    /// </summary>
    internal sealed class CharacterRunner
    {
        // ---- Tuning ----
        private const float JumpEverySeconds = 1.6f;
        private const float JumpHoldSeconds = 0.5f;
        /// <summary>A foot this near the ground is on it, as a share of the character's height.</summary>
        private const float FootDown = 0.04f;
        /// <summary>Measured only this close to full speed, so setting off and turning round do not count.</summary>
        private const float SteadyShare = 0.95f;

        private readonly Vector3 _start;
        private readonly Vector3 _along;
        private readonly float _length;
        private readonly float _height;
        private readonly List<(ManaSceneNode Node, Vector3 Sole)> _soles;
        private readonly Vector3[] _lastSoles;
        private Vector3 _lastFeet;
        private bool _back;
        private float _jumpClock;
        private float _groundHeight;
        private float _slid;
        private float _travelled;

        public CharacterRunner(ManaPawnNode pawn, Vector3 along, float length, float height)
        {
            Pawn = pawn;
            _start = pawn.Position;
            _along = along;
            _length = length;
            _height = height;
            _soles = ManaStrideAnalyzer.FindSoles(pawn);
            _lastSoles = new Vector3[_soles.Count];
            Missing = new[] { pawn.IdleClipName, pawn.WalkClipName, pawn.RunClipName, pawn.JumpClipName, pawn.FallClipName }
                .Where(clip => !pawn.Animation.HasClip(clip)).ToList();
        }

        public ManaPawnNode Pawn { get; }

        /// <summary>Movement clips the model does not come with.</summary>
        public IReadOnlyList<string> Missing { get; }

        public float WalkSpeed { get; private set; }
        public float RunSpeed { get; private set; }
        public float JumpHeight { get; private set; }

        /// <summary>How far a foot on the ground slides for every metre travelled, 0 to 1; null before it has been seen walking.</summary>
        public float? Slide
        {
            get
            {
                if (_travelled < 1.0f)
                {
                    return null;
                }
                return _slid / _travelled;
            }
        }

        public void Tick(CharacterDrill drill, string? clip, float deltaSeconds)
        {
            Measure(deltaSeconds);

            Pawn.AnimationOverride = null;
            Pawn.DriveDirection = Vector3.Zero;
            Pawn.DesiredFacingDirection = null;
            Pawn.WantsToRun = false;
            switch (drill)
            {
                case CharacterDrill.Walk:
                    Pace(false);
                    break;
                case CharacterDrill.Run:
                    Pace(true);
                    break;
                case CharacterDrill.Jump:
                    Home();
                    Hop(deltaSeconds);
                    break;
                case CharacterDrill.Laps:
                    Pace(_back);
                    Hop(deltaSeconds);
                    break;
                case CharacterDrill.Clips:
                    Home();
                    if (clip != null && !Pawn.IsMoving && Pawn.Animation.HasClip(clip))
                    {
                        Pawn.AnimationOverride = clip;
                    }
                    break;
                default:
                    Home();
                    break;
            }
        }

        // Up and down the lane.
        private void Pace(bool run)
        {
            var along = Vector3.Dot(Pawn.Position - _start, _along);
            if (along > _length)
            {
                _back = true;
            }
            else if (along < 0.0f)
            {
                _back = false;
            }
            var way = _along;
            if (_back)
            {
                way = -_along;
            }
            Pawn.WantsToRun = run;
            Drive(way);
        }

        // Back to its place, then facing down the lane.
        private void Home()
        {
            var off = _start - Pawn.Position;
            off.Y = 0.0f;
            if (off.Length() > 0.25f)
            {
                Drive(off);
                return;
            }
            Pawn.DesiredFacingDirection = _along;
        }

        private void Drive(Vector3 way)
        {
            Pawn.DriveDirection = Vector3.Normalize(way);
            Pawn.DesiredFacingDirection = way;
        }

        private void Hop(float deltaSeconds)
        {
            var before = _jumpClock;
            _jumpClock += deltaSeconds;
            if (before < JumpHoldSeconds && _jumpClock >= JumpHoldSeconds)
            {
                Pawn.ReleaseJump();
            }
            if (_jumpClock >= JumpEverySeconds && Pawn.IsGrounded)
            {
                _jumpClock = 0.0f;
                Pawn.PressJump();
            }
        }

        private void Measure(float deltaSeconds)
        {
            var feet = Pawn.Position;
            if (Pawn.IsGrounded)
            {
                _groundHeight = feet.Y;
            }
            else
            {
                JumpHeight = MathF.Max(JumpHeight, feet.Y - _groundHeight);
            }

            var target = Pawn.WalkSpeed;
            if (Pawn.WantsToRun)
            {
                target = Pawn.RunSpeed;
            }
            var steady = Pawn.IsGrounded && Pawn.CurrentSpeed >= target * SteadyShare && deltaSeconds > 0.0f;
            if (steady)
            {
                if (Pawn.WantsToRun)
                {
                    RunSpeed = MathF.Max(RunSpeed, Pawn.CurrentSpeed);
                }
                else if (Pawn.CurrentSpeed <= Pawn.WalkSpeed * 1.05f)
                {
                    WalkSpeed = MathF.Max(WalkSpeed, Pawn.CurrentSpeed);
                }
            }

            var moved = feet - _lastFeet;
            moved.Y = 0.0f;
            for (var i = 0; i < _soles.Count; i++)
            {
                var sole = Vector3.Transform(_soles[i].Sole, _soles[i].Node.WorldTransform);
                var step = sole - _lastSoles[i];
                step.Y = 0.0f;
                // The foot carrying it is the one going back under the body; the other is on its way forward.
                var goingBack = Vector3.Dot(step - moved, moved) < 0.0f;
                if (steady && goingBack && sole.Y - feet.Y < _height * FootDown && moved.Length() < 1.0f)
                {
                    _slid += step.Length();
                    _travelled += moved.Length();
                }
                _lastSoles[i] = sole;
            }
            _lastFeet = feet;
        }
    }
}
