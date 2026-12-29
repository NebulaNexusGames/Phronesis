using UnityEngine;

/// <summary>
/// The boss carries two four-point mech health pools: Blu (blue) is the armoured
/// front mech, Rose (pink) is the core behind it. Every hit lands on Blu first;
/// Blu can never drop below one point while Rose lives, so the overflow passes to
/// Rose. Each parry removes exactly one point, and the escape/death sequence
/// begins as soon as Rose reaches one HP.
/// The boss is also immune to poison: acid clouds skip it, so his own acid throw
/// can never melt the armour he fights in.
/// </summary>
[DisallowMultipleComponent]
public class BossHealth : MonoBehaviour, IDamageable, IPoisonImmune
{
    public const int MaxHalfHp = 4;

    [Header("Health halves")]
    [SerializeField] private int roseHp = MaxHalfHp;
    [SerializeField] private int bluHp = MaxHalfHp;

    [Header("References (auto-resolved)")]
    [SerializeField] private BossController controller;

    [Header("Tactility (Mecha Love's own, slower heal meter)")]
    [Tooltip("Fill per second. Slower than the player's 0.15; any damage resets it.")]
    [SerializeField] private float tactilityFillSpeed = 0.05f;
    [Tooltip("How many boss HP points are restored when the meter reaches full.")]
    [SerializeField] private int tactilityHealPoints = 1;

    /// <summary>Raised whenever a half changes, so the HUD can redraw.</summary>
    public event System.Action<BossHealth> Changed;

    /// <summary>Raised once when Rose reaches the one-HP escape threshold.</summary>
    public event System.Action<BossHealth> DefeatedEvent;

    public int RoseHp => roseHp;
    public int BluHp => bluHp;
    public int ParriesTaken { get; private set; }
    public bool FightStarted { get; private set; }
    public bool Defeated { get; private set; }
    /// <summary>Mecha Love's tactility charge, 0..1. Full heals his HP.</summary>
    public float Tactility => tactility;

    private BossArena arena;
    private float invulnerableUntil;
    private float tactility;

    private static bool GameplaySuspended =>
        ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
        GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen ||
        Time.timeScale <= 0f;

    /// <summary>True while the boss is staggered after a successful player parry.</summary>
    public bool IsInvulnerable => Time.time < invulnerableUntil;

    /// <summary>Grants the post-parry stun its invulnerability window.</summary>
    public void BeginStun(float duration)
    {
        if (GameplaySuspended) return;
        invulnerableUntil = Mathf.Max(invulnerableUntil, Time.time + Mathf.Max(0f, duration));
    }

    private void Awake()
    {
        if (controller == null) controller = GetComponent<BossController>();
        arena = FindAnyObjectByType<BossArena>();
    }

    private void Start()
    {
        // The boss is activated by the arena. If the arena has not begun the
        // fight yet, present full bars; the arena calls BeginFight on spawn.
        if (!FightStarted)
        {
            roseHp = MaxHalfHp;
            bluHp = MaxHalfHp;
            Changed?.Invoke(this);
        }
    }

    /// <summary>Resets both halves for a fresh encounter.</summary>
    public void BeginFight()
    {
        roseHp = MaxHalfHp;
        bluHp = MaxHalfHp;
        ParriesTaken = 0;
        Defeated = false;
        invulnerableUntil = 0f;
        tactility = 0f;
        FightStarted = true;
        Changed?.Invoke(this);
    }

    public void EndFight()
    {
        FightStarted = false;
        tactility = 0f;
    }

    /// <summary>Applies a recorded health snapshot without firing defeat side effects.</summary>
    public void ApplyReplaySnapshot(int blu, int rose, bool fightStarted, bool defeated)
    {
        bluHp = Mathf.Clamp(blu, 0, MaxHalfHp);
        roseHp = Mathf.Clamp(rose, 0, MaxHalfHp);
        FightStarted = fightStarted;
        Defeated = defeated;
        // A snapshot is a new playback boundary, not a continuation of the
        // live encounter. Do not carry a stale stagger or parry counter into
        // the restored health state (or let it suppress the next real parry).
        invulnerableUntil = 0f;
        ParriesTaken = 0;
        tactility = 0f;
        Changed?.Invoke(this);
    }

    /// <summary>
    /// Fills after the boss's parry stun ends, like the player's own meter. It
    /// never fills while he is stunned; a player hit resets it to zero.
    /// </summary>
    private void Update()
    {
        if (GameplaySuspended || !FightStarted || Defeated) return;
        if (controller != null && controller.IsStunned) return;

        tactility = Mathf.Clamp01(tactility + tactilityFillSpeed * Time.deltaTime);
        if (tactility >= 1f) UseTactility();
    }

    /// <summary>
    /// The full meter is spent in one heal: Mecha Love restores his health and
    /// starts charging again from zero.
    /// </summary>
    private void UseTactility()
    {
        // Update normally owns this call, but keep the heal itself guarded so
        // a direct/replay-driven call cannot consume a full meter while the
        // world is suspended.
        if (GameplaySuspended) return;
        tactility = 0f;

        bool healed = false;
        for (int i = 0; i < Mathf.Max(1, tactilityHealPoints); i++)
        {
            if (roseHp < MaxHalfHp)
            {
                roseHp++;
                healed = true;
            }
            else if (bluHp < MaxHalfHp)
            {
                bluHp++;
                healed = true;
            }
        }

        if (healed) Changed?.Invoke(this);
    }

    /// <summary>
    /// Called for every boss attack the player successfully parries. The counter
    /// deals one point of damage through the ordinary routing (Blu first, Rose
    /// once Blu is down to its last point).
    /// </summary>
    public void RegisterPlayerParry()
    {
        if (GameplaySuspended || !FightStarted || Defeated || IsInvulnerable) return;

        ParriesTaken++;
        ReplayManager.RecordEvent("BossParried", "Blu=" + bluHp + ";Rose=" + roseHp);
        ApplyHits(1);
    }

    // ------------------------------------------------------------- damage ---

    public void TakeDamage(int amount) => TakeDamage(amount, Vector3.zero);

    /// <summary>
    /// Ordinary weapon contacts only produce feedback. BossController consumes
    /// those contacts through its parry/deflect routing; this method must never
    /// bypass that rule and remove health directly. RegisterPlayerParry is the
    /// sole gameplay entry point that applies boss damage.
    /// </summary>
    public void TakeDamage(int amount, Vector3 hitDirection)
    {
        if (amount <= 0 || !FightStarted || Defeated) return;
        if (controller != null) controller.PlayWeaponHit(hitDirection);
    }

    private void ApplyHits(int amount)
    {
        for (int i = 0; i < amount && roseHp > 0; i++)
        {
            if (bluHp > 1)
                bluHp--;
            else
                roseHp--;
        }

        if (bluHp < 1) bluHp = 1;
        // Any real damage disrupts the boss's heal charge.
        tactility = 0f;
        Changed?.Invoke(this);

        if (roseHp <= 1) Defeat();
    }

    private void Defeat()
    {
        if (Defeated) return;

        // Keep the terminal value at one: the death/escape trigger is the
        // transition into the last HP, not a hidden extra hit that removes it.
        roseHp = 1;
        bluHp = 1;
        Defeated = true;
        ReplayManager.RecordEvent("BossDefeated", "final HP = 1");
        FightStarted = false;
        Changed?.Invoke(this);
        DefeatedEvent?.Invoke(this);
        if (arena != null) arena.BeginBossEscape();
    }
}
