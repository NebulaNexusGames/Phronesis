using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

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
    private GameObject canvasRoot;
    private Slider timeline;
    private TMP_Text titleText;
    private TMP_Text timeText;
    private RectTransform timelineTrack;
    private RectTransform waypointLayer;
    private readonly List<RectTransform> waypointMarkers = new List<RectTransform>();
    private int lastWaypointRevision = -1;
    private Image pauseIcon;
    private TMP_Text speedLabel;
    private Image cameraIcon;
    private Image cinematicButtonImage;
    private Image cinematicIcon;
    private ACEReplayFreeCamera freeCamera;
    private bool cinematicWasActive;

    private enum CameraMode { Free, Player, Scene }
    private CameraMode cameraMode;
    private bool initialized;

    public static ACEReplayPlaybackUI Create(ACEReplay.ReplayManager manager,
        ACEReplayClipData replayClip, Action onExit)
    {
        return Create(manager, replayClip, 0, onExit);
    }

    public static ACEReplayPlaybackUI Create(ACEReplay.ReplayManager manager,
        ACEReplayClipData replayClip, int replaySegmentIndex, Action onExit)
    {
        if (manager == null || replayClip == null) return null;
        GameObject canvas = RuntimeUI.CreateCanvas("[Phronesis ACE Replay Controls]", 1400);
        ACEReplayPlaybackUI ui = canvas.AddComponent<ACEReplayPlaybackUI>();
        ui.Initialize(manager, replayClip, replaySegmentIndex, onExit);
        return ui;
    }

    private void Initialize(ACEReplay.ReplayManager manager,
        ACEReplayClipData replayClip, int replaySegmentIndex, Action onExit)
    {
        if (initialized) return;
        initialized = true;
        replayManager = manager;
        clip = replayClip;
        segmentIndex = replaySegmentIndex;
        exitAction = onExit;
        canvasRoot = gameObject;
        BuildUi();
        replayManager.SetReplayUI(timeline, canvasRoot);

        replayManager.EnterReplayMode();
        if (!replayManager.ReplayMode())
        {
            Destroy(canvasRoot);
            return;
        }

        SetupFreeCamera();
        ApplyCameraMode(CameraMode.Player);
        timeline.onValueChanged.AddListener(OnTimelineChanged);
        replayManager.PauseResume();
        UpdateLabels();
        lastWaypointRevision = freeCamera != null ? freeCamera.WaypointRevision : -1;
        UpdateWaypointMarkers();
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

        RectTransform background = RuntimeUI.Rect(track, "Background");
        RuntimeUI.StretchSliderPart(background, 0f, 0f, 16f);
        Image backgroundImage = RuntimeUI.AddImage(background,
            new Color(0.02f, 0.025f, 0.06f, 0.92f));
        backgroundImage.sprite = RuntimeUI.SliderTrackSprite;
        backgroundImage.type = Image.Type.Sliced;

        RectTransform trackSheen = RuntimeUI.Rect(background, "Sheen");
        RuntimeUI.Stretch(trackSheen, 5f, 7f, 5f, 2f);
        Image sheenImage = RuntimeUI.AddImage(trackSheen, new Color(1f, 1f, 1f, 0.06f));
        sheenImage.sprite = RuntimeUI.SliderTrackSprite;
        sheenImage.type = Image.Type.Sliced;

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
            () => replayManager.SeekToFrame(0), out Image _);
        MakeIconButton(row, "Back", "frame", 78f, true,
            () => replayManager.SeekToFrame(replayManager.CurrentFrameIndex - 1), out Image _);
        MakeIconButton(row, "Pause", "pause", 78f, false,
            replayManager.PauseResume, out pauseIcon);
        MakeIconButton(row, "Next", "frame", 78f, false,
            () => replayManager.SeekToFrame(replayManager.CurrentFrameIndex + 1), out Image _);
        MakeIconButton(row, "SpeedDown", "speed", 78f, true,
            replayManager.SpeedDown, out Image _);
        speedLabel = MakeReadout(row, "Speed", "1×", 78f);
        MakeIconButton(row, "SpeedUp", "speed", 78f, false,
            replayManager.SpeedUp, out Image _);
        MakeIconButton(row, "Camera", "camera", 78f, false,
            ToggleCameraMode, out cameraIcon);
        MakeIconButton(row, "AddWaypoint", "waypoint_add", 78f, false,
            AddWaypoint, out Image _);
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
        if (iconCache.TryGetValue(name, out Sprite sprite)) return sprite;
        Texture2D texture = Resources.Load<Texture2D>("ReplayIcons/" + name);
        if (texture != null)
            sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f));
        iconCache[name] = sprite;
        return sprite;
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
            new Color(0.23f, 0.25f, 0.39f, 1f), out TextMeshProUGUI label);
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
        float time = Mathf.Clamp(replayManager.CurrentReplayTime, 0f,
            GetReplayDuration());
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

    private void CaptureActiveCameraPose(out Vector3 position, out Quaternion rotation,
        out float fieldOfView, out float orthographicSize)
    {
        Camera source = null;
        if (cameraMode == CameraMode.Scene)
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

    private float GetReplayDuration()
    {
        if (replayManager == null) return 0f;
        int frames = Mathf.Max(0, replayManager.GetReplayLength());
        float interval = Mathf.Max(0.01f, replayManager.ReplaySampleInterval);
        return Mathf.Max(0f, (frames - 1) * interval);
    }

    private void OnTimelineRightClick(float normalized)
    {
        if (replayManager == null) return;
        if (freeCamera == null) SetupFreeCamera();
        if (freeCamera == null) return;

        float duration = GetReplayDuration();
        float time = Mathf.Clamp01(normalized) * duration;
        float width = timelineTrack != null ? timelineTrack.rect.width : 0f;
        float tolerance = width > 1f
            ? duration * 14f / width
            : Mathf.Max(0.05f, duration * 0.02f);
        tolerance = Mathf.Max(0.04f, tolerance);

        // Right-clicking an existing marker removes it; right-clicking empty
        // track adds a waypoint at that moment using the current camera pose.
        // Neither path seeks, moves or switches the camera.
        if (freeCamera.RemoveWaypointNear(time, tolerance))
        {
            SyncWaypointMarkers();
            UpdateLabels();
            return;
        }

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
        float duration = GetReplayDuration();
        for (int i = 0; i < waypointMarkers.Count; i++)
        {
            RectTransform marker = waypointMarkers[i];
            bool active = i < count && points != null;
            if (marker.gameObject.activeSelf != active)
                marker.gameObject.SetActive(active);
            if (!active) continue;

            float normalized = duration > 0.0001f
                ? Mathf.Clamp01(points[i].Time / duration) : 0f;
            marker.anchorMin = new Vector2(normalized, 0.5f);
            marker.anchorMax = new Vector2(normalized, 0.5f);
            marker.anchoredPosition = Vector2.zero;
        }
    }

    private RectTransform CreateWaypointMarker(int index)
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
        return marker;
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

        // Cinematic mode always uses the replay camera, starts from the very
        // beginning of the timeline and plays forward along the waypoints.
        cameraMode = CameraMode.Free;
        replayManager.UseReplayCamera();
        freeCamera.enabled = true;
        freeCamera.FollowPlayer = false;
        freeCamera.SetCinematicActive(true);
        replayManager.SeekToFrame(0);
        if (replayManager.IsPaused) replayManager.PauseResume();
        UpdateLabels();
    }

    private void OnTimelineChanged(float value)
    {
        if (replayManager != null && replayManager.ReplayMode())
            replayManager.SeekToFrame(Mathf.RoundToInt(value));
    }

    private void ToggleCameraMode()
    {
        if (replayManager == null) return;
        // Cycle: Free -> Player (follows the player) -> each scene camera -> Free.
        // This folds the former next-camera button into one Camera control.
        if (cameraMode == CameraMode.Free)
        {
            ApplyCameraMode(CameraMode.Player);
        }
        else if (cameraMode == CameraMode.Player)
        {
            if (replayManager.SceneCameraCount > 0)
            {
                ApplyCameraMode(CameraMode.Scene);
            }
            else
            {
                ApplyCameraMode(CameraMode.Free);
            }
        }
        else
        {
            int current = replayManager.SelectedSceneCamera;
            if (replayManager.SceneCameraCount > 1 &&
                replayManager.SelectNextSceneCamera() &&
                replayManager.SelectedSceneCamera > current)
            {
                cameraMode = CameraMode.Scene;
                if (freeCamera != null) freeCamera.enabled = false;
            }
            else
            {
                ApplyCameraMode(CameraMode.Free);
            }
        }
        UpdateLabels();
    }

    private void ApplyCameraMode(CameraMode mode)
    {
        if (freeCamera != null) freeCamera.SetCinematicActive(false);
        cameraMode = mode;
        if (mode == CameraMode.Scene)
        {
            if (replayManager.SceneCameraCount > 0 && replayManager.SelectSceneCamera(0))
            {
                if (freeCamera != null) freeCamera.enabled = false;
                return;
            }
            cameraMode = CameraMode.Player;
        }

        replayManager.UseReplayCamera();
        if (freeCamera != null)
        {
            freeCamera.enabled = true;
            freeCamera.FollowPlayer = cameraMode == CameraMode.Player;
        }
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

    private void Update()
    {
        if (replayManager == null || !replayManager.ReplayMode()) return;
        if (timeline != null)
            timeline.SetValueWithoutNotify(replayManager.CurrentFrameIndex);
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
                    ? new Color(0.55f, 0.25f, 0.78f, 1f)
                    : new Color(0.23f, 0.25f, 0.39f, 1f);
            }
            if (cinematicIcon != null)
            {
                cinematicIcon.color = cinematicActive
                    ? new Color(1f, 0.45f, 0.9f) : Color.white;
            }
        }
        if (cameraIcon != null)
        {
            // White = follows the player, grey = free camera, blue = scene camera.
            cameraIcon.color = cinematicActive ? new Color(1f, 0.45f, 0.9f)
                : cameraMode == CameraMode.Player ? Color.white
                : cameraMode == CameraMode.Scene ? new Color(0.55f, 0.8f, 1f)
                : new Color(0.62f, 0.62f, 0.68f);
        }
        if (titleText != null) titleText.text = clip != null ? clip.title : Localization.T("Реплей ACE");

        if (timeText != null)
        {
            ACEReplaySceneSegmentData segment = clip != null
                ? clip.GetSegment(segmentIndex) : null;
            float interval = segment != null ? segment.sampleInterval : 0.2f;
            float offset = clip != null ? clip.GetSegmentStartTime(segmentIndex) : 0f;
            float current = offset + replayManager.CurrentFrameIndex * interval;
            int waypoints = freeCamera != null ? freeCamera.WaypointCount : 0;
            string suffix = waypoints > 0 ? "   ◆ " + waypoints : string.Empty;
            timeText.text = FormatTime(current) + " / " + FormatTime(clip != null ? clip.duration : 0f) + suffix;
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
