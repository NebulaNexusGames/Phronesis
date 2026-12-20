#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Adapts the six weapon behaviours to the weapon prefabs currently in the project.
/// The imported meshes/materials are left untouched: only held wrapper transforms
/// and scene mount state are normalized. Projectile prefabs and AnimationClips
/// are never rewritten. Held weapon visibility remains an AnimationClip concern and is
/// never rewritten by this adapter.
/// </summary>
internal static class WeaponPrefabAdapter
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string PrefabDir = "Assets/Data/Models/Real";
    private const string WeaponDir = "Assets/Data/Weapons";
    private const string ClipDir = "Assets/Anims/PlayerTest/";

    private static readonly string[] Names =
    {
        "Sword", "Hammer", "Frisbee", "Acid", "Scythe", "Knife"
    };

    private static readonly string[] AttackClips =
    {
        "Sword", "HammerStart", "HammerAttack", "HammerFalling",
        "Frisbee", "Acid", "Scythe", "Knife"
    };

    private static readonly string[] ThrownWeapons = { "Frisbee", "Acid", "Scythe" };

    [MenuItem("Phronesis/Weapons/Adapt To Current Prefabs")]
    public static void Apply()
    {
        for (int i = 0; i < Names.Length; i++)
        {
            string name = Names[i];
            WeaponDefinition definition = Weapon(name);

            SerializedObject settings = new SerializedObject(definition);
            settings.FindProperty("localPosition").vector3Value = new Vector3(0.35f, 0f, 0f);
            settings.FindProperty("localEulerAngles").vector3Value = Vector3.zero;
            settings.FindProperty("localScale").vector3Value = HeldScale(name);
            settings.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(definition);

            NormalizePrefab(PrefabDir + "/" + name + "Held.prefab", Vector3.one, false);
            // Projectile prefabs are user-owned: their root scale is never written.
        }

        AssetDatabase.SaveAssets();
        NormalizeSceneMounts();
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[WeaponPrefabAdapter] Adapted weapon assets, prefabs and the scene mount. AnimationClips were not modified.");
    }

    [MenuItem("Phronesis/Weapons/Verify Current Prefab Adaptation")]
    public static void Verify()
    {
        for (int i = 0; i < Names.Length; i++)
        {
            string name = Names[i];
            WeaponDefinition definition = Weapon(name);
            Require(definition.weaponPrefab != null, "Held prefab missing for " + name);
            Require(Vector3.Distance(definition.localScale, HeldScale(name)) < 0.001f,
                "Held display scale is wrong for " + name);

            string heldPath = PrefabDir + "/" + name + "Held.prefab";
            string projectilePath = PrefabDir + "/" + name + "Projectile.prefab";
            Require(AssetDatabase.GetAssetPath(definition.weaponPrefab) == heldPath,
                "Held prefab reference is stale for " + name);

            GameObject held = AssetDatabase.LoadAssetAtPath<GameObject>(heldPath);
            GameObject projectile = AssetDatabase.LoadAssetAtPath<GameObject>(projectilePath);
            Require(held != null && held.GetComponentsInChildren<MeshRenderer>(true).Length > 0,
                "Held prefab has no model for " + name);
            Require(projectile != null && projectile.GetComponentsInChildren<MeshRenderer>(true).Length > 0,
                "Projectile prefab has no model for " + name);

            if (Array.IndexOf(ThrownWeapons, name) >= 0)
            {
                Require(definition.projectilePrefab != null, "Projectile prefab reference missing for " + name);
                Require(AssetDatabase.GetAssetPath(definition.projectilePrefab) == projectilePath,
                    "Projectile prefab reference is stale for " + name);
                // Prefab scale is untouched; the spawned instance uses this runtime scale.
                Require(Mathf.Abs(definition.projectileScale - RuntimeProjectileScale(name)) < 0.001f,
                    "Projectile runtime scale is wrong for " + name);
                Require(projectile.GetComponent<SphereCollider>() != null,
                    "Projectile prefab has no collision volume: " + name);
            }
            else
            {
                Require(definition.projectilePrefab == null, "Unexpected projectile prefab for " + name);
            }
        }

        for (int i = 0; i < AttackClips.Length; i++)
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(ClipDir + AttackClips[i] + ".anim");
            Require(clip != null, "Missing attack clip: " + AttackClips[i]);
            bool foundVisibleWeapon = false;
            bool foundTransformCurve = false;
            EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
            for (int b = 0; b < bindings.Length; b++)
            {
                if (!bindings[b].path.StartsWith("Model/AttackPivot/WeaponMount/")) continue;
                if (bindings[b].propertyName == "m_IsActive")
                {
                    AnimationCurve active = AnimationUtility.GetEditorCurve(clip, bindings[b]);
                    if (active != null && active.length > 0 && active.keys[0].value > 0.5f)
                        foundVisibleWeapon = true;
                }
                if (bindings[b].propertyName.StartsWith("m_LocalPosition") ||
                    bindings[b].propertyName.StartsWith("m_LocalScale") ||
                    bindings[b].propertyName.StartsWith("localEulerAngles") ||
                    bindings[b].propertyName.StartsWith("m_LocalEulerAngles"))
                    foundTransformCurve = true;
            }
            // The user's current clips own their own scale/pose; only require that
            // they activate the matching weapon and key at least one transform.
            Require(foundVisibleWeapon && foundTransformCurve, "Attack clip has no display curves: " + AttackClips[i]);
        }

        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject love = GameObject.Find("Love");
        Require(love != null, "Love not found in the scene.");
        Transform mount = FindChildByName(love.transform, "WeaponMount");
        Require(mount != null, "WeaponMount not found under Love.");

        for (int i = 0; i < Names.Length; i++)
        {
            Transform child = FindMountChild(mount, Names[i]);
            Require(child != null, "Mount child missing: " + Names[i]);
            Require(!child.gameObject.activeSelf, "Mount child must start inactive: " + Names[i]);
            Require(child.localPosition.sqrMagnitude < 0.0001f &&
                    Mathf.Abs(child.localEulerAngles.y) < 0.001f &&
                    Mathf.Abs(child.localScale.x - 1f) < 0.001f,
                "Mount child has stale transform overrides: " + Names[i]);
        }

        Debug.Log("[WeaponPrefabAdapter] Verify passed: current prefabs, projectile collision, clips and mount are consistent.");
    }

    private static void NormalizePrefab(string path, Vector3 rootScale, bool projectile)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            root.transform.localEulerAngles = Vector3.zero;
            root.transform.localScale = rootScale;

            if (projectile)
            {
                Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
                for (int i = 0; i < colliders.Length; i++)
                    UnityEngine.Object.DestroyImmediate(colliders[i]);

                SphereCollider trigger = root.AddComponent<SphereCollider>();
                trigger.isTrigger = true;
                trigger.radius = 1f;
                trigger.center = Vector3.zero;
            }

            SetLayerRecursively(root, 0);
            PrefabUtility.SaveAsPrefabAsset(root, path);
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void NormalizeSceneMounts()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject love = GameObject.Find("Love");
        Require(love != null, "Love not found in the scene.");
        Transform mount = FindChildByName(love.transform, "WeaponMount");
        Require(mount != null, "WeaponMount not found under Love.");

        for (int i = 0; i < Names.Length; i++)
        {
            string name = Names[i];
            Transform child = FindMountChild(mount, name);
            Require(child != null, "Mount child missing: " + name);

            child.gameObject.name = name;
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            child.localScale = Vector3.one;
            child.gameObject.SetActive(false);
            SetLayerRecursively(child.gameObject, 0);
        }

        EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
    }

    private static Transform FindMountChild(Transform mount, string name)
    {
        for (int i = 0; i < mount.childCount; i++)
        {
            Transform child = mount.GetChild(i);
            if (child.name == name) return child;
        }

        for (int i = 0; i < mount.childCount; i++)
        {
            Transform child = mount.GetChild(i);
            if (child.name.StartsWith(name, StringComparison.Ordinal)) return child;
        }
        return null;
    }

    private static Transform FindChildByName(Transform root, string name)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
            if (all[i].name == name) return all[i];
        return null;
    }

    private static void SetLayerRecursively(GameObject root, int layer)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++) all[i].gameObject.layer = layer;
    }

    private static Vector3 HeldScale(string name)
    {
        switch (name)
        {
            case "Sword": return Vector3.one * 0.32f;
            case "Hammer": return Vector3.one * 0.24f;
            case "Frisbee": return Vector3.one * 0.42f;
            case "Acid": return Vector3.one * 0.32f;
            case "Scythe": return Vector3.one * 0.28f;
            case "Knife": return Vector3.one * 0.34f;
            default: return Vector3.one;
        }
    }

    private static float RuntimeProjectileScale(string name)
    {
        switch (name)
        {
            case "Frisbee": return 0.32f;
            case "Acid": return 1.28f;
            case "Scythe": return 0.24f;
            default: return 1f;
        }
    }

    private static WeaponDefinition Weapon(string name)
    {
        WeaponDefinition definition = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(WeaponDir + "/" + name + ".asset");
        Require(definition != null, "Missing weapon asset: " + name);
        return definition;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[WeaponPrefabAdapter] " + message);
    }
}
#endif
