using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Interior volume trigger. While a player character is inside:
/// - every visible scene renderer outside the playable characters is darkened
///   with runtime material overrides/property blocks, leaving authored assets
///   untouched; empty-block mesh renderers use SRP-compatible material instances;
/// - renderers physically inside this volume stay lit;
/// - inventory icons rendered by WeaponPreviewRig cameras are never darkened;
/// - the configured building objects are hidden.
/// When the last character leaves, the brightness and hidden objects are
/// restored. The darkening is shared/ref-counted, so overlapping volumes (for
/// example a shop inside the building) do not stack into pure black.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public class BuildingArea : MonoBehaviour
{
    [Header("Trigger")]
    [SerializeField] private string playerTag = "Player";

    [Header("Darkness")]
    [Tooltip("Яркость всего мира внутри здания: 1 = без изменений, 0 = полностью чёрный.")]
    [SerializeField, Range(0.01f, 1f)] private float insideBrightness = 0.35f;
    [Tooltip("Длительность плавного затемнения/осветления в секундах.")]
    [SerializeField, Min(0f)] private float fadeDuration = 0.35f;
    [Tooltip("Не затемнять модели самих персонажей.")]
    [SerializeField] private bool keepCharactersLit = true;

    [Header("Camera")]
    [Tooltip("Приблизить камеру при входе в здание.")]
    [SerializeField] private bool zoomCamera = true;
    [Tooltip("Множитель FOV/orthographicSize. Меньше 1 = ближе.")]
    [SerializeField, Range(0.3f, 1f)] private float cameraZoom = 0.72f;
    [SerializeField, Min(0f)] private float cameraZoomDuration = 0.35f;

    [Header("Objects hidden inside")]
    [Tooltip("Объекты, которые исчезают, пока игрок находится внутри.")]
    [SerializeField] private GameObject[] hideWhenInside;

    [Header("Objects activated inside")]
    [Tooltip("Объекты, которые включаются, пока игрок находится внутри (например, музыка/эффекты).")]
    [SerializeField] private GameObject[] activateWhenInside;

    private readonly Dictionary<CharacterBody, int> inside = new Dictionary<CharacterBody, int>();
    private static readonly Collider[] OccupantBuffer = new Collider[256];

    private GameObject[] hiddenObjects;
    private bool[] hiddenWasActive;
    private bool areaEntered;
    private bool restoreHidePending;

    private void Awake()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;

        // Objects registered for activation belong to the interior only: they
        // must be off until a player actually enters this area.
        SetActivatedObjectsActive(false);
    }

    private void OnDisable()
    {
        if (areaEntered) BuildingDarkness.Remove(this);
        areaEntered = false;
        restoreHidePending = false;
        inside.Clear();
        if (!BuildingDarkness.HasActiveAreas) BuildingDarkness.ForceRestore();
        if (zoomCamera) BuildingCameraZoom.Remove(this);
        if (zoomCamera && !BuildingCameraZoom.HasAnyEffect) BuildingCameraZoom.RestoreImmediate();
        RestoreHiddenObjects();
        RestoreActivatedObjects();
    }

    internal static void PrepareReplayScene()
    {
        BuildingArea[] areas = Object.FindObjectsByType<BuildingArea>(
            FindObjectsInactive.Include);
        for (int i = 0; i < areas.Length; i++)
        {
            BuildingArea area = areas[i];
            if (area == null) continue;
            area.RestoreHiddenObjects();
            area.restoreHidePending = false;
            BuildingDarkness.Remove(area);
            if (area.zoomCamera) BuildingCameraZoom.Remove(area);
        }
        BuildingDarkness.ForceRestore();
    }

    private CharacterBody GetBody(Collider other)
    {
        if (other == null) return null;
        if (!string.IsNullOrEmpty(playerTag) && !other.CompareTag(playerTag) &&
            !other.transform.root.CompareTag(playerTag))
            return null;

        // Corpses keep a CharacterBody link; they must not keep the area dark.
        if (other.GetComponent<Corpse>() != null ||
            other.GetComponentInParent<Corpse>() != null)
            return null;

        CharacterBody body = other.GetComponent<CharacterBody>();
        if (body == null) body = other.GetComponentInParent<CharacterBody>();
        return body;
    }

    private void Update()
    {
        RefreshOccupants();

        // Replay keeps interior activation (so the scene remains visually
        // complete), but deliberately skips cutaway hiding, world darkening and
        // camera zoom. SceneFade remains a separate transition overlay.
        if (ReplayManager.IsPlaying)
        {
            if (hiddenObjects != null) RestoreHiddenObjects();
            restoreHidePending = false;
            BuildingDarkness.Remove(this);
            if (zoomCamera) BuildingCameraZoom.Remove(this);
            return;
        }

        // Read the inspector values every frame while occupied, so changing the
        // zoom (or toggling it off) is reflected immediately instead of only on
        // the next entry.
        if (areaEntered)
        {
            if (zoomCamera) BuildingCameraZoom.Add(this, cameraZoom, cameraZoomDuration);
            else BuildingCameraZoom.Remove(this);
        }

        BuildingDarkness.Step(Time.deltaTime);
        BuildingCameraZoom.Step(Time.deltaTime);

        if (restoreHidePending &&
            (BuildingDarkness.Brightness >= 0.999f || BuildingDarkness.HasActiveAreas))
        {
            restoreHidePending = false;
            RestoreHiddenObjects();
        }
    }

    /// <summary>
    /// Trigger callbacks are not reliable when split/merge deactivates one body
    /// and activates another inside the volume, or when the party is teleported:
    /// a missing OnTriggerExit leaves the area dark and the camera zoom locked
    /// forever. Rebuild the occupant set from the actual physics overlap each
    /// frame instead, so the state always follows the visible party.
    /// </summary>
    private void RefreshOccupants()
    {
        Collider volume = GetComponent<Collider>();
        if (volume == null) return;

        Bounds bounds = volume.bounds;
        int hitCount = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents,
            OccupantBuffer, Quaternion.identity, ~0, QueryTriggerInteraction.Collide);

        inside.Clear();
        for (int i = 0; i < hitCount; i++)
        {
            CharacterBody body = GetBody(OccupantBuffer[i]);
            if (body == null || !body.gameObject.activeInHierarchy) continue;
            inside[body] = 1;
        }

        bool occupied = inside.Count > 0;
        if (occupied && !areaEntered) EnterArea();
        else if (!occupied && areaEntered) ExitArea();
    }

    private void EnterArea()
    {
        areaEntered = true;

        if (ReplayManager.IsPlaying)
        {
            RestoreHiddenObjects();
            restoreHidePending = false;
        }
        else if (restoreHidePending)
        {
            // Re-entered during the brighten fade: keep the same hidden snapshot.
            restoreHidePending = false;
        }
        else
        {
            HideObjects();
        }

        ActivateObjects();
        if (ReplayManager.IsPlaying) return;

        float speed = fadeDuration > 0f ? 1f / fadeDuration : 1000f;
        BuildingDarkness.Add(this, insideBrightness, speed, keepCharactersLit, GetComponent<Collider>());
        if (zoomCamera) BuildingCameraZoom.Add(this, cameraZoom, cameraZoomDuration);
    }

    private void ExitArea()
    {
        areaEntered = false;
        BuildingDarkness.Remove(this);
        if (zoomCamera) BuildingCameraZoom.Remove(this);
        restoreHidePending = hiddenObjects != null && hiddenObjects.Length > 0;

        // Adjacent rooms (for example a main hall and its lever room) overlap
        // during the transition, so the world never brightens between them. If
        // another volume keeps the scene dark, waiting for brightness == 1 would
        // leave this room's cutaway geometry hidden forever. Restore it now; it
        // is behind the player in the other room anyway.
        if (restoreHidePending && BuildingDarkness.HasActiveAreas)
        {
            restoreHidePending = false;
            RestoreHiddenObjects();
        }

        RestoreActivatedObjects();
    }

    private void HideObjects()
    {
        if (ReplayManager.IsPlaying)
        {
            RestoreHiddenObjects();
            return;
        }

        if (hideWhenInside == null || hideWhenInside.Length == 0)
        {
            hiddenObjects = null;
            hiddenWasActive = null;
            return;
        }

        hiddenObjects = hideWhenInside;
        hiddenWasActive = new bool[hiddenObjects.Length];

        for (int i = 0; i < hiddenObjects.Length; i++)
        {
            GameObject target = hiddenObjects[i];
            if (target == null) continue;
            hiddenWasActive[i] = target.activeSelf;
            target.SetActive(false);
        }
    }

    private void RestoreHiddenObjects()
    {
        if (hiddenObjects == null) return;

        for (int i = 0; i < hiddenObjects.Length; i++)
        {
            GameObject target = hiddenObjects[i];
            if (target == null) continue;
            if (hiddenWasActive != null && i < hiddenWasActive.Length && !hiddenWasActive[i])
                continue;
            target.SetActive(true);
        }

        hiddenObjects = null;
        hiddenWasActive = null;
    }

    private void ActivateObjects()
    {
        SetActivatedObjectsActive(true);
    }

    private void RestoreActivatedObjects()
    {
        SetActivatedObjectsActive(false);
    }

    /// <summary>
    /// Enables or disables every object in <see cref="activateWhenInside"/>. These
    /// objects are strictly interior-only: they are forced off whenever the
    /// player is not inside, regardless of their authored active state.
    /// </summary>
    private void SetActivatedObjectsActive(bool active)
    {
        if (activateWhenInside == null) return;

        for (int i = 0; i < activateWhenInside.Length; i++)
        {
            GameObject target = activateWhenInside[i];
            if (target == null || target.activeSelf == active) continue;
            target.SetActive(active);
        }
    }
}

