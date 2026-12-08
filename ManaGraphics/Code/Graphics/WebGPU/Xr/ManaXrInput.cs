#if !MANA_BROWSER
using System.Numerics;
using ManaCore.Graphics;
using ManaGraphics.Code.Diagnostics;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.OpenXR;
using XrAction = Silk.NET.OpenXR.Action;

namespace ManaGraphics.Code.Graphics.Xr
{
    /// <summary>
    /// The controllers and bare hands, read once a headset frame in the headset's local space: one action set (poses,
    /// sticks, triggers, grips, buttons, haptics) bound for Meta's Touch, Valve's Index and the generic simple
    /// controller, and -- where the runtime has XR_EXT_hand_tracking -- a tracker per hand.
    /// </summary>
    internal sealed unsafe class ManaXrInput : IDisposable
    {
        public const string HandTrackingExtension = "XR_EXT_hand_tracking";

        /// <summary>A controller in the headset's local space.</summary>
        public struct LocalController
        {
            public bool Tracked;
            public Vector3 GripPosition;
            public Quaternion GripOrientation;
            public Vector3 AimPosition;
            public Quaternion AimOrientation;
            public Vector2 Thumbstick;
            public float Trigger;
            public float Squeeze;
            public bool Primary;
            public bool Secondary;
            public bool ThumbstickClick;
            public bool Menu;
        }

        private readonly XR _xr;
        private readonly Session _session;
        private ActionSet _actionSet;
        private readonly ulong[] _hands = new ulong[2];
        private XrAction _gripPose;
        private XrAction _aimPose;
        private XrAction _thumbstick;
        private XrAction _trigger;
        private XrAction _squeeze;
        private XrAction _primary;
        private XrAction _secondary;
        private XrAction _thumbstickClick;
        private XrAction _menu;
        private XrAction _haptic;
        private readonly Space[] _gripSpaces = new Space[2];
        private readonly Space[] _aimSpaces = new Space[2];

        private readonly delegate* unmanaged[Cdecl]<Session, HandTrackerCreateInfoEXT*, HandTrackerEXT*, Result> _createHandTracker;
        private readonly delegate* unmanaged[Cdecl]<HandTrackerEXT, HandJointsLocateInfoEXT*, HandJointLocationsEXT*, Result> _locateHandJoints;
        private readonly delegate* unmanaged[Cdecl]<HandTrackerEXT, Result> _destroyHandTracker;
        private readonly HandTrackerEXT[] _handTrackers = new HandTrackerEXT[2];
        private readonly HandJointLocationEXT[] _joints = new HandJointLocationEXT[ManaXrHand.JointCount];

        public LocalController[] Controllers { get; } = new LocalController[2];

        /// <summary>Each hand's joints in local space; <see cref="HandTracked"/> says whether they mean anything.</summary>
        public Vector3[][] HandJoints { get; } = { new Vector3[ManaXrHand.JointCount], new Vector3[ManaXrHand.JointCount] };
        public float[][] HandRadii { get; } = { new float[ManaXrHand.JointCount], new float[ManaXrHand.JointCount] };
        public bool[][] HandJointValid { get; } = { new bool[ManaXrHand.JointCount], new bool[ManaXrHand.JointCount] };
        public bool[] HandTracked { get; } = new bool[2];

        public bool HasHandTracking => _handTrackers[0].Handle != 0;

