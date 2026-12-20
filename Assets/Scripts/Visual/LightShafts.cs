using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// A handful of large, clearly visible light shafts placed in the level. They
/// are not attached to lamps or bloom glints: each shaft is a soft additive
/// column of light with a slow band, sized to be seen from the side-view camera.
///
/// Positions are world-space (an empty anchor means "offset is the position"),
/// so the shafts stay on their landmarks instead of following the player or a
/// moving mob: two at the start corridor, two over the city, two at the frog
/// arena. The shader ignores depth on purpose — the shafts read as light in the
/// air even when a ceiling or arch stands between the camera and their source.
/// </summary>
[DisallowMultipleComponent]
public class LightShafts : MonoBehaviour
{
    [System.Serializable]
    public class BeamSpec
    {
        [Tooltip("Имя объекта сцены, от которого считается offset. Пусто — offset это мировая позиция.")]
        public string anchor = "";
        public Vector3 offset = new Vector3(-170f, 268f, 18f);
        public float angle = -16f;
        public float length = 44f;
        public float topHalfWidth = 2.6f;
        public Color color = new Color(1f, 0.96f, 0.90f, 1f);
        [Range(0f, 1f)] public float intensity = 0.34f;
    }

    [SerializeField] private BeamSpec[] authoredBeams = System.Array.Empty<BeamSpec>();
    [SerializeField] private float bandSpeed = 0.35f;

    private sealed class Shaft
    {
        public MeshRenderer Renderer;
    }

    private readonly List<Shaft> shafts = new List<Shaft>(12);
    private readonly List<Material> materials = new List<Material>(4);
    private Mesh quad;

    private static readonly BeamSpec[] Defaults =
    {
        // Start corridor: two big rays falling into the street around the spawn.
        new BeamSpec { anchor = "", offset = new Vector3(-172f, 270f, 20f), angle = 14f, length = 46f, topHalfWidth = 2.6f, intensity = 0.55f },
        new BeamSpec { anchor = "", offset = new Vector3(-124f, 272f, 24f), angle = -13f, length = 46f, topHalfWidth = 2.3f, intensity = 0.48f },
        // City square.
        new BeamSpec { anchor = "", offset = new Vector3(-348f, 264f, 22f), angle = 16f, length = 42f, topHalfWidth = 2.5f, intensity = 0.52f },
        new BeamSpec { anchor = "", offset = new Vector3(-298f, 266f, 26f), angle = -14f, length = 42f, topHalfWidth = 2.2f, intensity = 0.45f },
        // Frog arena.
        new BeamSpec { anchor = "", offset = new Vector3(-528f, 266f, 20f), angle = 13f, length = 42f, topHalfWidth = 2.3f, intensity = 0.48f },
        new BeamSpec { anchor = "", offset = new Vector3(-368f, 266f, 20f), angle = -13f, length = 42f, topHalfWidth = 2.3f, intensity = 0.48f },
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        // Drawn light shafts are retired: the bright neon/crystal surfaces now
        // bloom through the global post-processing volume instead. Remove any
        // authored host from a scene that still carries one.
        LightShafts[] existing = FindObjectsByType<LightShafts>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < existing.Length; i++)
        {
            if (existing[i] != null) Destroy(existing[i].gameObject);
        }
    }

    private void OnEnable()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDisable()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    private void Start()
    {
        Rebuild();
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Rebuild();
    }

    private void OnDestroy()
    {
        if (quad != null) Destroy(quad);
        for (int i = 0; i < materials.Count; i++)
            if (materials[i] != null) Destroy(materials[i]);
    }

    private void Rebuild()
    {
        // The old additive quads are gone; post-processing supplies the glow.
        for (int i = 0; i < shafts.Count; i++)
        {
            if (shafts[i].Renderer != null) Destroy(shafts[i].Renderer.gameObject);
        }
        shafts.Clear();

        for (int i = 0; i < materials.Count; i++)
            if (materials[i] != null) Destroy(materials[i]);
        materials.Clear();
    }

    private void AddBeam(Vector3 origin, BeamSpec spec)
    {
        GameObject beam = new GameObject("LightShaft_" + spec.angle.ToString("F0"));
        beam.transform.SetParent(transform, false);
        beam.transform.position = origin;
        beam.transform.rotation = Quaternion.Euler(0f, 0f, spec.angle);
        // The mesh is unit-height with a 0.35 half-width at the top.
        beam.transform.localScale = new Vector3(spec.topHalfWidth / 0.35f,
            Mathf.Max(1f, spec.length), 1f);

        MeshFilter filter = beam.AddComponent<MeshFilter>();
        filter.sharedMesh = quad;

        MeshRenderer renderer = beam.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = MaterialFor(spec);
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

        shafts.Add(new Shaft { Renderer = renderer });
    }

    private Material MaterialFor(BeamSpec spec)
    {
        Shader shader = Resources.Load<Shader>("Shaders/LightShaft");
        if (shader == null) shader = Shader.Find("Phronesis/LightShaft");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");

        Material material = new Material(shader)
        {
            name = "LightShaft_Beam",
            renderQueue = 3050
        };
        Color color = spec.color;
        material.SetColor("_Color", new Color(color.r, color.g, color.b, spec.intensity));
        material.SetFloat("_Intensity", 1f);
        material.SetFloat("_EdgeSoftness", 1.15f);
        material.SetFloat("_LengthFade", 0.60f);
        material.SetFloat("_Bands", 0.12f);
        material.SetFloat("_BandSpeed", Mathf.Max(0f, bandSpeed));
        materials.Add(material);
        return material;
    }

    /// <summary>
    /// A wide beam anchored at its top centre and extending downward one unit.
    /// </summary>
    private static Mesh BuildQuad()
    {
        Mesh mesh = new Mesh { name = "LightShaftQuad" };
        mesh.vertices = new[]
        {
            new Vector3(-0.35f, 0f, 0f),
            new Vector3(0.35f, 0f, 0f),
            new Vector3(1.15f, -1f, 0f),
            new Vector3(-1.15f, -1f, 0f)
        };
        mesh.uv = new[]
        {
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(1f, 1f),
            new Vector2(0f, 1f)
        };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        mesh.RecalculateBounds();
        return mesh;
    }
}
