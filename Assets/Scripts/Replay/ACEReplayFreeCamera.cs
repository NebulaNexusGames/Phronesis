using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>Project-owned free camera used by the ACE replay viewer.</summary>
[DisallowMultipleComponent]
public sealed class ACEReplayFreeCamera : MonoBehaviour
{
    [SerializeField, Min(0.1f)] private float moveSpeed = 9f;
    [SerializeField, Min(0.1f)] private float fastMoveSpeed = 28f;
    [SerializeField, Min(0.01f)] private float mouseSensitivity = 0.12f;
    [SerializeField, Min(0.1f)] private float scrollSensitivity = 2.5f;

    private Camera replayCamera;
    private float yaw;
    private float pitch;

    private bool followPlayer;

    /// <summary>When true, the replay camera follows the recorded player body.</summary>
    public bool FollowPlayer
    {
        get { return followPlayer; }
        set
        {
            followPlayer = value;
            followAnchored = false;
            userMoveDelta = Vector3.zero;
            if (value)
            {
                followTarget = null;
                hasFramingOffset = false;
            }
        }
    }

    private Transform followTarget;
    private Vector3 followOffset;
    private Vector3 framingOffset;
    private bool hasFramingOffset;
    private Vector3 userMoveDelta;
    private bool followAnchored;

    public struct CinematicWaypoint
    {
        public float Time;
        public Vector3 Position;
        public Quaternion Rotation;
        public float FieldOfView;
        public float OrthographicSize;
        /// <summary>
        /// Special replay-camera waypoint: when playback crosses this sample it
        /// toggles follow-framing mode using the captured pose as its framing.
        /// </summary>
        public bool FollowFraming;
        /// <summary>Clip segment this camera pose belongs to.</summary>
        public int SegmentIndex;
        /// <summary>Camera offset from the followed player target when captured.</summary>
        public Vector3 FramingOffset;
    }

    /// <summary>Replay manager that owns the timeline sampled by cinematic waypoints.</summary>
    public ACEReplay.ReplayManager TimelineManager { get; set; }

    /// <summary>Global clip time at which this scene segment begins.</summary>
    public float TimelineOffset { get; set; }

    /// <summary>Scene segment index currently being played back.</summary>
    public int SegmentIndex { get; set; }

    /// <summary>Global clip time for the current segment-local replay clock.</summary>
    public float CurrentGlobalTime
    {
        get
        {
            float local = TimelineManager != null && TimelineManager.ReplayMode()
                ? Mathf.Max(0f, TimelineManager.CurrentReplayTime) : 0f;
            return Mathf.Max(0f, TimelineOffset + local);
        }
    }

    /// <summary>When true, manual camera input is locked and the camera follows the waypoint path.</summary>
    public bool CinematicMode { get; private set; }

    public int WaypointCount => cinematicWaypoints.Count;

    /// <summary>Waypoints sorted by global clip time (seconds).</summary>
    public System.Collections.Generic.IReadOnlyList<CinematicWaypoint> Waypoints =>
        cinematicWaypoints;

    /// <summary>Increments whenever the waypoint list changes, for timeline markers.</summary>
    public int WaypointRevision { get; private set; }

    public bool IsFollowFramingActive => TryGetActiveFollowAnchor(CurrentGlobalTime, out _);

    private const float FollowAnchorTimeEpsilon = 0.0005f;

    private readonly List<CinematicWaypoint> cinematicWaypoints = new List<CinematicWaypoint>();

    private bool framingActive;
    private bool framingAnchorValid;
    private CinematicWaypoint framingAnchor;
    private Transform framingTarget;

    private void OnEnable()
    {
        replayCamera = GetComponent<Camera>();
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = NormalizeAngle(angles.x);
        followAnchored = false;
        userMoveDelta = Vector3.zero;
        ResetFramingState();
    }

    private void ResetFramingState()
    {
        framingActive = false;
        framingAnchorValid = false;
        framingTarget = null;
    }

    public void SetCinematicActive(bool active)
    {
        CinematicMode = active;
        ResetFramingState();
        if (active)
        {
            FollowPlayer = false;
            followAnchored = false;
            userMoveDelta = Vector3.zero;
        }
        else
        {
            // Keep manual look relative to where the cinematic path left the camera.
            Vector3 angles = transform.eulerAngles;
            yaw = angles.y;
            pitch = NormalizeAngle(angles.x);
        }
    }

