using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shared access to the lava-lamp material used by the menus, pause windows and
/// the loading screen. The asset lives in Resources so the very first scene can
/// use it, while a missing asset falls back to a runtime material created from
/// the shader, keeping the UI functional even if the material is deleted.
/// </summary>
public static class LavaLampMaterial
{
    private const string MaterialPath = "Materials/LavaLampBlackGrey";
    private const string PinkBlueMaterialPath = "Materials/LavaLampPinkBlu";
    private const string ShaderPath = "Shaders/LavaLamp";
    private const string ShaderName = "Phronesis/Lava Lamp";
    private static readonly int LavaTimeId = Shader.PropertyToID("_LavaTime");

    // The 3D variant is a different, opaque shader: it is applied to meshes in
    // the world and must never show the object from the inside.
    private const string Material3DPath = "Materials/LavaLamp3D";
    private const string Shader3DPath = "Shaders/LavaLamp3D";
    private const string Shader3DName = "Phronesis/Lava Lamp 3D";

    // TextMeshPro needs the lava field on an SDF shader so the glyph shape
    // comes from the font atlas while the fill colour comes from the lava.
    private const string TextShaderPath = "Shaders/LavaLampTMP";
    private const string TextShaderName = "Phronesis/Lava Lamp TMP";

    private static Material shared;
    private static Material sharedPinkBlue;
    private static Material shared3D;
    private static bool resolved;
    private static bool resolvedPinkBlue;
    private static bool resolved3D;
    private static LavaLampClock clock;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallClock()
    {
        if (clock != null) return;
        GameObject host = new GameObject("[LavaLampClock]");
        Object.DontDestroyOnLoad(host);
        clock = host.AddComponent<LavaLampClock>();
    }

    // The 2D UI material is shared; a mesh that wants the same look gets its own
    // 3D copy so per-object colours do not leak between objects.
    private static readonly Dictionary<Material, Material> meshCopies = new Dictionary<Material, Material>();

    public static Material Shared
    {
        get
        {
            Ensure();
            return shared;
        }
    }

    /// <summary>
    /// Bright blue/pink lava used as the background fill of hovered buttons.
    /// Loaded from Resources/Materials/LavaLampPinkBlu.mat with a runtime
    /// fallback using the same authored colours and timings.
    /// </summary>
    public static Material PinkBlue
    {
        get
        {
            EnsurePinkBlue();
            return sharedPinkBlue;
        }
    }

    /// <summary>
    /// The opaque 3D lava material for meshes. Falls back to a runtime material
    /// so a deleted asset cannot leave an object with a pink placeholder.
    /// </summary>
    public static Material Shared3D
    {
        get
        {
            Ensure3D();
            return shared3D;
        }
    }

    public static bool IsAvailable
    {
        get { return Shared != null; }
    }

    public static bool Is3DAvailable
    {
        get { return Shared3D != null; }
    }

    /// <summary>
    /// Assigns the 3D lava material to every renderer of an object (and its
    /// children) that already uses a lava material. A mesh wearing the flat 2D
    /// UI shader gets a 3D copy with the same colours, because the 2D shader is
    /// transparent and would show the object from the inside. Nothing else is
    /// replaced, so mixed objects keep their other materials.
    /// </summary>
    public static int ApplyToLavaRenderers(GameObject root)
    {
        if (root == null) return 0;
        Material material = Shared3D;
        if (material == null) return 0;

        int applied = 0;
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null) continue;
            if (renderer is SpriteRenderer) continue;

            Material[] materials = renderer.sharedMaterials;
            if (materials == null || materials.Length == 0) continue;

            bool changed = false;
            for (int m = 0; m < materials.Length; m++)
            {
                Material current = materials[m];
                if (current == null) continue;
                string shaderName = current.shader != null ? current.shader.name : string.Empty;
                if (shaderName == ShaderName)
                {
                    materials[m] = MeshCopyOf(current);
                    changed = true;
                }
                else if (shaderName == Shader3DName && current != material)
                {
                    materials[m] = material;
                    changed = true;
                }
            }

