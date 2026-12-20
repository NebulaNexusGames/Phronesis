#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Makes the held weapon an AnimationClip concern.
///
/// The six weapon GameObjects under Model/AttackPivot/WeaponMount stay inactive in
/// the scene. Attack clips activate the matching weapon and key its held position
/// and scale; every other clip keeps all six hidden. No gameplay script shows,
/// hides or moves the mounted model.
/// </summary>
internal static class WeaponAnimationDisplaySetup
{
    private const string ClipDir = "Assets/Anims/PlayerTest/";
    private const string WeaponDir = "Assets/Data/Weapons/";
    private const string WeaponPathPrefix = "Model/AttackPivot/WeaponMount/";

    private static readonly string[] WeaponNames =
    {
        "Sword", "Hammer", "Frisbee", "Acid", "Scythe", "Knife"
    };

    private static readonly string[] ClipNames =
    {
        "Idle", "Jump", "Land", "HardLand", "Merge", "Split",
        "Sword", "HammerStart", "HammerAttack", "HammerFalling",
        "Frisbee", "Acid", "Scythe", "Knife"
    };

    // Null means the clip is a locomotion/interaction clip and shows no weapon.
    private static readonly Dictionary<string, string> ShownWeaponByClip =
        new Dictionary<string, string>
        {
            { "Sword", "Sword" },
            { "HammerStart", "Hammer" },
            { "HammerAttack", "Hammer" },
            { "HammerFalling", "Hammer" },
            { "Frisbee", "Frisbee" },
            { "Acid", "Acid" },
            { "Scythe", "Scythe" },
            { "Knife", "Knife" }
        };

    public static void Apply()
    {
        // The user owns the current animation clips. This writer is kept only for
        // historical reference and must never modify those files again.
        Debug.LogWarning("[WeaponAnimationDisplaySetup] Apply is disabled; animation clips are left untouched.");
        return;
    }

    public static void Verify()
    {
        for (int i = 0; i < ClipNames.Length; i++)
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(ClipDir + ClipNames[i] + ".anim");
            if (clip == null)
            {
                Debug.Log("[WeaponAnimationDisplayVerify] " + ClipNames[i] + " MISSING");
                continue;
            }

            string shown = "none";
            EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
            for (int b = 0; b < bindings.Length; b++)
            {
                if (bindings[b].type != typeof(GameObject) || bindings[b].propertyName != "m_IsActive") continue;
                if (!bindings[b].path.StartsWith(WeaponPathPrefix)) continue;

                AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, bindings[b]);
                if (curve != null && curve.length > 0 && curve.keys[0].value > 0.5f)
                    shown = bindings[b].path.Substring(WeaponPathPrefix.Length);
            }

            Debug.Log("[WeaponAnimationDisplayVerify] " + ClipNames[i] + " visible=" + shown +
                      " bindings=" + bindings.Length);
        }
    }

    private static Dictionary<string, WeaponDefinition> LoadDefinitions()
    {
        var result = new Dictionary<string, WeaponDefinition>();
        for (int i = 0; i < WeaponNames.Length; i++)
        {
            WeaponDefinition definition = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
                WeaponDir + "/" + WeaponNames[i] + ".asset");
            if (definition != null) result[WeaponNames[i]] = definition;
        }
        return result;
    }

    private static void ClearWeaponCurves(AnimationClip clip, string path)
    {
        RemoveCurve(clip, path, typeof(GameObject), "m_IsActive");
        RemoveCurve(clip, path, typeof(Transform), "m_LocalPosition.x");
        RemoveCurve(clip, path, typeof(Transform), "m_LocalPosition.y");
        RemoveCurve(clip, path, typeof(Transform), "m_LocalPosition.z");
        RemoveCurve(clip, path, typeof(Transform), "m_LocalScale.x");
        RemoveCurve(clip, path, typeof(Transform), "m_LocalScale.y");
        RemoveCurve(clip, path, typeof(Transform), "m_LocalScale.z");
        RemoveCurve(clip, path, typeof(Transform), "localEulerAngles.x");
        RemoveCurve(clip, path, typeof(Transform), "localEulerAngles.y");
        RemoveCurve(clip, path, typeof(Transform), "localEulerAngles.z");
    }

    private static void RemoveCurve(AnimationClip clip, string path, System.Type type, string property)
    {
        AnimationUtility.SetEditorCurve(clip, new EditorCurveBinding
        {
            path = path,
            type = type,
            propertyName = property
        }, null);
    }

    private static void SetBoolCurve(AnimationClip clip, string path, float value)
    {
        AnimationCurve curve = ConstantCurve(value);
        AnimationUtility.SetEditorCurve(clip, new EditorCurveBinding
        {
            path = path,
            type = typeof(GameObject),
            propertyName = "m_IsActive"
        }, curve);
    }

    private static void SetVector3Curves(AnimationClip clip, string path, Vector3 position, Vector3 scale,
        Vector3 eulerAngles)
    {
        SetFloatCurve(clip, path, "m_LocalPosition.x", position.x);
        SetFloatCurve(clip, path, "m_LocalPosition.y", position.y);
        SetFloatCurve(clip, path, "m_LocalPosition.z", position.z);
        SetFloatCurve(clip, path, "m_LocalScale.x", scale.x);
        SetFloatCurve(clip, path, "m_LocalScale.y", scale.y);
        SetFloatCurve(clip, path, "m_LocalScale.z", scale.z);
        SetFloatCurve(clip, path, "localEulerAngles.x", eulerAngles.x);
        SetFloatCurve(clip, path, "localEulerAngles.y", eulerAngles.y);
        SetFloatCurve(clip, path, "localEulerAngles.z", eulerAngles.z);
    }

    private static void SetFloatCurve(AnimationClip clip, string path, string property, float value)
    {
        AnimationUtility.SetEditorCurve(clip, new EditorCurveBinding
        {
            path = path,
            type = typeof(Transform),
            propertyName = property
        }, ConstantCurve(value));
    }

    private static AnimationCurve ConstantCurve(float value)
    {
        var key = new Keyframe(0f, value)
        {
            inTangent = 0f,
            outTangent = 0f
        };
        var curve = new AnimationCurve(key);
        curve.preWrapMode = WrapMode.ClampForever;
        curve.postWrapMode = WrapMode.ClampForever;
        return curve;
    }
}
#endif
