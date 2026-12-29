using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Projectile fired by the red training dummy. It travels on the player's plane,
/// leaves the same white square trail as the player's weapons and applies exactly
/// one damage when it reaches a damageable target. Never damages its owner.
/// Every shot carries one of the three authored parry modes.
/// </summary>
[DisallowMultipleComponent]
public class DummyProjectile : ParryableProjectile
{
    [SerializeField] private float lifetime = 5f;
    [SerializeField] private int damage = 1;

    private Vector3 velocity;
    private GameObject owner;
    private float planeZ;
    private float age;
    private bool hitApplied;
    private TrailEmitter trail;
    private float parrySpeed;
    private bool parryPending;
    private Collider[] overlapBuffer;
    private readonly List<MonoBehaviour> behaviours = new List<MonoBehaviour>(16);

    public void Initialize(Vector3 initialVelocity, GameObject ownerObject, float targetZ = 0f,
        ParryType mode = ParryType.NoParry, Vector3 memorizedTarget = default)
    {
        velocity = initialVelocity;
        velocity.z = 0f;
        owner = ownerObject;
        planeZ = targetZ;
        age = 0f;
        hitApplied = false;
        parryPending = false;
        parrySpeed = velocity.magnitude;
        parryType = mode;

        transform.position = new Vector3(transform.position.x, transform.position.y, planeZ);

        // A kinematic body guarantees trigger callbacks even though the visual
        // projectile is moved manually. Continuous detection keeps fast shots from
        // tunnelling through the player collider.
        Rigidbody body = GetComponent<Rigidbody>();
        if (body == null) body = gameObject.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.constraints = RigidbodyConstraints.FreezePositionZ | RigidbodyConstraints.FreezeRotation;

        trail = GetComponent<TrailEmitter>();
        if (trail == null) trail = gameObject.AddComponent<TrailEmitter>();
        trail.Initialize(Color.white, 0.022f, 0.85f, 0.42f, Vector3.zero, -1f, "Debris");

        BeginParry(owner != null ? owner.transform : null, memorizedTarget);
    }

    private void Update()
    {
        // PlayerShield applies the reflection only after its freeze. Keep the
        // shot stationary and do not let its old lifetime expire meanwhile.
        if (parryPending || GameplaySuspended) return;

        float dt = Time.deltaTime;
        age += dt;
        TickParry(dt);

        if (IsParried && owner == null && parrySpeed > 0f)
        {
            Vector3 direction = DirectionToSource(-velocity.normalized);
            velocity = Vector3.Lerp(velocity, direction * parrySpeed, dt * 8f);
            velocity.z = 0f;
        }

        Vector3 pos = transform.position + velocity * dt;
        pos.z = planeZ;
        transform.position = pos;

        // Physics triggers are the primary path; this overlap is a safety net for
        // the side-view plane so the red dummy's retaliation never silently misses.
        TryHit();
        if (age > lifetime) Destroy(gameObject);
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!parryPending) ApplyHit(other);
    }

    private void TryHit()
    {
        if (GameplaySuspended) return;
        // The authored player collider sits at z ~= -2 while the red dummy trigger
        // sits at z = 0. A spherical query on the projectile plane can only reach
        // one of them. Use a thin side-view box that spans both planes, keeping the
        // X/Y hit area tight while allowing the reflected shot to actually overlap
        // the dummy that fired it.
        float zHalf = Mathf.Max(2.5f, Mathf.Abs(planeZ) + 1.5f);
        int hitCount = DamageQueryFilter.OverlapBoxNonAlloc(transform.position,
            new Vector3(0.6f, 0.6f, zHalf), Quaternion.identity, ~0,
            QueryTriggerInteraction.Collide, ref overlapBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            if (ApplyHit(overlapBuffer[i])) return;
        }
    }

    private bool ApplyHit(Collider other)
    {
        if (hitApplied || parryPending || GameplaySuspended || DamageQueryFilter.IsIgnored(other)) return false;

        // A reflected shot belongs to the player's side: it must fly past Love and
        // strike the shooter, not immediately overlap the player and deal damage.
        bool behavioursReady = false;
        if (IsParried)
        {
            DamageQueryFilter.GetBehaviours(other, behaviours);
            behavioursReady = true;
            if (IsPlayerCollider(behaviours)) return false;
        }

        if (owner != null && (other.gameObject == owner || other.transform.IsChildOf(owner.transform)))
            return false;

        if (!behavioursReady) DamageQueryFilter.GetBehaviours(other, behaviours);
        for (int i = 0; i < behaviours.Count; i++)
        {
            MonoBehaviour behaviour = behaviours[i];
            if (behaviour is IDamageable damageable)
            {
                damageable.TakeDamage(damage, velocity.normalized);
                Finish();
                return true;
            }

            // PlayerHealth is the player's damage target but does not implement
            // IDamageable, so handle it explicitly for dummy retaliation shots.
            if (behaviour is PlayerHealth player)
            {
                Vector3 source = owner != null ? owner.transform.position
                    : transform.position - velocity.normalized;
                if (PlayerShield.Instance != null &&
                    PlayerShield.Instance.TryParry(this, transform.position, source))
                {
                    // Keep the shot alive through the freeze so it can be reflected
                    // after the pause. OnParry clears this guard and retargets it.
                    parryPending = true;
                    hitApplied = true;
                    return true;
                }

                // RMB held before the star window is still a shield: it absorbs a
                // frontal shot, but never reflects it and never counts as a parry.
                if (PlayerShield.Instance != null && PlayerShield.Instance.BlocksFrontal(source))
                {
                    Finish();
                    return true;
                }

                player.TakeDamage(damage, source);
                Finish();
                return true;
            }
        }
        return false;
    }

    protected override void OnParryCancelled()
    {
        parryPending = false;
        hitApplied = false;
    }

    protected override void OnParry(bool perfect)
    {
        parryPending = false;
        age = 0f;
        damage = Mathf.Max(1, Mathf.RoundToInt(damage * ParryDamageMultiplier(perfect)));
        parrySpeed = Mathf.Max(5f, velocity.magnitude * ParrySpeedMultiplier(perfect));
        velocity = DirectionToSource(-velocity.normalized) * parrySpeed;
        velocity.z = 0f;

        // Once reflected the shot belongs to the player again: it must be able to
        // strike the original shooter instead of being filtered out as its own.
        owner = null;
        hitApplied = false;
        if (trail != null)
        {
            trail.enabled = true;
            trail.Initialize(perfect ? new Color(0.25f, 1f, 0.5f, 1f) : new Color(0.25f, 0.62f, 1f, 1f),
                0.022f, 0.85f, 0.42f, Vector3.zero, -1f, "Debris");
        }
    }

    private static bool IsPlayerCollider(List<MonoBehaviour> behaviours)
    {
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is BossHealth) return false;
        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] is PlayerHealth || behaviours[i] is CharacterBody) return true;
        }
        return false;
    }

    private void Finish()
    {
        hitApplied = true;
        ReleaseStars();
        if (trail != null) trail.enabled = false;
        Destroy(gameObject);
    }
}
