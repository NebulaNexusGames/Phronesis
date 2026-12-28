using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(CharacterBody))]
public class PlayerAnimator : MonoBehaviour
{
    [Header("Аниматор")]
    [SerializeField] private Animator animator;

    [Header("Имена параметров")]
    [SerializeField] private string groundParam = "Grounded";
    [SerializeField] private string speedParam = "Speed";
    [SerializeField] private string crouchParam = "Crouch";
    [SerializeField] private string dashParam = "Dash";
    [SerializeField] private string verticalParam = "VerticalSpeed";

    [Header("Названия триггеров")]
    [SerializeField] private string jumpTrigger = "Jump";
    [SerializeField] private string landTrigger = "Land";
    [SerializeField] private string hardLandTrigger = "HardLand";
    [SerializeField] private string swordTrigger = "Sword";
    [SerializeField] private string swordUpTrigger = "SwordUp";
    [SerializeField] private string swordDownTrigger = "SwordDown";

    [Header("Интеракции")]
    [Tooltip("Состояния слияния и разделения. В контроллере у них нет переходов, поэтому они запускаются напрямую, а возврат в Idle делает вызывающий код.")]
    [SerializeField] private string mergeState = "Merge";
    [SerializeField] private string unmergeState = "UnMerge";
    // Длительности-заглушки: используются, только если клипов в контроллере нет.
    [SerializeField] private float mergeDuration = 0.8f;
    [SerializeField] private float splitDuration = 0.8f;

    [Header("Долгий простой")]
    [Tooltip("Сколько секунд без движения и без нажатий нужно, чтобы включить LongIdle1.")]
    [SerializeField] private float longIdleDelay = 30f;
    [SerializeField] private string longIdleStartState = "LongIdle1Start";
    [SerializeField] private string longIdleLoopState = "LongIdle1";
    [SerializeField] private string longIdleEndState = "LongIdle1End";

    [Header("Пороги")]
    // A full-height jump lands at roughly 31 m/s with the controller's current
    // physics. Anything slower is a normal Land; only a fall from higher than a
    // maximum jump may trigger HardLand.
    [SerializeField] private float hardLandThreshold = 34f;
    [SerializeField] private float jumpTriggerVy = 0.2f;

    private CharacterBody body;
    private bool wasGrounded;
    private float lastVy;

    private bool wasDashing;
    private float footstepTimer;
    private int footstepIndex;

    private bool interactLock;
    private float lockTimer;
    private float attackAnimLock;

    private bool dialLock;
    private bool modelHidden;
    private float hideModelTimer;
    private bool hammerFallLock;
    private bool stunLock;
    private bool healLock;
    private float healLoopTimer;
    private float healEndTimer;
    private float crashTimer;

    [Header("Хил")]
    [SerializeField] private string healStartState = "HealStart";
    [SerializeField] private string healLoopState = "Heal";
    [SerializeField] private string healEndState = "HealEnd";

    private enum LongIdlePhase { None, Starting, Looping, Ending }

    private LongIdlePhase longIdlePhase;
    private ControlLayout longIdleLayout = ControlLayout.None;
    private float longIdleIdleTimer;
    private float longIdlePhaseTimer;
    private bool longIdleInterrupted;
    private PlayerInventory inventory;

    /// <summary>True while LongIdle1Start, LongIdle1 or LongIdle1End owns the character.</summary>
    public bool IsLongIdleActive => longIdlePhase != LongIdlePhase.None;

    public bool IsInteracting => interactLock || dialLock || IsLongIdleActive;

    /// <summary>True while an attack clip still owns the character.</summary>
    public bool IsAttackLocked => dialLock || attackAnimLock > 0f;

    private bool HasController => animator != null && animator.runtimeAnimatorController != null;

    // The boss also uses PlayerAnimator and Love.controller. Only suppress its
    // triggers when this particular body is the one owned by PlayerShield.
    private bool ShieldOwnsAnimation => PlayerShield.IsAnimationActiveFor(body);

    private void Awake()
    {
        body = GetComponent<CharacterBody>();
        if (animator == null) animator = GetComponentInChildren<Animator>();
        if (!HasController)
            Debug.LogWarning("[PlayerAnimator] Love.controller is not assigned. Animations will not play.", this);
    }

