#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

/// <summary>
/// Restores the authored 2+2 HP layout and applies the requested dark neon look:
/// a darker procedural skybox, many overlapping blue/pink point lights and gloss
/// on selected props. AnimationClips, weapon prefabs and map geometry are untouched.
/// </summary>
internal static class ScenePolishSetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string LightRootName = "NeonLighting";
    private const string SkyboxPath = "Assets/Data/Materials/DarkNightSkybox.mat";
    private const string BlueMaterialPath = "Assets/Data/Materials/NeonBlueMat.mat";
    private const string PinkMaterialPath = "Assets/Data/Materials/NeonPinkMat.mat";

    private static readonly Color Blue = new Color(0.13f, 0.40f, 1f, 1f);
    private static readonly Color Pink = new Color(1f, 0.14f, 0.58f, 1f);

    private static readonly Vector2 BluCell1 = new Vector2(-150f, 150f);
    private static readonly Vector2 BluCell2 = new Vector2(-150f, -150f);
    private static readonly Vector2 PinkCell1 = new Vector2(150f, 150f);
    private static readonly Vector2 PinkCell2 = new Vector2(150f, -150f);

    // A 8 x 3 grid across the playable X range. Range overlaps so almost every
    // part of the enclosed map is lit, while the per-light intensity stays low.
    private static readonly Vector3[] LightPositions =
    {
        new Vector3(-24f, 3f, -3.2f), new Vector3(-24f, 11f, -3.2f), new Vector3(-24f, 19f, -3.2f),
        new Vector3(-12f, 3f, -3.2f), new Vector3(-12f, 11f, -3.2f), new Vector3(-12f, 19f, -3.2f),
        new Vector3(0f, 3f, -3.2f), new Vector3(0f, 11f, -3.2f), new Vector3(0f, 19f, -3.2f),
        new Vector3(12f, 3f, -3.2f), new Vector3(12f, 11f, -3.2f), new Vector3(12f, 19f, -3.2f),
        new Vector3(24f, 3f, -3.2f), new Vector3(24f, 11f, -3.2f), new Vector3(24f, 19f, -3.2f),
        new Vector3(36f, 3f, -3.2f), new Vector3(36f, 11f, -3.2f), new Vector3(36f, 19f, -3.2f),
        new Vector3(48f, 3f, -3.2f), new Vector3(48f, 11f, -3.2f), new Vector3(48f, 19f, -3.2f),
        new Vector3(60f, 3f, -3.2f), new Vector3(60f, 11f, -3.2f), new Vector3(60f, 19f, -3.2f)
    };

    [MenuItem("Phronesis/Requested Fixes/Apply Visual Polish")]
    public static void Apply()
    {
        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        RestoreOriginalHpCells();
        ConfigureDarkLighting(scene);
        ConfigureGloss(scene);

        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.Refresh();
        Debug.Log("[ScenePolishSetup] Applied 2+2 HP and prop gloss; user neon lighting preserved.");
    }

    [MenuItem("Phronesis/Requested Fixes/Verify Visual Polish")]
    public static void Verify()
    {
        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        Require(RenderSettings.ambientMode == AmbientMode.Flat, "Ambient lighting is not dark/flat.");
        Require(RenderSettings.ambientSkyColor.maxColorComponent <= 0.08f,
            "Ambient lighting is too bright for an enclosed space.");
        Require(RenderSettings.ambientIntensity <= 0.5f, "Ambient intensity is too high.");
        Require(RenderSettings.skybox != null, "The dark skybox is not assigned.");
        Require(RenderSettings.skybox.HasProperty("_Exposure") &&
                RenderSettings.skybox.GetFloat("_Exposure") <= 0.3f,
            "The skybox exposure is too high.");

        Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        bool directionalOff = true;
        for (int i = 0; i < lights.Length; i++)
        {
            if (lights[i].type == UnityEngine.LightType.Directional)
                directionalOff &= !lights[i].enabled || lights[i].intensity <= 0.05f;
        }
        Require(directionalOff, "The old directional light is still lighting the map.");

        // The user's authored NeonLighting hierarchy must be preserved verbatim.
        // Do not enforce generated names, ranges or intensities here: earlier
        // verification replaced the user's bright lights with a dim grid.
        GameObject neonRoot = null;
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i].name == LightRootName)
            {
                neonRoot = roots[i];
                break;
            }
        }
        Require(neonRoot != null, "The user's NeonLighting hierarchy is missing.");

        int originalLights = 0;
        Light[] neonLights = neonRoot.GetComponentsInChildren<Light>(true);
        for (int i = 0; i < neonLights.Length; i++)
        {
            if (neonLights[i].type != UnityEngine.LightType.Point) continue;
            if (neonLights[i].intensity >= 100f && neonLights[i].range >= 200f) originalLights++;
        }
        Require(originalLights >= 20, "The user's original bright neon lights are missing.");

        PlayerHealth health = UnityEngine.Object.FindAnyObjectByType<PlayerHealth>();
        Require(health != null, "PlayerHealth not found.");
        SerializedObject data = new SerializedObject(health);
        Require(data.FindProperty("maxHp").intValue == 2, "Each character must have exactly 2 HP.");
        Require(data.FindProperty("bluHpCells").arraySize == 2, "Blu must have exactly 2 HP cells.");
        Require(data.FindProperty("roseHpCells").arraySize == 2, "Rose must have exactly 2 HP cells.");
        Require(CellPosition(data.FindProperty("bluHpCells"), 0) == BluCell1 &&
                CellPosition(data.FindProperty("bluHpCells"), 1) == BluCell2,
            "Blu HP cells are not in the authored quadrant layout.");
        Require(CellPosition(data.FindProperty("roseHpCells"), 0) == PinkCell1 &&
                CellPosition(data.FindProperty("roseHpCells"), 1) == PinkCell2,
            "Rose HP cells are not in the authored quadrant layout.");

        Material obstacle = FindSceneMaterial("Obstacle");
        Require(obstacle != null, "Obstacle material not found.");
        Require(obstacle.HasProperty("_Smoothness") && obstacle.GetFloat("_Smoothness") >= 0.5f,
            "Obstacle material has no gloss.");

        Debug.Log("[ScenePolishSetup] Verify passed: 2+2 HP, dark skybox, user neon lighting preserved and gloss.");
    }

    /// <summary>
    /// The four authored squares are intentional: 2 HP for Blu + 2 HP for Rose.
    /// Remove any extra cells added during the earlier experiment and restore
    /// their original quadrant positions.
    /// </summary>
    private static void RestoreOriginalHpCells()
    {
        PlayerHealth health = UnityEngine.Object.FindAnyObjectByType<PlayerHealth>();
        if (health == null) throw new InvalidOperationException("[ScenePolishSetup] PlayerHealth not found.");

        SerializedObject data = new SerializedObject(health);
        data.FindProperty("maxHp").intValue = 2;
        RestorePair(data.FindProperty("bluHpCells"), "BluCell", BluCell1, BluCell2);
        RestorePair(data.FindProperty("roseHpCells"), "PinkCell", PinkCell1, PinkCell2);
        data.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(health);
    }

    private static void RestorePair(SerializedProperty cells, string prefix, Vector2 first, Vector2 second)
    {
        GameObject firstCell = ReferenceAt(cells, 0);
        GameObject secondCell = ReferenceAt(cells, 1);

        GameObject[] all = UnityEngine.Object.FindObjectsByType<GameObject>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            GameObject candidate = all[i];
            if (!candidate.name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string suffix = candidate.name.Substring(prefix.Length);
            if (int.TryParse(suffix, out int index) && index > 2)
                UnityEngine.Object.DestroyImmediate(candidate);
        }

        if (firstCell == null) firstCell = FindByName(all, prefix + "1");
        if (secondCell == null) secondCell = FindByName(all, prefix + "2");
        Require(firstCell != null && secondCell != null, prefix + " cells are missing.");

        cells.arraySize = 2;
        cells.GetArrayElementAtIndex(0).objectReferenceValue = firstCell;
        cells.GetArrayElementAtIndex(1).objectReferenceValue = secondCell;

        SetAnchoredPosition(firstCell, first);
        SetAnchoredPosition(secondCell, second);
        firstCell.SetActive(true);
        secondCell.SetActive(true);
        EditorUtility.SetDirty(firstCell);
        EditorUtility.SetDirty(secondCell);
    }

    private static GameObject ReferenceAt(SerializedProperty cells, int index)
    {
        if (cells == null || index >= cells.arraySize) return null;
        return cells.GetArrayElementAtIndex(index).objectReferenceValue as GameObject;
    }

    private static GameObject FindByName(GameObject[] all, string name)
    {
        for (int i = 0; i < all.Length; i++)
            if (all[i].name == name) return all[i];
        return null;
    }

    private static Vector2 CellPosition(SerializedProperty cells, int index)
    {
        GameObject cell = ReferenceAt(cells, index);
        RectTransform rect = cell != null ? cell.GetComponent<RectTransform>() : null;
        return rect != null ? rect.anchoredPosition : new Vector2(float.NaN, float.NaN);
    }

    private static void SetAnchoredPosition(GameObject cell, Vector2 position)
    {
        RectTransform rect = cell.GetComponent<RectTransform>();
        if (rect == null) return;
        rect.anchoredPosition = position;
        EditorUtility.SetDirty(rect);
    }

    private static void ConfigureDarkLighting(Scene scene)
    {
        Material skybox = EnsureDarkSkybox();
        RenderSettings.skybox = skybox;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientSkyColor = new Color(0.026f, 0.012f, 0.038f, 1f);
        RenderSettings.ambientEquatorColor = new Color(0.012f, 0.006f, 0.02f, 1f);
        RenderSettings.ambientGroundColor = new Color(0.006f, 0.003f, 0.01f, 1f);
        RenderSettings.ambientIntensity = 0.3f;
        RenderSettings.fog = false;

        Light[] lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < lights.Length; i++)
        {
            if (lights[i].type != UnityEngine.LightType.Directional) continue;
            lights[i].enabled = false;
            lights[i].intensity = 0f;
            EditorUtility.SetDirty(lights[i]);
        }

        // The user's NeonLighting hierarchy is authored content. It must be left
        // exactly as-is; an earlier revision replaced it with a dim grid, which
        // destroyed the user's look. Do not delete or regenerate those lights.
    }

    private static Material EnsureDarkSkybox()
    {
        Material material = AssetDatabase.LoadAssetAtPath<Material>(SkyboxPath);
        Shader shader = Shader.Find("Skybox/Procedural");
        if (shader == null) throw new InvalidOperationException("[ScenePolishSetup] Procedural skybox shader not found.");

        if (material == null)
        {
            material = new Material(shader) { name = "DarkNightSkybox" };
            AssetDatabase.CreateAsset(material, SkyboxPath);
        }
        else
        {
            material.shader = shader;
            material.name = "DarkNightSkybox";
        }

        material.SetColor("_SkyTint", new Color(0.035f, 0.012f, 0.05f, 1f));
        material.SetColor("_GroundColor", new Color(0.008f, 0.004f, 0.014f, 1f));
        material.SetFloat("_AtmosphereThickness", 0.18f);
        material.SetFloat("_Exposure", 0.12f);
        material.SetFloat("_SunSize", 0.01f);
        material.SetFloat("_SunSizeConvergence", 1f);
        if (material.HasProperty("_SunDisk")) material.SetFloat("_SunDisk", 0f);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static Material EnsureNeonMaterial(string path, Color color)
    {
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            material = new Material(shader) { name = System.IO.Path.GetFileNameWithoutExtension(path) };
            AssetDatabase.CreateAsset(material, path);
        }

        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", color * 2f);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static void AddNeonMarker(Transform parent, Vector3 position, Material material, string name)
    {
        GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        marker.name = name;
        marker.transform.SetParent(parent, false);
        marker.transform.position = position;
        marker.transform.localScale = Vector3.one * 0.3f;
        Collider collider = marker.GetComponent<Collider>();
        if (collider != null) UnityEngine.Object.DestroyImmediate(collider);
        marker.GetComponent<Renderer>().sharedMaterial = material;
    }

    private static void ConfigureGloss(Scene scene)
    {
        // Only map/prop materials. Player materials are shared by the approved
        // icon preview rig, so they are intentionally left untouched.
        SetGloss("Obstacle", 0.62f, 0.18f, scene);
        SetGloss("New Material 2", 0.7f, 0.08f, scene);
        SetGloss("New Material 7", 0.55f, 0.05f, scene);
        SetGloss("New Material 8", 0.55f, 0.05f, scene);

        // Restore the values those two materials had before the first polish pass.
        SetGloss("Player", 0.107f, 0f, scene);
        SetGloss("Player 1", 0.107f, 0f, scene);
    }

    private static void SetGloss(string materialName, float smoothness, float metallic, Scene scene)
    {
        Material material = FindSceneMaterial(materialName, scene);
        if (material == null) return;
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", smoothness);
        if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", metallic);
        EditorUtility.SetDirty(material);
    }

    private static Material FindSceneMaterial(string name, Scene? scene = null)
    {
        Renderer[] renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < renderers.Length; i++)
        {
            Material[] materials = renderers[i].sharedMaterials;
            for (int m = 0; m < materials.Length; m++)
            {
                if (materials[m] != null && materials[m].name == name) return materials[m];
            }
        }
        return null;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[ScenePolishSetup] " + message);
    }
}
#endif
