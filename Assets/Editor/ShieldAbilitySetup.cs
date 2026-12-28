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
/// settings and the controller transitions are configured here. A steady hold
/// no longer roots Love: the ShieldHold state carries a Speed blend tree that
/// crosses into the generated ShieldWalk clip (Walk legs/torso, ShieldHold
/// shield arm), so the character keeps walking with the shield raised.
/// </summary>
internal static class ShieldAbilitySetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const string ControllerPath = "Assets/Anims/Player/Love.controller";
    private const string AnimDir = "Assets/Anims/Player/";
    private const string ShieldWalkName = "ShieldWalk";
    /// <summary>Speed at which the hold pose is fully blended into the shield walk. Must match PlayerController.shieldWalkSpeed.</summary>
    private const float ShieldWalkBlendSpeed = 4.5f;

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
            // ShieldHold keeps its Speed blend tree once created; the raw clip
            // inside the tree is refreshed by EnsureShieldWalkBlend instead.
            if (!(ClipNames[i] == "ShieldHold" && states[i].motion is BlendTree))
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
        ConfigureOrdinaryStateTransitions(machine, states);
        EnsureShieldWalkBlend(controller, states[1]);

        // One-shot clips use their authored full length. Start can fall back to
        // ShieldEnd if RMB is released before the raise has finished.
        EnsureExitTransition(states[0], shieldState, "ShieldHeld", 1f, true);
        EnsureExitTransition(states[0], states[2], "ShieldHeld", 1f, false);
        // Let ShieldEnd finish its authored lowering/visibility curve before
        // blending to Idle, which also hides the shield. A parry follows the
        // same recovery path when RMB was released during the freeze.
        EnsureExitTransition(states[2], idle, null, 1f);
        // Older setup versions returned a released parry straight to Idle.
        // Remove that competing exit before installing the ShieldEnd recovery.
        RemoveExitTransition(states[3], idle);
        RemoveExitTransition(states[4], idle);
        EnsureExitTransition(states[3], shieldState, "ShieldHeld", 1f, true);
        EnsureExitTransition(states[3], states[2], "ShieldHeld", 1f, false);
        EnsureExitTransition(states[4], shieldState, "ShieldHeld", 1f, true);
        EnsureExitTransition(states[4], states[2], "ShieldHeld", 1f, false);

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
            if (ClipNames[i] == "ShieldHold")
                VerifyShieldWalkBlend(state, clip);
            else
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

        AnimatorState start = FindState(machine, "ShieldStart");
        AnimatorState hold = FindState(machine, "ShieldHold");
        AnimatorState end = FindState(machine, "ShieldEnd");
        AnimatorState parry = FindState(machine, "ShieldParry");
        AnimatorState perfectParry = FindState(machine, "ShieldPerfectParry");
        Require(HasExitTransition(start, hold, "ShieldHeld", AnimatorConditionMode.If),
            "ShieldStart must finish into ShieldHold while RMB is held.");
        Require(HasExitTransition(start, end, "ShieldHeld", AnimatorConditionMode.IfNot),
            "ShieldStart needs a release fallback into ShieldEnd.");
        Require(HasExitTransition(parry, end, "ShieldHeld", AnimatorConditionMode.IfNot) &&
                HasExitTransition(perfectParry, end, "ShieldHeld", AnimatorConditionMode.IfNot),
            "A released parry must recover through ShieldEnd, not skip it.");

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

        ChildAnimatorState[] ordinaryStates = machine.states;
        for (int i = 0; i < ordinaryStates.Length; i++)
        {
            AnimatorState state = ordinaryStates[i].state;
            if (state == null || state == start || state == hold || state == end ||
                state == parry || state == perfectParry) continue;
            AnimatorStateTransition[] transitions = state.transitions;
            for (int j = 0; j < transitions.Length; j++)
                Require(HasCondition(transitions[j], "ShieldAnimating", AnimatorConditionMode.IfNot),
                    "Ordinary state transition can interrupt a shield clip: " + state.name);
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

    private static void VerifyShieldWalkBlend(AnimatorState shieldState, AnimationClip hold)
    {
        AnimationClip walk = AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimDir + ShieldWalkName + ".anim");
        Require(walk != null, "Missing generated clip: " + ShieldWalkName + " (run Apply Shield Ability).");
        Require(AnimationUtility.GetAnimationClipSettings(walk).loopTime,
            "ShieldWalk clip must loop.");

        BlendTree tree = shieldState.motion as BlendTree;
        Require(tree != null,
            "ShieldHold state must use the Speed blend tree (run Apply Shield Ability).");
        Require(tree.blendParameter == "Speed",
            "ShieldHold blend tree must use the Speed parameter.");
        ChildMotion[] children = tree.children;
        Require(children.Length == 2 && children[0].motion == hold &&
                Mathf.Approximately(children[0].threshold, 0f),
            "ShieldHold blend tree must start from the hold pose at Speed 0.");
        Require(children[1].motion == walk && children[1].threshold > 0f,
            "ShieldHold blend tree must cross into ShieldWalk.");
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
        // Shield entry transitions must remain able to interrupt an ordinary
        // action. Remove only a stale ownership guard; keep the trigger itself.
        List<AnimatorCondition> conditions = new List<AnimatorCondition>();
        AnimatorCondition[] existing = transition.conditions;
        for (int i = 0; i < existing.Length; i++)
            if (existing[i].parameter != "ShieldAnimating") conditions.Add(existing[i]);
        transition.conditions = conditions.ToArray();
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

    private static int ShieldTransitionPriority(AnimatorStateTransition transition,
        AnimatorState[] states)
    {
        string[] triggerNames = { "ShieldStart", "ShieldEnd", "ShieldParry", "ShieldPerfectParry" };
        // states is Start, Hold, End, Parry, PerfectParry. Hold has no trigger.
        int[] stateIndices = { 0, 2, 3, 4 };
        for (int i = 0; i < triggerNames.Length; i++)
            if (transition.destinationState == states[stateIndices[i]] &&
                HasCondition(transition, triggerNames[i], AnimatorConditionMode.If))
                return ShieldPriority(states[stateIndices[i]], states);
        return -1;
    }

    private static void ConfigureShieldTransitions(AnimatorStateMachine machine, AnimatorState[] states)
    {
        AnimatorStateTransition[] source = machine.anyStateTransitions;
        List<AnimatorStateTransition> shield = new List<AnimatorStateTransition>();
        List<AnimatorStateTransition> ordinary = new List<AnimatorStateTransition>();
        for (int i = 0; i < source.Length; i++)
        {
            if (ShieldTransitionPriority(source[i], states) >= 0)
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

    private static void ConfigureOrdinaryStateTransitions(AnimatorStateMachine machine,
        AnimatorState[] shieldStates)
    {
        ChildAnimatorState[] states = machine.states;
        for (int i = 0; i < states.Length; i++)
        {
            AnimatorState state = states[i].state;
            // Hold is a shield state too, even though it has no entry trigger.
            // Its authored Hold -> End recovery must remain unguarded.
            if (state == null || ShieldPriority(state, shieldStates) >= 0 ||
                state == shieldStates[1]) continue;
            AnimatorStateTransition[] transitions = state.transitions;
            for (int j = 0; j < transitions.Length; j++)
                EnsureCondition(transitions[j], "ShieldAnimating", AnimatorConditionMode.IfNot);
        }
    }

    private static void EnsureCondition(AnimatorStateTransition transition, string parameter,
        AnimatorConditionMode mode)
    {
        if (!HasCondition(transition, parameter, mode))
            transition.AddCondition(mode, 0f, parameter);
    }

    /// <summary>
    /// Replaces the ShieldHold state's motion with a 1D blend tree on Speed:
    /// the raised hold pose at zero and the shield walk cycle at
    /// <see cref="ShieldWalkBlendSpeed"/>. The state keeps its name, so the
    /// runtime ShieldHold hash ownership checks in PlayerShield still work.
    /// </summary>
    private static void EnsureShieldWalkBlend(AnimatorController controller, AnimatorState shieldState)
    {
        Require(shieldState != null, "Love controller has no ShieldHold state.");
        AnimationClip hold = AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimDir + "ShieldHold.anim");
        Require(hold != null, "Missing shield clip: ShieldHold");
        AnimationClip walk = EnsureShieldWalkClip();

        BlendTree tree = shieldState.motion as BlendTree;
        if (tree == null)
        {
            tree = new BlendTree
            {
                name = "ShieldHold Blend",
                hideFlags = HideFlags.HideInHierarchy,
                blendType = BlendTreeType.Simple1D,
                blendParameter = "Speed",
                useAutomaticThresholds = false
            };
            AssetDatabase.AddObjectToAsset(tree, AssetDatabase.GetAssetPath(controller));
            shieldState.motion = tree;
        }

        tree.children = new[]
        {
            new ChildMotion { motion = hold, threshold = 0f, timeScale = 1f },
            new ChildMotion { motion = walk, threshold = ShieldWalkBlendSpeed, timeScale = 1f }
        };
        EditorUtility.SetDirty(tree);
    }

    /// <summary>
    /// Generates ShieldWalk.anim the first time it is needed: every curve from
    /// the ShieldHold pose (the raised shield arm and its mount), overwritten by
    /// the authored Walk cycle for the legs, torso, head and the free arm. An
    /// already existing ShieldWalk asset is treated as authored and preserved.
    /// </summary>
    private static AnimationClip EnsureShieldWalkClip()
    {
        string path = AnimDir + ShieldWalkName + ".anim";
        AnimationClip existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (existing != null)
        {
            AnimationClipSettings existingSettings = AnimationUtility.GetAnimationClipSettings(existing);
            if (!existingSettings.loopTime)
            {
                existingSettings.loopTime = true;
                AnimationUtility.SetAnimationClipSettings(existing, existingSettings);
                EditorUtility.SetDirty(existing);
            }
            return existing;
        }

        AnimationClip hold = AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimDir + "ShieldHold.anim");
        AnimationClip walk = AssetDatabase.LoadAssetAtPath<AnimationClip>(AnimDir + "Walk.anim");
        Require(hold != null, "Missing shield clip: ShieldHold");
        Require(walk != null, "Missing locomotion clip: Walk");

        AnimationClip clip = new AnimationClip
        {
            name = ShieldWalkName,
            frameRate = walk.frameRate
        };

        // Base: the full static hold pose, including the shield arm and the
        // shield object's own curves.
        CopyAllCurves(hold, clip);

        // Overlay: the walk cycle for everything except the shield arm. The
        // Walk and ShieldHold leg bases were authored from the same pose, so
        // the legs blend seamlessly at Speed 0.
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(walk))
        {
            if (binding.path.Contains("ArmR")) continue;
            AnimationCurve curve = AnimationUtility.GetEditorCurve(walk, binding);
            if (curve != null) AnimationUtility.SetEditorCurve(clip, binding, curve);
        }
        foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(walk))
        {
            if (binding.path.Contains("ArmR")) continue;
            ObjectReferenceKeyframe[] frames = AnimationUtility.GetObjectReferenceCurve(walk, binding);
            if (frames != null) AnimationUtility.SetObjectReferenceCurve(clip, binding, frames);
        }

        AnimationClipSettings settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = true;
        AnimationUtility.SetAnimationClipSettings(clip, settings);

        AssetDatabase.CreateAsset(clip, path);
        AssetDatabase.SaveAssets();
        Debug.Log("[ShieldAbilitySetup] Generated " + path + " from Walk + ShieldHold.");
        return clip;
    }

    private static void CopyAllCurves(AnimationClip source, AnimationClip destination)
    {
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source))
        {
            AnimationCurve curve = AnimationUtility.GetEditorCurve(source, binding);
            if (curve != null) AnimationUtility.SetEditorCurve(destination, binding, curve);
        }
        foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(source))
        {
            ObjectReferenceKeyframe[] frames = AnimationUtility.GetObjectReferenceCurve(source, binding);
            if (frames != null) AnimationUtility.SetObjectReferenceCurve(destination, binding, frames);
        }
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

    private static void RemoveExitTransition(AnimatorState from, AnimatorState to)
    {
        if (from == null || to == null) return;
        AnimatorStateTransition[] transitions = from.transitions;
        List<AnimatorStateTransition> kept = new List<AnimatorStateTransition>(transitions.Length);
        for (int i = 0; i < transitions.Length; i++)
            if (transitions[i].destinationState != to) kept.Add(transitions[i]);
        from.transitions = kept.ToArray();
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

    private static bool HasExitTransition(AnimatorState from, AnimatorState to,
        string parameter, AnimatorConditionMode mode)
    {
        if (from == null || to == null) return false;
        AnimatorStateTransition[] transitions = from.transitions;
        for (int i = 0; i < transitions.Length; i++)
        {
            AnimatorStateTransition transition = transitions[i];
            if (transition.destinationState != to || !transition.hasExitTime ||
                !Mathf.Approximately(transition.exitTime, 1f)) continue;
            if (HasCondition(transition, parameter, mode)) return true;
        }
        return false;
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

        MergeController merge = health.GetComponent<MergeController>();
        if (merge == null) merge = UnityEngine.Object.FindAnyObjectByType<MergeController>();
        CharacterBody body = merge != null && merge.Love != null
            ? merge.Love
            : health.GetComponentInChildren<CharacterBody>(true);
        Require(body != null, "Love CharacterBody is missing.");
        Animator animator = body.GetComponentInChildren<Animator>(true);
        Transform visual = body.transform.Find("Model/AttackPivot/ArmR/Cube (2)/WeaponMount/Shield");

        Require(animator != null, "Love animator is missing.");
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
        // Keep the authored parry window/reach/freeze values. Reapplying the
        // animation setup must not silently retune combat timing.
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