    private void OnEnable()
    {
        if (body == null) body = GetComponent<CharacterBody>();
        if (animator == null) animator = GetComponentInChildren<Animator>(true);

        // Re-entering gameplay (respawn, merge split, or leaving replay) must
        // never inherit a long-idle, heal, crash or direct hammer pose.
        CancelLongIdle();
        interactLock = false;
        lockTimer = 0f;
        attackAnimLock = 0f;
        dialLock = false;
        hideModelTimer = 0f;
        hammerFallLock = false;
        stunLock = false;
        healLock = false;
        healLoopTimer = 0f;
        healEndTimer = 0f;
        crashTimer = 0f;
        wasGrounded = false;
        wasDashing = false;
        lastVy = 0f;
        footstepTimer = 0f;
        if (modelHidden)
        {
            modelHidden = false;
            if (body != null) body.SetModelVisible(true);
        }

        if (HasController)
        {
            AnimatorSafety.PlayIdle(animator);
            HideWeaponVisuals();
        }
    }

    private void OnDisable()
    {
        CancelLongIdle();
        crashTimer = 0f;
    }

    /// <summary>
    /// Clears a half-finished attack/merge/death pose and starts the character
    /// from the authored idle frame. Called before hiding a body and again when
    /// Love/Blu/Rose becomes active, so a held weapon cannot survive a split,
    /// death or revive.
    /// </summary>
    public void ResetForRespawn()
    {
        CancelLongIdle();

        interactLock = false;
        lockTimer = 0f;
        attackAnimLock = 0f;
        dialLock = false;
        hideModelTimer = 0f;
        hammerFallLock = false;
        stunLock = false;
        healLock = false;
        healLoopTimer = 0f;
        healEndTimer = 0f;
        crashTimer = 0f;

        if (body != null)
        {
            body.attackMoveLock = 0f;
            body.attackFacingLock = 0f;
            body.dashing = false;
            body.dashTimer = 0f;
            body.dashQueued = false;
            body.jumpQueued = false;
            body.jumpHoldTimer = 0f;
            body.coyoteCounter = 0f;
            body.ResetGroundSupport();
            body.SetModelVisible(true);
        }

        modelHidden = false;
        HideWeaponVisuals();

        if (!HasController) return;

        // Reset every parameter, not just the ones this script normally writes.
        // Shield and weapon triggers are shared by the same controller.
        AnimatorSafety.ResetAllParameters(animator);
        AnimatorSafety.PlayIdle(animator);
        HideWeaponVisuals();
    }

