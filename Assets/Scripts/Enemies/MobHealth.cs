using UnityEngine;

public class MobHealth : MonoBehaviour
{
    [Header("ХП")]
    [SerializeField] private int maxHp = 3;

    private int hp;
    private int pendingHp = -1;
    private bool started;
    private bool hpRestored;

    public int Hp => hp;
    public int MaxHp => maxHp;
    public bool IsDead => hp <= 0;

    /// <summary>Raised once, before the dead mob is deactivated.</summary>
    public static event System.Action<MobHealth> Died;

    /// <summary>Raised on the damaged mob itself for per-instance hurt reactions.</summary>
    public event System.Action<MobHealth> Damaged;

    private void Start()
    {
        if (hpRestored)
        {
            if (pendingHp >= 0) hp = Mathf.Clamp(pendingHp, 0, maxHp);
        }
        else
        {
            hp = pendingHp >= 0 ? Mathf.Clamp(pendingHp, 0, maxHp) : maxHp;
        }
        pendingHp = -1;
        started = true;
    }

    /// <summary>
    /// Restores hit points from a save. Safe both before and after Start: a
    /// value stored before Start is applied when the component initialises.
    /// </summary>
    public void RestoreHp(int value)
    {
        int clamped = Mathf.Clamp(value, 0, maxHp);
        hpRestored = true;
        if (started)
        {
            hp = clamped;
        }
        else
        {
            hp = clamped;
            pendingHp = clamped;
        }
    }

    public void TakeDamage(int amount) => TakeDamage(amount, "MobHit");

    /// <summary>Optional weapon-specific impact sound; null/empty uses the default.</summary>
    public void TakeDamage(int amount, string hitSound)
    {
        if (IsDead || amount <= 0) return;

        int before = hp;
        hp = Mathf.Max(0, hp - amount);
        int applied = Mathf.Max(1, before - hp);

        Vector3 effectPoint = transform.position + Vector3.up * 0.85f;
        DamageNumber.Spawn(applied, transform.position + Vector3.up * 1.1f,
            new Color(1f, 0.82f, 0.25f, 1f));
        GameplayFx.SpawnMobHit(effectPoint, string.IsNullOrEmpty(hitSound) ? "MobHit" : hitSound);

        Damaged?.Invoke(this);

        if (IsDead) Die();
    }

    public void Heal(int amount)
    {
        if (IsDead) return;
        hp = Mathf.Min(maxHp, hp + amount);
    }

    /// <summary>
    /// Lets a spawner set the authored HP for its own kind after adding this
    /// component at runtime. The scene file itself is left untouched.
    /// </summary>
    public void ConfigureMaxHp(int value)
    {
        maxHp = Mathf.Max(1, value);
        if (!hpRestored)
        {
            hp = maxHp;
        }
        else
        {
            hp = Mathf.Clamp(hp, 0, maxHp);
            if (!started && pendingHp >= 0) pendingHp = Mathf.Clamp(pendingHp, 0, maxHp);
        }
    }

    private void Die()
    {
        Died?.Invoke(this);
        gameObject.SetActive(false);
    }

    private void OnDrawGizmos()
    {
#if UNITY_EDITOR
        int displayHp = Application.isPlaying ? hp : maxHp;
        UnityEditor.Handles.Label(
            transform.position + Vector3.up * 0.8f,
            $"HP: {displayHp}/{maxHp}"
        );
#endif
    }
}