/// <summary>
/// Shared world darkener used by <see cref="BuildingArea"/>. It keeps one
/// snapshot of every renderer's original materials/property block, blends all
/// active volumes to the darkest requested brightness and restores everything
/// once no volume is active. Empty-block renderers use cached runtime material
/// instances so they remain compatible with the SRP Batcher.
/// </summary>
internal static class BuildingDarkness
{
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
    private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
    private static readonly int GlossinessId = Shader.PropertyToID("_Glossiness");
    private static readonly int MetallicId = Shader.PropertyToID("_Metallic");

    // MaterialPropertyBlock is not SRP-Batcher compatible. For renderers whose
    // block is empty, use cached material instances instead; renderers that
    // already own a block keep the original path and snapshot/restore behavior.
    private struct MaterialStyle
    {
        public bool HasColor;
        public Color Color;
        public bool HasBaseColor;
        public Color BaseColor;
        public bool HasEmission;
        public Color Emission;
        public bool HasSmoothness;
        public float Smoothness;
        public bool HasGlossiness;
        public float Glossiness;
        public bool HasMetallic;
        public float Metallic;

        public bool HasAny => HasColor || HasBaseColor || HasEmission ||
                              HasSmoothness || HasGlossiness || HasMetallic;

        public static MaterialStyle FromMaterial(Material material)
        {
            MaterialStyle style = new MaterialStyle();
            if (material == null) return style;

            style.HasColor = material.HasProperty(ColorId);
            if (style.HasColor) style.Color = material.GetColor(ColorId);
            style.HasBaseColor = material.HasProperty(BaseColorId);
            if (style.HasBaseColor) style.BaseColor = material.GetColor(BaseColorId);
            style.HasEmission = material.HasProperty(EmissionColorId);
            if (style.HasEmission) style.Emission = material.GetColor(EmissionColorId);
            style.HasSmoothness = material.HasProperty(SmoothnessId);
            if (style.HasSmoothness) style.Smoothness = material.GetFloat(SmoothnessId);
            style.HasGlossiness = material.HasProperty(GlossinessId);
            if (style.HasGlossiness) style.Glossiness = material.GetFloat(GlossinessId);
            style.HasMetallic = material.HasProperty(MetallicId);
            if (style.HasMetallic) style.Metallic = material.GetFloat(MetallicId);
            return style;
        }

