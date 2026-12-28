#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Wires the already-authored Shield clips into Love's controller and adds the
/// runtime RMB shield component. Clip curves are preserved; only their loop
/// settings and the controller transitions are configured here.
/// </summary>
internal static class ShieldAbilitySetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string ControllerPath = "Assets/Anims/Player/Love.controller";
    private const string AnimDir = "Assets/Anims/Player/";

    private static readonly string[] ClipNames =
    {
        "ShieldStart", "ShieldHold", "ShieldEnd", "ShieldParry", "ShieldPerfectParry"
    };

    [MenuItem("Phronesis/Combat/Apply Shield Ability")]
    public static void Apply()
    {
        AnimatorController controller = LoadController();
        RemoveObsoleteShieldTransition();
        AnimatorControllerLayer layer = controller.layers[0];
        AnimatorStateMachine machine = layer.stateMachine;

        EnsureParameters(controller);
        AnimatorState idle = FindState(machine, "Idle");
        Require(idle != null, "Love controller has no Idle state.");

        AnimatorState[] states = new AnimatorState[ClipNames.Length];
        for (int i = 0; i < ClipNames.Length; i++)
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimDir + ClipNames[i] + ".anim");
            Require(clip != null, "Missing shield clip: " + ClipNames[i]);

            states[i] = FindState(machine, ClipNames[i]);
            if (states[i] == null)
                states[i] = machine.AddState(ClipNames[i], new Vector3(420f, 120f + i * 70f, 0f));
            states[i].motion = clip;
            states[i].writeDefaultValues = true;

            // Only the held pose is cyclic. Start/end/parry are one-shots and
            // must reach the exit-time transitions instead of looping forever.
            AnimationClipSettings clipSettings = AnimationUtility.GetAnimationClipSettings(clip);
            clipSettings.loopTime = ClipNames[i] == "ShieldHold";
            AnimationUtility.SetAnimationClipSettings(clip, clipSettings);
            EditorUtility.SetDirty(clip);
            EditorUtility.SetDirty(states[i]);
        }

        AnimatorState shieldState = states[1];
        RemoveAnyStateTrigger(machine, shieldState, "Shield");
        string[] triggerNames = { "ShieldStart", "ShieldEnd", "ShieldParry", "ShieldPerfectParry" };
        for (int i = 0; i < triggerNames.Length; i++)
        {
            AnimatorState target = FindState(machine, triggerNames[i]);
            EnsureAnyStateTrigger(machine, target, triggerNames[i]);
        }
        ConfigureShieldTransitions(machine, states);

        EnsureExitTransition(states[0], shieldState, "ShieldHeld", 0.9f, true);
        // Let ShieldEnd finish its authored lowering/visibility curve before
        // blending to Idle, which also hides the shield.
        EnsureExitTransition(states[2], idle, null, 1f);
        EnsureExitTransition(states[3], shieldState, "ShieldHeld", 0.8f, true);
        EnsureExitTransition(states[3], idle, "ShieldHeld", 0.8f, false);
        EnsureExitTransition(states[4], shieldState, "ShieldHeld", 0.8f, true);
        EnsureExitTransition(states[4], idle, "ShieldHeld", 0.8f, false);

        EditorUtility.SetDirty(machine);
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();

        EnsureParryStarImporter();
        WireSceneComponent();
        Debug.Log("[ShieldAbilitySetup] Shield clips, controller transitions and RMB ability wired.");
    }

    [MenuItem("Phronesis/Combat/Verify Shield Ability")]
    public static void Verify()
    {
        AnimatorController controller = LoadController();
        Require(controller.layers.Length > 0, "Love controller has no layers.");
        AnimatorStateMachine machine = controller.layers[0].stateMachine;

        RequireObsoleteTransitionGone();
        Require(HasParam(controller, "ShieldHeld", AnimatorControllerParameterType.Bool),
            "Missing ShieldHeld bool parameter.");
        Require(HasParam(controller, "ShieldAnimating", AnimatorControllerParameterType.Bool),
            "Missing ShieldAnimating guard parameter.");
        string[] triggers = { "ShieldStart", "ShieldEnd", "ShieldParry", "ShieldPerfectParry" };
        for (int i = 0; i < triggers.Length; i++)
            Require(HasParam(controller, triggers[i], AnimatorControllerParameterType.Trigger),
                "Missing shield trigger parameter: " + triggers[i]);

        for (int i = 0; i < ClipNames.Length; i++)
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimDir + ClipNames[i] + ".anim");
            Require(clip != null, "Missing shield clip: " + ClipNames[i]);

            AnimatorState state = FindState(machine, ClipNames[i]);
            Require(state != null, "Love controller has no shield state: " + ClipNames[i]);
            Require(state.motion == clip, "Shield state uses the wrong clip: " + ClipNames[i]);
            bool shouldLoop = ClipNames[i] == "ShieldHold";
            Require(AnimationUtility.GetAnimationClipSettings(clip).loopTime == shouldLoop,
                "Shield clip has the wrong loop setting: " + ClipNames[i]);
        }

        for (int i = 0; i < triggers.Length; i++)
        {
            AnimatorState state = FindState(machine, triggers[i]);
            Require(state != null, "Love controller has no shield state: " + triggers[i]);
            Require(HasAnyStateTrigger(machine, state, triggers[i]),
                "Missing AnyState trigger transition to: " + triggers[i]);
        }

        AnimatorStateTransition[] anyState = machine.anyStateTransitions;
        for (int i = 0; i < anyState.Length; i++)
        {
            bool isShield = false;
            string shieldName = null;
            for (int j = 0; j < triggers.Length; j++)
            {
                AnimatorState target = FindState(machine, triggers[j]);
                if (anyState[i].destinationState == target &&
                    HasCondition(anyState[i], triggers[j], AnimatorConditionMode.If))
                {
                    isShield = true;
                    shieldName = triggers[j];
                    break;
                }
            }
            if (isShield)
            {
                Require(!anyState[i].canTransitionToSelf,
                    "Shield AnyState transition repeatedly restarts its own clip: " + shieldName);
            }
            else
            {
                Require(HasCondition(anyState[i], "ShieldAnimating", AnimatorConditionMode.IfNot),
                    "Ordinary AnyState transition can interrupt a shield clip.");
            }
        }

        Require(typeof(DummyProjectile).GetField("parryType") != null,
            "DummyProjectile has no parryType field.");
        Require(typeof(WeaponProjectile).GetField("parryType") != null,
            "WeaponProjectile has no parryType field.");
        Require(typeof(AcidCloud).GetField("parryType") != null,
            "AcidCloud has no parryType field.");
        Require(typeof(Shockwave).GetField("parryType") != null,
            "Shockwave has no parryType field.");
        Require(typeof(CrystalFrog).GetField("tongueParryType") != null,
            "CrystalFrog has no tongueParryType field.");
        Require(typeof(DummyProjectile).GetMethod("RandomizeParryType") != null,
            "Red dummy projectile cannot randomize its parry type.");

        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        PlayerHealth health = UnityEngine.Object.FindAnyObjectByType<PlayerHealth>(FindObjectsInactive.Include);
        Require(health != null, "No PlayerHealth in the test scene.");

        PlayerShield shield = health.GetComponent<PlayerShield>();
        Require(shield != null, "PlayerShield is missing from the player.");
        SerializedObject so = new SerializedObject(shield);
        Require(so.FindProperty("animator").objectReferenceValue != null, "Shield animator is not assigned.");
        Require(so.FindProperty("body").objectReferenceValue != null, "Shield body is not assigned.");
        Require(so.FindProperty("health").objectReferenceValue != null, "Shield health is not assigned.");
        Require(so.FindProperty("shieldVisual").objectReferenceValue != null,
            "Shield visual model is not assigned.");
        Require(so.FindProperty("heldParameter").stringValue == "ShieldHeld", "Wrong shield bool parameter.");
        Require(so.FindProperty("perfectParryTrigger").stringValue == "ShieldPerfectParry",
            "Wrong perfect parry trigger.");
        Require(so.FindProperty("parryWindow").floatValue <= 0.5f,
            "Normal parry window is too generous; it no longer needs timing.");
        Require(so.FindProperty("parryReach").floatValue > 0f,
            "Shield has no press reach, so a held RMB could parry across the map.");
        Require(ParryableProjectile.PerfectParryWindow <= 0.35f,
            "Perfect parry window is too generous.");

        Debug.Log("[ShieldAbilitySetup] Verify passed: shield ability and all parry metadata are wired.");
    }

    private static AnimatorController LoadController()
    {
        AnimatorController controller =
            AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        Require(controller != null, "Missing Love controller: " + ControllerPath);
        return controller;
    }

    private static AnimatorStateTransition[] ObsoleteTransitions()
    {
        UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(ControllerPath);
        List<AnimatorStateTransition> obsolete = new List<AnimatorStateTransition>();
        for (int i = 0; i < assets.Length; i++)
        {
            AnimatorStateTransition transition = assets[i] as AnimatorStateTransition;
            if (transition == null) continue;

            AnimatorCondition[] conditions = transition.conditions;
            for (int j = 0; j < conditions.Length; j++)
            {
                if (conditions[j].parameter == "Shield")
                {
                    obsolete.Add(transition);
                    break;
                }
            }
        }
        return obsolete.ToArray();
    }

    private static void RemoveObsoleteShieldTransition()
    {
        AnimatorStateTransition[] obsolete = ObsoleteTransitions();
        for (int i = 0; i < obsolete.Length; i++)
            UnityEngine.Object.DestroyImmediate(obsolete[i], true);
    }

    private static void RequireObsoleteTransitionGone()
    {
        Require(ObsoleteTransitions().Length == 0,
            "Love controller still has an obsolete Shield trigger transition.");
    }

    private static void EnsureParameters(AnimatorController controller)
    {
        if (!HasParam(controller, "ShieldHeld", AnimatorControllerParameterType.Bool))
            controller.AddParameter("ShieldHeld", AnimatorControllerParameterType.Bool);
        if (!HasParam(controller, "ShieldAnimating", AnimatorControllerParameterType.Bool))
            controller.AddParameter("ShieldAnimating", AnimatorControllerParameterType.Bool);

        string[] triggers = { "ShieldStart", "ShieldEnd", "ShieldParry", "ShieldPerfectParry" };
        for (int i = 0; i < triggers.Length; i++)
        {
            if (!HasParam(controller, triggers[i], AnimatorControllerParameterType.Trigger))
                controller.AddParameter(triggers[i], AnimatorControllerParameterType.Trigger);
        }
    }

    private static bool HasParam(AnimatorController controller, string name,
        AnimatorControllerParameterType type)
    {
        return controller.parameters.Any(p => p != null && p.name == name && p.type == type);
    }

    private static AnimatorState FindState(AnimatorStateMachine machine, string name)
    {
        ChildAnimatorState[] states = machine.states;
        for (int i = 0; i < states.Length; i++)
        {
            if (states[i].state != null && states[i].state.name == name) return states[i].state;
        }
        return null;
    }

    private static void EnsureAnyStateTrigger(AnimatorStateMachine machine, AnimatorState target, string trigger)
    {
        AnimatorStateTransition[] transitions = machine.anyStateTransitions;
        AnimatorStateTransition transition = null;
        for (int i = 0; i < transitions.Length; i++)
        {
            if (transitions[i].destinationState == target &&
                HasCondition(transitions[i], trigger, AnimatorConditionMode.If))
            {
                transition = transitions[i];
                break;
            }
        }

        if (transition == null)
        {
            transition = machine.AddAnyStateTransition(target);
            transition.AddCondition(AnimatorConditionMode.If, 0f, trigger);
        }
        transition.hasExitTime = false;
        transition.duration = 0.05f;
        // A trigger is consumed by the transition. Allowing AnyState to re-enter
        // the destination while that trigger is still pending can restart the
        // same clip every frame and leave it visibly stuck on its first frame.
        // PlayerShield explicitly resets and re-issues triggers for a new action.
        transition.canTransitionToSelf = false;
    }

    private static int ShieldPriority(AnimatorState target, AnimatorState[] states)
    {
        if (target == states[4]) return 0; // perfect parry
        if (target == states[3]) return 1; // normal parry
        if (target == states[2]) return 2; // release
        if (target == states[0]) return 3; // raise
        return -1;
    }

    private static void ConfigureShieldTransitions(AnimatorStateMachine machine, AnimatorState[] states)
    {
        AnimatorStateTransition[] source = machine.anyStateTransitions;
        List<AnimatorStateTransition> shield = new List<AnimatorStateTransition>();
        List<AnimatorStateTransition> ordinary = new List<AnimatorStateTransition>();
        for (int i = 0; i < source.Length; i++)
        {
            if (ShieldPriority(source[i].destinationState, states) >= 0)
            {
                shield.Add(source[i]);
                continue;
            }

            // These transitions share Love's controller with the shield. They
            // remain available during normal play, but cannot cut a shield clip.
            EnsureCondition(source[i], "ShieldAnimating", AnimatorConditionMode.IfNot);
            ordinary.Add(source[i]);
        }
        shield.Sort((a, b) => ShieldPriority(a.destinationState, states).CompareTo(
            ShieldPriority(b.destinationState, states)));

        List<AnimatorStateTransition> ordered = new List<AnimatorStateTransition>(source.Length);
        ordered.AddRange(shield);
        ordered.AddRange(ordinary);
        machine.anyStateTransitions = ordered.ToArray();
    }

    private static void EnsureCondition(AnimatorStateTransition transition, string parameter,
        AnimatorConditionMode mode)
    {
        if (!HasCondition(transition, parameter, mode))
            transition.AddCondition(mode, 0f, parameter);
    }

    private static bool HasAnyStateTrigger(AnimatorStateMachine machine, AnimatorState target, string trigger)
    {
        AnimatorStateTransition[] transitions = machine.anyStateTransitions;
        for (int i = 0; i < transitions.Length; i++)
        {
            if (transitions[i].destinationState == target &&
                HasCondition(transitions[i], trigger, AnimatorConditionMode.If)) return true;
        }
        return false;
    }

    private static void RemoveAnyStateTrigger(AnimatorStateMachine machine, AnimatorState target, string trigger)
    {
        AnimatorStateTransition[] transitions = machine.anyStateTransitions;
        List<AnimatorStateTransition> kept = new List<AnimatorStateTransition>(transitions.Length);
        for (int i = 0; i < transitions.Length; i++)
        {
            if (transitions[i].destinationState == target &&
                HasCondition(transitions[i], trigger, AnimatorConditionMode.If)) continue;
            kept.Add(transitions[i]);
        }
        machine.anyStateTransitions = kept.ToArray();
    }

    private static void EnsureExitTransition(AnimatorState from, AnimatorState to,
        string boolParameter, float exitTime, bool boolValue = true)
    {
        AnimatorStateTransition[] transitions = from.transitions;
        AnimatorStateTransition transition = null;
        for (int i = 0; i < transitions.Length; i++)
        {
            if (transitions[i].destinationState == to)
            {
                transition = transitions[i];
                break;
            }
        }

        // Update an existing transition as well as creating a missing one.
        // Returning early here leaves the authored exitTime=1 in place even
        // when the setup requests a shorter, reliable one-shot exit.
        if (transition == null) transition = from.AddTransition(to);
        transition.hasExitTime = true;
        transition.exitTime = exitTime;
        transition.duration = 0.05f;
        transition.hasFixedDuration = true;
        transition.canTransitionToSelf = false;
        transition.conditions = new AnimatorCondition[0];
        if (!string.IsNullOrEmpty(boolParameter))
        {
            transition.AddCondition(boolValue ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot,
                0f, boolParameter);
        }
    }

    private static bool HasCondition(AnimatorStateTransition transition, string parameter,
        AnimatorConditionMode mode)
    {
        AnimatorCondition[] conditions = transition.conditions;
        for (int i = 0; i < conditions.Length; i++)
        {
            if (conditions[i].parameter == parameter && conditions[i].mode == mode) return true;
        }
        return false;
    }

    private static void EnsureParryStarImporter()
    {
        const string spritePath = "Assets/Resources/FX/Sprites/ParryStar.png";
        TextureImporter importer = AssetImporter.GetAtPath(spritePath) as TextureImporter;
        Require(importer != null, "Missing ParryStar PNG importer.");

        if (importer.textureType == TextureImporterType.Sprite &&
            importer.spriteImportMode == SpriteImportMode.Single &&
            importer.alphaIsTransparency) return;

        importer.textureType = TextureImporterType.Sprite;
        importer.spriteImportMode = SpriteImportMode.Single;
        importer.alphaIsTransparency = true;
        importer.SaveAndReimport();
    }

    private static void WireSceneComponent()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        PlayerHealth health = UnityEngine.Object.FindAnyObjectByType<PlayerHealth>(FindObjectsInactive.Include);
        Require(health != null, "No PlayerHealth in the test scene.");

        PlayerShield shield = health.GetComponent<PlayerShield>();
        if (shield == null) shield = health.gameObject.AddComponent<PlayerShield>();

        Animator animator = health.GetComponentInChildren<Animator>(true);
        CharacterBody body = health.GetComponentInChildren<CharacterBody>(true);
        Transform visual = health.transform.Find("Love/Model/AttackPivot/ArmR/Cube (2)/WeaponMount/Shield");

        Require(animator != null, "Love animator is missing.");
        Require(body != null, "Love CharacterBody is missing.");
        Require(visual != null, "Shield model is missing from Love's weapon mount.");

        SerializedObject so = new SerializedObject(shield);
        so.FindProperty("animator").objectReferenceValue = animator;
        so.FindProperty("body").objectReferenceValue = body;
        so.FindProperty("health").objectReferenceValue = health;
        so.FindProperty("shieldVisual").objectReferenceValue = visual;
        so.FindProperty("heldParameter").stringValue = "ShieldHeld";
        so.FindProperty("startTrigger").stringValue = "ShieldStart";
        so.FindProperty("endTrigger").stringValue = "ShieldEnd";
        so.FindProperty("parryTrigger").stringValue = "ShieldParry";
        so.FindProperty("perfectParryTrigger").stringValue = "ShieldPerfectParry";
        so.FindProperty("parryWindow").floatValue = 0.45f;
        so.FindProperty("parryReach").floatValue = 3.5f;
        so.FindProperty("freezeDuration").floatValue = 1f;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(shield);

        EditorSceneManager.MarkSceneDirty(SceneManager.GetActiveScene());
        EditorSceneManager.SaveOpenScenes();
        AssetDatabase.SaveAssets();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[ShieldAbilitySetup] " + message);
    }
}
#endif
