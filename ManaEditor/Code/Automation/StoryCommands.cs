using Mana;
using Mana.Code;
using Mana.Code.Automation;
using Mana.Code.Components;
using Mana.Code.Models;
using Mana.Code.Nodes;
using ManaEditor.Code.Assets;

namespace ManaEditor.Code.Automation
{
    /// <summary>
    /// The command-file commands that stage a story (Tools/Stories): <c>place</c> props, characters and prefabs,
    /// <c>animate</c> them, <c>walk</c> them somewhere, <c>face</c> them toward a point, <c>remove</c> them, and hold a
    /// <c>title</c> card in front of the camera. Everything they make lives in a "Story" scene of its own, marked
    /// editor-transient, so no level ever saves it.
    /// </summary>
    public static class StoryCommands
    {
        public const string SceneName = "Story";

        /// <summary>Walking pace when a walk names no frames: an unhurried 1.4 m/s at 30 frames a second.</summary>
        public const float WalkSpeed = 1.4f;
        private const int TurnFrames = 8;
        private const int IdleGrace = 4;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ManaSceneNode, System.Runtime.CompilerServices.StrongBox<int>> WalkGenerations = new();

        // Counts each actor's walks, so a walk's end can tell whether a later one has taken over.
        private static int WalkGeneration(ManaSceneNode node, bool next)
        {
            var box = WalkGenerations.GetOrCreateValue(node);
            if (next)
            {
                box.Value++;
            }
            return box.Value;
        }

