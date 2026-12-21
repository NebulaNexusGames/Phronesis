using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The ending screen of the Alpha. Keeps the menu-style title/logo (the logo
/// spins exactly like in the main menu) and cycles through a set of closing
/// messages: each one fades in, holds and fades out. After the last message the
/// whole screen fades slowly to black and the main menu loads.
///
/// The scene already authors Canvas/Credits/Title/Logo; this component only
/// adds the text block under it and drives the presentation.
/// </summary>
[DisallowMultipleComponent]
public class AlphaEndScreen : MonoBehaviour
{
    private static readonly string[] Scenarios =
    {
        "Спасибо за прохождение Alpha Версии!\nВ будущем все будет куда лучше.",
        "Список произведений откуда бралось различное медиа:\nEna\nEna Dream BBQ\nDoors(Roblox)\nOVERCHESS",
        "Список тех частей игры над которыми работала нейросеть:\nКод\nЗвук\nАнимации торговцев",
        "Если хотите повеселиться\nВ следующем прохождении\nНапишите на клавиатуре фразу\nDevMode",
        "Спасибо за прохождение.\nУвидимся в Beta 1"
    };

    [Header("Messages")]
    [SerializeField] private float fontSize = 34f;
    [SerializeField] private float holdSeconds = 3.4f;
    [SerializeField] private float textFadeSeconds = 0.7f;

    [Header("Logo")]
    [SerializeField] private float logoDegreesPerSecond = 26f;

    [Header("Exit")]
    [SerializeField] private string menuScene = "Menu";
    [SerializeField] private float endFadeSeconds = 3f;

    [Header("Skip")]
    [Tooltip("Быстрый затемняющий переход, когда концовку пропускают.")]
    [SerializeField] private float skipFadeSeconds = 0.85f;
    [Tooltip("Секунды после старта, в течение которых случайное нажатие не пропускает концовку.")]
    [SerializeField] private float skipArmDelay = 0.5f;

    private Transform logo;
    private TMP_Text label;
    private CanvasGroup group;
    private int current = -1;
    private bool skipRequested;
    private float skipArmedAt = float.MaxValue;

    private void Awake()
    {
        // Like the Menu scene, the ending scene also contains the level: block
        // gameplay input so keys pressed during the credits cannot move anyone.
        GameFlow.InputBlocked = true;
        Build();
    }

    private void OnEnable()
    {
        Localization.LanguageChanged += RefreshText;
    }

    private void OnDisable()
    {
        Localization.LanguageChanged -= RefreshText;
    }

    private void Start()
    {
        skipArmedAt = Time.unscaledTime + Mathf.Max(0f, skipArmDelay);
        StartCoroutine(PlayRoutine());
    }

    private void Update()
    {
        // Identical to MainMenu: a slow roll around the title's own axis.
        if (logo != null)
            logo.Rotate(0f, 0f, -logoDegreesPerSecond * Time.unscaledDeltaTime, Space.Self);

        // The ending is a credit roll: Space/Enter or a click must always be
        // able to skip it and go straight to the menu.
        if (!skipRequested && Time.unscaledTime >= skipArmedAt && SkipPressed())
        {
            skipRequested = true;
        }
    }

    private void Build()
    {
        Canvas canvas = FindTitleCanvas();
        Transform credits = canvas != null ? canvas.transform.Find("Credits") : null;

        if (credits != null)
        {
            Transform title = credits.Find("Title");
            if (title != null) logo = title.Find("Logo");
        }

        Transform parent = null;
        if (credits != null) parent = credits;
        else if (canvas != null) parent = canvas.transform;

        if (parent == null)
        {
            // Defensive fallback: the scene lost its title canvas, so the text
            // still appears on a fresh overlay.
            GameObject created = RuntimeUI.CreateCanvas("[EndScreen]", 32000);
            parent = created.transform;
        }

        RectTransform rect = RuntimeUI.Rect(parent, "EndMessage");
        RuntimeUI.Place(rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, -250f), new Vector2(1500f, 560f));
        label = RuntimeUI.AddText(rect, string.Empty, fontSize, TextAlignmentOptions.Center,
            new Color(0.96f, 0.95f, 1f, 1f));
        label.lineSpacing = 12f;
        label.textWrappingMode = TextWrappingModes.Normal;

        group = rect.gameObject.AddComponent<CanvasGroup>();
        group.alpha = 0f;
        group.interactable = false;
        group.blocksRaycasts = false;
    }

    private static Canvas FindTitleCanvas()
    {
        Canvas[] all = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != null && all[i].name == "Canvas") return all[i];
        }
        return all.Length > 0 ? all[0] : null;
    }

    private void RefreshText()
    {
        if (label == null || current < 0 || current >= Scenarios.Length) return;
        label.text = Localization.T(Scenarios[current]);
    }

    /// <summary>Space/Enter/Escape or a mouse click skips the credits.</summary>
    private static bool SkipPressed()
    {
        return KeyPressed(KeyCode.Space) || KeyPressed(KeyCode.Return) ||
               KeyPressed(KeyCode.KeypadEnter) || KeyPressed(KeyCode.Escape) ||
               MousePressed();
    }

    private static bool KeyPressed(KeyCode key)
    {
        try { if (Input.GetKeyDown(key)) return true; }
        catch (System.InvalidOperationException) { }

#if ENABLE_INPUT_SYSTEM
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null)
        {
            switch (key)
            {
                case KeyCode.Space: return keyboard.spaceKey.wasPressedThisFrame;
                case KeyCode.Return:
                case KeyCode.KeypadEnter: return keyboard.enterKey.wasPressedThisFrame;
                case KeyCode.Escape: return keyboard.escapeKey.wasPressedThisFrame;
            }
        }
