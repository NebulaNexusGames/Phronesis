#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Applies only the latest requested refinements:
/// - each inventory icon has its own transparent RenderTexture and its own camera,
/// - inventory previews render the Held weapon prefabs without runtime spin,
/// - the inventory is full screen and owns the canvas while open,
/// - quick slots are equipped by dragging cells,
/// - the red dummy faces Love and shoots at her when damaged,
/// - the scythe flies far, ignores mob hits for the return trigger and bounces off walls.
/// Projectile prefab assets and all AnimationClips are left untouched; the configured
/// runtime scale is applied only to spawned instances.
/// </summary>
internal static class RequestedGameplaySetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string WeaponDir = "Assets/Data/Weapons";
    private const string DummyShotPrefab = "Assets/Prefabs/Cube.prefab";
    private const string IconDir = "Assets/Data/UI/WeaponIcons";
    private const int PreviewLayer = 31;
    private const int IconSize = 128;
    private const float PreviewZ = 5f;
    private const float PreviewSpacing = 4f;
    private const float PreviewMaxSize = 2.2f;
    private const float PreviewOrthoSize = 1.8f;

    [MenuItem("Phronesis/Requested Fixes/Apply")]
    public static void Apply()
    {
        ConfigureScythe();

        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        ConfigurePreviewRig();
        ConfigureInventoryPanel();
        ConfigureRedDummies();

        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.Refresh();
        Debug.Log("[RequestedGameplaySetup] Applied inventory previews, drag equip, red dummy and scythe fixes.");
    }

    [MenuItem("Phronesis/Requested Fixes/Verify")]
    public static void Verify()
    {
        WeaponDefinition scythe = Weapon("Scythe");
        WeaponDefinition frisbee = Weapon("Frisbee");
        Require(scythe.returnToOwner, "Scythe must return to the player as a boomerang.");
        Require(scythe.lifetime >= 8f, "Scythe flight time is too short.");
        Require(scythe.boomerangDistance >= 20f, "Scythe travel distance was not increased.");
        Require(Mathf.Abs(scythe.projectileReleaseDelay - 0.31666666f) < 0.001f,
            "Scythe flight model must spawn when the held model is hidden by Scythe.anim.");
        Require(Mathf.Abs(frisbee.projectileReleaseDelay - 0.31666666f) < 0.001f,
            "Frisbee flight model must spawn when the held model is hidden by Frisbee.anim.");
        RequireFxResources();

        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        WeaponPreviewRig rig = UnityEngine.Object.FindAnyObjectByType<WeaponPreviewRig>();
        Require(rig != null, "WeaponPreviewRig not found.");
        rig.EnsureResolved();
        SerializedObject rigData = new SerializedObject(rig);
        SerializedProperty entries = rigData.FindProperty("entries");
        Require(entries != null && entries.arraySize == 6, "Preview rig must have six weapon entries.");

        var cameras = new System.Collections.Generic.HashSet<Camera>();
        var textures = new System.Collections.Generic.HashSet<RenderTexture>();
        for (int i = 0; i < entries.arraySize; i++)
        {
            SerializedProperty entry = entries.GetArrayElementAtIndex(i);
            WeaponDefinition weapon = entry.FindPropertyRelative("weapon").objectReferenceValue as WeaponDefinition;
            Transform model = entry.FindPropertyRelative("model").objectReferenceValue as Transform;
            Camera cam = entry.FindPropertyRelative("camera").objectReferenceValue as Camera;
            Require(weapon != null && model != null && cam != null, "Preview entry " + i + " is incomplete.");
            Require(cameras.Add(cam), "Every preview item must have its own camera: " + weapon.weaponName);
            Require(Mathf.Approximately(entry.FindPropertyRelative("spinSpeed").floatValue, 0f),
                "Preview icons must not spin: " + weapon.weaponName);

            Require(weapon.weaponPrefab != null &&
                    AssetDatabase.GetAssetPath(weapon.weaponPrefab).EndsWith("Held.prefab", StringComparison.Ordinal),
                "Weapon asset has no Held prefab: " + weapon.weaponName);
            Require(model.name == weapon.weaponName || model.name == weapon.weaponName + "Icon",
                "Preview icon must render the matching Held model: " + weapon.weaponName);
            Require(model.localPosition.z >= 1f,
                "Preview icon is behind or on its camera: " + weapon.weaponName);
            Require(model.localScale.x >= 0.01f && model.localScale.x <= 20f,
                "Preview icon has no usable scale: " + weapon.weaponName);

            Transform[] parts = model.GetComponentsInChildren<Transform>(true);
            for (int p = 0; p < parts.Length; p++)
                Require(parts[p].gameObject.layer == PreviewLayer,
                    "Preview icon is not on the camera layer: " + weapon.weaponName);

            RenderTexture rt = cam.targetTexture;
            Require(textures.Add(rt), "Every preview item must have its own RenderTexture: " + weapon.weaponName);
            Require(rt != null && cam.enabled && cam.orthographic,
                "Preview camera is not rendering orthographically: " + weapon.weaponName);
            Require(rt.width == IconSize && rt.height == IconSize && rt.format == RenderTextureFormat.ARGB32,
                "Preview icon texture must be transparent ARGB32: " + weapon.weaponName);
            Require(cam.clearFlags == CameraClearFlags.SolidColor && cam.backgroundColor.a <= 0.001f,
                "Preview icon background is not transparent: " + weapon.weaponName);
            Require((cam.cullingMask & (1 << PreviewLayer)) != 0,
                "Preview camera cannot see the icon layer: " + weapon.weaponName);
            // Model placement is authored in the scene; the verifier must not demand
            // a specific camera/model alignment or it would fight the saved icons.
        }
        Require(cameras.Count == entries.arraySize, "Expected one preview camera per weapon.");
        Require(textures.Count == entries.arraySize, "Expected one RenderTexture per weapon.");

        PlayerInventory inventory = UnityEngine.Object.FindAnyObjectByType<PlayerInventory>();
        Require(inventory != null, "PlayerInventory not found.");
        SerializedObject invData = new SerializedObject(inventory);
        GameObject panel = invData.FindProperty("inventoryPanel").objectReferenceValue as GameObject;
        Require(panel != null, "InventoryPanel is not assigned.");
        RectTransform rect = panel.GetComponent<RectTransform>();
        Require(rect != null && rect.anchorMin == Vector2.zero && rect.anchorMax == Vector2.one &&
                rect.offsetMin == Vector2.zero && rect.offsetMax == Vector2.zero,
            "Inventory panel is not full screen.");

        SerializedProperty cells = invData.FindProperty("cells");
        Require(cells != null && cells.arraySize == 25, "Inventory must have 25 cells.");
        for (int i = 0; i < cells.arraySize; i++)
        {
            GameObject root = GameObjectFromSlot(cells.GetArrayElementAtIndex(i));
            Require(root != null, "Cell " + i + " has no UI root.");
            InventoryDragSource source = root.GetComponent<InventoryDragSource>();
            Require(source != null, "Cell " + i + " is not draggable.");
            Button button = root.GetComponent<Button>();
            Require(button == null || button.onClick.GetPersistentEventCount() == 0,
                "Cell " + i + " still equips on click.");
        }

        RequireSlotPreviews(cells, "inventory cell");
        RequireSlotPreviews(invData.FindProperty("quickSlots"), "HUD quick slot");
        RequireSlotPreviews(invData.FindProperty("inventoryQuickSlots"), "inventory quick slot");

        RequireDropTargets(invData.FindProperty("quickSlots"));
        RequireDropTargets(invData.FindProperty("inventoryQuickSlots"));

        int redDummies = 0;
        TrainingDummy[] dummies = UnityEngine.Object.FindObjectsByType<TrainingDummy>(FindObjectsInactive.Include);
        for (int i = 0; i < dummies.Length; i++)
        {
            SerializedObject data = new SerializedObject(dummies[i]);
            if (!data.FindProperty("redDummy").boolValue) continue;
            redDummies++;
            Require(data.FindProperty("projectilePrefab").objectReferenceValue != null,
                "Red dummy has no projectile prefab.");
            Require(data.FindProperty("projectileSpeed").floatValue > 0f,
                "Red dummy projectile speed is not set.");
            GameObject shot = data.FindProperty("projectilePrefab").objectReferenceValue as GameObject;
            Require(shot != null && shot.GetComponent<DummyProjectile>() != null,
                "Red dummy projectile has no DummyProjectile behaviour.");
            SerializedObject shotData = new SerializedObject(shot.GetComponent<DummyProjectile>());
            Require(shotData.FindProperty("damage").intValue > 0,
                "Red dummy projectile damage is missing.");
        }
        Require(redDummies == 1, "Expected exactly one red dummy.");

        Debug.Log("[RequestedGameplaySetup] Verify passed: held-icon previews, full screen drag inventory, red dummy and scythe fixes.");
    }

    private static void ConfigureScythe()
    {
        WeaponDefinition scythe = Weapon("Scythe");
        scythe.returnToOwner = true;
        scythe.boomerangDistance = 24f;
        scythe.lifetime = 10f;
        // No projectileScale change: projectile prefab sizes belong to the user.
        EditorUtility.SetDirty(scythe);
    }

    private static void ConfigurePreviewRig()
    {
        WeaponPreviewRig rig = UnityEngine.Object.FindAnyObjectByType<WeaponPreviewRig>();
        Require(rig != null, "WeaponPreviewRig not found.");
        rig.EnsureResolved();

        SerializedObject data = new SerializedObject(rig);
        SerializedProperty entries = data.FindProperty("entries");
        Require(entries != null && entries.arraySize == 6, "Preview rig must have six weapon entries.");

        // The original rig-root camera is only a template now; every item gets its own.
        Camera template = rig.GetComponent<Camera>();
        if (template == null) template = rig.GetComponentInChildren<Camera>(true);

        if (!AssetDatabase.IsValidFolder(IconDir))
            AssetDatabase.CreateFolder("Assets/Data/UI", "WeaponIcons");

        for (int i = 0; i < entries.arraySize; i++)
        {
            SerializedProperty entry = entries.GetArrayElementAtIndex(i);
            WeaponDefinition weapon = entry.FindPropertyRelative("weapon").objectReferenceValue as WeaponDefinition;
            Require(weapon != null, "Preview entry " + i + " is incomplete.");
            Require(weapon.weaponPrefab != null &&
                    AssetDatabase.GetAssetPath(weapon.weaponPrefab).EndsWith("Held.prefab", StringComparison.Ordinal),
                "Weapon asset has no Held prefab: " + weapon.weaponName);

            // Old scene data had no model references at all. The Held instances were
            // already baked under the rig, so reuse them by name instead of making
            // duplicates (and only create one if it is genuinely missing).
            Transform model = FindPreviewModel(rig.transform, weapon.weaponName);
            if (model == null)
            {
                GameObject held = (GameObject)PrefabUtility.InstantiatePrefab(weapon.weaponPrefab, rig.transform);
                held.name = weapon.weaponName;
                model = held.transform;
            }
            entry.FindPropertyRelative("model").objectReferenceValue = model;

            SetLayerRecursively(model.gameObject, PreviewLayer);
            model.localPosition = new Vector3(
                (i - (entries.arraySize - 1) * 0.5f) * PreviewSpacing, 0f, PreviewZ);
            model.localRotation = Quaternion.Euler(entry.FindPropertyRelative("localEulerAngles").vector3Value);
            model.localScale = Vector3.one;

            float maxDimension = MaxRenderDimension(model);
            float scale = maxDimension > 0.0001f ? PreviewMaxSize / maxDimension : 1f;
            model.localScale = Vector3.one * Mathf.Clamp(scale, 0.01f, 20f);
            EditorUtility.SetDirty(model);

            // Icons are static.
            entry.FindPropertyRelative("spinSpeed").floatValue = 0f;

            RenderTexture iconTexture = EnsureIconTexture(weapon.weaponName);
            Camera cam = EnsureIconCamera(entry, rig.transform, template, weapon.weaponName, i);
            cam.transform.localPosition = new Vector3(model.localPosition.x, model.localPosition.y, 0f);
            cam.transform.localRotation = Quaternion.identity;
            cam.transform.localScale = Vector3.one;
            cam.rect = new Rect(0f, 0f, 1f, 1f);
            cam.orthographic = true;
            cam.orthographicSize = PreviewOrthoSize;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.clear;
            cam.cullingMask = 1 << PreviewLayer;
            cam.targetTexture = iconTexture;
            cam.depth = 1 + i;
            cam.enabled = true;
            EditorUtility.SetDirty(cam);
        }

        if (template != null)
        {
            template.targetTexture = null;
            template.enabled = false;
            EditorUtility.SetDirty(template);
        }

        data.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(rig);
    }

    private static Transform FindPreviewModel(Transform rigRoot, string weaponName)
    {
        for (int i = 0; i < rigRoot.childCount; i++)
        {
            Transform child = rigRoot.GetChild(i);
            if (child.GetComponent<Camera>() != null) continue;
            if (child.name == weaponName || child.name == weaponName + "Icon") return child;
        }
        return null;
    }

    private static RenderTexture EnsureIconTexture(string weaponName)
    {
        string path = IconDir + "/" + weaponName + ".renderTexture";
        RenderTexture rt = AssetDatabase.LoadAssetAtPath<RenderTexture>(path);
        if (rt == null)
        {
            rt = new RenderTexture(IconSize, IconSize, 24, RenderTextureFormat.ARGB32)
            {
                name = weaponName,
                useMipMap = false,
                autoGenerateMips = false
            };
            AssetDatabase.CreateAsset(rt, path);
            return rt;
        }

        rt.Release();
        rt.width = IconSize;
        rt.height = IconSize;
        rt.format = RenderTextureFormat.ARGB32;
        rt.useMipMap = false;
        rt.autoGenerateMips = false;
        rt.Create();
        EditorUtility.SetDirty(rt);
        return rt;
    }

    private static Camera EnsureIconCamera(SerializedProperty entry, Transform rigRoot,
        Camera template, string weaponName, int index)
    {
        SerializedProperty cameraProp = entry.FindPropertyRelative("camera");
        Camera cam = cameraProp.objectReferenceValue as Camera;
        if (cam != null) return cam;

        GameObject camGo = new GameObject("PreviewCamera_" + weaponName);
        camGo.transform.SetParent(rigRoot, false);
        if (template != null) CopyCameraComponents(template, camGo);
        else camGo.AddComponent<Camera>();

        cam = camGo.GetComponent<Camera>();
        Require(cam != null, "Could not create preview camera for " + weaponName);
        cameraProp.objectReferenceValue = cam;
        return cam;
    }

    /// <summary>Copies the Camera and URP camera data without dragging over rig scripts.</summary>
    private static void CopyCameraComponents(Camera template, GameObject target)
    {
        Component[] components = template.gameObject.GetComponents<Component>();
        for (int i = 0; i < components.Length; i++)
        {
            Component component = components[i];
            if (component == null || component is Transform) continue;
            if (!(component is Camera) && !component.GetType().Name.Contains("UniversalAdditionalCameraData"))
                continue;

            ComponentUtility.CopyComponent(component);
            ComponentUtility.PasteComponentAsNew(target);
        }
    }

    /// <summary>Largest visible dimension of a preview model at scale 1.</summary>
    private static float MaxRenderDimension(Transform model)
    {
        Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = new Bounds(model.position, Vector3.zero);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null) continue;
            bounds.Encapsulate(renderers[i].bounds);
        }
        return Mathf.Max(bounds.size.x, bounds.size.y);
    }

    private static void ConfigureInventoryPanel()
    {
        PlayerInventory inventory = UnityEngine.Object.FindAnyObjectByType<PlayerInventory>();
        Require(inventory != null, "PlayerInventory not found.");

        SerializedObject data = new SerializedObject(inventory);
        GameObject panel = data.FindProperty("inventoryPanel").objectReferenceValue as GameObject;
        Require(panel != null, "InventoryPanel is not assigned.");
        RectTransform rect = panel.GetComponent<RectTransform>();
        Require(rect != null, "InventoryPanel has no RectTransform.");
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        rect.pivot = new Vector2(0.5f, 0.5f);

        SerializedProperty cells = data.FindProperty("cells");
        Require(cells != null && cells.arraySize == 25, "Inventory must have 25 cells.");
        for (int i = 0; i < cells.arraySize; i++)
        {
            GameObject root = GameObjectFromSlot(cells.GetArrayElementAtIndex(i));
            Require(root != null, "Cell " + i + " has no UI root.");

            Button button = root.GetComponent<Button>();
            if (button != null)
            {
                button.onClick.RemoveAllListeners();
                while (button.onClick.GetPersistentEventCount() > 0)
                    UnityEventTools.RemovePersistentListener(button.onClick, 0);
            }

            InventoryDragSource source = root.GetComponent<InventoryDragSource>();
            if (source == null) source = root.AddComponent<InventoryDragSource>();
            source.Configure(inventory, i);
        }

        EnsureQuickSlotPreviews(data, "quickSlots");
        ConfigureDropTargets(data.FindProperty("quickSlots"), inventory);
        ConfigureDropTargets(data.FindProperty("inventoryQuickSlots"), inventory);
    }

    /// <summary>
    /// The original HUD quick slots still carry a missing-script placeholder on the
    /// Preview child. Replace it with a real RawImage so runtime icons can be shown.
    /// </summary>
    private static void EnsureQuickSlotPreviews(SerializedObject data, string propertyName)
    {
        SerializedProperty slots = data.FindProperty(propertyName);
        Require(slots != null && slots.arraySize == 3, "Expected three quick slots.");

        for (int i = 0; i < slots.arraySize; i++)
        {
            SerializedProperty element = slots.GetArrayElementAtIndex(i);
            SerializedProperty previewProp = element.FindPropertyRelative("preview");
            RawImage raw = previewProp != null ? previewProp.objectReferenceValue as RawImage : null;
            if (raw == null)
            {
                GameObject root = GameObjectFromSlot(element);
                Transform previewChild = root != null ? root.transform.Find("Preview") : null;
                Require(previewChild != null, "Quick slot " + i + " has no Preview child.");

                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(previewChild.gameObject);
                raw = previewChild.GetComponent<RawImage>();
                if (raw == null) raw = previewChild.gameObject.AddComponent<RawImage>();
                raw.color = Color.white;
                raw.uvRect = new Rect(0f, 0f, 1f, 1f);
                raw.raycastTarget = false;
                EditorUtility.SetDirty(raw);

                if (previewProp != null) previewProp.objectReferenceValue = raw;
            }

            Require(raw != null, "Quick slot " + i + " has no RawImage preview.");
        }

        data.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void ConfigureDropTargets(SerializedProperty slots, PlayerInventory inventory)
    {
        Require(slots != null && slots.arraySize == 3, "Expected three quick slots.");
        for (int i = 0; i < slots.arraySize; i++)
        {
            GameObject root = GameObjectFromSlot(slots.GetArrayElementAtIndex(i));
            Require(root != null, "Quick slot " + i + " has no UI root.");

            Image frame = root.GetComponent<Image>();
            if (frame != null) frame.raycastTarget = true;

            InventoryDropSlot target = root.GetComponent<InventoryDropSlot>();
            if (target == null) target = root.AddComponent<InventoryDropSlot>();
            target.Configure(inventory, i);
        }
    }

    private static void RequireSlotPreviews(SerializedProperty slots, string label)
    {
        Require(slots != null, label + " array is missing.");
        for (int i = 0; i < slots.arraySize; i++)
        {
            SerializedProperty preview = slots.GetArrayElementAtIndex(i).FindPropertyRelative("preview");
            Require(preview != null && preview.objectReferenceValue is RawImage,
                label + " " + i + " has no RawImage preview.");
        }
    }

    private static void RequireDropTargets(SerializedProperty slots)
    {
        Require(slots != null && slots.arraySize == 3, "Expected three quick slots.");
        for (int i = 0; i < slots.arraySize; i++)
        {
            GameObject root = GameObjectFromSlot(slots.GetArrayElementAtIndex(i));
            Require(root != null && root.GetComponent<InventoryDropSlot>() != null,
                "Quick slot " + i + " cannot accept a dragged weapon.");
        }
    }

    private static void ConfigureRedDummies()
    {
        GameObject shotPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(DummyShotPrefab);
        Require(shotPrefab != null && shotPrefab.GetComponent<DummyProjectile>() != null,
            "Red dummy projectile prefab is missing.");

        TrainingDummy[] dummies = UnityEngine.Object.FindObjectsByType<TrainingDummy>(FindObjectsInactive.Include);
        int configured = 0;
        for (int i = 0; i < dummies.Length; i++)
        {
            SerializedObject data = new SerializedObject(dummies[i]);
            if (!data.FindProperty("redDummy").boolValue) continue;

            data.FindProperty("projectilePrefab").objectReferenceValue = shotPrefab;
            data.FindProperty("projectileSpeed").floatValue = 9f;
            data.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(dummies[i]);
            configured++;
        }
        Require(configured == 1, "Expected exactly one red dummy.");
    }

    private static GameObject GameObjectFromSlot(SerializedProperty slot)
    {
        string[] names = { "frame", "preview", "label" };
        for (int i = 0; i < names.Length; i++)
        {
            SerializedProperty field = slot.FindPropertyRelative(names[i]);
            if (field == null) continue;
            UnityEngine.Object value = field.objectReferenceValue;
            if (value is Component component) return component.gameObject;
            if (value is GameObject gameObject) return gameObject;
        }
        return null;
    }

    private static void SetLayerRecursively(GameObject root, int layer)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++) all[i].gameObject.layer = layer;
    }

    private static void RequireFxResources()
    {
        string[] clips =
        {
            "SwordSwing", "KnifeSwing", "ThrowWhoosh", "HammerSwing", "HammerImpact",
            "SwordHit", "KnifeHit", "ThrowHit", "HitBurst", "AcidThrow", "AcidSplash",
            "AcidGlass", "AcidCloud", "ProjectileFlight", "ProjectileImpact", "ProjectileMetalImpact",
            "Shockwave", "PlayerHurt", "MobHit", "ShieldStarIgniteBlue",
            "ShieldStarIgnitePerfectGreen", "ShieldParryNormal", "ShieldParryPerfect"
        };
        for (int i = 0; i < clips.Length; i++)
            Require(Resources.Load<AudioClip>("FX/Audio/" + clips[i]) != null,
                "Missing combat FX sound: " + clips[i]);

        string[] sprites = { "ShockwaveRing", "ShockwaveSlash", "HitSlash", "ImpactBurst", "Spark", "Debris", "ParryStar" };
        for (int i = 0; i < sprites.Length; i++)
            Require(Resources.Load<Sprite>("FX/Sprites/" + sprites[i]) != null,
                "Missing combat FX sprite: " + sprites[i]);
    }

    private static WeaponDefinition Weapon(string name)
    {
        WeaponDefinition definition = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(WeaponDir + "/" + name + ".asset");
        Require(definition != null, "Missing weapon asset: " + name);
        return definition;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[RequestedGameplaySetup] " + message);
    }
}
#endif
