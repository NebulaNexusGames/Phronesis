using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Every damaging projectile carries one of these three authored modes.
/// NoParry ignores both parries. Parry opens only the timed normal window.
/// PerfectParry keeps that same normal window and adds the later, much shorter
/// perfect window, so both reactions stay available on the same attack.
/// </summary>
public enum ParryType
{
    NoParry,
    Parry,
    PerfectParry
}

/// <summary>Runtime contract used by the player shield to intercept a projectile.</summary>
public interface IParryableProjectile
{
    ParryType ParryType { get; }
    bool PerfectStarLit { get; }
    bool PerfectArmed { get; }
    bool IsWithinReach(Vector3 playerPosition, float reach);
    Transform Source { get; }
    bool TryArmPerfect();
    void ApplyParry(bool perfect);
    /// <summary>Releases a pending contact when the shield sequence is interrupted.</summary>
    void CancelPendingParry();
}

/// <summary>
/// Tracks live parryable shots. A shield press only arms shots that are already
/// close enough to the player; pressing across the map must never parry.
/// </summary>
public static class ParryRegistry
{
    private static readonly HashSet<IParryableProjectile> Active =
        new HashSet<IParryableProjectile>();
    private static IParryableProjectile[] pressSnapshot = System.Array.Empty<IParryableProjectile>();

    public static void Register(IParryableProjectile projectile)
    {
        if (projectile == null) return;
        if (projectile is MonoBehaviour behaviour && behaviour == null) return;
        Active.Add(projectile);
    }

    public static void Unregister(IParryableProjectile projectile)
    {
        if (projectile != null) Active.Remove(projectile);
    }

    /// <summary>
    /// Called once on the RMB press frame, before any contact is resolved.
    /// Returns true when at least one parryable shot was close enough to react.
    /// When armedCollector is given, receives every projectile whose perfect
    /// marker was lit and armed by THIS press (not by an older press).
    /// </summary>
    public static bool SignalPress(Vector3 playerPosition, float reach, HashSet<IParryableProjectile> armedCollector = null)
    {
        if (Active.Count == 0 || reach <= 0f) return false;

        int count = Active.Count;
        if (pressSnapshot.Length < count)
            pressSnapshot = new IParryableProjectile[Mathf.Max(count, pressSnapshot.Length * 2)];
        Active.CopyTo(pressSnapshot);

        bool nearShot = false;
        for (int i = 0; i < count; i++)
        {
            IParryableProjectile projectile = pressSnapshot[i];
            if (projectile == null) continue;
            if (projectile is MonoBehaviour behaviour && behaviour == null)
            {
                Active.Remove(projectile);
                continue;
            }
            if (!projectile.IsWithinReach(playerPosition, reach)) continue;

            nearShot = true;
            if (projectile.TryArmPerfect() && armedCollector != null)
                armedCollector.Add(projectile);
        }
        return nearShot;
    }

    public static void Clear()
    {
        Active.Clear();
        System.Array.Clear(pressSnapshot, 0, pressSnapshot.Length);
    }
}

/// <summary>
/// Shared parry state for both dummy retaliation shots and real weapon
/// projectiles. Subclasses only decide how their own velocity/owner changes.
/// </summary>
public abstract class ParryableProjectile : MonoBehaviour, IParryableProjectile
{
    /// <summary>How long the green marker stays lit after it ignites.</summary>
    public const float PerfectParryWindow = 0.3f;

    public static readonly Color BlueStarColor = new Color(0.25f, 0.62f, 1f, 1f);
    public static readonly Color PerfectStarColor = new Color(0.25f, 1f, 0.5f, 1f);

    private const float BlueStarDuration = 30f;

    public ParryType parryType = ParryType.NoParry;

    [Header("Parry feedback")]
    [SerializeField] private string parryImpactSound = "ThrowHit";

    private Transform source;
    private Collider sourceCollider;
    private GameObject blueStarFx;
    private GameObject greenStarFx;
    private float perfectStarTimer;
    private bool perfectArmed;
    private bool registered;

    // The perfect marker belongs to the flight path memorized at firing time.
    private Vector3 pathStart;
    private Vector3 pathDirection;
    private float pathLength;
    private bool perfectStarPending;
    private bool perfectStarSpawned;

    /// <summary>
    /// Raised when a shot starts reflecting. This event deliberately does not
    /// apply damage: the boss brain counts a player parry only from the reflected
    /// attack's later contact callback, after it reaches the boss.
    /// </summary>
    public static event System.Action<ParryableProjectile> Parried;