    public void SetPose(Vector3 position, Quaternion rotation, float fieldOfView,
        float orthographicSize)
    {
        transform.SetPositionAndRotation(position, rotation);
        if (replayCamera == null) replayCamera = GetComponent<Camera>();
        if (replayCamera != null)
        {
            if (replayCamera.orthographic) replayCamera.orthographicSize = orthographicSize;
            else replayCamera.fieldOfView = fieldOfView;
        }
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = NormalizeAngle(angles.x);
    }

    /// <summary>Captures the current replay-camera pose at the current global clip time.</summary>
    public void AddWaypointAtCurrentTime()
    {
        if (replayCamera == null) replayCamera = GetComponent<Camera>();
        if (replayCamera == null) return;

        AddWaypoint(CurrentGlobalTime, transform.position, transform.rotation,
            replayCamera.fieldOfView, replayCamera.orthographicSize);
    }

    /// <summary>
    /// Stores a regular camera pose waypoint at an arbitrary global clip time
    /// without touching any camera or playback state.
    /// </summary>
    public void AddWaypoint(float time, Vector3 position, Quaternion rotation,
        float fieldOfView, float orthographicSize)
    {
        AddWaypoint(time, position, rotation, fieldOfView, orthographicSize, false);
    }

    /// <summary>Stores a special follow-framing waypoint at a global clip time.</summary>
    public void AddFollowWaypoint(float time, Vector3 position, Quaternion rotation,
        float fieldOfView, float orthographicSize)
    {
        AddWaypoint(time, position, rotation, fieldOfView, orthographicSize, true);
    }

    public void AddWaypoint(float time, Vector3 position, Quaternion rotation,
        float fieldOfView, float orthographicSize, bool followFraming)
    {
        time = Mathf.Max(0f, time);
        CinematicWaypoint waypoint = new CinematicWaypoint
        {
            Time = time,
            Position = position,
            Rotation = rotation,
            FieldOfView = fieldOfView,
            OrthographicSize = orthographicSize,
            FollowFraming = followFraming,
            SegmentIndex = SegmentIndex
        };
        if (followFraming)
        {
            Transform target = ResolvePlayerTarget(null);
            waypoint.FramingOffset = target != null
                ? position - target.position : Vector3.zero;
        }

        for (int i = 0; i < cinematicWaypoints.Count; i++)
        {
            // Re-place an existing waypoint when adding at the same moment.
            if (Mathf.Abs(cinematicWaypoints[i].Time - time) <= 0.04f)
            {
                cinematicWaypoints[i] = waypoint;
                SortWaypoints();
                ResetFramingState();
                WaypointRevision++;
                return;
            }
        }
        cinematicWaypoints.Add(waypoint);
        SortWaypoints();
        ResetFramingState();
        WaypointRevision++;
    }

