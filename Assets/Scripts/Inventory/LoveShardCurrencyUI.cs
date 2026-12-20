using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Builds the top-right HUD counter at runtime. The icon comes from the authored
/// WeaponPreviewRig/ShardIcon preview; no icon object, camera or texture is created.
/// </summary>
[DisallowMultipleComponent]
public class LoveShardCurrencyUI : MonoBehaviour
{
    private const string CounterName = "LoveShardCounter";
    private const string ShardIconName = "ShardIcon";
    private const string LegacyShardIconName = "LoveShardIcon";

    [SerializeField] private RawImage icon;
    [SerializeField] private Text countLabel;

    private static Texture iconTexture;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        // Menu and intro are interface-only scenes; the wallet counter belongs to
        // gameplay and must not be attached to their canvases. The Prototype scene
        // has its own authored counter, so nothing is lost when gameplay starts.
        if (IsInterfaceOnlyScene()) return;

        // Keep exactly one working counter. A scene saved with a broken script
        // reference used to leave an orphan object that rendered its old "0"
        // label while Bootstrap made a second, working counter on top of it.
        LoveShardCurrencyUI[] existing = FindObjectsByType<LoveShardCurrencyUI>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (existing.Length > 0)
        {
            LoveShardCurrencyUI keep = existing[0];
            for (int i = 1; i < existing.Length; i++)
            {
                if (existing[i] != null && existing[i] != keep)
                    Destroy(existing[i].gameObject);
            }
            if (keep != null) keep.EnsureWired();
            return;
        }

        // Remove any orphan counter left by an older broken scene object before
        // creating the runtime counter in its place.
        GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
        for (int i = 0; i < all.Length; i++)
        {
            GameObject go = all[i];
            if (go == null || go.name != CounterName || !go.scene.IsValid() || !go.scene.isLoaded)
                continue;
            if (go.GetComponent<LoveShardCurrencyUI>() != null) continue;
            Destroy(go);
        }

        Canvas canvas = FindAnyObjectByType<Canvas>();
        if (canvas == null) return;

        GameObject root = new GameObject(CounterName, typeof(RectTransform), typeof(CanvasRenderer));
        root.transform.SetParent(canvas.transform, false);

        RectTransform rect = root.GetComponent<RectTransform>();
        rect.anchorMin = Vector2.one;
        rect.anchorMax = Vector2.one;
        rect.pivot = Vector2.one;
        rect.anchoredPosition = new Vector2(-28f, -28f);
        rect.sizeDelta = new Vector2(220f, 64f);

        GameObject iconObject = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
        iconObject.transform.SetParent(root.transform, false);
        RectTransform iconRect = iconObject.GetComponent<RectTransform>();
        iconRect.anchorMin = Vector2.one;
        iconRect.anchorMax = Vector2.one;
        iconRect.pivot = Vector2.one;
        iconRect.anchoredPosition = Vector2.zero;
        iconRect.sizeDelta = new Vector2(56f, 56f);

        RawImage image = iconObject.GetComponent<RawImage>();
        image.raycastTarget = false;
        image.enabled = false;

        GameObject labelObject = new GameObject("Count", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        labelObject.transform.SetParent(root.transform, false);
        RectTransform labelRect = labelObject.GetComponent<RectTransform>();
        labelRect.anchorMin = Vector2.one;
        labelRect.anchorMax = Vector2.one;
        labelRect.pivot = new Vector2(1f, 0.5f);
        labelRect.anchoredPosition = new Vector2(-64f, -32f);
        labelRect.sizeDelta = new Vector2(150f, 56f);

        Text label = labelObject.GetComponent<Text>();
        label.font = ResolveFont();
        label.fontSize = 32;
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.MiddleLeft;
        label.color = Color.white;
        label.raycastTarget = false;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
        label.verticalOverflow = VerticalWrapMode.Overflow;
        label.text = LoveShardCurrency.Count.ToString();
        label.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.85f);