    /// <summary>
    /// AnimationClips own the held-weapon visibility (and some of them switch it
    /// on at their first key). Hide every mount child whenever the character is
    /// reset, then let the next attack clip show exactly the weapon it needs.
    /// </summary>
    public void HideWeaponVisuals()
    {
        Transform[] all = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++)
        {
            Transform mount = all[i];
            if (mount == null || mount.name != "WeaponMount") continue;

            for (int child = 0; child < mount.childCount; child++)
            {
                GameObject weapon = mount.GetChild(child).gameObject;
                if (weapon.activeSelf) weapon.SetActive(false);
            }
        }
    }

    private void Update()
    {
        // Crash has no outgoing transition in Love.controller. Even if the
        // stasis coroutine was cancelled or the death-scene path interrupted,
        // the pose must always hand control back once its clip has played.
        if (crashTimer > 0f)
        {
            crashTimer -= Time.deltaTime;
            if (crashTimer <= 0f)
            {
                crashTimer = 0f;
                ResetForRespawn();
            }
        }

        if (body == null) return;

        if (HasController && (!animator.enabled || !animator.isInitialized))
            AnimatorSafety.EnsureReady(animator);

        float vy = body.Velocity.y;
        bool grounded = body.groundedNow;
        float planarSpeed = new Vector2(body.Velocity.x, body.Velocity.z).magnitude;

        UpdateFootsteps(grounded, planarSpeed);
        UpdateDashSound();

        if (attackAnimLock > 0f) attackAnimLock -= Time.deltaTime;
        TickHealLoop();

        if (HasController)
        {
            SetBool(groundParam, grounded);
            SetFloat(speedParam, planarSpeed);
            SetBool(crouchParam, body.IsCrouched);
            SetBool(dashParam, body.dashing);
            SetFloat(verticalParam, vy);

            // HammerFalling may not be cut by Land/Jump while Love is still airborne.
            if (!ShieldOwnsAnimation && attackAnimLock <= 0f && !hammerFallLock && !stunLock && !healLock)
            {
                if (grounded && !wasGrounded)
                {
                    if (lastVy <= -hardLandThreshold)
                    {
                        float hardLandTime = Mathf.Max(0.1f, ClipLength(hardLandTrigger));
                        LockAnimationFor(hardLandTime);
                        SetTriggerSafe(hardLandTrigger);
                        GameSfx.PlayAt(transform.position, "HardLand", 0.7f, 0.9f, 22f);
                        // The recovery belongs to the clip: the character may not
                        // walk, jump, dash or attack out of a hard landing before
                        // the authored recovery has finished. An already running
                        // dash is cancelled explicitly; otherwise Drive would keep
                        // moving at dash speed during the lock.
                        if (body != null)
                        {
                            body.dashing = false;
                            body.dashTimer = 0f;
                            body.jumpQueued = false;
                            body.dashQueued = false;
                            body.StopForAttack(hardLandTime);
                        }
                    }
                    else
                    {
                        SetTriggerSafe(landTrigger);
                        GameSfx.PlayAt(transform.position, "Land", 0.45f, 0.9f, 20f);
                    }
                }
                else if (!grounded && wasGrounded && vy >= jumpTriggerVy)
                {
                    SetTriggerSafe(jumpTrigger);
                    GameSfx.PlayAt(transform.position, "Jump", 0.45f, 0.9f, 20f);
                }
            }
        }

        wasGrounded = grounded;
        lastVy = vy;

        if (!dialLock && interactLock)
        {
            lockTimer -= Time.deltaTime;
            if (lockTimer <= 0f) interactLock = false;
        }

        if (hideModelTimer > 0f)
        {
            hideModelTimer -= Time.deltaTime;
            if (hideModelTimer <= 0f) RestoreModelIfSafe();
        }

        UpdateLongIdle();
    }

    private void UpdateFootsteps(bool grounded, float planarSpeed)
    {
        if (!grounded || body.IsCrouched || planarSpeed < 0.6f)
        {
            footstepTimer = 0f;
            return;
        }

        footstepTimer -= Time.deltaTime;
        if (footstepTimer > 0f) return;

        float interval = Mathf.Clamp(0.62f - planarSpeed * 0.045f, 0.24f, 0.6f);
        footstepTimer = interval;
        footstepIndex = (footstepIndex + 1) % 3;

        if (body.inWater)
        {
            WaterSfx.PlayStep(transform.position, planarSpeed);
            return;
        }

        GameSfx.PlayAt(transform.position, "Footstep" + (footstepIndex + 1),
            Mathf.Clamp01(0.14f + planarSpeed * 0.02f), 0.85f, 18f);
    }

    private void UpdateDashSound()
    {
        bool dashing = body != null && body.dashing;
        if (dashing && !wasDashing)
            GameSfx.PlayAt(transform.position, "Dash", 0.55f, 0.9f, 22f);
        wasDashing = dashing;
    }

    /// <summary>
    /// Counts quiet gameplay time and drives the LongIdle1Start -> LongIdle1 ->
    /// LongIdle1End chain. Once the chain starts the character's layout is gated
    /// in PlayerInput, so the first control press can only play the exit clip;
    /// normal movement returns after that clip has finished.
    /// </summary>
    private void UpdateLongIdle()
    {
        if (body == null || !HasController) return;

        // Pause, photo mode and parry all stop time. The chain simply holds its
        // current frame and continues when time resumes.
        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        // A shield action takes ownership of the shared controller. Cancel the
        // idle chain without playing another direct state over the shield clip.
        if (ShieldOwnsAnimation)
        {
            if (longIdlePhase != LongIdlePhase.None) CancelLongIdle();
            return;
        }

        if (longIdlePhase == LongIdlePhase.None)
        {
            if (CanStartLongIdle())
            {
                longIdleIdleTimer += dt;
                if (longIdleIdleTimer >= longIdleDelay) BeginLongIdle();
            }
            else
            {
                longIdleIdleTimer = 0f;
            }
            return;
        }

        bool anyControl = PlayerInput.AnyControlActive(longIdleLayout);

        switch (longIdlePhase)
        {
            case LongIdlePhase.Starting:
                if (anyControl) longIdleInterrupted = true;
                longIdlePhaseTimer -= dt;
                if (longIdlePhaseTimer <= 0f)
                {
                    if (longIdleInterrupted || !CanStayInLongIdle())
                    {
                        BeginLongIdleEnd();
                    }
                    else
                    {
                        longIdlePhase = LongIdlePhase.Looping;
                        PlayLongIdleState(longIdleLoopState);
                    }
                }
                break;

            case LongIdlePhase.Looping:
                if (anyControl || !CanStayInLongIdle()) BeginLongIdleEnd();
                break;

            case LongIdlePhase.Ending:
                longIdlePhaseTimer -= dt;
                if (longIdlePhaseTimer <= 0f) FinishLongIdle();
                break;
        }
    }

    private bool CanStartLongIdle()
    {
        if (body == null || !HasController) return false;
        if (GameFlow.Paused || GameFlow.PhotoMode || GameFlow.InputBlocked) return false;
        if (PlayerInput.StasisLocked) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;

        ControlLayout layout = LongIdleLayout();
        if (layout == ControlLayout.None) return false;

        // A held key keeps the character "busy" even if it produced no movement
        // (for example Run alone), so the countdown only starts from true quiet.
        if (PlayerInput.AnyControlActive(layout)) return false;

        return CanStayInLongIdle();
    }

    /// <summary>Gameplay conditions that allow the long idle to keep playing.</summary>
    private bool CanStayInLongIdle()
    {
        if (body == null || !HasController) return false;
        if (PlayerInput.StasisLocked || body.frozen) return false;
        if (!body.gameObject.activeInHierarchy || !body.groundedNow) return false;
        if (body.IsCrouched || body.dashing) return false;
        if (body.scriptedMove || body.dialogueControl || body.tongueFrozen) return false;
        if (body.attackMoveLock > 0f || body.attackFacingLock > 0f) return false;
        if (dialLock || interactLock || attackAnimLock > 0f || hammerFallLock) return false;
        if (PlayerShield.IsShieldHeld || PlayerShield.IsParrying || PlayerShield.WorldFrozen ||
            ShieldOwnsAnimation) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;

        if (inventory == null) inventory = FindAnyObjectByType<PlayerInventory>();
        if (inventory != null && inventory.IsOpen) return false;

        if (Mathf.Abs(body.axisInput) > 0.01f) return false;
        Vector3 velocity = body.Velocity;
        if (Mathf.Abs(velocity.x) > 0.1f || Mathf.Abs(velocity.z) > 0.1f) return false;

        return true;
    }

    private ControlLayout LongIdleLayout()
    {
        MergeController merge = MergeController.Instance;
        if (merge == null || body == null) return ControlLayout.None;
        if (body == merge.Love || body == merge.Blu) return ControlLayout.Player1Standard;
        if (body == merge.Rose) return ControlLayout.Player2Arrows;
        return ControlLayout.None;
    }

    private void BeginLongIdle()
    {
        ControlLayout layout = LongIdleLayout();
        if (layout == ControlLayout.None) return;

        longIdleLayout = layout;
        longIdlePhase = LongIdlePhase.Starting;
        longIdleIdleTimer = 0f;
        longIdleInterrupted = false;
        longIdlePhaseTimer = Mathf.Max(0.01f, ClipLength(longIdleStartState));

        // Claim the layout before the first frame of the start clip, so the wake
        // up press can never leak into jump/dash/attack/shield in the same frame.
        PlayerInput.SetLongIdleInputBlocked(layout, true);
        PlayLongIdleState(longIdleStartState);
    }

    private void BeginLongIdleEnd()
    {
        longIdlePhase = LongIdlePhase.Ending;
        longIdleInterrupted = false;
        longIdlePhaseTimer = Mathf.Max(0.01f, ClipLength(longIdleEndState));
        PlayLongIdleState(longIdleEndState);
    }

    private void FinishLongIdle()
    {
        ControlLayout layout = longIdleLayout;

        longIdlePhase = LongIdlePhase.None;
        longIdleLayout = ControlLayout.None;
        longIdleIdleTimer = 0f;
        longIdlePhaseTimer = 0f;
        longIdleInterrupted = false;

        PlayerInput.SetLongIdleInputBlocked(layout, false);

        // LongIdle1End has no outgoing transition, so hand control back to the
        // normal locomotion state machine at the authored idle frame. A shield
        // action may have started while this sequence was ending; do not let
        // the idle fallback cut that shield clip.
        if (HasController && !ShieldOwnsAnimation) AnimatorSafety.PlayIdle(animator);
    }

    /// <summary>Stops the chain without playing the exit clip (respawn, disable).</summary>
    private void CancelLongIdle()
    {
        if (longIdlePhase == LongIdlePhase.None) return;

        ControlLayout layout = longIdleLayout;
        longIdlePhase = LongIdlePhase.None;
        longIdleLayout = ControlLayout.None;
        longIdleIdleTimer = 0f;
        longIdlePhaseTimer = 0f;
        longIdleInterrupted = false;

        PlayerInput.SetLongIdleInputBlocked(layout, false);
    }

    private void PlayLongIdleState(string stateName)
    {
        if (string.IsNullOrWhiteSpace(stateName) || !HasController || ShieldOwnsAnimation) return;

        // A stale Land/Jump/Sword trigger left over from the previous frame must
        // not pull an AnyState transition out of the long-idle state.
        AnimatorSafety.Play(animator, stateName);
    }

    /// <summary>
    /// Plays the authored Merge clip on the merged Love model and returns its
    /// real length. Merge/UnMerge have no transitions in the controller, so the
    /// caller must explicitly return the character to Idle afterwards.
    /// </summary>
    public float PlayMerge() => PlayTransitionState(mergeState, "Merge", mergeDuration);

    /// <summary>Plays the authored UnMerge clip and returns its real length.</summary>
    public float PlayUnmerge() => PlayTransitionState(unmergeState, "Split", splitDuration);

    private float PlayTransitionState(string stateName, string sfx, float fallbackDuration)
    {
        float length = ClipLength(stateName);
        if (length <= 0.001f) length = Mathf.Max(0.1f, fallbackDuration);

        // The clip owns the character: no Land/Jump/attack may cut it, and the
        // body may not walk away until the authored motion has finished. The
        // small tail keeps the lock alive through the clip's final frames.
        float lockLength = length + 0.1f;
        LockAnimationFor(lockLength);
        LockFor(lockLength);

        if (HasController)
        {
            ReplayManager.RecordActorAction(this, "AnimationState", stateName);
            // A queued Land/Jump/Sword trigger must not pull an AnyState
            // transition out of the merge state on its very first frame.
            AnimatorSafety.Play(animator, stateName);
        }

        GameSfx.PlayAt(transform.position, sfx, 0.7f);
        return length;
    }

    /// <summary>Hands a merged body back to the locomotion state machine.</summary>
    public void EndMergePose()
    {
        if (!HasController) return;
        ReplayManager.RecordActorAction(this, "AnimationState", "Idle");
        AnimatorSafety.PlayIdle(animator);
    }

    /// <summary>
    /// Plays the one-shot Crash animation used when the spawn stasis crystal
    /// shatters. Crash has no transitions in the controller, so the caller must
    /// call <see cref="EndCrash"/> after the returned length to return to Idle.
    /// </summary>
    public float PlayCrash()
    {
        if (!HasController) return 0f;

        float length = Mathf.Max(0.1f, ClipLength("Crash"));
        crashTimer = length;
        ReplayManager.RecordActorAction(this, "AnimationState", "Crash");
        AnimatorSafety.Play(animator, "Crash");
        return length;
    }

    /// <summary>Clears the Crash pose and hands control back at the idle frame.</summary>
    public void EndCrash()
    {
        ResetForRespawn();
    }

    /// <summary>Fires an attack animation: Sword, HammerAttack, Frisbee, Acid, Scythe or Knife.</summary>
    public void PlayAttack(string trigger, float lockDuration = 0f)
    {
        if (string.IsNullOrWhiteSpace(trigger) || dialLock || healLock || attackAnimLock > 0f || ShieldOwnsAnimation) return;
        if (lockDuration > 0f) LockAnimationFor(lockDuration);
        SetTriggerSafe(trigger);
    }

    /// <summary>Sword has one clip per cardinal side; the wave uses this same direction.</summary>
    public void PlaySwordAttack(Vector3 direction, float clipDuration)
    {
        // Ignored presses must not keep refreshing the movement lock while a
        // previous swing is still playing or dialogue owns the input.
        if (dialLock || healLock || attackAnimLock > 0f || ShieldOwnsAnimation) return;

        string trigger = SwordTriggerFor(direction);

        // Lock movement for the real clip length, not only the damage window, so
        // Love cannot slide while the authored sword pose is still on screen.
        float length = Mathf.Max(clipDuration, ClipLength(trigger));
        if (body != null) body.StopForAttack(length + 0.05f);
        PlayAttack(trigger, length + 0.05f);
    }

    /// <summary>Length of the authored sword clip for a cardinal direction.</summary>
    public float SwordClipLength(Vector3 direction)
    {
        return ClipLength(SwordTriggerFor(direction));
    }

    private string SwordTriggerFor(Vector3 direction)
    {
        if (direction.y > 0.5f) return swordUpTrigger;
        if (direction.y < -0.5f) return swordDownTrigger;
        return swordTrigger;
    }

    private float ClipLength(string stateName)
    {
        if (!HasController) return 0f;
        AnimationClip[] clips = animator.runtimeAnimatorController.animationClips;
        for (int i = 0; i < clips.Length; i++)
            if (clips[i] != null && clips[i].name == stateName) return clips[i].length;
        return 0f;
    }

    /// <summary>Plays an existing state directly, so hammer stages keep their requested order.</summary>
    public void PlayStateNow(string stateName)
    {
        if (string.IsNullOrWhiteSpace(stateName) || !HasController || ShieldOwnsAnimation) return;
        // Clear movement triggers and stale one-shots so an AnyState Land/Jump
        // transition cannot cut in between the direct states.
        ReplayManager.RecordActorAction(this, "AnimationState", stateName);
        AnimatorSafety.Play(animator, stateName);
    }

    /// <summary>
    /// Starts the authored heal chain: a one-shot HealStart, then the Heal clip
    /// replayed in a loop until <see cref="PlayHealEnd"/> is called. The state is
    /// driven directly because the heal clip is only 1/6 s long and the heal
    /// itself lasts a couple of seconds.
    /// </summary>
    public void PlayHealStart()
    {
        if (!HasController) return;
        healLock = true;
        healEndTimer = 0f;

        // A queued Land/Jump/Sword trigger must not cut the heal chain.
        ReplayManager.RecordActorAction(this, "AnimationState", healStartState);
        AnimatorSafety.Play(animator, healStartState);
        healLoopTimer = Mathf.Max(0.02f, ClipLength(healStartState));
    }

    /// <summary>Ends the heal chain with the authored HealEnd one-shot.</summary>
    public void PlayHealEnd()
    {
        healLoopTimer = 0f;
        if (!HasController)
        {
            healLock = false;
            return;
        }

        ReplayManager.RecordActorAction(this, "AnimationState", healEndState);
        AnimatorSafety.Play(animator, healEndState);
        // HealEnd has no transitions in the controller, so hand the character
        // back to Idle once the authored recovery has played out. healLock stays
        // true until then so a Land/Jump/attack trigger cannot cut the recovery.
        healEndTimer = Mathf.Max(0.02f, ClipLength(healEndState));
    }

    /// <summary>True while the heal chain owns the character's animation.</summary>
    public bool IsHealing => healLock;

    private void TickHealLoop()
    {
        if (healEndTimer > 0f)
        {
            healEndTimer -= Time.deltaTime;
            if (healEndTimer <= 0f)
            {
                healEndTimer = 0f;
                healLock = false;
                if (HasController) AnimatorSafety.PlayIdle(animator);
            }
            return;
        }

        if (!healLock || !HasController) return;
        healLoopTimer -= Time.deltaTime;
        if (healLoopTimer > 0f) return;

        AnimatorSafety.Play(animator, healLoopState);
        healLoopTimer = Mathf.Max(0.02f, ClipLength(healLoopState));
    }

    /// <summary>
    /// Plays the boss's MechaLoveStanned loop. That state has no transitions in
    /// the controller, so it must be entered directly and explicitly left again
    /// when the stun ends (see <see cref="EndStunned"/>).
    /// </summary>
    public bool PlayStunned()
    {
        if (!HasController || ClipLength("MechaLoveStanned") <= 0f) return false;

        // A leftover Land/Jump/Sword trigger must not be able to fire from the
        // stun loop while the boss is helpless.
        ReplayManager.RecordActorAction(this, "AnimationState", "MechaLoveStanned");
        AnimatorSafety.Play(animator, "MechaLoveStanned");
        stunLock = true;
        return true;
    }

    /// <summary>Leaves the stun loop and hands the boss back to the idle state.</summary>
    public void EndStunned()
    {
        stunLock = false;
        if (!HasController) return;
        AnimatorSafety.PlayIdle(animator);
    }

    /// <summary>
    /// Feeds the locomotion parameters while a scripted (kinematic) move drives
    /// the body. The animator normally reads Rigidbody velocity, which stays zero
    /// during a cutscene teleport, so Run would drop to Idle and Jump to Fall
    /// immediately, leaving the boss sliding across the arena in an idle pose.
    /// </summary>
    public void SetCutsceneLocomotion(float planarSpeed, bool grounded, float verticalSpeed)
    {
        if (!HasController) return;

        SetBool(groundParam, grounded);
        SetFloat(speedParam, Mathf.Abs(planarSpeed));
        SetFloat(verticalParam, verticalSpeed);
        SetBool(crouchParam, false);
        SetBool(dashParam, false);

        // A stale Land/Jump trigger from the previous frame must not cut the
        // Run -> Jump -> Fall chain the escape sequence is forcing.
        AnimatorSafety.ResetTriggers(animator);
    }

    public void PlayHammerStart()
    {
        hammerFallLock = false;
        PlayStateNow("HammerStart");
    }

    public void PlayHammerFalling()
    {
        hammerFallLock = true;
        PlayStateNow("HammerFly");
    }

    /// <summary>Released by WeaponBehaviour only after the hammer fall has stopped.</summary>
    public void ReleaseHammerFall() => hammerFallLock = false;

    public void CancelHammerFall()
    {
        hammerFallLock = false;
        attackAnimLock = 0f;
        stunLock = false;
        healLock = false;
        if (HasController) AnimatorSafety.PlayIdle(animator);
    }

    /// <summary>Always leaves the hammer chain at the authored idle pose.</summary>
    public void EndHammerPose() => CancelHammerFall();

    public void PlayHammerAttack()
    {
        // Hard guard: an early HammerAttack can never replace HammerFalling.
        if (hammerFallLock) return;
        PlayStateNow("HammerAttack");
    }

    /// <summary>Keeps generic jump/land triggers from interrupting a weapon animation chain.</summary>
    public void LockAnimationFor(float duration)
    {
        if (duration > attackAnimLock) attackAnimLock = duration;
    }

    public void BeginPet(float duration)
    {
        LockFor(duration);
        hideModelTimer = Mathf.Max(hideModelTimer, duration);
        SetModelHidden(true);
    }

    public void BeginDialogueHide()
    {
        // Dialogue locks control and animation, but the player model must stay visible.
        dialLock = true;
    }

    public void EndDialogueHide()
    {
        if (!dialLock) return;
        dialLock = false;
        interactLock = false;
        lockTimer = 0f;
        hideModelTimer = 0f;
        RestoreModelIfSafe();
    }

    public bool IsDialogueHideActive => dialLock;

    private void LockFor(float duration)
    {
        interactLock = true;
        lockTimer = Mathf.Max(lockTimer, duration);
    }

    private void SetModelHidden(bool value)
    {
        if (modelHidden == value) return;
        modelHidden = value;
        if (body != null) body.SetModelVisible(!value);
    }

    private void RestoreModelIfSafe()
    {
        if (modelHidden && !dialLock) SetModelHidden(false);
    }

    private void SetBool(string param, bool value)
    {
        if (HasController) AnimatorSafety.SetBool(animator, param, value);
    }

    private void SetFloat(string param, float value)
    {
        if (HasController) AnimatorSafety.SetFloat(animator, param, value);
    }

    private void SetTriggerSafe(string param)
    {
        if (!HasController || ShieldOwnsAnimation) return;
        ReplayManager.RecordActorAction(this, "AnimationTrigger", param);
        // Do not let landing, jumping or a weapon action erase a shield action
        // queued in the same frame on the shared Love controller.
        AnimatorSafety.SetTrigger(animator, param, preserveShieldTriggers: true);
    }
}
