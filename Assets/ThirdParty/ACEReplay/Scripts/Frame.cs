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

public class Frame
{
    // Transform data
    private Vector3 pos, scale;
    private Quaternion rot;
    private bool active;

    // Rigidbody, audio and particle data
    private Vector3 rigidBodyVelocity, rigidBodyAngularVelocity;
    private AudioData audio;
    private float particleTime;

    // Portable Animator snapshot used by both live capture playback and saved
    // archives; Unity's non-persistent native recorder is not required.
    private int[] animatorStateHashes = Array.Empty<int>();
    private float[] animatorNormalizedTimes = Array.Empty<float>();
    private AnimatorParameterData[] animatorParameters = Array.Empty<AnimatorParameterData>();

    public Frame(Vector3 position, Quaternion rotation, Vector3 scale_, bool active_)
    {
        pos = position;
        rot = rotation;
        scale = scale_;
        active = active_;
    }

    public void SetRBVelocities(Vector3 velocity, Vector3 angularVelocity)
    {
        rigidBodyVelocity = velocity;
        rigidBodyAngularVelocity = angularVelocity;
    }

    public void SetAudioData(AudioData data) { audio = data; }
    public void SetParticleData(float time) { particleTime = time; }

    public void CaptureAnimator(Animator animator)
    {
        if (animator == null || !animator.isActiveAndEnabled || !animator.isInitialized)
            return;

        try
        {
            int layerCount = animator.layerCount;
            animatorStateHashes = new int[layerCount];
            animatorNormalizedTimes = new float[layerCount];
            for (int i = 0; i < layerCount; i++)
            {
                AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(i);
                animatorStateHashes[i] = state.fullPathHash;
                animatorNormalizedTimes[i] = state.normalizedTime;
            }

            AnimatorControllerParameter[] sourceParameters = animator.parameters;
            AnimatorParameterData[] captured = new AnimatorParameterData[sourceParameters.Length];
            int count = 0;
            for (int i = 0; i < sourceParameters.Length; i++)
            {
                AnimatorControllerParameter parameter = sourceParameters[i];
                if (parameter.type == AnimatorControllerParameterType.Trigger)
                    continue;

                AnimatorParameterData snapshot = new AnimatorParameterData
                {
                    hash = parameter.nameHash,
                    type = (int)parameter.type
                };
                switch (parameter.type)
                {
                    case AnimatorControllerParameterType.Float:
                        snapshot.floatValue = animator.GetFloat(parameter.nameHash);
                        break;
                    case AnimatorControllerParameterType.Int:
                        snapshot.intValue = animator.GetInteger(parameter.nameHash);
                        break;
                    case AnimatorControllerParameterType.Bool:
                        snapshot.boolValue = animator.GetBool(parameter.nameHash);
                        break;
                }
                captured[count++] = snapshot;
            }

            if (count == captured.Length)
            {
                animatorParameters = captured;
            }
            else
            {
                animatorParameters = new AnimatorParameterData[count];
                Array.Copy(captured, animatorParameters, count);
            }
        }
        catch (UnityException)
        {
            // Some animators are initialized later in their first frame. Their
            // next ACE sample will contain the state once the controller is ready.
        }
    }

    public void ApplyAnimator(Animator animator)
    {
        ApplyAnimator(animator, null, 0f);
    }

    /// <summary>
    /// Applies an archived Animator snapshot, interpolating within the ACE
    /// sample interval when the state is unchanged to avoid 5 Hz animation.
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
            for (int i = 0; i < animatorParameters.Length; i++)
            {
                AnimatorParameterData parameter = animatorParameters[i];
                if (parameter == null) continue;
                AnimatorParameterData nextParameter = FindParameter(next, parameter.hash,
                    parameter.type);
                float blend = nextParameter != null ? alpha : 0f;
                switch ((AnimatorControllerParameterType)parameter.type)
                {
                    case AnimatorControllerParameterType.Float:
                        animator.SetFloat(parameter.hash, Mathf.Lerp(parameter.floatValue,
                            nextParameter != null ? nextParameter.floatValue : parameter.floatValue, blend));
                        break;
                    case AnimatorControllerParameterType.Int:
                        animator.SetInteger(parameter.hash, blend < 0.5f || nextParameter == null
                            ? parameter.intValue : nextParameter.intValue);
                        break;
                    case AnimatorControllerParameterType.Bool:
                        animator.SetBool(parameter.hash, blend < 0.5f || nextParameter == null
                            ? parameter.boolValue : nextParameter.boolValue);
                        break;
                }
            }

            int layers = Mathf.Min(animator.layerCount, animatorStateHashes.Length);
            for (int i = 0; i < layers; i++)
            {
                int stateHash = animatorStateHashes[i];
                float normalizedTime = i < animatorNormalizedTimes.Length
                    ? animatorNormalizedTimes[i] : 0f;

                if (next != null && i < next.animatorStateHashes.Length)
                {
                    int nextState = next.animatorStateHashes[i];
                    float nextTime = i < next.animatorNormalizedTimes.Length
                        ? next.animatorNormalizedTimes[i] : normalizedTime;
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

    private static AnimatorParameterData FindParameter(Frame frame, int hash, int type)
    {
        if (frame == null) return null;
        for (int i = 0; i < frame.animatorParameters.Length; i++)
        {
            AnimatorParameterData candidate = frame.animatorParameters[i];
            if (candidate != null && candidate.hash == hash && candidate.type == type)
                return candidate;
        }
        return null;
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
            particleTime = particleTime,
            animatorStateHashes = animatorStateHashes ?? Array.Empty<int>(),
            animatorNormalizedTimes = animatorNormalizedTimes ?? Array.Empty<float>(),
            animatorParameters = animatorParameters ?? Array.Empty<AnimatorParameterData>()
        };

        if (audio != null)
        {
            data.hasAudioData = true;
            data.audioPlaying = audio.Playing();
            data.audioPitch = audio.GetPitch();
            data.audioVolume = audio.GetVolume();
            data.audioPanStereo = audio.GetPanStereo();
            data.audioSpatialBlend = audio.GetSpatialBlend();
            data.audioReverbZoneMix = audio.GetReverbZoneMix();
        }
        return data;
    }

    public static Frame Import(FrameData data)
    {
        if (data == null) return null;

        Frame frame = new Frame(data.position, data.rotation, data.scale, data.active);
        frame.SetRBVelocities(data.rigidbodyVelocity, data.rigidbodyAngularVelocity);
        frame.SetParticleData(data.particleTime);
        if (data.hasAudioData)
        {
            frame.SetAudioData(new AudioData(data.audioPlaying, data.audioPitch,
                data.audioVolume, data.audioPanStereo, data.audioSpatialBlend,
                data.audioReverbZoneMix));
        }
        frame.animatorStateHashes = data.animatorStateHashes ?? Array.Empty<int>();
        frame.animatorNormalizedTimes = data.animatorNormalizedTimes ?? Array.Empty<float>();
        frame.animatorParameters = data.animatorParameters ?? Array.Empty<AnimatorParameterData>();
        return frame;
    }

    // Getters
    public Vector3 GetPosition() { return pos; }
    public Vector3 GetScale() { return scale; }
    public Quaternion GetRotation() { return rot; }
    public bool IsActive() { return active; }
    public Vector3 GetRBVelocity() { return rigidBodyVelocity; }
    public Vector3 GetRBAngularVelocity() { return rigidBodyAngularVelocity; }
    public AudioData GetAudioData() { return audio; }
    public float ParticleTime() { return particleTime; }
}

} // namespace ACEReplay