        LoveShardCurrencyUI ui = root.AddComponent<LoveShardCurrencyUI>();
        ui.icon = image;
        ui.countLabel = label;
    }

    private static bool IsInterfaceOnlyScene()
    {
        // Checked by scene name first (Menu/AlphaIntro); the component lookups
        // also cover the same screens loaded under a non-standard scene name.
        string sceneName = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (sceneName == "Menu" || sceneName == "AlphaIntro") return true;
        if (FindAnyObjectByType<MainMenu>(FindObjectsInactive.Include) != null) return true;
        return FindAnyObjectByType<AlphaIntro>(FindObjectsInactive.Include) != null;
    }

    private void OnEnable()
    {
        EnsureWired();
        LoveShardCurrency.Changed += Refresh;
        Refresh(LoveShardCurrency.Count);
    }

    /// <summary>
    /// Scene instances can lose their serialized child references. Resolve them
    /// by the stable child names so the authored counter repairs itself instead
    /// of staying as an iconless "0" while a duplicate is built at runtime.
    /// </summary>
    private void EnsureWired()
    {
        if (icon == null)
        {
            Transform iconChild = transform.Find("Icon");
            if (iconChild != null) icon = iconChild.GetComponent<RawImage>();
            if (icon == null) icon = GetComponentInChildren<RawImage>(true);
        }

        if (countLabel == null)
        {
            Transform countChild = transform.Find("Count");
            if (countChild != null) countLabel = countChild.GetComponent<Text>();
            if (countLabel == null) countLabel = GetComponentInChildren<Text>(true);
        }

        // Authored scene instance: keep the label on the same display font as
        // the runtime-created one, otherwise it silently stays on Arial.
        if (countLabel != null)
        {
            Font display = ResolveFont();
            if (display != null && countLabel.font != display) countLabel.font = display;
        }
    }

    private void OnDisable()
    {
        LoveShardCurrency.Changed -= Refresh;
    }

    private void Update()
    {
        if (icon != null && !icon.enabled)
            TryAssignIcon();
    }

    private void Refresh(int count)
    {
        EnsureWired();
        if (countLabel != null) countLabel.text = count.ToString();
        TryAssignIcon();
    }

    private void TryAssignIcon()
    {
        EnsureWired();
        if (icon == null) return;

        Texture texture = ResolveIconTexture();
        if (texture == null) return;

        icon.enabled = true;
        icon.texture = texture;
        icon.uvRect = new Rect(0f, 0f, 1f, 1f);
        icon.color = Color.white;
    }

    private static Font ResolveFont()
    {
        // Same display font as the rest of the game (Cyrillic + Latin + digits).
        Font font = Resources.Load<Font>("Fonts/RuslanDisplay");
        if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font == null) font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        if (font == null) font = Font.CreateDynamicFontFromOSFont("Arial", 32);
        return font;
    }

    /// <summary>
    /// Uses the authored WeaponPreviewRig/ShardIcon camera target. Nothing is
    /// instantiated or rendered on demand: the icon is already part of the scene.
    /// </summary>
    internal static Texture ResolveIconTexture()
    {
        if (iconTexture != null) return iconTexture;

        WeaponPreviewRig rig = FindAnyObjectByType<WeaponPreviewRig>(FindObjectsInactive.Include);
        if (rig == null) return null;

        Transform shardIcon = null;
        Transform[] children = rig.GetComponentsInChildren<Transform>(true);
        foreach (string iconName in new[] { ShardIconName, LegacyShardIconName })
        {
            foreach (Transform child in children)
            {
                if (child != null && child.name == iconName)
                {
                    shardIcon = child;
                    break;
                }
            }
            if (shardIcon != null) break;
        }
        if (shardIcon == null) return null;

        Camera camera = shardIcon.GetComponentInChildren<Camera>(true);
        if (camera == null) return null;

        iconTexture = camera.targetTexture;
        return iconTexture;
    }
}
