using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Main-menu button hover: the label lights up with a blue-to-pink horizontal
/// gradient, and the button background fills with the shared lava-lamp material.
/// The lava lives on a separate overlay child, so the authored background is
/// untouched and returns instantly when the pointer leaves.
/// </summary>
[DisallowMultipleComponent]
public sealed class MenuButtonHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    // Authored interface accents: exactly #0000FF and #FF00FF.
    public static readonly Color Blue = new Color(0f, 0f, 1f);
    public static readonly Color Pink = new Color(1f, 0f, 1f);

    [SerializeField] private float fadeSpeed = 7f;
    [SerializeField, Range(1f, 1.2f)] private float hoverScale = 1.08f;

    /// <summary>
    /// Off for buttons that must keep the label gradient but must not fill with
    /// the lava-lamp material (the saves window's Back button).
    /// </summary>
    [SerializeField] private bool lavaLamp = true;

    public bool LavaLamp
    {
        get { return lavaLamp; }
        set { lavaLamp = value; }
    }

    private TMP_Text label;
    private Image background;
    private Image lavaOverlay;
    private Color baseColor = Color.white;
    private float amount;
    private bool hovered;
    private Vector3 baseScale = Vector3.one;

    private void Awake()
    {
        baseScale = transform.localScale;
        if (label == null) label = GetComponentInChildren<TMP_Text>(true);
        if (label != null)
        {
            baseColor = label.color;
            label.enableVertexGradient = false;
        }

        background = GetComponent<Image>();
        if (background == null)
        {
            Button button = GetComponent<Button>();
            if (button != null) background = button.targetGraphic as Image;
        }
        if (background == null) background = GetComponentInChildren<Image>(true);
    }

    private void OnEnable()
    {
        amount = 0f;
        hovered = false;
        Apply();
    }

    private void OnDisable()
    {
        hovered = false;
        amount = 0f;
        transform.localScale = baseScale;
        Apply();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        hovered = true;
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        hovered = false;
    }

    private void Update()
    {
        float target = hovered ? 1f : 0f;
        amount = Mathf.MoveTowards(amount, target, fadeSpeed * Time.unscaledDeltaTime);
        transform.localScale = baseScale * Mathf.Lerp(1f, hoverScale, amount);
        Apply();
    }

    private void Apply()
    {
        ApplyLava();

        if (label == null) return;

        if (amount <= 0.001f)
        {
            label.enableVertexGradient = false;
            label.color = baseColor;
            return;
        }

        label.enableVertexGradient = true;
        Color left = Color.Lerp(baseColor, Blue, amount);
        Color right = Color.Lerp(baseColor, Pink, amount);
        left.a = baseColor.a;
        right.a = baseColor.a;

        VertexGradient gradient = label.colorGradient;
        gradient.topLeft = left;
        gradient.bottomLeft = left;
        gradient.topRight = right;
        gradient.bottomRight = right;
        label.colorGradient = gradient;

        // Vertex gradients are ignored while the base colour alpha is zero.
        label.color = baseColor;
    }

    private void ApplyLava()
    {
        if (!lavaLamp || amount <= 0.001f)
        {
            if (lavaOverlay != null) lavaOverlay.enabled = false;
            return;
        }

        if (lavaOverlay == null)
        {
            if (background == null || !LavaLampMaterial.IsAvailable) return;
            lavaOverlay = LavaLampMaterial.CreateOverlay(background, "LavaHover");
            if (lavaOverlay == null) return;
        }

        lavaOverlay.enabled = true;

        Color color = lavaOverlay.color;
        color.a = Mathf.Clamp01(amount);
        lavaOverlay.color = color;
    }
}
