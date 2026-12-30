using Mana.Code.Animation;

namespace Mana.Code.Nodes
{
    // A rigged model that can be told where to go. Locomotion is kinematic (position integration, no
    // rigid body): the pawn is meant to walk over scenery the physics world knows nothing about --
    // grid planes, voxel layers, imported meshes -- so ground height comes from GroundSampler rather
    // than from a simulated collider.
    //
    // Extends ManaSkeletalActorNode rather than wrapping one so the pose/propagate/skin ordering is
    // inherited as-is; movement is applied before that whole chain, which is why UpdateTransform is
    // overridden here instead of this being a component.
    public class ManaPawnNode : ManaSkeletalActorNode
    {
        private const float DirectionEpsilon = 1e-6f;
        private const float TurnSettleRadians = 0.005f;

        private Vector3? destination;
        private string? activeLocomotionClip;
        private bool ownsPlaybackSpeed;

        // Ground speed each locomotion clip was authored for, in world units per second at this
        // pawn's current scale. Populated by CalibrateLocomotionClips.
        private readonly Dictionary<string, float> clipReferenceSpeeds = new(StringComparer.Ordinal);
        private float runWidestPhase = 0.25f;

        // The walk and run share one step, 0 to 1 through the cycle, so going from one to the other never restarts it.
        private enum Gait
        {
            None,
            Ground,
            Air
        }

        private Gait gait;
        private float stridePhase;
        private float stridingSpeed;
        private double idleSeconds;

        public ManaPawnNode(ManaContext context, Matrix4x4 localTransform) : base(context, localTransform)
        {
            Name = "Pawn";
        }

        // Clip names are looked up on the animation component, so a rig using different names just
        // needs these three set. Defaults match the Kenney mini-character clip set.
        public string IdleClipName { get; set; } = "idle";
        public string WalkClipName { get; set; } = "walk";
        public string RunClipName { get; set; } = "sprint";
        public string RootBoneName { get; set; } = "root";

        // Tuned against WoW, which is close to a direct read: a character is normalised to 2 units tall
        // (CharacterSpawnService), so a unit is about a WoW yard. WoW runs at 7 yd/s and walks at 2.5,
        // so RunSpeed is its run outright and the unmodified speed sits between the two as a jog.
        //
        // Chosen rather than adopted from the animation: ApplyCalibratedSpeeds would set these to
        // whatever speed each clip was authored for, which makes how fast the game plays a property of
        // the art. MatchAnimationToSpeed retimes the clip to whatever is set here instead, which is the
        // same anti-slide guarantee without the game's feel riding on it.
        //
        // Raised from WoW's own 2.5/7 for a platformer: at 4.5 a two-unit character crossed the screen
        // like it was wading, and course gaps read as far. Walk is now the everyday pace, run the sprint.
        public const float DefaultWalkSpeed = 7.0f;
        public const float DefaultRunSpeed = 11.0f;
        public const float DefaultJumpHeight = 3.0f;
        /// <summary>The share of the world's gravity a <see cref="ReferenceHeight"/> character falls by: well under 1, for a floaty jump.</summary>
        public const float DefaultGravityScale = 0.45f;
        public const float DefaultApexSpeed = 4.0f;
        public const float DefaultMaxFallSpeed = 24.0f;

        /// <summary>The character height the default speeds and jump were tuned for.</summary>
        public const float ReferenceHeight = 2.0f;

        public float WalkSpeed { get; set; } = DefaultWalkSpeed;
        public float RunSpeed { get; set; } = DefaultRunSpeed;
        public float TurnDegreesPerSecond { get; set; } = 900.0f;

        /// <summary>A turn slows over its last stretch, this many degrees, so it settles on the heading rather than stopping dead.</summary>
        public float TurnEaseDegrees { get; set; } = 50.0f;

        // How close counts as arrived. Too small and the pawn jitters around the destination for a
        // frame or two at high speed; this is comfortably larger than one frame of travel.
        public float ArrivalRadius { get; set; } = 0.05f;

        // Added to the yaw derived from the movement direction. 0 suits a model whose mesh faces +Z
        // (the Kenney characters do -- their arm-left bone sits at +X, which in a right-handed Y-up
        // basis only works out for a +Z facing). A -Z-facing model wants 180.
        public float FacingOffsetDegrees { get; set; }

        /// <summary>
        /// Whether this pawn walks itself. Turned off by anything that takes the transform over wholesale
        /// -- a flying mount, a cutscene -- so the locomotion step stops writing a position and a facing
        /// that something else is about to overwrite anyway.
        /// <para>
        /// Not merely tidiness: the kinematic step pins Y to the ground every frame it runs, so a pawn
        /// being flown would be dragged back to the floor and lifted again, twice per frame, forever. Also
        /// read by ManaPawnController, which stands its input down while a pawn is not its to drive.
        /// </para>
        /// </summary>
        public bool LocomotionEnabled { get; set; } = true;

        // Returns the ground height at a world position, or null to leave the pawn where it is.
        // Null sampler means the pawn stays pinned to GroundHeight -- see the class comment.
        public Func<Vector3, float?>? GroundSampler { get; set; }
        public float GroundHeight { get; set; }

        // Set every frame by whatever is driving the pawn (see ManaPawnController's arrow keys). A
        // non-zero drive always wins over a click destination, and cancels it -- taking manual control
        // should abandon the walk order, not fight it. A drive direction never turns the pawn by
        // itself; facing is a separate decision, see DesiredFacingDirection.
        public Vector3 DriveDirection { get; set; }
        public bool WantsToRun { get; set; }

        /// <summary>
        /// Movement keys held for this pawn by a script (X right, Y forward), as if on the keyboard: the controller adds
        /// them to the real ones. Null when nothing is held.
        /// </summary>
        public Vector2? HeldMove { get; set; }
        public bool HeldRun { get; set; }
        public bool HeldJump { get; set; }

        // Where the pawn should be looking, independent of where it is walking -- so it can strafe
        // sideways, backpedal, or turn on the spot without moving. Null leaves facing alone, which is
        // what plain drive input wants: a heading built from the pawn's own facing can never be turned
        // toward, because it moves with every degree of the turn.
        public Vector3? DesiredFacingDirection { get; set; }

        // Whether to arrive at DesiredFacingDirection this frame rather than turn toward it at
        // TurnDegreesPerSecond. Instant is for facing that is slaved to a camera the player is
        // dragging: the view moves with the mouse, and a rate-limited character visibly lags behind a
        // fast flick instead of reading as locked to it.
        public bool DesiredFacingIsInstant { get; set; }

        // Whether this frame's DriveDirection should turn the pawn to face it, the same as a
        // click-to-move destination does. Left off for plain forward/back -- walking backward is
        // always exactly opposite of the pawn's own facing, so a heading built from the pawn's own
        // rotation can never converge there (the target recedes by exactly what the turn just
        // closed, every frame) -- which is what the old backward-jitter actually was. Strafing is
        // safe because ManaPawnController builds its heading from the camera instead, an external
        // reference that doesn't move just because the pawn turns.
        public bool DriveFacesHeading { get; set; }

        // Turn-in-place input, -1 (turn left) .. 1 (turn right), applied at TurnDegreesPerSecond.
        // Separate from DriveDirection because turning is the only thing it does -- it implies no
        // movement -- so the "turn" keys (A/D when the look button isn't held) drive this instead of
        // DriveDirection, matching a WoW-style controller where strafing and turning are distinct.
        public float DriveTurnInput { get; set; }

        public Vector3? Destination => destination;
        public float CurrentSpeed { get; private set; }

