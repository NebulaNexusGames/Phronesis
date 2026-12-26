using System;
using UnityEngine;

namespace ACEReplay
{

/// <summary>
/// Serializable visual sample used by the ACE replay archive. Animator state is
/// stored alongside the transforms so clips can be reopened after a scene load,
/// when Unity's native Animator recorder buffer is no longer available.
/// </summary>
[Serializable]
public sealed class FrameData
{
    public Vector3 position;
    public Quaternion rotation = Quaternion.identity;
    public Vector3 scale = Vector3.one;
    public bool active = true;
    public Vector3 rigidbodyVelocity;
    public Vector3 rigidbodyAngularVelocity;
    public float particleTime;

    public bool hasAudioData;
    public bool audioPlaying;
    public float audioPitch = 1f;
    public float audioVolume = 1f;
    public float audioPanStereo;
    public float audioSpatialBlend;
    public float audioReverbZoneMix = 1f;

    public int[] animatorStateHashes = Array.Empty<int>();
    public float[] animatorNormalizedTimes = Array.Empty<float>();
    public AnimatorParameterData[] animatorParameters = Array.Empty<AnimatorParameterData>();
}

[Serializable]
public sealed class AnimatorParameterData
{
    public int hash;
    public int type;
    public float floatValue;
    public int intValue;
    public bool boolValue;
}

/// <summary>
/// Animator controller parameter layout shared by all live samples of a track.
/// Built once per controller instead of reading Animator.parameters (which
/// allocates a fresh array) on every 20 Hz capture tick.
/// </summary>
internal sealed class AnimatorLayout
{
    public static readonly AnimatorLayout Empty = new AnimatorLayout();

    public int paramCount;
    public int[] paramHashes = Array.Empty<int>();
    public byte[] paramTypes = Array.Empty<byte>();

    public static AnimatorLayout Build(Animator animator, out int layerCount)
    {
        layerCount = 0;
        if (animator == null) return Empty;
        layerCount = animator.layerCount;
        AnimatorControllerParameter[] source = animator.parameters;
        if (source == null || source.Length == 0) return Empty;

        int count = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] == null) continue;
            if (source[i].type == AnimatorControllerParameterType.Trigger) continue;
            count++;
        }
        if (count == 0) return Empty;

        AnimatorLayout layout = new AnimatorLayout { paramCount = count };
        layout.paramHashes = new int[count];
        layout.paramTypes = new byte[count];
        int index = 0;
        for (int i = 0; i < source.Length && index < count; i++)
        {
            AnimatorControllerParameter parameter = source[i];
            if (parameter == null ||
                parameter.type == AnimatorControllerParameterType.Trigger)
                continue;
            layout.paramHashes[index] = parameter.nameHash;
            layout.paramTypes[index] = (byte)parameter.type;
            index++;
        }
        return layout;
    }

    public static AnimatorLayout Resolve(AnimatorLayout reusable,
        AnimatorParameterData[] source)
    {
        if (source == null || source.Length == 0) return Empty;
        if (reusable != null && reusable.Matches(source)) return reusable;

        int count = 0;
        for (int i = 0; i < source.Length; i++)
        {
            AnimatorParameterData parameter = source[i];
            if (parameter == null) continue;
            if (parameter.type == (int)AnimatorControllerParameterType.Trigger) continue;
            count++;
        }
        if (count == 0) return Empty;

        AnimatorLayout layout = new AnimatorLayout { paramCount = count };
        layout.paramHashes = new int[count];
        layout.paramTypes = new byte[count];
        int index = 0;
        for (int i = 0; i < source.Length && index < count; i++)
        {
            AnimatorParameterData parameter = source[i];
            if (parameter == null ||
                parameter.type == (int)AnimatorControllerParameterType.Trigger)
                continue;
            layout.paramHashes[index] = parameter.hash;
            layout.paramTypes[index] = (byte)parameter.type;
            index++;
        }
        return layout;
    }

    public bool Matches(AnimatorParameterData[] source)
    {
        if (source == null) return paramCount == 0;
        int index = 0;
        for (int i = 0; i < source.Length; i++)
        {
            AnimatorParameterData parameter = source[i];
            if (parameter == null) continue;
            if (parameter.type == (int)AnimatorControllerParameterType.Trigger) continue;
            if (index >= paramCount) return false;
            if (paramHashes[index] != parameter.hash ||
                paramTypes[index] != (byte)parameter.type)
                return false;
            index++;
        }
        return index == paramCount;
    }

    public int FindIndex(int hash, int type, int limit)
    {
        int count = Mathf.Min(paramCount, limit);
        for (int i = 0; i < count; i++)
        {
            if (paramHashes[i] == hash && paramTypes[i] == (byte)type) return i;
        }
        return -1;
    }
}

