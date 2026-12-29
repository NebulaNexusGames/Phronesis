using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// RMB shield ability. Holding the button plays ShieldStart then the looping
/// ShieldHold state, releasing plays ShieldEnd. A held shield roots Love and
/// absorbs damage without reflecting it. Parries use ShieldParry or
/// ShieldPerfectParry. A fresh press opens the short guard window, and an attack
/// that lands inside it is parried. The same press arms a green perfect star if
/// it happens to be lit at that exact moment. Every accepted press starts a
/// hidden two-second activation cooldown; it does not lower the current hold.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-100)]
public class PlayerShield : MonoBehaviour
{
    private const float ParryZoomScale = 0.72f;
    /// <summary>Hidden lockout between accepted RMB shield activations.</summary>
    public const float ShieldActivationCooldown = 2f;
    private const string AnimationParameter = "ShieldAnimating";

    private static readonly int ShieldStartStateHash = Animator.StringToHash("ShieldStart");
    private static readonly int ShieldHoldStateHash = Animator.StringToHash("ShieldHold");
    private static readonly int ShieldEndStateHash = Animator.StringToHash("ShieldEnd");
    private static readonly int ShieldParryStateHash = Animator.StringToHash("ShieldParry");
    private static readonly int ShieldPerfectParryStateHash = Animator.StringToHash("ShieldPerfectParry");

    public static PlayerShield Instance { get; private set; }

    /// <summary>Remaining shield-use lockout; deliberately has no HUD indicator.</summary>
    public float ShieldCooldownRemaining => shieldCooldown;

    /// <summary>True only while the world is actually stopped by a live gameplay parry.</summary>
    public static bool WorldFrozen => Instance != null && Instance.isActiveAndEnabled &&
        !ReplayManager.IsPlaying && !DeathRunMode.Active && Instance.timeFrozen;

    /// <summary>
    /// True while RMB holds an accepted shield up. The activation cooldown does
    /// not lower the current hold; it only prevents the next fresh press.
    /// Combat reads this to block attacks.
    /// </summary>
    public static bool IsShieldHeld => Instance != null && Instance.isActiveAndEnabled &&
        !ReplayManager.IsPlaying && !DeathRunMode.Active && Instance.held;

    /// <summary>True for the whole parry (freeze + camera pullback), not only while time is stopped.</summary>
    public static bool IsParrying => Instance != null && Instance.isActiveAndEnabled &&
        !ReplayManager.IsPlaying && !DeathRunMode.Active && (Instance.parrying || Instance.timeFrozen);

    /// <summary>
    /// True when a live parry belongs to the scene being loaded. A stale
    /// DontDestroyOnLoad/static reference from the outgoing scene must not keep
    /// the new scene's clock at zero.
    /// </summary>
    internal static bool IsParryInScene(UnityEngine.SceneManagement.Scene scene)
    {
        PlayerShield shield = Instance;
        return shield != null && shield.isActiveAndEnabled &&
            shield.gameObject.scene.handle == scene.handle &&
            (shield.parrying || shield.timeFrozen);
    }

    /// <summary>True while a shield owns Love's animation, including a steady hold and its release tail.</summary>
    public bool IsAnimationActive => held || parrying || timeFrozen || animationLock > 0f ||
        hideShieldAfterAnimation || !string.IsNullOrEmpty(pendingShieldTrigger) ||
        ShieldStateOwnsAnimation();

    /// <summary>True when this shield belongs to the supplied character.</summary>
    public bool Controls(CharacterBody character) => body != null && body == character;

    /// <summary>
    /// Identifies the rig owned by a live parry. The common entity freeze must
    /// leave this rig to PlayerShield's unscaled-time parry sequence.
    /// </summary>
    internal bool IsParryAnimator(Animator candidate)
    {
        return animator != null && animator == candidate && (parrying || timeFrozen);
    }

    private bool ParryCameraSceneChanged
    {
        get
        {
            ulong activeHandle = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle.GetRawData();
            if (parrySceneHandle != ulong.MaxValue) return parrySceneHandle != activeHandle;
            return parryCamera != null && parryCamera.gameObject.scene.handle.GetRawData() != activeHandle;
        }
    }

    /// <summary>Shield animation state for one body, without affecting the boss's shared controller.</summary>
    public static bool IsAnimationActiveFor(CharacterBody character)
    {
        if (character == null || DeathRunMode.Active || ReplayManager.IsPlaying) return false;
        PlayerShield instance = Instance;
        return instance != null && instance.isActiveAndEnabled &&
               instance.Controls(character) && instance.IsAnimationActive;
    }

    /// <summary>
    /// True only while a one-shot shield clip owns the character (raise, lower,
    /// parry, including a queued trigger). A steady hold is intentionally not
    /// part of this one-shot query; full shield ownership, including a held
    /// RMB stance, is exposed by IsAnimationActiveFor.
    /// </summary>
    public bool IsActionClipActive => parrying || timeFrozen || animationLock > 0f ||
        !string.IsNullOrEmpty(pendingShieldTrigger);

    /// <summary>One-shot shield clip state for one body.</summary>
    public static bool IsActionClipActiveFor(CharacterBody character)
    {
        if (character == null || DeathRunMode.Active || ReplayManager.IsPlaying) return false;
        PlayerShield instance = Instance;
        return instance != null && instance.isActiveAndEnabled &&
               instance.Controls(character) && instance.IsActionClipActive;
    }

    /// <summary>
    /// Raised on a fresh shield press that had no parryable attack within reach.
    /// The boss reads this as shield spam and backs away from the player.
    /// </summary>
    public static event System.Action ShieldPressedWithoutAttack;

    /// <summary>The live character position, not the static Player root transform.</summary>
    private Vector3 PlayerPosition => body != null ? body.Position : transform.position;

