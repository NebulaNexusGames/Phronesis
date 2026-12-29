using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

/// <summary>
/// Shared Animator helpers for direct state playback in live gameplay.
/// Parameter/trigger layouts are cached per Animator (and rebuilt when its
/// controller changes), so frequent paths never allocate animator.parameters.
/// Every direct Play resets stale triggers and evaluates the first frame
/// immediately once the Animator is ready; this prevents an AnyState trigger
/// from cutting in. Callers can retry a requested state while Unity is still
/// initializing the rig, without repeatedly rebinding it.
/// </summary>
public static class AnimatorSafety
{
    private sealed class ParameterCache
    {
        public RuntimeAnimatorController controller;
        public int layerCount;
        public int parameterCount;
        public int[] hashes = System.Array.Empty<int>();
        public byte[] types = System.Array.Empty<byte>();
        public int[] triggerHashes = System.Array.Empty<int>();
        public string[] triggerNames = System.Array.Empty<string>();
    }

    private static readonly ConditionalWeakTable<Animator, ParameterCache> Caches =
        new ConditionalWeakTable<Animator, ParameterCache>();

    private static ParameterCache GetCache(Animator animator)
    {
        if (!Caches.TryGetValue(animator, out ParameterCache cache))
        {
            cache = new ParameterCache();
            Caches.Add(animator, cache);
        }

        RuntimeAnimatorController controller = animator.runtimeAnimatorController;
        int layerCount = animator.layerCount;
        int parameterCount = animator.parameterCount;
        if (cache.controller == controller &&
            cache.layerCount == layerCount &&
            cache.parameterCount == parameterCount)
            return cache;

        AnimatorControllerParameter[] parameters = null;
        try
        {
            parameters = animator.parameters;
        }
        catch (UnityException)
        {
            parameters = null;
        }

        int count = 0;
        int triggerCount = 0;
        if (parameters != null)
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                AnimatorControllerParameter parameter = parameters[i];
                if (parameter == null) continue;
                if (parameter.type == AnimatorControllerParameterType.Trigger)
                    triggerCount++;
                else
                    count++;
            }
        }

        int[] hashes = count > 0 ? new int[count] : System.Array.Empty<int>();
        byte[] types = count > 0 ? new byte[count] : System.Array.Empty<byte>();
        int[] triggerHashes = triggerCount > 0
            ? new int[triggerCount] : System.Array.Empty<int>();
        string[] triggerNames = triggerCount > 0
            ? new string[triggerCount] : System.Array.Empty<string>();
        int index = 0;
        int triggerIndex = 0;
        if (parameters != null)
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                AnimatorControllerParameter parameter = parameters[i];
                if (parameter == null) continue;
                if (parameter.type == AnimatorControllerParameterType.Trigger)
                {
                    triggerHashes[triggerIndex] = parameter.nameHash;
                    triggerNames[triggerIndex] = parameter.name;
                    triggerIndex++;
                    continue;
                }
                hashes[index] = parameter.nameHash;
                types[index] = (byte)parameter.type;
                index++;
            }
        }

        cache.controller = controller;
        cache.layerCount = layerCount;
        cache.parameterCount = parameterCount;
        cache.hashes = hashes;
        cache.types = types;
        cache.triggerHashes = triggerHashes;
        cache.triggerNames = triggerNames;
        return cache;
    }

    /// <summary>
    /// Makes sure the Animator is enabled and initialized. Screens out missing
    /// controllers and inactive/broken rigs without throwing.
    ///
    /// Do not call Rebind here. Unity initializes an active Animator on its own;
    /// rebinding on every update can continually reset a rig whose isInitialized
    /// flag has not turned true yet, leaving it on the bind pose. Callers that
    /// need to queue an action keep it pending until the normal initialization
    /// completes instead of losing the first input.
    /// </summary>
    public static bool EnsureReady(Animator animator)
    {
        if (animator == null || EntityAnimationGroup.IsFrozen) return false;
        try
        {
            if (!animator.enabled) animator.enabled = true;
            if (animator.runtimeAnimatorController == null) return false;
            return animator.isInitialized;
        }
        catch (UnityException)
        {
            return false;
        }
    }

    private static bool IsShieldTrigger(string triggerName)
    {
        return triggerName == "ShieldStart" || triggerName == "ShieldEnd" ||
            triggerName == "ShieldParry" || triggerName == "ShieldPerfectParry";
    }

    /// <summary>Resets every trigger parameter using the cached hash list.</summary>
    public static void ResetTriggers(Animator animator)
    {
        ResetTriggers(animator, false);
    }

    private static void ResetTriggers(Animator animator, bool preserveShieldTriggers)
    {
        if (EntityAnimationGroup.IsFrozen || animator == null) return;
        ParameterCache cache = GetCache(animator);
        int[] hashes = cache.triggerHashes;
        for (int i = 0; i < hashes.Length; i++)
        {
            // Locomotion and weapon actions share the controller with the shield.
            // Resetting those actions must not erase a shield action queued in
            // the same frame; PlayerShield clears its own triggers explicitly.
            if (preserveShieldTriggers && IsShieldTrigger(cache.triggerNames[i])) continue;
            animator.ResetTrigger(hashes[i]);
        }
    }

    /// <summary>Resets one trigger without disturbing unrelated parameters.</summary>
    public static void ResetTrigger(Animator animator, string triggerName)
    {
        if (EntityAnimationGroup.IsFrozen || animator == null || string.IsNullOrEmpty(triggerName)) return;
        try { animator.ResetTrigger(triggerName); }
        catch (UnityException) { }
    }

    /// <summary>Clears triggers, bools, ints and floats before a fresh pose.</summary>
    public static void ResetAllParameters(Animator animator)
    {
        if (EntityAnimationGroup.IsFrozen || animator == null) return;
        if (!EnsureReady(animator)) return;
        ParameterCache cache = GetCache(animator);
        int[] hashes = cache.hashes;
        byte[] types = cache.types;
        for (int i = 0; i < hashes.Length; i++)
        {
            switch ((AnimatorControllerParameterType)types[i])
            {
                case AnimatorControllerParameterType.Bool:
                    animator.SetBool(hashes[i], false);
                    break;
                case AnimatorControllerParameterType.Int:
                    animator.SetInteger(hashes[i], 0);
                    break;
                case AnimatorControllerParameterType.Float:
                    animator.SetFloat(hashes[i], 0f);
                    break;
            }
        }
        int[] triggerHashes = cache.triggerHashes;
        for (int i = 0; i < triggerHashes.Length; i++)
            animator.ResetTrigger(triggerHashes[i]);
    }

    /// <summary>
    /// Forces a named state on the layer, resetting stale one-shot triggers
    /// first and evaluating frame zero immediately. Returns false when there is
    /// no usable controller.
    /// </summary>
    public static bool Play(Animator animator, string stateName, int layer = 0,
        float normalizedTime = 0f, bool resetTriggers = true)
    {
        if (EntityAnimationGroup.IsFrozen) return false;
        if (animator == null || string.IsNullOrEmpty(stateName)) return false;
        if (!EnsureReady(animator)) return false;

        try
        {
            if (resetTriggers) ResetTriggers(animator);
            animator.Play(stateName, layer, normalizedTime);
            animator.Update(0f);
            return true;
        }
        catch (UnityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Plays a state when it is not a trigger parameter, otherwise clears old
    /// one-shots, triggers it and evaluates once (shop seller / legacy callers).
    /// </summary>
    public static bool PlayTriggerOrState(Animator animator, string name)
    {
        if (EntityAnimationGroup.IsFrozen) return false;
        if (animator == null || string.IsNullOrEmpty(name)) return false;
        if (!EnsureReady(animator)) return false;

        try
        {
            ParameterCache cache = GetCache(animator);
            string[] names = cache.triggerNames;
            for (int i = 0; i < names.Length; i++)
            {
                if (names[i] != name) continue;
                ResetTriggers(animator);
                animator.SetTrigger(cache.triggerHashes[i]);
                animator.Update(0f);
                return true;
            }
            ResetTriggers(animator);
            animator.Play(name, 0, 0f);
            animator.Update(0f);
            return true;
        }
        catch (UnityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sets the given trigger and (optionally) updates immediately. By default
    /// older one-shots are cleared; shield code can preserve unrelated triggers
    /// by clearing its own triggers and passing resetOtherTriggers: false.
    /// Gameplay actions can preserve shield triggers while clearing their own
    /// stale one-shots with preserveShieldTriggers: true.
    /// </summary>
    public static bool SetTrigger(Animator animator, string triggerName,
        bool updateImmediately = false, bool resetOtherTriggers = true,
        bool preserveShieldTriggers = false)
    {
        if (EntityAnimationGroup.IsFrozen) return false;
        if (animator == null || string.IsNullOrEmpty(triggerName)) return false;
        if (!EnsureReady(animator)) return false;

        try
        {
            if (resetOtherTriggers) ResetTriggers(animator, preserveShieldTriggers);
            else animator.ResetTrigger(triggerName);
            animator.SetTrigger(triggerName);
            if (updateImmediately) animator.Update(0f);
            return true;
        }
        catch (UnityException)
        {
            return false;
        }
    }

    /// <summary>Resets a cached Animator back to the authored idle frame.</summary>
    public static void PlayIdle(Animator animator, string idleState = "Idle")
    {
        Play(animator, idleState, 0, 0f, true);
    }

    /// <summary>True when the controller declares a parameter with this name.</summary>
    public static bool HasParameter(Animator animator, string parameterName)
    {
        if (animator == null || string.IsNullOrEmpty(parameterName)) return false;
        // This is a query, not a request to enable or evaluate the rig. In
        // particular ACE replay disables live scripts and owns Animator writes;
        // freezing must not make a real trigger look like a missing parameter.
        try
        {
            int hash = Animator.StringToHash(parameterName);
            ParameterCache cache = GetCache(animator);
            int[] triggers = cache.triggerHashes;
            for (int i = 0; i < triggers.Length; i++)
                if (triggers[i] == hash) return true;
            int[] hashes = cache.hashes;
            for (int i = 0; i < hashes.Length; i++)
                if (hashes[i] == hash) return true;
        }
        catch (UnityException) { }
        return false;
    }

    /// <summary>True when the given layer is currently in the named state.</summary>
    public static bool IsPlayingState(Animator animator, string stateName, int layer = 0)
    {
        if (animator == null || string.IsNullOrEmpty(stateName)) return false;
        // Read the current pose without enabling or rebinding it. Callers use
        // this to decide whether a gameplay write is safe during a freeze or
        // while ACE owns the Animator.
        try
        {
            if (layer < 0 || layer >= animator.layerCount) return false;
            AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(layer);
            // IsName expects a layer-qualified path on current Unity versions.
            // shortNameHash is the corresponding hash without the layer name.
            return state.shortNameHash == Animator.StringToHash(stateName) ||
                state.IsName("Base Layer." + stateName);
        }
        catch (UnityException)
        {
            return false;
        }
    }

    /// <summary>Recovers the rig before writing a bool parameter.</summary>
    public static bool SetBool(Animator animator, string parameterName, bool value,
        bool resetTriggers = false)
    {
        if (EntityAnimationGroup.IsFrozen) return false;
        if (animator == null || string.IsNullOrEmpty(parameterName)) return false;
        if (!EnsureReady(animator)) return false;
        try
        {
            if (resetTriggers) ResetTriggers(animator);
            animator.SetBool(parameterName, value);
            return true;
        }
        catch (UnityException)
        {
            return false;
        }
    }

    /// <summary>Recovers the rig before writing a float parameter.</summary>
    public static bool SetFloat(Animator animator, string parameterName, float value)
    {
        if (EntityAnimationGroup.IsFrozen) return false;
        if (animator == null || string.IsNullOrEmpty(parameterName)) return false;
        if (!EnsureReady(animator)) return false;
        try
        {
            animator.SetFloat(parameterName, value);
            return true;
        }
        catch (UnityException)
        {
            return false;
        }
    }
}