        // Well below any real walk, but far above the residual the solver leaves on a character
        // pressed against a wall -- comparing against a float epsilon there left the walk cycle
        // creeping along at 0.003 u/s instead of settling into idle.
        public bool IsMoving => CurrentSpeed > MovingSpeedThreshold;

        private const float MovingSpeedThreshold = 0.05f;

        // Purely presentational -- ManaPawnController owns which pawn is actually being driven.
        public bool IsPossessed { get; set; }

        // Which asset pack this model came from. Together with Name it identifies the character in the
        // spawn catalogue, which is how "swap to the next character" knows where it currently is.
        public string? SourcePackName { get; set; }

        /// <summary>The characters this pawn can turn into, from the host that spawned it.</summary>
        public IManaCharacterCast? Cast { get; set; }

        /// <summary>Which of the <see cref="Cast"/> it is now.</summary>
        public ManaCharacterId Character { get; set; }

        /// <summary>
        /// Turns into another of the <see cref="Cast"/> where it stands, at the same height, speed and jump. False when
        /// there is no such character. What a game hung on a limb of the old model goes with it.
        /// </summary>
        public bool ChangeCharacter(ManaCharacterId character)
        {
            if (Cast == null || !Cast.Has(character))
            {
                return false;
            }
            if (character == Character)
            {
                return true;
            }
            var holding = new ManaScene(Context) { Name = "Character change" };
            if (Cast.Load(character, Context.World, holding) is not { } model)
            {
                return false;
            }
            lock (Context.World.SceneLock)
            {
                TakeRig(model);
                Character = character;
                Name = character.Name;
                SourcePackName = character.Pack;
                if (standingHeight > 0.0f)
                {
                    TryNormalizeHeight(standingHeight);
                }
                CalibrateLocomotionClips();
                gait = Gait.None;
                activeLocomotionClip = null;
                ownsPlaybackSpeed = false;
                Animation.PlaybackSpeed = 1.0f;
                base.UpdateTransform();
            }
            return true;
        }

        /// <summary>
        /// Another player's character as a visual of its own, as tall as this pawn; this pawn's own model when
        /// <paramref name="character"/> is not one of the <see cref="Cast"/>.
        /// </summary>
        public ManaSkeletalActorNode? CreateVisualOf(ManaCharacterId character, ManaScene scene)
        {
            if (Cast == null || character == Character || !Cast.Has(character)
                || Cast.Load(character, Context.World, scene) is not { } model)
            {
                return CreateVisual?.Invoke(scene);
            }
            if (standingHeight > 0.0f && model.TryGetLocalBounds(out var min, out var max) && max.Y > min.Y)
            {
                model.Scale = new Vector3(standingHeight / (max.Y - min.Y));
            }
            return model;
        }

        private float standingHeight;

        /// <summary>
        /// A character that nobody plays, on its own feet: one of <paramref name="cast"/>, <paramref name="height"/> tall,
        /// walking, running and jumping as the player would at that height. Null when it is not in the cast.
        /// </summary>
        public static ManaPawnNode? Create(ManaContext context, IManaCharacterCast cast, ManaCharacterId character, float height, Vector3 position)
        {
            var pawn = new ManaPawnNode(context, Matrix4x4.Identity) { Cast = cast, standingHeight = height };
            if (!pawn.ChangeCharacter(character))
            {
                return null;
            }
            pawn.ScaleLocomotionToHeight();
            pawn.Position = position;
            pawn.EnablePhysics();
            pawn.RespawnPoint = position;
            return pawn;
        }

        /// <summary>Creates an independent visual rig in a caller-owned scene, without input or physics.</summary>
        public Func<ManaScene, ManaSkeletalActorNode?>? CreateVisual { get; set; }

        // Retimes the locomotion clip so its stride matches how fast the pawn is actually moving --
        // the fix for feet sliding on the floor. Needs CalibrateLocomotionClips to have run; without a
        // reference speed for the current clip the playback rate is left alone.
        public bool MatchAnimationToSpeed { get; set; } = true;

        // Guards against a near-stationary pawn stretching a clip out to a crawl, and against a very
        // fast one flickering. Generous on both ends -- the point is to catch degenerate values, not
        // to second-guess the match.
        public float MinPlaybackSpeed { get; set; } = 0.25f;
        public float MaxPlaybackSpeed { get; set; } = 4.0f;

        // Measures what ground speed each locomotion clip was authored for and remembers it, so
        // MatchAnimationToSpeed has something to scale against. Call after the pawn's scale is final:
        // the stored speeds are in world units, so rescaling the model invalidates them.
        //
        // Returns the measurements taken, for inspection -- see ManaStrideAnalyzer for what the
        // numbers do and do not mean on a stylised rig.
        public IReadOnlyList<ManaStrideMeasurement> CalibrateLocomotionClips(IReadOnlyList<string>? footBoneNames = null)
        {
            clipReferenceSpeeds.Clear();
            runWidestPhase = 0.25f;
            var measurements = new List<ManaStrideMeasurement>();

            // Uniform scale is assumed throughout the pawn (TryNormalizeHeight only ever sets that),
            // so one axis is enough to convert the rig's local units into world units.
            var worldScale = MathF.Abs(Scale.X) > 1e-6f ? MathF.Abs(Scale.X) : 1.0f;

            foreach (var clipName in new[] { WalkClipName, RunClipName })
            {
                var clip = Animation.Clips.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, clipName, StringComparison.OrdinalIgnoreCase));
                if (clip == null)
                {
                    continue;
                }

                // Authored root motion beats any estimate, so prefer it when a clip actually has it.
                if (ManaStrideAnalyzer.TryGetRootMotionSpeed(clip, RootBoneName, out var rootMotionSpeed))
                {
                    var worldRootSpeed = rootMotionSpeed * worldScale;
                    clipReferenceSpeeds[clipName] = worldRootSpeed;
                    measurements.Add(new ManaStrideMeasurement(
                        clip.Name,
                        worldRootSpeed * (float)clip.DurationSeconds * 0.5f,
                        (float)clip.DurationSeconds,
                        worldRootSpeed,
                        0));
                    continue;
                }

                var measurement = ManaStrideAnalyzer.Measure(this, clip, footBoneNames);
                if (measurement == null || measurement.ReferenceSpeed <= 0.0f)
                {
                    continue;
                }

                // Every distance in the returned measurement is converted, not just the speed --
                // mixing rig-local lengths with world-space speeds in one record is a trap.
                clipReferenceSpeeds[clipName] = measurement.ReferenceSpeed * worldScale;
                if (clipName == RunClipName)
                {
                    runWidestPhase = measurement.WidestPhase;
                }
                measurements.Add(measurement with
                {
                    StepLength = measurement.StepLength * worldScale,
                    ReferenceSpeed = measurement.ReferenceSpeed * worldScale
                });
            }