        public static MaterialStyle FromSprite(SpriteRenderer sprite)
        {
            MaterialStyle style = new MaterialStyle();
            if (sprite == null) return style;
            style.HasColor = true;
            style.Color = sprite.color;
            return style;
        }

        public void ApplyToBlock(MaterialPropertyBlock block, float value, float reflection)
        {
            if (HasColor) block.SetColor(ColorId, Scaled(Color, value));
            if (HasBaseColor) block.SetColor(BaseColorId, Scaled(BaseColor, value));
            if (HasEmission) block.SetColor(EmissionColorId, Scaled(Emission, value));
            if (HasSmoothness) block.SetFloat(SmoothnessId, Smoothness * reflection);
            if (HasGlossiness) block.SetFloat(GlossinessId, Glossiness * reflection);
            if (HasMetallic) block.SetFloat(MetallicId, Metallic * reflection);
        }

        public void ApplyToMaterial(Material material, float value, float reflection)
        {
            if (material == null) return;
            if (HasColor && material.HasProperty(ColorId))
                material.SetColor(ColorId, Scaled(Color, value));
            if (HasBaseColor && material.HasProperty(BaseColorId))
                material.SetColor(BaseColorId, Scaled(BaseColor, value));
            if (HasEmission && material.HasProperty(EmissionColorId))
                material.SetColor(EmissionColorId, Scaled(Emission, value));
            if (HasSmoothness && material.HasProperty(SmoothnessId))
                material.SetFloat(SmoothnessId, Smoothness * reflection);
            if (HasGlossiness && material.HasProperty(GlossinessId))
                material.SetFloat(GlossinessId, Glossiness * reflection);
            if (HasMetallic && material.HasProperty(MetallicId))
                material.SetFloat(MetallicId, Metallic * reflection);
        }
    }