    [Header("Ссылки")]
    [SerializeField] private Animator animator;
    [SerializeField] private CharacterBody body;
    [SerializeField] private PlayerHealth health;
    [SerializeField] private Transform shieldVisual;
    [SerializeField] private MergeController merge;

    [Header("Аниматор")]
    [SerializeField] private string heldParameter = "ShieldHeld";
    [SerializeField] private string startTrigger = "ShieldStart";
    [SerializeField] private string endTrigger = "ShieldEnd";
    [SerializeField] private string parryTrigger = "ShieldParry";
    [SerializeField] private string perfectParryTrigger = "ShieldPerfectParry";

    [Header("Парирование")]
    [Tooltip("Короткое окно (с) сразу после нажатия RMB, в котором удар ещё можно парировать. Долго зажатый щит не парирует.")]
    [SerializeField] private float parryWindow = 0.3f;
    [SerializeField] private float parryReach = 4.25f;
    [SerializeField] private float freezeDuration = 1f;

    private bool held;
    private float animationLock;
    private bool hideShieldAfterAnimation;
    private string pendingShieldTrigger;
    private float parryTimer;
    private float shieldCooldown;
    // Perfect markers armed by the CURRENT press only. A press from earlier
    // must never leave a projectile latched for a perfect parry on a later hit.
    private readonly HashSet<IParryableProjectile> armedThisPress = new HashSet<IParryableProjectile>();

    // parrying spans the whole freeze + camera pullback; timeFrozen only spans
    // the interval where Time.timeScale is actually zero.
    private bool parrying;
    private bool timeFrozen;
    private Coroutine parryRoutine;

    private IParryableProjectile pendingProjectile;
    private bool pendingPerfect;
    private AnimatorUpdateMode savedAnimatorMode;
    private float savedAnimatorSpeed = 1f;
    private bool savedAnimatorEnabled;
    private AnimatorCullingMode savedAnimatorCullingMode;
    private bool savedAnimatorApplyRootMotion;
    private bool hasSavedAnimatorState;
    private float savedTimeScale = 1f;
    private bool parryOwnsTimeScale;
    private float savedFov = -1f;
    private Camera parryCamera;
    private ulong parrySceneHandle = ulong.MaxValue;
    private bool replayExitPending;
    private bool deathCleanupDone;
    private bool restoreGameplayTimeAfterFlow;
    private bool restoreCameraAfterFlow;
    private float gameplayTimeScaleBeforeFlow = 1f;

    /// <summary>
    /// The parry runs on unscaled time so it can freeze gameplay, but pause,
    /// photo mode, the common entity freeze and replay must also suspend it.
    /// While one of those owners is active the sequence holds its current frame,
    /// the dimmer and the time stop.
    /// </summary>
    private static bool Suspended => GameFlow.Paused || GameFlow.PhotoMode ||
        GameFlow.PhotoModePaused || EntityAnimationGroup.IsFrozen ||
        EntityAnimationGroup.IsReplayActive;

    private void Awake()
    {
        Instance = this;
        ResolveReferences();
    }

    private void ResolveReferences()
    {
        if (merge == null) merge = GetComponent<MergeController>();
        if (merge == null) merge = FindAnyObjectByType<MergeController>();
        // MergeController knows which body is Love. Do not accidentally bind the
        // shield to Blu/Rose when a scene did not serialize this reference.
        if (body == null && merge != null) body = merge.Love;
        if (body == null) body = GetComponentInChildren<CharacterBody>(true);
        if (animator == null && body != null)
            animator = body.GetComponentInChildren<Animator>(true);
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (health == null) health = GetComponent<PlayerHealth>();
        if (shieldVisual == null)
        {
            Transform loveRoot = body != null ? body.transform : transform.Find("Love");
            if (loveRoot != null)
                shieldVisual = loveRoot.Find("Model/AttackPivot/ArmR/Cube (2)/WeaponMount/Shield");
            if (shieldVisual == null)
                shieldVisual = transform.Find("Love/Model/AttackPivot/ArmR/Cube (2)/WeaponMount/Shield");
        }
    }

    private void OnEnable()
    {
        ResolveReferences();
        deathCleanupDone = false;
        // ACE applies the archived pose while gameplay scripts are still
        // disabled. Re-enabling a script must not overwrite that pose with Idle.
        // The first later Update reconciles a shield that was left in the archive.
        if (ReplayManager.IsPlaying)
        {
            replayExitPending = true;
            return;
        }

        // A newly loaded scene has a new component and therefore starts with a
        // usable shield. Do not clear shieldCooldown here: disabling and
        // re-enabling the same component must not refund a parry cooldown.
        // Replay entry returns above and cannot erase an archived cooldown/state.

        // A normal re-enable must not inherit a frozen parry or a raised shield
        // pose. ACE restores scripts while IsPlaying is still true; that path
        // returns above and ReconcileReplayExit handles the archived pose later.
        if (parryRoutine != null)
        {
            StopCoroutine(parryRoutine);
            parryRoutine = null;
        }
        held = false;
        animationLock = 0f;
        hideShieldAfterAnimation = false;
        pendingShieldTrigger = null;
        parryTimer = 0f;
        armedThisPress.Clear();
        // A normal disable normally performs this cancellation already. Keep the
        // boundary safe for domain reloads and other direct enable transitions.
        CancelPendingProjectile(pendingProjectile);
        pendingProjectile = null;
        pendingPerfect = false;
        parrying = false;
        timeFrozen = false;
        parryOwnsTimeScale = false;
        hasSavedAnimatorState = false;
        if (!restoreCameraAfterFlow)
        {
            savedFov = -1f;
            parryCamera = null;
            parrySceneHandle = ulong.MaxValue;
        }
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(false);
        if (animator != null)
        {
            ResetShieldTriggers();
            SetShieldParameter(heldParameter, false);
            SetShieldParameter(AnimationParameter, false);
            // OnEnable is a normal scene/reset boundary, not a per-frame recovery
            // hack. Leave no stale shield pose behind; the next real RMB press
            // will author Start again. ACE returned above, so this cannot
            // overwrite an archived final pose.
            try
            {
                if (!EntityAnimationGroup.IsFrozen && animator.isInitialized &&
                    animator.runtimeAnimatorController != null)
                    animator.Play("Idle", 0, 0f);
            }
            catch (UnityException) { }
        }
        RestoreDeferredCameraAfterFlowCore();
    }

