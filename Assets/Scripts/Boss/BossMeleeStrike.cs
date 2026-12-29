using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Short-lived parryable melee arc used by the boss for sword / hammer / knife
/// attacks. The weapon itself is shown by the normal Love animation clips on
/// the boss model; this component supplies the damage/parry hit volume on the
/// gameplay plane. The player shield can reflect it exactly like a projectile.
/// </summary>
[DisallowMultipleComponent]
public class BossMeleeStrike : ParryableProjectile
{
    private Vector3 velocity;
    private GameObject owner;
    private float planeZ;
    private float age;
    private float lifetime = 0.5f;
    private int damage = 1;
    private float parrySpeed;
    private bool finished;
    private float windupTimer;
    private bool launched;
    private bool applyAmount;
    private bool homing;
    private Vector3 homingTarget;
    private CharacterBody homingBody;
    private Collider[] overlapBuffer;
    private readonly List<MonoBehaviour> behaviours = new List<MonoBehaviour>(16);

    /// <summary>
    /// Creates a telegraphed melee arc. The arc sits still (with its parry star
    /// visible) for windupTime seconds before it lunges, giving the player a real
    /// chance to react instead of being hit the frame it appears.
    /// </summary>
    public void Initialize(Vector3 direction, GameObject ownerObject, int hitDamage,
        float life, float speed, ParryType mode, Vector3 memorizedTarget,
        float windupTime = 0.26f, bool applyDamageAmount = false, bool homeToTarget = false,
        CharacterBody targetBody = null)
    {
        direction.z = 0f;
        if (direction.sqrMagnitude < 0.0001f) direction = Vector3.right;
        direction.Normalize();

        velocity = direction * Mathf.Max(1f, speed);
        owner = ownerObject;
        damage = Mathf.Max(1, hitDamage);
        lifetime = Mathf.Max(0.1f, life);
        parrySpeed = velocity.magnitude;
        age = 0f;
        finished = false;
        windupTimer = Mathf.Max(0f, windupTime);
        launched = windupTimer <= 0f;
        applyAmount = applyDamageAmount;
        homing = homeToTarget;
        homingTarget = memorizedTarget;
        homingBody = homeToTarget ? targetBody : null;

        planeZ = ownerObject != null ? ownerObject.transform.position.z : transform.position.z;
        transform.position = new Vector3(transform.position.x, transform.position.y, planeZ);

        parryType = mode;
        BeginParry(ownerObject != null ? ownerObject.transform : null,
            memorizedTarget.sqrMagnitude > 0.0001f
                ? memorizedTarget
                : transform.position + direction * 4f);
    }

    private void Update()
    {
        if (finished || GameplaySuspended) return;

        float dt = Time.deltaTime;
        TickParry(dt);

        // Telegraph: the arc hangs in place with its parry star for a moment.
        // It cannot damage anything until that wind-up is over.
        if (!launched)
        {
            windupTimer -= dt;
            if (windupTimer > 0f) return;
            launched = true;
        }

        age += dt;

        // Knife and hammer track the live player body (with the predicted point
        // as fallback), so a jumping or moving target is not missed on a fixed line.
        if (homing && !IsParried)
        {
            Vector3 target = homingBody != null
                ? homingBody.Position + Vector3.up * 0.8f
                : homingTarget;
            Vector3 toTarget = target - transform.position;
            toTarget.z = 0f;
            if (toTarget.sqrMagnitude > 0.001f)
            {
                Vector3 desired = toTarget.normalized * parrySpeed;
                velocity = Vector3.Lerp(velocity, desired, dt * 12f);
                velocity.z = 0f;
            }
        }

        if (IsParried && owner == null && parrySpeed > 0f)
        {
            Vector3 back = DirectionToSource(-velocity.normalized);
            velocity = Vector3.Lerp(velocity, back * parrySpeed, dt * 10f);
            velocity.z = 0f;
        }

        Vector3 pos = transform.position + velocity * dt;
        pos.z = planeZ;
        transform.position = pos;

        CheckContact();
        if (finished) return;

        if (age >= lifetime)
        {
            // A reflected arc expires without contact, so it cannot count as a
            // boss parry; only an actual hit reaches BossController.
            Finish();
        }
    }

    private void CheckContact()
    {
        if (finished || GameplaySuspended) return;

        int hitCount = DamageQueryFilter.OverlapBoxNonAlloc(transform.position,
            new Vector3(0.75f, 1.5f, 2.5f), Quaternion.identity, ~0,
            QueryTriggerInteraction.Collide, ref overlapBuffer);

        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = overlapBuffer[i];
            if (hit == null || DamageQueryFilter.IsIgnored(hit)) continue;
            if (owner != null && (hit.gameObject == owner || hit.transform.IsChildOf(owner.transform))) continue;

            DamageQueryFilter.GetBehaviours(hit, behaviours);

            // A reflected arc belongs to the player now: it must pass through
            // Love on its way back to the boss instead of hurting the player.
            if (IsParried)
            {
                bool playerCollider = false;
                for (int b = 0; b < behaviours.Count; b++)
                {
                    if (behaviours[b] is PlayerHealth)
                    {
                        playerCollider = true;
                        break;
                    }
                }
                if (playerCollider) continue;
            }

            for (int b = 0; b < behaviours.Count; b++)
            {
                if (behaviours[b] is PlayerHealth player)
                {
                    ApplyToPlayer(player);
                    return;
                }

                if (IsParried && behaviours[b] is BossHealth bossHealth)
                {
                    BossController boss = bossHealth.GetComponentInParent<BossController>();
                    if (boss != null && !ParriedByBoss && Source == boss.transform)
                    {
                        boss.OnReflectedProjectileHit(this);
                        Finish();
                        return;
                    }
                    // A boss-parried melee attack must never hurt its parrier.
                    if (ParriedByBoss) continue;
                }

                // Once reflected, the arc is the player's attack. Let it be
                // consumed by whatever damageable it reaches (the boss).
                if (IsParried && behaviours[b] is IDamageable damageable)
                {
                    damageable.TakeDamage(damage, velocity.normalized);
                    Finish();
                    return;
                }
            }
        }
    }

    private void ApplyToPlayer(PlayerHealth player)
    {
        Vector3 source = owner != null ? owner.transform.position
            : transform.position - velocity.normalized;

        if (PlayerShield.Instance != null &&
            PlayerShield.Instance.TryParry(this, transform.position, source))
        {
            // Keep the arc alive through the freeze; OnParry retargets it.
            finished = true;
            return;
        }

        if (PlayerShield.Instance != null && PlayerShield.Instance.BlocksFrontal(source))
        {
            Finish();
            return;
        }

        DeathLog.SetPendingCause(DeathLog.MechaLove);
        player.TakeDamage(damage, source, applyAmount);
        Finish();
    }

    protected override void OnParryCancelled()
    {
        // The accepted parry was interrupted before it could reflect the arc.
        // Resume the original attack instead of leaving it permanently finished.
        finished = false;
    }

    protected override void OnParry(bool perfect)
    {
        finished = false;
        age = 0f;
        damage = Mathf.Max(1, Mathf.RoundToInt(damage * ParryDamageMultiplier(perfect)));
        parrySpeed = Mathf.Max(6f, velocity.magnitude * ParrySpeedMultiplier(perfect));
        velocity = DirectionToSource(-velocity.normalized) * parrySpeed;
        velocity.z = 0f;
        owner = null;
        homing = false;
    }

    private void Finish()
    {
        if (finished && age <= 0f) return;
        finished = true;
        ReleaseStars();
        Destroy(gameObject);
    }
}
