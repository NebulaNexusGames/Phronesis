using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>Replay camera modes cycled by the Camera button.</summary>
public enum ACEReplayCameraMode
{
    Free,
    Player,
    Scene
}

/// <summary>
/// State preserved when playback continues into another scene segment
/// (Prototype -> Death): duration/timeline stay global while speed, playback
/// state, camera framing, UI visibility and waypoints carry over.
/// </summary>
public sealed class ACEReplayPlaybackState
{
    public int segmentIndex;
    public int speedIndex = 2;
    public bool playing;
    public bool uiVisible = true;
    public ACEReplayCameraMode cameraMode = ACEReplayCameraMode.Player;
    public int selectedSceneCamera = -1;
    public bool cinematicMode;
    public float localTime;
    public ACEReplayFreeCamera.CinematicWaypoint[] waypoints =
        Array.Empty<ACEReplayFreeCamera.CinematicWaypoint>();
}

/// <summary>
/// Phronesis replay controls. All timeline and actor playback calls are sent to
/// ACE ReplayManager; this class owns only the presentation and user controls.
/// </summary>
[DisallowMultipleComponent]
public sealed class ACEReplayPlaybackUI : MonoBehaviour
{
    private ACEReplay.ReplayManager replayManager;
    private ACEReplayClipData clip;
    private int segmentIndex;
    private Action exitAction;
    private Action<int, float> seekSegment;
    private GameObject canvasRoot;
    private Slider timeline;
    private TMP_Text titleText;
    private TMP_Text timeText;
    private RectTransform timelineTrack;
    private RectTransform waypointLayer;
    private readonly List<WaypointMarkerView> waypointMarkers = new List<WaypointMarkerView>();
    private int lastWaypointRevision = -1;
    private Image pauseIcon;
    private TMP_Text speedLabel;
    private Image cameraIcon;
    private Image cinematicButtonImage;
    private Image cinematicIcon;
    private Image followButtonImage;
    private Image followIcon;
    private ACEReplayFreeCamera freeCamera;
    private bool cinematicWasActive;

    private ACEReplayCameraMode cameraMode = ACEReplayCameraMode.Player;
    private bool initialized;

    private static readonly Color ButtonBaseColor = new Color(0.23f, 0.25f, 0.39f, 1f);
    private static readonly Color CinematicActiveColor = new Color(0.55f, 0.25f, 0.78f, 1f);
    private static readonly Color CinematicActiveIcon = new Color(1f, 0.45f, 0.9f);
    private static readonly Color FollowActiveColor = new Color(0.10f, 0.42f, 0.58f, 1f);
    private static readonly Color FollowActiveIcon = new Color(0.55f, 0.95f, 1f);

    private sealed class WaypointMarkerView
    {
        public RectTransform Root;
        public Image Halo;
        public Image Diamond;
        public Image Core;
        public bool Special;
    }

    public static ACEReplayPlaybackUI Create(ACEReplay.ReplayManager manager,
        ACEReplayClipData replayClip, Action onExit)
    {
        return Create(manager, replayClip, 0, onExit, null, null);
    }

    public static ACEReplayPlaybackUI Create(ACEReplay.ReplayManager manager,
        ACEReplayClipData replayClip, int replaySegmentIndex, Action onExit)
    {
        return Create(manager, replayClip, replaySegmentIndex, onExit, null, null);
    }

    public static ACEReplayPlaybackUI Create(ACEReplay.ReplayManager manager,
        ACEReplayClipData replayClip, int replaySegmentIndex, Action onExit,
        Action<int, float> seekSegmentCallback, ACEReplayPlaybackState restoreState)
    {
        if (manager == null || replayClip == null) return null;
        GameObject canvas = RuntimeUI.CreateCanvas("[Phronesis ACE Replay Controls]", 1400);
        ACEReplayPlaybackUI ui = canvas.AddComponent<ACEReplayPlaybackUI>();
        ui.Initialize(manager, replayClip, replaySegmentIndex, onExit, seekSegmentCallback,
            restoreState);
        return ui;
    }