    private sealed class MaterialOverrideState
    {
        public Material Material;
        public MaterialStyle Style;
    }

    private sealed class Entry
    {
        public Renderer Renderer;
        public MaterialPropertyBlock Original;
        public Material[] OriginalMaterials;
        public Material[] OverrideMaterials;
        public Material OriginalMaterial;
        public Material OverrideMaterial;
        public bool UseMaterialOverride;
        public MaterialStyle Style;
    }

    private sealed class AreaState
    {
        public Component Owner;
        public Collider Volume;
        public float Target;
        public float Speed;
    }

    private static readonly List<Entry> Entries = new List<Entry>();
    private static readonly List<AreaState> Areas = new List<AreaState>();
    private static readonly MaterialPropertyBlock Block = new MaterialPropertyBlock();
    private static readonly List<MaterialOverrideState> MaterialStates = new List<MaterialOverrideState>();
    private static readonly List<Material> AllocatedMaterials = new List<Material>();
    // Source material -> style material -> override. The style key is needed
    // for multi-material renderers, where the first material supplies the
    // values used by the old property-block path.
    private static readonly Dictionary<Material, Dictionary<Material, MaterialOverrideState>> MaterialOverrides =
        new Dictionary<Material, Dictionary<Material, MaterialOverrideState>>();

    private static float brightness = 1f;
    private static float appliedBrightness = 1f;
    private static float lastSpeed = 1f / 0.35f;
    private static int lastStepFrame = -1;
    private static bool excludeCharacters = true;