            if (!changed) continue;
            renderer.sharedMaterials = materials;
            applied++;
        }

        return applied;
    }

    /// <summary>
    /// Scene-wide upgrade: every world mesh still wearing the flat 2D lava
    /// shader is switched to the opaque 3D one. Called after each scene load so
    /// an authored material cannot be seen from the inside.
    /// </summary>
    public static int UpgradeSceneMeshes()
    {
        if (Shared3D == null) return 0;

        int applied = 0;
        Renderer[] renderers = Object.FindObjectsByType<Renderer>(
            FindObjectsInactive.Include);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null) continue;
            // Sprites are meant to use the transparent variant; UI graphics are
            // not Renderers at all and never reach this loop.
            if (renderer is SpriteRenderer) continue;

            Material[] materials = renderer.sharedMaterials;
            if (materials == null || materials.Length == 0) continue;

            bool changed = false;
            for (int m = 0; m < materials.Length; m++)
            {
                Material current = materials[m];
                if (current == null || current.shader == null) continue;
                if (current.shader.name != ShaderName) continue;
                materials[m] = MeshCopyOf(current);
                changed = true;
            }

            if (!changed) continue;
            renderer.sharedMaterials = materials;
            applied++;
        }

        return applied;
    }

    /// <summary>
    /// Builds (and caches) an opaque 3D copy of a 2D lava material, keeping the
    /// authored colours so the object looks the way the level designer set it up.
    /// </summary>
    private static Material MeshCopyOf(Material source)
    {
        Material material3D = Shared3D;
        if (source == null) return material3D;

        if (meshCopies.TryGetValue(source, out Material cached) && cached != null)
            return cached;

        if (material3D == null) return null;

        Material copy = new Material(material3D)
        {
            name = source.name + " (3D)",
            hideFlags = HideFlags.DontSave
        };
        CopyColor(source, copy, "_BackgroundColor");
        CopyColor(source, copy, "_ColorA");
        CopyColor(source, copy, "_ColorB");
        CopyFloat(source, copy, "_FlowSpeed");
        CopyFloat(source, copy, "_Scale");
        CopyFloat(source, copy, "_Wobble");
        CopyFloat(source, copy, "_Threshold");
        CopyFloat(source, copy, "_Softness");

        meshCopies[source] = copy;
        return copy;
    }

    private static void CopyColor(Material from, Material to, string property)
    {
        if (from == null || to == null) return;
        if (!from.HasProperty(property)) return;
        // CopyPropertiesFromMaterial() rebuilds the destination property map
        // from the source material, so properties that only exist on the
        // destination shader report HasProperty == false until written here.
        to.SetColor(property, from.GetColor(property));
    }

    private static void CopyFloat(Material from, Material to, string property)
    {
        if (from == null || to == null) return;
        if (!from.HasProperty(property)) return;
        // See CopyColor: do not gate on to.HasProperty() after a copy.
        to.SetFloat(property, from.GetFloat(property));
    }

    /// <summary>
    /// Feeds unscaled time to the lava shader. Unity's built-in shader clock
    /// stops with Time.timeScale, which used to freeze the lava in the pause
    /// menu; the persistent scene-fade runner calls this every frame instead.
    /// </summary>
    public static void Tick()
    {
        Shader.SetGlobalFloat(LavaTimeId, Time.unscaledTime);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        shared = null;
        resolved = false;
        sharedPinkBlue = null;
        resolvedPinkBlue = false;
        shared3D = null;
        resolved3D = false;
        meshCopies.Clear();
        clock = null;
    }

    private static void Ensure3D()
    {
        if (resolved3D) return;
        resolved3D = true;

        shared3D = Resources.Load<Material>(Material3DPath);
        if (shared3D != null) return;

        Shader shader = Resources.Load<Shader>(Shader3DPath);
        if (shader == null) shader = Shader.Find(Shader3DName);
        if (shader == null) return;

        shared3D = new Material(shader)
        {
            name = "LavaLamp3D (runtime)",
            hideFlags = HideFlags.DontSave
        };
        shared3D.SetColor("_BackgroundColor", new Color(0.015f, 0.015f, 0.02f, 1f));
        shared3D.SetColor("_ColorA", new Color(0.11f, 0.11f, 0.125f, 1f));
        shared3D.SetColor("_ColorB", new Color(0.42f, 0.42f, 0.45f, 1f));
        shared3D.SetFloat("_FlowSpeed", 0.35f);
        shared3D.SetFloat("_Scale", 1.5f);
        shared3D.SetFloat("_Wobble", 0.6f);
        shared3D.SetFloat("_Threshold", 1.65f);
        shared3D.SetFloat("_Softness", 0.5f);
        shared3D.SetFloat("_Brightness", 1f);
        shared3D.SetColor("_RimColor", new Color(0.55f, 0.10f, 0.20f, 1f));
        shared3D.SetFloat("_RimPower", 3f);
        shared3D.SetFloat("_RimStrength", 0.35f);
    }

    /// <summary>
    /// Builds a TextMeshPro material for one label: it keeps the label's font
    /// atlas and SDF metrics from <paramref name="originalFontMaterial"/> while
    /// filling the glyphs with the exact authored LavaLampPinkBlu colours and
    /// animation. Returns null when the TMP lava shader is unavailable.
    /// </summary>
    public static Material CreateTextMaterial(Material originalFontMaterial)
    {
        Shader shader = Resources.Load<Shader>(TextShaderPath);
        if (shader == null) shader = Shader.Find(TextShaderName);
        if (shader == null) return null;

        Material material = new Material(shader)
        {
            name = "LavaLampPinkBluTMP (runtime)",
            hideFlags = HideFlags.HideAndDontSave
        };

        if (originalFontMaterial != null)
        {
            material.CopyPropertiesFromMaterial(originalFontMaterial);

            string[] sourceKeywords = originalFontMaterial.shaderKeywords;
            if (sourceKeywords != null && sourceKeywords.Length > 0)
            {
                List<string> keptKeywords = new List<string>();
                for (int i = 0; i < sourceKeywords.Length; i++)
                {
                    string keyword = sourceKeywords[i];
                    if (keyword == "OUTLINE_ON" || keyword == "UNDERLAY_ON" ||
                        keyword == "UNDERLAY_INNER" || keyword == "UNITY_UI_CLIP_RECT" ||
                        keyword == "UNITY_UI_ALPHACLIP")
                        keptKeywords.Add(keyword);
                }
                material.shaderKeywords = keptKeywords.ToArray();
            }
        }

        // Copying the TMP font material must not replace the lava parameters.
        ApplyPinkBlueValues(material);

        if (originalFontMaterial != null)
        {
            Texture atlas = originalFontMaterial.GetTexture("_MainTex");
            if (atlas != null) material.SetTexture("_MainTex", atlas);
        }
        return material;
    }

    private static void ApplyPinkBlueValues(Material material)
    {
        if (material == null) return;

        Material source = PinkBlue;
        if (source != null)
        {
            CopyColor(source, material, "_BackgroundColor");
            CopyColor(source, material, "_ColorA");
            CopyColor(source, material, "_ColorB");
            CopyFloat(source, material, "_Alpha");
            CopyFloat(source, material, "_FlowSpeed");
            CopyFloat(source, material, "_Scale");
            CopyFloat(source, material, "_Wobble");
            CopyFloat(source, material, "_Threshold");
            CopyFloat(source, material, "_Softness");
            CopyFloat(source, material, "_Aspect");
            CopyFloat(source, material, "_UseVertexColor");
            return;
        }

        material.SetColor("_BackgroundColor", new Color(0f, 0f, 1f, 1f));
        material.SetColor("_ColorA", new Color(0.7803922f, 0.08235294f, 0.5215687f, 1f));
        material.SetColor("_ColorB", new Color(1f, 0.07843138f, 0.5764706f, 1f));
        material.SetFloat("_Alpha", 1f);
        material.SetFloat("_FlowSpeed", 0.42f);
        material.SetFloat("_Scale", 2.1f);
        material.SetFloat("_Wobble", 0.5f);
        material.SetFloat("_Threshold", 0.5f);
        material.SetFloat("_Softness", 0.12f);
        material.SetFloat("_Aspect", 1.65f);
        material.SetFloat("_UseVertexColor", 1f);
    }

    private static void EnsurePinkBlue()
    {
        if (resolvedPinkBlue) return;
        resolvedPinkBlue = true;

        sharedPinkBlue = Resources.Load<Material>(PinkBlueMaterialPath);
        if (sharedPinkBlue != null) return;

        Shader shader = Resources.Load<Shader>(ShaderPath);
        if (shader == null) shader = Shader.Find(ShaderName);
        if (shader == null) return;

        sharedPinkBlue = new Material(shader)
        {
            name = "LavaLampPinkBlu (runtime)",
            hideFlags = HideFlags.DontSave
        };
        sharedPinkBlue.SetColor("_BackgroundColor", new Color(0f, 0f, 1f, 1f));
        sharedPinkBlue.SetColor("_ColorA", new Color(0.7803922f, 0.08235294f, 0.5215687f, 1f));
        sharedPinkBlue.SetColor("_ColorB", new Color(1f, 0.07843138f, 0.5764706f, 1f));
        sharedPinkBlue.SetFloat("_Alpha", 1f);
        sharedPinkBlue.SetFloat("_Aspect", 1.65f);
        sharedPinkBlue.SetFloat("_FlowSpeed", 0.42f);
        sharedPinkBlue.SetFloat("_Scale", 2.1f);
        sharedPinkBlue.SetFloat("_Softness", 0.12f);
        sharedPinkBlue.SetFloat("_Threshold", 0.5f);
        sharedPinkBlue.SetFloat("_Wobble", 0.5f);
        sharedPinkBlue.SetFloat("_UseVertexColor", 1f);
    }

    private static void Ensure()
    {
        if (resolved) return;
        resolved = true;

        shared = Resources.Load<Material>(MaterialPath);
        if (shared != null) return;

        Shader shader = Resources.Load<Shader>(ShaderPath);
        if (shader == null) shader = Shader.Find(ShaderName);
        if (shader == null) return;

        shared = new Material(shader)
        {
            name = "LavaLamp (runtime)",
            hideFlags = HideFlags.DontSave
        };
        shared.SetColor("_BackgroundColor", new Color(0.015f, 0.015f, 0.02f, 1f));
        shared.SetColor("_ColorA", new Color(0.11f, 0.11f, 0.125f, 1f));
        shared.SetColor("_ColorB", new Color(0.42f, 0.42f, 0.45f, 1f));
        shared.SetFloat("_FlowSpeed", 0.35f);
        shared.SetFloat("_Scale", 1.5f);
        shared.SetFloat("_Wobble", 0.6f);
        shared.SetFloat("_Threshold", 1.65f);
        shared.SetFloat("_Softness", 0.5f);
        shared.SetFloat("_Aspect", 1.65f);
        shared.SetFloat("_UseVertexColor", 1f);
    }

    /// <summary>
    /// Replaces the background of an image with the lava lamp while preserving
    /// the image's current alpha (windows stay as translucent as they were).
    /// </summary>
    public static bool TryApplyBackground(Image image)
    {
        Material material = Shared;
        if (image == null || material == null) return false;

        image.material = material;
        Color color = image.color;
        image.color = new Color(1f, 1f, 1f, color.a);
        return true;
    }

    /// <summary>
    /// Applies the bright PinkBlue lava material while preserving the image's
    /// current alpha. The sprite silhouette (alpha) masks the lava.
    /// </summary>
    public static bool TryApplyPinkBlue(Image image)
    {
        Material material = PinkBlue;
        if (image == null || material == null) return false;

        image.material = material;
        Color color = image.color;
        image.color = new Color(1f, 1f, 1f, color.a);
        return true;
    }

    /// <summary>
    /// Builds a non-raycastable full-rect lava overlay above an existing Image.
    /// Used for button hover so the authored background can be restored on exit.
    /// </summary>
    public static Image CreateOverlay(Image source, string name, Material material = null)
    {
        if (source == null) return null;

        RectTransform rect = RuntimeUI.Rect(source.rectTransform, name);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.localScale = Vector3.one;
        rect.SetAsFirstSibling();

        Image overlay = RuntimeUI.AddImage(rect, new Color(1f, 1f, 1f, 0f));
        overlay.sprite = source.sprite;
        overlay.type = source.type;
        overlay.preserveAspect = source.preserveAspect;
        overlay.material = material != null ? material : Shared;
        overlay.raycastTarget = false;
        return overlay;
    }
}

