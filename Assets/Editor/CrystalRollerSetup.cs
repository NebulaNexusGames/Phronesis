#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Verifies the user-authored CrystalRoller can be turned into a wild roller
/// without altering its authored model transform.
/// </summary>
internal static class CrystalRollerSetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";

    [MenuItem("Phronesis/Crystal Roller/Verify Wild Setup")]
    public static void Verify()
    {
        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject root = FindNamed(scene, "CrystalRoller");
        Require(root != null, "CrystalRoller object not found in GameTestScene.");

        Transform model = FindChild(root.transform, "Model");
        Require(model != null, "CrystalRoller has no authored Model child.");

        Vector3 beforePos = model.position;
        Quaternion beforeRot = model.rotation;
        Vector3 beforeScale = model.lossyScale;

        Require(CrystalRoller3DBootstrap.Setup(root), "Wild CrystalRoller setup failed.");

        Require(root.GetComponent<CrystalRoller>() != null, "CrystalRoller script was not attached.");
        Require(!root.GetComponent<CrystalRoller>().Friendly, "Scene roller must be wild (Friendly = false).");
        Require(root.GetComponent<Rigidbody>() != null, "CrystalRoller needs a Rigidbody.");
        Require(root.GetComponent<Collider>() != null, "CrystalRoller needs a physics collider.");
        Require(root.GetComponent<MobHealth>() != null, "CrystalRoller needs MobHealth.");

        const float tolerance = 0.001f;
        Require((model.position - beforePos).magnitude <= tolerance,
            "Setup moved the authored model.");
        Require(Quaternion.Angle(model.rotation, beforeRot) <= 0.01f,
            "Setup rotated the authored model.");
        Require((model.lossyScale - beforeScale).magnitude <= tolerance,
            "Setup resized the authored model.");

        SerializedObject data = new SerializedObject(root.GetComponent<CrystalRoller>());
        Require(data.FindProperty("visual")?.objectReferenceValue == model,
            "CrystalRoller visual is not the authored model.");
        Require(data.FindProperty("groundCheck")?.objectReferenceValue != null,
            "CrystalRoller has no ground check.");
        // The scene's current tuning is authored by the user and must be kept.
        // Only require values that can still produce the wild behaviour.
        Require(data.FindProperty("viewDistance")?.floatValue >= 4f,
            "Wild view distance is too small.");
        Require(data.FindProperty("territoryRadius")?.floatValue >= 10f,
            "Wild territory radius is too small.");
        Require(data.FindProperty("maxChaseDistance")?.floatValue >= 20f,
            "Wild chase distance is too small.");

        Debug.Log("[CrystalRollerSetup] Wild roller setup verified; authored model unchanged.");
    }

    private static GameObject FindNamed(Scene scene, string name)
    {
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            GameObject found = FindNamedRecursive(roots[i].transform, name);
            if (found != null) return found;
        }
        return null;
    }

    private static GameObject FindNamedRecursive(Transform node, string name)
    {
        if (node.name == name) return node.gameObject;
        for (int i = 0; i < node.childCount; i++)
        {
            GameObject found = FindNamedRecursive(node.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }

    private static Transform FindChild(Transform root, string name)
    {
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name) return child;
            Transform nested = FindChild(child, name);
            if (nested != null) return nested;
        }
        return null;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new System.Exception("[CrystalRollerSetup] " + message);
    }
}
#endif
