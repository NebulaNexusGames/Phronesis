#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Batch helper for the six weapon behaviour rework:
/// - creates the shockwave and acid cloud prefabs,
/// - configures the weapon assets,
/// - makes the initial inventory sword-only,
/// - adds world pickups for every weapon that is not owned at the start.
/// </summary>
internal static class WeaponBehaviorSetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string WeaponDir = "Assets/Data/Weapons";
    private const string PrefabDir = "Assets/Data/Models/Real";
    private const string MaterialDir = "Assets/Data/Materials";
    private const string ShockwavePath = PrefabDir + "/Shockwave.prefab";
    private const string CloudPath = PrefabDir + "/AcidCloud.prefab";

    // Sword is owned from the start; every other weapon has a world pickup.
    private static readonly string[] PickupNames = { "Hammer", "Frisbee", "Acid", "Scythe", "Knife" };

    [MenuItem("Phronesis/Weapon Behaviour/Apply")]
    public static void Apply()
    {
        EnsureFolder(MaterialDir);
        GameObject shockwave = CreateShockwavePrefab();
        GameObject cloud = CreateCloudPrefab();

        ConfigureWeapons(shockwave, cloud);
        ConfigureScene();

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[WeaponBehaviorSetup] Applied weapon behaviour, effects, inventory and pickups.");
    }

    [MenuItem("Phronesis/Weapon Behaviour/Verify")]
    public static void Verify()
    {
        GameObject shockwave = AssetDatabase.LoadAssetAtPath<GameObject>(ShockwavePath);
        GameObject cloud = AssetDatabase.LoadAssetAtPath<GameObject>(CloudPath);
        Require(shockwave != null && shockwave.GetComponent<Shockwave>() != null, "Shockwave prefab is missing.");
        Require(cloud != null && cloud.GetComponent<AcidCloud>() != null, "Acid cloud prefab is missing.");
        Require(cloud != null && cloud.transform.localScale.x >= 1.5f, "Acid cloud prefab must be large.");
        Require(cloud != null && cloud.GetComponentsInChildren<MeshRenderer>(true).Length >= 2,
            "Acid cloud prefab must have blue-pink layered renderers.");

        WeaponDefinition sword = Weapon("Sword");
        WeaponDefinition hammer = Weapon("Hammer");
        WeaponDefinition frisbee = Weapon("Frisbee");
        WeaponDefinition acid = Weapon("Acid");
        WeaponDefinition scythe = Weapon("Scythe");
        WeaponDefinition knife = Weapon("Knife");

        Require(sword.damage == 2 && sword.shockwavePrefab == shockwave, "Sword damage/shockwave is wrong.");
        Require(knife.damage == 2, "Knife damage must be 2.");
        Require(hammer.animatorTrigger == "HammerStart" && hammer.hammerJump, "Hammer animation/jump is wrong.");
        Require(frisbee.allowBounce && !frisbee.returnToOwner, "Frisbee must bounce and not return.");
        Require(Mathf.Approximately(frisbee.cooldown, 10f) && Mathf.Approximately(frisbee.lifetime, frisbee.cooldown),
            "Frisbee cooldown and lifetime must both be 10 seconds.");
        Require(acid.acidCloudPrefab == cloud && acid.acidCloudCount >= 36, "Acid cloud setup is wrong.");
        Require(frisbee.spinAxis.sqrMagnitude > 0.9f && Mathf.Abs(frisbee.spinAxis.z) > 0.9f,
            "Frisbee must spin around its own normal.");
        Require(Mathf.Abs(scythe.spinAxis.x) > 0.9f, "Scythe must spin around its thin normal.");
        Require(scythe.boomerangDistance >= 20f && scythe.returnToOwner,
            "Scythe must be a far-flying boomerang.");

        UnityEngine.SceneManagement.Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        PlayerInventory inventory = UnityEngine.Object.FindAnyObjectByType<PlayerInventory>();
        Require(inventory != null, "PlayerInventory not found in the scene.");

        SerializedObject inv = new SerializedObject(inventory);
        SerializedProperty starting = inv.FindProperty("startingWeapons");
        Require(starting != null && starting.arraySize == 1 &&
                starting.GetArrayElementAtIndex(0).objectReferenceValue == sword,
            "The starting inventory must contain only the sword.");
        Require(inv.FindProperty("cells").arraySize == 25, "Inventory must have 25 cells.");
        Require(inv.FindProperty("quickSlots").arraySize == 3, "HUD must have 3 quick slots.");
        Require(inv.FindProperty("inventoryQuickSlots").arraySize == 3, "Inventory must have 3 quick slots.");

        // Combat logic must live on PlayerCombat's own host; authored held models
        // stay clean so animations and prefabs do not gain a runtime script.
        int mounts = 0;
        Transform[] transforms = UnityEngine.Object.FindObjectsByType<Transform>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < transforms.Length; i++)
        {
            if (transforms[i] == null || transforms[i].name != "WeaponMount") continue;
            mounts++;
            Require(transforms[i].GetComponentsInChildren<WeaponBehaviour>(true).Length == 0,
                "A held weapon model must not carry WeaponBehaviour.");
        }
        Require(mounts > 0, "No WeaponMount found in the scene.");

        for (int i = 0; i < PickupNames.Length; i++)
        {
            GameObject pickup = GameObject.Find("WeaponPickup_" + PickupNames[i]);
            Require(pickup != null, "Missing pickup: " + PickupNames[i]);
            WeaponPickup component = pickup.GetComponent<WeaponPickup>();
            Require(component != null, "Pickup has no WeaponPickup component: " + PickupNames[i]);
            SerializedObject so = new SerializedObject(component);
            Require(so.FindProperty("weapon").objectReferenceValue == Weapon(PickupNames[i]),
                "Pickup weapon is wrong: " + PickupNames[i]);
            Require(pickup.transform.Find("PickupModel") != null, "Pickup model is missing: " + PickupNames[i]);
        }

        Debug.Log("[WeaponBehaviorSetup] Verify passed: sword-only start, five pickups, all weapon behaviours configured.");
    }

    private static void ConfigureWeapons(GameObject shockwave, GameObject cloud)
    {
        WeaponDefinition sword = Weapon("Sword");
        sword.damage = 2;
        sword.cooldown = 0.4f;
        sword.swingReach = 0.5f;
        sword.shockwavePrefab = shockwave;
        sword.animatorTrigger = "Sword";
        EditorUtility.SetDirty(sword);

        WeaponDefinition hammer = Weapon("Hammer");
        hammer.damage = 2;
        hammer.cooldown = 0.8f;
        hammer.hammerJump = true;
        hammer.hammerJumpVelocity = 8f;
        hammer.maxSlamDamage = 8;
        hammer.slamDamagePerSecond = 10f;
        hammer.animatorTrigger = "HammerStart";
        EditorUtility.SetDirty(hammer);

        WeaponDefinition frisbee = Weapon("Frisbee");
        frisbee.damage = 1;
        frisbee.cooldown = 10f;
        frisbee.lifetime = frisbee.cooldown;
        frisbee.projectileSpeed = 12f;
        frisbee.allowBounce = true;
        frisbee.returnToOwner = false;
        frisbee.spinAxis = new Vector3(0f, 0f, 1f);
        frisbee.animatorTrigger = "Frisbee";
        EditorUtility.SetDirty(frisbee);

        WeaponDefinition acid = Weapon("Acid");
        acid.damage = 1;
        acid.cooldown = 0.9f;
        acid.minThrowSpeed = 5f;
        acid.maxThrowSpeed = 18f;
        acid.maxHoldTime = 1f;
        acid.acidCloudPrefab = cloud;
        acid.acidCloudCount = 36;
        acid.animatorTrigger = "Acid";
        EditorUtility.SetDirty(acid);

        WeaponDefinition scythe = Weapon("Scythe");
        scythe.damage = 2;
        scythe.cooldown = 0.6f;
        scythe.projectileSpeed = 11f;
        scythe.boomerangDistance = 24f;
        scythe.lifetime = 10f;
        scythe.allowBounce = false;
        scythe.returnToOwner = true;
        // Spin around the model's thin normal (local X after the side-view rotation).
        scythe.spinAxis = new Vector3(1f, 0f, 0f);
        scythe.animatorTrigger = "Scythe";
        EditorUtility.SetDirty(scythe);

        WeaponDefinition knife = Weapon("Knife");
        knife.damage = 2;
        knife.cooldown = 0.35f;
        knife.swingDuration = 0.18f;
        knife.animatorTrigger = "Knife";
        EditorUtility.SetDirty(knife);
    }

    private static void ConfigureScene()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        PlayerInventory inventory = UnityEngine.Object.FindAnyObjectByType<PlayerInventory>();
        Require(inventory != null, "PlayerInventory not found in the scene.");
        SerializedObject inv = new SerializedObject(inventory);
        SerializedProperty starting = inv.FindProperty("startingWeapons");
        starting.arraySize = 1;
        starting.GetArrayElementAtIndex(0).objectReferenceValue = Weapon("Sword");
        inv.ApplyModifiedProperties();

        GameObject template = GameObject.Find("WeaponPickup_Frisbee");
        Require(template != null, "WeaponPickup_Frisbee template not found.");
        SetPickup(template, "Frisbee", Vector3.zero);

        GameObject swordPickup = GameObject.Find("WeaponPickup_Sword");
        if (swordPickup != null) UnityEngine.Object.DestroyImmediate(swordPickup);

        Vector3[] offsets =
        {
            new Vector3(1.6f, 0f, 0f),
            new Vector3(3.2f, 0f, 0f),
            new Vector3(-1.6f, 0f, 0f),
            new Vector3(-3.2f, 0f, 0f)
        };
        string[] others = { "Hammer", "Acid", "Scythe", "Knife" };

        for (int i = 0; i < others.Length; i++)
        {
            string name = others[i];
            GameObject pickup = GameObject.Find("WeaponPickup_" + name);
            if (pickup == null) pickup = UnityEngine.Object.Instantiate(template);
            pickup.name = "WeaponPickup_" + name;
            pickup.transform.position = template.transform.position + offsets[i];
            SetPickup(pickup, name, Vector3.zero);
        }

        EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
    }

    private static void SetPickup(GameObject pickup, string weaponName, Vector3 modelOffset)
    {
        WeaponDefinition definition = Weapon(weaponName);
        SerializedObject so = new SerializedObject(pickup.GetComponent<WeaponPickup>());
        so.FindProperty("weapon").objectReferenceValue = definition;
        so.FindProperty("targetQuickSlot").intValue = -1;
        so.FindProperty("objectToDisable").objectReferenceValue = pickup;
        so.ApplyModifiedProperties();

        MeshRenderer primitiveRenderer = pickup.GetComponent<MeshRenderer>();
        if (primitiveRenderer != null) primitiveRenderer.enabled = false;

        Transform existing = pickup.transform.Find("PickupModel");
        if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDir + "/" + weaponName + "Held.prefab");
        Require(prefab != null, "Missing held model prefab for " + weaponName);
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(prefab, pickup.transform);
        model.name = "PickupModel";
        model.transform.localPosition = modelOffset;
        model.transform.localRotation = Quaternion.Euler(0f, 25f, 0f);
        model.transform.localScale = Vector3.one * 2f;
        SetLayerRecursively(model, 0);
    }

    private static GameObject CreateShockwavePrefab()
    {
        Material material = CreateEffectMaterial("ShockwaveMat.mat", new Color(0.35f, 0.9f, 1f, 0.85f));
        GameObject root = AssetDatabase.LoadAssetAtPath<GameObject>(ShockwavePath);
        if (root == null)
        {
            root = GameObject.CreatePrimitive(PrimitiveType.Quad);
            root.name = "Shockwave";
            Collider col = root.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.DestroyImmediate(col);
            root.AddComponent<Shockwave>();
            root = PrefabUtility.SaveAsPrefabAsset(root, ShockwavePath);
        }
        MeshRenderer renderer = root.GetComponent<MeshRenderer>();
        if (renderer == null) renderer = root.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        if (root.GetComponent<Shockwave>() == null) root.AddComponent<Shockwave>();
        EditorUtility.SetDirty(root);
        return root;
    }

    private static GameObject CreateCloudPrefab()
    {
        // Blue-pink layered spheres: dense, glowing acid clouds without a custom shader.
        Material blue = CreateEffectMaterial("AcidCloudMat.mat", new Color(0.05f, 0.72f, 1f, 0.72f));
        Material pink = CreateEffectMaterial("AcidCloudPinkMat.mat", new Color(1f, 0.16f, 0.72f, 0.72f));

        if (AssetDatabase.LoadAssetAtPath<GameObject>(CloudPath) == null)
        {
            GameObject seed = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            seed.name = "AcidCloud";
            Collider seedCollider = seed.GetComponent<Collider>();
            if (seedCollider != null) UnityEngine.Object.DestroyImmediate(seedCollider);
            seed.AddComponent<AcidCloud>();
            PrefabUtility.SaveAsPrefabAsset(seed, CloudPath);
            UnityEngine.Object.DestroyImmediate(seed);
        }

        GameObject root = PrefabUtility.LoadPrefabContents(CloudPath);
        ConfigureCloudRenderer(root.GetComponent<MeshRenderer>(), blue);
        root.transform.localScale = Vector3.one * 1.6f;

        Transform pinkCore = root.transform.Find("PinkCore");
        if (pinkCore == null)
        {
            GameObject child = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            child.name = "PinkCore";
            Collider childCollider = child.GetComponent<Collider>();
            if (childCollider != null) UnityEngine.Object.DestroyImmediate(childCollider);
            child.transform.SetParent(root.transform, false);
            pinkCore = child.transform;
        }
        pinkCore.localPosition = new Vector3(0.12f, 0.08f, 0f);
        pinkCore.localRotation = Quaternion.identity;
        pinkCore.localScale = Vector3.one * 0.85f;
        ConfigureCloudRenderer(pinkCore.GetComponent<MeshRenderer>(), pink);

        AcidCloud cloud = root.GetComponent<AcidCloud>();
        if (cloud == null) cloud = root.AddComponent<AcidCloud>();
        SerializedObject cloudSettings = new SerializedObject(cloud);
        cloudSettings.FindProperty("radius").floatValue = 1.1f;
        cloudSettings.FindProperty("lifetime").floatValue = 5f;
        cloudSettings.FindProperty("tickInterval").floatValue = 1f;
        cloudSettings.FindProperty("damagePerTick").intValue = 1;
        cloudSettings.ApplyModifiedProperties();

        PrefabUtility.SaveAsPrefabAsset(root, CloudPath);
        PrefabUtility.UnloadPrefabContents(root);
        return AssetDatabase.LoadAssetAtPath<GameObject>(CloudPath);
    }

    private static void ConfigureCloudRenderer(MeshRenderer renderer, Material material)
    {
        if (renderer == null) return;
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    private static Material CreateEffectMaterial(string fileName, Color color)
    {
        string path = MaterialDir + "/" + fileName;
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            Require(shader != null, "No suitable unlit shader found.");
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, path);
        }

        material.SetColor("_BaseColor", color);
        material.SetColor("_Color", color);
        material.SetFloat("_Surface", 1f);
        material.SetFloat("_Blend", 0f);
        material.SetFloat("_SrcBlend", 5f);
        material.SetFloat("_DstBlend", 10f);
        material.SetFloat("_ZWrite", 0f);
        material.SetOverrideTag("RenderType", "Transparent");
        material.renderQueue = 3000;
        EditorUtility.SetDirty(material);
        return material;
    }

    private static void SetLayerRecursively(GameObject root, int layer)
    {
        Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < transforms.Length; i++) transforms[i].gameObject.layer = layer;
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = path.Substring(0, path.LastIndexOf('/'));
        string name = path.Substring(path.LastIndexOf('/') + 1);
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, name);
    }

    private static WeaponDefinition Weapon(string name)
    {
        WeaponDefinition definition = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(WeaponDir + "/" + name + ".asset");
        Require(definition != null, "Missing weapon asset: " + name);
        return definition;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[WeaponBehaviorSetup] " + message);
    }
}
#endif