/// <summary>Continuously animates lava materials in every scene, including before any fade.</summary>
internal sealed class LavaLampClock : MonoBehaviour
{
    private static readonly int PanelOriginId = Shader.PropertyToID("_LavaPanelOrigin");
    private static readonly int PanelSizeId = Shader.PropertyToID("_LavaPanelSize");
    private static int externalPropertyBlockVersion;
    private int appliedPropertyBlockVersion = -1;

    /// <summary>
    /// Other systems (building darkening, parry dimmer) overwrite whole renderer
    /// property blocks. Signal the clock so it restores the lava panel block once
    /// after them, matching its original write-every-frame behavior.
    /// </summary>
    internal static void NotifyExternalPropertyBlockWrite()
    {
        externalPropertyBlockVersion++;
    }

    private sealed class LavaPanel
    {
        public Renderer Renderer;
        public MaterialPropertyBlock Block;
        public CharacterBody Character;
        public Transform Parent;
        public Vector3 AppliedCenter;
        public Vector3 AppliedSize;
        public bool HasApplied;
    }

    private readonly List<LavaPanel> lavaPanels = new();
    private readonly Dictionary<Renderer, LavaPanel> lavaPanelLookup = new();
    private readonly Dictionary<CharacterBody, Bounds> characterPanels = new();
    private readonly List<Material> materialBuffer = new();
    private readonly List<Renderer> characterPartBuffer = new();
    private float scanAt;

