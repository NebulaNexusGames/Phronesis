// Runtime world-space interaction prompts. Not part of the HUD canvas.
using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// Implemented by world interaction triggers that use the interact action.
/// The prompt manager asks each source which bodies can interact right now and
/// resolves the current Interact binding for each of them.
/// </summary>
public interface IInteractionPromptSource
{
    bool IsPromptBodyInRange(CharacterBody body);

    /// <summary>
    /// Returns the prompt data for one body. <paramref name="anchor"/> is the
    /// world point the prompt hovers above (the trigger itself, not the player);
    /// a trigger may expose different anchors for different actions. True means
    /// this body can interact right now; the manager resolves the actual key cap
    /// from the current control bindings, so rebinding Interact updates the icon.
    /// </summary>
    bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor);
}

/// <summary>Resolves the interact key cap shown above an interaction.</summary>
public static class InteractionPromptKeys
{
    /// <summary>The control layout that owns this body's interact action.</summary>
    public static ControlLayout LayoutFor(CharacterBody body)
    {
        MergeController merge = MergeController.Instance;
        if (merge == null || body == null) return ControlLayout.None;
        if (body == merge.Rose) return ControlLayout.Player2Arrows;
        if (body == merge.Blu || body == merge.Love) return ControlLayout.Player1Standard;
        return ControlLayout.None;
    }

    /// <summary>
    /// Localized label of the key currently bound to Interact for this body. The
    /// prompt icon therefore follows the control settings instead of hardcoding
    /// E/Enter.
    /// </summary>
    public static string LabelFor(CharacterBody body)
    {
        ControlLayout layout = LayoutFor(body);
        if (layout == ControlLayout.None) return null;
        KeyCode key = GameSettings.GetKey(layout, PlayerAction.Interact);
        if (key == KeyCode.None) return null;
        return Localization.KeyLabel(key);
    }
}

/// <summary>
/// Shared world-space interaction prompts. They are plain SpriteRenderer/TMP
/// objects, not children of the HUD canvas, and are created only for sources
/// that actually require an interaction prompt.
/// </summary>
[DefaultExecutionOrder(10000)]
public sealed class InteractionPromptManager : MonoBehaviour
{
    private sealed class Entry
    {
        public IInteractionPromptSource Source;
        public InteractionPromptView View;
    }

    private static InteractionPromptManager instance;
    private readonly List<Entry> entries = new List<Entry>();
    private readonly List<string> keyLabels = new List<string>();

    private TMP_FontAsset actionFont;
    private TMP_FontAsset keyFont;
    private PlayerInventory inventory;

    public static void Register(IInteractionPromptSource source)
    {
        if (source == null || !Application.isPlaying) return;

        if (instance == null)
        {
            GameObject root = new GameObject("[InteractionPrompts]");
            instance = root.AddComponent<InteractionPromptManager>();
        }

        instance.Add(source);
    }

    public static void Unregister(IInteractionPromptSource source)
    {
        if (source == null || instance == null) return;
        instance.Remove(source);
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        // The shared UI font has both the Cyrillic glyphs and the Latin fallback,
        // so key caps render "ЛКМ"/"Вверх" and "Enter"/"Space" alike.
        TMP_FontAsset uiFont = RuntimeUI.Font;
        keyFont = uiFont != null ? uiFont : TMP_Settings.defaultFontAsset;
        actionFont = uiFont != null ? uiFont : ResolveActionFont();
    }