        public ManaXrInput(XR xr, Instance instance, Session session, bool handTracking)
        {
            _xr = xr;
            _session = session;
            _hands[0] = Path(instance, "/user/hand/left");
            _hands[1] = Path(instance, "/user/hand/right");

            var setInfo = new ActionSetCreateInfo { Type = StructureType.ActionSetCreateInfo, Priority = 0 };
            ManaXrSession.WriteFixed(setInfo.ActionSetName, 64, "gameplay");
            ManaXrSession.WriteFixed(setInfo.LocalizedActionSetName, 128, "Gameplay");
            ActionSet actionSet = default;
            Check(_xr.CreateActionSet(instance, &setInfo, &actionSet), "xrCreateActionSet");
            _actionSet = actionSet;

            _gripPose = CreateAction("grip_pose", "Hand pose", ActionType.PoseInput);
            _aimPose = CreateAction("aim_pose", "Pointer pose", ActionType.PoseInput);
            _thumbstick = CreateAction("thumbstick", "Thumbstick", ActionType.Vector2fInput);
            _trigger = CreateAction("trigger", "Trigger", ActionType.FloatInput);
            _squeeze = CreateAction("squeeze", "Grip", ActionType.FloatInput);
            _primary = CreateAction("primary", "A / X", ActionType.BooleanInput);
            _secondary = CreateAction("secondary", "B / Y", ActionType.BooleanInput);
            _thumbstickClick = CreateAction("thumbstick_click", "Thumbstick click", ActionType.BooleanInput);
            _menu = CreateAction("menu", "Menu", ActionType.BooleanInput);
            _haptic = CreateAction("haptic", "Vibration", ActionType.VibrationOutput);

            SuggestTouch(instance);
            SuggestIndex(instance);
            SuggestSimple(instance);

            var attachSet = _actionSet;
            var attach = new SessionActionSetsAttachInfo { Type = StructureType.SessionActionSetsAttachInfo, CountActionSets = 1, ActionSets = &attachSet };
            Check(_xr.AttachSessionActionSets(_session, &attach), "xrAttachSessionActionSets");

            for (var hand = 0; hand < 2; hand++)
            {
                _gripSpaces[hand] = CreateActionSpace(_gripPose, _hands[hand]);
                _aimSpaces[hand] = CreateActionSpace(_aimPose, _hands[hand]);
            }

            if (!handTracking)
            {
                return;
            }
            _createHandTracker = (delegate* unmanaged[Cdecl]<Session, HandTrackerCreateInfoEXT*, HandTrackerEXT*, Result>)Function(instance, "xrCreateHandTrackerEXT");
            _locateHandJoints = (delegate* unmanaged[Cdecl]<HandTrackerEXT, HandJointsLocateInfoEXT*, HandJointLocationsEXT*, Result>)Function(instance, "xrLocateHandJointsEXT");
            _destroyHandTracker = (delegate* unmanaged[Cdecl]<HandTrackerEXT, Result>)Function(instance, "xrDestroyHandTrackerEXT");
            if (_createHandTracker == null || _locateHandJoints == null || _destroyHandTracker == null)
            {
                return;
            }
            for (var hand = 0; hand < 2; hand++)
            {
                var create = new HandTrackerCreateInfoEXT
                {
                    Type = StructureType.HandTrackerCreateInfoExt,
                    Hand = HandEXT.LeftExt,
                    HandJointSet = HandJointSetEXT.DefaultExt
                };
                if (hand == 1)
                {
                    create.Hand = HandEXT.RightExt;
                }
                HandTrackerEXT tracker = default;
                var made = _createHandTracker(_session, &create, &tracker);
                if (made != Result.Success)
                {
                    ManaConsole.WriteDiagnostic($"[XR] No hand tracker ({made}); bare hands are not drawn.");
                    DestroyHandTrackers();
                    return;
                }
                _handTrackers[hand] = tracker;
            }
        }