    public ParryType ParryType => parryType;
    public bool PerfectStarLit => parryType == ParryType.PerfectParry && perfectStarTimer > 0f;
    public bool PerfectArmed => perfectArmed;
    public Transform Source => source;
    public bool IsParried { get; private set; }
    /// <summary>True when Mecha Love, rather than the player shield, parried this attack.</summary>
    public bool ParriedByBoss { get; private set; }

    /// <summary>
    /// True when gameplay contacts must wait. Unity can still call Update and
    /// physics callbacks with a zero clock, so a zero dt alone is not a guard.
    /// </summary>
    protected bool GameplaySuspended =>
        ReplayManager.IsPlaying || GameFlow.Paused || GameFlow.PhotoModePaused ||
        EntityAnimationGroup.IsFrozen || PlayerShield.WorldFrozen || Time.timeScale <= 0f;

    /// <summary>Assigns a random mode to shots that have no authored parry type.</summary>
    public void RandomizeParryType()
    {
        parryType = (ParryType)Random.Range(0, 3);
    }

    /// <summary>
    /// Spawns the blue normal-parry marker on the shot itself. Perfect shots do
    /// NOT get their green marker here: it ignites later, halfway to the target
    /// that was memorized when the shot was fired.
    /// </summary>
    protected void BeginParry(Transform firedFrom, Vector3 memorizedTarget)
    {
        source = firedFrom;
        sourceCollider = null;
        perfectArmed = false;
        IsParried = false;
        ParriedByBoss = false;
        perfectStarTimer = 0f;
        perfectStarSpawned = false;
        ReleaseStars();

        Vector3 start = transform.position;
        Vector3 toTarget = memorizedTarget - start;
        toTarget.z = 0f;
        pathLength = toTarget.magnitude;
        pathStart = start;
        pathDirection = pathLength > 0.0001f ? toTarget / pathLength : Vector3.zero;
        perfectStarPending = parryType == ParryType.PerfectParry && pathLength > 0.0001f;

        if (parryType != ParryType.NoParry)
        {
            blueStarFx = GameplayFx.SpawnStar(start, BlueStarColor, BlueStarDuration);
            GameplayFx.Play("ShieldStarIgniteBlue", 0.55f);
        }

        if (parryType == ParryType.NoParry)
        {
            if (registered)
            {
                registered = false;
                ParryRegistry.Unregister(this);
            }
        }
        else if (!registered)
        {
            registered = true;
            ParryRegistry.Register(this);
        }
    }

    /// <summary>
    /// Advances the perfect marker and its short lit window. Call once per frame
    /// with the shot's current position; the marker point itself is fixed.
    /// </summary>
    protected void TickParry(float dt)
    {
        if (perfectStarPending && !perfectStarSpawned && pathLength > 0.0001f)
        {
            Vector3 travelled = transform.position - pathStart;
            travelled.z = 0f;
            if (Vector3.Dot(travelled, pathDirection) >= pathLength * 0.5f)
            {
                perfectStarPending = false;
                perfectStarSpawned = true;
                perfectStarTimer = PerfectParryWindow;
                Vector3 halfWay = pathStart + pathDirection * pathLength * 0.5f;
                greenStarFx = GameplayFx.SpawnStar(halfWay, PerfectStarColor, PerfectParryWindow);
                GameplayFx.Play("ShieldStarIgnitePerfectGreen", 0.55f);
            }
        }

        if (perfectStarTimer <= 0f) return;

        perfectStarTimer -= dt;
        if (perfectStarTimer > 0f) return;

        perfectStarTimer = 0f;
        ReleaseGreenStar();
        // A press made while the star was lit stays armed until contact, even if
        // the marker itself expires a fraction of a second later.
    }

    /// <summary>Only a shot already near the player can be parried by a fresh press.</summary>
    public bool IsWithinReach(Vector3 playerPosition, float reach)
    {
        if (IsParried || parryType == ParryType.NoParry || reach <= 0f) return false;

        Vector3 delta = transform.position - playerPosition;
        delta.z = 0f;
        return delta.sqrMagnitude <= reach * reach;
    }

    public bool TryArmPerfect()
    {
        if (!PerfectStarLit) return false;
        perfectArmed = true;
        return true;
    }