        public static void Register(ManaCommandRunner runner)
        {
            var context = runner.Context;

            runner.Register("place", command =>
            {
                var name = RequireName(command, "place");
                var asset = ManaCommandRunner.RequirePath(command);
                if (runner.FindNode(name) is { } existing)
                {
                    Remove(existing);
                }
                var placed = Place(context, StoryScene(context), asset, name, command)
                    ?? throw new InvalidDataException($"place: '{asset}' could not be loaded.");
                ManaCore.Diagnostics.ManaLog.WriteDiagnostic($"Command file: placed {name} ({asset}) at {placed.Position}.");
            });

            runner.Register("animate", command =>
            {
                var node = RequireStoryNode(runner, command, "animate");
                var clip = command.Clip ?? throw new InvalidDataException("animate: needs a clip.");
                if (!Play(node, clip, command.Loop ?? true, command.Speed ?? 1.0f))
                {
                    throw new InvalidDataException($"animate: {node.Name} has no clip '{clip}' (it has {string.Join(", ", ClipNames(node))}).");
                }
            });

            runner.Register("talk", command =>
            {
                var actor = RequireStoryNode(runner, command, "talk");
                if (command.Poses is not { Length: > 0 } poses)
                {
                    throw new InvalidDataException("talk: needs at least one face pose.");
                }
                // A story folds nod and tilt into the head's move, so a face track never fights a pose for the head.
                var rig = new ManaFaceRig(actor, poses.Any(pose => pose.Nod != 0 || pose.Tilt != 0));
                rig.Apply(poses[0]);
                var frame = 0;
                runner.AddLinearGlide(_ =>
                {
                    frame++;
                    if (frame < poses.Length)
                    {
                        rig.Apply(poses[frame]);
                    }
                    else
                    {
                        rig.Apply(default);
                    }
                }, poses.Length, false);
            });

            runner.Register("move", command =>
            {
                var actor = RequireStoryNode(runner, command, "move");
                if (command.Motion is not { Count: > 0 } motion)
                {
                    throw new InvalidDataException("move: needs motion keyed by part.");
                }
                var tracks = new List<(ManaSceneNode Node, Vector3 Position, Vector3 Rotation, Vector3 Scale, float[][] Frames)>();
                var frames = 0;
                foreach (var (part, track) in motion)
                {
                    var node = actor;
                    if (part.Length > 0)
                    {
                        node = FindPart(actor, part, "move");
                    }
                    tracks.Add((node, node.Position, node.Rotation, node.Scale, track));
                    frames = Math.Max(frames, track.Length);
                }
                var frame = 0;
                void Apply()
                {
                    foreach (var (node, position, rotation, scale, track) in tracks)
                    {
                        if (track.Length == 0)
                        {
                            continue;
                        }
                        // Past its end a track holds its last pose, so a character left lying down stays down.
                        var key = track[Math.Min(frame, track.Length - 1)];
                        node.Position = position + new Vector3(key[0], key[1], key[2]);
                        node.Rotation = rotation + new Vector3(key[3], key[4], key[5]) * (MathF.PI / 180.0f);
                        // A seventh number is its size, a share of the size it was placed at: 0 to 1 to pop in.
                        if (key.Length > 6)
                        {
                            node.Scale = scale * MathF.Max(key[6], 0.001f);
                        }
                    }
                }
                Apply();
                runner.AddLinearGlide(_ =>
                {
                    frame++;
                    Apply();
                }, Math.Max(1, frames), false);
            });

            runner.Register("attach", command =>
            {
                var prop = RequireStoryNode(runner, command, "attach");
                var holder = runner.FindNode(command.Parent ?? "")
                    ?? throw new InvalidDataException($"attach: nothing named '{command.Parent}' to hold {prop.Name}.");
                var part = holder;
                if (!string.IsNullOrEmpty(command.Part))
                {
                    part = FindPart(holder, command.Part, "attach");
                }
                var offset = Vector3.Zero;
                if (command.Position is { Length: 3 } p)
                {
                    offset = new Vector3(p[0], p[1], p[2]);
                }
                var turn = Vector3.Zero;
                if (command.Rotation is { Length: 3 } r)
                {
                    turn = new Vector3(r[0], r[1], r[2]);
                }
                prop.Components.RemoveAll(component => component is StoryAttachmentComponent);
                var attachment = new StoryAttachmentComponent(prop, holder, part, offset, turn, command.Upright ?? false);
                prop.Components.Add(attachment);
                attachment.UpdateComponent();
            });

            // The prop stays where it was let go.
            runner.Register("detach", command =>
            {
                RequireStoryNode(runner, command, "detach").Components.RemoveAll(component => component is StoryAttachmentComponent);
            });

            // Turns the set's own light down (a night) or back up: the sky's ambient, the fill lights and the soft glow shapes
            // carry as flat fill (under 1 -- screens, stars and bulbs glow brighter and stay lit), as shares of what the
            // level had when the story first touched it.
            ManaScene? litLevel = null;
            var authoredIbl = 0.0f;
            var authoredFill = 0.0f;
            var authoredGlow = new Dictionary<object, double>(ReferenceEqualityComparer.Instance);
            runner.Register("stage_light", command =>
            {
                var share = Math.Clamp(command.Value ?? 1.0f, 0.0f, 4.0f);
                var settings = context.World.IrradianceSettings;
                ManaScene[] levels;
                lock (context.World.SceneLock)
                {
                    levels = context.World.Scenes.ToArray();
                }
                var level = levels.FirstOrDefault(scene => scene.LevelPath != null);
                if (!ReferenceEquals(level, litLevel))
                {
                    litLevel = level;
                    authoredIbl = settings.IblIntensity;
                    authoredFill = settings.LightIntensity;
                    authoredGlow.Clear();
                }
                settings.IblIntensity = authoredIbl * share;
                settings.LightIntensity = authoredFill * share;
                foreach (var renderer in levels.SelectMany(scene => scene.Children).SelectMany(Walk)
                    .SelectMany(node => node.Components).OfType<MeshRendererComponent>())
                {
                    var material = renderer.Material;
                    if (!authoredGlow.TryGetValue(material, out var glow))
                    {
                        glow = material.EmissionStrength;
                        authoredGlow[material] = glow;
                    }
                    if (glow < 1.0)
                    {
                        material.EmissionStrength = glow * share;
                    }
                }
            });

            runner.Register("camera_track", command =>
            {
                if (command.Motion is not { } motion || !motion.TryGetValue("camera", out var track) || track.Length == 0)
                {
                    throw new InvalidDataException("camera_track: needs motion.camera, one [x, y, z, tx, ty, tz, fov] a frame.");
                }
                var camera = context.World.MainCamera;
                var frame = 0;
                void Apply()
                {
                    var key = track[Math.Min(frame, track.Length - 1)];
                    camera.Owner.Position = new Vector3(key[0], key[1], key[2]);
                    ManaCommandRunner.LookAt(camera.Owner, new Vector3(key[3], key[4], key[5]));
                    if (key.Length > 6)
                    {
                        camera.FieldOfViewDegrees = Math.Clamp(key[6], 1.0f, 150.0f);
                    }
                }
                Apply();
                runner.AddLinearGlide(_ =>
                {
                    frame++;
                    Apply();
                }, Math.Max(1, track.Length - 1), false);
            });

            // A caption or card over the picture (StoryOverlay): path a picture, position its [width, height], size the
            // story's frame, motion.overlay one [centre x, centre y, scale, opacity] a frame (frame pixels). Name "*"
            // with visible false clears them all.
            runner.Register("overlay", command =>
            {
                var overlay = StoryOverlay.For(context);
                if (command.Visible == false)
                {
                    if (command.Name == "*")
                    {
                        overlay.Clear();
                    }
                    else
                    {
                        overlay.Remove(RequireName(command, "overlay"));
                    }
                    return;
                }
                var name = RequireName(command, "overlay");
                var picture = ManaCommandRunner.RequirePath(command);
                if (command.Position is not { Length: >= 2 } size || command.Size is not { Length: >= 2 } frame)
                {
                    throw new InvalidDataException("overlay: needs position [width, height] and size [frame width, frame height].");
                }
                if (command.Motion is not { } motion || !motion.TryGetValue("overlay", out var track) || track.Length == 0)
                {
                    throw new InvalidDataException("overlay: needs motion.overlay, one [x, y, scale, opacity] a frame.");
                }
                overlay.Show(name, picture, new System.Numerics.Vector2(size[0], size[1]), new System.Numerics.Vector2(frame[0], frame[1]));
                var step = 0;
                void Apply()
                {
                    var key = track[Math.Min(step, track.Length - 1)];
                    overlay.Place(name, key[0], key[1], Channel(key, 2), Channel(key, 3));
                }
                Apply();
                if (track.Length > 1)
                {
                    runner.AddLinearGlide(_ =>
                    {
                        step++;
                        Apply();
                    }, track.Length - 1, false);
                }
            });

            // A point light on the stage: a lamp's glow, a phone screen lighting a face (attach it to the phone).
            runner.Register("light", command =>
            {
                var name = RequireName(command, "light");
                if (runner.FindNode(name) is { } existing)
                {
                    Remove(existing);
                }
                var at = Vector3.Zero;
                if (command.Position is { Length: 3 } p)
                {
                    at = new Vector3(p[0], p[1], p[2]);
                }
                var node = new ManaSceneNode(context, Matrix4x4.Identity) { Name = name, IsEditorTransient = true, Position = at };
                var light = new ManaLightSourceComponent(node)
                {
                    Intensity = command.Value ?? 1.0f,
                    Range = command.Radius ?? 6.0f,
                    CastsShadows = command.Shadows ?? false,
                };
                if (command.Color is { Length: >= 3 } c)
                {
                    light.Color = new Vector4(c[0], c[1], c[2], 1.0f);
                }
                node.Components.Add(light);
                var stage = StoryScene(context);
                lock (context.World.SceneLock)
                {
                    stage.Children.Add(node);
                }
            });

            runner.Register("show", command => Show(runner, command, true));
            runner.Register("hide", command => Show(runner, command, false));

            runner.Register("walk", (command, _) =>
            {
                var node = RequireStoryNode(runner, command, "walk");
                if (command.Position is not { Length: 3 } spot)
                {
                    throw new InvalidDataException("walk: needs a position to walk to.");
                }
                var from = node.Position;
                var to = new Vector3(spot[0], spot[1], spot[2]);
                var frames = command.Frames;
                if (frames <= 0)
                {
                    frames = Math.Max(1, (int)MathF.Round(Vector3.Distance(from, to) / WalkSpeed * 30.0f));
                }
                // Turn the short way over a few frames (a half turn in TurnFrames): snapped, chained zig-zag runs flicker.
                var fromYaw = node.Rotation.Y;
                var turn = MathF.IEEERemainder(YawToward(from, to, fromYaw) - fromYaw, MathF.Tau);
                var turnFrames = Math.Clamp((int)MathF.Round(MathF.Abs(turn) / MathF.PI * TurnFrames), 1, frames);
                var walk = WalkGeneration(node, next: true);
                Play(node, command.Clip ?? "walk", true, command.Speed ?? 1.0f);
                var step = 0;
                runner.AddLinearGlide(share =>
                {
                    node.Position = Vector3.Lerp(from, to, share);
                    step++;
                    var turned = Math.Min(1.0f, step / (float)turnFrames);
                    node.Rotation = node.Rotation with { Y = fromYaw + turn * turned * turned * (3.0f - 2.0f * turned) };
                    if (share >= 1.0f)
                    {
                        // Stand at ease only if no walk picks the actor up meanwhile, or chained runs pop to idle between.
                        runner.AddGlide(after =>
                        {
                            if (after >= 1.0f && WalkGeneration(node, next: false) == walk)
                            {
                                Play(node, "idle", true, 1.0f);
                            }
                        }, IdleGrace, false);
                    }
                }, frames, !command.Background);
                if (command.Background)
                {
                    return ManaCommandFlow.Next;
                }
                return ManaCommandFlow.Pause;
            });

            runner.Register("face", (command, _) =>
            {
                var node = RequireStoryNode(runner, command, "face");
                if (command.Target is not { Length: 3 } point)
                {
                    throw new InvalidDataException("face: needs a target point.");
                }
                var fromYaw = node.Rotation.Y;
                var toYaw = YawToward(node.Position, new Vector3(point[0], point[1], point[2]), fromYaw);
                // The short way round.
                var turn = MathF.IEEERemainder(toYaw - fromYaw, MathF.Tau);
                if (command.Frames <= 0)
                {
                    node.Rotation = node.Rotation with { Y = fromYaw + turn };
                    return ManaCommandFlow.Next;
                }
                runner.AddGlide(eased => node.Rotation = node.Rotation with { Y = fromYaw + turn * eased }, command.Frames, !command.Background);
                if (command.Background)
                {
                    return ManaCommandFlow.Next;
                }
                return ManaCommandFlow.Pause;
            });

            runner.Register("remove", command =>
            {
                // "*" clears the whole stage -- a story does before each new set.
                if (command.Name == "*")
                {
                    var scene = FindStoryScene(context);
                    if (scene != null)
                    {
                        foreach (var child in scene.Children.ToList())
                        {
                            Remove(child);
                        }
                    }
                    return;
                }
                Remove(RequireStoryNode(runner, command, "remove"));
            });

            runner.Register("title", command =>
            {
                var name = command.Name ?? "Title";
                if (runner.FindNode(name) is { } existing)
                {
                    Remove(existing);
                }
                if (command.Visible == false)
                {
                    return;
                }
                var picture = ManaCommandRunner.RequirePath(command);
                var size = ManaCore.Imaging.ManaImageCodec.Size(global::Mana.ManaSpritePictures.Resolve(picture) ?? picture)
                    ?? throw new InvalidDataException($"title: '{picture}' is not a picture.");
                var node = new ManaSceneNode(context, Matrix4x4.Identity) { Name = name, IsEditorTransient = true };
                var sprite = new ManaSpriteComponent(node) { Texture = picture, Pivot = new Vector2(0.5f, 0.5f), Unlit = true };
                node.Components.Add(sprite);
                var screen = Vector2.Zero;
                if (command.Position is { Length: >= 2 } at)
                {
                    screen = new Vector2(at[0], at[1]);
                }
                node.Components.Add(new StoryTitleComponent(node, sprite, size.Height, command.Scale ?? 0.12f, screen));
                var stage = StoryScene(context);
                lock (context.World.SceneLock)
                {
                    stage.Children.Add(node);
                }
            });
        }