    private void Add(IInteractionPromptSource source)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Source == source) return;
        }

        entries.Add(new Entry
        {
            Source = source,
            View = new InteractionPromptView(transform, actionFont, keyFont)
        });
    }

    private void Remove(IInteractionPromptSource source)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i].Source != source) continue;
            if (entries[i].View != null) entries[i].View.Destroy();
            entries.RemoveAt(i);
            return;
        }
    }

    private void LateUpdate()
    {
        if (entries.Count == 0) return;

        bool blocked = IsBlocked();
        MergeController merge = MergeController.Instance;

        for (int i = 0; i < entries.Count; i++)
        {
            Entry entry = entries[i];
            if (SourceUnavailable(entry.Source))
            {
                entry.View.Hide();
                continue;
            }

            string action = null;
            keyLabels.Clear();
            int count = 0;
            Vector3 anchor = Vector3.zero;

            if (!blocked && merge != null)
            {
                Collect(entry.Source, merge.Love, keyLabels, ref action, ref anchor, ref count);
                Collect(entry.Source, merge.Blu, keyLabels, ref action, ref anchor, ref count);
                Collect(entry.Source, merge.Rose, keyLabels, ref action, ref anchor, ref count);
            }

            if (count == 0 || keyLabels.Count == 0 || string.IsNullOrEmpty(action))
            {
                entry.View.Hide();
                continue;
            }

            // Hover above the trigger's own display point, never above the active body.
            entry.View.Show(action, keyLabels, anchor);
        }
    }

    private static bool SourceUnavailable(IInteractionPromptSource source)
    {
        if (source == null) return true;
        // Interface equality does not invoke Unity's overloaded null operator.
        // A destroyed MonoBehaviour therefore still needs an explicit check.
        if (source is MonoBehaviour behaviour)
            return behaviour == null || !behaviour.isActiveAndEnabled;
        return false;
    }

    private static void Collect(IInteractionPromptSource source, CharacterBody body,
        List<string> keys, ref string action, ref Vector3 anchor, ref int count)
    {
        if (SourceUnavailable(source)) return;
        if (body == null || !body.gameObject.activeInHierarchy) return;
        if (!source.IsPromptBodyInRange(body)) return;
        if (!source.TryGetPrompt(body, out string bodyAction, out Vector3 bodyAnchor)) return;

        if (!string.IsNullOrEmpty(bodyAction)) action = bodyAction;

        // Each eligible body contributes the key currently bound to its Interact
        // action. Merged Love/Blu share P1; split Rose uses P2.
        string key = InteractionPromptKeys.LabelFor(body);
        if (!string.IsNullOrEmpty(key) && !keys.Contains(key)) keys.Add(key);

        anchor = bodyAnchor;
        count++;
    }

    private bool IsBlocked()
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen) return true;
        if (DialogueUI.IsDialogueBlockingInput) return true;
        if (DialogueUI.Instance != null && DialogueUI.Instance.IsOpen) return true;
        if (GameFlow.InputBlocked) return true;
        if (PlayerShield.WorldFrozen || PlayerShield.IsParrying) return true;

        MergeController merge = MergeController.Instance;
        if (merge != null && merge.AnyScripted()) return true;

        if (inventory == null) inventory = FindAnyObjectByType<PlayerInventory>();
        if (inventory != null && inventory.IsOpen) return true;

        return false;
    }

    private static TMP_FontAsset ResolveActionFont()
    {
        TMP_FontAsset fallback = TMP_Settings.defaultFontAsset;
        TMP_FontAsset[] fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        for (int i = 0; i < fonts.Length; i++)
        {
            TMP_FontAsset font = fonts[i];
            if (font == null) continue;
            if (font.name.Contains("Cyr") || font.name.Contains("Dwarven")) return font;
        }
        return fallback;
    }
}

/// <summary>Marks prompt renderers so BuildingDarkness never darkens the HUD-like icons.</summary>
public sealed class InteractionPromptViewMarker : MonoBehaviour
{
}

/// <summary>One authored world-space prompt: action text, key cap(s), down arrow.</summary>
internal sealed class InteractionPromptView
{
    // Layout is authored in local units where a key cap is 1 unit tall. The root
    // is then uniformly scaled to keep that cap roughly constant on screen.
    private const float KeyHeight = 1f;
    private const float KeyPadding = 0.18f;
    private const float ArrowSize = 0.6f;
    private const float ArrowGap = 0.1f;
    private const float ActionGap = 0.22f;
    private const float ActionHeight = 1.02f;
    private const float KeyScreenFraction = 0.075f;
    private const float LabelLineHeight = 0.82f;
    private const float ReferenceFontSize = 72f;

    private readonly GameObject root;
    private readonly TMP_Text actionText;
    private readonly KeyCap keyPrimary;
    private readonly KeyCap keySecondary;

    private static Sprite whiteSprite;
    private static Sprite arrowSprite;

    private sealed class KeyCap
    {
        public GameObject Root;
        public TMP_Text Label;
        public Transform Panel;
        public float Width;
        public string CurrentLabel;

