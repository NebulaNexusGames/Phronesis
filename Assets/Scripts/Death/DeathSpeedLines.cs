using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Screen-space speed lines for the Death scene. They are deliberately driven by
/// unscaled time: holding Shift accelerates the world, while these lines continue
/// travelling from the right edge towards the left at a readable speed.
/// </summary>
[DisallowMultipleComponent]
public sealed class DeathSpeedLines : MonoBehaviour
{
    private sealed class LineState
    {
        public RectTransform Rect;
        public Image Image;
        public float X;
        public float Y;
        public float Speed;
        public float Alpha;
        public Color Tint;
    }

    private LineState[] lines = System.Array.Empty<LineState>();
    private bool built;
    private bool emitting;
    private float intensity;

    /// <summary>Builds a lightweight uGUI overlay without using scene assets.</summary>
    public void Build(int lineCount = 32)
    {
        if (built) return;
        built = true;

        int count = Mathf.Max(1, lineCount);
        lines = new LineState[count];
        RectTransform root = RuntimeUI.Rect(transform, "Lines");
        RuntimeUI.Stretch(root);

        for (int i = 0; i < count; i++)
        {
            GameObject lineObject = new GameObject("SpeedLine_" + (i + 1), typeof(RectTransform));
            RectTransform rect = (RectTransform)lineObject.transform;
            rect.SetParent(root, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(Random.Range(100f, 420f), Random.Range(2f, 7f));

            Image image = RuntimeUI.AddImage(rect, Color.clear);
            image.type = Image.Type.Simple;
            image.raycastTarget = false;
            image.enabled = false;

            LineState state = new LineState
            {
                Rect = rect,
                Image = image,
                X = Random.Range(-0.35f, 1.35f),
                Y = Random.Range(0.04f, 0.96f),
                Speed = Random.Range(1.1f, 2.8f),
                Alpha = Random.Range(0.16f, 0.46f),
                Tint = i % 5 == 0
                    ? new Color(0.25f, 0.75f, 1f, 1f)
                    : i % 7 == 0
                        ? new Color(1f, 0.35f, 0.75f, 1f)
                        : new Color(0.12f, 0.16f, 0.28f, 1f)
            };
            rect.anchorMin = new Vector2(state.X, state.Y);
            rect.anchorMax = rect.anchorMin;
            lines[i] = state;
        }
    }

    public void SetEmitting(bool value)
    {
        emitting = value;
    }

    private void Update()
    {
        if (!built) return;

        float dt = Time.unscaledDeltaTime;
        intensity = Mathf.MoveTowards(intensity, emitting ? 1f : 0f,
            dt * (emitting ? 6f : 4f));
        bool visible = intensity > 0.005f;

        for (int i = 0; i < lines.Length; i++)
        {
            LineState state = lines[i];
            if (state == null) continue;

            if (emitting || visible)
            {
                // X is measured in screen widths. Decreasing it makes every line
                // travel right-to-left; wrapping keeps the effect continuous.
                state.X -= state.Speed * dt;
                if (state.X < -0.35f)
                {
                    state.X = 1.35f;
                    state.Y = Random.Range(0.04f, 0.96f);
                }
                state.Rect.anchorMin = new Vector2(state.X, state.Y);
                state.Rect.anchorMax = state.Rect.anchorMin;
            }

            state.Image.enabled = visible;
            if (!visible) continue;
            Color color = state.Tint;
            color.a = state.Alpha * intensity;
            state.Image.color = color;
        }
    }
}
