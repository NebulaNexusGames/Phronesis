using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Authoring helpers for the lava-lamp look.
///
/// The menu material (<c>Phronesis/Lava Lamp</c>) is a transparent, double-sided
/// UI shader: on a world mesh it shows the object from the inside. The 3D shader
/// (<c>Phronesis/Lava Lamp 3D</c>) is opaque, back-face culled and writes depth,
/// so it reads as a solid volume on any mesh. These commands convert authored
/// surfaces to that shader without having to touch every material by hand.
/// </summary>
public static class LavaLampMeshSetup
{
    private const string Shader2DName = "Phronesis/Lava Lamp";
    private const string Material3DPath = "Assets/Resources/Materials/LavaLampPinkBlu3D.mat";
    private const string Fallback3DPath = "Assets/Resources/Materials/LavaLamp3D.mat";

    [MenuItem("Phronesis/Materials/Convert Selected Meshes To 3D Lava", false, 20)]
    private static void ConvertSelected()
    {
        GameObject[] roots = Selection.gameObjects;
        if (roots == null || roots.Length == 0)
        {
            EditorUtility.DisplayDialog("Lava Lamp 3D",
                "Выберите объект(ы) в сцене, которые используют материал Phronesis/Lava Lamp.",
                "ОК");
            return;
        }

        Material material3D = Load3DMaterial();
        if (material3D == null)
        {
            EditorUtility.DisplayDialog("Lava Lamp 3D",
                "Не найден 3D-материал лавы. Проверьте Assets/Resources/Materials/LavaLamp3D.mat.",
                "ОК");
            return;
        }

        int converted = ConvertRoots(roots, material3D);
        ShowResult(converted);
    }

    [MenuItem("Phronesis/Materials/Convert All Lava Meshes In Open Scenes To 3D", false, 21)]
    private static void ConvertOpenScenes()
    {
        Material material3D = Load3DMaterial();
        if (material3D == null) return;

        int converted = 0;
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene scene = SceneManager.GetSceneAt(i);
            if (!scene.isLoaded) continue;

            GameObject[] roots = scene.GetRootGameObjects();
            converted += ConvertRoots(roots, material3D);
        }

        ShowResult(converted);
    }

    /// <summary>
    /// Creates a persistent 3D copy of the selected 2D lava material, keeping its
    /// colours. Use this when an object needs its own tinted lava slop.
    /// </summary>
    [MenuItem("Phronesis/Materials/Create 3D Lava Material From Selected", false, 22)]
    private static void Create3DMaterial()
    {
        Material source = Selection.activeObject as Material;
        if (source == null || source.shader == null || source.shader.name != Shader2DName)
        {
            EditorUtility.DisplayDialog("Lava Lamp 3D",
                "Выберите в Project материал с шейдером Phronesis/Lava Lamp.",
                "ОК");
            return;
        }

        Shader shader3D = Shader.Find("Phronesis/Lava Lamp 3D");
        if (shader3D == null)
        {
            EditorUtility.DisplayDialog("Lava Lamp 3D", "Шейдер Phronesis/Lava Lamp 3D не найден.", "ОК");
            return;
        }

        Material copy = new Material(shader3D) { name = source.name + "3D" };
        CopyColor(source, copy, "_BackgroundColor");
        CopyColor(source, copy, "_ColorA");
        CopyColor(source, copy, "_ColorB");
        CopyFloat(source, copy, "_FlowSpeed");
        CopyFloat(source, copy, "_Scale");
        CopyFloat(source, copy, "_Wobble");
        CopyFloat(source, copy, "_Threshold");
        CopyFloat(source, copy, "_Softness");

        string path = AssetDatabase.GetAssetPath(source);
        string directory = System.IO.Path.GetDirectoryName(path);
        string target = AssetDatabase.GenerateUniqueAssetPath(
            (string.IsNullOrEmpty(directory) ? "Assets" : directory) + "/" + copy.name + ".mat");

        AssetDatabase.CreateAsset(copy, target);
        AssetDatabase.SaveAssets();
        Selection.activeObject = copy;
        EditorGUIUtility.PingObject(copy);
    }

    private static int ConvertRoots(GameObject[] roots, Material material3D)
    {
        int converted = 0;
        for (int r = 0; r < roots.Length; r++)
        {
            GameObject root = roots[r];
            if (root == null) continue;

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null || renderer is SpriteRenderer) continue;

                Material[] materials = renderer.sharedMaterials;
                if (materials == null || materials.Length == 0) continue;

                bool changed = false;
                for (int m = 0; m < materials.Length; m++)
                {
                    Material current = materials[m];
                    if (current == null || current.shader == null) continue;
                    if (current.shader.name != Shader2DName) continue;

                    materials[m] = material3D;
                    changed = true;
                }

                if (!changed) continue;

                Undo.RecordObject(renderer, "Convert Lava Mesh To 3D");
                renderer.sharedMaterials = materials;
                EditorUtility.SetDirty(renderer);
                converted++;

                Scene scene = renderer.gameObject.scene;
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.MarkSceneDirty(scene);
            }
        }

        return converted;
    }

    private static Material Load3DMaterial()
    {
        Material material = AssetDatabase.LoadAssetAtPath<Material>(Material3DPath);
        if (material == null) material = AssetDatabase.LoadAssetAtPath<Material>(Fallback3DPath);
        return material;
    }

    private static void ShowResult(int converted)
    {
        AssetDatabase.SaveAssets();
        EditorUtility.DisplayDialog("Lava Lamp 3D",
            converted == 0
                ? "Мешей с 2D-шейдером лавы не найдено."
                : "Переведено на 3D-шейдер лавы: " + converted + " рендерер(ов).",
            "ОК");
    }

    private static void CopyColor(Material from, Material to, string property)
    {
        if (!from.HasProperty(property) || !to.HasProperty(property)) return;
        to.SetColor(property, from.GetColor(property));
    }

    private static void CopyFloat(Material from, Material to, string property)
    {
        if (!from.HasProperty(property) || !to.HasProperty(property)) return;
        to.SetFloat(property, from.GetFloat(property));
    }
}
