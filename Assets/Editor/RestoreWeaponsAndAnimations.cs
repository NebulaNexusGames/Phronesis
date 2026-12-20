#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// One-shot repair helper: points every weapon asset, the preview rig and the
/// in-character mount at the original FBX models recovered from the Desktop.
/// It never deletes the imported FBXs or any gameplay script.
/// </summary>
internal static class RestoreWeaponsAndAnimations
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string ModelDir = "Assets/Models";
    private const string PrefabDir = "Assets/Data/Models/Real";
    private const string WeaponDir = "Assets/Data/Weapons";

    private static readonly string[] Names = { "Sword", "Hammer", "Frisbee", "Acid", "Scythe", "Knife" };

    private static float ScaleFor(string name)
    {
        switch (name)
        {
            case "Sword": return 0.0006f;
            case "Hammer": return 0.0008f;
            case "Frisbee": return 0.0003f;
            case "Acid": return 0.002f;
            case "Scythe": return 0.0008f;
            case "Knife": return 0.001f;
            default: return 0.001f;
        }
    }

    private static Quaternion ProjectileRotation(string name)
    {
        // The imported FBXs are Z-up: long weapons point along +Y. Turning them
        // into a flight model aligns that axis with the direction of travel.
        if (name == "Frisbee") return Quaternion.Euler(0f, 90f, 0f);
        if (name == "Acid" || name == "Scythe") return Quaternion.Euler(90f, 0f, 0f);
        return Quaternion.identity;
    }

    private static void SetLayerRecursively(GameObject root, int layer)
    {
        Transform[] transforms = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < transforms.Length; i++) transforms[i].gameObject.layer = layer;
    }

    private static GameObject BuildPrefab(string name, bool projectile)
    {
        string suffix = projectile ? "Projectile" : "Held";
        string path = PrefabDir + "/" + name + suffix + ".prefab";
        GameObject source = AssetDatabase.LoadAssetAtPath<GameObject>(ModelDir + "/" + name + ".fbx");
        if (source == null) throw new InvalidOperationException("Missing source model: " + name);

        GameObject root = new GameObject(name + suffix);
        GameObject model = UnityEngine.Object.Instantiate(source, root.transform);
        model.name = name + "Model";
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = projectile ? ProjectileRotation(name) : Quaternion.identity;
        model.transform.localScale = Vector3.one * ScaleFor(name);
        SetLayerRecursively(root, 0);

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        UnityEngine.Object.DestroyImmediate(root);
        if (prefab == null) throw new InvalidOperationException("Could not save prefab: " + path);
        return prefab;
    }

    private static void ClearChildren(Transform parent)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
            UnityEngine.Object.DestroyImmediate(parent.GetChild(i).gameObject);
    }

    private static Transform FindChildByName(Transform root, string name)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++) if (all[i].name == name) return all[i];
        return null;
    }

    private static object GetPreviewEntry(IList entries, int index, string propertyName)
    {
        object entry = entries[index];
        if (entry == null) return null;
        PropertyInfo property = entry.GetType().GetProperty(propertyName,
            BindingFlags.Public | BindingFlags.Instance);
        return property == null ? null : property.GetValue(entry, null);
    }

    public static void BuildController()
    {
        const string controllerPath = "Assets/Anims/PlayerTest/Love.controller";
        AssetDatabase.DeleteAsset(controllerPath);
        AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(controllerPath);

        string[] bools = { "Grounded", "Crouch", "Dash" };
        string[] floats = { "Speed", "VerticalSpeed" };
        string[] triggers =
        {
            "Jump", "Land", "HardLand", "Merge", "Split",
            "Sword", "HammerStart", "HammerAttack", "HammerFalling",
            "Frisbee", "Acid", "Scythe", "Knife"
        };
        for (int i = 0; i < bools.Length; i++)
            controller.AddParameter(bools[i], AnimatorControllerParameterType.Bool);
        for (int i = 0; i < floats.Length; i++)
            controller.AddParameter(floats[i], AnimatorControllerParameterType.Float);
        for (int i = 0; i < triggers.Length; i++)
            controller.AddParameter(triggers[i], AnimatorControllerParameterType.Trigger);

        string[] clipNames =
        {
            "Idle", "Jump", "Land", "HardLand", "Merge", "Split",
            "Sword", "HammerStart", "HammerAttack", "HammerFalling",
            "Frisbee", "Acid", "Scythe", "Knife"
        };
        var states = new AnimatorState[clipNames.Length];
        AnimatorStateMachine machine = controller.layers[0].stateMachine;
        for (int i = 0; i < clipNames.Length; i++)
        {
            AnimatorState state = machine.AddState(clipNames[i]);
            state.motion = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                "Assets/Anims/PlayerTest/" + clipNames[i] + ".anim");
            states[i] = state;
        }

        // Trigger-driven states can be entered from anywhere; the hammer chain
        // advances through its own timed transitions.
        for (int i = 1; i < states.Length; i++)
        {
            if (clipNames[i] == "HammerAttack" || clipNames[i] == "HammerFalling") continue;
            AnimatorStateTransition transition = machine.AddAnyStateTransition(states[i]);
            transition.hasExitTime = false;
            transition.duration = 0.05f;
            transition.hasFixedDuration = true;
            transition.canTransitionToSelf = false;
            transition.AddCondition(AnimatorConditionMode.If, 0f, clipNames[i]);
        }

        AddTimedReturn(states[1], states[0], 1f);
        AddTimedReturn(states[2], states[0], 0.25f);
        AddTimedReturn(states[3], states[0], 0.35f);
        AddTimedReturn(states[4], states[0], 0.8f);
        AddTimedReturn(states[5], states[0], 0.8f);
        AddTimedReturn(states[7], states[8], 0.18f);
        AddTimedReturn(states[8], states[9], 0.22f);
        AddTimedReturn(states[9], states[0], 0.2f);
        AddTimedReturn(states[6], states[0], 0.25f);
        AddTimedReturn(states[10], states[0], 0.3f);
        AddTimedReturn(states[11], states[0], 0.3f);
        AddTimedReturn(states[12], states[0], 0.35f);
        AddTimedReturn(states[13], states[0], 0.2f);

        machine.defaultState = states[0];
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[RestoreWeaponsAndAnimations] Built controller with " + states.Length + " states.");
    }

    private static void AddTimedReturn(AnimatorState from, AnimatorState to, float exitTime)
    {
        AnimatorStateTransition transition = from.AddTransition(to);
        transition.hasExitTime = true;
        transition.exitTime = Mathf.Clamp01(exitTime);
        transition.duration = 0.05f;
        transition.hasFixedDuration = true;
        transition.canTransitionToSelf = false;
    }

    public static void Verify()
    {
        const string controllerPath = "Assets/Anims/PlayerTest/Love.controller";
        RuntimeAnimatorController runtime =
            AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(controllerPath);
        Debug.Log("[Verify] controller loaded=" + (runtime != null) + " path=" + controllerPath);

        AnimatorController controller = runtime as AnimatorController;
        if (controller != null)
        {
            string[] parameters = new string[controller.parameters.Length];
            for (int i = 0; i < parameters.Length; i++) parameters[i] = controller.parameters[i].name;
            Debug.Log("[Verify] controller parameters=" + string.Join(", ", parameters));

            AnimatorStateMachine machine = controller.layers[0].stateMachine;
            string[] states = new string[machine.states.Length];
            for (int i = 0; i < machine.states.Length; i++)
            {
                AnimatorState state = machine.states[i].state;
                Motion motion = state.motion;
                states[i] = state.name + "->" + (motion == null ? "MISSING" : motion.name);
            }
            Debug.Log("[Verify] controller states=" + string.Join(", ", states));
        }

        string[] clipNames =
        {
            "Idle", "Jump", "Land", "HardLand", "Merge", "Split",
            "Sword", "HammerStart", "HammerAttack", "HammerFalling",
            "Frisbee", "Acid", "Scythe", "Knife"
        };
        for (int i = 0; i < clipNames.Length; i++)
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                "Assets/Anims/PlayerTest/" + clipNames[i] + ".anim");
            string paths = "none";
            if (clip != null)
            {
                EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
                bool hasModel = false;
                bool hasPivot = false;
                for (int b = 0; b < bindings.Length; b++)
                {
                    if (bindings[b].path == "Model") hasModel = true;
                    if (bindings[b].path == "Model/AttackPivot") hasPivot = true;
                }
                if (hasModel && hasPivot) paths = "Model, Model/AttackPivot";
                else if (hasModel) paths = "Model";
                else if (hasPivot) paths = "Model/AttackPivot";
                else if (bindings.Length > 0) paths = bindings[0].path;
            }
            Debug.Log("[Verify] clip " + clipNames[i] + " loaded=" + (clip != null) + " path=" + paths);
        }

        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject love = GameObject.Find("Love");
        Transform mount = love == null ? null : FindChildByName(love.transform, "WeaponMount");
        Debug.Log("[Verify] Love found=" + (love != null) + " mount found=" + (mount != null));
        if (mount != null)
        {
            for (int i = 0; i < mount.childCount; i++)
            {
                Transform child = mount.GetChild(i);
                Debug.Log("[Verify] mount child " + i + " name=" + child.name +
                          " active=" + child.gameObject.activeSelf + " layer=" + child.gameObject.layer +
                          " children=" + child.childCount);
            }
        }

        Animator[] animators = UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsInactive.Exclude);
        for (int i = 0; i < animators.Length; i++)
        {
            RuntimeAnimatorController assigned = animators[i].runtimeAnimatorController;
            string path = assigned == null ? "MISSING" : AssetDatabase.GetAssetPath(assigned);
            Debug.Log("[Verify] animator " + animators[i].gameObject.name + " controller=" + path);
        }

        for (int i = 0; i < Names.Length; i++)
        {
            WeaponDefinition def = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
                WeaponDir + "/" + Names[i] + ".asset");
            Debug.Log("[Verify] weapon " + Names[i] + " held=" +
                      (def != null && def.weaponPrefab != null ? def.weaponPrefab.name : "MISSING") +
                      " flight=" + (def != null && def.projectilePrefab != null ? def.projectilePrefab.name : "none"));
        }

        WeaponPreviewRig rig = UnityEngine.Object.FindAnyObjectByType<WeaponPreviewRig>();
        if (rig != null)
        {
            FieldInfo entriesField = typeof(WeaponPreviewRig).GetField("entries",
                BindingFlags.NonPublic | BindingFlags.Instance);
            IList entries = entriesField == null ? null : entriesField.GetValue(rig) as IList;
            Debug.Log("[Verify] preview rig entries=" + (entries == null ? -1 : entries.Count));
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    WeaponDefinition weapon = GetPreviewEntry(entries, i, "Weapon") as WeaponDefinition;
                    Transform model = GetPreviewEntry(entries, i, "Model") as Transform;
                    string firstChild = model != null && model.childCount > 0 ? model.GetChild(0).name : "MISSING";
                    string layer = model != null && model.childCount > 0
                        ? model.GetChild(0).gameObject.layer.ToString() : "?";
                    Debug.Log("[Verify] preview " + i + " weapon=" +
                              (weapon == null ? "MISSING" : weapon.weaponName) +
                              " firstChild=" + firstChild + " layer=" + layer);
                }
            }

            FieldInfo cameraField = typeof(WeaponPreviewRig).GetField("previewCamera",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo textureField = typeof(WeaponPreviewRig).GetField("renderTexture",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Camera previewCamera = cameraField == null ? null : cameraField.GetValue(rig) as Camera;
            RenderTexture texture = textureField == null ? null : textureField.GetValue(rig) as RenderTexture;
            Debug.Log("[Verify] preview camera=" + (previewCamera == null ? "MISSING" : previewCamera.name) +
                      " culling=" + (previewCamera == null ? "?" : previewCamera.cullingMask.ToString()) +
                      " texture=" + (texture == null ? "MISSING" : texture.name));
        }

        Camera main = Camera.main;
        Debug.Log("[Verify] main camera=" + (main == null ? "MISSING" : main.name) +
                  " culling=" + (main == null ? "?" : main.cullingMask.ToString()));
        Debug.Log("[Verify] done scene=" + scene.path);
    }

    public static void Run()
    {
        Directory.CreateDirectory(Path.Combine(Application.dataPath, "Data/Models/Real"));

        var held = new GameObject[Names.Length];
        var projectiles = new GameObject[Names.Length];
        for (int i = 0; i < Names.Length; i++)
        {
            held[i] = BuildPrefab(Names[i], false);
            projectiles[i] = BuildPrefab(Names[i], true);
        }
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        // Bind all six ScriptableObjects to the real held/flight prefabs.
        for (int i = 0; i < Names.Length; i++)
        {
            WeaponDefinition def = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
                WeaponDir + "/" + Names[i] + ".asset");
            if (def == null) continue;

            SerializedObject so = new SerializedObject(def);
            so.FindProperty("weaponPrefab").objectReferenceValue = held[i];
            so.FindProperty("projectilePrefab").objectReferenceValue =
                (Names[i] == "Frisbee" || Names[i] == "Acid" || Names[i] == "Scythe")
                    ? projectiles[i] : null;
            so.FindProperty("localPosition").vector3Value = new Vector3(0.35f, 0f, 0f);
            so.FindProperty("localEulerAngles").vector3Value = Vector3.zero;
            so.FindProperty("localScale").vector3Value = Vector3.one;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
        AssetDatabase.SaveAssets();

        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        // Restore the physical weapon models to Love's mount. They stay inactive
        // until PlayerCombat equips one; no primitive placeholders are used.
        Transform mount = null;
        GameObject love = GameObject.Find("Love");
        if (love != null) mount = FindChildByName(love.transform, "WeaponMount");
        if (mount == null) throw new InvalidOperationException("WeaponMount not found under Love.");
        ClearChildren(mount);
        for (int i = 0; i < Names.Length; i++)
        {
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(held[i], mount);
            instance.name = Names[i];
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;
            SetLayerRecursively(instance, 0);
            instance.SetActive(false);
        }

        // Preview rig renders the same real models on the dedicated UI layer.
        WeaponPreviewRig rig = UnityEngine.Object.FindAnyObjectByType<WeaponPreviewRig>();
        if (rig != null)
        {
            FieldInfo entriesField = typeof(WeaponPreviewRig).GetField("entries",
                BindingFlags.NonPublic | BindingFlags.Instance);
            IList entries = entriesField == null ? null : entriesField.GetValue(rig) as IList;
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    Transform model = GetPreviewEntry(entries, i, "Model") as Transform;
                    if (model == null) continue;
                    ClearChildren(model);
                    GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(held[i], model);
                    instance.name = Names[i] + " Preview";
                    instance.transform.localPosition = Vector3.zero;
                    instance.transform.localRotation = Quaternion.identity;
                    instance.transform.localScale = Vector3.one;
                    SetLayerRecursively(instance, 31);
                }
            }
            EditorUtility.SetDirty(rig);
        }

        // Bind the Animator to the restored original controller GUID.
        RuntimeAnimatorController controller =
            AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>("Assets/Anims/PlayerTest/Love.controller");
        Animator[] animators = UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsInactive.Exclude);
        for (int i = 0; i < animators.Length; i++)
        {
            if (controller != null) animators[i].runtimeAnimatorController = controller;
            EditorUtility.SetDirty(animators[i]);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[RestoreWeaponsAndAnimations] Restored original weapon models and controller bindings.");
    }
}
#endif