        private static ManaSceneNode FindPart(ManaSceneNode actor, string part, string type)
        {
            return Walk(actor).FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"{type}: {actor.Name} has no part named '{part}'.");
        }

        private static void Show(ManaCommandRunner runner, ManaCommand command, bool shown)
        {
            var type = "hide";
            if (shown)
            {
                type = "show";
            }
            var node = RequireStoryNode(runner, command, type);
            foreach (var renderer in Walk(node).SelectMany(part => part.Components).OfType<MeshRendererComponent>())
            {
                renderer.IsVisible = shown;
            }
            // Lights go on and off with what they belong to (hide a lamp's glow, show it to switch on).
            foreach (var light in Walk(node).SelectMany(part => part.Components).OfType<ManaLightSourceComponent>())
            {
                light.Enabled = shown;
            }
            if (string.IsNullOrEmpty(command.Effect))
            {
                return;
            }
            // The effect plays from a still anchor where the node stands, so it carries on after a hide.
            var at = StoryAttachmentComponent.WorldOf(node).Translation;
            if (command.Position is { Length: 3 } p)
            {
                at += new Vector3(p[0], p[1], p[2]);
            }
            var anchor = new ManaSceneNode(runner.Context, Matrix4x4.Identity) { Name = $"{node.Name} effect", IsEditorTransient = true, Position = at };
            var stage = StoryScene(runner.Context);
            lock (runner.Context.World.SceneLock)
            {
                stage.Children.Add(anchor);
            }
            ManaPixelFxSpawner.Spawn(anchor, command.Effect, Vector3.Zero, scale: command.Scale ?? 1.0f);
        }

