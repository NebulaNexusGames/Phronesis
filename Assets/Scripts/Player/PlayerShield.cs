using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// RMB shield ability. Holding the button plays ShieldStart then the looping
/// ShieldHold state, releasing plays ShieldEnd. Parries use ShieldParry or
/// ShieldPerfectParry. Merely raising the shield is only a stance: it absorbs
/// nothing. A fresh press opens the short guard window, and an attack that
/// lands inside it is parried. The same press arms a green perfect star if it
/// happens to be lit at that exact moment.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-100)]
public class PlayerShield : MonoBehaviour
{
    private const float ParryZoomScale = 0.72f;
    private const string AnimationParameter = "ShieldAnimating";

    private static readonly int ShieldStartStateHash = Animator.StringToHash("ShieldStart");
    private static readonly int ShieldHoldStateHash = Animator.StringToHash("ShieldHold");
    private static readonly int ShieldEndStateHash = Animator.StringToHash("ShieldEnd");
    private static readonly int ShieldParryStateHash = Animator.StringToHash("ShieldParry");
    private static readonly int ShieldPerfectParryStateHash = Animator.StringToHash("ShieldPerfectParry");

    public static PlayerShield Instance { get; private set; }

    /// <summary>True only while the world is actually stopped by a parry.</summary>
    public static bool WorldFrozen => Instance != null && Instance.timeFrozen;

    /// <summary>True while RMB holds the shield up. Combat reads this to block attacks.</summary>
    public static bool IsShieldHeld => Instance != null && Instance.held;

    /// <summary>True for the whole parry (freeze + camera pullback), not only while time is stopped.</summary>
    public static bool IsParrying => Instance != null && (Instance.parrying || Instance.timeFrozen);

    /// <summary>True while a shield clip owns Love's animation, including its release tail.</summary>
    public bool IsAnimationActive => held || parrying || timeFrozen || animationLock > 0f ||
        !string.IsNullOrEmpty(pendingShieldTrigger) || ShieldStateOwnsAnimation();

    /// <summary>True when this shield belongs to the supplied character.</summary>
    public bool Controls(CharacterBody character) => body != null && body == character;

    /// <summary>Shield animation state for one body, without affecting the boss's shared controller.</summary>
    public static bool IsAnimationActiveFor(CharacterBody character)
    {
        PlayerShield instance = Instance;
        return instance != null && instance.Controls(character) && instance.IsAnimationActive;
    }

    /// <summary>
    /// True only while a one-shot shield clip owns the character (raise, lower,
    /// parry, including a queued trigger). A steady hold is NOT part of this:
    /// Love walks with the shield up, blending ShieldHold into ShieldWalk by
    /// Speed inside the same animator state.
    /// </summary>
    public bool IsActionClipActive => parrying || timeFrozen || animationLock > 0f ||
        !string.IsNullOrEmpty(pendingShieldTrigger);