    public static float Brightness => brightness;
    public static bool HasActiveAreas => Areas.Count > 0;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        ForceRestore();
        Areas.Clear();
        lastStepFrame = -1;
        lastSpeed = 1f / 0.35f;
        excludeCharacters = true;
        Block.Clear();
    }

    public static void Add(Component owner, float target, float speed, bool keepCharactersLit,
        Collider volume = null)
    {
        if (ReplayManager.IsPlaying) return;

        for (int i = 0; i < Areas.Count; i++)
        {
            if (Areas[i].Owner == owner)
            {
                Areas[i].Target = target;
                Areas[i].Speed = speed;
                Areas[i].Volume = volume;
                return;
            }
        }

        bool firstArea = Areas.Count == 0;
        Areas.Add(new AreaState
        {
            Owner = owner,
            Volume = volume,
            Target = target,
            Speed = speed
        });

        if (firstArea)
        {
            excludeCharacters = keepCharactersLit;

            // A quick exit/re-enter (split/merge or a fast door round-trip) can
            // call Add while the previous fade is still running. The existing
            // snapshot still holds the clean original materials/property blocks,
            // so keep it and simply reverse the fade. Capturing here would store
            // the currently darkened values as "originals" and the world could
            // never fully brighten again.
            // A zero-brightness request is a no-op. Avoid scanning and cloning
            // the whole scene just to restore it immediately on the next Step.
            // If a later request actually darkens the world, Step captures it
            // lazily before applying the first fade value.
            if (target >= 0.999f && brightness >= 0.999f &&
                Entries.Count == 0 && AllocatedMaterials.Count == 0)
                return;
            if (Entries.Count == 0) Capture();
            return;
        }

        // A second overlapping volume may contain renderers that were captured
        // before that volume existed. Rebuild the snapshot so interior objects
        // in every active area stay lit.
        if (Entries.Count > 0 && volume != null)
        {
            float currentBrightness = brightness;
            RestoreAll();
            Capture();
            brightness = currentBrightness;
            appliedBrightness = 1f;
            if (currentBrightness < 0.999f) Apply(currentBrightness);
        }
    }

    public static void Remove(Component owner)
    {
        for (int i = Areas.Count - 1; i >= 0; i--)
        {
            if (Areas[i].Owner != owner) continue;
            Areas.RemoveAt(i);

            // A single volume still active should immediately take over as the
            // target instead of waiting for the next Step from the removed one.
            lastStepFrame = -1;
            return;
        }
    }

    public static void Step(float dt)
    {
        if (ReplayManager.IsPlaying) return;
        if (Time.frameCount == lastStepFrame) return;
        lastStepFrame = Time.frameCount;

        float target = 1f;
        float speed = lastSpeed;
        for (int i = 0; i < Areas.Count; i++)
        {
            if (Areas[i].Target < target) target = Areas[i].Target;
            if (Areas[i].Speed > speed) speed = Areas[i].Speed;
        }

        if (Areas.Count > 0) lastSpeed = speed;

        if (Mathf.Approximately(brightness, target))
        {
            // Nothing to fade, but an earlier volume may already have been
            // removed; make sure the originals are back once we are fully lit.
            if (target >= 0.999f) RestoreAll();
            return;
        }

        // The initial no-op request may have deliberately skipped Capture.
        // Capture now, before the first real darkening value is applied.
        if (Entries.Count == 0 && AllocatedMaterials.Count == 0 && target < 0.999f)
            Capture();

        brightness = Mathf.MoveTowards(brightness, target, speed * dt);

        if (brightness >= 0.999f)
        {
            brightness = 1f;
            RestoreAll();
            return;
        }

        Apply(brightness);
    }

    public static void ForceRestore()
    {
        brightness = 1f;
        RestoreAll();
    }

    private static void Capture()
    {
        // Always snapshot a clean world. This also protects callers that start
        // a new area while a previous fade is still partially applied.
        if (Entries.Count > 0 || AllocatedMaterials.Count > 0 || appliedBrightness < 0.999f)
            RestoreAll();

        Entries.Clear();

        Renderer[] renderers = Object.FindObjectsByType<Renderer>(
            FindObjectsInactive.Exclude);

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.enabled) continue;
            if (excludeCharacters && IsCharacter(renderer.transform)) continue;
            // Inventory icons are rendered by dedicated preview cameras into
            // RenderTextures. They are UI, never part of the world lighting.
            if (IsPreviewIcon(renderer.transform)) continue;
            // World interaction prompts are HUD-like and must stay readable
            // even inside a darkened building.
            if (renderer.GetComponentInParent<InteractionPromptViewMarker>() != null) continue;
            // Runtime visual effects (e.g. music notes) must stay readable inside.
            if (renderer.GetComponentInParent<BuildingDarknessIgnore>() != null) continue;
            // Do not darken props that physically sit inside an active building.
            if (IsInsideActiveArea(renderer)) continue;

            Material firstMaterial = renderer.sharedMaterial;
            SpriteRenderer sprite = renderer as SpriteRenderer;

            // Reuse one temporary block to detect existing overrides. Only the
            // legacy path needs to retain its own snapshot; material-path
            // renderers had an empty block and do not need one allocated.
            Block.Clear();
            renderer.GetPropertyBlock(Block);
            bool hasPropertyBlock = !Block.isEmpty;

            Entry entry = new Entry { Renderer = renderer };
            // Keep the legacy path for sprites and renderers that already own
            // a block; their complete block is snapshotted and restored.
            if (sprite != null || hasPropertyBlock || firstMaterial == null)
            {
                AddLegacyEntry(entry, renderer, firstMaterial, sprite);
                continue;
            }

            Material[] originalMaterials = renderer.sharedMaterials;
            if (originalMaterials == null || originalMaterials.Length == 0)
            {
                AddLegacyEntry(entry, renderer, firstMaterial, sprite);
                continue;
            }

            // Match the original path: renderer.sharedMaterial (the first slot)
            // supplies the style for every material slot.
            Material styleMaterial = firstMaterial;
            if (styleMaterial == null) continue;

            MaterialStyle style = MaterialStyle.FromMaterial(styleMaterial);
            if (!style.HasAny)
            {
                AddLegacyEntry(entry, renderer, firstMaterial, sprite);
                continue;
            }

            if (originalMaterials.Length == 1)
            {
                MaterialOverrideState state = GetMaterialOverride(firstMaterial, styleMaterial, style);
                entry.OriginalMaterial = originalMaterials[0];
                entry.OverrideMaterial = state.Material;
                entry.UseMaterialOverride = true;
                renderer.sharedMaterial = state.Material;
                Entries.Add(entry);
                continue;
            }

            Material[] overrides = new Material[originalMaterials.Length];
            bool changed = false;
            for (int m = 0; m < originalMaterials.Length; m++)
            {
                Material source = originalMaterials[m];
                if (source == null) continue;
                MaterialOverrideState state = GetMaterialOverride(source, styleMaterial, style);
                overrides[m] = state.Material;
                changed = true;
            }

            if (!changed) continue;

            entry.OriginalMaterials = originalMaterials;
            entry.OverrideMaterials = overrides;
            entry.UseMaterialOverride = true;
            // Assign clones once, not on every fade step. The material clones
            // remain SRP-Batcher compatible, unlike a renderer property block.
            renderer.sharedMaterials = overrides;
            Entries.Add(entry);
        }

        appliedBrightness = 1f;
        brightness = 1f;
    }

    private static void AddLegacyEntry(Entry entry, Renderer renderer, Material firstMaterial,
        SpriteRenderer sprite)
    {
        entry.Original = new MaterialPropertyBlock();
        renderer.GetPropertyBlock(entry.Original);
        entry.Style = sprite != null
            ? MaterialStyle.FromSprite(sprite)
            : MaterialStyle.FromMaterial(firstMaterial);
        Entries.Add(entry);
    }

    private static MaterialOverrideState GetMaterialOverride(Material source, Material styleMaterial,
        MaterialStyle style)
    {
        if (!MaterialOverrides.TryGetValue(source, out Dictionary<Material, MaterialOverrideState> byStyle))
        {
            byStyle = new Dictionary<Material, MaterialOverrideState>();
            MaterialOverrides.Add(source, byStyle);
        }
        if (byStyle.TryGetValue(styleMaterial, out MaterialOverrideState existing) &&
            existing.Material != null)
            return existing;

        Material material = new Material(source)
        {
            name = source.name + " (Darkness)",
            hideFlags = HideFlags.DontSave
        };
        MaterialOverrideState state = new MaterialOverrideState
        {
            Material = material,
            Style = style
        };
        byStyle.Add(styleMaterial, state);
        MaterialStates.Add(state);
        AllocatedMaterials.Add(material);
        return state;
    }

    private static void Apply(float value)
    {
        if (Mathf.Abs(value - appliedBrightness) < 0.0005f) return;
        appliedBrightness = value;

        // Cubic falloff: a surface that is only slightly darkened keeps most of
        // its response, while the 0.35 interior brightness removes reflections
        // almost completely. This is what makes the "no reflections in a dark
        // building" rule visible without editing any material asset.
        float reflection = value * value * value;

        // Each shared clone is updated once per fade step, even when hundreds
        // of renderers use the same source material.
        for (int i = 0; i < MaterialStates.Count; i++)
        {
            MaterialOverrideState state = MaterialStates[i];
            if (state.Material != null) state.Style.ApplyToMaterial(state.Material, value, reflection);
        }

        // Only renderers that already had a property block (or sprites) need
        // the legacy path. Empty-block mesh renderers were moved to materials
        // during Capture and require no per-frame renderer calls here.
        bool propertyBlockWritten = false;
        for (int i = 0; i < Entries.Count; i++)
        {
            Entry entry = Entries[i];
            if (entry.Renderer == null || entry.UseMaterialOverride) continue;
            // Keep the original legacy path unchanged for renderers that
            // already own a block; only the known darkness properties are set.
            Block.Clear();
            entry.Style.ApplyToBlock(Block, value, reflection);
            entry.Renderer.SetPropertyBlock(Block);
            propertyBlockWritten = true;
        }
        if (propertyBlockWritten) LavaLampClock.NotifyExternalPropertyBlockWrite();
    }

    private static void RestoreAll()
    {
        if (Entries.Count == 0 && AllocatedMaterials.Count == 0)
        {
            brightness = 1f;
            appliedBrightness = 1f;
            return;
        }

        bool propertyBlockRestored = false;
        for (int i = 0; i < Entries.Count; i++)
        {
            Entry entry = Entries[i];
            if (entry.Renderer == null) continue;
            if (entry.UseMaterialOverride)
            {
                RestoreMaterials(entry);
            }
            else
            {
                entry.Renderer.SetPropertyBlock(entry.Original);
                propertyBlockRestored = true;
            }
        }
        if (propertyBlockRestored) LavaLampClock.NotifyExternalPropertyBlockWrite();

        Entries.Clear();
        ReleaseMaterialOverrides();
        appliedBrightness = 1f;
        brightness = 1f;
    }

    private static void RestoreMaterials(Entry entry)
    {
        if (entry.OriginalMaterials == null)
        {
            if (entry.OverrideMaterial != null &&
                entry.Renderer.sharedMaterial == entry.OverrideMaterial)
                entry.Renderer.sharedMaterial = entry.OriginalMaterial;
            return;
        }
        if (entry.OverrideMaterials == null) return;
        Material[] current = entry.Renderer.sharedMaterials;
        if (current == null || current.Length != entry.OverrideMaterials.Length)
        {
            // Never leave a renderer pointing at a clone that is about to be
            // destroyed if another system changed the slot count meanwhile.
            entry.Renderer.sharedMaterials = entry.OriginalMaterials;
            return;
        }

        // Do not overwrite a material assignment made by another system while
        // the fade was active. Restore only slots still owned by this snapshot.
        for (int m = 0; m < current.Length; m++)
        {
            if (current[m] == entry.OverrideMaterials[m] &&
                m < entry.OriginalMaterials.Length)
                current[m] = entry.OriginalMaterials[m];
        }
        entry.Renderer.sharedMaterials = current;
    }

    private static void ReleaseMaterialOverrides()
    {
        for (int i = 0; i < AllocatedMaterials.Count; i++)
        {
            Material material = AllocatedMaterials[i];
            if (material != null) Object.Destroy(material);
        }
        AllocatedMaterials.Clear();
        MaterialStates.Clear();
        MaterialOverrides.Clear();
    }

    private static Color Scaled(Color color, float value)
    {
        return new Color(color.r * value, color.g * value, color.b * value, color.a);
    }

    private static bool IsCharacter(Transform candidate)
    {
        for (Transform current = candidate; current != null; current = current.parent)
        {
            if (current.GetComponent<CharacterBody>() != null) return true;
            if (current.GetComponent<PlayerHealth>() != null) return true;
        }
        return false;
    }

    private static bool IsPreviewIcon(Transform candidate)
    {
        return candidate != null && candidate.GetComponentInParent<WeaponPreviewRig>() != null;
    }

    private static bool IsInsideActiveArea(Renderer renderer)
    {
        if (renderer == null) return false;

        Vector3 center = renderer.bounds.center;
        for (int i = 0; i < Areas.Count; i++)
        {
            Collider volume = Areas[i].Volume;
            if (volume != null && volume.bounds.Contains(center)) return true;
        }
        return false;
    }
}