        public void SetLabel(string label)
        {
            if (CurrentLabel == label) return;
            CurrentLabel = label;

            Label.text = label;
            Label.ForceMeshUpdate();

            float preferredHeight = Label.preferredHeight;
            if (preferredHeight < 1f) preferredHeight = ReferenceFontSize * 1.2f;
            float labelScale = LabelLineHeight / preferredHeight;
            Label.transform.localScale = Vector3.one * labelScale;

            float labelWidth = Label.preferredWidth * labelScale;
            Width = Mathf.Max(KeyHeight, labelWidth + KeyPadding * 2f);
            if (Panel != null) Panel.localScale = new Vector3(Width, KeyHeight, 1f);
        }
    }

    public InteractionPromptView(Transform parent, TMP_FontAsset actionFont, TMP_FontAsset keyFont)
    {
        EnsureSprites();

        root = new GameObject("InteractionPrompt");
        root.transform.SetParent(parent, false);
        root.AddComponent<InteractionPromptViewMarker>();

        // Down arrow under the key caps.
        SpriteRenderer arrowShadow = CreateSprite(root.transform, "ArrowShadow", arrowSprite,
            new Color(0.03f, 0.03f, 0.05f, 0.85f), ArrowSize);
        arrowShadow.transform.localPosition = new Vector3(0.045f, -0.9f + 0.045f, 0.01f);
        arrowShadow.sortingOrder = 6099;

        SpriteRenderer arrow = CreateSprite(root.transform, "Arrow", arrowSprite,
            Color.white, ArrowSize);
        arrow.transform.localPosition = new Vector3(0f, -0.9f, -0.01f);

        // Two caps are enough: one per active player layout. Their labels are
        // filled from the live key bindings on every Show().
        keyPrimary = CreateKey(root.transform, "KeyPrimary", string.Empty, keyFont);
        keySecondary = CreateKey(root.transform, "KeySecondary", string.Empty, keyFont);

        actionText = CreateActionText(root.transform, actionFont);
        actionText.transform.localPosition = new Vector3(0f, KeyHeight * 0.5f + ActionGap + ActionHeight * 0.5f, -0.02f);

        root.SetActive(false);
    }

    public void Show(string action, IReadOnlyList<string> keys, Vector3 anchor)
    {
        root.SetActive(true);
        actionText.text = Localization.T(action ?? string.Empty);

        int count = keys != null ? Mathf.Min(keys.Count, 2) : 0;
        if (count > 0) keyPrimary.SetLabel(keys[0]);
        if (count > 1) keySecondary.SetLabel(keys[1]);
        keyPrimary.Root.SetActive(count > 0);
        keySecondary.Root.SetActive(count > 1);

        float gap = count > 1 ? 0.2f : 0f;
        float totalWidth = (count > 0 ? keyPrimary.Width : 0f) +
                           (count > 1 ? keySecondary.Width : 0f) + gap;
        float x = -totalWidth * 0.5f;

        if (count > 0)
        {
            keyPrimary.Root.transform.localPosition = new Vector3(x + keyPrimary.Width * 0.5f, 0f, 0f);
            x += keyPrimary.Width + gap;
        }
        if (count > 1)
        {
            keySecondary.Root.transform.localPosition = new Vector3(x + keySecondary.Width * 0.5f, 0f, 0f);
        }

        Camera camera = Camera.main;
        float scale = 1f;
        Vector3 position = anchor;

        if (camera != null)
        {
            Transform cam = camera.transform;

            // Keep the prompt at the anchor's exact screen position, but pull it
            // very close to the camera along that same view ray. It is then
            // nearer than every world object, so the player (or anything else)
            // can never occlude it.
            float renderDepth = Mathf.Max(camera.nearClipPlane + 0.75f, 1f);
            float anchorDepth = Vector3.Dot(anchor - cam.position, cam.forward);

            if (camera.orthographic)
            {
                float shift = Mathf.Max(0f, anchorDepth - renderDepth);
                position = anchor - cam.forward * shift;
            }
            else if (anchorDepth > 0.0001f)
            {
                // Every point on this ray shares the anchor's screen position.
                Vector3 ray = (anchor - cam.position) / anchorDepth;
                position = cam.position + ray * renderDepth;
            }

            float worldHeight = camera.orthographic
                ? camera.orthographicSize * 2f
                : 2f * renderDepth * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);

            // Keep roughly the same on-screen size when the camera FOV changes.
            scale = Mathf.Clamp(worldHeight * KeyScreenFraction, 0.02f, 10f);

            root.transform.rotation = cam.rotation;
        }