            return measurements;
        }

        // Sets WalkSpeed/RunSpeed to whatever the clips were authored for, so the feet are planted at
        // the pawn's default speeds instead of the animation being stretched to fit a chosen speed.
        public void ApplyCalibratedSpeeds()
        {
            if (clipReferenceSpeeds.TryGetValue(WalkClipName, out var walkReference) && walkReference > 0.0f)
            {
                WalkSpeed = walkReference;
            }

            if (clipReferenceSpeeds.TryGetValue(RunClipName, out var runReference) && runReference > 0.0f)
            {
                RunSpeed = runReference;
            }
        }

        public bool TryGetClipReferenceSpeed(string clipName, out float referenceSpeed)
        {
            return clipReferenceSpeeds.TryGetValue(clipName, out referenceSpeed);
        }

        // The direction the model is actually facing in world space, in the same heading convention
        // TurnToward turns toward (atan2(x, z), i.e. the rig's own +Z-faces-front axis) -- the opposite
        // sense from ManaSceneNode.Forward, which assumes a camera's -Z-is-forward instead. This is
        // what "forward" means to the drive keys: always where the character is looking, never the
        // camera, so pressing back walks backward instead of spinning the pawn around to face the camera.
        public Vector3 FacingDirection
        {
            get
            {
                var yaw = Rotation.Y - FacingOffsetDegrees.ToRadians();
                return new Vector3(MathF.Sin(yaw), 0.0f, MathF.Cos(yaw));
            }
        }

        public void WalkTo(Vector3 worldPosition)
        {
            destination = worldPosition;
        }

        public void StopMoving()
        {
            destination = null;
            DriveDirection = Vector3.Zero;
            DriveTurnInput = 0.0f;
            DesiredFacingDirection = null;

            // Vertical velocity is left alone: cancelling a walk order should not freeze a pawn in
            // mid-air.
            if (Body != null && Body.Exists)
            {
                var velocity = Body.Velocity;
                Body.Velocity = new Vector3(0.0f, velocity.Y, 0.0f);
            }
        }

        // Moves the pawn and, when physics-driven, the capsule with it -- setting Position alone would
        // be overwritten by the body's pose on the very next frame.
        private float _boostSeconds;
        private float _boostMultiplier = 1.0f;

        /// <summary>Whether a speed boost (a boost pad) is running out its time.</summary>
        public bool IsBoosted => _boostSeconds > 0.0f;

        /// <summary>The factor on top speed right now: the boost while there is one, 1 otherwise.</summary>
        public float SpeedScale => _boostSeconds > 0.0f ? _boostMultiplier : 1.0f;

        /// <summary>
        /// Speeds the pawn up for a while. Takes the stronger of the boost it already has and the new one, and
        /// the longer of their times, so running over two pads in a row never makes it slower.
        /// </summary>
        public void Boost(float multiplier, float seconds)
        {
            if (seconds <= 0.0f || multiplier <= 1.0f)
            {
                return;
            }

            _boostMultiplier = _boostSeconds > 0.0f ? MathF.Max(_boostMultiplier, multiplier) : multiplier;
            _boostSeconds = MathF.Max(_boostSeconds, seconds);
        }

        /// <summary>Carries the pawn along with something it stands on, keeping whatever velocity it has.</summary>
        public void Carry(Vector3 delta)
        {
            Position += delta;
            Body?.Shift(delta);
        }

        /// <summary>
        /// Throws the pawn upward, the way landing on an enemy's head does. Ground contact is held off
        /// briefly for the same reason a jump's is: the capsule is still inside the ground probe next frame.
        /// </summary>
        public void Bounce(float upwardSpeed)
        {
            if (Body == null)
            {
                return;
            }

            var velocity = Body.Velocity;
            velocity.Y = upwardSpeed;
            Body.Velocity = velocity;
            jumpLockoutTimer = JumpLockoutSeconds;
            JumpsUsed = 0;
            // A launch, not a jump: it keeps plain gravity, so VelocityForHeight still lands it where it says.
            inJumpArc = false;
        }

        public void TeleportTo(Vector3 worldPosition)
        {
            // The body first: the pawn's position is read back from it.
            Body?.Teleport(worldPosition);
            Position = worldPosition;
            destination = null;
            // The world transform at once (triggers read it), without UpdateTransform, which would also run the
            // components -- the character's among them, mid-teleport.
            LocalTransform = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation.ToQuaternionFromEuler()) * Matrix4x4.CreateTranslation(Position);
            WorldTransform = Parent != null ? LocalTransform * Parent.WorldTransform : LocalTransform;
        }

        // Walks up from any descendant (the pick lands on a child mesh node, never on the pawn root).
        public static ManaPawnNode? FindOwningPawn(ManaSceneNode? node)
        {
            for (var current = node; current != null; current = current.Parent)
            {
                if (current is ManaPawnNode pawn)
                {
                    return pawn;
                }
            }

            return null;
        }

        // Uniformly scales the pawn so its rendered height matches targetHeight. Rigged source models
        // are authored at wildly different scales (a Kenney mini-character is 0.67 units tall, against
        // a 1-unit voxel), so spawning one at native scale usually means an invisible speck.
        /// <summary>
        /// Scales walk speed, run speed and jump height to this pawn's actual height, from the values tuned for
        /// a <see cref="ReferenceHeight"/> character. A model kept at its own size can be a third of that or
        /// bigger than it, and the same speeds in world units would make a small one sprint at many body
        /// lengths a second. Call once, after the pawn's scale is final.
        /// </summary>
        public void ScaleLocomotionToHeight()
        {
            standingHeight = ResolveWorldHeight();
            var ratio = standingHeight / ReferenceHeight;
            WalkSpeed = DefaultWalkSpeed * ratio;
            RunSpeed = DefaultRunSpeed * ratio;
            JumpHeight = DefaultJumpHeight * ratio;
            // Gravity shrinks with the character too, so a jump takes as long at any size (sqrt(h / g) unchanged):
            // a metre-tall player under full gravity was over and down again in a blink.
            GravityScale = DefaultGravityScale * ratio;
            ApexSpeed = DefaultApexSpeed * ratio;
            MaxFallSpeed = DefaultMaxFallSpeed * ratio;
        }

        public bool TryNormalizeHeight(float targetHeight)
        {
            if (targetHeight <= 0.0f || !TryGetBindPoseHeight(out var sourceHeight) || sourceHeight <= 0.0f)
            {
                return false;
            }

            var factor = targetHeight / sourceHeight;
            Scale = new Vector3(factor, factor, factor);
            return true;
        }

        // Height of the model in this node's local space. Delegates to TryGetLocalBounds, which knows
        // how to measure both a skinned rig (from its bind pose) and a rigid one (from the meshes
        // parented into the node tree) -- the blocky characters are the latter and would otherwise
        // measure as zero and spawn at native scale.
        public bool TryGetBindPoseHeight(out float height)
        {
            height = 0.0f;
            if (!TryGetLocalBounds(out var min, out var max))
            {
                return false;
            }

            height = max.Y - min.Y;
            return height > 0.0f;
        }

        public override void UpdateTransform()
        {
            var deltaSeconds = (float)ManaTime.GlobalTime.DeltaTime.TotalSeconds;

            if (_boostSeconds > 0.0f)
            {
                _boostSeconds = MathF.Max(0.0f, _boostSeconds - deltaSeconds);
            }

            if (!LocomotionEnabled)
            {
                // Reported as stationary so the clip below settles into idle rather than running on the
                // spot at whatever speed the pawn was last moving under its own power.
                CurrentSpeed = 0.0f;
                // Held in the middle of a hop, it still comes down: without this it stood there in its jump until let go.
                if (Body is { Exists: true } held && !isGrounded)
                {
                    held.RefreshGroundState();
                    isGrounded = held.IsGrounded && ReachesGround(held, MathF.Min(deltaSeconds, ManaPhysics.MaxFrameSeconds));
                }
            }
            else if (Body != null)
            {
                StepPhysicsLocomotion(deltaSeconds);
            }
            else
            {
                StepLocomotion(deltaSeconds);
            }

            if (!StepGait(deltaSeconds))
            {
                SyncLocomotionClip();
                SyncAnimationPlaybackRate();
            }

            // Base handles the skeletal chain: pose bones, propagate world transforms, skin.
            base.UpdateTransform();
        }

        private void StepLocomotion(float deltaSeconds)
        {
            if (deltaSeconds <= 0.0f)
            {
                CurrentSpeed = 0.0f;
                return;
            }

            ApplyDriveTurn(deltaSeconds);

            var position = Position;
            var heading = ResolveHeading(position, out var distanceToDestination, out var isDriveHeading);

            if (heading.HasValue)
            {
                var speed = WantsToRun ? RunSpeed : WalkSpeed;
                var step = speed * deltaSeconds;

                // Clamping to the remaining distance is what stops a fast pawn from oscillating past
                // its destination and immediately turning around.
                if (distanceToDestination.HasValue)
                {
                    step = MathF.Min(step, distanceToDestination.Value);
                }

                position += heading.Value * step;
                CurrentSpeed = step / deltaSeconds;
            }
            else
            {
                CurrentSpeed = 0.0f;
            }

            // Outside the move, so a pawn standing still can still be turned on the spot.
            ApplyFacing(heading, isDriveHeading, deltaSeconds);

            var groundY = GroundSampler?.Invoke(position) ?? GroundHeight;
            Position = new Vector3(position.X, groundY, position.Z);
        }

        // ---- Physics-driven locomotion ------------------------------------------------------------

        // Attaches a Bepu capsule and switches this pawn from kinematic position integration to
        // velocity-driven physics: it now collides with walls and platforms, falls under gravity, and
        // can jump. Sized from the pawn's rendered height by default.
        public ManaCharacterBody EnablePhysics(float? radius = null, float? height = null, float mass = 1.0f)
        {
            DisablePhysics();

            var capsuleHeight = height ?? ResolveWorldHeight();
            var capsuleRadius = radius ?? MathF.Max(capsuleHeight * 0.18f, 0.05f);

            Body = ManaCharacterBody.Create(Context, Position, capsuleRadius, capsuleHeight, mass);
            return Body;
        }

        public void DisablePhysics()
        {
            Body?.Dispose();
            Body = null;
        }

        public ManaCharacterBody? Body { get; private set; }

        /// <summary>
        /// Keeps the pawn on the plane z = this, for side-on (2D) play: only left, right and up move it, and
        /// anything that pushes it off the plane is undone the next step. Null (the default) is free 3D.
        /// </summary>
        public float? PlaneZ { get; set; }

        private Vector3? LockToPlane(ManaCharacterBody body, Vector3? heading, ref Vector3 velocity)
        {
            var offPlane = PlaneZ!.Value - body.FootPosition.Z;
            if (MathF.Abs(offPlane) > 1e-4f)
            {
                body.Shift(new Vector3(0.0f, 0.0f, offPlane));
            }
            velocity.Z = 0.0f;

            // W and S point into the screen here; with no sideways part they are no heading at all.
            if (heading is not { } h || MathF.Abs(h.X) < 1e-3f)
            {
                return null;
            }
            return new Vector3(MathF.Sign(h.X), 0.0f, 0.0f);
        }

        // Jump tuning, Mario's way. The defaults are shaped for the editor's -64 u/s^2 gravity and a 2-unit
        // character; JumpHeight is the apex a full-hold standing jump reaches from flat ground.
        public float JumpHeight { get; set; } = DefaultJumpHeight;

        /// <summary>
        /// Gravity times this while rising with the button let go: tapping gives a hop, holding the full arc. Heavier
        /// gravity rather than a cut in speed (SMB's way), so a short hop still curves instead of stopping dead.
        /// </summary>
        public float ReleasedGravityMultiplier { get; set; } = 3.0f;

        /// <summary>Gravity times this near the top of a held jump -- the moment of hang that makes a landing easy to aim.</summary>
        public float ApexGravityMultiplier { get; set; } = 0.4f;

        /// <summary>The share of the world's gravity this pawn falls by in the air (see <see cref="ScaleLocomotionToHeight"/>).</summary>
        public float GravityScale { get; set; } = DefaultGravityScale;

        /// <summary>How slow, up or down, counts as the top of the jump for <see cref="ApexGravityMultiplier"/>.</summary>
        public float ApexSpeed { get; set; } = DefaultApexSpeed;

        // Falling faster than you rose is what stops a jump feeling floaty.
        public float FallGravityMultiplier { get; set; } = 1.4f;

        /// <summary>The fastest a fall gets, so a long drop stays readable and a landing stays catchable.</summary>
        public float MaxFallSpeed { get; set; } = DefaultMaxFallSpeed;

        /// <summary>How much higher a jump from a full run goes than one from standing (0.25: a quarter higher).</summary>
        public float RunJumpBonus { get; set; } = 0.25f;

        /// <summary>
        /// Steering in the air as a share of the ground's acceleration. Momentum carries -- letting go mid-air keeps
        /// the speed you jumped with, as in Mario -- and turning round takes a moment rather than a frame.
        /// </summary>
        public float AirControl { get; set; } = 0.9f;

        /// <summary>
        /// Seconds from standstill to full speed on the ground. Expressed as a time, not an acceleration, so
        /// a smaller or larger character (whose speeds are scaled to its height) still takes as long to get
        /// going -- the feel is the same at any size.
        /// </summary>
        public float AccelerationSeconds { get; set; } = 0.2f;

        /// <summary>Seconds from full speed to a stop when the drive is released. Shorter than the run-up: stopping should feel crisp.</summary>
        public float DecelerationSeconds { get; set; } = 0.16f;

        // Grace period after walking off a ledge during which a jump still counts, and how long a jump
        // pressed just before landing is remembered. Both are the standard forgiveness windows -- input
        // that "should" have worked does.
        public float CoyoteTimeSeconds { get; set; } = 0.12f;
        public float JumpBufferSeconds { get; set; } = 0.12f;

        // 1 is a plain jump; 2 gives a double jump, and so on.
        public int MaxJumpCount { get; set; } = 1;

        public string JumpClipName { get; set; } = "jump";
        public string FallClipName { get; set; } = "fall";

        // Falling off the edge of the world is a real outcome once gravity is involved -- the editor's
        // collision floor only covers the 256-unit grid. Dropping below this teleports the pawn back
        // to RespawnPoint instead of accelerating into the void forever.
        public float FallResetHeight { get; set; } = -50.0f;
        public Vector3 RespawnPoint { get; set; }

        /// <summary>Raised after a fall below <see cref="FallResetHeight"/> has already put the pawn back at <see cref="RespawnPoint"/>.</summary>
        public event Action? FellOutOfWorld;

        /// <summary>Raised when a buffered jump actually takes off.</summary>
        public event Action? Jumped;
        /// <summary>Raised when physics ground contact resumes after being airborne.</summary>
        public event Action? Landed;

        // Ground contact is suppressed for this long right after take-off. Without it the capsule is
        // still inside the ground probe on the frame after a jump, which reads as an instant landing
        // and refills the jump budget -- infinite jumps from a held button.
        public float JumpLockoutSeconds { get; set; } = 0.1f;

        /// <summary>
        /// The highest step walked straight up, in world units; higher ones have to be jumped. Null is a share of the
        /// body's height, 0 climbs nothing.
        /// </summary>
        public float? StepHeight { get; set; }

        private const float StepShare = 0.18f;
        /// <summary>Held below this share of the speed asked for, the pawn is up against something and looks for a step.</summary>
        private const float BlockedShare = 0.6f;
        /// <summary>How far ahead a step is looked for, and how fast it is climbed: at least this, units a second.</summary>
        private const float StepLead = 0.03f;
        private const float ClimbSpeed = 2.5f;

        // Going up a step or onto a slope: its feet are off the ground under them, but it is not falling.
        private bool climbing;
        private Vector3 askedHorizontal;

        public bool IsGrounded => Body == null || isGrounded;
        public bool IsJumpHeld { get; private set; }
        public int JumpsUsed { get; private set; }

        private float coyoteTimer;
        private float jumpBufferTimer;
        private float jumpLockoutTimer;

        // In the air from a jump of our own (not a spring or a stomp), so the jump's gravity shaping applies.
        private bool inJumpArc;
        private bool isGrounded = true;
        private bool wasGrounded = true;

        // Call on the frame the jump button goes down. Buffered rather than acted on immediately, so a
        // press a few frames before landing still fires (see JumpBufferSeconds).
        public void PressJump()
        {
            IsJumpHeld = true;
            jumpBufferTimer = JumpBufferSeconds;
        }

        // Letting go is read by the air gravity (ReleasedGravityMultiplier), which cuts the rise short from here.
        public void ReleaseJump()
        {
            IsJumpHeld = false;
        }

        /// <summary>Take-off speed for a held jump to top out at <see cref="JumpHeight"/>, apex hang included.</summary>
        public float GetJumpVelocity()
        {
            return JumpVelocityFor(JumpHeight);
        }

        /// <summary>
        /// Take-off speed that tops out at <paramref name="height"/> when held: plain gravity up to
        /// <see cref="ApexSpeed"/>, then the lighter apex gravity the rest of the way.
        /// </summary>
        public float JumpVelocityFor(float height)
        {
            var gravity = OwnGravity();
            var apexGravity = gravity * Math.Clamp(ApexGravityMultiplier, 0.05f, 1.0f);
            var apexSpeed = MathF.Min(MathF.Max(ApexSpeed, 0.0f), MathF.Sqrt(2.0f * apexGravity * MathF.Max(height, 0.0f)));
            var hangHeight = apexSpeed * apexSpeed / (2.0f * apexGravity);
            float Speed(float h) => MathF.Sqrt(2.0f * gravity * MathF.Max(h - hangHeight, 0.0f) + apexSpeed * apexSpeed);

            // Stepped a frame at a time, a rise comes up about half a frame's travel short of the formula; added back
            // so the jump reaches the height it says.
            var frame = Math.Clamp((float)ManaTime.GlobalTime.DeltaTime.TotalSeconds, 1.0f / 240.0f, 1.0f / 30.0f);
            return Speed(height + Speed(height) * frame * 0.5f);
        }

        // The vertical speed after a step in the air. The simulation applies plain gravity; this adds the rest.
        private float AirborneVerticalSpeed(float verticalSpeed, float deltaSeconds)
        {
            var world = MathF.Abs(Context.Physics.Gravity.Y);
            var gravity = OwnGravity();
            var multiplier = 1.0f;
            if (inJumpArc && IsJumpHeld && MathF.Abs(verticalSpeed) < ApexSpeed)
            {
                multiplier = ApexGravityMultiplier;
            }
            else if (inJumpArc && verticalSpeed > 0.0f && !IsJumpHeld)
            {
                multiplier = ReleasedGravityMultiplier;
            }
            else if (verticalSpeed < 0.0f)
            {
                multiplier = FallGravityMultiplier;
            }

            // The simulation still adds the world's gravity after us: this is the difference to our own.
            verticalSpeed -= (gravity * multiplier - world) * deltaSeconds;
            return MathF.Max(verticalSpeed, -MathF.Max(MaxFallSpeed - world * deltaSeconds, 0.1f));
        }

        /// <summary>
        /// The upward speed that carries this pawn to <paramref name="height"/> above where it leaves the
        /// ground: v = sqrt(2 g h). What a jump uses for its own height, and what a spring pad uses for its.
        /// A world with no physics (a headless one) has no gravity to read, so the editor's is assumed.
        /// </summary>
        public float VelocityForHeight(float height)
        {
            return MathF.Sqrt(2.0f * OwnGravity() * MathF.Max(height, 0.0f));
        }

        /// <summary>The gravity this pawn falls by in the air: the world's times <see cref="GravityScale"/>.</summary>
        private float OwnGravity()
        {
            var world = Context?.Physics != null ? MathF.Abs(Context.Physics.Gravity.Y) : DefaultGravity;
            return world * MathF.Max(GravityScale, 0.01f);
        }

        private const float DefaultGravity = 64.0f;

        // Resting on the floor still leaves a sliver of gap to the probe; only more than this is closed.
        private const float GroundSnapSlop = 0.03f;

        // How quickly the way the pawn goes bends to a new heading, per second, and the turn from which it brakes instead.
        private const float SteerRate = 16.0f;
        private const float ReverseDegrees = 120.0f;

        private void StepPhysicsLocomotion(float deltaSeconds)
        {
            var body = Body!;
            if (!body.Exists || deltaSeconds <= 0.0f)
            {
                CurrentSpeed = 0.0f;
                return;
            }

            // No more time than the simulation will take this frame. A longer one, as after loading a level, made up for
            // seconds of gravity that never came and threw the pawn into the sky.
            deltaSeconds = MathF.Min(deltaSeconds, ManaPhysics.MaxFrameSeconds);

            if (body.FootPosition.Y < FallResetHeight)
            {
                TeleportTo(RespawnPoint);
                CurrentSpeed = 0.0f;
                JumpsUsed = 0;
                FellOutOfWorld?.Invoke();
                return;
            }

            body.RefreshGroundState();
            ApplyDriveTurn(deltaSeconds);

            jumpLockoutTimer = MathF.Max(jumpLockoutTimer - deltaSeconds, 0.0f);

            // The probe reaches a quarter unit below the feet, to hold a walking pawn to ground that falls away. One that
            // is falling lands when it gets there: standing as soon as the floor came in reach yanked it down the rest.
            var gap = body.GroundDistance - RestingGap(body);
            var grounded = body.IsGrounded && jumpLockoutTimer <= 0.0f && (wasGrounded || ReachesGround(body, deltaSeconds));
            climbing &= jumpLockoutTimer <= 0.0f;
            grounded |= climbing;
            isGrounded = grounded;

            if (grounded)
            {
                inJumpArc = false;
            }

            if (grounded && !wasGrounded)
            {
                JumpsUsed = 0;
                Landed?.Invoke();
            }

            coyoteTimer = grounded ? CoyoteTimeSeconds : MathF.Max(coyoteTimer - deltaSeconds, 0.0f);

            // Walking off a ledge and letting the coyote window lapse forfeits the ground jump.
            // Without this, JumpsUsed stays 0 the whole way down and MaxJumpCount == 1 still grants a
            // free mid-air jump -- which is a double jump wearing a disguise.
            if (!grounded && coyoteTimer <= 0.0f && JumpsUsed == 0)
            {
                JumpsUsed = 1;
            }

            jumpBufferTimer = MathF.Max(jumpBufferTimer - deltaSeconds, 0.0f);
            wasGrounded = grounded;

            var velocity = body.Velocity;
            var velocityBeforeInput = velocity;

            // Horizontal steering. The same heading logic as the kinematic path, but resolved against
            // the body's position, which is now the authority on where the pawn is.
            var footPosition = body.FootPosition;
            var heading = ResolveHeading(footPosition, out var distanceToDestination, out var isDriveHeading);
            if (PlaneZ.HasValue)
            {
                heading = LockToPlane(body, heading, ref velocity);
            }

            var targetSpeed = (WantsToRun ? RunSpeed : WalkSpeed) * SpeedScale * DriveStrength();
            var horizontal = new Vector3(velocity.X, 0.0f, velocity.Z);

            if (heading.HasValue)
            {
                // Arrival damping only matters on the ground; in the air the pawn is committed.
                if (distanceToDestination.HasValue && grounded)
                {
                    // Slowing in time to stop there, rather than running past and coming back.
                    var stoppingSpeed = MathF.Sqrt(1.6f * GroundDeceleration() * distanceToDestination.Value);
                    targetSpeed = MathF.Min(targetSpeed, MathF.Min(stoppingSpeed, distanceToDestination.Value / deltaSeconds));
                }

                if (grounded)
                {
                    horizontal = SteerOnGround(horizontal, heading.Value, targetSpeed, deltaSeconds);
                }
                else
                {
                    // Toward the target rather than straight to it, at the rate that would take AccelerationSeconds
                    // to reach full speed.
                    var control = Math.Clamp(AirControl, 0.0f, 1.0f);
                    horizontal = MoveTowards(horizontal, heading.Value * targetSpeed, GroundAcceleration(targetSpeed) * control * deltaSeconds);
                }
            }
            else if (grounded)
            {
                horizontal = MoveTowards(horizontal, Vector3.Zero, GroundDeceleration() * deltaSeconds);
            }

            // Outside the steering, same as the kinematic path: facing is its own decision, and a pawn
            // held against a wall still turns.
            ApplyFacing(heading, isDriveHeading, deltaSeconds);

            velocity.X = horizontal.X;
            velocity.Z = horizontal.Z;

            // Jump: a buffered press fires if we are grounded, inside the coyote window, or still have
            // an air jump left.
            var canGroundJump = grounded || coyoteTimer > 0.0f;
            if (jumpBufferTimer > 0.0f && (canGroundJump || JumpsUsed < MaxJumpCount))
            {
                // A running start carries you higher, as in Mario.
                var runShare = Math.Clamp(horizontal.Length() / MathF.Max(RunSpeed * SpeedScale, 0.01f), 0.0f, 1.0f);
                velocity.Y = JumpVelocityFor(JumpHeight * (1.0f + MathF.Max(RunJumpBonus, 0.0f) * runShare));
                inJumpArc = true;
                // The take-off step is already in the air: our own gravity, not the world's full pull.
                velocity.Y = AirborneVerticalSpeed(velocity.Y, deltaSeconds);
                JumpsUsed = canGroundJump ? 1 : JumpsUsed + 1;
                jumpBufferTimer = 0.0f;
                coyoteTimer = 0.0f;
                jumpLockoutTimer = JumpLockoutSeconds;
                isGrounded = false;
                wasGrounded = false;
                Jumped?.Invoke();
            }
            else if (grounded)
            {
                if (!heading.HasValue)
                {
                    // Counter the portion of the coming frame's gravity that lies along the ground plane.
                    // The solver still receives the normal component, so the pawn remains planted
                    // without accumulating the tiny downhill step that causes idle slope creep.
                    velocity = ComputeIdleGroundSupportVelocity(
                        Context.Physics.Gravity,
                        body.GroundNormal,
                        ManaPhysics.GravityLead(deltaSeconds));

                    // The support velocity is only the gravity counter; whatever speed is left from running
                    // is still being braked away and must not be discarded with it.
                    velocity.X += horizontal.X;
                    velocity.Y += RiseAlong(body.GroundNormal, horizontal);
                    velocity.Z += horizontal.Z;
                }
                else
                {
                    velocity.Y = RiseAlong(body.GroundNormal, horizontal);
                }

                climbing = Climb(body, heading, horizontal, velocityBeforeInput, gap, deltaSeconds, ref velocity);

                // The gap left is closed now, in one step: otherwise the pawn crept down it a frame of gravity at a
                // time, sinking into place after every landing.
                if (!climbing && gap > GroundSnapSlop && body.GroundDistance < float.MaxValue)
                {
                    velocity.Y = MathF.Min(velocity.Y, -(gap - GroundSnapSlop * 0.5f) / deltaSeconds);
                }
            }
            else
            {
                velocity.Y = AirborneVerticalSpeed(velocity.Y, deltaSeconds);
            }

            body.Velocity = velocity;
            askedHorizontal = new Vector3(velocity.X, 0.0f, velocity.Z);

            // Reported from the velocity the solver actually produced last step, not the velocity we
            // are about to request. Walking into a wall then reads as stopped -- the walk cycle stops
            // and the stride retiming stops stretching -- instead of running on the spot.
            var solvedHorizontal = new Vector3(velocityBeforeInput.X, 0.0f, velocityBeforeInput.Z);
            CurrentSpeed = solvedHorizontal.Length();
            Position = body.FootPosition;
        }

        // The ground is read under the pawn's middle, but its round end touches a step or the foot of a slope before the
        // middle is over it. Told to keep to the flat it stands on, it was pushed back down each frame and stuck there.
        // Held up like that it is lifted by as much as the ground just ahead needs, until its middle is over that ground.
        private bool Climb(ManaCharacterBody body, Vector3? heading, Vector3 horizontal, Vector3 solved, float gap, float deltaSeconds, ref Vector3 velocity)
        {
            var speed = horizontal.Length();
            if (heading == null || speed < MovingSpeedThreshold)
            {
                return false;
            }
            var asked = askedHorizontal.Length();
            var blocked = asked > MovingSpeedThreshold && Vector3.Dot(solved, askedHorizontal) < BlockedShare * asked * asked;
            if (!climbing && !blocked)
            {
                return false;
            }
            if (climbing && gap <= GroundSnapSlop && !blocked)
            {
                return false;
            }
            var ahead = body.RiseAhead(horizontal / speed, speed * deltaSeconds + StepLead, StepHeight ?? body.Height * StepShare);
            // Once on its way it goes on resting on the edge of the step until its middle is over it.
            if (ahead is not { } rise || (!climbing && rise <= 0.005f))
            {
                return false;
            }
            // Gravity is taken off the velocity before it moves the body, so it is put back here.
            var most = MathF.Max(ClimbSpeed, speed * 1.5f);
            var up = Math.Clamp(rise / deltaSeconds, -most, most);
            velocity.Y = up - Context.Physics.Gravity.Y * ManaPhysics.GravityLead(deltaSeconds);
            return true;
        }

        // On the ground a change of direction bends the way the pawn is already going, keeping its speed: easing the
        // velocity straight across to the new heading instead cuts the corner, slowing down and sliding sideways while
        // the character already faces the new way. Turning right round is a stop and a fresh start.
        private Vector3 SteerOnGround(Vector3 horizontal, Vector3 heading, float targetSpeed, float deltaSeconds)
        {
            var rate = GroundAcceleration(targetSpeed);
            var speed = horizontal.Length();
            if (speed > MovingSpeedThreshold)
            {
                var angle = WrapRadians(MathF.Atan2(heading.X, heading.Z) - MathF.Atan2(horizontal.X, horizontal.Z));
                if (MathF.Abs(angle) < ReverseDegrees.ToRadians())
                {
                    var yaw = MathF.Atan2(heading.X, heading.Z) - angle * MathF.Exp(-SteerRate * deltaSeconds);
                    horizontal = new Vector3(MathF.Sin(yaw), 0.0f, MathF.Cos(yaw)) * speed;
                    if (speed > targetSpeed)
                    {
                        rate = MathF.Max(rate, GroundDeceleration());
                    }
                }
                else
                {
                    rate = MathF.Max(rate, GroundDeceleration());
                }
            }

            return MoveTowards(horizontal, heading * targetSpeed, rate * deltaSeconds);
        }

        // The climb that keeps a horizontal velocity on the ground's own slope, so the pawn neither drives into a rise
        // and is pushed out of it nor hops down a descent.
        private static float RiseAlong(Vector3 groundNormal, Vector3 horizontal)
        {
            return -(groundNormal.X * horizontal.X + groundNormal.Z * horizontal.Z) / MathF.Max(groundNormal.Y, 0.5f);
        }

        // Whether the feet are on the ground below, or get there in this frame's fall.
        private static bool ReachesGround(ManaCharacterBody body, float deltaSeconds)
        {
            var fall = MathF.Max(-body.Velocity.Y, 0.0f) * deltaSeconds;
            return body.GroundDistance - RestingGap(body) <= GroundSnapSlop + fall;
        }

        // How far the capsule's lowest point rests above a slope: its round end touches uphill of the middle.
        private static float RestingGap(ManaCharacterBody body)
        {
            return body.Radius * (1.0f / MathF.Max(body.GroundNormal.Y, 0.5f) - 1.0f);
        }

        // How hard the player asks to move: a stick part way over walks slower. Keys, and a walk order, are all the way.
        private float DriveStrength()
        {
            var strength = new Vector2(DriveDirection.X, DriveDirection.Z).Length();
            if (strength * strength <= DirectionEpsilon)
            {
                return 1.0f;
            }
            return MathF.Min(strength, 1.0f);
        }

        private float GroundAcceleration(float targetSpeed)
        {
            return AccelerationSeconds > 0.0f ? MathF.Max(targetSpeed, WalkSpeed) / AccelerationSeconds : float.PositiveInfinity;
        }

        private float GroundDeceleration()
        {
            return DecelerationSeconds > 0.0f ? RunSpeed / DecelerationSeconds : float.PositiveInfinity;
        }

        /// <summary>Steps <paramref name="current"/> toward <paramref name="target"/> by at most <paramref name="maxDelta"/>.</summary>
        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDelta)
        {
            var toward = target - current;
            var distance = toward.Length();
            if (distance <= maxDelta || distance < 1e-6f)
            {
                return target;
            }

            return current + (toward / distance * maxDelta);
        }

        private static Vector3 ComputeIdleGroundSupportVelocity(
            Vector3 gravity,
            Vector3 groundNormal,
            float deltaSeconds)
        {
            var tangentGravity = gravity - Vector3.Dot(gravity, groundNormal) * groundNormal;
            return -tangentGravity * deltaSeconds;
        }

        private float ResolveWorldHeight()
        {
            var worldScale = MathF.Abs(Scale.Y) > 1e-6f ? MathF.Abs(Scale.Y) : 1.0f;
            return TryGetBindPoseHeight(out var bindHeight) && bindHeight > 0.0f
                ? bindHeight * worldScale
                : 2.0f;
        }

        // Returns the horizontal unit direction to travel this frame, plus how far is left when the
        // move is destination-driven (null when free-driving, which has no end point), plus whether
        // the heading came from DriveDirection rather than a click-to-move destination -- ApplyFacing
        // uses that to decide whether the heading may turn the pawn.
        private Vector3? ResolveHeading(Vector3 position, out float? distanceToDestination, out bool isDriveHeading)
        {
            distanceToDestination = null;

            var drive = new Vector3(DriveDirection.X, 0.0f, DriveDirection.Z);
            if (drive.LengthSquared() > DirectionEpsilon)
            {
                destination = null;
                isDriveHeading = true;
                return Vector3.Normalize(drive);
            }

            isDriveHeading = false;
            if (!destination.HasValue)
            {
                return null;
            }

            var toDestination = destination.Value - position;
            toDestination.Y = 0.0f;

            var distance = toDestination.Length();
            if (distance <= ArrivalRadius)
            {
                destination = null;
                return null;
            }

            distanceToDestination = distance;
            return toDestination / distance;
        }

        // Resolves where the pawn looks, after the move so it can face where it actually went. An
        // explicit DesiredFacingDirection wins; failing that, only a click-to-move heading turns the
        // pawn -- a drive heading leaves facing alone (see DesiredFacingDirection).
        private void ApplyFacing(Vector3? moveHeading, bool headingIsDrive, float deltaSeconds)
        {
            if (DesiredFacingDirection is { } desired)
            {
                var flattened = new Vector3(desired.X, 0.0f, desired.Z);
                if (flattened.LengthSquared() > DirectionEpsilon)
                {
                    if (DesiredFacingIsInstant)
                    {
                        Rotation = new Vector3(Rotation.X, GetFacingYawFor(flattened), Rotation.Z);
                    }
                    else
                    {
                        TurnToward(flattened, deltaSeconds);
                    }

                    return;
                }
            }

            if (moveHeading.HasValue && !headingIsDrive)
            {
                TurnToward(moveHeading.Value, deltaSeconds);
            }
        }

        // A Y-rotation of theta maps the model's local +Z onto (sin theta, 0, cos theta), so this is
        // the yaw that points the model's own forward axis along the heading.
        private float GetFacingYawFor(Vector3 heading)
        {
            return WrapRadians(MathF.Atan2(heading.X, heading.Z) + FacingOffsetDegrees.ToRadians());
        }

        private void TurnToward(Vector3 heading, float deltaSeconds)
        {
            var currentYaw = Rotation.Y;
            var difference = WrapRadians(GetFacingYawFor(heading) - currentYaw);
            var maxTurn = TurnDegreesPerSecond.ToRadians() * deltaSeconds;
            var appliedTurn = Math.Clamp(difference, -maxTurn, maxTurn);
            if (TurnEaseDegrees > 0.0f && MathF.Abs(difference) > TurnSettleRadians)
            {
                var share = 1.0f - MathF.Exp(-TurnDegreesPerSecond / TurnEaseDegrees * deltaSeconds);
                appliedTurn = Math.Clamp(difference * share, -maxTurn, maxTurn);
            }

            Rotation = new Vector3(Rotation.X, WrapRadians(currentYaw + appliedTurn), Rotation.Z);
        }

        // Turning in place, from DriveTurnInput. Negated because increasing Rotation.Y sweeps
        // FacingDirection from +Z toward +X, which is this rig's left, not its right -- so a
        // positive (turn right) input has to subtract.
        private void ApplyDriveTurn(float deltaSeconds)
        {
            if (MathF.Abs(DriveTurnInput) <= DirectionEpsilon)
            {
                return;
            }

            // A held key is an aim, so slower than turning to walk somewhere.
            var turn = -Math.Clamp(DriveTurnInput, -1.0f, 1.0f) * TurnDegreesPerSecond.ToRadians() * 0.6f * deltaSeconds;
            Rotation = new Vector3(Rotation.X, WrapRadians(Rotation.Y + turn), Rotation.Z);
        }

        private static float WrapRadians(float radians)
        {
            var wrapped = MathF.IEEERemainder(radians, MathF.Tau);
            return float.IsNaN(wrapped) ? 0.0f : wrapped;
        }

        // Airborne beats everything else: a character mid-jump should not be running on the spot. The
        // rise/fall split is what makes a jump read as an arc rather than one held pose.
        private string ResolveLocomotionClipName()
        {
            // IsGrounded rather than Body.IsGrounded: the jump lockout has to count as airborne here
            // too, or the take-off frame flashes the idle pose.
            if (Body != null && !IsGrounded)
            {
                var airborneClip = Body.Velocity.Y > 0.0f ? JumpClipName : FallClipName;

                // Not every rig has airborne clips -- the Kenney blocky characters ship walk and
                // sprint but no jump or fall. Idle is the least wrong stand-in; without this the
                // previous clip stays resident and the character runs on the spot in mid-air.
                if (Animation.HasClip(airborneClip))
                {
                    return airborneClip;
                }

                return IdleClipName;
            }

            if (!IsMoving)
            {
                return IdleClipName;
            }

            return WantsToRun ? RunClipName : WalkClipName;
        }

        /// <summary>
        /// A clip to play instead of the walk/run/jump the pawn picks for itself -- for a game mode that moves the pawn
        /// itself (a runner's slide, its crash). Null hands the choice back.
        /// </summary>
        public string? AnimationOverride { get; set; }

        /// <summary>Whether <see cref="AnimationOverride"/> loops; a crash plays once.</summary>
        public bool AnimationOverrideLoops { get; set; } = true;

        // ---- Tuning: the gait ----
        /// <summary>How quickly the legs follow a change of speed, seconds: a stop eases them home rather than freezing them.</summary>
        private const float GaitEaseSeconds = 0.06f;
        /// <summary>How much of the run's widest stride a rig with no jump clip holds in the air, going up and coming down.</summary>
        private const float LeapUp = 0.7f;
        private const float LeapDown = 0.45f;

        /// <summary>
        /// Poses the character for how it is really moving: standing, walking and running blended by speed on one shared
        /// step, so it sets off, speeds up and stops without a clip starting over, and slow steps are short ones. False
        /// when something else picks the clip (an override, a rig without these clips or with its own jump).
        /// </summary>
        private bool StepGait(float deltaSeconds)
        {
            var idle = Animation.FindClip(IdleClipName);
            var walk = Animation.FindClip(WalkClipName);
            var airborne = Body != null && !IsGrounded;
            if (AnimationOverride != null || !MatchAnimationToSpeed || idle == null || walk == null
                || walk.DurationSeconds <= 0.0 || WalkSpeed <= 0.0f
                || (airborne && (Animation.HasClip(JumpClipName) || Animation.HasClip(FallClipName))))
            {
                if (gait != Gait.None)
                {
                    // Whatever plays next is a change of clip, even the one last shown.
                    gait = Gait.None;
                    activeLocomotionClip = null;
                }
                return false;
            }

            var run = Animation.FindClip(RunClipName) ?? walk;
            var next = Gait.Ground;
            if (airborne)
            {
                next = Gait.Air;
            }
            if (next != gait)
            {
                Animation.BeginCrossFade();
                gait = next;
                Animation.Looping = true;
            }

            idleSeconds += deltaSeconds;
            if (idle.DurationSeconds > 0.0)
            {
                idleSeconds %= idle.DurationSeconds;
            }

            if (airborne)
            {
                // The legs caught at full stretch, less so on the way down; the run picks the step up from there on landing.
                stridePhase = runWidestPhase;
                stridingSpeed = CurrentSpeed;
                var rising = Math.Clamp(0.5f + 0.5f * Body!.Velocity.Y / MathF.Max(GetJumpVelocity(), 0.01f), 0.0f, 1.0f);
                var leap = LeapDown + (LeapUp - LeapDown) * rising;
                Show(idle, idleSeconds, run, stridePhase * run.DurationSeconds, leap, 1.0f, 0.0f);
                return true;
            }

            stridingSpeed += (CurrentSpeed - stridingSpeed) * (1.0f - MathF.Exp(-deltaSeconds / GaitEaseSeconds));
            if (stridingSpeed < MovingSpeedThreshold && !IsMoving)
            {
                stridingSpeed = 0.0f;
                stridePhase = 0.0f;
            }

            // The share of a full stride, and how far from the walk to the run. Short steps at a slow pace keep the legs
            // stepping rather than wading; the square root splits the change between the step's length and its rate.
            var stride = MathF.Sqrt(Math.Clamp(stridingSpeed / WalkSpeed, 0.0f, 1.0f));
            var running = 0.0f;
            if (RunSpeed > WalkSpeed)
            {
                running = Math.Clamp((stridingSpeed - WalkSpeed) / (RunSpeed - WalkSpeed), 0.0f, 1.0f);
            }

            // The ground a foot covers in one cycle while it is down, at this blend.
            var walkCycle = ClipSpeed(WalkClipName, WalkSpeed) * (float)walk.DurationSeconds;
            var runCycle = ClipSpeed(RunClipName, RunSpeed) * (float)run.DurationSeconds;
            var cycle = (walkCycle + (runCycle - walkCycle) * running) * stride;
            var cadence = 0.0f;
            if (cycle > 1e-4f)
            {
                cadence = MathF.Min(stridingSpeed / cycle, MaxPlaybackSpeed / (float)walk.DurationSeconds);
            }
            stridePhase += cadence * deltaSeconds;
            stridePhase -= MathF.Floor(stridePhase);

            var walkTime = stridePhase * walk.DurationSeconds;
            if (running > 0.0f)
            {
                Show(walk, walkTime, run, stridePhase * run.DurationSeconds, running,
                    cadence * (float)walk.DurationSeconds, cadence * (float)run.DurationSeconds);
            }
            else
            {
                Show(idle, idleSeconds, walk, walkTime, stride, 1.0f, cadence * (float)walk.DurationSeconds);
            }
            return true;
        }

        // The clip with the larger share is the active one, with its rate: what an inspector or a remote copy is told.
        private void Show(ManaAnimationClip first, double firstTime, ManaAnimationClip second, double secondTime, float weight,
            float firstRate, float secondRate)
        {
            if (weight > 0.5f)
            {
                (first, firstTime, firstRate, second, secondTime) = (second, secondTime, secondRate, first, firstTime);
                weight = 1.0f - weight;
            }
            Animation.Mix(first, firstTime, second, secondTime, weight);
            Animation.PlaybackSpeed = firstRate;
            ownsPlaybackSpeed = true;
            activeLocomotionClip = first.Name;
        }

        private float ClipSpeed(string clipName, float unmeasured)
        {
            if (clipReferenceSpeeds.TryGetValue(clipName, out var measured) && measured > 0.0f)
            {
                return measured;
            }
            return unmeasured;
        }

        private void SyncLocomotionClip()
        {
            if (AnimationOverride is { } overridden)
            {
                if (!string.Equals(overridden, activeLocomotionClip, StringComparison.Ordinal) && Animation.Play(overridden))
                {
                    Animation.Looping = AnimationOverrideLoops;
                    activeLocomotionClip = overridden;
                }
                return;
            }

            var desiredClip = ResolveLocomotionClipName();

            if (string.Equals(desiredClip, activeLocomotionClip, StringComparison.Ordinal))
            {
                return;
            }

            // Jump and fall are one-shots -- looping them restarts the take-off pose mid-arc, which
            // reads as a stutter. Everything else is a cycle.
            var isAirborneClip =
                string.Equals(desiredClip, JumpClipName, StringComparison.Ordinal) ||
                string.Equals(desiredClip, FallClipName, StringComparison.Ordinal);

            // Only remember the clip if the rig actually has it, so a rig missing "sprint" keeps
            // retrying against "walk" rather than latching onto a name that never resolved.
            if (Animation.Play(desiredClip))
            {
                Animation.Looping = !isAirborneClip;
                activeLocomotionClip = desiredClip;
            }
        }

        // The anti-slide step: play the clip at the rate its stride implies for the speed we are
        // actually travelling. A clip authored for 2.7 u/s played at 1.0x while the pawn moves at
        // 5 u/s is exactly what foot sliding looks like.
        private void SyncAnimationPlaybackRate()
        {
            if (!MatchAnimationToSpeed)
            {
                // Only reset a rate this pawn set itself. Turning the match off has to undo it --
                // otherwise the clip stays stuck at whatever multiple was in force at the time -- but
                // a PlaybackSpeed the caller set by hand is not ours to clobber.
                if (ownsPlaybackSpeed)
                {
                    Animation.PlaybackSpeed = 1.0f;
                    ownsPlaybackSpeed = false;
                }

                return;
            }

            if (!IsMoving || activeLocomotionClip == null ||
                !clipReferenceSpeeds.TryGetValue(activeLocomotionClip, out var referenceSpeed) ||
                referenceSpeed <= 0.0f)
            {
                if (ownsPlaybackSpeed)
                {
                    Animation.PlaybackSpeed = 1.0f;
                    ownsPlaybackSpeed = false;
                }

                return;
            }

            Animation.PlaybackSpeed = Math.Clamp(CurrentSpeed / referenceSpeed, MinPlaybackSpeed, MaxPlaybackSpeed);
            ownsPlaybackSpeed = true;
        }
    }
}
