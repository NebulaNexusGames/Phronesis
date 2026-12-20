#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Synchronizes combat timing with the weapon AnimationClips that are already in
/// the project. It only writes ScriptableObject fields and AnimatorController
/// transition targets/exit times. AnimationClip contents are never modified.
/// </summary>
internal static class WeaponTimingSetup
{
    private const string WeaponDir = "Assets/Data/Weapons";
    private const string ClipDir = "Assets/Anims/PlayerTest/";
    private const string ControllerPath = ClipDir + "Love.controller";

    private static readonly string[] Weapons =
    {
        "Sword", "Hammer", "Frisbee", "Acid", "Scythe", "Knife"
    };

    private static readonly string[] AttackClips =
    {
        "Sword", "HammerAttack", "Frisbee", "Acid", "Scythe", "Knife"
    };

    private const string SwordUpClip = "SwordUp";
    private const string SwordDownClip = "SwordDown";

    // Stable ids for the existing SwordUp/SwordDown states and the transitions added here.
    private const long IdleStateId = 5099450195952410037L;
    private const long SwordUpStateId = -7294659422235621851L;
    private const long SwordDownStateId = -1876171280030976794L;
    private const string HammerFallingToAttackId = "1704404789479845382";
    private const long AnySwordUpTransitionId = 7301204501964378501L;
    private const long AnySwordDownTransitionId = -7301204501964378502L;
    private const long SwordUpExitTransitionId = -7301204501964378503L;
    private const long SwordDownExitTransitionId = 7301204501964378504L;

    // transition id, destination state id, readable label
    private static readonly (string Id, string Destination, string Label)[] Transitions =
    {
        ("-6159748193450167767", "5099450195952410037", "Sword -> Idle"),
        ("-7301204501964378503", "5099450195952410037", "SwordUp -> Idle"),
        ("7301204501964378504", "5099450195952410037", "SwordDown -> Idle"),
        ("-2092397394513845859", "-6910522428244771063", "HammerStart -> HammerFalling"),
        ("1704404789479845382", "1837321351727810662", "HammerFalling -> HammerAttack"),
        ("-4398325537362488918", "5099450195952410037", "HammerAttack -> Idle"),
        ("2059702878100988960", "5099450195952410037", "Frisbee -> Idle"),
        ("-7300556727937498726", "5099450195952410037", "Acid -> Idle"),
        ("3436702712032890737", "5099450195952410037", "Scythe -> Idle"),
        ("4117573951680510497", "5099450195952410037", "Knife -> Idle")
    };

    private static readonly (long Id, string Trigger, long Destination, string Label)[] SwordDirectionTransitions =
    {
        (AnySwordUpTransitionId, "SwordUp", SwordUpStateId, "AnyState -> SwordUp"),
        (AnySwordDownTransitionId, "SwordDown", SwordDownStateId, "AnyState -> SwordDown")
    };

    private const float TransitionDuration = 0.05f;
    private const float ShockwaveExtraDelay = 1.5f;
    /// <summary>1.5x the old apex-synced jump; the hammer now rises noticeably higher.</summary>
    private const float HammerJumpBoost = 1.5f;

    [MenuItem("Phronesis/Weapons/Sync Timings To Animations")]
    public static void Apply()
    {
        float hammerStartLength = ClipLength("HammerStart");
        float hammerFallingLength = ClipLength("HammerFalling");
        float hammerAttackLength = ClipLength("HammerAttack");
        float hammerTotal = hammerStartLength + hammerFallingLength + hammerAttackLength;

        for (int i = 0; i < Weapons.Length; i++)
        {
            string name = Weapons[i];
            WeaponDefinition definition = Weapon(name);
            float attackLength = ClipLength(AttackClips[i]);
            float animationTotal = name == "Hammer" ? hammerTotal : attackLength;

            definition.attackAnimationDuration = attackLength;
            definition.hammerStartDuration = hammerStartLength;
            definition.hammerFallingDuration = hammerFallingLength;
            definition.hammerAttackDuration = hammerAttackLength;
            definition.shockwaveDelayAfterAnimation = ShockwaveExtraDelay;

            if (name == "Sword")
            {
                definition.swordUpAnimationDuration = ClipLength(SwordUpClip);
                definition.swordDownAnimationDuration = ClipLength(SwordDownClip);
            }

            // A held attack may never restart before the current clip has finished.
            definition.cooldown = Mathf.Max(definition.cooldown, animationTotal + TransitionDuration + 0.01f);
            definition.swingDuration = Mathf.Clamp(attackLength, 0.12f, 0.5f);

            if (name == "Hammer" && definition.hammerJump)
                definition.hammerJumpVelocity = HammerJumpVelocity(hammerStartLength);

            // ProjectileScale is intentionally not touched: projectile prefab sizes
            // are user-owned and must stay exactly as they are.
            EditorUtility.SetDirty(definition);
        }

        PatchController();
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[WeaponTimingSetup] Combat timings synced to the current clips. AnimationClips were not modified.");
    }