        /// <summary>The scene the story's things go in, made the first time (and again after a level change took it).</summary>
        public static ManaScene StoryScene(ManaContext context)
        {
            if (FindStoryScene(context) is { } found)
            {
                return found;
            }
            var scene = new ManaScene(context) { Name = SceneName };
            lock (context.World.SceneLock)
            {
                context.World.Scenes.Add(scene);
            }
            return scene;
        }

        private static ManaScene? FindStoryScene(ManaContext context)
        {
            lock (context.World.SceneLock)
            {
                return context.World.Scenes.FirstOrDefault(scene => scene.Name == SceneName && scene.LevelPath == null);
            }
        }

        /// <summary>A model (a repo or <c>zip:</c> path) or a prefab (<c>.manaprefab</c>, a content path), placed by the command.</summary>
        public static ManaSceneNode? Place(ManaContext context, ManaScene scene, string asset, string name, ManaCommand command)
        {
            var position = Vector3.Zero;
            if (command.Position is { Length: 3 } p)
            {
                position = new Vector3(p[0], p[1], p[2]);
            }
            var yaw = (command.Yaw ?? 0.0f) * MathF.PI / 180.0f;
            var scale = command.Scale ?? 1.0f;

            ManaSceneNode? node;
            if (asset.EndsWith(".manaprefab", StringComparison.OrdinalIgnoreCase))
            {
                var placement = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(position);
                node = ManaPrefabs.Spawn(context, scene, asset, placement, name);
            }
            else
            {
                node = ManaMeshAssetLoader.For(context.World).Load(asset, scene);
                node.Name = name;
                node.Position = position;
                node.Rotation = new Vector3(0.0f, yaw, 0.0f);
                node.Scale = new Vector3(scale);
                node.UpdateTransform();
            }
            if (node == null)
            {
                return null;
            }
            foreach (var part in Walk(node))
            {
                part.IsEditorTransient = true;
            }
            // A character stands at ease until told otherwise, rather than in its T-pose.
            Play(node, "idle", true, 1.0f);
            return node;
        }