    private void OnDisable()
    {
        // ACE restores scripts before it clears IsPlaying. Remember the handoff
        // so the first gameplay Update can recover an archived shield pose.
        if (ReplayManager.IsPlaying) replayExitPending = true;
        CancelShieldRuntime(force: true);
    }

    /// <summary>Cancels this shield's input and animation ownership for a respawn or split.</summary>
    public void CancelForCharacter(CharacterBody character)
    {
        // ACE owns the archived pose and all runtime writes during playback.
        if (ReplayManager.IsPlaying || !Controls(character)) return;
        CancelShieldRuntime(force: true);
        ResetShieldPose();
    }

    /// <summary>Returns a hard-reset body to Idle without advancing the Animator manually.</summary>
    private void ResetShieldPose()
    {
        if (EntityAnimationGroup.IsFrozen || ReplayManager.IsPlaying || !isActiveAndEnabled ||
            animator == null || !animator.gameObject.activeInHierarchy || !animator.isInitialized ||
            animator.runtimeAnimatorController == null) return;
        ResetShieldTriggers();
        SetShieldParameter(heldParameter, false);
        SetShieldParameter(AnimationParameter, false);
        try { animator.Play("Idle", 0, 0f); }
        catch (UnityException) { }
    }

    private bool HasShieldRuntime => held || parrying || timeFrozen || animationLock > 0f ||
        hideShieldAfterAnimation || !string.IsNullOrEmpty(pendingShieldTrigger) ||
        parryRoutine != null || parryOwnsTimeScale || parryTimer > 0f ||
        restoreCameraAfterFlow || restoreGameplayTimeAfterFlow || ShieldStateOwnsAnimation();

    private static bool IsMissingProjectile(IParryableProjectile projectile)
    {
        if (projectile == null) return true;
        // Interface references do not use Unity's overloaded null operator. Check
        // the underlying component so a destroyed attack is not called again.
        return projectile is MonoBehaviour behaviour && behaviour == null;
    }

    private static void CancelPendingProjectile(IParryableProjectile projectile)
    {
        if (IsMissingProjectile(projectile)) return;
        projectile.CancelPendingParry();
    }

    private void CancelShieldRuntime(bool force = false)
    {
        if (!force && !HasShieldRuntime) return;
        bool replaying = ReplayManager.IsPlaying;
        bool parryActive = parrying || timeFrozen;
        IParryableProjectile cancelledProjectile = pendingProjectile;
        if (DeathRunMode.Active) restoreGameplayTimeAfterFlow = false;

        // ACE captures Time.timeScale before it disables gameplay scripts. If a
        // parry freeze is active, that captured value is zero. Remember the
        // gameplay value so ReconcileReplayExit can undo ACE's zero restore.
        if (!DeathRunMode.Active && (replaying || Suspended) &&
            (parryActive || timeFrozen || parryOwnsTimeScale))
        {
            // ACE, pause and photo mode can all interrupt the coroutine before
            // it gets a chance to restore the clock. Remember the pre-parry
            // value and apply it only after that owner releases the world.
            restoreGameplayTimeAfterFlow = true;
            gameplayTimeScaleBeforeFlow = savedTimeScale;
        }

        if (parryRoutine != null)
        {
            StopCoroutine(parryRoutine);
            parryRoutine = null;
        }

        if (timeFrozen || parryOwnsTimeScale)
        {
            // Never un-freeze the world while a menu or replay still owns the
            // freeze; otherwise hand back the exact scale this parry captured.
            if (DeathRunMode.Active)
            {
                // DeathSceneController owns the clock from this point on.
                restoreGameplayTimeAfterFlow = false;
            }
            else if (!replaying && !Suspended)
            {
                Time.timeScale = savedTimeScale;
                restoreGameplayTimeAfterFlow = false;
            }
            timeFrozen = false;
        }
        parryOwnsTimeScale = false;

        // Only a parry changes the animator; restore every setting it saved so
        // disabling mid-parry cannot leave an UnscaledTime/zero-speed rig. ACE
        // disables scripts before snapshotting Animator settings, so this handoff
        // must restore the pre-parry values even though playback has started.
        if (parryActive && hasSavedAnimatorState && animator != null)
        {
            try
            {
                // Do not evaluate the rig while it still has the parry's
                // unscaled/zero-speed settings. Configure first, enable last.
                animator.enabled = false;
                animator.updateMode = savedAnimatorMode;
                animator.speed = savedAnimatorSpeed > 0f ? savedAnimatorSpeed : 1f;
                animator.cullingMode = savedAnimatorCullingMode;
                animator.applyRootMotion = savedAnimatorApplyRootMotion;
                animator.enabled = savedAnimatorEnabled;
            }
            catch (UnityException)
            {
                // The rig may already be torn down with its scene.
            }
        }
        hasSavedAnimatorState = false;

        // A parry started before replay must not leave its world dimmer or
        // camera zoom active underneath ACE's replay camera. Restore those
        // gameplay effects; ACE still owns Time.timeScale and the replay pose.
        // Photo mode instead owns the lens until it exits. A camera from an
        // outgoing scene is also deferred so it can be discarded, not applied
        // to the newly active scene.
        bool cameraSceneChanged = ParryCameraSceneChanged;
        bool deferCameraRestore = cameraSceneChanged || (GameFlow.PhotoMode && !replaying);
        if (parryActive || ParryWorldDimmer.IsApplied || savedFov > 0f || parryCamera != null)
        {
            ParryWorldDimmer.Restore();
            if (DeathRunMode.Active)
            {
                // The death sequence owns its camera and must not inherit a
                // gameplay/parry lens during the transition.
                restoreCameraAfterFlow = false;
                savedFov = -1f;
                parryCamera = null;
                parrySceneHandle = ulong.MaxValue;
            }
            else if (deferCameraRestore)
            {
                restoreCameraAfterFlow = true;
            }
            else
            {
                restoreCameraAfterFlow = false;
                RestoreCameraZoom(restoreDuringReplay: replaying);
            }
        }
        parrying = false;
        held = false;
        animationLock = 0f;
        hideShieldAfterAnimation = false;
        pendingShieldTrigger = null;
        parryTimer = 0f;
        armedThisPress.Clear();

        // If disable/replay interrupted the freeze before ApplyParry, release
        // the attack's pending gate. This includes interface-only frog/roller
        // implementations, not just ParryableProjectile subclasses.
        CancelPendingProjectile(cancelledProjectile);

        pendingProjectile = null;
        pendingPerfect = false;
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(false);
        if (animator != null)
        {
            // Clear only this component's parameters. This does not enable,
            // rebind, or manually advance the Animator; ACE will apply the
            // archived parameters immediately after disabling gameplay scripts.
            try
            {
                if (animator.isInitialized &&
                    (!EntityAnimationGroup.IsFrozen || parryActive || replaying))
                {
                    ResetShieldTriggers(force: parryActive || replaying);
                    animator.SetBool(heldParameter, false);
                    animator.SetBool(AnimationParameter, false);
                }
            }
            catch (UnityException) { }
        }
    }

