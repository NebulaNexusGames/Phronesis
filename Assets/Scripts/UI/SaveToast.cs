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
    private Image panelImage;
    private Image accentImage;
    private bool hasAppliedStyle;
    private bool lavaStyleApplied;
    private float life;
    private float target;
    private float fadeSpeed;
    private Vector2 basePosition;

    private static readonly Color PanelColor = new Color(0.05f, 0.06f, 0.11f, 0.86f);
    private static readonly Color AccentColor = new Color(0.96f, 0.32f, 0.94f, 0.95f);
    private static readonly Color TextColor = new Color(1f, 1f, 1f, 1f);

    public static void Show(string text, float duration = 2.2f, bool useLava = true)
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

        instance.Present(text, duration, useLava);
    }

    private void Build(Transform parent)
    {
        RectTransform panelRect = RuntimeUI.Rect(parent, "Banner");
        RuntimeUI.Place(panelRect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 150f), new Vector2(620f, 96f));
        // Build the flat fallback first. Present can opt into the lava style
        // later without paying that shader cost for recording-start toasts.
        panelImage = RuntimeUI.AddRoundedPanel(panelRect, PanelColor, false);
        panel = panelRect;

        RectTransform glowRect = RuntimeUI.Rect(panelRect, "Accent");
        RuntimeUI.Place(glowRect, new Vector2(0f, 0f), new Vector2(1f, 0f),
            new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(-48f, 6f));
        accentImage = RuntimeUI.AddImage(glowRect, AccentColor, false);
        accentImage.sprite = RuntimeUI.PillSprite;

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

    private void Present(string text, float duration, bool useLava)
    {
        if (label != null) label.text = text;
        ApplyStyle(useLava);
        if (panel != null) panel.gameObject.SetActive(true);

        life = Mathf.Max(0.5f, duration);
        target = 1f;
        fadeSpeed = 5f;
        transform.SetAsLastSibling();
        if (group != null) group.alpha = Mathf.Max(group.alpha, 0.2f);
    }

    private void ApplyStyle(bool useLava)
    {
        if (hasAppliedStyle && lavaStyleApplied == useLava) return;
        hasAppliedStyle = true;
        lavaStyleApplied = useLava;

        // Always start from the cheap fallback so switching back from a lava
        // notification cannot leave the expensive material active.
        if (panelImage != null)
        {
            panelImage.material = null;
            panelImage.color = PanelColor;
        }
        if (accentImage != null)
        {
            accentImage.material = null;
            accentImage.color = AccentColor;
        }
        if (!useLava) return;

        LavaLampMaterial.TryApplyBackground(panelImage);
        LavaLampMaterial.TryApplyPinkBlue(accentImage);
    }

    private void Update()
    {
        if (group == null || panel == null || !panel.gameObject.activeSelf) return;

        // Hold at full opacity, then fade out and hide.
        if (life > 0f)
        {
            life -= Time.unscaledDeltaTime;
            if (life <= 0f) target = 0f;
        }

        float alpha = Mathf.MoveTowards(group.alpha, target, fadeSpeed * Time.unscaledDeltaTime);
        if (group.alpha != alpha) group.alpha = alpha;

        float rise = Mathf.Lerp(0f, 18f, group.alpha);
        Vector2 position = basePosition + new Vector2(0f, rise);
        if (!panel.anchoredPosition.Equals(position)) panel.anchoredPosition = position;

        if (target <= 0f && group.alpha <= 0.01f)
            panel.gameObject.SetActive(false);
    }
}