    [MenuItem("Phronesis/Weapons/Verify Timing Sync")]
    public static void Verify()
    {
        float hammerStartLength = ClipLength("HammerStart");
        float hammerFallingLength = ClipLength("HammerFalling");
        float hammerAttackLength = ClipLength("HammerAttack");
        float hammerTotal = hammerStartLength + hammerFallingLength + hammerAttackLength;

        for (int i = 0; i < Weapons.Length; i++)
        {
            string name = Weapons[i];
            WeaponDefinition definition = Weapon(name);
            float attackLength = ClipLength(AttackClips[i]);
            float animationTotal = name == "Hammer" ? hammerTotal : attackLength;

            Require(Nearly(definition.attackAnimationDuration, attackLength),
                "Attack timing does not match the clip: " + name);
            Require(Nearly(definition.hammerStartDuration, hammerStartLength), "HammerStart timing is wrong.");
            Require(Nearly(definition.hammerFallingDuration, hammerFallingLength), "HammerFalling timing is wrong.");
            Require(Nearly(definition.hammerAttackDuration, hammerAttackLength), "HammerAttack timing is wrong.");
            Require(Nearly(definition.shockwaveDelayAfterAnimation, ShockwaveExtraDelay),
                "Shockwave must wait 1.5 s after the sword clip.");
            if (name == "Sword")
            {
                Require(Nearly(definition.swordUpAnimationDuration, ClipLength(SwordUpClip)),
                    "SwordUp timing does not match its clip.");
                Require(Nearly(definition.swordDownAnimationDuration, ClipLength(SwordDownClip)),
                    "SwordDown timing does not match its clip.");
            }
            Require(definition.cooldown >= animationTotal + TransitionDuration - 0.01f,
                "Cooldown can restart the animation early: " + name);

            if (name == "Hammer" && definition.hammerJump)
            {
                float expected = HammerJumpVelocity(hammerStartLength);
                Require(Nearly(definition.hammerJumpVelocity, expected), "Hammer jump height was changed unexpectedly.");
            }
        }

        VerifyController();
        Debug.Log("[WeaponTimingSetup] Verify passed: timings and state order match the clips.");
    }

    private static void PatchController()
    {
        string path = AbsoluteControllerPath();
        string[] lines = File.ReadAllLines(path);
        lines = EnsureSwordDirectionController(lines);
        for (int i = 0; i < Transitions.Length; i++)
            PatchTransition(lines, Transitions[i].Id, Transitions[i].Destination);
        MuteHammerFallingAttack(lines);
        File.WriteAllLines(path, lines);
        AssetDatabase.ImportAsset(ControllerPath, ImportAssetOptions.ForceUpdate);
    }