    public void ApplyParry(bool perfect)
    {
        if (IsParried || parryType == ParryType.NoParry) return;

        perfectArmed = false;
        perfectStarTimer = 0f;
        perfectStarPending = false;
        perfectStarSpawned = true;
        IsParried = true;
        ParriedByBoss = false;
        ReleaseStars();
        OnParry(perfect);
        Parried?.Invoke(this);

        // Played by PlayerShield only after timeScale is restored, i.e. after the
        // parry animation/freeze is over and the reflected shot starts moving.
        GameplayFx.PlayAt(transform.position, parryImpactSound, 1f);
    }

    /// <summary>
    /// Boss-side parry. Player-owned thrown weapons are often authored NoParry
    /// because the player shield must not parry them; that authoring flag does
    /// not prevent Mecha Love from catching and returning the weapon.
    /// </summary>
    public void ApplyBossParry(bool perfect)
    {
        if (IsParried) return;

        perfectArmed = false;
        perfectStarTimer = 0f;
        perfectStarPending = false;
        perfectStarSpawned = true;
        IsParried = true;
        ParriedByBoss = true;
        ReleaseStars();
        OnParry(perfect);
        Parried?.Invoke(this);
        GameplayFx.PlayAt(transform.position, parryImpactSound, 1f);
    }

    /// <summary>Direction from the current position back to the original shooter.</summary>
    protected Vector3 DirectionToSource(Vector3 fallback = default)
    {
        if (fallback.sqrMagnitude < 0.0001f) fallback = -transform.forward;
        fallback.z = 0f;
        if (source == null) return fallback.normalized;

        // Aim at the shooter's actual hit volume, not its root transform. The red
        // dummy's root sits below its tall trigger box, so using the root made every
        // reflected shot pass underneath the collider.
        Vector3 target = source.position;
        Collider collider = sourceCollider;
        if (collider == null || !collider.gameObject.activeInHierarchy)
        {
            collider = source.GetComponentInChildren<Collider>();
            sourceCollider = collider;
        }
        if (collider != null)
        {
            Vector3 closest = collider.ClosestPoint(transform.position);
            target = closest.sqrMagnitude > 0.0001f ? closest : collider.bounds.center;
        }

        Vector3 direction = target - transform.position;
        direction.z = 0f;
        return direction.sqrMagnitude > 0.0001f ? direction.normalized : fallback.normalized;
    }

    protected float ParryDamageMultiplier(bool perfect) => perfect ? 3f : 2f;
    protected float ParrySpeedMultiplier(bool perfect) => perfect ? 1.6f : 1.15f;

    protected void ReleaseStars()
    {
        ReleaseBlueStar();
        ReleaseGreenStar();
    }

    private void ReleaseBlueStar()
    {
        if (blueStarFx == null) return;
        Destroy(blueStarFx);
        blueStarFx = null;
    }

    private void ReleaseGreenStar()
    {
        if (greenStarFx == null) return;
        Destroy(greenStarFx);
        greenStarFx = null;
    }

    /// <summary>
    /// Cancels a parry that was accepted by PlayerShield but whose freeze was
    /// interrupted before ApplyParry ran. Subclasses use this to release their
    /// pending-contact gate without turning the attack into a reflection.
    /// </summary>
    public void CancelPendingParry()
    {
        if (IsParried) return;
        // The press that armed this shot is over. Keep the authored star timer
        // and registration alive so the resumed attack can be parried by a new
        // press, but never let the old press supply a perfect-parry flag later.
        perfectArmed = false;
        OnParryCancelled();
    }

    protected virtual void OnParryCancelled() { }

    protected abstract void OnParry(bool perfect);

    protected virtual void OnEnable()
    {
        // Projectiles are short-lived runtime actors. Register them as soon as
        // they appear instead of relying on a later scene-wide replay scan.
        ReplayManager.RegisterCommandReplayActor(transform);

        // OnDisable unregisters the shot. Re-enabling an already initialized,
        // unparried shot must restore its shield-press registration too.
        if (!registered && parryType != ParryType.NoParry && !IsParried)
        {
            registered = true;
            ParryRegistry.Register(this);
        }
    }

    protected virtual void OnDisable()
    {
        if (registered)
        {
            registered = false;
            ParryRegistry.Unregister(this);
        }
        ReleaseStars();
    }

    protected virtual void OnDestroy()
    {
        if (registered)
        {
            registered = false;
            ParryRegistry.Unregister(this);
        }
        ReleaseStars();
    }
}