    /// <summary>
    /// Restores a parry camera after photo/pause/replay releases the lens.
    /// The camera and FOV are retained only when cleanup was deferred.
    /// </summary>
    internal static void RestoreDeferredCameraAfterFlow()
    {
        if (Instance != null) Instance.RestoreDeferredCameraAfterFlowCore();
    }

    private void RestoreDeferredCameraAfterFlowCore()
    {
        if (!restoreCameraAfterFlow) return;

        // Do not apply an outgoing scene's lens to Camera.main in the new scene.
        // Discard it even while ACE owns the replay camera.
        if (ParryCameraSceneChanged)
        {
            savedFov = -1f;
            parryCamera = null;
            parrySceneHandle = ulong.MaxValue;
            restoreCameraAfterFlow = false;
            return;
        }

        if (DeathRunMode.Active)
        {
            savedFov = -1f;
            parryCamera = null;
            parrySceneHandle = ulong.MaxValue;
            restoreCameraAfterFlow = false;
            return;
        }
        if (ReplayManager.IsPlaying || GameFlow.PhotoMode || GameFlow.Paused ||
            GameFlow.PhotoModePaused || EntityAnimationGroup.IsFrozen) return;

        RestoreCameraZoom();
        restoreCameraAfterFlow = false;
    }

    internal static bool RestoreDeferredGameplayTimeAfterFlow()
    {
        // The flow owners can call this even when the component is currently
        // disabled. An active parry still owns the clock and declines the
        // request; an interrupted parry has already cleared those flags.
        return Instance != null && Instance.RestoreDeferredGameplayTime();
    }

    private bool RestoreDeferredGameplayTime()
    {
        // PhotoMode's free camera suspends an *active* parry, but it must not
        // prevent a canceled parry from handing its saved gameplay clock back
        // after ACE or another flow has released the world. The other owners
        // still block restoration; PhotoMode alone only blocks an active parry.
        if (ReplayManager.IsPlaying) return false;
        if (DeathRunMode.Active)
        {
            // The death scene owns the clock after this point; do not restore a
            // stale pre-parry value when its transition finishes, even if a
            // pause/photo freeze is also present.
            restoreGameplayTimeAfterFlow = false;
            return false;
        }
        if (timeFrozen || parryOwnsTimeScale || GameFlow.Paused ||
            GameFlow.PhotoModePaused || EntityAnimationGroup.IsFrozen ||
            EntityAnimationGroup.IsReplayActive)
            return false;
        if (GameFlow.PhotoMode && parrying) return false;

        if (restoreGameplayTimeAfterFlow)
        {
            restoreGameplayTimeAfterFlow = false;
            Time.timeScale = gameplayTimeScaleBeforeFlow;
            return true;
        }

        // ParrySequence restores the gameplay clock before starting its camera
        // pullback. Pause/photo mode can then zero the clock again while the
        // coroutine is suspended. The parry still owns savedTimeScale until the
        // pullback finishes, so restore that value instead of the pause menu's
        // possibly-zero previousTimeScale.
        if (parrying)
        {
            Time.timeScale = savedTimeScale;
            return true;
        }

        return false;
    }

