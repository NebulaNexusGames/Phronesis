using System.Collections.Generic;
using UnityEngine;

/// <summary>Independent owners of the shared live-animation freeze.</summary>
public enum EntityAnimationFreezeOwner
{
    Legacy,
    PauseMenu,
    PhotoMode
}

/// <summary>
/// Shared animation freeze for gameplay entities. Discovery includes every
/// loaded Animator and legacy Animation, which covers players, bosses, mobs,
/// the Keeper and the Mapper without reparenting or disabling their physics.
/// Original component states are captured when each component is discovered.
/// </summary>
[DefaultExecutionOrder(1000)]
public sealed class EntityAnimationGroup : MonoBehaviour
{
    private sealed class AnimatorEntry
    {
        public Animator Animator;
        public float Speed;
        public bool Enabled;
        public AnimatorUpdateMode UpdateMode;
        public AnimatorCullingMode CullingMode;
        public bool ApplyRootMotion;
    }

    private sealed class LegacyAnimationEntry
    {
        public Animation Animation;
        public bool Enabled;
    }

    private static EntityAnimationGroup instance;
    private static bool frozen;
    private static readonly HashSet<EntityAnimationFreezeOwner> frozenOwners =
        new HashSet<EntityAnimationFreezeOwner>();

    private readonly List<AnimatorEntry> animators = new List<AnimatorEntry>();
    private readonly List<LegacyAnimationEntry> legacyAnimations = new List<LegacyAnimationEntry>();
    private float nextDiscovery;
    private bool replayBypass;

    // This is the effective gameplay freeze, including pause/photo flow and
    // ACE's suspension of live gameplay. It does not mean that the registry may
    // write Animator settings: ACE owns those settings while replay is active.
    public static bool IsFrozen => frozen || ReplayOwnsAnimation ||
        GameFlow.Paused || GameFlow.PhotoModePaused;
    public static bool IsReplayActive => ReplayOwnsAnimation;

    private static bool ReplayOwnsAnimation => ReplayManager.IsPlaying ||
        ACEReplayIntegration.IsPlaying || ACEReplayIntegration.BlocksPauseMenu;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        EntityAnimationGroup old = instance;
        instance = null;
        frozen = false;
        frozenOwners.Clear();
        if (old != null)
        {
            old.RestoreAll();
            old.replayBypass = false;
            Destroy(old.gameObject);
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        EnsureInstance();
    }