    private void Update()
    {
        LavaLampMaterial.Tick();
        if (Time.unscaledTime >= scanAt)
        {
            scanAt = Time.unscaledTime + 1f;
            Renderer[] all = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude);
            for (int i = 0; i < all.Length; i++)
            {
                Renderer renderer = all[i];
                if (renderer == null || lavaPanelLookup.ContainsKey(renderer)) continue;
                materialBuffer.Clear();
                renderer.GetSharedMaterials(materialBuffer);
                bool usesLava = false;
                for (int m = 0; m < materialBuffer.Count; m++)
                    if (materialBuffer[m] != null && materialBuffer[m].HasProperty(PanelOriginId)) { usesLava = true; break; }
                if (!usesLava) continue;

                MaterialPropertyBlock block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                var panel = new LavaPanel
                {
                    Renderer = renderer,
                    Block = block,
                    Character = renderer.GetComponentInParent<CharacterBody>(),
                    Parent = renderer.transform.parent
                };
                lavaPanelLookup.Add(renderer, panel);
                lavaPanels.Add(panel);
            }
        }

        // Refresh each panel every frame. The pattern is projected relative to
        // the object's current bounds, so it travels with moving objects rather
        // than sliding across their surfaces. Character parts share one panel.
        int blockVersion = externalPropertyBlockVersion;
        bool forceBlocks = blockVersion != appliedPropertyBlockVersion;
        appliedPropertyBlockVersion = blockVersion;
        bool removedStalePanel = false;
        characterPanels.Clear();
        for (int i = lavaPanels.Count - 1; i >= 0; i--)
        {
            LavaPanel panel = lavaPanels[i];
            Renderer renderer = panel.Renderer;
            if (renderer == null)
            {
                lavaPanels.RemoveAt(i);
                removedStalePanel = true;
                continue;
            }

            CharacterBody character = panel.Character;
            Transform parent = renderer.transform.parent;
            if (parent != panel.Parent)
            {
                panel.Parent = parent;
                character = renderer.GetComponentInParent<CharacterBody>();
                panel.Character = character;
            }
            else if (character != null && !renderer.transform.IsChildOf(character.transform))
            {
                character = renderer.GetComponentInParent<CharacterBody>();
                panel.Character = character;
            }
            Bounds panelBounds;
            if (character != null)
            {
                if (!characterPanels.TryGetValue(character, out panelBounds))
                {
                    characterPartBuffer.Clear();
                    character.GetComponentsInChildren(true, characterPartBuffer);
                    bool hasBounds = false;
                    panelBounds = new Bounds(character.transform.position, Vector3.one);
                    for (int p = 0; p < characterPartBuffer.Count; p++)
                    {
                        Renderer part = characterPartBuffer[p];
                        if (part == null || part is SpriteRenderer) continue;
                        if (!hasBounds) { panelBounds = part.bounds; hasBounds = true; }
                        else panelBounds.Encapsulate(part.bounds);
                    }
                    if (!hasBounds) panelBounds = new Bounds(character.transform.position, Vector3.one);
                    characterPanels.Add(character, panelBounds);
                }
            }
            else
            {
                panelBounds = renderer.bounds;
            }

            Vector3 center = panelBounds.center;
            Vector3 size = panelBounds.size;
            if (!forceBlocks && panel.HasApplied &&
                panel.AppliedCenter.x == center.x && panel.AppliedCenter.y == center.y && panel.AppliedCenter.z == center.z &&
                panel.AppliedSize.x == size.x && panel.AppliedSize.y == size.y && panel.AppliedSize.z == size.z)
                continue;

            MaterialPropertyBlock block = panel.Block;
            block.SetVector(PanelOriginId, center);
            block.SetVector(PanelSizeId, size);
            renderer.SetPropertyBlock(block);
            panel.AppliedCenter = center;
            panel.AppliedSize = size;
            panel.HasApplied = true;
        }

        if (removedStalePanel)
        {
            // Rebuild instead of removing by a destroyed key, whose hashing may
            // no longer match the original entry.
            lavaPanelLookup.Clear();
            for (int i = 0; i < lavaPanels.Count; i++)
                lavaPanelLookup[lavaPanels[i].Renderer] = lavaPanels[i];
        }
    }
}
