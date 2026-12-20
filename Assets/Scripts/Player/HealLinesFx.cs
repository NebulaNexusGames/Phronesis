using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Vertical streaks that rise around the character while the tactility heal is
/// running. Everything is built at runtime (a generated gradient sprite), so the
/// effect needs no authored particles and works in every scene.
/// </summary>
[DisallowMultipleComponent]
public sealed class HealLinesFx : MonoBehaviour
{
    private const int LineCount = 16;
    private const float Depth = -0.4f;

    private static Sprite lineSprite;

    private sealed class Line
    {
        public Transform Tr;
        public SpriteRenderer Sr;
        public float X;
        public float Y;
        public float Speed;
        public float Height;
        public float Width;
        public float Life;
        public float Age;
        public Color Color;
    }

    private readonly List<Line> lines = new List<Line>(LineCount);
    private float radius = 0.85f;
    private bool stopping;

    private static readonly Color BluColor = new Color(0.45f, 0.62f, 1f, 0.85f);
    private static readonly Color RoseColor = new Color(1f, 0.42f, 0.78f, 0.85f);

    /// <summary>Creates the effect under the healed body (lives for the heal).</summary>
    public static HealLinesFx Attach(Transform parent)
    {
        if (parent == null) return null;

        GameObject go = new GameObject("HealLinesFx");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = Vector3.zero;
        HealLinesFx fx = go.AddComponent<HealLinesFx>();
        fx.Build();
        return fx;
    }

    /// <summary>Stops spawning new streaks; the visible ones finish their run.</summary>
    public void Stop()
    {
        stopping = true;
    }

    private void Build()
    {
        Sprite sprite = LineSprite();

        for (int i = 0; i < LineCount; i++)
        {
            GameObject lineGo = new GameObject("Line" + i);
            lineGo.transform.SetParent(transform, false);

            SpriteRenderer renderer = lineGo.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.sortingOrder = 24;
            renderer.color = Color.clear;

            Line line = new Line
            {
                Tr = lineGo.transform,
                Sr = renderer,
                Color = i % 2 == 0 ? BluColor : RoseColor
            };
            Respawn(line, true);
            lines.Add(line);
        }
    }

    private void Update()
    {
        float dt = Time.deltaTime;

        bool anyAlive = false;
        for (int i = 0; i < lines.Count; i++)
        {
            Line line = lines[i];
            line.Age += dt;
            line.Y += line.Speed * dt;

            float t = Mathf.Clamp01(line.Age / line.Life);
            if (t >= 1f)
            {
                if (stopping) continue;
                Respawn(line, false);
                t = 0f;
            }

            anyAlive = true;
            line.Tr.localPosition = new Vector3(line.X, line.Y, Depth);
            line.Tr.localScale = new Vector3(line.Width, line.Height, 1f);

            Color color = line.Color;
            // Fade in quickly, fade out over the last part of the run.
            color.a *= Mathf.Clamp01(t * 6f) * (1f - t * t);
            line.Sr.color = color;
        }

        if (stopping && !anyAlive) Destroy(gameObject);
    }

    private void Respawn(Line line, bool spreadStart)
    {
        float range = radius + RandomRange(-0.08f, 0.08f);
        line.X = RandomRange(-range, range);
        line.Y = spreadStart ? RandomRange(-0.4f, 2.2f) : RandomRange(-0.45f, -0.15f);
        line.Speed = RandomRange(1.1f, 2.4f);
        line.Height = RandomRange(0.55f, 1.5f);
        line.Width = RandomRange(0.05f, 0.11f);
        line.Life = RandomRange(0.5f, 0.95f);
        line.Age = spreadStart ? line.Life * RandomRange(0f, 0.62f) : 0f;

        line.Tr.localPosition = new Vector3(line.X, line.Y, Depth);
        line.Tr.localScale = new Vector3(line.Width, line.Height, 1f);
        line.Sr.color = line.Color;
    }

    private float RandomRange(float min, float max)
    {
        return Random.Range(min, max);
    }

    private static Sprite LineSprite()
    {
        if (lineSprite != null) return lineSprite;

        const int width = 32;
        const int height = 32;
        Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };

        for (int y = 0; y < height; y++)
        {
            float t = y / (float)(height - 1);
            // Bright middle, soft ends so the streak reads as a light line.
            float alpha = Mathf.Clamp01(Mathf.Sin(t * Mathf.PI) * 1.35f);
            Color color = new Color(1f, 1f, 1f, alpha);
            for (int x = 0; x < width; x++) texture.SetPixel(x, y, color);
        }
        texture.Apply();

        // 32 px / 32 PPU = exactly one world unit, so localScale is world size.
        lineSprite = Sprite.Create(texture, new Rect(0f, 0f, width, height),
            new Vector2(0.5f, 0f), height, 0, SpriteMeshType.FullRect);
        lineSprite.hideFlags = HideFlags.HideAndDontSave;
        return lineSprite;
    }
}