    /// <summary>Rooting one-shot shield clip state for one body.</summary>
    public static bool IsActionClipActiveFor(CharacterBody character)
    {
        PlayerShield instance = Instance;
        return instance != null && instance.Controls(character) && instance.IsActionClipActive;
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

    /// <summary>
    /// The parry runs on unscaled time so it can freeze gameplay, but the pause
    /// menu and photo mode must also freeze the parry itself. While either is
    /// open the sequence holds its current frame, the dimmer and the time stop.
    /// </summary>
    private static bool Suspended => GameFlow.Paused || GameFlow.PhotoMode;

    private void Awake()
    {
        Instance = this;
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (body == null) body = GetComponentInChildren<CharacterBody>(true);
        if (health == null) health = GetComponent<PlayerHealth>();
        if (merge == null) merge = GetComponent<MergeController>();
        if (merge == null) merge = FindAnyObjectByType<MergeController>();
        if (shieldVisual == null)
            shieldVisual = transform.Find("Love/Model/AttackPivot/ArmR/Cube (2)/WeaponMount/Shield");
    }

    private void OnEnable()
    {
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (body == null) body = GetComponentInChildren<CharacterBody>(true);
        if (health == null) health = GetComponent<PlayerHealth>();
        if (merge == null) merge = GetComponent<MergeController>();
        if (merge == null) merge = FindAnyObjectByType<MergeController>();
        if (shieldVisual == null)
            shieldVisual = transform.Find("Love/Model/AttackPivot/ArmR/Cube (2)/WeaponMount/Shield");

        // Leaving replay (Record.ManageScripts(true)) or re-enabling the
        // component must not inherit a frozen parry or a raised shield pose.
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
        pendingProjectile = null;
        pendingPerfect = false;
        parrying = false;
        timeFrozen = false;
        parryOwnsTimeScale = false;
        hasSavedAnimatorState = false;
        savedFov = -1f;
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(false);
        if (animator != null)
        {
            ResetShieldTriggers();
            AnimatorSafety.SetBool(animator, heldParameter, false);
            AnimatorSafety.SetBool(animator, AnimationParameter, false);
        }
    }

    private void OnDisable()
    {
        bool parryActive = parrying || timeFrozen;

        if (parryRoutine != null)
        {
            StopCoroutine(parryRoutine);
            parryRoutine = null;
        }

        if (timeFrozen || parryOwnsTimeScale)
        {
            // Never un-freeze the world while a menu or replay still owns the
            // freeze; otherwise hand back the exact scale this parry captured.
            if (!GameFlow.Paused && !GameFlow.PhotoMode && !ReplayManager.IsPlaying)
                Time.timeScale = savedTimeScale > 0f ? savedTimeScale : 1f;
            timeFrozen = false;
        }
        parryOwnsTimeScale = false;

        // Only a parry changes the animator; restore every setting it saved so
        // disabling mid-parry cannot leave an UnscaledTime/zero-speed rig.
        if (parryActive && hasSavedAnimatorState && animator != null)
        {
            try
            {
                animator.enabled = savedAnimatorEnabled;
                animator.updateMode = savedAnimatorMode;
                animator.speed = savedAnimatorSpeed > 0f ? savedAnimatorSpeed : 1f;
                animator.cullingMode = savedAnimatorCullingMode;
                animator.applyRootMotion = savedAnimatorApplyRootMotion;
            }
            catch (UnityException)
            {
                // The rig may already be torn down with its scene.
            }
        }
        hasSavedAnimatorState = false;

        ParryWorldDimmer.Restore();
        RestoreCameraZoom();
        parrying = false;
        held = false;
        animationLock = 0f;
        hideShieldAfterAnimation = false;
        pendingShieldTrigger = null;
        parryTimer = 0f;
        armedThisPress.Clear();
        pendingProjectile = null;
        pendingPerfect = false;
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(false);
        if (animator != null)
        {
            // Do not re-enable or rebind a rig while this component is being
            // disabled (for example, during the death scene).
            try
            {
                if (animator.isInitialized)
                {
                    animator.ResetTrigger(startTrigger);
                    animator.ResetTrigger(endTrigger);
                    animator.ResetTrigger(parryTrigger);
                    animator.ResetTrigger(perfectParryTrigger);
                    animator.SetBool(heldParameter, false);
                    animator.SetBool(AnimationParameter, false);
                }
            }
            catch (UnityException) { }
        }
    }

    private void Update()
    {
        RetryShieldAnimation();
        TickAnimationLock();
        if (parrying) return;

        if (DeathRunMode.Active)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            armedThisPress.Clear();
            return;
        }

        // The shield belongs to the merged Love form. While split, Rose and Blu
        // have neither a shield nor a weapon, so RMB must do nothing for them.
        if (merge != null && !merge.IsMerged)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            armedThisPress.Clear();
            return;
        }