    private void Update()
    {
        // ACE owns input, time and Animator state during playback. OnDisable
        // performs the gameplay-effect cleanup on replay entry; Update must not
        // write a live shield trigger over an archived frame.
        if (ReplayManager.IsPlaying) return;
        if (!DeathRunMode.Active) deathCleanupDone = false;
        // Death owns the transition even when pause/photo has suspended the
        // normal shield update. Cancel runtime ownership once before honoring
        // that suspension; replay above remains the exclusive animator owner.
        if (DeathRunMode.Active)
        {
            if (!deathCleanupDone)
            {
                deathCleanupDone = true;
                RestoreDeferredGameplayTime();
                RestoreDeferredCameraAfterFlowCore();
                if (HasShieldRuntime) CancelShieldRuntime(force: true);
            }
            return;
        }
        // Pause, photo mode and the common entity freeze hold the current
        // stance and parry frame. Raw input must not release them underneath.
        if (Suspended || EntityAnimationGroup.IsFrozen) return;
        RestoreDeferredGameplayTime();
        RestoreDeferredCameraAfterFlowCore();
        if (replayExitPending)
        {
            // Keep the handoff pending while a menu/photo freeze owns the clock.
            // ReconcileReplayExit deliberately leaves the time-scale flag set in
            // this state; clearing the handoff here would strand that flag forever.
            if (Suspended) return;
            replayExitPending = false;
            ReconcileReplayExit();
            return;
        }

        // The hidden activation cooldown uses gameplay time. It starts on an
        // accepted RMB press and pauses during the parry freeze, when gameplay
        // time itself is stopped.
        if (shieldCooldown > 0f && !parrying)
            shieldCooldown = Mathf.Max(0f, shieldCooldown - Time.deltaTime);

        // These systems explicitly own the body now. Cancel the shield instead
        // of starting an End clip that would keep blocking their route/animation.
        if (DeathRunMode.Active ||
            (merge != null && (!merge.IsMerged || merge.IsTransitioning)) ||
            (body != null && (body.frozen || body.scriptedMove || body.tongueFrozen)))
        {
            if (HasShieldRuntime)
            {
                bool hardBodyReset = body != null &&
                    (DeathRunMode.Active || body.frozen || body.scriptedMove || body.tongueFrozen ||
                     (merge != null && !merge.IsMerged));
                if (hardBodyReset) CancelForCharacter(body);
                else CancelShieldRuntime();
            }
            return;
        }

        RetryShieldAnimation();
        TickAnimationLock();

        bool pressed = PlayerInput.ShieldPressed();
        bool nowHeld = PlayerInput.ShieldHeld();
        bool inputBlocked = DialogueUI.IsDialogueBlockingInput;
        if (inputBlocked) nowHeld = false;

        if (parrying)
        {
            // TryParry has already lowered the hold and given the parry clip
            // ownership. Do not turn a button held through the cooldown into a
            // new shield activation when the freeze ends.
            return;
        }

        bool canActivate = shieldCooldown <= 0f;
        if (pressed)
        {
            if (canActivate && !inputBlocked)
            {
                ReplayManager.RecordActorAction(this, "ShieldPress");
                // The parry window is opened ONLY by the press itself, never by the
                // button staying held down. The player must time the press around
                // the incoming hit; holding shield after it expires parries nothing.
                parryTimer = parryWindow;
                armedThisPress.Clear();

                // Every accepted press starts the same hidden activation cooldown.
                // It does not lower an already raised shield.
                shieldCooldown = ShieldActivationCooldown;

                // A shot that is already in reach and has a lit green marker arms
                // its perfect star for THIS press only, and tells the boss that
                // this press had a real attack to answer.
                bool nearAttack = ParryRegistry.SignalPress(PlayerPosition, parryReach, armedThisPress);
                if (!nearAttack)
                    ShieldPressedWithoutAttack?.Invoke();

                // A hold is started only by an accepted fresh press. In particular,
                // a rejected press held through the cooldown cannot activate later.
                if (nowHeld && !held) BeginHold();
            }
            else
            {
                // A press during the lockout is consumed, not queued.
                parryTimer = 0f;
                armedThisPress.Clear();
            }
        }

        if (!nowHeld && held) EndHold();

        // An accepted hold remains active while its activation cooldown runs.
        // nowHeld alone never starts a new hold; only the press branch above does.
        if (parryTimer > 0f)
        {
            parryTimer -= Time.unscaledDeltaTime;
            if (parryTimer <= 0f)
            {
                parryTimer = 0f;
                armedThisPress.Clear();
            }
        }
    }

    /// <summary>
    /// Rebuilds only the shield runtime state after ACE restores gameplay.
    /// Ordinary archived poses are left alone; a shield pose is given its normal
    /// release path so ShieldHold cannot loop forever with cleared input state.
    /// </summary>
    private void ReconcileReplayExit()
    {
        if (ReplayManager.IsPlaying || DeathRunMode.Active) return;

        RestoreDeferredGameplayTime();
        RestoreDeferredCameraAfterFlowCore();

        bool archivedHeld = false;
        if (animator != null && animator.isInitialized)
        {
            try { archivedHeld = animator.GetBool(heldParameter); }
            catch (UnityException) { }
        }

        bool shieldPose = ShieldStateOwnsAnimation();
        IParryableProjectile cancelledProjectile = pendingProjectile;
        held = false;
        parryTimer = 0f;
        armedThisPress.Clear();
        CancelPendingProjectile(cancelledProjectile);
        pendingProjectile = null;
        pendingPerfect = false;

        if (archivedHeld || shieldPose)
        {
            // EndHold also sets the release bool, queues ShieldEnd when the rig
            // is not ready, and keeps the visual alive through that recovery.
            EndHold();
        }
        else
        {
            animationLock = 0f;
            hideShieldAfterAnimation = false;
            pendingShieldTrigger = null;
            SyncAnimationParameter();
        }
    }

    private void SetShieldParameter(string parameterName, bool value)
    {
        if (animator == null || (EntityAnimationGroup.IsFrozen && !IsParryAnimator(animator))) return;
        try { animator.SetBool(parameterName, value); }
        catch (UnityException) { }
    }

    private void ResetShieldTriggers(bool force = false)
    {
        if (animator == null || !animator.isInitialized) return;
        if (EntityAnimationGroup.IsFrozen && !force && !IsParryAnimator(animator)) return;
        try
        {
            // Only the four shield triggers belong to this component. Resetting
            // every trigger here would erase a jump or attack requested on the
            // same frame and make the two systems fight over one Animator.
            animator.ResetTrigger(startTrigger);
            animator.ResetTrigger(endTrigger);
            animator.ResetTrigger(parryTrigger);
            animator.ResetTrigger(perfectParryTrigger);
        }
        catch (UnityException) { }
    }

    private void RetryShieldAnimation()
    {
        if (DeathRunMode.Active)
        {
            pendingShieldTrigger = null;
            return;
        }
        if (string.IsNullOrEmpty(pendingShieldTrigger) || Suspended || ReplayManager.IsPlaying)
            return;

        // Retry on a later normal frame. In particular, do not call Update(0f)
        // or Rebind here: either can evaluate the shared controller out of step
        // with physics and with the parry's unscaled-time sequence.
        PlayShieldAnimation(pendingShieldTrigger);
    }

