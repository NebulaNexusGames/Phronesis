#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Wires the short hit clip to every training dummy in the test scene.</summary>
internal static class DummyDamageSoundSetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string ClipPath = "Assets/Audio/DummyHit.wav";

    [MenuItem("Phronesis/Combat/Apply Dummy Damage Sound")]
    public static void Apply()
    {
        AudioClip clip = AssetDatabase.LoadAssetAtPath<AudioClip>(ClipPath);
        Require(clip != null, "Missing dummy damage clip: " + ClipPath);

        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        TrainingDummy[] dummies = UnityEngine.Object.FindObjectsByType<TrainingDummy>(FindObjectsInactive.Include);
        Require(dummies.Length > 0, "No TrainingDummy found in the scene.");

        for (int i = 0; i < dummies.Length; i++)
        {
            SerializedObject so = new SerializedObject(dummies[i]);
            so.FindProperty("damageSfx").objectReferenceValue = clip;
            SerializedProperty volume = so.FindProperty("damageSfxVolume");
            if (volume != null && volume.floatValue <= 0f) volume.floatValue = 0.8f;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(dummies[i]);
        }

        EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
        Debug.Log("[DummyDamageSoundSetup] Assigned " + dummies.Length + " dummy damage sound(s).");
    }

    [MenuItem("Phronesis/Combat/Verify Dummy Damage Sound")]
    public static void Verify()
    {
        AudioClip clip = AssetDatabase.LoadAssetAtPath<AudioClip>(ClipPath);
        Require(clip != null, "Missing dummy damage clip: " + ClipPath);

        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        TrainingDummy[] dummies = UnityEngine.Object.FindObjectsByType<TrainingDummy>(FindObjectsInactive.Include);
        Require(dummies.Length > 0, "No TrainingDummy found in the scene.");

        for (int i = 0; i < dummies.Length; i++)
        {
            SerializedObject so = new SerializedObject(dummies[i]);
            Require(so.FindProperty("damageSfx").objectReferenceValue == clip,
                "Dummy damage sound is not assigned: " + dummies[i].gameObject.name);
        }

        Debug.Log("[DummyDamageSoundSetup] Verify passed: " + dummies.Length + " dummy damage sound(s).");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[DummyDamageSoundSetup] " + message);
    }
}
#endif
