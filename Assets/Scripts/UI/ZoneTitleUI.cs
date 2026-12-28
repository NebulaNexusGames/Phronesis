using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Top-of-screen zone banner. When the player steps into a
/// <see cref="ZoneTitleTrigger"/> the zone name fades in with the region name
/// underneath it, holds for a moment and fades away.
///
/// The banner is built entirely at runtime (no authored canvas), uses the game
/// display font, follows the current language and supports optional English
/// overrides on the trigger. Overlapping zones behave like a stack: the most
/// recently entered zone is the one on screen.
/// </summary>
[DisallowMultipleComponent]
public sealed class ZoneTitleUI : MonoBehaviour
{
    private const int CanvasOrder = 700;
    private const float SlideDistance = 22f;

    private static readonly List<ZoneTitleTrigger> Active = new List<ZoneTitleTrigger>();
    private static ZoneTitleUI instance;
    private static ZoneTitleTrigger current;

    private CanvasGroup group;
    private RectTransform content;
    private TextMeshProUGUI zoneLabel;
    private TextMeshProUGUI regionLabel;
    private Texture2D scrimTexture;
    private Vector2 contentBasePosition;

    private string zoneSource = string.Empty;
    private string zoneSourceEnglish = string.Empty;
    private string regionSource = string.Empty;
    private string regionSourceEnglish = string.Empty;

    private float fadeIn = 0.8f;
    private float fadeOut = 0.6f;
    private float hold;
    private float holdTimer;
    private float alpha;
    private float targetAlpha;
    private float alphaSpeed;
    private bool built;

