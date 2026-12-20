#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Repairs the generated assets in the live editor session. It creates valid weapon
/// prefabs and AnimatorController through the Unity API, then rewires GameTestScene.
/// Unity compiled controllers/prefabs are used instead of hand-written YAML.
/// </summary>
[InitializeOnLoad]
public static class PhronesisSceneRepair
{
    private const string Marker = "PhronesisSceneRepair.v3";
    // Generated replacements are disabled: restored original animations/models must
    // not be deleted or rebuilt by this editor helper.
    private const bool GeneratedRepairEnabled = false;
    private const string ModelFolder = "Assets/Data/Models/Generated";
    private const string ControllerPath = "Assets/Anims/PlayerTest/Love.controller";
    private const string WeaponFolder = "Assets/Data/Weapons";
    private const string AnimFolder = "Assets/Anims/PlayerTest";

    private static readonly string[] WeaponNames =
    {
        "Sword", "Hammer", "Frisbee", "Acid", "Scythe", "Knife"
    };

    private static readonly string[] AnimationNames =
    {
        "Idle", "Jump", "Land", "HardLand", "Merge", "Split",
        "Sword", "HammerStart", "HammerAttack", "HammerFalling",
        "Frisbee", "Acid", "Scythe", "Knife"
    };

    static PhronesisSceneRepair()
    {
        if (GeneratedRepairEnabled)
            EditorApplication.delayCall += TryAutoRepair;
    }