public class Frame
{
    // Transform data
    private Vector3 pos, scale;
    private Quaternion rot;
    private bool active;

    // Rigidbody, audio and particle data
    private Vector3 rigidBodyVelocity, rigidBodyAngularVelocity;
    private float particleTime;

    // Inline audio state (no per-sample AudioData allocation).
    private bool hasAudio;
    private bool audioPlaying;
    private float audioPitch = 1f;
    private float audioVolume = 1f;
    private float audioPanStereo;
    private float audioSpatialBlend;
    private float audioReverbZoneMix = 1f;

    // Portable Animator snapshot stored inline in reusable SoA arrays. The
    // parameter hash/type layout is shared through AnimatorLayout so each
    // sample only stores values.
    private AnimatorLayout animatorLayout;
    private int animatorLayerCount;
    private int animatorParamCount;
    private int[] animStateHashes = Array.Empty<int>();
    private float[] animStateTimes = Array.Empty<float>();
    private float[] animParamFloats = Array.Empty<float>();
    private int[] animParamInts = Array.Empty<int>();

    public Frame()
    {
    }

    public Frame(Vector3 position, Quaternion rotation, Vector3 scale_, bool active_)
    {
        Reset(position, rotation, scale_, active_);
    }

    /// <summary>Overwrites this reusable ring-buffer slot for a new sample.</summary>
    public void Reset(Vector3 position, Quaternion rotation, Vector3 scale_, bool active_)
    {
        pos = position;
        rot = rotation;
        scale = scale_;
        active = active_;
        rigidBodyVelocity = Vector3.zero;
        rigidBodyAngularVelocity = Vector3.zero;
        particleTime = 0f;
        hasAudio = false;
        audioPlaying = false;
        audioPitch = 1f;
        audioVolume = 1f;
        audioPanStereo = 0f;
        audioSpatialBlend = 0f;
        audioReverbZoneMix = 1f;
        animatorLayout = null;
        animatorLayerCount = 0;
        animatorParamCount = 0;
    }

    /// <summary>Copies a managed snapshot into a reused ring slot.</summary>
    internal void CopyFrom(Frame source)
    {
        if (source == null) return;

        pos = source.pos;
        rot = source.rot;
        scale = source.scale;
        active = source.active;
        rigidBodyVelocity = source.rigidBodyVelocity;
        rigidBodyAngularVelocity = source.rigidBodyAngularVelocity;
        particleTime = source.particleTime;

        hasAudio = source.hasAudio;
        audioPlaying = source.audioPlaying;
        audioPitch = source.audioPitch;
        audioVolume = source.audioVolume;
        audioPanStereo = source.audioPanStereo;
        audioSpatialBlend = source.audioSpatialBlend;
        audioReverbZoneMix = source.audioReverbZoneMix;

        animatorLayout = source.animatorLayout;
        animatorLayerCount = source.animatorLayerCount;
        animatorParamCount = source.animatorParamCount;
        CopyArray(source.animStateHashes, animatorLayerCount, ref animStateHashes);
        CopyArray(source.animStateTimes, animatorLayerCount, ref animStateTimes);
        CopyArray(source.animParamFloats, animatorParamCount, ref animParamFloats);
        CopyArray(source.animParamInts, animatorParamCount, ref animParamInts);
    }

    private static void CopyArray<T>(T[] source, int count, ref T[] destination)
    {
        if (destination == null) destination = Array.Empty<T>();
        if (source == null || count <= 0) return;
        count = Math.Min(count, source.Length);
        if (destination == null || destination.Length < count)
            destination = new T[count];
        if (count > 0) Array.Copy(source, destination, count);
    }

    public void SetRBVelocities(Vector3 velocity, Vector3 angularVelocity)
    {
        rigidBodyVelocity = velocity;
        rigidBodyAngularVelocity = angularVelocity;
    }

    public void SetAudioData(AudioData data)
    {
        if (data == null)
        {
            hasAudio = false;
            return;
        }
        hasAudio = true;
        audioPlaying = data.Playing();
        audioPitch = data.GetPitch();
        audioVolume = data.GetVolume();
        audioPanStereo = data.GetPanStereo();
        audioSpatialBlend = data.GetSpatialBlend();
        audioReverbZoneMix = data.GetReverbZoneMix();
    }