#endif
        return false;
    }

    private static bool MousePressed()
    {
        try { if (Input.GetMouseButtonDown(0)) return true; }
        catch (System.InvalidOperationException) { }

#if ENABLE_INPUT_SYSTEM
        var mouse = UnityEngine.InputSystem.Mouse.current;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame) return true;
#endif
        return false;
    }

    private IEnumerator PlayRoutine()
    {
        for (int i = 0; i < Scenarios.Length; i++)
        {
            current = i;
            RefreshText();
            yield return FadeTo(1f, textFadeSeconds);
            if (skipRequested) break;
            yield return WaitUnscaled(holdSeconds);
            if (skipRequested) break;
            yield return FadeTo(0f, textFadeSeconds);
            if (skipRequested) break;
        }

        if (skipRequested)
        {
            // Skipped: drop the credits and go to the menu through a short fade
            // instead of the long end-of-game one.
            yield return FadeTo(0f, skipFadeSeconds * 0.5f);
            SceneFade.LoadScene(menuScene, Mathf.Max(0.25f, skipFadeSeconds));
            yield break;
        }

        // The last text is gone: let the entire screen fade slowly to black,
        // then return to the main menu. SceneFade keeps the black cover across
        // the load, so the transition has no visible cut.
        SceneFade.LoadScene(menuScene, endFadeSeconds);
    }

    private IEnumerator FadeTo(float target, float duration)
    {
        if (group == null) yield break;

        float start = group.alpha;
        float time = 0f;
        float safe = Mathf.Max(0.01f, duration);
        while (time < safe)
        {
            time += Time.unscaledDeltaTime;
            group.alpha = Mathf.Lerp(start, target, Mathf.Clamp01(time / safe));
            yield return null;
        }
        group.alpha = target;
    }

    private static IEnumerator WaitUnscaled(float seconds)
    {
        float time = 0f;
        float safe = Mathf.Max(0f, seconds);
        while (time < safe)
        {
            time += Time.unscaledDeltaTime;
            yield return null;
        }
    }
}