        /// <summary>Plays a clip on whatever animates beneath the node; false when nothing there has that clip.</summary>
        public static bool Play(ManaSceneNode node, string clip, bool loop, float speed)
        {
            var animation = Animation(node);
            if (animation == null || !animation.HasClip(clip))
            {
                return false;
            }
            animation.Looping = loop;
            animation.PlaybackSpeed = speed;
            animation.IsPlaying = true;
            return animation.Play(clip, restart: false);
        }

        public static IEnumerable<string> ClipNames(ManaSceneNode node) =>
            Animation(node)?.Clips.Select(clip => clip.Name) ?? [];

        private static ManaSkeletalAnimationComponent? Animation(ManaSceneNode node) =>
            Walk(node).SelectMany(part => part.Components).OfType<ManaSkeletalAnimationComponent>().FirstOrDefault();

        /// <summary>The yaw that turns a model facing +Z (as Kenney's are) from <paramref name="from"/> toward a point.</summary>
        public static float YawToward(Vector3 from, Vector3 to, float otherwise)
        {
            var direction = to - from;
            if (direction.X * direction.X + direction.Z * direction.Z < 1e-6f)
            {
                return otherwise;
            }
            return MathF.Atan2(direction.X, direction.Z);
        }

        private static void TurnToward(ManaSceneNode node, Vector3 point)
        {
            node.Rotation = node.Rotation with { Y = YawToward(node.Position, point, node.Rotation.Y) };
        }

        // Despawn ends scripts, frees colliders and sounds, and detaches -- right for a model as for a prefab.
        private static void Remove(ManaSceneNode node) => ManaPrefabs.Despawn(node);

        // A key's channel, 1 when the row leaves it out.
        private static float Channel(float[] key, int index)
        {
            if (key.Length > index)
            {
                return key[index];
            }
            return 1f;
        }

        private static string RequireName(ManaCommand command, string type)
        {
            if (string.IsNullOrWhiteSpace(command.Name))
            {
                throw new InvalidDataException($"{type}: needs a name.");
            }
            return command.Name;
        }

        private static ManaSceneNode RequireStoryNode(ManaCommandRunner runner, ManaCommand command, string type)
        {
            return runner.FindNode(RequireName(command, type))
                ?? throw new InvalidDataException($"{type}: nothing named '{command.Name}' (place it first).");
        }