    public void SetInlineAudio(bool playing, float pitch, float volume, float panStereo,
        float spatialBlend, float reverbZoneMix)
    {
        hasAudio = true;
        audioPlaying = playing;
        audioPitch = pitch;
        audioVolume = volume;
        audioPanStereo = panStereo;
        audioSpatialBlend = spatialBlend;
        audioReverbZoneMix = reverbZoneMix;
    }

    public void SetParticleData(float time) { particleTime = time; }

    public void CaptureAnimator(Animator animator)
    {
        if (animator == null || !animator.isActiveAndEnabled || !animator.isInitialized)
            return;
        AnimatorLayout layout = AnimatorLayout.Build(animator, out int layerCount);
        CaptureAnimator(animator, layout, layerCount);
    }

    internal void CaptureAnimator(Animator animator, AnimatorLayout layout, int layerCount)
    {
        if (animator == null || !animator.isActiveAndEnabled || !animator.isInitialized ||
            layout == null)
            return;

        try
        {
            if (layerCount <= 0) layerCount = animator.layerCount;
            if (animStateHashes.Length < layerCount)
            {
                animStateHashes = new int[layerCount];
                animStateTimes = new float[layerCount];
            }
            for (int i = 0; i < layerCount; i++)
            {
                AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(i);
                animStateHashes[i] = state.fullPathHash;
                animStateTimes[i] = state.normalizedTime;
            }
            animatorLayerCount = layerCount;

            int paramCount = layout.paramCount;
            if (animParamFloats.Length < paramCount)
            {
                animParamFloats = new float[paramCount];
                animParamInts = new int[paramCount];
            }
            int[] hashes = layout.paramHashes;
            byte[] types = layout.paramTypes;
            for (int i = 0; i < paramCount; i++)
            {
                int hash = hashes[i];
                switch ((AnimatorControllerParameterType)types[i])
                {
                    case AnimatorControllerParameterType.Float:
                        animParamFloats[i] = animator.GetFloat(hash);
                        break;
                    case AnimatorControllerParameterType.Int:
                        animParamInts[i] = animator.GetInteger(hash);
                        break;
                    case AnimatorControllerParameterType.Bool:
                        animParamInts[i] = animator.GetBool(hash) ? 1 : 0;
                        break;
                }
            }
            animatorLayout = layout;
            animatorParamCount = paramCount;
        }
        catch (UnityException)
        {
            // Some animators are initialized later in their first frame. Their
            // next ACE sample will contain the state once the controller is ready.
            animatorLayout = null;
            animatorLayerCount = 0;
            animatorParamCount = 0;
        }
    }

    public void ApplyAnimator(Animator animator)
    {
        ApplyAnimator(animator, null, 0f);
    }

