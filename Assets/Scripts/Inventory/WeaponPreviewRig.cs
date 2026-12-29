using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Editor-configured rig that renders real 3D weapon models into their own RenderTextures.
/// Every inventory item has its own Camera and its own transparent 128x128 target, so cells
/// and HUD quick slots can show the weapon's own 3D render with a plain full-UV RawImage.
/// Models are static: their transforms are authored in the scene and are never
/// modified at runtime; no spin is applied.
/// </summary>
[DisallowMultipleComponent]
public class WeaponPreviewRig : MonoBehaviour
{
    [System.Serializable]
    public class PreviewEntry
    {
        [SerializeField] private WeaponDefinition weapon;
        [SerializeField] private Transform model;
        [SerializeField] private Camera camera;
        [SerializeField] private Vector3 localEulerAngles = new Vector3(0f, 25f, 0f);

        // Legacy field kept only for old scene data. Rotation is intentionally not applied.
        [SerializeField] private float spinSpeed;

        public WeaponDefinition Weapon => weapon;
        public Transform Model => model;
        public Camera Camera => camera;
        public Vector3 LocalEulerAngles => localEulerAngles;

        public void SetModel(Transform value) => model = value;
        public void SetCamera(Camera value) => camera = value;
    }

    [SerializeField] private PreviewEntry[] entries = System.Array.Empty<PreviewEntry>();

    // Model and camera references are authored scene data. Resolve them once
    // when possible, rather than recursively walking the preview hierarchy
    // from UI getters every frame (HasModel/TextureAt are called for every
    // inventory slot). If an old scene has a missing reference, retry only
    // once per second so a late-created child can still be recovered.
    private bool resolved;
    private float nextResolveTime;

    // Kept only so old serialized scenes do not lose data; the atlas is no longer used.
    [SerializeField] private int columns;
    [SerializeField] private int rows = 1;

    public Texture Texture => TextureAt(0);
    public int ColumnCount => Mathf.Max(1, columns);
    public int RowCount => Mathf.Max(1, rows);

    /// <summary>
    /// Old scene data occasionally loses object references. Restore them from the
    /// stable child names so inventory icons keep working regardless of save order.
    /// </summary>
    public void EnsureResolved()
    {
        float now = Time.unscaledTime;
        if (now < nextResolveTime) return;
        nextResolveTime = now + 1f;

        if (resolved)
        {
            // References can be destroyed after the initial scan. Check the
            // small authored array once per second, but do not recursively walk
            // the hierarchy while every reference is still valid.
            for (int i = 0; i < entries.Length; i++)
            {
                PreviewEntry entry = entries[i];
                if (entry == null || entry.Weapon == null) continue;
                if (entry.Model != null && entry.Camera != null) continue;
                resolved = false;
                break;
            }
            if (resolved) return;
        }

        bool allResolved = true;
        Camera[] cameras = null;
        for (int i = 0; i < entries.Length; i++)
        {
            PreviewEntry entry = entries[i];
            if (entry == null || entry.Weapon == null) continue;

            if (entry.Model == null)
            {
                Transform found = FindPreviewChild(entry.Weapon.weaponName);
                if (found != null) entry.SetModel(found);
                if (entry.Model == null) allResolved = false;
            }

            if (entry.Camera == null)
            {
                if (cameras == null) cameras = GetComponentsInChildren<Camera>(true);
                string expected = "PreviewCamera_" + entry.Weapon.weaponName;
                for (int c = 0; c < cameras.Length; c++)
                {
                    if (cameras[c].name == expected)
                    {
                        entry.SetCamera(cameras[c]);
                        break;
                    }
                }
                if (entry.Camera == null) allResolved = false;
            }
        }

        resolved = allResolved;
    }

    private Transform FindPreviewChild(string weaponName)
    {
        Transform found = FindNamedChild(transform, weaponName);
        if (found != null) return found;
        return FindNamedChild(transform, weaponName + "Icon");
    }