        private static IEnumerable<ManaSceneNode> Walk(ManaSceneNode node)
        {
            yield return node;
            foreach (var child in node.Children)
            {
                foreach (var below in Walk(child))
                {
                    yield return below;
                }
            }
        }
    }

    /// <summary>
    /// Carries a story prop on part of another story node -- a glass in a hand -- reading the parts' poses afresh each
    /// frame, so it never lags a limb a move just set. Upright props turn only with the holder's heading.
    /// </summary>
    public sealed class StoryAttachmentComponent : ManaComponent
    {
        private readonly ManaSceneNode _holder;
        private readonly ManaSceneNode _part;
        private readonly Vector3 _offset;
        private readonly Vector3 _turn;
        private readonly bool _upright;

        public StoryAttachmentComponent(ManaSceneNode owner, ManaSceneNode holder, ManaSceneNode part, Vector3 offset, Vector3 turn, bool upright)
            : base(owner)
        {
            Name = "Story Attachment";
            _holder = holder;
            _part = part;
            _offset = offset;
            _turn = turn;
            _upright = upright;
        }

        public override bool UpdatesBeforeNodeTransform => true;

        public override void UpdateComponent()
        {
            var part = WorldOf(_part);
            if (_upright)
            {
                Owner.Position = Vector3.Transform(_offset, part);
                Owner.Rotation = new Vector3(_turn.X, WorldOf(_holder).Yaw() + _turn.Y, _turn.Z);
                return;
            }
            var local = Matrix4x4.CreateFromYawPitchRoll(_turn.Y, _turn.X, _turn.Z) * Matrix4x4.CreateTranslation(_offset);
            Matrix4x4.Decompose(local * part, out _, out var rotation, out var position);
            Owner.Position = position;
            Owner.Rotation = rotation.ToEuler();
        }

        /// <summary>A node's world matrix built from its and its parents' position, rotation and scale as they stand now.</summary>
        public static Matrix4x4 WorldOf(ManaSceneNode node)
        {
            var world = Matrix4x4.Identity;
            for (var at = node; at != null; at = at.Parent)
            {
                world *= Matrix4x4.CreateScale(at.Scale) * Matrix4x4.CreateFromYawPitchRoll(at.Rotation.Y, at.Rotation.X, at.Rotation.Z)
                    * Matrix4x4.CreateTranslation(at.Position);
            }
            return world;
        }
    }

    internal static class StoryMatrixExtensions
    {
        /// <summary>The heading of a matrix's forward (+Z) axis about world up.</summary>
        public static float Yaw(this Matrix4x4 m) => MathF.Atan2(m.M31, m.M33);
    }

    /// <summary>
    /// Keeps a title card just in front of the camera, facing it, at a fixed place and height on screen -- drawn in the
    /// scene (so the retro filter pixelates it with everything else), not over it like the HUD.
    /// </summary>
    public sealed class StoryTitleComponent : ManaComponent
    {
        private readonly ManaSpriteComponent _sprite;
        private readonly int _pictureHeight;
        private readonly float _screenHeight;
        private readonly Vector2 _screen;

        public StoryTitleComponent(ManaSceneNode owner, ManaSpriteComponent sprite, int pictureHeight, float screenHeight, Vector2 screen)
            : base(owner)
        {
            Name = "Story Title";
            _sprite = sprite;
            _pictureHeight = Math.Max(1, pictureHeight);
            _screenHeight = Math.Clamp(screenHeight, 0.01f, 2.0f);
            _screen = screen;
        }

        public override bool UpdatesBeforeNodeTransform => true;

        public override void UpdateComponent()
        {
            var camera = Owner.Context.World.MainCamera;
            if (camera == null)
            {
                return;
            }
            var eye = camera.Owner;
            // Just past the near plane, so nothing in the scene comes between the card and the lens.
            var distance = camera.NearClipPlane * 4.0f;
            var halfHeight = distance * MathF.Tan(camera.EffectiveFieldOfViewDegrees * MathF.PI / 360.0f);
            var halfWidth = halfHeight * camera.AspectRatio;
            Owner.Position = eye.Position + eye.Forward * distance + eye.Right * (_screen.X * halfWidth) + eye.Up * (_screen.Y * halfHeight);
            Owner.Rotation = eye.Rotation;
            var pixelsPerUnit = _pictureHeight / (_screenHeight * 2.0f * halfHeight);
            if (MathF.Abs(_sprite.PixelsPerUnit - pixelsPerUnit) > pixelsPerUnit * 0.001f)
            {
                _sprite.PixelsPerUnit = pixelsPerUnit;
            }
        }
    }
}