/// <summary>
/// Shared camera zoom for <see cref="BuildingArea"/>. Zooms the main camera in
/// while any interior volume is active and restores its authored FOV/size after
/// the last one is left. The parry zoom owns the camera while time is frozen.
/// </summary>
internal static class BuildingCameraZoom
{
    private sealed class Owner
    {
        public Component Component;
        public float Target;
        public float Duration;
    }

    private static readonly List<Owner> Owners = new List<Owner>();

    private static Camera camera;
    private static bool orthographic;
    private static float originalFov;
    private static float originalSize;
    private static float currentFactor = 1f;
    private static int lastStepFrame = -1;
    private static bool recaptureBaseline;

    // Dialogue focus is a second, multiplicative zoom source. It may be active
    // without any building volume, so it has its own target and duration.
    private static bool focusActive;
    private static float focusZoom = 1f;
    private static float focusDuration = 0.35f;

    public static void SetFocus(bool active, float zoom, float duration)
    {
        if (ReplayManager.IsPlaying)
        {
            focusActive = false;
            return;
        }
        focusActive = active;
        focusZoom = Mathf.Clamp(zoom, 0.3f, 1f);
        focusDuration = duration;
    }

    public static void Add(Component owner, float zoom, float duration)
    {
        if (ReplayManager.IsPlaying) return;
        bool newSession = Owners.Count == 0;
        EnsureCamera();
        if (camera == null) return;

        for (int i = 0; i < Owners.Count; i++)
        {
            if (Owners[i].Component == owner)
            {
                Owners[i].Target = zoom;
                Owners[i].Duration = duration;
                return;
            }
        }

        Owners.Add(new Owner { Component = owner, Target = zoom, Duration = duration });
        // Another system (dialogue, parry) may have changed the camera while the
        // building was inactive. Read the baseline again on the next step so the
        // building zoom is relative to the current authored view, not stale data.
        if (newSession) recaptureBaseline = true;
    }