    private bool ShieldStateOwnsAnimation()
    {
        if (!isActiveAndEnabled || DeathRunMode.Active || ReplayManager.IsPlaying) return false;
        if (animator == null || !animator.enabled || !animator.isInitialized) return false;
        try
        {
            // Keep ownership through the outgoing blend as well as through the
            // current state. A nominal clip timer alone can release the lock one
            // frame before Unity has finished the authored transition.
            for (int layer = 0; layer < animator.layerCount; layer++)
            {
                if (IsShieldState(animator.GetCurrentAnimatorStateInfo(layer)) ||
                    IsShieldState(animator.GetNextAnimatorStateInfo(layer))) return true;
            }
        }
        catch (UnityException)
        {
            // The Animator can be torn down while a scene is changing.
        }
        return false;
    }

    private static bool IsShieldState(AnimatorStateInfo state)
    {
        int hash = state.shortNameHash;
        return hash == ShieldStartStateHash || hash == ShieldHoldStateHash ||
            hash == ShieldEndStateHash || hash == ShieldParryStateHash ||
            hash == ShieldPerfectParryStateHash;
    }

    private void TickAnimationLock()
    {
        if (DeathRunMode.Active) animationLock = 0f;
        else if (animationLock > 0f && !Suspended && !ReplayManager.IsPlaying)
        {
            // Match the clock that actually drives this Animator. A stasis or
            // other scaled-time freeze must not expire the shield tail while
            // the clip itself is frozen; a parry uses its unscaled clock.
            bool unscaled = animator != null &&
                animator.updateMode == AnimatorUpdateMode.UnscaledTime;
            float dt = unscaled ? Time.unscaledDeltaTime : Time.deltaTime;
            animationLock = Mathf.Max(0f, animationLock - dt);
        }

        // ShieldEnd owns the shield's visibility curve. Keep the object alive
        // for the whole lowering clip; this is only a fallback for a missing or
        // interrupted Animator.
        if (hideShieldAfterAnimation && animationLock <= 0f &&
            string.IsNullOrEmpty(pendingShieldTrigger) &&
            !ShieldStateOwnsAnimation() && !held && !parrying && !timeFrozen)
        {
            if (shieldVisual != null) shieldVisual.gameObject.SetActive(false);
            hideShieldAfterAnimation = false;
        }

        // Clear the controller gate in the same update that releases ownership,
        // so movement and ordinary transitions cannot observe a stale true bool.
        SyncAnimationParameter();
    }

    private void SyncAnimationParameter()
    {
        if (animator == null || ReplayManager.IsPlaying || Suspended) return;
        // This bool is the controller's ownership gate. It is written only as
        // a parameter; the shield never enables, rebinds, or manually advances
        // the Animator to make this value take effect.
        if (!animator.enabled || !animator.isInitialized) return;
        SetShieldParameter(AnimationParameter, !DeathRunMode.Active && IsAnimationActive);
    }

    private float ClipLength(string stateName)
    {
        if (animator == null || animator.runtimeAnimatorController == null) return 0f;
        AnimationClip[] clips = animator.runtimeAnimatorController.animationClips;
        for (int i = 0; i < clips.Length; i++)
            if (clips[i] != null && clips[i].name == stateName) return clips[i].length;
        return 0f;
    }

    private bool PlayShieldAnimation(string triggerName)
    {
        if (ReplayManager.IsPlaying || Suspended || DeathRunMode.Active)
        {
            pendingShieldTrigger = triggerName;
            return false;
        }
        if (animator == null)
        {
            pendingShieldTrigger = null;
            return false;
        }
        if (EntityAnimationGroup.IsFrozen && !IsParryAnimator(animator))
        {
            pendingShieldTrigger = triggerName;
            return false;
        }
        if (!animator.enabled || animator.runtimeAnimatorController == null || !animator.isInitialized)
        {
            // Unity initializes an active Animator on its own. Keep the request
            // queued and retry on a later normal frame; never force a manual
            // Animator evaluation, enable the rig, or rebind it from input code.
            pendingShieldTrigger = triggerName;
            return false;
        }

        try
        {
            // ShieldHeld is the input side of the authored Start/Hold/End graph.
            // Set it before the trigger so the very first evaluation sees the
            // correct raise/release state.
            animator.SetBool(heldParameter, held);
            animator.SetBool(AnimationParameter, true);

            // Clear only stale shield one-shots. Locomotion and weapon triggers
            // are owned by PlayerAnimator and must not be reset here.
            ResetShieldTriggers();
            animator.SetTrigger(triggerName);

            float length = ClipLength(triggerName);
            animationLock = length > 0.01f ? length : 0.2f;
            pendingShieldTrigger = null;
            return true;
        }
        catch (UnityException)
        {
            pendingShieldTrigger = triggerName;
            animationLock = 0f;
            return false;
        }
    }

    private void BeginHold()
    {
        // Publish the input state before touching the Animator. If initialization
        // fails, RetryShieldAnimation can then replay both the bool and trigger.
        held = true;
        ReplayManager.RecordActorAction(this, "ShieldRaised");
        if (animator != null)
        {
            ReplayManager.RecordActorAction(this, "AnimationBool", heldParameter, 1f);
            ReplayManager.RecordActorAction(this, "AnimationTrigger", startTrigger);
            PlayShieldAnimation(startTrigger);
        }
        hideShieldAfterAnimation = false;
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(true);
    }