    private static void PatchTransition(string[] lines, string id, string destination)
    {
        int start = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("--- !u!1101 &" + id, StringComparison.Ordinal))
            {
                start = i;
                break;
            }
        }
        Require(start >= 0, "Missing animator transition: " + id);

        int end = start + 1;
        while (end < lines.Length && !lines[end].StartsWith("--- !u!", StringComparison.Ordinal)) end++;

        for (int i = start; i < end; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("m_DstState:", StringComparison.Ordinal))
                lines[i] = "  m_DstState: {fileID: " + destination + "}";
            else if (trimmed.StartsWith("m_ExitTime:", StringComparison.Ordinal))
                lines[i] = "  m_ExitTime: 1";
            else if (trimmed.StartsWith("m_HasExitTime:", StringComparison.Ordinal))
                lines[i] = "  m_HasExitTime: 1";
        }
    }

    /// <summary>
    /// The clip-timed HammerFalling -> HammerAttack transition must never replace
    /// the gameplay-driven landing. WeaponBehaviour owns that change of state.
    /// </summary>
    private static void MuteHammerFallingAttack(string[] lines)
    {
        int start = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("--- !u!1101 &" + HammerFallingToAttackId, StringComparison.Ordinal))
            {
                start = i;
                break;
            }
        }
        Require(start >= 0, "Missing HammerFalling -> HammerAttack transition.");

        int end = start + 1;
        while (end < lines.Length && !lines[end].StartsWith("--- !u!", StringComparison.Ordinal)) end++;
        for (int i = start; i < end; i++)
        {
            if (lines[i].TrimStart().StartsWith("m_Mute:", StringComparison.Ordinal))
            {
                lines[i] = "  m_Mute: 1";
                return;
            }
        }
        Require(false, "HammerFalling -> HammerAttack transition has no m_Mute field.");
    }

    /// <summary>
    /// SwordUp/SwordDown states and clips already exist; only triggers, AnyState
    /// transitions and exit transitions were missing. AnimationClips are never touched.
    /// </summary>
    private static string[] EnsureSwordDirectionController(string[] lines)
    {
        List<string> result = new List<string>(lines);

        EnsureTriggerParameter(result, "SwordUp");
        EnsureTriggerParameter(result, "SwordDown");

        for (int i = 0; i < SwordDirectionTransitions.Length; i++)
            EnsureAnyStateReference(result, SwordDirectionTransitions[i].Id);

        EnsureStateExit(result, SwordUpStateId, SwordUpExitTransitionId);
        EnsureStateExit(result, SwordDownStateId, SwordDownExitTransitionId);

        for (int i = 0; i < SwordDirectionTransitions.Length; i++)
        {
            (long id, string trigger, long destination, string label) = SwordDirectionTransitions[i];
            Require(label != null, "Missing sword transition label.");
            EnsureTransitionBlock(result, id, trigger, destination, false);
        }
        EnsureTransitionBlock(result, SwordUpExitTransitionId, null, IdleStateId, true);
        EnsureTransitionBlock(result, SwordDownExitTransitionId, null, IdleStateId, true);

        return result.ToArray();
    }

    private static int FindBlockStart(List<string> lines, string header)
    {
        for (int i = 0; i < lines.Count; i++)
            if (lines[i] == header) return i;
        return -1;
    }

    private static int BlockEnd(List<string> lines, int start)
    {
        int end = start + 1;
        while (end < lines.Count && !lines[end].StartsWith("--- !u!", StringComparison.Ordinal)) end++;
        return end;
    }

    private static void EnsureTriggerParameter(List<string> lines, string name)
    {
        int controller = FindBlockStart(lines, "--- !u!91 &9100000");
        Require(controller >= 0, "AnimatorController block is missing.");
        int end = BlockEnd(lines, controller);
        for (int i = controller; i < end; i++)
            if (lines[i].Trim() == "- m_Name: " + name) return;

        int swordParameter = -1;
        for (int i = controller; i < end; i++)
            if (lines[i].Trim() == "- m_Name: Sword") { swordParameter = i; break; }
        Require(swordParameter >= 0, "Sword trigger parameter is missing from Love.controller.");

        int insert = swordParameter + 6; // one parameter occupies six serialized lines
        Require(insert <= end, "Unexpected AnimatorController parameter layout.");
        lines.InsertRange(insert, new[]
        {
            "  - m_Name: " + name,
            "    m_Type: 9",
            "    m_DefaultFloat: 0",
            "    m_DefaultInt: 0",
            "    m_DefaultBool: 0",
            "    m_Controller: {fileID: 9100000}"
        });
    }

    private static void EnsureAnyStateReference(List<string> lines, long id)
    {
        int machine = FindBlockStart(lines, "--- !u!1107 &3782730652500522571");
        Require(machine >= 0, "Base Layer state machine is missing.");
        int end = BlockEnd(lines, machine);

        int anyState = -1;
        for (int i = machine; i < end; i++)
            if (lines[i].Trim() == "m_AnyStateTransitions:") { anyState = i; break; }
        Require(anyState >= 0, "AnyState transition list is missing.");

        string reference = "  - {fileID: " + id + "}";
        int insert = anyState + 1;
        while (insert < end && lines[insert].TrimStart().StartsWith("- {fileID:", StringComparison.Ordinal)) insert++;
        for (int i = anyState + 1; i < insert; i++)
            if (lines[i] == reference) return;
        lines.Insert(insert, reference);
    }

    private static void EnsureStateExit(List<string> lines, long stateId, long transitionId)
    {
        int state = FindBlockStart(lines, "--- !u!1102 &" + stateId);
        Require(state >= 0, "Sword direction state is missing: " + stateId);
        int end = BlockEnd(lines, state);

        string transition = "  - {fileID: " + transitionId + "}";
        for (int i = state; i < end; i++)
        {
            if (lines[i] == transition) return;
            if (lines[i].Trim() != "m_Transitions: []") continue;
            lines[i] = "  m_Transitions:";
            lines.Insert(i + 1, transition);
            return;
        }
        Require(false, "Could not attach the exit transition to state " + stateId);
    }

    private static void EnsureTransitionBlock(List<string> lines, long id, string trigger, long destination, bool exit)
    {
        string header = "--- !u!1101 &" + id;
        for (int i = 0; i < lines.Count; i++)
            if (lines[i] == header) return;

        List<string> block = new List<string>
        {
            header,
            "AnimatorStateTransition:",
            "  m_ObjectHideFlags: 1",
            "  m_CorrespondingSourceObject: {fileID: 0}",
            "  m_PrefabInstance: {fileID: 0}",
            "  m_PrefabAsset: {fileID: 0}",
            "  m_Name: "
        };
        if (exit)
        {
            block.Add("  m_Conditions: []");
        }
        else
        {
            block.Add("  m_Conditions:");
            block.Add("  - m_ConditionMode: 1");
            block.Add("    m_ConditionEvent: " + trigger);
            block.Add("    m_EventTreshold: 0");
        }
        block.Add("  m_DstStateMachine: {fileID: 0}");
        block.Add("  m_DstState: {fileID: " + destination + "}");
        block.Add("  m_Solo: 0");
        block.Add("  m_Mute: 0");
        block.Add("  m_IsExit: 0");
        block.Add("  serializedVersion: 3");
        block.Add("  m_TransitionDuration: 0.05");
        block.Add("  m_TransitionOffset: 0");
        block.Add("  m_ExitTime: " + (exit ? "1" : "0.75"));
        block.Add("  m_HasExitTime: " + (exit ? "1" : "0"));
        block.Add("  m_HasFixedDuration: 1");
        block.Add("  m_InterruptionSource: 0");
        block.Add("  m_OrderedInterruption: 1");
        block.Add("  m_CanTransitionToSelf: 0");
        lines.AddRange(block);
    }

    private static void VerifyController()
    {
        string[] lines = File.ReadAllLines(AbsoluteControllerPath());
        RequireTriggerParameter(lines, "SwordUp");
        RequireTriggerParameter(lines, "SwordDown");
        for (int i = 0; i < SwordDirectionTransitions.Length; i++)
        {
            (long id, string trigger, long destination, string label) = SwordDirectionTransitions[i];
            RequireAnyStateReference(lines, id, label);
            RequireTriggerTransition(lines, id, trigger, destination, label);
        }

        for (int i = 0; i < Transitions.Length; i++)
        {
            (string id, string expectedDestination, string label) = Transitions[i];
            int start = -1;
            for (int l = 0; l < lines.Length; l++)
            {
                if (lines[l].StartsWith("--- !u!1101 &" + id, StringComparison.Ordinal))
                {
                    start = l;
                    break;
                }
            }
            Require(start >= 0, "Missing animator transition: " + label);

            int end = start + 1;
            while (end < lines.Length && !lines[end].StartsWith("--- !u!", StringComparison.Ordinal)) end++;

            string destination = null;
            float exitTime = -1f;
            bool hasExitTime = false;
            for (int l = start; l < end; l++)
            {
                string line = lines[l];
                Match dst = Regex.Match(line, @"m_DstState:\s*\{fileID:\s*(-?\d+)\}");
                if (dst.Success) destination = dst.Groups[1].Value;
                Match exit = Regex.Match(line, @"m_ExitTime:\s*([-0-9.]+)");
                if (exit.Success) float.TryParse(exit.Groups[1].Value, out exitTime);
                if (line.TrimStart().StartsWith("m_HasExitTime: 1", StringComparison.Ordinal)) hasExitTime = true;
            }

            Require(destination == expectedDestination, label + " has the wrong destination state.");
            Require(hasExitTime && exitTime >= 0.95f, label + " leaves its clip before the animation ends.");
        }

        RequireMutedTransition(lines, HammerFallingToAttackId, "HammerFalling -> HammerAttack");
    }

    private static void RequireMutedTransition(string[] lines, string id, string label)
    {
        int start = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("--- !u!1101 &" + id, StringComparison.Ordinal))
            {
                start = i;
                break;
            }
        }
        Require(start >= 0, "Missing animator transition: " + label);

        int end = start + 1;
        while (end < lines.Length && !lines[end].StartsWith("--- !u!", StringComparison.Ordinal)) end++;
        for (int i = start; i < end; i++)
        {
            if (lines[i].TrimStart().StartsWith("m_Mute: 1", StringComparison.Ordinal)) return;
        }
        Require(false, label + " is not muted; it can cut HammerFalling short.");
    }

    private static void RequireTriggerParameter(string[] lines, string name)
    {
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Trim() == "- m_Name: " + name) return;
        Require(false, "Love.controller has no " + name + " trigger.");
    }

    private static void RequireAnyStateReference(string[] lines, long id, string label)
    {
        string reference = "  - {fileID: " + id + "}";
        for (int i = 0; i < lines.Length; i++)
            if (lines[i] == reference) return;
        Require(false, label + " is not connected to AnyState.");
    }

    private static void RequireTriggerTransition(string[] lines, long id, string trigger, long destination, string label)
    {
        string[] block = FindTransitionBlock(lines, id);
        bool hasTrigger = false;
        bool hasDestination = false;
        for (int i = 0; i < block.Length; i++)
        {
            if (block[i].Trim() == "m_ConditionEvent: " + trigger) hasTrigger = true;
            if (block[i].Trim() == "m_DstState: {fileID: " + destination + "}") hasDestination = true;
        }
        Require(hasTrigger, label + " has the wrong trigger.");
        Require(hasDestination, label + " has the wrong destination state.");
    }

    private static string[] FindTransitionBlock(string[] lines, long id)
    {
        string header = "--- !u!1101 &" + id;
        for (int start = 0; start < lines.Length; start++)
        {
            if (lines[start] != header) continue;
            int end = start + 1;
            while (end < lines.Length && !lines[end].StartsWith("--- !u!", StringComparison.Ordinal)) end++;
            string[] block = new string[end - start];
            Array.Copy(lines, start, block, 0, block.Length);
            return block;
        }
        Require(false, "Missing animator transition: " + labelFor(id));
        return new string[0];
    }

    private static string labelFor(long id)
    {
        for (int i = 0; i < SwordDirectionTransitions.Length; i++)
            if (SwordDirectionTransitions[i].Id == id) return SwordDirectionTransitions[i].Label;
        return id.ToString();
    }

    private static string AbsoluteControllerPath()
    {
        return Path.Combine(Path.GetDirectoryName(Application.dataPath), ControllerPath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static float HammerJumpVelocity(float hammerStartLength)
    {
        // PlayerController applies lowJumpMultiplier = 2 while ascending. The boost
        // raises the apex beyond HammerStart without touching any AnimationClip.
        return Mathf.Abs(Physics.gravity.y) * 2f * hammerStartLength * HammerJumpBoost;
    }

    private static float ClipLength(string clipName)
    {
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(ClipDir + clipName + ".anim");
        Require(clip != null, "Missing animation clip: " + clipName);
        return clip.length;
    }

    private static WeaponDefinition Weapon(string name)
    {
        WeaponDefinition definition = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(WeaponDir + "/" + name + ".asset");
        Require(definition != null, "Missing weapon asset: " + name);
        return definition;
    }

    private static bool Nearly(float a, float b) => Mathf.Abs(a - b) <= 0.01f;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("[WeaponTimingSetup] " + message);
    }
}
#endif