    public static bool HasOwners => Owners.Count > 0;
    public static bool HasAnyEffect => Owners.Count > 0 || focusActive;
    public static float CurrentFactor => currentFactor;

    public static void Remove(Component owner)
    {
        for (int i = Owners.Count - 1; i >= 0; i--)
        {
            if (Owners[i].Component != owner) continue;
            Owners.RemoveAt(i);
            lastStepFrame = -1;
            break;
        }
    }

    /// <summary>
    /// Scene load replaced the camera and every building owner. Static state must
    /// not survive that: a destroyed owner used to keep the new scene's camera
    /// zoomed in forever.
    /// </summary>
    public static void ResetForSceneLoad()
    {
        Owners.Clear();
        camera = null;
        orthographic = false;
        originalFov = 60f;
        originalSize = 5f;
        currentFactor = 1f;
        lastStepFrame = -1;
        recaptureBaseline = false;
        focusActive = false;
        focusZoom = 1f;
        focusDuration = 0.35f;
    }

    public static void Step(float dt)
    {
        if (ReplayManager.IsPlaying) return;

        // Pause and photo mode own the lens (photo mode moves it freely). Stepping
        // here would fight them and could leave a factor applied when they end.
        if (GameFlow.Paused || GameFlow.PhotoMode) return;

        // The boss arena owns the battle framing; a building/dialogue zoom must
        // not overwrite it (that is what left the camera zoomed in after a parry).
        if (BossArena.BossFightActive) return;

        // Owners can be destroyed without OnDisable (scene unload, runtime object
        // removal). Drop them so their old target cannot keep the camera zoomed.
        for (int i = Owners.Count - 1; i >= 0; i--)
        {
            if (Owners[i].Component == null) Owners.RemoveAt(i);
        }

        // Dialogue focus is driven from FollowCamera, but its LateUpdate may not
        // run when every character is inactive (death during dialogue). Re-check
        // the shared state here so the zoom can never stay locked.
        if (focusActive && !FollowCamera.HasSharedFocus) focusActive = false;

        if (!HasAnyEffect && Mathf.Approximately(currentFactor, 1f)) return;
        if (PlayerShield.IsParrying || PlayerShield.WorldFrozen) return;

        EnsureCamera();
        if (camera == null) return;
        if (Time.frameCount == lastStepFrame) return;
        lastStepFrame = Time.frameCount;

        if (recaptureBaseline && currentFactor >= 0.999f)
        {
            ReadBaseline();
            recaptureBaseline = false;
        }

        float target = 1f;
        float speed = 1f / 0.35f;
        for (int i = 0; i < Owners.Count; i++)
        {
            if (Owners[i].Target < target) target = Owners[i].Target;
            if (Owners[i].Duration > 0f) speed = Mathf.Max(speed, 1f / Owners[i].Duration);
        }

        if (focusActive)
        {
            target *= focusZoom;
            if (focusDuration > 0f) speed = Mathf.Max(speed, 1f / focusDuration);
        }

        currentFactor = Mathf.MoveTowards(currentFactor, target, speed * dt);
        Apply();
    }

