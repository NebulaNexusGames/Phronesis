using System.Collections;
using UnityEngine;

/// <summary>
/// RMB shield ability. Holding the button plays ShieldStart then the looping
/// Shield state, releasing plays ShieldEnd. Merely raising the shield is only a
/// stance: it absorbs nothing. A fresh press opens the short guard window, and
/// an attack that lands inside it is parried. The same press arms a green
/// perfect star if it happens to be lit at that exact moment.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-100)]
public class PlayerShield : MonoBehaviour
{
    private const float ParryZoomScale = 0.72f;

    public static PlayerShield Instance { get; private set; }

    /// <summary>True only while the world is actually stopped by a parry.</summary>
    public static bool WorldFrozen => Instance != null && Instance.timeFrozen;

    /// <summary>True while RMB holds the shield up. Combat reads this to block attacks.</summary>
    public static bool IsShieldHeld => Instance != null && Instance.held;

    /// <summary>True for the whole parry (freeze + camera pullback), not only while time is stopped.</summary>
    public static bool IsParrying => Instance != null && (Instance.parrying || Instance.timeFrozen);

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
    [Tooltip("Окно после нажатия RMB, в котором удар ещё можно отразить (секунды).")]
    [SerializeField] private float parryWindow = 0.5f;
    [SerializeField] private float parryReach = 4.25f;
    [SerializeField] private float freezeDuration = 1f;

    private bool held;
    private float parryTimer;

    // parrying spans the whole freeze + camera pullback; timeFrozen only spans
    // the interval where Time.timeScale is actually zero.
    private bool parrying;
    private bool timeFrozen;
    private Coroutine parryRoutine;