        /// <summary>Reads everything for <paramref name="time"/> (the frame's predicted display time) in <paramref name="space"/>,
        /// and sends any buzz the game asked for.</summary>
        public void Update(Space space, long time)
        {
            var active = new ActiveActionSet { ActionSet = _actionSet, SubactionPath = 0 };
            var sync = new ActionsSyncInfo { Type = StructureType.ActionsSyncInfo, CountActiveActionSets = 1, ActiveActionSets = &active };
            var synced = _xr.SyncAction(_session, &sync);
            // Not focused (the runtime's own menu is up): nothing is held, and nothing is pressed.
            var focused = synced == Result.Success;

            for (var hand = 0; hand < 2; hand++)
            {
                var controller = new LocalController();
                if (focused)
                {
                    var path = _hands[hand];
                    var grip = Locate(_gripSpaces[hand], space, time, out controller.GripPosition, out controller.GripOrientation);
                    Locate(_aimSpaces[hand], space, time, out controller.AimPosition, out controller.AimOrientation);
                    controller.Tracked = grip && PoseActive(_gripPose, path);
                    controller.Thumbstick = ReadVector2(_thumbstick, path);
                    controller.Trigger = ReadFloat(_trigger, path);
                    controller.Squeeze = ReadFloat(_squeeze, path);
                    controller.Primary = ReadBool(_primary, path);
                    controller.Secondary = ReadBool(_secondary, path);
                    controller.ThumbstickClick = ReadBool(_thumbstickClick, path);
                    controller.Menu = ReadBool(_menu, path);
                }
                Controllers[hand] = controller;
                LocateHand(hand, space, time);

                var wanted = hand == 0 ? ManaXr.LeftController : ManaXr.RightController;
                if (wanted.TakeVibration(out var amplitude, out var seconds) && focused)
                {
                    Vibrate(_hands[hand], amplitude, seconds);
                }
            }
        }

        private void LocateHand(int hand, Space space, long time)
        {
            HandTracked[hand] = false;
            if (_handTrackers[hand].Handle == 0)
            {
                return;
            }
            var info = new HandJointsLocateInfoEXT { Type = StructureType.HandJointsLocateInfoExt, BaseSpace = space, Time = time };
            fixed (HandJointLocationEXT* joints = _joints)
            {
                var locations = new HandJointLocationsEXT
                {
                    Type = StructureType.HandJointLocationsExt,
                    JointCount = ManaXrHand.JointCount,
                    JointLocations = joints
                };
                if (_locateHandJoints(_handTrackers[hand], &info, &locations) != Result.Success || locations.IsActive == 0)
                {
                    return;
                }
                for (var i = 0; i < ManaXrHand.JointCount; i++)
                {
                    var joint = joints[i];
                    HandJointValid[hand][i] = (joint.LocationFlags & SpaceLocationFlags.PositionValidBit) != 0;
                    HandJoints[hand][i] = new Vector3(joint.Pose.Position.X, joint.Pose.Position.Y, joint.Pose.Position.Z);
                    HandRadii[hand][i] = joint.Radius;
                }
            }
            HandTracked[hand] = true;
        }

        private void Vibrate(ulong hand, float amplitude, float seconds)
        {
            var vibration = new HapticVibration
            {
                Type = StructureType.HapticVibration,
                Duration = (long)(seconds * 1e9),
                Frequency = 0.0f,
                Amplitude = amplitude
            };
            var info = new HapticActionInfo { Type = StructureType.HapticActionInfo, Action = _haptic, SubactionPath = hand };
            _xr.ApplyHapticFeedback(_session, &info, (HapticBaseHeader*)&vibration);
        }

        private bool Locate(Space actionSpace, Space space, long time, out Vector3 position, out Quaternion orientation)
        {
            var location = new SpaceLocation { Type = StructureType.SpaceLocation };
            position = Vector3.Zero;
            orientation = Quaternion.Identity;
            if (_xr.LocateSpace(actionSpace, space, time, &location) != Result.Success)
            {
                return false;
            }
            var pose = location.Pose;
            position = new Vector3(pose.Position.X, pose.Position.Y, pose.Position.Z);
            orientation = new Quaternion(pose.Orientation.X, pose.Orientation.Y, pose.Orientation.Z, pose.Orientation.W);
            return (location.LocationFlags & SpaceLocationFlags.PositionValidBit) != 0 &&
                (location.LocationFlags & SpaceLocationFlags.OrientationValidBit) != 0;
        }

        private bool PoseActive(XrAction action, ulong path)
        {
            var info = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = action, SubactionPath = path };
            var state = new ActionStatePose { Type = StructureType.ActionStatePose };
            return _xr.GetActionStatePose(_session, &info, &state) == Result.Success && state.IsActive != 0;
        }