        root.transform.localScale = Vector3.one * scale;
        root.transform.position = position;
    }

    public void Hide()
    {
        if (root != null) root.SetActive(false);
    }

    public void Destroy()
    {
        if (root != null) Object.Destroy(root);
    }

    private KeyCap CreateKey(Transform parent, string name, string label, TMP_FontAsset font)
    {
        GameObject cap = new GameObject(name);
        cap.transform.SetParent(parent, false);

        GameObject panelGo = new GameObject("Panel");
        panelGo.transform.SetParent(cap.transform, false);
        SpriteRenderer panel = panelGo.AddComponent<SpriteRenderer>();
        panel.sprite = whiteSprite;
        panel.color = Color.white;
        panel.sortingOrder = 6100;

        GameObject labelGo = new GameObject("Label", typeof(RectTransform));
        labelGo.transform.SetParent(cap.transform, false);

        TextMeshPro text = labelGo.AddComponent<TextMeshPro>();
        text.font = font != null ? font : TMP_Settings.defaultFontAsset;
        text.fontSize = ReferenceFontSize;
        text.text = label;
        text.color = new Color(0.07f, 0.07f, 0.1f, 1f);
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Overflow;
        text.outlineWidth = 0f;
        text.sortingOrder = 6101;
        text.rectTransform.sizeDelta = new Vector2(40f, 10f);
        text.ForceMeshUpdate();
        text.transform.localPosition = new Vector3(0f, 0f, -0.01f);

        KeyCap capData = new KeyCap
        {
            Root = cap,
            Label = text,
            Panel = panelGo.transform,
            CurrentLabel = null
        };
        capData.SetLabel(label);
        return capData;
    }

    private static TMP_Text CreateActionText(Transform parent, TMP_FontAsset font)
    {
        GameObject go = new GameObject("Action", typeof(RectTransform));
        go.transform.SetParent(parent, false);

        TextMeshPro text = go.AddComponent<TextMeshPro>();
        text.font = font != null ? font : TMP_Settings.defaultFontAsset;
        text.fontSize = ReferenceFontSize;
        text.text = "Г";
        text.color = new Color(0.99f, 0.96f, 0.88f, 1f);
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Overflow;
        text.outlineWidth = 0.14f;
        text.outlineColor = new Color32(10, 10, 16, 255);
        text.sortingOrder = 6102;
        text.rectTransform.sizeDelta = new Vector2(60f, 12f);
        text.ForceMeshUpdate();

        float preferredHeight = text.preferredHeight;
        if (preferredHeight < 1f) preferredHeight = ReferenceFontSize * 1.2f;
        text.transform.localScale = Vector3.one * (ActionHeight / preferredHeight);
        text.text = string.Empty;
        return text;
    }

    private static SpriteRenderer CreateSprite(Transform parent, string name, Sprite sprite,
        Color color, float size)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);

        SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.color = color;
        renderer.sortingOrder = 6100;
        go.transform.localScale = Vector3.one * size;
        return renderer;
    }

    private static void EnsureSprites()
    {
        if (whiteSprite == null) whiteSprite = MakeWhiteSprite();
        if (arrowSprite == null) arrowSprite = MakeArrowSprite();
    }

    private static Sprite MakeWhiteSprite()
    {
        const int size = 4;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "InteractionPromptWhite";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        Color32[] pixels = new Color32[size * size];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(255, 255, 255, 255);
        texture.SetPixels32(pixels);
        texture.Apply();

        return Sprite.Create(texture, new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f), size);
    }

    private static Sprite MakeArrowSprite()
    {
        const int size = 64;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "InteractionPromptArrow";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        Vector2 a = new Vector2(32f, 8f);
        Vector2 b = new Vector2(8f, 40f);
        Vector2 c = new Vector2(56f, 40f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                float alpha = InsideTriangle(p, a, b, c) ? 1f : 0f;
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }

        texture.Apply();
        return Sprite.Create(texture, new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f), size);
    }

    private static bool InsideTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Sign(p, a, b);
        float d2 = Sign(p, b, c);
        float d3 = Sign(p, c, a);
        bool hasNegative = d1 < 0f || d2 < 0f || d3 < 0f;
        bool hasPositive = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(hasNegative && hasPositive);
    }

    private static float Sign(Vector2 p1, Vector2 p2, Vector2 p3)
    {
        return (p1.x - p3.x) * (p2.y - p3.y) - (p2.x - p3.x) * (p1.y - p3.y);
    }
}
