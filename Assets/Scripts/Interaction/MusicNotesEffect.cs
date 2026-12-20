using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Spawns small music notes that rise from this point and fade out. Attached to
/// the radio inside the building. Notes are plain world-space SpriteRenderers,
/// not part of the HUD canvas, and are excluded from the building darkness so
/// they stay visible in the interior.
/// </summary>
[DisallowMultipleComponent]
public class MusicNotesEffect : MonoBehaviour
{
    [Header("Spawn")]
    [Tooltip("Пауза между появляющимися нотами.")]
    [SerializeField, Min(0.02f)] private float spawnInterval = 0.45f;
    [SerializeField, Min(1)] private int maxNotes = 20;
    [Tooltip("Радиус разброса точек появления вокруг центра.")]
    [SerializeField, Min(0f)] private float spawnRadius = 0.25f;
    [SerializeField, Min(0f)] private float spawnHeight = 0.15f;

    [Header("Motion")]
    [SerializeField, Min(0.1f)] private float lifetime = 2.4f;
    [SerializeField, Min(0f)] private float riseSpeed = 1.7f;
    [SerializeField, Min(0f)] private float swayAmplitude = 0.3f;
    [SerializeField, Min(0f)] private float swayFrequency = 1.4f;
    [SerializeField, Min(0.01f)] private float minSize = 0.45f;
    [SerializeField, Min(0.01f)] private float maxSize = 0.72f;

    [Header("Look")]
    [SerializeField] private Color noteColor = new Color(0.99f, 0.96f, 0.88f, 1f);
    [SerializeField] private int sortingOrder = 5000;

    private sealed class Note
    {
        public GameObject Go;
        public SpriteRenderer Renderer;
        public Transform Transform;
        public float Age;
        public float Life;
        public Vector3 Origin;
        public float Phase;
        public float Sway;
        public float Size;
    }

    private static Sprite noteSprite;
    private readonly List<Note> notes = new List<Note>();
    private float timer;
    private Camera camera;
    private int spawnCounter;

    private void Awake()
    {
        if (GetComponent<BuildingDarknessIgnore>() == null)
            gameObject.AddComponent<BuildingDarknessIgnore>();
        EnsureSprite();
    }

    private void OnEnable()
    {
        timer = 0f;
    }

    private void OnDisable()
    {
        Clear();
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        if (camera == null) camera = Camera.main;

        for (int i = notes.Count - 1; i >= 0; i--)
        {
            Note note = notes[i];
            if (note.Go == null)
            {
                notes.RemoveAt(i);
                continue;
            }

            note.Age += dt;
            if (note.Age >= note.Life)
            {
                Destroy(note.Go);
                notes.RemoveAt(i);
                continue;
            }

            float t = note.Age / note.Life;
            float sway = Mathf.Sin(note.Age * swayFrequency + note.Phase) * note.Sway * (0.4f + 0.8f * t);
            note.Transform.position = note.Origin + Vector3.up * (riseSpeed * note.Age) + Vector3.right * sway;

            // Fade in quickly, then fade out over the rest of the lifetime.
            float alpha = Mathf.Clamp01(t * 6f) * Mathf.Clamp01(1f - t);
            Color color = noteColor;
            color.a *= alpha;
            note.Renderer.color = color;

            note.Transform.localScale = Vector3.one * (note.Size * (0.85f + 0.3f * t));
            if (camera != null) note.Transform.rotation = camera.transform.rotation;
        }

        timer -= dt;
        if (timer <= 0f && notes.Count < maxNotes)
        {
            timer = spawnInterval;
            Spawn();
        }
    }

    private void Spawn()
    {
        EnsureSprite();
        if (noteSprite == null) return;

        GameObject go = new GameObject("Note");
        go.transform.SetParent(transform, false);

        SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = noteSprite;
        renderer.color = noteColor;
        renderer.sortingOrder = sortingOrder + (spawnCounter++ % 64);

        float angle = Random.value * Mathf.PI * 2f;
        float radius = Mathf.Sqrt(Random.value) * spawnRadius;
        Vector3 origin = transform.position +
            new Vector3(Mathf.Cos(angle) * radius, spawnHeight, Mathf.Sin(angle) * radius);

        go.transform.position = origin;
        go.transform.rotation = camera != null ? camera.transform.rotation : Quaternion.identity;

        Note note = new Note
        {
            Go = go,
            Renderer = renderer,
            Transform = go.transform,
            Age = 0f,
            Life = lifetime * Random.Range(0.85f, 1.15f),
            Origin = origin,
            Phase = Random.value * Mathf.PI * 2f,
            Sway = swayAmplitude * Random.Range(0.6f, 1.3f),
            Size = Random.Range(minSize, maxSize)
        };
        note.Transform.localScale = Vector3.one * note.Size;
        notes.Add(note);
    }

    private void Clear()
    {
        for (int i = 0; i < notes.Count; i++)
        {
            if (notes[i].Go != null) Destroy(notes[i].Go);
        }
        notes.Clear();
        timer = 0f;
    }

    private static void EnsureSprite()
    {
        if (noteSprite == null) noteSprite = BuildNoteSprite();
    }

    private static Sprite BuildNoteSprite()
    {
        const int size = 64;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
        texture.name = "MusicNoteSprite";
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;

        // Stylised eighth note: filled head, vertical stem and a flag.
        Vector2 headCenter = new Vector2(24f, 18f);
        const float headRx = 14f;
        const float headRy = 9.5f;
        float cos = Mathf.Cos(-0.35f);
        float sin = Mathf.Sin(-0.35f);

        Vector2 flagA = new Vector2(39f, 54f);
        Vector2 flagB = new Vector2(39f, 44f);
        Vector2 flagC = new Vector2(54f, 39f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                bool filled = false;

                Vector2 d = p - headCenter;
                Vector2 r = new Vector2(d.x * cos - d.y * sin, d.x * sin + d.y * cos);
                if ((r.x * r.x) / (headRx * headRx) + (r.y * r.y) / (headRy * headRy) <= 1f) filled = true;

                if (p.x >= 34f && p.x <= 39f && p.y >= 16f && p.y <= 54f) filled = true;

                if (InsideTriangle(p, flagA, flagB, flagC)) filled = true;

                texture.SetPixel(x, y, filled ? new Color(1f, 1f, 1f, 1f) : new Color(1f, 1f, 1f, 0f));
            }
        }

        texture.Apply();
        return Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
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
