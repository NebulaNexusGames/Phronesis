using System;
using TMPro;
using UnityEngine;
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
    private TMP_Text pauseLabel;
    private TMP_Text speedLabel;
    private TMP_Text cameraLabel;
    private ACEReplayFreeCamera freeCamera;
    private bool freeCameraSelected = true;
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
        freeCameraSelected = true;
        replayManager.UseReplayCamera();
        timeline.onValueChanged.AddListener(OnTimelineChanged);
        replayManager.PauseResume();
        UpdateLabels();
        UiNavigation.SelectFirstIn(canvasRoot);
    }

    private void BuildUi()
    {
        RectTransform backdrop = RuntimeUI.Rect(canvasRoot.transform, "Controls");
        RuntimeUI.Stretch(backdrop);
        RectTransform panel = RuntimeUI.Rect(backdrop, "Panel");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(1480f, 190f));
        RuntimeUI.AddImage(panel, new Color(0.035f, 0.045f, 0.08f, 0.93f), true);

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
        RuntimeUI.Place(track, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 104f), new Vector2(-50f, 18f));
        Image background = RuntimeUI.AddImage(track, new Color(0.19f, 0.21f, 0.30f, 1f), true);

        RectTransform fill = RuntimeUI.Rect(track, "Fill");
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = Vector2.one;
        fill.offsetMin = Vector2.zero;
        fill.offsetMax = Vector2.zero;
        Image fillImage = RuntimeUI.AddImage(fill, new Color(0.85f, 0.20f, 0.90f, 1f), false);

        RectTransform handle = RuntimeUI.Rect(track, "Handle");
        handle.sizeDelta = new Vector2(22f, 34f);
        Image handleImage = RuntimeUI.AddImage(handle, Color.white, true);

        timeline = track.gameObject.AddComponent<Slider>();
        timeline.minValue = 0f;
        timeline.maxValue = 1f;
        timeline.value = 0f;
        timeline.wholeNumbers = false;
        timeline.direction = Slider.Direction.LeftToRight;
        timeline.targetGraphic = handleImage;
        timeline.fillRect = fill;
        timeline.handleRect = handle;
        timeline.navigation = new Navigation { mode = Navigation.Mode.None };
        background.raycastTarget = true;
        fillImage.raycastTarget = false;
    }

    private void BuildButtons(RectTransform panel)
    {
        RectTransform row = RuntimeUI.Rect(panel, "Actions");
        RuntimeUI.Place(row, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(1420f, 58f));
        HorizontalLayoutGroup layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = false;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;

        MakeButton(row, "Restart", Localization.T("Сначала"), 116f, () => replayManager.SeekToFrame(0));
        MakeButton(row, "Back", "‹", 66f,
            () => replayManager.SeekToFrame(replayManager.CurrentFrameIndex - 1));
        Button pause = MakeButton(row, "Pause", Localization.T("Пауза"), 132f,
            replayManager.PauseResume);
        pauseLabel = pause.GetComponentInChildren<TMP_Text>(true);
        MakeButton(row, "Next", "›", 66f,
            () => replayManager.SeekToFrame(replayManager.CurrentFrameIndex + 1));
        MakeButton(row, "SpeedDown", "−", 62f, replayManager.SpeedDown);
        speedLabel = MakeButton(row, "Speed", "1×", 78f, null)
            .GetComponentInChildren<TMP_Text>(true);
        MakeButton(row, "SpeedUp", "+", 62f, replayManager.SpeedUp);
        Button camera = MakeButton(row, "Camera", Localization.T("Свободная камера"), 190f,
            ToggleCameraMode);
        cameraLabel = camera.GetComponentInChildren<TMP_Text>(true);
        MakeButton(row, "NextCamera", Localization.T("След. камера"), 168f,
            SelectNextSceneCamera);
        MakeButton(row, "HideUI", Localization.T("Скрыть (Tab)"), 142f,
            ToggleVisibility);
        MakeButton(row, "Exit", Localization.T("В меню"), 150f, ExitToMenu);
    }

    private static Button MakeButton(Transform parent, string name, string text,
        float width, UnityEngine.Events.UnityAction action)
    {
        RectTransform rect = RuntimeUI.Rect(parent, name);
        LayoutElement element = rect.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = width;
        element.minWidth = width;
        TextMeshProUGUI label;
        Button button = RuntimeUI.AddButton(rect, text, 20f,
            new Color(0.23f, 0.25f, 0.39f, 1f), out label);
        if (action != null) button.onClick.AddListener(action);
        return button;
    }

    private void SetupFreeCamera()
    {
        Camera camera = replayManager.ReplayCamera;
        if (camera == null) return;
        freeCamera = camera.GetComponent<ACEReplayFreeCamera>();
        if (freeCamera == null) freeCamera = camera.gameObject.AddComponent<ACEReplayFreeCamera>();
        freeCamera.enabled = true;
    }

    private void OnTimelineChanged(float value)
    {
        if (replayManager != null && replayManager.ReplayMode())
            replayManager.SeekToFrame(Mathf.RoundToInt(value));
    }

    private void ToggleCameraMode()
    {
        if (replayManager == null) return;
        if (freeCameraSelected)
        {
            if (replayManager.SceneCameraCount > 0 && replayManager.SelectSceneCamera(0))
            {
                freeCameraSelected = false;
                if (freeCamera != null) freeCamera.enabled = false;
            }
        }
        else
        {
            replayManager.UseReplayCamera();
            freeCameraSelected = true;
            if (freeCamera != null) freeCamera.enabled = true;
        }
        UpdateLabels();
    }

    private void SelectNextSceneCamera()
    {
        if (replayManager == null || !replayManager.SelectNextSceneCamera()) return;
        freeCameraSelected = false;
        if (freeCamera != null) freeCamera.enabled = false;
        UpdateLabels();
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
        UpdateLabels();
    }

    private void UpdateLabels()
    {
        if (replayManager == null) return;
        if (pauseLabel != null)
            pauseLabel.text = replayManager.IsPaused ? Localization.T("Продолжить") : Localization.T("Пауза");
        if (speedLabel != null)
            speedLabel.text = replayManager.CurrentSpeed.ToString("0.##") + "×";
        if (cameraLabel != null)
            cameraLabel.text = Localization.T(freeCameraSelected ? "Свободная камера" : "Камера сцены");
        if (titleText != null) titleText.text = clip != null ? clip.title : Localization.T("Реплей ACE");

        if (timeText != null)
        {
            ACEReplaySceneSegmentData segment = clip != null
                ? clip.GetSegment(segmentIndex) : null;
            float interval = segment != null ? segment.sampleInterval : 0.2f;
            float offset = clip != null ? clip.GetSegmentStartTime(segmentIndex) : 0f;
            float current = offset + replayManager.CurrentFrameIndex * interval;
            timeText.text = FormatTime(current) + " / " + FormatTime(clip != null ? clip.duration : 0f);
        }
    }

    private static string FormatTime(float seconds)
    {
        int total = Mathf.Max(0, Mathf.FloorToInt(seconds));
        return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
    }
}