    /// <summary>
    /// Applies an archived Animator snapshot, interpolating within the ACE
    /// sample interval when the state is unchanged to avoid stepped animation.
    /// </summary>
    public void ApplyAnimator(Animator animator, Frame next, float alpha)
    {
        if (animator == null || !animator.isInitialized || !animator.gameObject.activeInHierarchy)
            return;

        // A gameplay wrapper may have left the Animator disabled or culled
        // (its MonoBehaviour is frozen during playback); snapshot playback
        // must still pose the rig every applied frame.
        if (!animator.enabled) animator.enabled = true;
        if (animator.cullingMode != AnimatorCullingMode.AlwaysAnimate)
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        alpha = next != null ? Mathf.Clamp01(alpha) : 0f;
        try
        {
            AnimatorLayout layout = animatorLayout;
            int paramCount = layout != null
                ? Mathf.Min(Mathf.Min(animatorParamCount, layout.paramCount),
                    Mathf.Min(animParamFloats.Length, animParamInts.Length))
                : 0;
            AnimatorLayout nextLayout = next != null ? next.animatorLayout : null;
            bool canBlend = next != null && nextLayout != null && nextLayout.paramCount > 0 &&
                            next.animatorParamCount > 0;
            bool sameLayout = canBlend && ReferenceEquals(layout, nextLayout);
            int nextParamLimit = canBlend
                ? Mathf.Min(next.animatorParamCount,
                    Mathf.Min(next.animParamFloats.Length, next.animParamInts.Length))
                : 0;

            for (int i = 0; i < paramCount; i++)
            {
                int hash = layout.paramHashes[i];
                int type = layout.paramTypes[i];
                int nextIndex = -1;
                if (canBlend)
                {
                    if (sameLayout)
                        nextIndex = i < nextParamLimit ? i : -1;
                    else
                        nextIndex = nextLayout.FindIndex(hash, type, nextParamLimit);
                }

                switch ((AnimatorControllerParameterType)type)
                {
                    case AnimatorControllerParameterType.Float:
                    {
                        float value = animParamFloats[i];
                        float nextValue = nextIndex >= 0
                            ? next.animParamFloats[nextIndex] : value;
                        animator.SetFloat(hash, Mathf.Lerp(value, nextValue, alpha));
                        break;
                    }
                    case AnimatorControllerParameterType.Int:
                    {
                        int value = animParamInts[i];
                        int nextValue = nextIndex >= 0
                            ? next.animParamInts[nextIndex] : value;
                        animator.SetInteger(hash,
                            alpha < 0.5f || nextIndex < 0 ? value : nextValue);
                        break;
                    }
                    case AnimatorControllerParameterType.Bool:
                    {
                        bool value = animParamInts[i] != 0;
                        bool nextValue = nextIndex >= 0
                            ? next.animParamInts[nextIndex] != 0 : value;
                        animator.SetBool(hash,
                            alpha < 0.5f || nextIndex < 0 ? value : nextValue);
                        break;
                    }
                }
            }

            int layers = Mathf.Min(Mathf.Min(animator.layerCount, animatorLayerCount),
                animStateHashes.Length);
            for (int i = 0; i < layers; i++)
            {
                int stateHash = animStateHashes[i];
                float normalizedTime = i < animStateTimes.Length
                    ? animStateTimes[i] : 0f;

                if (next != null && i < next.animatorLayerCount && i < next.animStateHashes.Length)
                {
                    int nextState = next.animStateHashes[i];
                    float nextTime = i < next.animStateTimes.Length
                        ? next.animStateTimes[i] : normalizedTime;
                    if (nextState == stateHash)
                    {
                        normalizedTime = Mathf.Lerp(normalizedTime, nextTime, alpha);
                    }
                    else if (alpha >= 0.5f)
                    {
                        stateHash = nextState;
                        normalizedTime = nextTime;
                    }
                }

                if (stateHash != 0)
                    animator.Play(stateHash, i, normalizedTime);
            }
            animator.Update(0f);
        }
        catch (UnityException)
        {
            // A missing/changed controller layer should not abort the replay.
        }
    }

    public FrameData Export()
    {
        FrameData data = new FrameData
        {
            position = pos,
            rotation = rot,
            scale = scale,
            active = active,
            rigidbodyVelocity = rigidBodyVelocity,
            rigidbodyAngularVelocity = rigidBodyAngularVelocity,
            particleTime = particleTime
        };

        int layers = Mathf.Min(animatorLayerCount, animStateHashes.Length);
        if (layers > 0)
        {
            int[] hashes = new int[layers];
            float[] times = new float[layers];
            Array.Copy(animStateHashes, hashes, layers);
            int timeCount = Mathf.Min(layers, animStateTimes.Length);
            if (timeCount > 0) Array.Copy(animStateTimes, times, timeCount);
            data.animatorStateHashes = hashes;
            data.animatorNormalizedTimes = times;
        }
        else
        {
            data.animatorStateHashes = Array.Empty<int>();
            data.animatorNormalizedTimes = Array.Empty<float>();
        }

        AnimatorLayout layout = animatorLayout;
        int paramCount = layout != null
            ? Mathf.Min(Mathf.Min(animatorParamCount, layout.paramCount),
                Mathf.Min(animParamFloats.Length, animParamInts.Length))
            : 0;
        if (paramCount > 0)
        {
            AnimatorParameterData[] parameters = new AnimatorParameterData[paramCount];
            for (int i = 0; i < paramCount; i++)
            {
                AnimatorParameterData parameter = new AnimatorParameterData
                {
                    hash = layout.paramHashes[i],
                    type = layout.paramTypes[i]
                };
                switch ((AnimatorControllerParameterType)layout.paramTypes[i])
                {
                    case AnimatorControllerParameterType.Float:
                        parameter.floatValue = animParamFloats[i];
                        break;
                    case AnimatorControllerParameterType.Int:
                        parameter.intValue = animParamInts[i];
                        break;
                    case AnimatorControllerParameterType.Bool:
                        parameter.boolValue = animParamInts[i] != 0;
                        break;
                }
                parameters[i] = parameter;
            }
            data.animatorParameters = parameters;
        }
        else
        {
            data.animatorParameters = Array.Empty<AnimatorParameterData>();
        }

        if (hasAudio)
        {
            data.hasAudioData = true;
            data.audioPlaying = audioPlaying;
            data.audioPitch = audioPitch;
            data.audioVolume = audioVolume;
            data.audioPanStereo = audioPanStereo;
            data.audioSpatialBlend = audioSpatialBlend;
            data.audioReverbZoneMix = audioReverbZoneMix;
        }
        return data;
    }