    private IParryableProjectile pendingProjectile;
    private bool pendingPerfect;
    private AnimatorUpdateMode savedAnimatorMode;
    private float savedAnimatorSpeed = 1f;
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
            shieldVisual = transform.Find("Love/Model/AttackPivot/WeaponMount/Shield");
    }

    private void OnDisable()
    {
        bool parryActive = parrying || timeFrozen;

        if (parryRoutine != null)
        {
            StopCoroutine(parryRoutine);
            parryRoutine = null;
        }

        if (timeFrozen)
        {
            // Never un-freeze the world while a menu still owns the freeze.
            if (!GameFlow.Paused && !GameFlow.PhotoMode) Time.timeScale = 1f;
            timeFrozen = false;
        }

        // Only a parry changes the animator; leave authored settings alone when
        // the component is disabled during normal play.
        if (parryActive && animator != null)
        {
            animator.updateMode = savedAnimatorMode;
            animator.speed = savedAnimatorSpeed > 0f ? savedAnimatorSpeed : 1f;
        }

        ParryWorldDimmer.Restore();
        RestoreCameraZoom();
        parrying = false;
        pendingProjectile = null;
        pendingPerfect = false;
    }

    private void Update()
    {
        if (parrying) return;

        if (DeathRunMode.Active)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            return;
        }

        // The shield belongs to the merged Love form. While split, Rose and Blu
        // have neither a shield nor a weapon, so RMB must do nothing for them.
        if (merge != null && !merge.IsMerged)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            return;
        }

        if (body != null && body.scriptedMove)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            return;
        }

        // The crystal frog's tongue owns the body: the captured character cannot
        // raise a shield or parry until it is released.
        if (body != null && body.tongueFrozen)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            return;
        }

        // Merge/UnMerge own the whole Love pose for a couple of seconds. Raising
        // the shield would cut the authored clip through an AnyState transition.
        if (merge != null && merge.IsTransitioning)
        {
            if (held) EndHold();
            held = false;
            parryTimer = 0f;
            return;
        }

        bool pressed = PlayerInput.ShieldPressed();
        bool nowHeld = PlayerInput.ShieldHeld();
        if (DialogueUI.IsDialogueBlockingInput) nowHeld = false;

        if (pressed && !DialogueUI.IsDialogueBlockingInput)
        {
            // The guard window is opened by the press itself, not by holding the
            // button. The player must time the press around the incoming hit; a
            // shield that was merely raised earlier protects nothing.
            parryTimer = parryWindow;

            // A shot that is already in reach also arms its perfect marker and
            // tells the boss that this press had a real attack to answer.
            bool nearAttack = ParryRegistry.SignalPress(PlayerPosition, parryReach);
            if (!nearAttack)
                ShieldPressedWithoutAttack?.Invoke();
        }

        if (nowHeld && !held)
            BeginHold();
        else if (!nowHeld && held)
            EndHold();

        held = nowHeld;
        if (parryTimer > 0f) parryTimer -= Time.unscaledDeltaTime;
    }

    private void BeginHold()
    {
        if (animator != null)
        {
            animator.SetBool(heldParameter, true);
            animator.SetTrigger(startTrigger);
        }
        if (shieldVisual != null) shieldVisual.gameObject.SetActive(true);
    }

    private void EndHold()
    {
        if (animator != null)
        {
            animator.SetBool(heldParameter, false);
            animator.SetTrigger(endTrigger);
        }
        if (shieldVisual != null && !parrying) shieldVisual.gameObject.SetActive(false);
    }

    /// <summary>
    /// True only inside the window opened by a fresh shield press, and only for
    /// a hit coming from the side the shield faces. A held shield is just a
    /// stance and never absorbs a hit on its own. One press guards exactly one
    /// hit: the window is spent on a successful block, so raising the shield
    /// and waiting through it can never soak several attacks.
    /// </summary>
    public bool BlocksFrontal(Vector3 sourcePosition)
    {
        if (merge != null && !merge.IsMerged) return false;
        if (parryTimer <= 0f) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;
        if (body == null) return false;

        Vector3 toSource = sourcePosition - PlayerPosition;
        toSource.z = 0f;
        if (toSource.sqrMagnitude >= 0.0001f &&
            Vector3.Dot(body.FacingVector, toSource.normalized) <= 0.1f)
            return false;

        parryTimer = 0f;
        return true;
    }

    /// <summary>
    /// Called by a parryable projectile before it applies damage. A normal parry
    /// needs a fresh, close RMB press; perfect-capable shots keep that same
    /// option, and a green-star press upgrades it to a perfect parry. Returns
    /// true when the hit must be ignored.
    /// </summary>
    public bool TryParry(IParryableProjectile projectile, Vector3 contactPoint, Vector3 sourcePosition)
    {
        if (parrying || projectile == null || projectile.ParryType == ParryType.NoParry)
            return false;
        if (merge != null && !merge.IsMerged) return false;

        // A perfect-capable shot keeps the ordinary window too: if the green
        // star was not armed by a well-timed press, the same shot can still be
        // parried normally. A perfect press always takes priority.
        bool perfect = projectile.ParryType == ParryType.PerfectParry && projectile.PerfectArmed;
        if (!perfect && parryTimer <= 0f) return false;

        parryTimer = 0f;
        parrying = true;
        pendingProjectile = projectile;
        pendingPerfect = perfect;

        // Apply the dimmer before spawning parry FX so the new FX stay bright.
        ParryWorldDimmer.Apply(body != null ? body.transform : transform, shieldVisual);

        if (animator != null)
            animator.SetTrigger(perfect ? perfectParryTrigger : parryTrigger);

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
        float previousScale = Time.timeScale;
        savedAnimatorMode = animator != null ? animator.updateMode : AnimatorUpdateMode.Normal;
        savedAnimatorSpeed = animator != null && animator.speed > 0f ? animator.speed : 1f;

        Camera cam = Camera.main;
        if (cam != null) savedFov = cam.fieldOfView;

        // The world (including all other actors and shots) stops. Love's animator
        // keeps running on unscaled time so the parry pose is visible.
        Time.timeScale = 0f;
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
            if (animator != null) animator.speed = 0f;
            yield return null;
        }

        if (animator != null) animator.speed = savedAnimatorSpeed;

        // Resume the world BEFORE returning the reflected shot. The projectile is
        // already marked parried, so it can no longer damage the player.
        if (!GameFlow.Paused && !GameFlow.PhotoMode) Time.timeScale = previousScale;
        timeFrozen = false;
        if (animator != null) animator.updateMode = savedAnimatorMode;

        IParryableProjectile projectile = pendingProjectile;
        bool perfect = pendingPerfect;
        pendingProjectile = null;
        pendingPerfect = false;

        if (projectile != null) projectile.ApplyParry(perfect);
        if (perfect && health != null) health.FullRestore();
        ParryWorldDimmer.Restore();
        if (shieldVisual != null && !held) shieldVisual.gameObject.SetActive(false);

        // Ease the camera back out after the parry animation.
        float zoomOut = Mathf.Max(0.01f, freezeDuration * 0.45f);
        float t = 0f;
        while (t < zoomOut)
        {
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
        if (cam == null || savedFov <= 0f) return;
        float eased = amount * amount * (3f - 2f * amount);
        cam.fieldOfView = Mathf.Lerp(savedFov, savedFov * ParryZoomScale, eased);
    }

    private void RestoreCameraZoom()
    {
        if (savedFov > 0f && Camera.main != null) Camera.main.fieldOfView = savedFov;
        savedFov = -1f;

        // The parry changed the lens while the shared building/dialogue zoom was
        // suspended. Re-apply its factor so the camera cannot stay at the parry
        // FOV (or at a stale baseline) after the hit.
        BuildingCameraZoom.ReapplyCurrentFactor();
    }
}
