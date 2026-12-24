using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Small confirmation banner ("Прогресс сохранён") drawn above the HUD.
/// Built at runtime so it works in every scene without authored UI.
/// </summary>
public sealed class SaveToast : MonoBehaviour
{
    private const int CanvasOrder = 950;

    private static SaveToast instance;

    private CanvasGroup group;
    private TMP_Text label;
    private RectTransform panel;
    private float life;
    private float target;
    private float fadeSpeed;
    private Vector2 basePosition;

    private static readonly Color PanelColor = new Color(0.05f, 0.06f, 0.11f, 0.86f);
    private static readonly Color TextColor = new Color(1f, 1f, 1f, 1f);

    public static void Show(string text, float duration = 2.2f)
    {
        if (!Application.isPlaying) return;
        if (string.IsNullOrEmpty(text)) return;

        if (instance == null)
        {
            GameObject root = RuntimeUI.CreateCanvas("[SaveToast]", CanvasOrder);
            Object.DontDestroyOnLoad(root);
            instance = root.AddComponent<SaveToast>();
            instance.Build(root.transform);
        }

        instance.Present(text, duration);
    }

    private void Build(Transform parent)
    {
        RectTransform panelRect = RuntimeUI.Rect(parent, "Banner");
        RuntimeUI.Place(panelRect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 150f), new Vector2(620f, 96f));
        RuntimeUI.AddLavaPanel(panelRect, PanelColor, false);
        panel = panelRect;

        RectTransform glowRect = RuntimeUI.Rect(panelRect, "Accent");
        RuntimeUI.Place(glowRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(-48f, 6f));
        RuntimeUI.AddLavaAccent(glowRect, new Color(0.96f, 0.32f, 0.94f, 0.95f));

        RectTransform labelRect = RuntimeUI.Rect(panelRect, "Text");
        RuntimeUI.Stretch(labelRect, 18f, 18f, 18f, 22f);
        label = RuntimeUI.AddText(labelRect, string.Empty, 40f, TextAlignmentOptions.Center, TextColor);
        label.textWrappingMode = TextWrappingModes.NoWrap;

        group = panelRect.gameObject.AddComponent<CanvasGroup>();
        group.alpha = 0f;
        group.blocksRaycasts = false;
        group.interactable = false;
        panelRect.gameObject.SetActive(false);
        basePosition = panelRect.anchoredPosition;
    }

    private void Present(string text, float duration)
    {
        if (label != null) label.text = text;
        if (panel != null) panel.gameObject.SetActive(true);

        life = Mathf.Max(0.5f, duration);
        target = 1f;
        fadeSpeed = 5f;
        transform.SetAsLastSibling();
        if (group != null) group.alpha = Mathf.Max(group.alpha, 0.2f);
    }

    private void Update()
    {
        if (group == null) return;

        // Hold at full opacity, then fade out and hide.
        if (life > 0f)
        {
            life -= Time.unscaledDeltaTime;
            if (life <= 0f) target = 0f;
        }

        group.alpha = Mathf.MoveTowards(group.alpha, target, fadeSpeed * Time.unscaledDeltaTime);

        if (panel != null)
        {
            float rise = Mathf.Lerp(0f, 18f, group.alpha);
            panel.anchoredPosition = basePosition + new Vector2(0f, rise);
        }

        if (target <= 0f && group.alpha <= 0.01f && panel != null && panel.gameObject.activeSelf)
            panel.gameObject.SetActive(false);
    }
}