    private void Initialize(ACEReplay.ReplayManager manager,
        ACEReplayClipData replayClip, int replaySegmentIndex, Action onExit,
        Action<int, float> seekSegmentCallback, ACEReplayPlaybackState restoreState)
    {
        if (initialized) return;
        initialized = true;
        replayManager = manager;
        clip = replayClip;
        segmentIndex = Mathf.Clamp(replaySegmentIndex, 0, Mathf.Max(0, clip.SegmentCount - 1));
        exitAction = onExit;
        seekSegment = seekSegmentCallback;
        canvasRoot = gameObject;
        BuildUi();

        // The timeline is owned here and expressed in global clip seconds, so
        // ACE must not write frame indices into it or read values back.
        replayManager.SetExternalTimeline(true);
        replayManager.SetReplayUI(timeline, canvasRoot);

        replayManager.EnterReplayMode();
        if (!replayManager.ReplayMode())
        {
            Destroy(canvasRoot);
            return;
        }

        SetupFreeCamera();
        float totalDuration = Mathf.Max(0.001f, GetTotalDuration());
        timeline.minValue = 0f;
        timeline.maxValue = totalDuration;
        timeline.SetValueWithoutNotify(GetSegmentStartTime());
        timeline.onValueChanged.AddListener(OnTimelineChanged);

        if (restoreState != null)
        {
            replayManager.SetSpeedIndex(restoreState.speedIndex);
            if (restoreState.waypoints != null && restoreState.waypoints.Length > 0 &&
                freeCamera != null)
                freeCamera.SetWaypoints(restoreState.waypoints);
            ApplyCameraMode(restoreState.cameraMode, restoreState.selectedSceneCamera);
            if (restoreState.cinematicMode) EnterCinematicCamera();
            replayManager.SeekToFrame(LocalTimeToFrame(segmentIndex, restoreState.localTime));
            if (canvasRoot != null && canvasRoot.activeSelf != restoreState.uiVisible)
                canvasRoot.SetActive(restoreState.uiVisible);
            if (restoreState.playing) replayManager.PauseResume();
        }
        else
        {
            // Fresh playback keeps the original defaults: Player camera,
            // visible UI, 1x speed and auto-play from the first frame.
            ApplyCameraMode(ACEReplayCameraMode.Player);
            replayManager.PauseResume();
        }

        SyncTimelineToReplay();
        UpdateLabels();
        lastWaypointRevision = freeCamera != null ? freeCamera.WaypointRevision : -1;
        UpdateWaypointMarkers();
        if (canvasRoot != null && canvasRoot.activeSelf)
            UiNavigation.SelectFirstIn(canvasRoot);
    }

    private void BuildUi()
    {
        RectTransform backdrop = RuntimeUI.Rect(canvasRoot.transform, "Controls");
        RuntimeUI.Stretch(backdrop);
        RectTransform panel = RuntimeUI.Rect(backdrop, "Panel");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(1480f, 214f));
        RuntimeUI.AddLavaPanel(panel, new Color(0.035f, 0.045f, 0.08f, 0.93f), true);