    private static Transform FindNamedChild(Transform root, string name)
    {
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name && child.GetComponent<Camera>() == null) return child;
        }
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindNamedChild(root.GetChild(i), name);
            if (found != null && found.GetComponent<Camera>() == null) return found;
        }
        return null;
    }

    private void Awake()
    {
        resolved = false;
        nextResolveTime = 0f;
        EnsureResolved();

        for (int i = 0; i < entries.Length; i++)
        {
            PreviewEntry entry = entries[i];
            if (entry == null) continue;

            // Do not touch the model transform: its position/rotation come from the
            // saved scene and are deliberately left exactly as authored.

            Camera cam = entry.Camera;
            if (cam == null) continue;
            cam.enabled = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.clear;
        }
    }

    private void Start()
    {
        if (iconRendering) return;
        iconRendering = true;
        StartCoroutine(RenderIconsOnce());
    }

    /// <summary>
    /// The weapon models are static, so each icon camera only has to draw its own
    /// small target once. Keeping all seven preview cameras enabled made URP run
    /// a full render pipeline per camera on every frame; after the first frames
    /// the cameras are switched off and the render textures keep their pixels.
    /// </summary>
    private System.Collections.IEnumerator RenderIconsOnce()
    {
        // Let the first frame draw with every icon camera active.
        yield return null;
        yield return new WaitForEndOfFrame();

        for (int i = 0; i < entries.Length; i++)
        {
            PreviewEntry entry = entries[i];
            if (entry == null) continue;

            Camera cam = entry.Camera;
            if (cam != null) cam.enabled = false;
        }

        // The love-shard icon has its own authored camera under LoveShardIcon; it
        // is not part of the weapon entries but still renders a full pipeline pass
        // every frame for a static model.
        Camera[] cameras = GetComponentsInChildren<Camera>(true);
        for (int i = 0; i < cameras.Length; i++)
        {
            Camera camera = cameras[i];
            if (camera == null || camera.targetTexture == null) continue;
            if (!camera.name.StartsWith("PreviewCamera_")) continue;
            camera.enabled = false;
        }

        iconRendering = false;
    }

    private bool iconRendering;

    public int FindIndex(WeaponDefinition weapon)
    {
        if (weapon == null) return -1;
        for (int i = 0; i < entries.Length; i++)
            if (entries[i] != null && entries[i].Weapon == weapon) return i;
        return -1;
    }

    public WeaponDefinition WeaponAt(int index)
    {
        if (index < 0 || index >= entries.Length || entries[index] == null) return null;
        return entries[index].Weapon;
    }

    /// <summary>The authored icon model of an entry, used as a framing template.</summary>
    public Transform ModelAt(int index)
    {
        if (index < 0 || index >= entries.Length || entries[index] == null) return null;
        EnsureResolved();
        return entries[index].Model;
    }

    /// <summary>The authored icon camera of an entry, used as a framing template.</summary>
    public Camera CameraAt(int index)
    {
        if (index < 0 || index >= entries.Length || entries[index] == null) return null;
        EnsureResolved();
        return entries[index].Camera;
    }

    public bool HasModel(int index)
    {
        if (index < 0 || index >= entries.Length || entries[index] == null) return false;
        EnsureResolved();
        return entries[index].Model != null && TextureAt(index) != null;
    }

    /// <summary>Each item owns a full texture now, so UVs are always the full quad.</summary>
    public Rect GetUVRect(int index) => new Rect(0f, 0f, 1f, 1f);

    public Texture TextureAt(int index)
    {
        if (index < 0 || index >= entries.Length || entries[index] == null) return null;
        EnsureResolved();
        Camera cam = entries[index].Camera;
        return cam != null ? cam.targetTexture : null;
    }

    /// <summary>
    /// Keeps a preview inside its slot's border and preserves the render texture's
    /// aspect ratio. The slot remains the layout authority; the preview is centred
    /// inside an inset rectangle instead of stretching over the frame.
    /// </summary>
    public static void FitPreview(RawImage image)
    {
        if (image == null) return;
        RectTransform previewRect = image.rectTransform;
        RectTransform parentRect = previewRect != null ? previewRect.parent as RectTransform : null;
        if (previewRect == null || parentRect == null) return;

        float parentWidth = parentRect.rect.width;
        float parentHeight = parentRect.rect.height;
        // During the first layout pass an inactive panel can still report zero.
        // Leave it alone until the next RefreshSlots/Apply call has real bounds.
        if (parentWidth <= 1f || parentHeight <= 1f) return;

        float padding = Mathf.Clamp(Mathf.Min(parentWidth, parentHeight) * 0.08f, 4f, 18f);
        float availableWidth = Mathf.Max(1f, parentWidth - padding * 2f);
        float availableHeight = Mathf.Max(1f, parentHeight - padding * 2f);

        Texture texture = image.texture;
        if (texture != null && texture.width > 0 && texture.height > 0)
        {
            float aspect = (float)texture.width / texture.height;
            if (availableWidth / availableHeight > aspect)
                availableWidth = availableHeight * aspect;
            else
                availableHeight = availableWidth / aspect;
        }

        Vector2 fittedSize = new Vector2(availableWidth, availableHeight);
        Vector2 center = new Vector2(0.5f, 0.5f);
        if (previewRect.anchorMin != center) previewRect.anchorMin = center;
        if (previewRect.anchorMax != center) previewRect.anchorMax = center;
        if (previewRect.pivot != center) previewRect.pivot = center;
        if (previewRect.anchoredPosition != Vector2.zero) previewRect.anchoredPosition = Vector2.zero;
        if (previewRect.sizeDelta != fittedSize) previewRect.sizeDelta = fittedSize;
    }

    /// <summary>Applies this item's texture and a full UV quad to a RawImage.</summary>
    public void Apply(RawImage image, WeaponDefinition weapon)
    {
        if (image == null) return;
        int index = FindIndex(weapon);
        Texture texture = TextureAt(index);
        if (index < 0 || texture == null)
        {
            image.texture = null;
            image.enabled = false;
            return;
        }

        image.enabled = true;
        image.texture = texture;
        image.uvRect = GetUVRect(index);
        FitPreview(image);
    }
}