    private static void EnsureInstance()
    {
        if (instance != null) return;
        GameObject host = new GameObject("[EntityAnimationGroup]");
        Object.DontDestroyOnLoad(host);
        instance = host.AddComponent<EntityAnimationGroup>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(this);
            return;
        }
        instance = this;
    }

    /// <summary>
    /// Legacy single-owner API. New flow code uses <see cref="SyncFlowFrozen"/>
    /// so pause and photo mode cannot release each other's freeze.
    /// </summary>
    public static void SetFrozen(bool value)
    {
        SetFrozen(value, EntityAnimationFreezeOwner.Legacy);
    }

    /// <summary>Freezes or restores one independent owner of the common group.</summary>
    public static void SetFrozen(bool value, EntityAnimationFreezeOwner owner)
    {
        EnsureInstance();
        if (instance != null) instance.ApplyFrozenState(value, owner);
    }

    /// <summary>
    /// Reconciles the pause-menu and photo-mode owners from the global flow
    /// flags. Other owners (for example a legacy caller) remain independent.
    /// </summary>
    public static void SyncFlowFrozen()
    {
        EnsureInstance();
        if (instance != null)
            instance.ApplyFlowFrozenState(GameFlow.Paused, GameFlow.PhotoModePaused);
    }

    /// <summary>
    /// Drops flow owners during a scene/replay handoff without changing the
    /// flags owned by ACE. Replay still owns the actual components meanwhile.
    /// </summary>
    public static void ClearFlowFrozen()
    {
        EnsureInstance();
        if (instance != null) instance.ApplyFlowFrozenState(false, false);
    }

    private void ApplyFlowFrozenState(bool pauseMenu, bool photoMode)
    {
        if (pauseMenu) frozenOwners.Add(EntityAnimationFreezeOwner.PauseMenu);
        else frozenOwners.Remove(EntityAnimationFreezeOwner.PauseMenu);
        if (photoMode) frozenOwners.Add(EntityAnimationFreezeOwner.PhotoMode);
        else frozenOwners.Remove(EntityAnimationFreezeOwner.PhotoMode);
        ReconcileFrozenState();
    }

    private void ApplyFrozenState(bool value, EntityAnimationFreezeOwner owner)
    {
        if (value) frozenOwners.Add(owner);
        else frozenOwners.Remove(owner);
        ReconcileFrozenState();
    }

    private void ReconcileFrozenState()
    {
        frozen = frozenOwners.Count > 0;
        if (ReplayOwnsAnimation)
        {
            // Keep the requested owners and original snapshots, but do not
            // restore or disable components behind ACE. Update reconciles the
            // registry when replay releases its Animator ownership.
            replayBypass = true;
            return;
        }

        replayBypass = false;
        if (frozen)
        {
            // Discover before changing component state. Existing entries keep
            // their original snapshots; newly discovered rigs are captured
            // before this freeze changes their speed or enabled state.
            Discover();
            nextDiscovery = Time.unscaledTime + 0.5f;
            ApplyFrozen();
        }
        else
        {
            RestoreAll();
        }
    }

    private void Update()
    {
        bool replayOwnsAnimation = ReplayOwnsAnimation;
        if (replayOwnsAnimation != replayBypass)
        {
            replayBypass = replayOwnsAnimation;
            if (!replayBypass)
            {
                // ACE has restored its own runtime state. Reapply the requested
                // live freeze, or restore the snapshots captured before it.
                if (frozen)
                {
                    Discover();
                    ApplyFrozen();
                }
                else RestoreAll();
            }
            // On replay entry, leave component states alone. ACE enables and
            // writes the archived poses itself; touching them here can race it.
        }

        if (!frozen || replayBypass) return;
        if (Time.unscaledTime >= nextDiscovery)
        {
            nextDiscovery = Time.unscaledTime + 0.5f;
            Discover();
        }
        // Some gameplay scripts write Animator speed or legacy Animation state
        // every frame. Reassert the freeze without changing the current pose.
        ApplyFrozen();
    }

    private void Discover()
    {
        PruneEntries();

        // Include inactive objects as well: a mob or party member can be
        // temporarily deactivated by MobHealth and must still be restored
        // correctly when it becomes active again.
        Animator[] rigs = Object.FindObjectsByType<Animator>(FindObjectsInactive.Include);
        for (int i = 0; i < rigs.Length; i++) RegisterAnimator(rigs[i]);

        Animation[] legacy = Object.FindObjectsByType<Animation>(FindObjectsInactive.Include);
        for (int i = 0; i < legacy.Length; i++) RegisterLegacyAnimation(legacy[i]);
    }

    private static bool IsShieldParryAnimator(Animator animator)
    {
        PlayerShield shield = PlayerShield.Instance;
        return shield != null && shield.IsParryAnimator(animator);
    }

    private void RegisterAnimator(Animator animator)
    {
        if (animator == null || IsShieldParryAnimator(animator)) return;
        for (int i = 0; i < animators.Count; i++)
            if (animators[i].Animator == animator) return;

        animators.Add(new AnimatorEntry
        {
            Animator = animator,
            Speed = animator.speed,
            Enabled = animator.enabled,
            UpdateMode = animator.updateMode,
            CullingMode = animator.cullingMode,
            ApplyRootMotion = animator.applyRootMotion
        });
    }

    private void RegisterLegacyAnimation(Animation animation)
    {
        if (animation == null) return;
        for (int i = 0; i < legacyAnimations.Count; i++)
            if (legacyAnimations[i].Animation == animation) return;

        legacyAnimations.Add(new LegacyAnimationEntry
        {
            Animation = animation,
            Enabled = animation.enabled
        });
    }

    private void ApplyFrozen()
    {
        if (!frozen) return;
        for (int i = 0; i < animators.Count; i++)
        {
            Animator animator = animators[i].Animator;
            if (animator == null || IsShieldParryAnimator(animator)) continue;
            try
            {
                animator.speed = 0f;
                animator.enabled = false;
            }
            catch (UnityException) { }
        }
        for (int i = 0; i < legacyAnimations.Count; i++)
        {
            Animation animation = legacyAnimations[i].Animation;
            if (animation == null) continue;
            try { animation.enabled = false; }
            catch (UnityException) { }
        }
    }

    private void PruneEntries()
    {
        for (int i = animators.Count - 1; i >= 0; i--)
            if (animators[i].Animator == null) animators.RemoveAt(i);
        for (int i = legacyAnimations.Count - 1; i >= 0; i--)
            if (legacyAnimations[i].Animation == null) legacyAnimations.RemoveAt(i);
    }

    private void RestoreComponents()
    {
        for (int i = 0; i < animators.Count; i++)
        {
            AnimatorEntry entry = animators[i];
            if (entry.Animator == null || IsShieldParryAnimator(entry.Animator)) continue;
            try
            {
                // Configure while disabled, then enable last. Enabling first can
                // evaluate a frame with the freeze's zero speed or update mode.
                entry.Animator.enabled = false;
                entry.Animator.speed = entry.Speed;
                entry.Animator.updateMode = entry.UpdateMode;
                entry.Animator.cullingMode = entry.CullingMode;
                entry.Animator.applyRootMotion = entry.ApplyRootMotion;
                entry.Animator.enabled = entry.Enabled;
            }
            catch (UnityException) { }
        }
        for (int i = 0; i < legacyAnimations.Count; i++)
        {
            LegacyAnimationEntry entry = legacyAnimations[i];
            if (entry.Animation == null) continue;
            try { entry.Animation.enabled = entry.Enabled; }
            catch (UnityException) { }
        }
    }

    private void RestoreAll()
    {
        RestoreComponents();
        animators.Clear();
        legacyAnimations.Clear();
        nextDiscovery = 0f;
    }

    private void OnDestroy()
    {
        if (instance != this) return;
        RestoreAll();
        instance = null;
        frozen = false;
        frozenOwners.Clear();
        replayBypass = false;
    }
}
