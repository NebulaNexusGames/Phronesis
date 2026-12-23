using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>Project-owned replay list shown by F5 on the main menu.</summary>
[DisallowMultipleComponent]
public sealed class ACEReplayBrowser : MonoBehaviour
{
    private const int CanvasOrder = 1250;

    private static ACEReplayBrowser instance;

    private GameObject canvasRoot;
    private GameObject panelRoot;
    private RectTransform listContent;
    private ScrollRect scrollRect;
    private TMP_Text statusText;
    private bool built;

    public static bool IsOpen => instance != null &&
        instance.panelRoot != null && instance.panelRoot.activeSelf;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (instance != null) return;
        GameObject host = new GameObject("[ACE Replay Browser]");
        DontDestroyOnLoad(host);
        host.AddComponent<ACEReplayBrowser>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        if (instance == this) instance = null;
    }

    public static void Toggle()
    {
        if (instance == null) return;
        if (IsOpen) instance.Close();
        else instance.Open();
    }

    public static void CloseIfOpen()
    {
        if (instance != null) instance.Close();
    }

    private void Open()
    {
        if (SceneManager.GetActiveScene().name != "Menu") return;
        EnsureUi();
        Refresh();
        if (canvasRoot != null) canvasRoot.SetActive(true);
        if (panelRoot != null) panelRoot.SetActive(true);
        if (scrollRect != null)
        {
            scrollRect.StopMovement();
            scrollRect.verticalNormalizedPosition = 1f;
        }
        UiNavigation.SelectFirstIn(panelRoot);
    }

    private void Close()
    {
        if (panelRoot != null) panelRoot.SetActive(false);
        if (canvasRoot != null) canvasRoot.SetActive(false);
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != "Menu") Close();
    }

    private void EnsureUi()
    {
        if (built) return;
        built = true;

        canvasRoot = RuntimeUI.CreateCanvas("[ACE Replay Browser Canvas]", CanvasOrder);
        DontDestroyOnLoad(canvasRoot);

        RectTransform backdrop = RuntimeUI.Rect(canvasRoot.transform, "Backdrop");
        RuntimeUI.Stretch(backdrop);
        RuntimeUI.AddImage(backdrop, new Color(0.015f, 0.02f, 0.05f, 0.82f), true);
        panelRoot = backdrop.gameObject;

        RectTransform panel = RuntimeUI.Rect(backdrop, "Panel");
        RuntimeUI.Place(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1320f, 850f));
        RuntimeUI.AddImage(panel, new Color(0.08f, 0.10f, 0.17f, 0.98f), true);

        RectTransform titleRect = RuntimeUI.Rect(panel, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0f, 1f), new Vector2(34f, -22f), new Vector2(-68f, 76f));
        RuntimeUI.AddText(titleRect, Localization.T("Реплеи ACE"), 54f,
            TextAlignmentOptions.MidlineLeft, new Color(1f, 0.42f, 1f, 1f));

        RectTransform closeRect = RuntimeUI.Rect(panel, "Close");
        RuntimeUI.Place(closeRect, new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(1f, 1f), new Vector2(-28f, -24f), new Vector2(190f, 58f));
        TextMeshProUGUI closeLabel;
        Button close = RuntimeUI.AddButton(closeRect, Localization.T("Назад"), 28f,
            new Color(0.28f, 0.27f, 0.44f, 1f), out closeLabel);
        AddHover(close);
        close.onClick.AddListener(Close);

        RectTransform refreshRect = RuntimeUI.Rect(panel, "Refresh");
        RuntimeUI.Place(refreshRect, new Vector2(1f, 1f), new Vector2(1f, 1f),
            new Vector2(1f, 1f), new Vector2(-234f, -24f), new Vector2(190f, 58f));
        Button refresh = RuntimeUI.AddButton(refreshRect, Localization.T("Обновить"), 25f,
            new Color(0.28f, 0.27f, 0.44f, 1f), out closeLabel);
        AddHover(refresh);
        refresh.onClick.AddListener(Refresh);

        RectTransform scrollRectTransform = RuntimeUI.Rect(panel, "ReplayList");
        RuntimeUI.Place(scrollRectTransform, new Vector2(0f, 0f), new Vector2(1f, 1f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 4f), new Vector2(-68f, -154f));
        scrollRect = scrollRectTransform.gameObject.AddComponent<ScrollRect>();
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = ScrollRect.MovementType.Clamped;
        scrollRect.scrollSensitivity = 55f;

        RectTransform viewport = RuntimeUI.Rect(scrollRectTransform, "Viewport");
        RuntimeUI.Stretch(viewport, 0f, 0f, 18f, 0f);
        Image viewportImage = RuntimeUI.AddImage(viewport, new Color(0f, 0f, 0f, 0.16f), true);
        viewport.gameObject.AddComponent<RectMask2D>();

        listContent = RuntimeUI.Rect(viewport, "Content");
        listContent.anchorMin = new Vector2(0f, 1f);
        listContent.anchorMax = new Vector2(1f, 1f);
        listContent.pivot = new Vector2(0.5f, 1f);
        listContent.anchoredPosition = Vector2.zero;
        listContent.sizeDelta = Vector2.zero;
        VerticalLayoutGroup layout = listContent.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 12f;
        layout.padding = new RectOffset(10, 10, 12, 12);
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        ContentSizeFitter fitter = listContent.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scrollRect.viewport = viewport;
        scrollRect.content = listContent;
        viewportImage.raycastTarget = true;

        RectTransform statusRect = RuntimeUI.Rect(panel, "Status");
        RuntimeUI.Place(statusRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(-68f, 52f));
        statusText = RuntimeUI.AddText(statusRect,
            Localization.T("Нажмите F5 в игре, чтобы начать запись."), 22f,
            TextAlignmentOptions.MidlineLeft, new Color(0.82f, 0.86f, 0.96f, 1f));

        canvasRoot.SetActive(false);
    }

    private void Refresh()
    {
        EnsureUi();
        ClearRows();
        List<ACEReplayClipSummary> clips = ACEReplayArchive.ListClips();
        if (clips.Count == 0)
        {
            statusText.text = Localization.T("Пока нет реплеев. Нажмите F5 в игре, чтобы начать запись.");
            return;
        }

        for (int i = 0; i < clips.Count; i++) AddClipRow(clips[i]);
        statusText.text = Localization.T("ЛКМ — открыть реплей • записи хранятся на этом устройстве") +
                          "  ·  " + clips.Count;
    }

    private void AddClipRow(ACEReplayClipSummary clip)
    {
        RectTransform row = RuntimeUI.Rect(listContent, "ReplayRow");
        LayoutElement rowSize = row.gameObject.AddComponent<LayoutElement>();
        rowSize.preferredHeight = 96f;
        rowSize.minHeight = 96f;
        Image rowImage = RuntimeUI.AddImage(row, new Color(0.15f, 0.18f, 0.30f, 0.98f), true);

        RectTransform titleRect = RuntimeUI.Rect(row, "Name");
        RuntimeUI.Place(titleRect, new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0f, 1f), new Vector2(22f, -10f), new Vector2(-330f, 44f));
        string title = string.IsNullOrEmpty(clip.title) ? Localization.T("ACE Replay") : clip.title;
        RuntimeUI.AddText(titleRect, title, 27f, TextAlignmentOptions.MidlineLeft, Color.white);

        RectTransform detailsRect = RuntimeUI.Rect(row, "Details");
        RuntimeUI.Place(detailsRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0f, 0f), new Vector2(22f, 10f), new Vector2(-330f, 36f));
        string route = string.IsNullOrEmpty(clip.route) ? clip.sceneName : clip.route;
        string details = FormatDate(clip.createdUtc) + "  ·  " + route + "  ·  " +
                         FormatDuration(clip.duration) + "  ·  " + FormatSize(clip.fileSize);
        RuntimeUI.AddText(detailsRect, details, 19f, TextAlignmentOptions.MidlineLeft,
            new Color(0.77f, 0.82f, 0.94f, 1f));

        RectTransform playRect = RuntimeUI.Rect(row, "Play");
        RuntimeUI.Place(playRect, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(1f, 0.5f), new Vector2(-128f, 0f), new Vector2(168f, 58f));
        TextMeshProUGUI label;
        Button play = RuntimeUI.AddButton(playRect, Localization.T("Открыть"), 23f,
            new Color(0.36f, 0.25f, 0.58f, 1f), out label);
        AddHover(play);
        play.onClick.AddListener(() => PlayClip(clip));

        RectTransform deleteRect = RuntimeUI.Rect(row, "Delete");
        RuntimeUI.Place(deleteRect, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(1f, 0.5f), new Vector2(-18f, 0f), new Vector2(84f, 58f));
        Button delete = RuntimeUI.AddButton(deleteRect, "×", 30f,
            new Color(0.45f, 0.15f, 0.22f, 1f), out label);
        AddHover(delete);
        delete.onClick.AddListener(() => DeleteClip(clip));
        rowImage.raycastTarget = true;
    }

    private void PlayClip(ACEReplayClipSummary summary)
    {
        ACEReplayClipData clip = null;
        string error = null;
        if (summary == null || !ACEReplayArchive.TryLoad(summary.filePath, out clip, out error))
        {
            statusText.text = Localization.T("Не удалось прочитать реплей") +
                              (string.IsNullOrEmpty(error) ? "." : ": " + error);
            return;
        }

        ACEReplayArchive.SetPendingReplay(clip);
        Close();
        SceneFade.LoadScene(clip.sceneName);
    }

    private void DeleteClip(ACEReplayClipSummary clip)
    {
        if (clip == null) return;
        if (ACEReplayArchive.Delete(clip.filePath))
            GameSfx.Play("UIClick", 0.8f);
        Refresh();
    }

    private void ClearRows()
    {
        if (listContent == null) return;
        for (int i = listContent.childCount - 1; i >= 0; i--)
            Destroy(listContent.GetChild(i).gameObject);
    }

    private static void AddHover(Button button)
    {
        if (button != null && button.GetComponent<MenuButtonHover>() == null)
            button.gameObject.AddComponent<MenuButtonHover>();
    }

    private static string FormatDate(string createdUtc)
    {
        if (DateTime.TryParse(createdUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTime parsed))
            return parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        return string.Empty;
    }

    private static string FormatDuration(float seconds)
    {
        int total = Mathf.Max(0, Mathf.FloorToInt(seconds));
        return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024f).ToString("0.0") + " KB";
        return (bytes / (1024f * 1024f)).ToString("0.0") + " MB";
    }
}