    /// <summary>
    /// Static state survives between Play sessions when domain reload is
    /// disabled, so the banner and the zone stack are cleared explicitly.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Active.Clear();
        current = null;
        instance = null;
    }

    /// <summary>Called by a zone trigger when the player steps inside.</summary>
    public static void Enter(ZoneTitleTrigger trigger)
    {
        if (trigger == null || Active.Contains(trigger)) return;
        Active.Add(trigger);
        Refresh();
    }

    /// <summary>Called by a zone trigger when the player leaves.</summary>
    public static void Exit(ZoneTitleTrigger trigger)
    {
        if (trigger == null) return;
        if (!Active.Remove(trigger)) return;
        Refresh();
    }

    private static void Refresh()
    {
        // Destroyed triggers (scene unload) must never keep a banner alive.
        for (int i = Active.Count - 1; i >= 0; i--)
            if (Active[i] == null) Active.RemoveAt(i);

        if (Active.Count == 0)
        {
            ZoneTitleUI view = instance;
            if (view != null) view.Hide(current != null ? current.FadeOutDuration : 0.6f);
            current = null;
            return;
        }

        ZoneTitleTrigger next = Active[Active.Count - 1];
        if (next == current) return;
        current = next;
        DeathLog.NoteZone(next.ZoneName);

        ZoneTitleUI banner = Instance;
        if (string.IsNullOrEmpty(next.ZoneName))
        {
            banner.Hide(next.FadeOutDuration);
            return;
        }

        banner.Show(next.ZoneName, next.ZoneNameEnglish, next.RegionName, next.RegionNameEnglish,
            next.FadeInDuration, next.HoldDuration);
    }

    private static ZoneTitleUI Instance
    {
        get
        {
            if (instance == null)
            {
                GameObject host = new GameObject("[ZoneTitle]");
                instance = host.AddComponent<ZoneTitleUI>();
            }
            return instance;
        }
    }

    private void Awake()
    {
        Build();
    }

    private void OnDestroy()
    {
        Localization.LanguageChanged -= ApplyTexts;
        if (scrimTexture != null) Destroy(scrimTexture);
        if (instance == this) instance = null;
    }

    private void Build()
    {
        if (built) return;
        built = true;

        GameObject canvasObject = RuntimeUI.CreateCanvas("[ZoneTitleCanvas]", CanvasOrder);
        canvasObject.transform.SetParent(transform, false);

        group = canvasObject.AddComponent<CanvasGroup>();
        group.alpha = 0f;
        group.interactable = false;
        group.blocksRaycasts = false;

        // A soft dark gradient behind the banner keeps the text readable over
        // bright skies and neon without drawing a hard panel.
        RectTransform scrim = RuntimeUI.Rect(canvasObject.transform, "Scrim");
        RuntimeUI.Place(scrim, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            Vector2.zero, new Vector2(0f, 250f));
        RawImage scrimImage = RuntimeUI.AddRawImage(scrim, Color.white);
        scrimTexture = RuntimeUI.CreateVerticalGradient(
            new Color(0f, 0f, 0f, 0.55f), new Color(0f, 0f, 0f, 0f), 128);
        scrimImage.texture = scrimTexture;

        content = RuntimeUI.Rect(canvasObject.transform, "Content");
        RuntimeUI.Place(content, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -64f), new Vector2(1500f, 170f));
        contentBasePosition = content.anchoredPosition;

        RectTransform zoneRect = RuntimeUI.Rect(content, "Zone");
        RuntimeUI.Place(zoneRect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            Vector2.zero, new Vector2(0f, 92f));
        zoneLabel = RuntimeUI.AddText(zoneRect, string.Empty, 62f, TextAlignmentOptions.Center,
            new Color(0.97f, 0.96f, 1f, 1f));
        zoneLabel.characterSpacing = 3f;

        RectTransform regionRect = RuntimeUI.Rect(content, "Region");
        RuntimeUI.Place(regionRect, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -96f), new Vector2(0f, 46f));
        regionLabel = RuntimeUI.AddText(regionRect, string.Empty, 32f, TextAlignmentOptions.Center,
            new Color(0.68f, 0.75f, 0.92f, 0.95f));
        regionLabel.characterSpacing = 7f;

        Localization.LanguageChanged += ApplyTexts;
    }

    private void Show(string zone, string zoneEnglish, string region, string regionEnglish,
        float fadeInDuration, float holdDuration)
    {
        Build();

        zoneSource = zone ?? string.Empty;
        zoneSourceEnglish = zoneEnglish ?? string.Empty;
        regionSource = region ?? string.Empty;
        regionSourceEnglish = regionEnglish ?? string.Empty;
        ApplyTexts();

        fadeIn = Mathf.Max(0.01f, fadeInDuration);
        hold = Mathf.Max(0f, holdDuration);
        holdTimer = hold;
        targetAlpha = 1f;
        alphaSpeed = 1f / fadeIn;
    }

    private void Hide(float fadeOutDuration)
    {
        fadeOut = Mathf.Max(0.01f, fadeOutDuration);
        targetAlpha = 0f;
        alphaSpeed = 1f / fadeOut;
    }

    private void Update()
    {
        if (group == null) return;

        // Optional auto-hide while the player stays inside the zone.
        if (targetAlpha > 0.5f && hold > 0f && alpha > 0.99f)
        {
            holdTimer -= Time.unscaledDeltaTime;
            if (holdTimer <= 0f)
            {
                targetAlpha = 0f;
                alphaSpeed = 1f / fadeOut;
            }
        }

        alpha = Mathf.MoveTowards(alpha, targetAlpha, alphaSpeed * Time.unscaledDeltaTime);
        if (group.alpha != alpha) group.alpha = alpha;

        // The banner rises into place while fading in and sinks back on exit.
        float offset = (1f - alpha) * SlideDistance;
        Vector2 position = contentBasePosition + new Vector2(0f, -offset);
        if (!content.anchoredPosition.Equals(position)) content.anchoredPosition = position;
    }

    private void ApplyTexts()
    {
        if (zoneLabel == null) return;

        zoneLabel.text = Pick(zoneSource, zoneSourceEnglish);
        regionLabel.text = Pick(regionSource, regionSourceEnglish);
        regionLabel.gameObject.SetActive(!string.IsNullOrEmpty(regionLabel.text));
    }

    /// <summary>
    /// Uses the explicit English override when the game is in English and one
    /// was authored; otherwise falls back to the shared localization table, so
    /// zone names can also be translated with <c>Localization.Pair</c>.
    /// </summary>
    private static string Pick(string russian, string english)
    {
        if (Localization.Language == GameLanguage.English && !string.IsNullOrEmpty(english))
            return english;
        return Localization.T(russian);
    }
}