    /// <summary>Removes the waypoint closest to the current global timeline position.</summary>
    public bool RemoveNearestWaypoint()
    {
        if (cinematicWaypoints.Count == 0) return false;
        float time = CurrentGlobalTime;
        int bestIndex = 0;
        float bestDistance = Mathf.Abs(cinematicWaypoints[0].Time - time);
        for (int i = 1; i < cinematicWaypoints.Count; i++)
        {
            float distance = Mathf.Abs(cinematicWaypoints[i].Time - time);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestIndex = i;
            }
        }
        cinematicWaypoints.RemoveAt(bestIndex);
        ResetFramingState();
        WaypointRevision++;
        return true;
    }

    /// <summary>
    /// Removes the waypoint inside <paramref name="tolerance"/> seconds of the
    /// given global time. Used by right-clicking a waypoint marker on the timeline.
    /// </summary>
    public bool RemoveWaypointNear(float time, float tolerance)
    {
        if (cinematicWaypoints.Count == 0) return false;
        int bestIndex = -1;
        float bestDistance = Mathf.Max(0f, tolerance);
        for (int i = 0; i < cinematicWaypoints.Count; i++)
        {
            float distance = Mathf.Abs(cinematicWaypoints[i].Time - time);
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                bestIndex = i;
            }
        }
        if (bestIndex < 0) return false;
        cinematicWaypoints.RemoveAt(bestIndex);
        ResetFramingState();
        WaypointRevision++;
        return true;
    }

    public void ClearWaypoints()
    {
        if (cinematicWaypoints.Count == 0) return;
        cinematicWaypoints.Clear();
        ResetFramingState();
        WaypointRevision++;
    }

    /// <summary>Returns a copy of all waypoints in global clip time for session restore.</summary>
    public CinematicWaypoint[] ExportWaypoints()
    {
        return cinematicWaypoints.ToArray();
    }

    /// <summary>Restores waypoints captured from a previous scene segment.</summary>
    public void SetWaypoints(CinematicWaypoint[] waypoints)
    {
        cinematicWaypoints.Clear();
        if (waypoints != null)
        {
            for (int i = 0; i < waypoints.Length; i++)
            {
                CinematicWaypoint waypoint = waypoints[i];
                if (float.IsNaN(waypoint.Time) || float.IsInfinity(waypoint.Time)) continue;
                waypoint.Time = Mathf.Max(0f, waypoint.Time);
                cinematicWaypoints.Add(waypoint);
            }
            SortWaypoints();
        }
        ResetFramingState();
        WaypointRevision++;
    }

    /// <summary>
    /// Deterministic follow-framing state at a global clip time: special
    /// waypoints toggle follow mode; an odd count means the latest activating
    /// special waypoint is the active follow anchor.
    /// </summary>
    public bool TryGetActiveFollowAnchor(float globalTime, out CinematicWaypoint anchor)
    {
        int count = 0;
        anchor = default;
        for (int i = 0; i < cinematicWaypoints.Count; i++)
        {
            CinematicWaypoint waypoint = cinematicWaypoints[i];
            if (!waypoint.FollowFraming) continue;
            if (waypoint.Time > globalTime + FollowAnchorTimeEpsilon) continue;
            count++;
            anchor = waypoint;
        }
        if ((count & 1) == 1) return true;
        anchor = default;
        return false;
    }

    private void SortWaypoints()
    {
        cinematicWaypoints.Sort((a, b) => a.Time.CompareTo(b.Time));
    }

    private void LateUpdate()
    {
        if (CinematicMode)
        {
            ApplyCinematicPose();
            return;
        }
        if (framingActive || framingAnchorValid || framingTarget != null)
            ResetFramingState();

        // Runs after ACE has applied the current replay frame, so the player
        // body is already at its recorded pose for this frame. Positioning is
        // absolute (target + canonical framing offset): the camera snaps right
        // onto the recorded player instead of inheriting the live camera's old
        // distance, and manual WASD reframing is folded into the offset.
        if (!FollowPlayer)
        {
            followAnchored = false;
            userMoveDelta = Vector3.zero;
            return;
        }
        if (replayCamera == null) replayCamera = GetComponent<Camera>();
        if (replayCamera == null || !replayCamera.enabled) return;

        Transform target = ResolvePlayerTarget(followTarget);
        if (target == null)
        {
            followAnchored = false;
            userMoveDelta = Vector3.zero;
            return;
        }

        if (!followAnchored || followTarget != target)
        {
            followTarget = target;
            followOffset = ComputeFramingOffset(target);
            followAnchored = true;
            userMoveDelta = Vector3.zero;
            // Player mode is the canonical side-on gameplay view; leave any
            // free-camera rotation behind when snapping back to the player.
            transform.rotation = Quaternion.identity;
            yaw = 0f;
            pitch = 0f;
        }

        followOffset += userMoveDelta;
        userMoveDelta = Vector3.zero;
        transform.position = target.position + followOffset;
    }

    private Vector3 ComputeFramingOffset(Transform target)
    {
        if (target != null)
        {
            FollowCamera follow = target.GetComponent<FollowCamera>();
            if (follow != null)
            {
                framingOffset = follow.GetReplayFramingOffset();
                hasFramingOffset = true;
                return framingOffset;
            }
        }
        if (hasFramingOffset) return framingOffset;

        // Corpse or other actor without its own FollowCamera: preserve the
        // current camera plane depth and center vertically on the target.
        float depth = target != null ? transform.position.z - target.position.z : -15f;
        if (depth > -0.5f) depth = -15f;
        framingOffset = new Vector3(0f, 0.35f, depth);
        hasFramingOffset = true;
        return framingOffset;
    }

    private void ApplyCinematicPose()
    {
        if (replayCamera == null) replayCamera = GetComponent<Camera>();
        if (replayCamera == null) return;

        float time = CurrentGlobalTime;
        if (TryGetActiveFollowAnchor(time, out CinematicWaypoint anchor))
        {
            ApplyFollowFraming(anchor);
            return;
        }
        if (framingActive || framingAnchorValid || framingTarget != null)
            ResetFramingState();
        if (cinematicWaypoints.Count == 0) return;

        // Regular waypoints are camera poses in the current scene's coordinate
        // space. Only poses captured for this segment may drive the camera;
        // poses from another scene segment stay on the global marker timeline
        // but are not applied in this scene.
        CinematicWaypoint previous = default;
        CinematicWaypoint next = default;
        bool hasPrevious = false;
        bool hasNext = false;
        for (int i = 0; i < cinematicWaypoints.Count; i++)
        {
            CinematicWaypoint waypoint = cinematicWaypoints[i];
            if (waypoint.SegmentIndex != SegmentIndex) continue;
            if (waypoint.Time <= time + 0.0001f)
            {
                previous = waypoint;
                hasPrevious = true;
                continue;
            }
            next = waypoint;
            hasNext = true;
            break;
        }

        if (!hasPrevious && !hasNext)
        {
            ApplyDetachedCinematicFallback();
            return;
        }
        if (!hasPrevious)
        {
            ApplyWaypointPose(next);
            return;
        }
        if (!hasNext)
        {
            ApplyWaypointPose(previous);
            return;
        }

        float span = Mathf.Max(0.0001f, next.Time - previous.Time);
        float t = Mathf.Clamp01((time - previous.Time) / span);
        ApplyCameraPose(
            Vector3.Lerp(previous.Position, next.Position, t),
            Quaternion.Slerp(previous.Rotation, next.Rotation, t),
            Mathf.Lerp(previous.FieldOfView, next.FieldOfView, t),
            Mathf.Lerp(previous.OrthographicSize, next.OrthographicSize, t));
    }

    private void ApplyWaypointPose(CinematicWaypoint waypoint)
    {
        ApplyCameraPose(waypoint.Position, waypoint.Rotation, waypoint.FieldOfView,
            waypoint.OrthographicSize);
    }

    private void ApplyDetachedCinematicFallback()
    {
        Transform target = ResolvePlayerTarget(null);
        if (target == null) return;
        framingTarget = target;
        Vector3 offset = new Vector3(0f, 0.35f, -15f);
        FollowCamera follow = target.GetComponent<FollowCamera>();
        if (follow != null) offset = follow.GetReplayFramingOffset();
        float fieldOfView = replayCamera != null ? replayCamera.fieldOfView : 60f;
        float orthographicSize = replayCamera != null ? replayCamera.orthographicSize : 5f;
        ApplyCameraPose(target.position + offset, Quaternion.identity, fieldOfView,
            orthographicSize);
    }

    private void ApplyFollowFraming(CinematicWaypoint anchor)
    {
        Transform target = ResolvePlayerTarget(framingTarget);
        if (target == null)
        {
            // No active recorded body yet: keep the exact captured framing.
            framingActive = false;
            framingAnchorValid = false;
            ApplyCameraPose(anchor.Position, anchor.Rotation, anchor.FieldOfView,
                anchor.OrthographicSize);
            return;
        }

        bool sameAnchor = framingActive && framingAnchorValid &&
                          IsSameAnchor(framingAnchor, anchor);
        if (!sameAnchor)
        {
            // Activating a new special waypoint snaps to the captured framing
            // offset and rotation applied relative to the recorded player.
            framingAnchor = anchor;
            framingAnchorValid = true;
            framingTarget = target;
            // Same segment: snap to the captured world pose relative to the
            // player. Other segment: scene coordinates differ, so continue the
            // captured framing offset relative to the new scene's actor.
            framingOffset = anchor.SegmentIndex == SegmentIndex
                ? anchor.Position - target.position
                : anchor.FramingOffset;
            framingActive = true;
        }
        else if (framingTarget != target)
        {
            // Player → corpse or form change: shift the offset by the target
            // delta so the camera keeps its world position for this frame and
            // continues following the new target without jumping.
            if (framingTarget != null)
                framingOffset += framingTarget.position - target.position;
            framingTarget = target;
        }

        ApplyCameraPose(target.position + framingOffset, anchor.Rotation,
            anchor.FieldOfView, anchor.OrthographicSize);
    }

    private static bool IsSameAnchor(CinematicWaypoint a, CinematicWaypoint b)
    {
        return Mathf.Abs(a.Time - b.Time) <= 0.0001f &&
               (a.Position - b.Position).sqrMagnitude <= 0.000001f &&
               a.FollowFraming == b.FollowFraming;
    }

    private void ApplyCameraPose(Vector3 position, Quaternion rotation,
        float fieldOfView, float orthographicSize)
    {
        transform.SetPositionAndRotation(position, rotation);
        if (replayCamera == null) replayCamera = GetComponent<Camera>();
        if (replayCamera != null)
        {
            if (replayCamera.orthographic) replayCamera.orthographicSize = orthographicSize;
            else replayCamera.fieldOfView = fieldOfView;
        }
        Vector3 angles = transform.eulerAngles;
        yaw = angles.y;
        pitch = NormalizeAngle(angles.x);
    }

    private Transform ResolvePlayerTarget(Transform currentTarget)
    {
        // Pick by the body's recorded active state in the replay frame, not
        // by MergeController.IsMerged (that is live-scene state). Keep the
        // currently followed target alive; when a character dies, switch to
        // its active Corpse so the camera stays on the death spot instead of
        // jumping to another body or a stale world position.
        MergeController merge = MergeController.Instance;
        Transform love = ActiveTransform(merge != null ? merge.Love : null);
        Transform blu = ActiveTransform(merge != null ? merge.Blu : null);
        Transform rose = ActiveTransform(merge != null ? merge.Rose : null);
        Transform activeBody = love != null ? love : blu != null ? blu : rose;
        Transform activeCorpse = FindActivePlayerCorpse(merge,
            currentTarget != null ? currentTarget.position : transform.position);

        if (currentTarget != null)
        {
            if (currentTarget.gameObject.activeInHierarchy)
                return currentTarget;

            if (currentTarget.GetComponent<Corpse>() != null)
            {
                // The corpse became inactive after revive/cleanup: return to
                // whichever player body is active again.
                if (love != null) return love;
                if (blu != null) return blu;
                if (rose != null) return rose;
                if (activeCorpse != null) return activeCorpse;
                return currentTarget;
            }

            // A split/merged form change hands the camera to the new form.
            // A dying half first follows its corpse; if the corpse has not
            // spawned yet, keep the last recorded position of that half.
            if (love != null && currentTarget != love) return love;
            if (activeCorpse != null) return activeCorpse;
            CharacterBody currentBody = currentTarget.GetComponent<CharacterBody>();
            if (merge != null && merge.Love != null &&
                currentBody == merge.Love && activeBody != null)
                return activeBody;
            return currentTarget;
        }

        if (love != null) return love;
        if (blu != null) return blu;
        if (rose != null) return rose;
        if (activeCorpse != null) return activeCorpse;
        return null;
    }

    private static Transform ActiveTransform(CharacterBody body)
    {
        return body != null && body.gameObject.activeInHierarchy ? body.transform : null;
    }

    private Corpse[] cachedCorpses;

    private Transform FindActivePlayerCorpse(MergeController merge, Vector3 reference)
    {
        Transform best = null;
        float bestDistance = float.MaxValue;
        if (merge != null)
        {
            Corpse[] corpses = merge.GetComponentsInChildren<Corpse>(true);
            for (int i = 0; i < corpses.Length; i++)
            {
                Corpse corpse = corpses[i];
                if (corpse == null || !corpse.gameObject.activeInHierarchy) continue;
                float distance = (corpse.transform.position - reference).sqrMagnitude;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = corpse.transform;
            }
        }
        if (best != null || merge != null) return best;

        if (cachedCorpses == null || cachedCorpses.Length == 0)
            cachedCorpses = FindObjectsByType<Corpse>(FindObjectsInactive.Include);
        for (int i = 0; i < cachedCorpses.Length; i++)
        {
            Corpse corpse = cachedCorpses[i];
            if (corpse == null || !corpse.gameObject.activeInHierarchy) continue;
            float distance = (corpse.transform.position - reference).sqrMagnitude;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = corpse.transform;
        }
        return best;
    }

    private void Update()
    {
        if (replayCamera == null) replayCamera = GetComponent<Camera>();
        if (replayCamera == null || !replayCamera.enabled) return;
        // Cinematic path playback owns the camera pose and locks manual input.
        if (CinematicMode) return;

        float deltaTime = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        if (MouseHeld(1) && !PointerOverUi())
        {
            Vector2 delta = MouseDelta();
            yaw += delta.x * mouseSensitivity;
            pitch = Mathf.Clamp(pitch - delta.y * mouseSensitivity, -88f, 88f);
            transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }

        Vector3 movement = Vector3.zero;
        if (KeyHeld(KeyCode.W) || KeyHeld(KeyCode.UpArrow)) movement += transform.forward;
        if (KeyHeld(KeyCode.S) || KeyHeld(KeyCode.DownArrow)) movement -= transform.forward;
        if (KeyHeld(KeyCode.D) || KeyHeld(KeyCode.RightArrow)) movement += transform.right;
        if (KeyHeld(KeyCode.A) || KeyHeld(KeyCode.LeftArrow)) movement -= transform.right;
        if (KeyHeld(KeyCode.E)) movement += Vector3.up;
        if (KeyHeld(KeyCode.Q)) movement -= Vector3.up;

        if (movement.sqrMagnitude > 0.0001f)
        {
            float speed = KeyHeld(KeyCode.LeftShift) || KeyHeld(KeyCode.RightShift)
                ? fastMoveSpeed : moveSpeed;
            Vector3 applied = movement.normalized * speed * deltaTime;
            transform.position += applied;
            if (FollowPlayer) userMoveDelta += applied;
        }

        float scroll = MouseScroll();
        if (Mathf.Abs(scroll) > 0.001f)
        {
            if (replayCamera.orthographic)
            {
                replayCamera.orthographicSize = Mathf.Clamp(
                    replayCamera.orthographicSize - scroll * scrollSensitivity * 0.2f,
                    0.25f, 80f);
            }
            else
            {
                replayCamera.fieldOfView = Mathf.Clamp(
                    replayCamera.fieldOfView - scroll * scrollSensitivity,
                    10f, 100f);
            }
        }
    }

    private static bool KeyHeld(KeyCode key)
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            switch (key)
            {
                case KeyCode.W: if (keyboard.wKey.isPressed) return true; break;
                case KeyCode.A: if (keyboard.aKey.isPressed) return true; break;
                case KeyCode.S: if (keyboard.sKey.isPressed) return true; break;
                case KeyCode.D: if (keyboard.dKey.isPressed) return true; break;
                case KeyCode.Q: if (keyboard.qKey.isPressed) return true; break;
                case KeyCode.E: if (keyboard.eKey.isPressed) return true; break;
                case KeyCode.UpArrow: if (keyboard.upArrowKey.isPressed) return true; break;
                case KeyCode.DownArrow: if (keyboard.downArrowKey.isPressed) return true; break;
                case KeyCode.LeftArrow: if (keyboard.leftArrowKey.isPressed) return true; break;
                case KeyCode.RightArrow: if (keyboard.rightArrowKey.isPressed) return true; break;
                case KeyCode.LeftShift: if (keyboard.leftShiftKey.isPressed) return true; break;
                case KeyCode.RightShift: if (keyboard.rightShiftKey.isPressed) return true; break;
            }
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetKey(key); }
        catch (System.InvalidOperationException) { }
#endif
        return false;
    }

    private static bool MouseHeld(int button)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null && button == 1 && mouse.rightButton.isPressed) return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.GetMouseButton(button); }
        catch (System.InvalidOperationException) { }
#endif
        return false;
    }

    private static Vector2 MouseDelta()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null) return Mouse.current.delta.ReadValue();
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * 12f; }
        catch (System.InvalidOperationException) { }
#endif
        return Vector2.zero;
    }

    private static float MouseScroll()
    {
#if ENABLE_INPUT_SYSTEM
        if (Mouse.current != null) return Mouse.current.scroll.ReadValue().y * 0.01f;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        try { return Input.mouseScrollDelta.y; }
        catch (System.InvalidOperationException) { }
#endif
        return 0f;
    }

    private static bool PointerOverUi()
    {
        EventSystem events = EventSystem.current;
        return events != null && events.IsPointerOverGameObject();
    }

    private static float NormalizeAngle(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        return angle;
    }
}