    private void EndHold()
    {
        // Match the published state to the requested release before SetTrigger.
        // A failed release remains pending and must not leave ShieldHeld true.
        held = false;
        ReplayManager.RecordActorAction(this, "ShieldLowered");
        if (animator != null)
        {
            ReplayManager.RecordActorAction(this, "AnimationBool", heldParameter, 0f);
            ReplayManager.RecordActorAction(this, "AnimationTrigger", endTrigger);
            PlayShieldAnimation(endTrigger);
        }
        // Do not hide the shield here: ShieldEnd animates its lowering and
        // visibility. TickAnimationLock hides it only if the clip cannot run.
        hideShieldAfterAnimation = true;
        if (shieldVisual != null && !parrying) shieldVisual.gameObject.SetActive(true);
    }

    /// <summary>
    /// Simple guard while holding RMB: a raised, held shield absorbs ALL damage
    /// aimed at the player from any side and lets none of it through to health.
    /// It never reflects attacks and never counts as a parry (parries happen
    /// only in TryParry, inside the short fresh-press window). Holding the
    /// shield up keeps it active and lets it soak hit after hit without cost.
    /// </summary>
    public bool BlocksFrontal(Vector3 sourcePosition)
    {
        if (!isActiveAndEnabled || ReplayManager.IsPlaying || DeathRunMode.Active) return false;
        // The active parry owns the guard through its freeze and camera pullback.
        // An accepted hold also owns it while its activation cooldown is running.
        if (!parrying && !held && parryTimer <= 0f) return false;
        if (merge != null && !merge.IsMerged) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;
        if (body == null || body.frozen || body.tongueFrozen || body.scriptedMove) return false;

        return true;
    }

    /// <summary>
    /// Called by a parryable projectile or melee lunge before it applies damage.
    /// Every parry — normal or perfect — needs a FRESH RMB press whose short
    /// parryTimer window is still running at contact. Holding RMB longer than
    /// parryWindow never parries. A perfect parry additionally needs a green
    /// star armed by this exact press. Returns true when the hit is ignored.
    /// </summary>
    public bool TryParry(IParryableProjectile projectile, Vector3 contactPoint, Vector3 sourcePosition)
    {
        if (!isActiveAndEnabled || ReplayManager.IsPlaying || Suspended || DeathRunMode.Active ||
            EntityAnimationGroup.IsFrozen || parrying || IsMissingProjectile(projectile) ||
            projectile.ParryType == ParryType.NoParry)
            return false;
        if (merge != null && !merge.IsMerged) return false;
        if (body != null && (body.frozen || body.scriptedMove || body.tongueFrozen)) return false;

        // A fresh press opens one short window. Holding the shield or relying
        // on PerfectArmed left over from an old press must never parry on hit.
        if (parryTimer <= 0f) return false;

        // A perfect-capable shot keeps the ordinary window too (a press inside
        // the window that did not catch the green star normal-parries it).
        bool perfect = projectile.ParryType == ParryType.PerfectParry
            && projectile.PerfectArmed
            && armedThisPress.Contains(projectile);

        parryTimer = 0f;
        armedThisPress.Clear();
        // The accepted press already started the shared activation cooldown.
        // Keep a fallback for a parry restored by another gameplay path.
        if (shieldCooldown <= 0f) shieldCooldown = ShieldActivationCooldown;
        // A parry ends the current hold. Another hold requires a fresh press
        // after the activation cooldown, not a button held through the freeze.
        held = false;
        parrying = true;
        ReplayManager.RecordActorAction(this, perfect ? "PerfectParry" : "Parry",
            projectile.Source != null ? projectile.Source.name : "Unknown");
        pendingProjectile = projectile;
        pendingPerfect = perfect;

        // Apply the dimmer before spawning parry FX so the new FX stay bright.
        ParryWorldDimmer.Apply(body != null ? body.transform : transform, shieldVisual);
        hideShieldAfterAnimation = false;
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(true);

        if (animator != null)
        {
            string trigger = perfect ? perfectParryTrigger : parryTrigger;
            ReplayManager.RecordActorAction(this, "AnimationTrigger", trigger);
            PlayShieldAnimation(trigger);
        }

        Color tint = perfect ? ParryableProjectile.PerfectStarColor : ParryableProjectile.BlueStarColor;
        GameplayFx.SpawnRing(contactPoint, tint, 0.35f, 2.4f, 0.35f);
        GameplayFx.SpawnSpark(contactPoint, tint, 1.3f);
        GameplayFx.Play(perfect ? "ShieldParryPerfect" : "ShieldParryNormal", 0.85f);

        if (sourcePosition.sqrMagnitude > 0.0001f && body != null)
            body.FaceTowards(sourcePosition - PlayerPosition);

        parryRoutine = StartCoroutine(ParrySequence());
        return true;
    }

    private void AbortParryForFlow()
    {
        // Do not stop the currently executing coroutine through CancelShieldRuntime;
        // clearing the handle first lets the cleanup run to completion. Death
        // owns its own reconciliation and must not leave a replay-exit request.
        replayExitPending = ReplayManager.IsPlaying && !DeathRunMode.Active;
        parryRoutine = null;
        CancelShieldRuntime(force: true);
    }