    public static void StepRestore(float dt, float duration)
    {
        if (ReplayManager.IsPlaying) return;
        if (Mathf.Approximately(currentFactor, 1f)) return;
        EnsureCamera();
        if (camera == null) return;
        float speed = duration > 0f ? 1f / duration : 1000f;
        currentFactor = Mathf.MoveTowards(currentFactor, 1f, speed * dt);
        Apply();
    }

    public static void RestoreImmediate()
    {
        if (ReplayManager.IsPlaying) return;
        // Photo mode owns the camera and has its own saved state.
        if (GameFlow.PhotoMode) return;

        EnsureCamera();
        currentFactor = 1f;
        recaptureBaseline = false;
        focusActive = false;
        Apply();
    }

    /// <summary>
    /// Re-applies the zoom currently owned by buildings/dialogue. Called after
    /// the parry writes its own FOV, so the authored baseline is not lost.
    /// </summary>
    public static void ReapplyCurrentFactor()
    {
        if (ReplayManager.IsPlaying || camera == null || GameFlow.PhotoMode) return;
        // During the encounter the arena re-asserts its own FOV; reapplying a
        // stale building baseline here is exactly what broke the battle camera.
        if (BossArena.BossFightActive) return;
        Apply();
    }

    private static void EnsureCamera()
    {
        if (camera != null) return;

        // Never capture the authored baseline while another system owns the lens:
        // a parry/photo-mode/boss-fight FOV would otherwise become the permanent
        // baseline and later snap the camera back to it.
        if (PlayerShield.IsParrying || PlayerShield.WorldFrozen ||
            GameFlow.Paused || GameFlow.PhotoMode || BossArena.BossFightActive)
            return;

        camera = Camera.main;
        if (camera == null) return;

        ReadBaseline();
        recaptureBaseline = false;
        currentFactor = 1f;
    }

    private static void ReadBaseline()
    {
        if (camera == null) return;
        orthographic = camera.orthographic;
        originalFov = camera.fieldOfView;
        originalSize = camera.orthographicSize;
    }

    private static void Apply()
    {
        if (camera == null) return;
        if (orthographic) camera.orthographicSize = originalSize * currentFactor;
        else camera.fieldOfView = originalFov * currentFactor;

        if (!HasAnyEffect && currentFactor >= 0.999f)
        {
            currentFactor = 1f;
            if (orthographic) camera.orthographicSize = originalSize;
            else camera.fieldOfView = originalFov;
            Owners.Clear();
        }
    }
}

/// <summary>
/// Renderers under this marker are never darkened by <see cref="BuildingDarkness"/>.
/// Used by runtime visual effects such as the radio's rising music notes.
/// </summary>
public sealed class BuildingDarknessIgnore : MonoBehaviour
{
}
