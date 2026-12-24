using System;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Runtime wiring for the user-authored CrystalRoller object in GameTestScene.
///
/// The scene object is a plain container: its "Model" child owns the authored
/// position/rotation/scale of the FBX. We bake that child's world transform into
/// the root at scene load, so the model is visually identical while the wild
/// CrystalRoller logic runs on the root with correct world-space positions.
/// Nothing in the scene file (model, transforms, materials or tuning) is changed.
/// </summary>
public static class CrystalRoller3DBootstrap
{
    private const string RootName = "CrystalRoller";
    private const string ModelName = "Model";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        // The game no longer starts in a gameplay scene, so also react to every
        // later load instead of wiring only the scene that happened to be active
        // at boot.
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        SceneManager.sceneLoaded += HandleSceneLoaded;
        SetupScene(SceneManager.GetActiveScene());
    }

    private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        SetupScene(scene);
    }

    private static void SetupScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded) return;
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
            SetupRecursive(roots[i].transform);
    }

    private static void SetupRecursive(Transform node)
    {
        if (node == null) return;
        if (node.name == RootName)
            Setup(node.gameObject);

        for (int i = 0; i < node.childCount; i++)
            SetupRecursive(node.GetChild(i));
    }

    /// <summary>Sets up one roller. Safe to call repeatedly and from verification.</summary>
    public static bool Setup(GameObject root)
    {
        if (root == null) return false;
        // Verification (and a second scene load) may call this after the roller is
        // already wired. Treat that as success instead of reporting a false failure.
        if (root.GetComponent<CrystalRoller>() != null) return true;

        Transform model = FindChild(root.transform, ModelName);
        if (model == null) return false;

        Bounds authoredBounds = AccumulateBounds(model);
        Vector3 worldPos = model.position;
        Quaternion worldRot = model.rotation;
        Vector3 worldScale = model.lossyScale;

        root.transform.SetPositionAndRotation(worldPos, worldRot);
        root.transform.localScale = worldScale;
        model.localPosition = Vector3.zero;
        model.localRotation = Quaternion.identity;
        model.localScale = Vector3.one;

        float radius = Mathf.Max(0.25f, Mathf.Max(authoredBounds.extents.x, authoredBounds.extents.y));
        // Original WildCrystalRoller.prefab uses a 0.75 physics radius.
        float sizeRatio = radius / 0.75f;

        Rigidbody body = root.AddComponent<Rigidbody>();
        body.mass = 1f;
        body.useGravity = true;
        body.linearDamping = 0f;
        body.angularDamping = 0.05f;
        body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionZ;
        body.collisionDetectionMode = CollisionDetectionMode.Continuous;

        SphereCollider collider = root.AddComponent<SphereCollider>();
        collider.center = authoredBounds.center - root.transform.position;
        collider.radius = radius;

        root.AddComponent<MobHealth>();

        Vector3 anchor = collider.center;
        Transform groundCheck = CreateAnchor(root.transform, "GroundCheck",
            new Vector3(anchor.x, anchor.y - radius - 0.05f, anchor.z));
        Transform wallCheck = CreateAnchor(root.transform, "WallCheck", anchor);

        CrystalRoller roller = root.AddComponent<CrystalRoller>();
        roller.ConfigureWild3D(model, groundCheck, wallCheck, radius, sizeRatio);
        ReplayManager.RegisterCommandReplayActor(root.transform);
        return true;
    }

    private static Transform FindChild(Transform root, string name)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name) return child;
            Transform nested = FindChild(child, name);
            if (nested != null) return nested;
        }
        return null;
    }

    private static Bounds AccumulateBounds(Transform model)
    {
        Bounds bounds = new Bounds(model.position, Vector3.zero);
        Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
            bounds.Encapsulate(renderers[i].bounds);

        if (bounds.size == Vector3.zero || renderers.Length == 0)
            bounds = new Bounds(model.position, Vector3.one);
        return bounds;
    }

    private static Transform CreateAnchor(Transform parent, string name, Vector3 localPosition)
    {
        Transform existing = FindChild(parent, name);
        if (existing != null)
        {
            existing.localPosition = localPosition;
            return existing;
        }

        GameObject anchor = new GameObject(name);
        anchor.transform.SetParent(parent, false);
        anchor.transform.localPosition = localPosition;
        return anchor.transform;
    }
}