    private static void TryAutoRepair()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorApplication.delayCall += TryAutoRepair;
            return;
        }
        if (SessionState.GetBool(Marker, false)) return;
        if (SceneManager.GetActiveScene().name != "GameTestScene") return;

        try
        {
            Repair();
            SessionState.SetBool(Marker, true);
        }
        catch (Exception e)
        {
            SessionState.SetBool(Marker, false);
            Debug.LogException(e);
        }
    }

    [MenuItem("Tools/Phronesis/Repair inventory, animator and models")]
    public static void Repair()
    {
        if (!GeneratedRepairEnabled)
        {
            Debug.LogWarning("[Phronesis] Generated repair is disabled to preserve restored original animations and weapon models.");
            return;
        }

        AssetDatabase.Refresh();

        EnsureFolder("Assets/Data");
        EnsureFolder("Assets/Data/Models");
        EnsureFolder(ModelFolder);

        Material weaponMaterial = GetOrCreateWeaponMaterial();
        Dictionary<string, GameObject> prefabs = new Dictionary<string, GameObject>();

        for (int i = 0; i < WeaponNames.Length; i++)
        {
            string name = WeaponNames[i];
            string path = ModelFolder + "/" + name + ".prefab";
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
                prefab = BuildWeaponPrefab(name, (WeaponKind)i, path, weaponMaterial);
            prefabs[name] = prefab;
        }

        UpdateWeaponDefinitions(prefabs);
        RepairPreviewModels(prefabs);
        RemoveBrokenFbxFiles();
        AnimatorController controller = BuildController();
        WireLiveScene(controller);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Scene scene = SceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        Debug.Log("[Phronesis] Repair complete: prefabs, controller, inventory buttons and preview rig are wired.");
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        string leaf = Path.GetFileName(path);
        if (!AssetDatabase.IsValidFolder(parent))
            EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, leaf);
    }

    private static Material GetOrCreateWeaponMaterial()
    {
        string path = ModelFolder + "/Weapon.mat";
        Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material != null) return material;

        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        material = new Material(shader) { name = "Weapon" };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", new Color(0.82f, 0.86f, 0.95f, 1f));
        if (material.HasProperty("_Color")) material.SetColor("_Color", new Color(0.82f, 0.86f, 0.95f, 1f));
        material.SetFloat("_Metallic", 0.35f);
        material.SetFloat("_Smoothness", 0.55f);
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    private static GameObject BuildWeaponPrefab(string name, WeaponKind kind, string path, Material material)
    {
        GameObject root = new GameObject(name + "_Model");

        switch (kind)
        {
            case WeaponKind.Sword:
                AddPart(root, "Blade", PrimitiveType.Cube, new Vector3(0f, 0.45f, 0f), new Vector3(0.08f, 1f, 0.08f), Quaternion.identity, material);
                AddPart(root, "Guard", PrimitiveType.Cube, new Vector3(0f, -0.05f, 0f), new Vector3(0.36f, 0.07f, 0.1f), Quaternion.identity, material);
                AddPart(root, "Grip", PrimitiveType.Cube, new Vector3(0f, -0.24f, 0f), new Vector3(0.08f, 0.3f, 0.08f), Quaternion.identity, material);
                break;
            case WeaponKind.Hammer:
                AddPart(root, "Handle", PrimitiveType.Cylinder, new Vector3(0f, 0.1f, 0f), new Vector3(0.05f, 0.45f, 0.05f), Quaternion.identity, material);
                AddPart(root, "Head", PrimitiveType.Cube, new Vector3(0f, 0.58f, 0f), new Vector3(0.5f, 0.2f, 0.2f), Quaternion.identity, material);
                break;
            case WeaponKind.Frisbee:
                AddPart(root, "Disc", PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.5f, 0.05f, 0.5f), Quaternion.Euler(90f, 0f, 0f), material);
                break;
            case WeaponKind.Acid:
                AddPart(root, "Bottle", PrimitiveType.Sphere, Vector3.zero, new Vector3(0.24f, 0.3f, 0.24f), Quaternion.identity, material);
                AddPart(root, "Neck", PrimitiveType.Cylinder, new Vector3(0f, 0.3f, 0f), new Vector3(0.08f, 0.12f, 0.08f), Quaternion.identity, material);
                break;
            case WeaponKind.Scythe:
                AddPart(root, "Handle", PrimitiveType.Cylinder, new Vector3(0f, 0.15f, 0f), new Vector3(0.045f, 0.65f, 0.045f), Quaternion.identity, material);
                AddPart(root, "Blade", PrimitiveType.Cube, new Vector3(0.3f, 0.72f, 0f), new Vector3(0.5f, 0.12f, 0.06f), Quaternion.Euler(0f, 0f, -28f), material);
                break;
            case WeaponKind.Knife:
                AddPart(root, "Blade", PrimitiveType.Cube, new Vector3(0f, 0.24f, 0f), new Vector3(0.07f, 0.4f, 0.06f), Quaternion.identity, material);
                AddPart(root, "Grip", PrimitiveType.Cube, new Vector3(0f, -0.12f, 0f), new Vector3(0.09f, 0.22f, 0.09f), Quaternion.identity, material);
                break;
        }

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        return prefab;
    }

    private static void AddPart(GameObject parent, string name, PrimitiveType type,
        Vector3 localPosition, Vector3 localScale, Quaternion localRotation, Material material)
    {
        GameObject part = GameObject.CreatePrimitive(type);
        part.name = name;
        part.transform.SetParent(parent.transform, false);
        part.transform.localPosition = localPosition;
        part.transform.localRotation = localRotation;
        part.transform.localScale = localScale;

        Collider collider = part.GetComponent<Collider>();
        if (collider != null) UnityEngine.Object.DestroyImmediate(collider);

        Renderer renderer = part.GetComponent<Renderer>();
        if (renderer != null) renderer.sharedMaterial = material;
    }

    private static void UpdateWeaponDefinitions(Dictionary<string, GameObject> prefabs)
    {
        for (int i = 0; i < WeaponNames.Length; i++)
        {
            string name = WeaponNames[i];
            WeaponDefinition def = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(WeaponFolder + "/" + name + ".asset");
            if (def == null) continue;

            SerializedObject so = new SerializedObject(def);
            SerializedProperty weapon = so.FindProperty("weaponPrefab");
            SerializedProperty projectile = so.FindProperty("projectilePrefab");
            if (weapon != null) weapon.objectReferenceValue = prefabs[name];
            if (projectile != null)
            {
                bool thrown = name == "Frisbee" || name == "Acid" || name == "Scythe";
                projectile.objectReferenceValue = thrown ? prefabs[name] : null;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(def);
        }
    }

    private static void RepairPreviewModels(Dictionary<string, GameObject> prefabs)
    {
        GameObject rigObject = GameObject.Find("WeaponPreviewRig");
        if (rigObject == null) return;

        for (int i = rigObject.transform.childCount - 1; i >= 0; i--)
        {
            Transform child = rigObject.transform.GetChild(i);
            GameObject prefab;
            if (!prefabs.TryGetValue(child.name, out prefab) || prefab == null) continue;

            MeshFilter oldFilter = child.GetComponent<MeshFilter>();
            if (oldFilter != null) UnityEngine.Object.DestroyImmediate(oldFilter);
            MeshRenderer oldRenderer = child.GetComponent<MeshRenderer>();
            if (oldRenderer != null) UnityEngine.Object.DestroyImmediate(oldRenderer);

            for (int c = child.childCount - 1; c >= 0; c--)
                UnityEngine.Object.DestroyImmediate(child.GetChild(c).gameObject);

            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, child);
            instance.name = "RenderModel";
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;
            SetLayerRecursive(instance, 31);
            child.gameObject.layer = 31;
        }
    }

    private static void SetLayerRecursive(GameObject go, int layer)
    {
        go.layer = layer;
        for (int i = 0; i < go.transform.childCount; i++)
            SetLayerRecursive(go.transform.GetChild(i).gameObject, layer);
    }

    private static void RemoveBrokenFbxFiles()
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        for (int i = 0; i < WeaponNames.Length; i++)
        {
            string path = "Assets/Models/" + WeaponNames[i] + ".fbx";
            if (File.Exists(Path.Combine(projectRoot, path)))
                AssetDatabase.DeleteAsset(path);
        }
    }

    private static AnimatorController BuildController()
    {
        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (controller != null)
            AssetDatabase.DeleteAsset(ControllerPath);

        controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        AddParameter(controller, "Grounded", AnimatorControllerParameterType.Bool);
        AddParameter(controller, "Speed", AnimatorControllerParameterType.Float);
        AddParameter(controller, "Crouch", AnimatorControllerParameterType.Bool);
        AddParameter(controller, "Dash", AnimatorControllerParameterType.Bool);
        AddParameter(controller, "VerticalSpeed", AnimatorControllerParameterType.Float);

        string[] triggers =
        {
            "Jump", "Land", "HardLand", "Merge", "Split", "Sword",
            "HammerStart", "HammerAttack", "HammerFalling", "Frisbee", "Acid", "Scythe", "Knife"
        };
        for (int i = 0; i < triggers.Length; i++)
            AddParameter(controller, triggers[i], AnimatorControllerParameterType.Trigger);

        AnimatorStateMachine machine = controller.layers[0].stateMachine;
        ChildAnimatorState[] oldStates = machine.states;
        for (int i = 0; i < oldStates.Length; i++)
            machine.RemoveState(oldStates[i].state);

        Dictionary<string, AnimatorState> states = new Dictionary<string, AnimatorState>();
        for (int i = 0; i < AnimationNames.Length; i++)
        {
            string name = AnimationNames[i];
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimFolder + "/" + name + ".anim");
            AnimatorState state = machine.AddState(name, new Vector3(280f, 60f - i * 90f, 0f));
            state.motion = clip;
            states[name] = state;
        }

        machine.defaultState = states["Idle"];

        AddAnyState(machine, states["Jump"], "Jump");
        AddAnyState(machine, states["Land"], "Land");
        AddAnyState(machine, states["HardLand"], "HardLand");
        AddAnyState(machine, states["Merge"], "Merge");
        AddAnyState(machine, states["Split"], "Split");
        AddAnyState(machine, states["Sword"], "Sword");
        AddAnyState(machine, states["Frisbee"], "Frisbee");
        AddAnyState(machine, states["Acid"], "Acid");
        AddAnyState(machine, states["Scythe"], "Scythe");
        AddAnyState(machine, states["Knife"], "Knife");

        // Hammer starts from a single gameplay trigger, then follows an exit-time chain.
        AddAnyState(machine, states["HammerStart"], "HammerAttack");
        AddExitTransition(states["HammerStart"], states["HammerAttack"]);
        AddExitTransition(states["HammerAttack"], states["HammerFalling"]);

        string[] returners =
        {
            "Jump", "Land", "HardLand", "Merge", "Split", "Sword",
            "HammerFalling", "Frisbee", "Acid", "Scythe", "Knife"
        };
        for (int i = 0; i < returners.Length; i++)
            AddExitTransition(states[returners[i]], states["Idle"]);

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        return controller;
    }

    private static void AddParameter(AnimatorController controller, string name, AnimatorControllerParameterType type)
    {
        for (int i = 0; i < controller.parameters.Length; i++)
            if (controller.parameters[i].name == name) return;
        controller.AddParameter(name, type);
    }

    private static void AddAnyState(AnimatorStateMachine machine, AnimatorState target, string trigger)
    {
        AnimatorStateTransition transition = machine.AddAnyStateTransition(target);
        transition.hasExitTime = false;
        transition.duration = 0.05f;
        transition.canTransitionToSelf = false;
        transition.AddCondition(AnimatorConditionMode.If, 0f, trigger);
    }

    private static void AddExitTransition(AnimatorState from, AnimatorState to)
    {
        AnimatorStateTransition transition = from.AddTransition(to);
        transition.hasExitTime = true;
        transition.exitTime = 0.95f;
        transition.duration = 0.05f;
    }

    private static void WireLiveScene(AnimatorController controller)
    {
        Canvas canvas = UnityEngine.Object.FindFirstObjectByType<Canvas>();
        if (canvas != null && canvas.transform.localScale.sqrMagnitude < 0.01f)
        {
            canvas.transform.localScale = Vector3.one;
            EditorUtility.SetDirty(canvas.transform);
        }

        GameObject player = GameObject.Find("Player");
        GameObject love = GameObject.Find("Love");
        if (love != null && controller != null)
        {
            Animator animator = love.GetComponent<Animator>();
            if (animator == null) animator = love.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.enabled = true;
            EditorUtility.SetDirty(animator);
        }

        if (player == null) return;
        PlayerInventory inventory = player.GetComponent<PlayerInventory>();
        if (inventory == null) return;

        SerializedObject so = new SerializedObject(inventory);
        SetObject(so, "inventoryPanel", GameObject.Find("InventoryPanel"));
        SetObject(so, "weaponsSection", GameObject.Find("WeaponsSection"));
        SetObject(so, "previewRig", UnityEngine.Object.FindFirstObjectByType<WeaponPreviewRig>());
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(inventory);

        GameObject panel = GameObject.Find("InventoryPanel");
        if (panel != null) panel.SetActive(false);
        GameObject section = GameObject.Find("WeaponsSection");
        if (section != null) section.SetActive(true);

        for (int i = 0; i < WeaponNames.Length; i++)
        {
            GameObject cell = GameObject.Find("Cell_" + i);
            if (cell == null) continue;
            Button button = cell.GetComponent<Button>();
            if (button == null) button = cell.AddComponent<Button>();

            for (int e = button.onClick.GetPersistentEventCount() - 1; e >= 0; e--)
                UnityEventTools.RemovePersistentListener(button.onClick, e);
            button.onClick.RemoveAllListeners();

            UnityEventTools.AddIntPersistentListener(
                button.onClick, inventory.AssignCellToActiveQuickSlot, i);
            EditorUtility.SetDirty(button);
        }
    }

    private static void SetObject(SerializedObject so, string propertyName, UnityEngine.Object value)
    {
        if (value == null) return;
        SerializedProperty property = so.FindProperty(propertyName);
        if (property != null) property.objectReferenceValue = value;
    }
}
#endif