        RectTransform titleRect = RuntimeUI.Rect(panel, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0f, 1f), new Vector2(24f, -12f), new Vector2(-320f, 42f));
        titleText = RuntimeUI.AddText(titleRect, clip.title, 26f,
            TextAlignmentOptions.MidlineLeft, Color.white);
        titleText.textWrappingMode = TextWrappingModes.NoWrap;

        RectTransform timeRect = RuntimeUI.Rect(panel, "Time");
        RuntimeUI.Place(timeRect, new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(1f, 1f), new Vector2(-24f, -12f), new Vector2(280f, 42f));
        timeText = RuntimeUI.AddText(timeRect, "00:00 / 00:00", 22f,
            TextAlignmentOptions.MidlineRight, new Color(0.83f, 0.86f, 0.96f, 1f));

        BuildTimeline(panel);
        BuildButtons(panel);
    }

    private void BuildTimeline(RectTransform panel)
    {
        RectTransform track = RuntimeUI.Rect(panel, "Timeline");
        timelineTrack = track;
        RuntimeUI.Place(track, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 108f), new Vector2(-50f, 36f));

        // Full-track click/drag area; the track root owns the Slider and the
        // right-click waypoint handler, so events bubble up from this graphic.
        RectTransform hitArea = RuntimeUI.Rect(track, "Hit Area");
        RuntimeUI.Stretch(hitArea);
        Image hitImage = RuntimeUI.AddImage(hitArea, Color.clear, true);
        hitImage.sprite = RuntimeUI.SliderTrackSprite;
        hitImage.type = Image.Type.Sliced;

        RectTransform glow = RuntimeUI.Rect(track, "Glow");
        RuntimeUI.StretchSliderPart(glow, 0f, 0f, 28f);
        Image glowImage = RuntimeUI.AddImage(glow, new Color(0.72f, 0.32f, 1f, 0.16f));
        glowImage.sprite = RuntimeUI.SliderTrackSprite;
        glowImage.type = Image.Type.Sliced;

        // Pure black track without any inner sheen overlay.
        RectTransform background = RuntimeUI.Rect(track, "Background");
        RuntimeUI.StretchSliderPart(background, 0f, 0f, 16f);
        Image backgroundImage = RuntimeUI.AddImage(background, Color.black);
        backgroundImage.sprite = RuntimeUI.SliderTrackSprite;
        backgroundImage.type = Image.Type.Sliced;

        // PinkBlue lava progress fill clipped to the slightly rounded track.
        RectTransform fillArea = RuntimeUI.Rect(track, "Fill Area");
        RuntimeUI.StretchSliderPart(fillArea, 0f, 0f, 16f);
        RectTransform fill = RuntimeUI.Rect(fillArea, "Fill");
        RuntimeUI.Stretch(fill);
        Image fillImage = RuntimeUI.AddImage(fill, Color.white);
        if (LavaLampMaterial.TryApplyPinkBlue(fillImage))
        {
            fillImage.sprite = RuntimeUI.SliderTrackSprite;
            fillImage.type = Image.Type.Sliced;
        }
        else
        {
            fillImage.sprite = RuntimeUI.GradientPillSprite;
            fillImage.type = Image.Type.Filled;
            fillImage.fillMethod = Image.FillMethod.Horizontal;
            fillImage.fillOrigin = (int)Image.OriginHorizontal.Left;
            fillImage.fillAmount = 0f;
        }

        // Subtle ruler ticks over the track.
        RectTransform ticks = RuntimeUI.Rect(track, "Ticks");
        RuntimeUI.Stretch(ticks);
        for (int i = 0; i <= 10; i++)
        {
            RectTransform tick = RuntimeUI.Rect(ticks, "Tick " + i);
            float t = i / 10f;
            tick.anchorMin = tick.anchorMax = new Vector2(t, 0.5f);
            tick.pivot = new Vector2(0.5f, 0.5f);
            tick.anchoredPosition = Vector2.zero;
            bool major = i == 0 || i == 5 || i == 10;
            tick.sizeDelta = new Vector2(major ? 3f : 2f, major ? 12f : 6f);
            Image tickImage = RuntimeUI.AddImage(tick,
                new Color(1f, 1f, 1f, major ? 0.24f : 0.10f));
            tickImage.sprite = RuntimeUI.PillSprite;
        }

        // The handle lives in a full-width container so the slider maps the
        // pointer over the whole track and the orb can sit right on 0% / 100%.
        RectTransform handleArea = RuntimeUI.Rect(track, "Handle Slide Area");
        RuntimeUI.StretchSliderPart(handleArea, 0f, 0f, 36f);
        RectTransform handle = RuntimeUI.Rect(handleArea, "Handle");
        handle.anchorMin = new Vector2(0f, 0f);
        handle.anchorMax = new Vector2(0f, 1f);
        handle.pivot = new Vector2(0.5f, 0.5f);
        handle.anchoredPosition = Vector2.zero;
        handle.sizeDelta = new Vector2(34f, 0f);
        RuntimeUI.DecorateSliderHandle(handle, 34f, out Image halo);

        timeline = track.gameObject.AddComponent<Slider>();
        timeline.fillRect = fill;
        timeline.handleRect = handle;
        timeline.targetGraphic = handle.GetComponent<Image>();
        timeline.minValue = 0f;
        timeline.maxValue = 1f;
        timeline.value = 0f;
        timeline.wholeNumbers = false;
        timeline.direction = Slider.Direction.LeftToRight;
        timeline.navigation = new Navigation { mode = Navigation.Mode.None };

        // Cinematic waypoints are drawn directly on the timeline track and can
        // be added/removed with right-click (see ACEReplayTimelineRightClick).
        RectTransform markers = RuntimeUI.Rect(track, "Waypoints");
        waypointLayer = markers;
        RuntimeUI.Stretch(markers);
        markers.SetAsLastSibling();

        ACEReplayTimelineRightClick rightClick =
            track.gameObject.AddComponent<ACEReplayTimelineRightClick>();
        rightClick.RightClicked = OnTimelineRightClick;

        RuntimeSliderVisuals visuals = track.gameObject.AddComponent<RuntimeSliderVisuals>();
        visuals.Configure(handle, halo, glowImage);
    }

    private void BuildButtons(RectTransform panel)
    {
        RectTransform row = RuntimeUI.Rect(panel, "Actions");
        RuntimeUI.Place(row, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(1440f, 58f));
        HorizontalLayoutGroup layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        // Icon buttons (sprites from Resources/ReplayIcons). The speed
        // readout shows a value, not an action. Every button stays inside the
        // player panel; the Camera button cycles free/player/scene cameras.
        MakeIconButton(row, "Restart", "restart", 78f, false,
            RestartPlayback, out Image _);
        MakeIconButton(row, "Back", "frame", 78f, true,
            () => StepPlaybackFrame(-1), out Image _);
        MakeIconButton(row, "Pause", "pause", 78f, false,
            replayManager.PauseResume, out pauseIcon);
        MakeIconButton(row, "Next", "frame", 78f, false,
            () => StepPlaybackFrame(1), out Image _);
        MakeIconButton(row, "SpeedDown", "speed", 78f, true,
            replayManager.SpeedDown, out Image _);
        speedLabel = MakeReadout(row, "Speed", "1×", 78f);
        MakeIconButton(row, "SpeedUp", "speed", 78f, false,
            replayManager.SpeedUp, out Image _);
        MakeIconButton(row, "Camera", "camera", 78f, false,
            ToggleCameraMode, out cameraIcon);
        MakeIconButton(row, "AddWaypoint", "waypoint_add", 78f, false,
            AddWaypoint, out Image _);
        Button followButton = MakeIconButton(row, "FollowWaypoint", "waypoint_follow",
            78f, false, ToggleFollowWaypoint, out followIcon);
        followButtonImage = followButton.targetGraphic as Image;
        MakeIconButton(row, "RemoveWaypoint", "waypoint_remove", 78f, false,
            RemoveWaypoint, out Image _);
        Button cinematic = MakeIconButton(row, "Cinematic", "cinematic", 78f, false,
            ToggleCinematicMode, out cinematicIcon);
        cinematicButtonImage = cinematic.targetGraphic as Image;
        MakeIconButton(row, "HideUI", "eye", 78f, false,
            ToggleVisibility, out Image _);
        MakeIconButton(row, "Exit", "exit", 78f, false,
            ExitToMenu, out Image _);
    }

    private static readonly Dictionary<string, Sprite> iconCache =
        new Dictionary<string, Sprite>(StringComparer.Ordinal);

    private static Sprite LoadIcon(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (iconCache.TryGetValue(name, out Sprite sprite)) return sprite;
        Texture2D texture = Resources.Load<Texture2D>("ReplayIcons/" + name);
        if (texture == null && name == "waypoint_follow")
            texture = BuildFollowIconTexture();
        if (texture != null)
            sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f));
        iconCache[name] = sprite;
        return sprite;
    }

    /// <summary>Procedural fallback target/crosshair glyph for follow waypoints.</summary>
    private static Texture2D BuildFollowIconTexture()
    {
        const int size = 64;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "waypoint_follow";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        Color[] pixels = new Color[size * size];
        Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 offset = new Vector2(x, y) - center;
                float radius = offset.magnitude;
                bool ring = radius >= 17f && radius <= 23f;
                bool dot = radius <= 6f;
                bool ticks = radius >= 26f && radius <= 31f &&
                             (Mathf.Abs(offset.x) <= 2.2f || Mathf.Abs(offset.y) <= 2.2f);
                pixels[y * size + x] = ring || dot || ticks
                    ? Color.white
                    : new Color(0f, 0f, 0f, 0f);
            }
        }
        texture.SetPixels(pixels);
        texture.Apply();
        return texture;
    }

    private static Button MakeIconButton(Transform parent, string name, string icon,
        float width, bool flipX, UnityEngine.Events.UnityAction action, out Image iconImage)
    {
        RectTransform rect = RuntimeUI.Rect(parent, name);
        rect.sizeDelta = new Vector2(width, 58f);
        LayoutElement element = rect.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = width;
        element.minWidth = width;
        element.flexibleWidth = 0f;
        element.preferredHeight = 58f;
        element.minHeight = 58f;
        element.flexibleHeight = 0f;
        Button button = RuntimeUI.AddButton(rect, string.Empty, 20f,
            ButtonBaseColor, out TextMeshProUGUI label);
        label.gameObject.SetActive(false);

        RectTransform iconRect = RuntimeUI.Rect(rect, "Icon");
        RuntimeUI.Place(iconRect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(54f, 54f));
        iconImage = iconRect.gameObject.AddComponent<Image>();
        iconImage.sprite = LoadIcon(icon);
        iconImage.preserveAspect = true;
        iconImage.raycastTarget = false;
        // Adopt the existing replay icon: it gets the same PinkBlue lava tint
        // and one-shot spin on hover as every other menu button icon.
        MenuButtonHover hover = MenuButtonHover.Ensure(button, null, true);
        if (hover != null) hover.AttachExistingIcon(54f);
        if (flipX) iconRect.localScale = new Vector3(-1f, 1f, 1f);

        if (action != null) button.onClick.AddListener(action);
        return button;
    }

    private static TextMeshProUGUI MakeReadout(Transform parent, string name, string text,
        float width)
    {
        RectTransform rect = RuntimeUI.Rect(parent, name);
        rect.sizeDelta = new Vector2(width, 58f);
        LayoutElement element = rect.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = width;
        element.minWidth = width;
        element.flexibleWidth = 0f;
        element.preferredHeight = 58f;
        element.minHeight = 58f;
        element.flexibleHeight = 0f;
        RuntimeUI.AddRoundedPanel(rect, new Color(0.03f, 0.04f, 0.09f, 0.72f), false);
        RectTransform labelRect = RuntimeUI.Rect(rect, "Label");
        RuntimeUI.Stretch(labelRect, 4f, 4f, 4f, 4f);
        return RuntimeUI.AddText(labelRect, text, 23f, TextAlignmentOptions.Center, Color.white);
    }

    private void SetupFreeCamera()
    {
        Camera camera = replayManager.ReplayCamera;
        if (camera == null) return;
        freeCamera = camera.GetComponent<ACEReplayFreeCamera>();
        if (freeCamera == null) freeCamera = camera.gameObject.AddComponent<ACEReplayFreeCamera>();
        freeCamera.TimelineManager = replayManager;
        freeCamera.TimelineOffset = GetSegmentStartTime();
        freeCamera.SegmentIndex = segmentIndex;
        freeCamera.enabled = true;
    }

    private Camera FindActiveSceneCamera()
    {
        Camera[] cameras = Camera.allCameras;
        Camera best = null;
        for (int i = 0; i < cameras.Length; i++)
        {
            Camera camera = cameras[i];
            if (camera == null || !camera.enabled) continue;
            if (replayManager != null && camera == replayManager.ReplayCamera) continue;
            if (best == null || camera.depth > best.depth) best = camera;
        }
        return best;
    }

    private void AddWaypoint()
    {
        if (replayManager == null) return;
        if (freeCamera == null) SetupFreeCamera();
        if (freeCamera == null) return;

        // Adding a waypoint never moves or changes the camera. It only reads
        // the pose of whichever camera is currently viewed.
        CaptureActiveCameraPose(out Vector3 position, out Quaternion rotation,
            out float fieldOfView, out float orthographicSize);
        float time = Mathf.Clamp(GetCurrentGlobalTime(), 0f, GetTotalDuration());
        freeCamera.AddWaypoint(time, position, rotation, fieldOfView, orthographicSize);
        SyncWaypointMarkers();
        UpdateLabels();
    }

    private void RemoveWaypoint()
    {
        if (freeCamera == null) return;
        if (freeCamera.RemoveNearestWaypoint())
        {
            SyncWaypointMarkers();
            UpdateLabels();
        }
    }

    /// <summary>
    /// Adds a special follow-framing waypoint at the current global time, or
    /// removes the active one at this moment to toggle follow mode off again.
    /// Switches the viewer into the replay/cinematic camera without resetting
    /// playback time or play state.
    /// </summary>
    private void ToggleFollowWaypoint()
    {
        if (replayManager == null || !replayManager.ReplayMode()) return;
        if (freeCamera == null) SetupFreeCamera();
        if (freeCamera == null) return;

        float time = GetCurrentGlobalTime();
        bool wasCinematic = freeCamera.CinematicMode &&
                            cameraMode == ACEReplayCameraMode.Free;
        float toggleWindow = Mathf.Max(0.08f, replayManager.ReplaySampleInterval * 1.5f);
        if (wasCinematic &&
            freeCamera.TryGetActiveFollowAnchor(time, out ACEReplayFreeCamera.CinematicWaypoint anchor) &&
            Mathf.Abs(anchor.Time - time) <= toggleWindow)
        {
            if (freeCamera.RemoveWaypointNear(anchor.Time, 0.002f))
            {
                SyncWaypointMarkers();
                UpdateLabels();
                return;
            }
        }

        // Capture the currently visible framing before switching cameras.
        CaptureActiveCameraPose(out Vector3 position, out Quaternion rotation,
            out float fieldOfView, out float orthographicSize);
        if (!wasCinematic)
            EnterCinematicCamera();
        freeCamera.AddFollowWaypoint(time, position, rotation, fieldOfView, orthographicSize);
        SyncWaypointMarkers();
        UpdateLabels();
    }

    private void CaptureActiveCameraPose(out Vector3 position, out Quaternion rotation,
        out float fieldOfView, out float orthographicSize)
    {
        Camera source = null;
        if (cameraMode == ACEReplayCameraMode.Scene)
            source = FindActiveSceneCamera();
        if (source == null && replayManager != null)
            source = replayManager.ReplayCamera;
        if (source == null && freeCamera != null)
            source = freeCamera.GetComponent<Camera>();

        if (source != null)
        {
            position = source.transform.position;
            rotation = source.transform.rotation;
            fieldOfView = source.fieldOfView;
            orthographicSize = source.orthographicSize;
            return;
        }

        if (freeCamera != null)
        {
            position = freeCamera.transform.position;
            rotation = freeCamera.transform.rotation;
        }
        else
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
        }
        fieldOfView = 60f;
        orthographicSize = 5f;
    }

    private float GetTotalDuration()
    {
        return clip != null ? Mathf.Max(0f, clip.GetTotalDuration()) : 0f;
    }

    private float GetSegmentStartTime()
    {
        return clip != null ? clip.GetSegmentStartTime(segmentIndex) : 0f;
    }

    private float GetCurrentGlobalTime()
    {
        if (replayManager == null) return 0f;
        float total = GetTotalDuration();
        return Mathf.Clamp(GetSegmentStartTime() +
            Mathf.Max(0f, replayManager.CurrentReplayTime), 0f, total);
    }

    private float GetSegmentDuration(int index)
    {
        ACEReplaySceneSegmentData segment = clip != null ? clip.GetSegment(index) : null;
        return segment != null ? Mathf.Max(0f, segment.duration) : 0f;
    }

    private int LocalTimeToFrame(int index, float localTime)
    {
        ACEReplaySceneSegmentData segment = clip != null ? clip.GetSegment(index) : null;
        if (segment == null) return 0;
        float interval = Mathf.Max(0.01f, segment.sampleInterval);
        float duration = Mathf.Max(0f, segment.duration);
        int frameCount = Mathf.Max(1, Mathf.RoundToInt(duration / interval) + 1);
        int frame = Mathf.Clamp(
            Mathf.RoundToInt(Mathf.Max(0f, localTime) / interval), 0, frameCount - 1);
        if (index == segmentIndex && replayManager != null)
            frame = Mathf.Min(frame, Mathf.Max(0, replayManager.GetReplayLength() - 1));
        return frame;
    }

    private void MapGlobalTimeToSegment(float globalTime, out int targetSegment,
        out float localTime)
    {
        int count = clip != null ? Mathf.Max(1, clip.SegmentCount) : 1;
        float start = 0f;
        for (int i = 0; i < count; i++)
        {
            float duration = GetSegmentDuration(i);
            bool last = i == count - 1;
            if (globalTime < start + duration || last)
            {
                targetSegment = i;
                localTime = Mathf.Clamp(globalTime - start, 0f, duration);
                return;
            }
            start += duration;
        }
        targetSegment = count - 1;
        localTime = 0f;
    }

    private void RequestSeekSegment(int targetSegment, float localTime)
    {
        if (targetSegment < 0 || targetSegment >= (clip != null ? clip.SegmentCount : 1))
            return;
        if (targetSegment == segmentIndex)
        {
            replayManager.SeekToFrame(LocalTimeToFrame(targetSegment, localTime));
            return;
        }
        seekSegment?.Invoke(targetSegment, Mathf.Max(0f, localTime));
    }

    private void StepPlaybackFrame(int delta)
    {
        if (replayManager == null || clip == null) return;
        int current = replayManager.CurrentFrameIndex;
        int target = current + delta;
        int length = Mathf.Max(1, replayManager.GetReplayLength());
        if (target < 0)
        {
            if (segmentIndex > 0)
                RequestSeekSegment(segmentIndex - 1, GetSegmentDuration(segmentIndex - 1));
            else
                replayManager.SeekToFrame(0);
            return;
        }
        if (target >= length)
        {
            if (segmentIndex + 1 < clip.SegmentCount)
                RequestSeekSegment(segmentIndex + 1, 0f);
            else
                replayManager.SeekToFrame(length - 1);
            return;
        }
        replayManager.SeekToFrame(target);
    }

    private void RestartPlayback()
    {
        if (replayManager == null || clip == null) return;
        if (segmentIndex == 0)
        {
            replayManager.SeekToFrame(0);
            return;
        }
        int targetSegment;
        float localTime;
        MapGlobalTimeToSegment(0f, out targetSegment, out localTime);
        RequestSeekSegment(targetSegment, localTime);
    }

    private void OnTimelineRightClick(float normalized)
    {
        if (replayManager == null) return;
        if (freeCamera == null) SetupFreeCamera();
        if (freeCamera == null) return;

        float duration = GetTotalDuration();
        float time = Mathf.Clamp01(normalized) * duration;
        float width = timelineTrack != null ? timelineTrack.rect.width : 0f;
        float tolerance = width > 1f
            ? duration * 14f / width
            : Mathf.Max(0.05f, duration * 0.02f);
        tolerance = Mathf.Max(0.04f, tolerance);

        // Right-clicking an existing marker removes it; right-clicking empty
        // track adds a regular waypoint at that moment using the current camera
        // pose. Neither path seeks, moves or switches the camera.
        if (freeCamera.RemoveWaypointNear(time, tolerance))
        {
            SyncWaypointMarkers();
            UpdateLabels();
            return;
        }

        // A pose captured in this scene cannot be applied to another scene
        // segment; only remove existing markers across the whole timeline.
        MapGlobalTimeToSegment(time, out int targetSegment, out _);
        if (targetSegment != segmentIndex) return;

        CaptureActiveCameraPose(out Vector3 position, out Quaternion rotation,
            out float fieldOfView, out float orthographicSize);
        freeCamera.AddWaypoint(time, position, rotation, fieldOfView, orthographicSize);
        SyncWaypointMarkers();
        UpdateLabels();
    }

    private void SyncWaypointMarkers()
    {
        lastWaypointRevision = freeCamera != null ? freeCamera.WaypointRevision : -1;
        UpdateWaypointMarkers();
    }

    private void UpdateWaypointMarkers()
    {
        if (waypointLayer == null) return;
        int count = freeCamera != null ? freeCamera.WaypointCount : 0;
        while (waypointMarkers.Count < count)
            waypointMarkers.Add(CreateWaypointMarker(waypointMarkers.Count));

        var points = freeCamera != null ? freeCamera.Waypoints : null;
        float duration = GetTotalDuration();
        for (int i = 0; i < waypointMarkers.Count; i++)
        {
            WaypointMarkerView marker = waypointMarkers[i];
            bool active = i < count && points != null;
            if (marker.Root.gameObject.activeSelf != active)
                marker.Root.gameObject.SetActive(active);
            if (!active) continue;

            bool special = points[i].FollowFraming;
            if (marker.Special != special)
            {
                marker.Special = special;
                if (marker.Halo != null)
                    marker.Halo.color = special
                        ? new Color(0.25f, 0.85f, 1f, 0.42f)
                        : new Color(1f, 0.30f, 0.85f, 0.35f);
                if (marker.Diamond != null)
                    marker.Diamond.color = special
                        ? new Color(0.35f, 0.90f, 1f, 1f)
                        : new Color(1f, 0.42f, 0.92f, 1f);
                if (marker.Core != null)
                    marker.Core.color = special
                        ? new Color(0.90f, 0.98f, 1f, 1f) : Color.white;
                marker.Root.localScale = special ? new Vector3(1.08f, 1.08f, 1f) : Vector3.one;
            }

            float normalized = duration > 0.0001f
                ? Mathf.Clamp01(points[i].Time / duration) : 0f;
            marker.Root.anchorMin = new Vector2(normalized, 0.5f);
            marker.Root.anchorMax = new Vector2(normalized, 0.5f);
            marker.Root.anchoredPosition = Vector2.zero;
        }
    }

    private WaypointMarkerView CreateWaypointMarker(int index)
    {
        RectTransform marker = RuntimeUI.Rect(waypointLayer, "Waypoint " + index);
        marker.anchorMin = marker.anchorMax = new Vector2(0f, 0.5f);
        marker.pivot = new Vector2(0.5f, 0.5f);
        marker.sizeDelta = new Vector2(24f, 24f);
        marker.anchoredPosition = Vector2.zero;

        RectTransform halo = RuntimeUI.Rect(marker, "Halo");
        RuntimeUI.Place(halo, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(24f, 24f));
        Image haloImage = RuntimeUI.AddImage(halo, new Color(1f, 0.30f, 0.85f, 0.35f));
        haloImage.sprite = RuntimeUI.CircleSprite;

        RectTransform diamond = RuntimeUI.Rect(marker, "Diamond");
        RuntimeUI.Place(diamond, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(15f, 15f));
        diamond.localRotation = Quaternion.Euler(0f, 0f, 45f);
        Image diamondImage = RuntimeUI.AddImage(diamond, new Color(1f, 0.42f, 0.92f, 1f));
        diamondImage.sprite = RuntimeUI.RoundedRectSprite;

        RectTransform core = RuntimeUI.Rect(marker, "Core");
        RuntimeUI.Place(core, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(6f, 6f));
        Image coreImage = RuntimeUI.AddImage(core, Color.white);
        coreImage.sprite = RuntimeUI.CircleSprite;

        return new WaypointMarkerView
        {
            Root = marker,
            Halo = haloImage,
            Diamond = diamondImage,
            Core = coreImage,
            Special = false
        };
    }

    private void ToggleCinematicMode()
    {
        if (replayManager == null) return;
        if (freeCamera == null) SetupFreeCamera();
        if (freeCamera == null) return;

        if (freeCamera.CinematicMode)
        {
            freeCamera.SetCinematicActive(false);
            UpdateLabels();
            return;
        }

        // Cinematic mode always uses the replay camera, starts from the first
        // frame of this segment and plays forward along the waypoints.
        EnterCinematicCamera();
        replayManager.SeekToFrame(0);
        if (replayManager.IsPaused) replayManager.PauseResume();
        UpdateLabels();
    }

    private void EnterCinematicCamera()
    {
        if (replayManager == null) return;
        if (freeCamera == null) SetupFreeCamera();
        cameraMode = ACEReplayCameraMode.Free;
        replayManager.UseReplayCamera();
        if (freeCamera != null)
        {
            freeCamera.enabled = true;
            freeCamera.FollowPlayer = false;
            freeCamera.SetCinematicActive(true);
        }
    }

    private void OnTimelineChanged(float globalTime)
    {
        if (replayManager == null || !replayManager.ReplayMode() || clip == null) return;
        globalTime = Mathf.Clamp(globalTime, 0f, GetTotalDuration());
        int targetSegment;
        float localTime;
        MapGlobalTimeToSegment(globalTime, out targetSegment, out localTime);
        if (targetSegment == segmentIndex)
            replayManager.SeekToFrame(LocalTimeToFrame(targetSegment, localTime));
        else
            seekSegment?.Invoke(targetSegment, localTime);
    }

    private void ToggleCameraMode()
    {
        if (replayManager == null) return;
        // Cycle: Free -> Player (follows the player) -> each scene camera -> Free.
        // This folds the former next-camera button into one Camera control.
        if (cameraMode == ACEReplayCameraMode.Free)
        {
            ApplyCameraMode(ACEReplayCameraMode.Player);
        }
        else if (cameraMode == ACEReplayCameraMode.Player)
        {
            if (replayManager.SceneCameraCount > 0)
                ApplyCameraMode(ACEReplayCameraMode.Scene);
            else
                ApplyCameraMode(ACEReplayCameraMode.Free);
        }
        else
        {
            int current = replayManager.SelectedSceneCamera;
            if (replayManager.SceneCameraCount > 1 &&
                replayManager.SelectNextSceneCamera() &&
                replayManager.SelectedSceneCamera > current)
            {
                cameraMode = ACEReplayCameraMode.Scene;
                if (freeCamera != null) freeCamera.enabled = false;
            }
            else
            {
                ApplyCameraMode(ACEReplayCameraMode.Free);
            }
        }
        UpdateLabels();
    }

    private void ApplyCameraMode(ACEReplayCameraMode mode, int preferredSceneCamera = 0)
    {
        if (freeCamera != null) freeCamera.SetCinematicActive(false);
        cameraMode = mode;
        if (mode == ACEReplayCameraMode.Scene)
        {
            if (replayManager.SceneCameraCount > 0)
            {
                int index = Mathf.Clamp(preferredSceneCamera, 0,
                    replayManager.SceneCameraCount - 1);
                if (replayManager.SelectSceneCamera(index))
                {
                    if (freeCamera != null)
                    {
                        freeCamera.FollowPlayer = false;
                        freeCamera.enabled = false;
                    }
                    return;
                }
            }
            cameraMode = ACEReplayCameraMode.Player;
        }

        replayManager.UseReplayCamera();
        if (freeCamera != null)
        {
            freeCamera.enabled = true;
            freeCamera.FollowPlayer = cameraMode == ACEReplayCameraMode.Player;
        }
    }

    /// <summary>Snapshots current playback presentation for a segment transition.</summary>
    public ACEReplayPlaybackState CaptureState()
    {
        return new ACEReplayPlaybackState
        {
            segmentIndex = segmentIndex,
            speedIndex = replayManager != null ? replayManager.SpeedIndex : 2,
            playing = replayManager != null && replayManager.ReplayMode() &&
                      !replayManager.IsPaused,
            uiVisible = canvasRoot == null || canvasRoot.activeSelf,
            cameraMode = cameraMode,
            selectedSceneCamera = replayManager != null ? replayManager.SelectedSceneCamera : -1,
            cinematicMode = freeCamera != null && freeCamera.CinematicMode,
            localTime = replayManager != null ? Mathf.Max(0f, replayManager.CurrentReplayTime) : 0f,
            waypoints = freeCamera != null
                ? freeCamera.ExportWaypoints()
                : Array.Empty<ACEReplayFreeCamera.CinematicWaypoint>()
        };
    }

    private void ExitToMenu()
    {
        if (exitAction != null) exitAction();
    }

    public void RequestExit() { ExitToMenu(); }

    public void ToggleVisibility()
    {
        if (canvasRoot == null) return;
        bool show = !canvasRoot.activeSelf;
        canvasRoot.SetActive(show);
        if (show) UiNavigation.SelectFirstIn(canvasRoot);
    }

    private void SyncTimelineToReplay()
    {
        if (timeline == null || clip == null) return;
        float total = Mathf.Max(0.001f, GetTotalDuration());
        if (Mathf.Abs(timeline.maxValue - total) > 0.0001f)
            timeline.maxValue = total;
        timeline.SetValueWithoutNotify(Mathf.Clamp(GetCurrentGlobalTime(), 0f, total));
    }

    private void Update()
    {
        if (replayManager == null || !replayManager.ReplayMode()) return;
        SyncTimelineToReplay();
        if (freeCamera != null && freeCamera.WaypointRevision != lastWaypointRevision)
            SyncWaypointMarkers();
        UpdateLabels();
    }

    private void UpdateLabels()
    {
        if (replayManager == null) return;
        if (pauseIcon != null)
        {
            Sprite icon = LoadIcon(replayManager.IsPaused ? "play" : "pause");
            if (icon != null) pauseIcon.sprite = icon;
        }
        if (speedLabel != null)
            speedLabel.text = replayManager.CurrentSpeed.ToString("0.##") + "×";
        bool cinematicActive = freeCamera != null && freeCamera.CinematicMode;
        if (cinematicActive != cinematicWasActive)
        {
            cinematicWasActive = cinematicActive;
            if (cinematicButtonImage != null)
            {
                cinematicButtonImage.color = cinematicActive
                    ? CinematicActiveColor : ButtonBaseColor;
            }
            if (cinematicIcon != null)
            {
                cinematicIcon.color = cinematicActive
                    ? CinematicActiveIcon : Color.white;
            }
        }
        if (followButtonImage != null)
        {
            bool followFraming = cinematicActive && freeCamera != null &&
                                 freeCamera.IsFollowFramingActive;
            followButtonImage.color = followFraming ? FollowActiveColor : ButtonBaseColor;
            if (followIcon != null)
                followIcon.color = followFraming ? FollowActiveIcon : Color.white;
        }
        if (cameraIcon != null)
        {
            // White = follows the player, grey = free camera, blue = scene camera.
            cameraIcon.color = cinematicActive ? CinematicActiveIcon
                : cameraMode == ACEReplayCameraMode.Player ? Color.white
                : cameraMode == ACEReplayCameraMode.Scene ? new Color(0.55f, 0.8f, 1f)
                : new Color(0.62f, 0.62f, 0.68f);
        }
        if (titleText != null) titleText.text = clip != null ? clip.title : Localization.T("Реплей ACE");

        if (timeText != null)
        {
            float current = GetCurrentGlobalTime();
            int waypoints = freeCamera != null ? freeCamera.WaypointCount : 0;
            string suffix = waypoints > 0 ? "   ◆ " + waypoints : string.Empty;
            timeText.text = FormatTime(current) + " / " + FormatTime(GetTotalDuration()) + suffix;
        }
    }

    private static string FormatTime(float seconds)
    {
        int total = Mathf.Max(0, Mathf.FloorToInt(seconds));
        return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
    }
}

/// <summary>
/// Forwards right-clicks on the replay timeline track as a normalized 0..1
/// position so cinematic waypoints can be added/removed directly there.
/// </summary>
internal sealed class ACEReplayTimelineRightClick : MonoBehaviour, IPointerClickHandler
{
    public Action<float> RightClicked;

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData == null || eventData.button != PointerEventData.InputButton.Right)
            return;
        RectTransform rect = transform as RectTransform;
        if (rect == null) return;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect,
                eventData.position, eventData.pressEventCamera, out Vector2 local))
            return;
        float width = rect.rect.width;
        if (width <= 0.001f) return;
        float normalized = Mathf.Clamp01((local.x - rect.rect.xMin) / width);
        RightClicked?.Invoke(normalized);
    }
}