    private IEnumerator ParrySequence()
    {
        // A flow may start before the coroutine gets its first execution. Do
        // not capture live animator/clock state underneath ACE or death.
        if (ReplayManager.IsPlaying || DeathRunMode.Active)
        {
            AbortParryForFlow();
            yield break;
        }

        savedTimeScale = Time.timeScale;
        // A new accepted parry supersedes any deferred restore from an earlier
        // interrupted sequence; this sequence now owns the gameplay clock and
        // camera. The new sequence captures its own lens below.
        restoreGameplayTimeAfterFlow = false;
        restoreCameraAfterFlow = false;
        parryOwnsTimeScale = true;
        if (animator != null)
        {
            savedAnimatorEnabled = animator.enabled;
            savedAnimatorMode = animator.updateMode;
            savedAnimatorSpeed = animator.speed > 0f ? animator.speed : 1f;
            savedAnimatorCullingMode = animator.cullingMode;
            savedAnimatorApplyRootMotion = animator.applyRootMotion;
            hasSavedAnimatorState = true;
        }

        // Keep the original gameplay camera: ACE creates its own replay camera
        // before disabling this component, so Camera.main is not reliable then.
        parrySceneHandle = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle.GetRawData();
        savedFov = -1f;
        parryCamera = Camera.main;
        Camera cam = parryCamera;
        if (cam != null)
        {
            parrySceneHandle = cam.gameObject.scene.handle.GetRawData();
            savedFov = cam.fieldOfView;
        }

        // The world (including all other actors and shots) stops. Love's animator
        // keeps running on unscaled time so the parry pose is visible.
        if (!ReplayManager.IsPlaying) Time.timeScale = 0f;
        timeFrozen = true;
        if (animator != null)
        {
            animator.updateMode = AnimatorUpdateMode.UnscaledTime;
            animator.speed = savedAnimatorSpeed;
        }

        float zoomIn = Mathf.Max(0.01f, freezeDuration * 0.25f);
        float elapsed = 0f;
        while (elapsed < freezeDuration)
        {
            // Replay owns time, Animator settings and script enablement.
            if (ReplayManager.IsPlaying || DeathRunMode.Active)
            {
                AbortParryForFlow();
                yield break;
            }
            // Pause menu / photo mode freeze the parry too. The elapsed timer is
            // not advanced and the animator is stopped, so the pose stays exactly
            // where it was and the world stays stopped.
            if (Suspended)
            {
                if (animator != null) animator.speed = 0f;
                yield return null;
                continue;
            }

            if (animator != null) animator.speed = savedAnimatorSpeed;
            elapsed += Time.unscaledDeltaTime;
            ApplyZoom(cam, Mathf.Clamp01(elapsed / zoomIn));
            yield return null;
        }

        // Do not hand the world back while a menu is still open. The check and
        // the assignment happen in the same frame, so a pause started this frame
        // still keeps its zero time scale.
        while (Suspended)
        {
            if (ReplayManager.IsPlaying || DeathRunMode.Active)
            {
                AbortParryForFlow();
                yield break;
            }
            if (animator != null) animator.speed = 0f;
            yield return null;
        }

        if (ReplayManager.IsPlaying || DeathRunMode.Active)
        {
            AbortParryForFlow();
            yield break;
        }
        if (animator != null) animator.speed = savedAnimatorSpeed;

        // Resume the world BEFORE returning the reflected shot. The projectile is
        // already marked parried, so it can no longer damage the player.
        if (!ReplayManager.IsPlaying && !DeathRunMode.Active &&
            !GameFlow.Paused && !GameFlow.PhotoModePaused)
            Time.timeScale = savedTimeScale;
        parryOwnsTimeScale = false;
        timeFrozen = false;
        if (animator != null)
        {
            animator.updateMode = savedAnimatorMode;
            animator.cullingMode = savedAnimatorCullingMode;
            animator.applyRootMotion = savedAnimatorApplyRootMotion;
        }
        hasSavedAnimatorState = false;

        IParryableProjectile projectile = pendingProjectile;
        bool perfect = pendingPerfect;
        pendingProjectile = null;
        pendingPerfect = false;

        if (!IsMissingProjectile(projectile)) projectile.ApplyParry(perfect);
        if (perfect && health != null) health.FullRestore();
        ParryWorldDimmer.Restore();
        // The parry clip still owns the shield during the camera pullback.
        // Hide it only after that clip (or its fallback lock) has finished.
        if (!held) hideShieldAfterAnimation = true;

        // Ease the camera back out after the parry animation.
        float zoomOut = Mathf.Max(0.01f, freezeDuration * 0.45f);
        float t = 0f;
        while (t < zoomOut)
        {
            if (ReplayManager.IsPlaying || DeathRunMode.Active)
            {
                AbortParryForFlow();
                yield break;
            }
            if (Suspended)
            {
                if (animator != null) animator.speed = 0f;
                yield return null;
                continue;
            }

            if (animator != null) animator.speed = savedAnimatorSpeed;
            t += Time.unscaledDeltaTime;
            ApplyZoom(cam, 1f - Mathf.Clamp01(t / zoomOut));
            yield return null;
        }

        if (animator != null) animator.speed = savedAnimatorSpeed;
        RestoreCameraZoom();

        parrying = false;
        parryRoutine = null;
    }

    private void ApplyZoom(Camera cam, float amount)
    {
        if (ReplayManager.IsPlaying || cam == null || savedFov <= 0f) return;
        float eased = amount * amount * (3f - 2f * amount);
        cam.fieldOfView = Mathf.Lerp(savedFov, savedFov * ParryZoomScale, eased);
    }

    private void RestoreCameraZoom(bool restoreDuringReplay = false)
    {
        Camera cam = parryCamera;
        // savedFov is only positive when this sequence captured a camera. If
        // that camera was destroyed, never substitute Camera.main from another
        // scene (or a recreated camera) with the stale parry FOV.
        if (ParryCameraSceneChanged || (savedFov > 0f && cam == null))
        {
            savedFov = -1f;
            parryCamera = null;
            parrySceneHandle = ulong.MaxValue;
            restoreCameraAfterFlow = false;
            return;
        }
        if ((!ReplayManager.IsPlaying || restoreDuringReplay) && savedFov > 0f && cam != null)
            cam.fieldOfView = savedFov;
        savedFov = -1f;
        parryCamera = null;
        parrySceneHandle = ulong.MaxValue;
        if (ReplayManager.IsPlaying && !restoreDuringReplay) return;

        // The parry changed the lens while the shared building/dialogue zoom was
        // suspended. Re-apply its factor so the camera cannot stay at the parry
        // FOV (or at a stale baseline) after the hit. Do not touch the shared
        // gameplay camera rig while ACE's replay camera is active.
        if (!ReplayManager.IsPlaying) BuildingCameraZoom.ReapplyCurrentFactor();
    }
}
