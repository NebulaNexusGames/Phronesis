#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Brings back the user's authored NeonLighting hierarchy from the recovery copy.
/// An earlier polish pass deleted it and replaced it with a dim generated grid;
/// this restores the original bright lights without touching any other scene content.
/// </summary>
internal static class RestoreUserLighting
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string RecoveryPath = "Assets/_Recovery/0.unity";
    private const string LightRootName = "NeonLighting";

    [MenuItem("Phronesis/Requested Fixes/Restore User Neon Lighting")]
    public static void Run()
    {
        Scene target = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        EditorSceneManager.SetActiveScene(target);

        // Remove only the generated replacement root. The user's hierarchy was
        // deleted from this scene already, so nothing authored is touched here.
        GameObject[] roots = target.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            if (roots[i].name != LightRootName) continue;
            UnityEngine.Object.DestroyImmediate(roots[i]);
        }

        Scene recovery = EditorSceneManager.OpenScene(RecoveryPath, OpenSceneMode.Additive);
        GameObject source = null;
        GameObject[] recoveryRoots = recovery.GetRootGameObjects();
        for (int i = 0; i < recoveryRoots.Length; i++)
        {
            if (recoveryRoots[i].name == LightRootName)
            {
                source = recoveryRoots[i];
                break;
            }
        }
        Require(source != null, "Recovery scene has no NeonLighting root.");

        EditorSceneManager.SetActiveScene(target);
        GameObject restored = UnityEngine.Object.Instantiate(source);
        restored.name = LightRootName;
        SceneManager.MoveGameObjectToScene(restored, target);

        EditorSceneManager.CloseScene(recovery, true);
        EditorSceneManager.SetActiveScene(target);
        EditorSceneManager.MarkSceneDirty(target);
        EditorSceneManager.SaveScene(target);
        AssetDatabase.SaveAssets();

        Debug.Log("[RestoreUserLighting] Restored the user's original NeonLighting hierarchy.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[RestoreUserLighting] " + message);
    }
}
#endif