        private float ReadFloat(XrAction action, ulong path)
        {
            var info = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = action, SubactionPath = path };
            var state = new ActionStateFloat { Type = StructureType.ActionStateFloat };
            if (_xr.GetActionStateFloat(_session, &info, &state) != Result.Success || state.IsActive == 0)
            {
                return 0.0f;
            }
            return state.CurrentState;
        }

        private Vector2 ReadVector2(XrAction action, ulong path)
        {
            var info = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = action, SubactionPath = path };
            var state = new ActionStateVector2f { Type = StructureType.ActionStateVector2f };
            if (_xr.GetActionStateVector2(_session, &info, &state) != Result.Success || state.IsActive == 0)
            {
                return Vector2.Zero;
            }
            return new Vector2(state.CurrentState.X, state.CurrentState.Y);
        }

        private bool ReadBool(XrAction action, ulong path)
        {
            var info = new ActionStateGetInfo { Type = StructureType.ActionStateGetInfo, Action = action, SubactionPath = path };
            var state = new ActionStateBoolean { Type = StructureType.ActionStateBoolean };
            return _xr.GetActionStateBoolean(_session, &info, &state) == Result.Success && state.IsActive != 0 && state.CurrentState != 0;
        }

        private XrAction CreateAction(string name, string label, ActionType type)
        {
            var info = new ActionCreateInfo { Type = StructureType.ActionCreateInfo, ActionType = type, CountSubactionPaths = 2 };
            ManaXrSession.WriteFixed(info.ActionName, 64, name);
            ManaXrSession.WriteFixed(info.LocalizedActionName, 128, label);
            fixed (ulong* hands = _hands)
            {
                info.SubactionPaths = hands;
                XrAction action = default;
                Check(_xr.CreateAction(_actionSet, &info, &action), $"xrCreateAction({name})");
                return action;
            }
        }

        private Space CreateActionSpace(XrAction action, ulong hand)
        {
            var info = new ActionSpaceCreateInfo
            {
                Type = StructureType.ActionSpaceCreateInfo,
                Action = action,
                SubactionPath = hand,
                PoseInActionSpace = new Posef { Orientation = new Quaternionf(0, 0, 0, 1) }
            };
            Space space = default;
            Check(_xr.CreateActionSpace(_session, &info, &space), "xrCreateActionSpace");
            return space;
        }

        // Meta's Touch (Quest over Link): X/Y on the left, A/B on the right, menu on the left.
        private void SuggestTouch(Instance instance)
        {
            var bindings = new List<(XrAction, string)>();
            foreach (var side in new[] { "left", "right" })
            {
                var hand = $"/user/hand/{side}";
                bindings.Add((_gripPose, $"{hand}/input/grip/pose"));
                bindings.Add((_aimPose, $"{hand}/input/aim/pose"));
                bindings.Add((_thumbstick, $"{hand}/input/thumbstick"));
                bindings.Add((_trigger, $"{hand}/input/trigger/value"));
                bindings.Add((_squeeze, $"{hand}/input/squeeze/value"));
                bindings.Add((_thumbstickClick, $"{hand}/input/thumbstick/click"));
                bindings.Add((_haptic, $"{hand}/output/haptic"));
            }
            bindings.Add((_primary, "/user/hand/left/input/x/click"));
            bindings.Add((_secondary, "/user/hand/left/input/y/click"));
            bindings.Add((_menu, "/user/hand/left/input/menu/click"));
            bindings.Add((_primary, "/user/hand/right/input/a/click"));
            bindings.Add((_secondary, "/user/hand/right/input/b/click"));
            Suggest(instance, "/interaction_profiles/oculus/touch_controller", bindings);
        }

        private void SuggestIndex(Instance instance)
        {
            var bindings = new List<(XrAction, string)>();
            foreach (var side in new[] { "left", "right" })
            {
                var hand = $"/user/hand/{side}";
                bindings.Add((_gripPose, $"{hand}/input/grip/pose"));
                bindings.Add((_aimPose, $"{hand}/input/aim/pose"));
                bindings.Add((_thumbstick, $"{hand}/input/thumbstick"));
                bindings.Add((_trigger, $"{hand}/input/trigger/value"));
                bindings.Add((_squeeze, $"{hand}/input/squeeze/value"));
                bindings.Add((_thumbstickClick, $"{hand}/input/thumbstick/click"));
                bindings.Add((_primary, $"{hand}/input/a/click"));
                bindings.Add((_secondary, $"{hand}/input/b/click"));
                bindings.Add((_haptic, $"{hand}/output/haptic"));
            }
            Suggest(instance, "/interaction_profiles/valve/index_controller", bindings);
        }

        // Whatever the runtime has no profile for still gets poses, a trigger (select) and a menu button.
        private void SuggestSimple(Instance instance)
        {
            var bindings = new List<(XrAction, string)>();
            foreach (var side in new[] { "left", "right" })
            {
                var hand = $"/user/hand/{side}";
                bindings.Add((_gripPose, $"{hand}/input/grip/pose"));
                bindings.Add((_aimPose, $"{hand}/input/aim/pose"));
                bindings.Add((_trigger, $"{hand}/input/select/click"));
                bindings.Add((_menu, $"{hand}/input/menu/click"));
                bindings.Add((_haptic, $"{hand}/output/haptic"));
            }
            Suggest(instance, "/interaction_profiles/khr/simple_controller", bindings);
        }

        private void Suggest(Instance instance, string profile, List<(XrAction Action, string Path)> bindings)
        {
            var suggested = new ActionSuggestedBinding[bindings.Count];
            for (var i = 0; i < bindings.Count; i++)
            {
                suggested[i] = new ActionSuggestedBinding { Action = bindings[i].Action, Binding = Path(instance, bindings[i].Path) };
            }
            fixed (ActionSuggestedBinding* list = suggested)
            {
                var info = new InteractionProfileSuggestedBinding
                {
                    Type = StructureType.InteractionProfileSuggestedBinding,
                    InteractionProfile = Path(instance, profile),
                    CountSuggestedBindings = (uint)suggested.Length,
                    SuggestedBindings = list
                };
                var result = _xr.SuggestInteractionProfileBinding(instance, &info);
                if (result != Result.Success)
                {
                    // A runtime without this profile says so; the others still apply.
                    ManaConsole.WriteDiagnostic($"[XR] Bindings for {profile} not taken: {result}");
                }
            }
        }

        private ulong Path(Instance instance, string text)
        {
            var bytes = (byte*)SilkMarshal.StringToPtr(text);
            try
            {
                ulong path = 0;
                Check(_xr.StringToPath(instance, bytes, &path), $"xrStringToPath({text})");
                return path;
            }
            finally
            {
                SilkMarshal.Free((nint)bytes);
            }
        }

        private void* Function(Instance instance, string name)
        {
            PfnVoidFunction function = default;
            if (_xr.GetInstanceProcAddr(instance, name, &function) != Result.Success)
            {
                return null;
            }
            return (void*)function.Handle;
        }

        private static void Check(Result result, string call)
        {
            if (result != Result.Success)
            {
                throw new InvalidOperationException($"{call} failed: {result}");
            }
        }

        private void DestroyHandTrackers()
        {
            for (var hand = 0; hand < 2; hand++)
            {
                if (_handTrackers[hand].Handle != 0)
                {
                    _destroyHandTracker(_handTrackers[hand]);
                    _handTrackers[hand] = default;
                }
            }
        }

        public void Dispose()
        {
            DestroyHandTrackers();
            for (var hand = 0; hand < 2; hand++)
            {
                if (_gripSpaces[hand].Handle != 0)
                {
                    _xr.DestroySpace(_gripSpaces[hand]);
                    _gripSpaces[hand] = default;
                }
                if (_aimSpaces[hand].Handle != 0)
                {
                    _xr.DestroySpace(_aimSpaces[hand]);
                    _aimSpaces[hand] = default;
                }
            }
            // Destroying the set destroys its actions.
            if (_actionSet.Handle != 0)
            {
                _xr.DestroyActionSet(_actionSet);
                _actionSet = default;
            }
        }
    }
}
#endif