    public static Frame Import(FrameData data)
    {
        AnimatorLayout sharedLayout = null;
        return Import(data, ref sharedLayout);
    }

    internal static Frame Import(FrameData data, ref AnimatorLayout sharedLayout)
    {
        if (data == null) return null;

        Frame frame = new Frame();
        frame.Reset(data.position, data.rotation, data.scale, data.active);
        frame.SetRBVelocities(data.rigidbodyVelocity, data.rigidbodyAngularVelocity);
        frame.SetParticleData(data.particleTime);
        if (data.hasAudioData)
        {
            frame.SetInlineAudio(data.audioPlaying, data.audioPitch, data.audioVolume,
                data.audioPanStereo, data.audioSpatialBlend, data.audioReverbZoneMix);
        }

        int[] hashes = data.animatorStateHashes;
        int layerCount = hashes != null ? hashes.Length : 0;
        if (layerCount > 0)
        {
            frame.animStateHashes = new int[layerCount];
            frame.animStateTimes = new float[layerCount];
            Array.Copy(hashes, frame.animStateHashes, layerCount);
            float[] times = data.animatorNormalizedTimes;
            if (times != null && times.Length > 0)
                Array.Copy(times, frame.animStateTimes, Mathf.Min(layerCount, times.Length));
            frame.animatorLayerCount = layerCount;
        }

        AnimatorParameterData[] source = data.animatorParameters;
        if (source != null && source.Length > 0)
        {
            sharedLayout = AnimatorLayout.Resolve(sharedLayout, source);
            int paramCount = sharedLayout != null ? sharedLayout.paramCount : 0;
            if (paramCount > 0)
            {
                frame.animatorLayout = sharedLayout;
                frame.animatorParamCount = paramCount;
                frame.animParamFloats = new float[paramCount];
                frame.animParamInts = new int[paramCount];
                int index = 0;
                for (int i = 0; i < source.Length && index < paramCount; i++)
                {
                    AnimatorParameterData parameter = source[i];
                    if (parameter == null) continue;
                    if (parameter.type == (int)AnimatorControllerParameterType.Trigger) continue;
                    switch ((AnimatorControllerParameterType)parameter.type)
                    {
                        case AnimatorControllerParameterType.Float:
                            frame.animParamFloats[index] = parameter.floatValue;
                            break;
                        case AnimatorControllerParameterType.Int:
                            frame.animParamInts[index] = parameter.intValue;
                            break;
                        case AnimatorControllerParameterType.Bool:
                            frame.animParamInts[index] = parameter.boolValue ? 1 : 0;
                            break;
                    }
                    index++;
                }
            }
        }
        return frame;
    }

    // Getters
    public Vector3 GetPosition() { return pos; }
    public Vector3 GetScale() { return scale; }
    public Quaternion GetRotation() { return rot; }
    public bool IsActive() { return active; }
    public Vector3 GetRBVelocity() { return rigidBodyVelocity; }
    public Vector3 GetRBAngularVelocity() { return rigidBodyAngularVelocity; }
    public AudioData GetAudioData()
    {
        return hasAudio
            ? new AudioData(audioPlaying, audioPitch, audioVolume, audioPanStereo,
                audioSpatialBlend, audioReverbZoneMix)
            : null;
    }
    public bool HasAudioData => hasAudio;
    public bool AudioPlaying => audioPlaying;
    public float AudioPitch => audioPitch;
    public float AudioVolume => audioVolume;
    public float AudioPanStereo => audioPanStereo;
    public float AudioSpatialBlend => audioSpatialBlend;
    public float AudioReverbZoneMix => audioReverbZoneMix;
    public float ParticleTime() { return particleTime; }
}

} // namespace ACEReplay