        if (body != null && body.scriptedMove)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            armedThisPress.Clear();
            return;
        }

        // The crystal frog's tongue owns the body: the captured character cannot
        // raise a shield or parry until it is released.
        if (body != null && body.tongueFrozen)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            armedThisPress.Clear();
            return;
        }

        // Merge/UnMerge own the whole Love pose for a couple of seconds. Raising
        // the shield would cut the authored clip through an AnyState transition.
        if (merge != null && merge.IsTransitioning)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            armedThisPress.Clear();
            return;
        }

        bool pressed = PlayerInput.ShieldPressed();
        bool nowHeld = PlayerInput.ShieldHeld();
        if (DialogueUI.IsDialogueBlockingInput) nowHeld = false;

        if (pressed && !DialogueUI.IsDialogueBlockingInput)
        {
            ReplayManager.RecordActorAction(this, "ShieldPress");
            // The parry window is opened ONLY by the press itself, never by the
            // button staying held down. The player must time the press around
            // the incoming hit; holding shield after it expires parries nothing.
            parryTimer = parryWindow;
            armedThisPress.Clear();

            // A shot that is already in reach and has a lit green marker arms
            // its perfect star for THIS press only, and tells the boss that
            // this press had a real attack to answer.
            bool nearAttack = ParryRegistry.SignalPress(PlayerPosition, parryReach, armedThisPress);
            if (!nearAttack)
                ShieldPressedWithoutAttack?.Invoke();
        }

        if (nowHeld && !held)
            BeginHold();
        else if (!nowHeld && held)
            EndHold();

        held = nowHeld;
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

    private void ResetShieldTriggers()
    {
        if (animator == null || !AnimatorSafety.EnsureReady(animator)) return;
        AnimatorSafety.ResetTrigger(animator, startTrigger);
        AnimatorSafety.ResetTrigger(animator, endTrigger);
        AnimatorSafety.ResetTrigger(animator, parryTrigger);
        AnimatorSafety.ResetTrigger(animator, perfectParryTrigger);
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

        string trigger = pendingShieldTrigger;
        // A failed first attempt must not leave the shield held without its
        // animation. Keep the request pending while Unity performs its normal
        // Animator initialization, then issue it without another Rebind.
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(true);
        PlayShieldAnimation(trigger);
    }

    private bool ShieldStateOwnsAnimation()
    {
        if (DeathRunMode.Active || ReplayManager.IsPlaying) return false;
        if (!held && !parrying && !timeFrozen && animationLock <= 0f &&
            string.IsNullOrEmpty(pendingShieldTrigger) && !hideShieldAfterAnimation) return false;
        if (animator == null || !animator.enabled || !animator.isInitialized) return false;
        try
        {
            // The lock is a fallback for a missing state query. Keep ownership
            // through the actual authored state and its outgoing blend instead
            // of releasing it at the clip's nominal length.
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
            animationLock = Mathf.Max(0f, animationLock - Time.unscaledDeltaTime);
        SyncAnimationParameter();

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
    }

    private void SyncAnimationParameter()
    {
        if (animator == null || ReplayManager.IsPlaying || Suspended) return;
        // The controller uses this per-Animator value to keep locomotion and
        // weapon AnyState transitions from cutting the shield clip. Do not
        // enable a rig from this per-frame synchronization; readiness is handled
        // by AnimatorSafety when a shield action actually starts.
        if (!animator.enabled || !animator.isInitialized) return;
        try
        {
            animator.SetBool(AnimationParameter, !DeathRunMode.Active && IsAnimationActive);
        }
        catch (UnityException) { }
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
        if (animator == null)
        {
            pendingShieldTrigger = null;
            return false;
        }
        if (animator.runtimeAnimatorController == null)
        {
            // The serialized controller can be restored after a scene/rig
            // reload. Keep the action queued instead of dropping the input.
            pendingShieldTrigger = triggerName;
            return false;
        }
        if (!AnimatorSafety.EnsureReady(animator))
        {
            // Unity may need a frame before isInitialized becomes true. Keep
            // the requested action and retry it from Update without rebinding.
            pendingShieldTrigger = triggerName;
            return false;
        }
        // ShieldHeld is required by ShieldStart -> ShieldHold and by the parry
        // exits. If the first SetBool happened before initialization, retry it
        // here as well; retrying only the trigger would leave Start on its last
        // frame forever.
        if (!AnimatorSafety.SetBool(animator, heldParameter, held))
        {
            pendingShieldTrigger = triggerName;
            return false;
        }

        float length = ClipLength(triggerName);
        animationLock = length > 0.01f ? length : 0.2f;
        SyncAnimationParameter();

        // Use the authored AnyState transitions. Besides preserving the replay
        // trigger record, this gives the shield transition Unity's normal
        // interruption priority instead of bypassing it with Animator.Play.
        // Clear competing one-shots first so none can win the first evaluation.
        AnimatorSafety.ResetTriggers(animator);
        bool played = AnimatorSafety.SetTrigger(animator, triggerName, true,
            resetOtherTriggers: false);
        if (!played)
        {
            // Keep the request queued: a readiness change or a transient
            // Animator exception must not silently consume the player's input.
            pendingShieldTrigger = triggerName;
            animationLock = 0f;
            SyncAnimationParameter();
        }
        else
        {
            pendingShieldTrigger = null;
        }
        return played;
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
            AnimatorSafety.SetBool(animator, heldParameter, true);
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
            AnimatorSafety.SetBool(animator, heldParameter, false);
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
        if (!held && parryTimer <= 0f) return false;
        if (merge != null && !merge.IsMerged) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;
        if (body == null || body.tongueFrozen || body.scriptedMove) return false;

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
        if (parrying || projectile == null || projectile.ParryType == ParryType.NoParry)
            return false;
        if (merge != null && !merge.IsMerged) return false;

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

    private IEnumerator ParrySequence()
    {
        savedTimeScale = Time.timeScale;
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

        Camera cam = Camera.main;
        if (cam != null) savedFov = cam.fieldOfView;

        // The world (including all other actors and shots) stops. Love's animator
        // keeps running on unscaled time so the parry pose is visible.
        if (!ReplayManager.IsPlaying) Time.timeScale = 0f;
        timeFrozen = true;
        if (animator != null)
        {
            AnimatorSafety.EnsureReady(animator);
            animator.updateMode = AnimatorUpdateMode.UnscaledTime;
            animator.speed = savedAnimatorSpeed;
        }

        float zoomIn = Mathf.Max(0.01f, freezeDuration * 0.25f);
        float elapsed = 0f;
        while (elapsed < freezeDuration)
        {
            // Replay owns time, Animator settings and script enablement.
            if (ReplayManager.IsPlaying)
            {
                parryRoutine = null;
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
            if (ReplayManager.IsPlaying)
            {
                parryRoutine = null;
                yield break;
            }
            if (animator != null) animator.speed = 0f;
            yield return null;
        }

        if (ReplayManager.IsPlaying)
        {
            parryRoutine = null;
            yield break;
        }
        if (animator != null) animator.speed = savedAnimatorSpeed;

        // Resume the world BEFORE returning the reflected shot. The projectile is
        // already marked parried, so it can no longer damage the player.
        if (!ReplayManager.IsPlaying && !GameFlow.Paused && !GameFlow.PhotoMode)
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

        if (projectile != null) projectile.ApplyParry(perfect);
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
            if (ReplayManager.IsPlaying)
            {
                parryRoutine = null;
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

    private void RestoreCameraZoom()
    {
        if (!ReplayManager.IsPlaying && savedFov > 0f && Camera.main != null)
            Camera.main.fieldOfView = savedFov;
        savedFov = -1f;
        if (ReplayManager.IsPlaying) return;

        // The parry changed the lens while the shared building/dialogue zoom was
        // suspended. Re-apply its factor so the camera cannot stay at the parry
        // FOV (or at a stale baseline) after the hit.
        BuildingCameraZoom.ReapplyCurrentFactor();
    }
}
