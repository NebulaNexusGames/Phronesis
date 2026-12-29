using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class PlayerHealth : MonoBehaviour, IInteractionPromptSource
{
    private enum Half { None, Blu, Rose }

    public static PlayerHealth Instance { get; private set; }

    [Header("Персонажи")]
    [SerializeField] private MergeController merge;

    [Header("ХП")]
    [SerializeField] private int maxHp = 3;

    [Header("Трупы")]
    [SerializeField] private GameObject bluCorpse;
    [SerializeField] private GameObject roseCorpse;
    // The corpse drops on the frame after death. A small delay can still be
    // authored in the inspector, but by default the body is left immediately.
    [SerializeField] private float corpseDelay = 0f;
    [SerializeField] private float reviveHoldTime = 1.5f;

    // The animated corpse shares the character's rig root, so the death
    // position is used directly instead of the old authored pivot offset.
    private Vector3 deathPosition;

    [Header("Шкала тактильности")]
    [Tooltip("Скорость заполнения, единиц в секунду.")]
    [SerializeField] private float tactilityFillSpeed = 0.15f;
    [Tooltip("Сколько секунд Blu и Rose должны смотреть друг на друга, чтобы шкала начала расти вне боя с боссом.")]
    [SerializeField] private float gazeHoldTime = 0.2f;
    [Tooltip("Допуск касания между Blu и Rose. Вне боя шкала растёт только когда они касаются друг друга.")]
    [SerializeField] private float tactilityTouchTolerance = 0.05f;
    [SerializeField] private float tactilityLerpSpeed = 2.5f;
    [SerializeField] private float healDuration = 2f;

    [Header("Интерфейс — ячейки HP")]
    [SerializeField] private GameObject[] bluHpCells;
    [SerializeField] private GameObject[] roseHpCells;
    [SerializeField] private Slider tactilitySlider;

    [Header("Экран смерти")]
    [SerializeField] private GameObject deathScreen;

    [Header("Щит бессмертия")]
    [SerializeField] private float shieldAfterHit = 1.2f;
    private float shieldTimer;

    private int bluHp;
    private int roseHp;
    private float tactility;
    private float displayedTactility;
    private Color tactilityBaseColor = Color.magenta;
    private bool tactilityColorCached;
    private Image tactilityFillImage;
    private Color tactilityAppliedColor;
    private bool tactilityColorApplied;
    private float tactilityAppliedSliderValue;
    private bool tactilitySliderApplied;
    private int appliedBluHp = -1;
    private int appliedRoseHp = -1;
    private int appliedLowHealth = -1;
    private int appliedLowHealthVersion = -1;
    private float gazeTimer;
    private bool healing;
    private float healTimer;
    private HealLinesFx healFx;
    private CharacterBody healingBody;
    private bool healingBodyWasFrozen;
    private float corpseTimer;
    private bool corpseQueued;
    private CharacterBody deadBody;
    private Collider[] crushOverlapBuffer;
    private GameObject activeCorpse;
    private float reviveTimer;
    private bool reviving;
    private float reviveAnimTimer;

    public int BluHp => bluHp;
    public int RoseHp => roseHp;
    public bool IsHealing => healing;
    /// <summary>The exact party body whose death produced the current corpse.</summary>
    public CharacterBody DeadCharacter => deadBody;
    public bool BothDead => bluHp <= 0 && roseHp <= 0;
    public bool HasDeadPartner => bluHp <= 0 || roseHp <= 0;

    public bool IsCharacterDead(CharacterBody body)
    {
        if (merge == null || body == null) return true;
        if (body == merge.Love) return !body.gameObject.activeInHierarchy || BothDead;
        if (body == merge.Blu) return bluHp <= 0;
        if (body == merge.Rose) return roseHp <= 0;
        return BothDead || !body.gameObject.activeInHierarchy;
    }

    public void TakeDamageCharacter(CharacterBody body, int amount, Vector3 sourcePosition)
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen ||
            body == null || amount <= 0 || healing || DeathRunMode.Active)
            return;
        if (merge == null) return;
        if (PlayerShield.Instance != null && PlayerShield.Instance.BlocksFrontal(sourcePosition)) return;
        ReplayManager.RecordEvent("PlayerDamage", body.name + ":" + amount);
        if (body == merge.Love) { DeathLog.SetPendingCause(DeathLog.CrystalFrog); TakeDamageBoth(amount, sourcePosition); return; }
        if (body == merge.Blu)
        {
            if (bluHp <= 0) return;
            DeathLog.SetPendingCause(DeathLog.CrystalFrog);
            bluHp = Mathf.Max(0, bluHp - amount);
            UpdateUI(); PlayHurtFeedback(Half.Blu);
            if (bluHp <= 0) { if (merge.IsMerged) merge.ForceSplit(); if (merge.Blu != null && merge.Blu.gameObject.activeInHierarchy) KillCharacter(merge.Blu); }
        }
        else if (body == merge.Rose)
        {
            if (roseHp <= 0) return;
            DeathLog.SetPendingCause(DeathLog.CrystalFrog);
            roseHp = Mathf.Max(0, roseHp - amount);
            UpdateUI(); PlayHurtFeedback(Half.Rose);
            if (roseHp <= 0) { if (merge.IsMerged) merge.ForceSplit(); if (merge.Rose != null && merge.Rose.gameObject.activeInHierarchy) KillCharacter(merge.Rose); }
        }
        shieldTimer = shieldAfterHit;
    }

    public void EjectCorpse(CharacterBody caughtBody, CharacterBody fallenBody, Vector3 velocity)
    {
        EjectCorpse(caughtBody, fallenBody, velocity, deathPosition + Vector3.up * 0.3f);
    }

    public void EjectCorpse(CharacterBody caughtBody, CharacterBody fallenBody, Vector3 velocity,
        Vector3 ejectionPosition, bool simpleArc = false, Vector3 landingPosition = default)
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen) return;
        if (caughtBody == null || fallenBody == null || deadBody != fallenBody) return;
        // A tongue can catch the merged Love body while damage kills one of its
        // halves. In every other case the caught and fallen bodies must match.
        bool caughtMergedBody = merge != null && caughtBody == merge.Love;
        if (caughtBody != fallenBody && !caughtMergedBody) return;

        if (simpleArc)
        {
            // Ordinary frog spit only: always run a fresh corpse setup and
            // DeathCorpse right now, even when Update already consumed
            // corpseQueued or an older corpse GO is still active on the floor.
            // Otherwise BeginDeath never replays and the body stays in idle.
            corpseQueued = true;
            corpseTimer = 0f;
            HandleCorpseSpawn(true);
            if (activeCorpse == null) return;

            activeCorpse.transform.rotation = Quaternion.identity;
            activeCorpse.transform.position = ejectionPosition;
            Corpse frogCorpse = activeCorpse.GetComponent<Corpse>();
            if (frogCorpse == null) frogCorpse = activeCorpse.AddComponent<Corpse>();
            // EjectSimple runs last so neither BeginFall nor BeginDeath can
            // reset its arc timer, noMobBounce or falling=false after it.
            frogCorpse.EjectSimple(ejectionPosition, landingPosition);

            Collider frogCorpseCollider = activeCorpse.GetComponent<Collider>();
            if (frogCorpseCollider != null) frogCorpseCollider.enabled = true;
            return;
        }

        // The normal Update may have consumed the queue before the frog's
        // synchronous death callback runs. Re-arm only when this exact death
        // still owns the corpse, then force its spawn below.
        if (activeCorpse == null && !corpseQueued && deadBody == fallenBody)
        {
            corpseQueued = true;
            corpseTimer = 0f;
        }
        if (corpseQueued)
            HandleCorpseSpawn(true);
        if (activeCorpse == null) return;

        // When the frog swallowed the merged Love, ForceSplit can leave the
        // fallen half's recorded death spot at a stale authored position far
        // from the party (the hidden prefab root, sometimes below the level).
        // A corpse spawned there is lost under the map instead of being
        // reviveable. The party is guaranteed to be on solid ground while the
        // tongue holds it, so anchor the ejection at the last known Love
        // position whenever the requested spot sits too deep below it.
        Vector3 rescue = merge != null ? merge.LastLovePosition : Vector3.zero;
        bool hasRescue = merge != null && !float.IsNaN(rescue.x) && !float.IsInfinity(rescue.y);
        const float maxBelowPartyDepth = 6f;
        if (hasRescue && rescue.y - ejectionPosition.y > maxBelowPartyDepth)
            ejectionPosition = rescue + Vector3.up * 0.3f;

        activeCorpse.transform.position = ejectionPosition;
        Transform model = activeCorpse.transform.Find("Model");
        if (model != null) model.gameObject.SetActive(true);
        Corpse corpse = activeCorpse.GetComponent<Corpse>();
        if (corpse == null) corpse = activeCorpse.AddComponent<Corpse>();
        corpse.Eject(velocity);
        Collider corpseCollider = activeCorpse.GetComponent<Collider>();
        if (corpseCollider != null) corpseCollider.enabled = true;
    }

    /// <summary>Heal charge, 0..1. Shown as the thin line under the boss HUD.</summary>
    public float Tactility => tactility;

    private void Awake()
    {
        Instance = this;
        GamePerformanceBudget.Install();

        // The hurt and death takes are cut from the recorded dialogue voices.
        // Build them while the scene is still loading, not on the first hit.
        GameplayFx.PrewarmPlayerVoices();
    }

    private void OnDestroy()
    {
        if (healingBody != null)
        {
            healingBody.frozen = healingBodyWasFrozen;
            Rigidbody body = healingBody.Body;
            if (body != null && !body.isKinematic) body.linearVelocity = Vector3.zero;
            healingBody = null;
        }
        ScreenEffects.SetHealing(false);
        if (healFx != null)
        {
            healFx.Stop();
            healFx = null;
        }
        healing = false;

        if (Instance == this)
        {
            Instance = null;
            // A scene change during a heal must not leave the next scene locked.
            PlayerInput.HealingLocked = false;
        }
    }

    private void OnEnable()
    {
        InteractionPromptManager.Register(this);
    }

    private void OnDisable()
    {
        InteractionPromptManager.Unregister(this);
    }

    private void Start()
    {
        bluHp = maxHp;
        roseHp = maxHp;
        // The old "press R to restart" panel is no longer part of gameplay: the
        // white death flash and the Death scene fully own the death flow. Remove
        // the authored panel from the scene at runtime so it can never appear.
        if (deathScreen != null)
        {
            deathScreen.SetActive(false);
            Destroy(deathScreen);
            deathScreen = null;
        }
        UpdateUI();
    }

    private void Update()
    {
        // Replay/photo playback restores health snapshots directly. Do not let
        // the recorded zero-HP state start a real death transition or let
        // healing/corpse timers mutate the scene underneath the replay.
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen) return;

        if (shieldTimer > 0f) shieldTimer -= Time.deltaTime;

        if (BothDead)
        {
            // The white flash + Great Core death scene replace the old "press R"
            // panel. DeathFlow guards against starting twice.
            if (!DeathFlow.Busy && !DeathFlow.InDeathScene)
            {
                ReplayManager.RecordEvent("PlayerDeath", DeathLog.PendingCause);
                DeathFlow.Begin(DeathLog.PendingCause);
            }
            return;
        }

        if (healing)
        {
            HealTick();
            return;
        }

        HandleTactilityFill();
        HandleTactilityUse();
        HandleCorpseSpawn();
        HandleRevive();
        UpdateUI();
    }

    /// <summary>Instantly kills a character crushed between two solid surfaces.</summary>
    public void CrushCharacter(CharacterBody body)
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen || body == null || BothDead) return;
        if (GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen) return;
        if (DeathRunMode.Active) return;
        // The heal grants invulnerability: even a crush cannot interrupt it.
        if (healing) return;
        // A scripted door/elevator route owns the body; do not kill it while it
        // is being threaded through level geometry by the route itself.
        if (body.scriptedMove) return;

        // Prevent repeated crush callbacks from the same already-dead body.
        if (deadBody == body) return;
        ReplayManager.RecordEvent("PlayerCrushed", body.name);

        bool mobCause = false;
        if (body.ActiveCollider != null)
        {
            Bounds bounds = body.ActiveCollider.bounds;
            bounds.Expand(0.35f);
            int nearbyCount = DamageQueryFilter.OverlapBoxNonAlloc(bounds.center, bounds.extents,
                Quaternion.identity, ~0, QueryTriggerInteraction.Ignore, ref crushOverlapBuffer);
            for (int i = 0; i < nearbyCount; i++)
            {
                Collider nearby = crushOverlapBuffer[i];
                if (nearby == null) continue;
                CrystalFrog frog = nearby.GetComponentInParent<CrystalFrog>();
                if (frog != null)
                {
                    DeathLog.SetPendingCause(frog.IsMother ? DeathLog.CrystalFrogMother : DeathLog.CrystalFrog);
                    mobCause = true;
                    break;
                }
                if (nearby.GetComponentInParent<CrystalRoller>() != null)
                {
                    DeathLog.SetPendingCause(DeathLog.CrystalRoller);
                    mobCause = true;
                    break;
                }
            }
        }
        if (!mobCause) DeathLog.SetPendingCause(DeathLog.Crash);

        if (merge != null && merge.IsMerged)
        {
            bluHp = 0;
            roseHp = 0;
            UpdateUI();
            PlayHurtFeedback(Half.None);
            // Forced split: the half that takes the lethal hit has to be
            // visible and killable on this very frame, so the UnMerge clip is
            // skipped here (see MergeController.ForceSplit).
            merge.ForceSplit();

            if (merge.IsMerged)
            {
                // Split can refuse during a scripted route. The merged body is
                // still the one being crushed, so kill it directly.
                KillCharacter(body);
            }
            else
            {
                if (merge.Blu != null && merge.Blu.gameObject.activeInHierarchy) KillCharacter(merge.Blu);
                if (merge.Rose != null && merge.Rose.gameObject.activeInHierarchy) KillCharacter(merge.Rose);
            }
            return;
        }

        if (merge != null && body == merge.Blu)
        {
            if (bluHp <= 0) return;
            bluHp = 0;
            UpdateUI();
            PlayHurtFeedback(Half.Blu);
            KillCharacter(body);
            return;
        }

        if (merge != null && body == merge.Rose)
        {
            if (roseHp <= 0) return;
            roseHp = 0;
            UpdateUI();
            PlayHurtFeedback(Half.Rose);
            KillCharacter(body);
        }
    }

    public void TakeDamage(int amount) => TakeDamage(amount, Vector3.zero);

    /// <summary>
    /// Ordinary damage aimed at the player is exactly one HP. A raised, held
    /// shield absorbs ALL of it; a fresh press additionally parries parryable
    /// attacks through PlayerShield.TryParry before damage reaches here.
    /// </summary>
    public void TakeDamage(int amount, Vector3 sourcePosition) =>
        TakeDamage(amount, sourcePosition, false);

    /// <summary>
    /// Boss hammer attacks can request their accumulated damage explicitly.
    /// The default path remains one HP; the optional path spends the requested
    /// number of points across the still-living halves.
    /// </summary>
    public void TakeDamage(int amount, Vector3 sourcePosition, bool applyAmount)
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen) return;
        if (DeathRunMode.Active) return;
        if (amount <= 0 || shieldTimer > 0f || healing || BothDead) return;
        if (PlayerShield.Instance != null &&
            PlayerShield.Instance.BlocksFrontal(sourcePosition)) return;
        ReplayManager.RecordEvent("PlayerDamage", amount.ToString());

        bool bluWasAlive = bluHp > 0;
        bool roseWasAlive = roseHp > 0;
        Half damagedHalf = Half.None;
        bool damaged = applyAmount
            ? ApplyDamagePoints(amount, out damagedHalf)
            : ApplyOneDamage(out damagedHalf);
        if (!damaged) return;

        UpdateUI();
        PlayHurtFeedback(damagedHalf);

        // A forced split is part of the game: if one half is emptied, the party
        // separates and the survivor can revive the fallen half. The tactility
        // bar now fills passively while split, so this is recoverable even in
        // the boss arena (merge again once both halves are alive).
        if (merge.IsMerged && (bluHp <= 0 || roseHp <= 0))
            merge.ForceSplit();

        if (!merge.IsMerged)
        {
            if (bluWasAlive && bluHp <= 0 && merge.Blu != null && merge.Blu.gameObject.activeInHierarchy)
                KillCharacter(merge.Blu);
            if (roseWasAlive && roseHp <= 0 && merge.Rose != null && merge.Rose.gameObject.activeInHierarchy)
                KillCharacter(merge.Rose);
        }

        shieldTimer = shieldAfterHit;
    }

    public bool TakeDamageBoth(int amount) => TakeDamageBoth(amount, Vector3.zero);

    public bool TakeDamageBoth(int amount, Vector3 sourcePosition)
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen) return false;
        if (amount <= 0 || healing || BothDead) return false;
        if (PlayerShield.Instance != null &&
            PlayerShield.Instance.BlocksFrontal(sourcePosition)) return false;
        ReplayManager.RecordEvent("PlayerDamageBoth", amount.ToString());

        bool bluWasAlive = bluHp > 0;
        bool roseWasAlive = roseHp > 0;
        if (!ApplyOneDamage(out Half damagedHalf)) return false;

        UpdateUI();
        PlayHurtFeedback(damagedHalf);

        bool bluDied = bluWasAlive && bluHp <= 0;
        bool roseDied = roseWasAlive && roseHp <= 0;

        if (bluDied || roseDied)
        {
            if (merge.IsMerged)
                merge.ForceSplit();

            if (bluDied && merge.Blu != null && merge.Blu.gameObject.activeInHierarchy)
                KillCharacter(merge.Blu);
            if (roseDied && merge.Rose != null && merge.Rose.gameObject.activeInHierarchy)
                KillCharacter(merge.Rose);
        }

        return bluDied || roseDied;
    }

    /// <summary>
    /// Instant, unavoidable death used by kill volumes. Both halves die at once,
    /// so the death screen owns the frame and R reloads the scene.
    /// </summary>
    public void KillInstant() => KillInstant(DeathLog.Falling);

    public void KillInstant(string cause)
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen || BothDead) return;
        DeathLog.SetPendingCause(cause);

        bluHp = 0;
        roseHp = 0;
        StopHeal();
        tactility = 0f;

        if (merge != null && merge.IsMerged)
            merge.ForceSplit();

        UpdateUI();
        PlayHurtFeedback(Half.None);

        if (merge != null)
        {
            if (merge.IsMerged)
            {
                if (merge.Love != null) KillCharacter(merge.Love);
            }
            else
            {
                if (merge.Blu != null) KillCharacter(merge.Blu);
                if (merge.Rose != null) KillCharacter(merge.Rose);
            }
        }

        if (deathScreen != null) deathScreen.SetActive(false);
        UpdateUI();
    }

    /// <summary>Restores both halves from a save point snapshot.</summary>
    public void RestoreState(int blu, int rose)
    {
        bluHp = Mathf.Clamp(blu, 0, maxHp);
        roseHp = Mathf.Clamp(rose, 0, maxHp);
        StopHeal();
        if (deathScreen != null) deathScreen.SetActive(false);
        UpdateUI();
    }

    /// <summary>Perfect parry reward: both halves return to full health.</summary>
    public void FullRestore()
    {
        CharacterBody restored = deadBody;
        Vector3 restorePosition = deathPosition;
        if (restored != null && activeCorpse != null)
            restorePosition = activeCorpse.transform.position;

        if (activeCorpse != null) activeCorpse.SetActive(false);
        activeCorpse = null;
        corpseTimer = 0f;
        corpseQueued = false;
        deathPosition = Vector3.zero;
        reviveTimer = 0f;
        reviving = false;
        reviveAnimTimer = 0f;
        StopHeal();

        if (restored != null)
        {
            restored.SetActiveState(true);
            ResetBodyForSpawn(restored);
            restored.Teleport(restorePosition);
            deadBody = null;
        }

        // A perfect-parry full heal brings a fallen half back without Revive, so
        // the temporary death camera hand-off must be undone here too.
        RestoreCameraModes();

        bluHp = maxHp;
        roseHp = maxHp;
        if (deathScreen != null) deathScreen.SetActive(false);
        UpdateUI();
    }

    /// <summary>Spends multiple points without ever exceeding the living HP pools.</summary>
    private bool ApplyDamagePoints(int amount, out Half damagedHalf)
    {
        damagedHalf = Half.None;
        bool damaged = false;
        for (int i = 0; i < amount; i++)
        {
            if (!ApplyOneDamage(out Half hitHalf)) break;
            damagedHalf = hitHalf;
            damaged = true;
        }
        return damaged;
    }

    /// <summary>
    /// Removes exactly 1 HP from either Blu or Rose, chosen by a fair coin flip
    /// among the halves that are still alive. Returns false if no HP could be lost.
    /// </summary>
    private bool ApplyOneDamage(out Half damagedHalf)
    {
        damagedHalf = Half.None;

        if (bluHp > 0 && roseHp > 0)
            damagedHalf = Random.value < 0.5f ? Half.Blu : Half.Rose;
        else if (bluHp > 0)
            damagedHalf = Half.Blu;
        else if (roseHp > 0)
            damagedHalf = Half.Rose;

        if (damagedHalf == Half.None) return false;

        if (damagedHalf == Half.Blu)
            bluHp = Mathf.Max(0, bluHp - 1);
        else
            roseHp = Mathf.Max(0, roseHp - 1);

        return true;
    }

    private void PlayHurtFeedback(Half damagedHalf = Half.None)
    {
        // Rule: the voice belongs to the half whose HP was taken, whether the
        // party is merged or split. The merged body is only a shell; the coin
        // flip still charged Blu or Rose, so the grunt must match that HP bar.
        // Love's two-voice take is never used for damage.
        GameplayFx.PlayerHurtVoice voice;
        if (damagedHalf == Half.Blu) voice = GameplayFx.PlayerHurtVoice.Blu;
        else if (damagedHalf == Half.Rose) voice = GameplayFx.PlayerHurtVoice.Rose;
        else if (bluHp > 0 && roseHp <= 0) voice = GameplayFx.PlayerHurtVoice.Blu;
        else if (roseHp > 0 && bluHp <= 0) voice = GameplayFx.PlayerHurtVoice.Rose;
        else voice = Random.value < 0.5f
            ? GameplayFx.PlayerHurtVoice.Blu
            : GameplayFx.PlayerHurtVoice.Rose;

        // Sparks come from the body that actually lost the HP. The voice is a
        // non-positional one-shot, but keeping the visual on the damaged half
        // makes it obvious which of the two was hit.
        Vector3 at = transform.position;
        if (merge != null)
        {
            CharacterBody body = null;
            if (merge.IsMerged) body = merge.Love;
            else if (damagedHalf == Half.Blu) body = merge.Blu;
            else if (damagedHalf == Half.Rose) body = merge.Rose;

            if (body != null && body.gameObject.activeInHierarchy) at = body.Position;
        }

        GameplayFx.SpawnPlayerHurt(at + Vector3.up * 1.1f, voice);
        ScreenEffects.DamagePulse();
        FollowCamera.Shake(0.18f, 0.22f);
    }

    private void KillCharacter(CharacterBody body)
    {
        if (body == null) return;

        // The regular Crystal Frog uses the dedicated catch pose. The mother
        // keeps her existing death behavior and does not use this animation.
        if (DeathLog.PendingCause == DeathLog.CrystalFrog)
        {
            PlayerAnimator playerAnimator = body.GetComponent<PlayerAnimator>();
            if (playerAnimator != null) playerAnimator.PlayStateNow("Catch");
        }

        deadBody = body;
        Vector3 pos = body.Position;
        // Blu and Rose each have their own death cry, so the player hears who
        // actually fell even when the other half is off screen.
        GameplayFx.PlayPlayerDeath(pos,
            merge != null && body == merge.Rose
                ? GameplayFx.PlayerHurtVoice.Rose
                : GameplayFx.PlayerHurtVoice.Blu);
        // Freeze the exact death spot now. Waiting until the corpse timer expires
        // could otherwise pick up a body that was teleported/revived meanwhile.
        deathPosition = new Vector3(pos.x, pos.y, pos.z);

        // Death can interrupt any attack or split pose. Clear it before the body
        // goes inactive so a held weapon is not restored together with the body.
        body.SetActiveState(false);
        corpseTimer = Mathf.Max(0f, corpseDelay);
        corpseQueued = true;

        CharacterBody other = body == merge.Blu ? merge.Rose : merge.Blu;
        if (body == merge.Blu && other != null && other.gameObject.activeInHierarchy)
        {
            // Blu is the camera's normal follower. While he is away, Rose may
            // carry the camera until Blu returns.
            FollowCamera cam = other.GetComponent<FollowCamera>();
            if (cam != null)
                cam.SetTemporaryMode(FollowCamera.BorderMode.MoveCamera);
        }

        // Do this from the authoritative death transition. The mouth trigger may
        // lose its overlap when ForceSplit swaps Love for Blu/Rose in this frame.
        CrystalFrog.NotifyCapturedPlayerCharacterDied(this, body);
    }

    private void HandleCorpseSpawn(bool spawnImmediately = false)
    {
        // The queue flag is what makes a zero delay work: with a bare timer a
        // 0 s delay would look like "no corpse pending" and the body never
        // appeared until the next death.
        if (!corpseQueued) return;

        if (spawnImmediately)
            corpseTimer = 0f;
        else
        {
            corpseTimer -= Time.deltaTime;
            if (corpseTimer > 0f) return;
        }

        corpseQueued = false;
        corpseTimer = 0f;
        if (deadBody == null) return;

        bool wasBlu = deadBody == merge.Blu;
        GameObject corpse = wasBlu ? bluCorpse : roseCorpse;
        if (corpse == null) return;

        // The corpse now uses the character's own animated rig, whose clips
        // assume the animator root sits exactly where the character root was.
        corpse.transform.position = deathPosition;

        Corpse fall = corpse.GetComponent<Corpse>();
        if (fall == null) fall = corpse.AddComponent<Corpse>();

        // The corpse shares the fallen character's rig, so it reuses the same
        // controller: DeathCorpse -> CorpseIdle -> CorpseRevive.
        RuntimeAnimatorController controller = null;
        if (deadBody != null)
        {
            Animator bodyAnimator = deadBody.GetComponent<Animator>();
            if (bodyAnimator == null) bodyAnimator = deadBody.GetComponentInChildren<Animator>(true);
            if (bodyAnimator != null) controller = bodyAnimator.runtimeAnimatorController;
        }

        corpse.SetActive(true);
        Transform sourceModel = deadBody != null ? deadBody.transform.Find("Model") : null;
        fall.BeginDeath(controller, sourceModel, !wasBlu);
        // BeginFall is called again after the animated model is in place: the
        // automatic call on enable measured the old authored corpse mesh.
        fall.BeginFall();
        activeCorpse = corpse;
        reviving = false;
        reviveAnimTimer = 0f;
    }

    /// <summary>
    /// World-space prompt source: while a fallen half has a corpse and the
    /// surviving half is close enough, the same key-cap marker used by levers,
    /// save points and dialogue appears over the corpse.
    /// </summary>
    public bool IsPromptBodyInRange(CharacterBody body)
    {
        return CanPromptRevive(body);
    }

    public bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor)
    {
        action = null;
        anchor = Vector3.zero;
        if (!CanPromptRevive(body)) return false;

        action = "Воскресить";
        Corpse corpse = activeCorpse.GetComponent<Corpse>();
        anchor = corpse != null
            ? corpse.PromptAnchor
            : activeCorpse.transform.position + Vector3.up * 1.1f;
        return true;
    }

    private bool CanPromptRevive(CharacterBody body)
    {
        if (body == null || reviving) return false;
        if (activeCorpse == null || !activeCorpse.activeInHierarchy) return false;
        if (LivingPartner(deadBody) != body) return false;
        return IsNearCorpse(body);
    }

    private void HandleRevive()
    {
        if (activeCorpse == null || !activeCorpse.activeInHierarchy)
        {
            reviving = false;
            reviveAnimTimer = 0f;
            return;
        }

        // CorpseRevive owns the corpse now: the character must stay dead until
        // the clip has played out. Holding the key no longer matters here.
        if (reviving)
        {
            TickReviveAnimation();
            return;
        }

        CharacterBody survivor = LivingPartner(deadBody);
        if (survivor == null)
        {
            reviveTimer = 0f;
            return;
        }
        if (survivor.scriptedMove)
        {
            reviveTimer = 0f;
            return;
        }

        bool inRange = IsNearCorpse(survivor);

        // Revive is shared between the two halves: whichever one survived should
        // be able to pick the other up. Accept the survivor's own interaction
        // input plus both keyboard layouts, so playing Rose does not force the
        // player to discover that her movement layout uses Enter instead of E.
        bool holding = survivor.interactHeld ||
                       PlayerInput.InteractHeldForRevive(ControlLayout.Player1Standard) ||
                       PlayerInput.InteractHeldForRevive(ControlLayout.Player2Arrows);

        if (inRange && holding)
        {
            reviveTimer += Time.deltaTime;
            if (reviveTimer >= reviveHoldTime)
                BeginRevive(survivor);
        }
        else
        {
            reviveTimer = 0f;
        }
    }

    /// <summary>The living half that may revive <paramref name="dead"/>.</summary>
    private CharacterBody LivingPartner(CharacterBody dead)
    {
        if (merge == null || dead == null) return null;

        CharacterBody other = dead == merge.Blu ? merge.Rose
            : dead == merge.Rose ? merge.Blu
            : null;

        if (other == null || !other.gameObject.activeInHierarchy) return null;
        return other;
    }

    /// <summary>
    /// Starts the corpse's revive clip. The actual respawn is deferred to
    /// <see cref="TickReviveAnimation"/> so the animation is always seen.
    /// </summary>
    private void BeginRevive(CharacterBody survivor)
    {
        if (reviving || deadBody == null || activeCorpse == null) return;

        reviving = true;
        reviveTimer = 0f;

        Corpse corpse = activeCorpse.GetComponent<Corpse>();
        reviveAnimTimer = corpse != null ? corpse.PlayRevive() : 0.6f;
        if (reviveAnimTimer <= 0f) reviveAnimTimer = 0.6f;

        // The survivor stands still while the fallen body re-forms.
        if (survivor != null)
        {
            survivor.axisInput = 0f;
            Vector3 velocity = survivor.Body.linearVelocity;
            if (!survivor.Body.isKinematic)
                survivor.Body.linearVelocity = new Vector3(0f, velocity.y, 0f);
        }
    }

    private void TickReviveAnimation()
    {
        // A perfect-parry heal can restore the party and hide the corpse while
        // the revive clip is still running; drop the sequence safely.
        if (deadBody == null || activeCorpse == null)
        {
            reviving = false;
            reviveAnimTimer = 0f;
            return;
        }

        reviveAnimTimer -= Time.deltaTime;
        if (reviveAnimTimer > 0f) return;

        Revive();
    }

    /// <summary>
    /// Uses the corpse trigger instead of the root pivot. The corpse collider
    /// covers the fallen body, so a standing survivor can visually touch it
    /// even when the two character roots are farther apart.
    /// </summary>
    private bool IsNearCorpse(CharacterBody survivor)
    {
        if (survivor == null || activeCorpse == null) return false;

        Collider corpseCollider = activeCorpse.GetComponent<Collider>();
        Collider survivorCollider = survivor.ActiveCollider;
        if (corpseCollider != null && survivorCollider != null)
        {
            Bounds corpseBounds = corpseCollider.bounds;
            Bounds survivorBounds = survivorCollider.bounds;
            float horizontal = Mathf.Abs(corpseBounds.center.x - survivorBounds.center.x);
            float vertical = Mathf.Abs(corpseBounds.center.y - survivorBounds.center.y);
            float verticalReach = corpseBounds.extents.y + survivorBounds.extents.y + 0.5f;
            return horizontal <= 1.5f && vertical <= verticalReach;
        }

        // Older scenes may not have a corpse collider yet. Keep the revive
        // forgiving there too; the corpse root is the fallen character root.
        return Vector3.Distance(survivor.Position, activeCorpse.transform.position) <= 2.5f;
    }

    private void Revive()
    {
        CharacterBody revived = deadBody;
        if (revived == null)
        {
            reviving = false;
            reviveAnimTimer = 0f;
            return;
        }

        reviving = false;
        reviveAnimTimer = 0f;

        // The corpse root is the fallen character root, so the revived body
        // returns to the corpse's final resting position directly.
        Vector3 spawnPosition = activeCorpse != null
            ? activeCorpse.transform.position
            : deathPosition;

        if (activeCorpse != null) activeCorpse.SetActive(false);
        activeCorpse = null;

        if (revived == merge.Blu)
            bluHp = 1;
        else
            roseHp = 1;

        revived.SetActiveState(true);
        ResetBodyForSpawn(revived);
        revived.Teleport(spawnPosition);
        GameSfx.PlayAt(spawnPosition, "Revive", 0.8f);

        CharacterBody other = revived == merge.Blu ? merge.Rose : merge.Blu;
        if (other != null && other.gameObject.activeInHierarchy)
        {
            // Whoever stayed alive returns to their authored camera mode. Rose
            // goes back to being clamped inside the view, Blu keeps following.
            FollowCamera otherCam = other.GetComponent<FollowCamera>();
            if (otherCam != null)
                otherCam.RestoreMode();
        }

        FollowCamera revivedCam = revived.GetComponent<FollowCamera>();
        if (revivedCam != null)
        {
            if (revived == merge.Blu)
                revivedCam.SetTemporaryMode(FollowCamera.BorderMode.MoveCamera);
            else
                revivedCam.RestoreMode();
        }

        deadBody = null;
        reviveTimer = 0f;

        UpdateUI();
    }

    private static void ResetBodyForSpawn(CharacterBody body)
    {
        if (body == null) return;
        PlayerAnimator animator = body.GetComponent<PlayerAnimator>();
        if (animator != null) animator.ResetForRespawn();
    }

    private void RestoreCameraModes()
    {
        if (merge == null) return;
        RestoreCameraMode(merge.Love);
        RestoreCameraMode(merge.Blu);
        RestoreCameraMode(merge.Rose);
    }

    private static void RestoreCameraMode(CharacterBody body)
    {
        if (body == null) return;
        FollowCamera cam = body.GetComponent<FollowCamera>();
        if (cam != null) cam.RestoreMode();
    }

    private void HandleTactilityFill()
    {
        if (DeathRunMode.Active)
        {
            gazeTimer = 0f;
            return;
        }

        // During an arena fight the meter refills on its own. Love is merged
        // there (the shield lives on Love), and the player needs the heal.
        if (BossArena.BossFightActive)
        {
            gazeTimer = 0f;
            tactility = Mathf.Clamp01(tactility + tactilityFillSpeed * Time.deltaTime);
            return;
        }

        // Outside the fight the bond must be charged deliberately: the party is
        // split, Blu and Rose touch each other and look at each other.
        if (merge == null || merge.IsMerged)
        {
            gazeTimer = 0f;
            return;
        }

        CharacterBody blu = merge.Blu;
        CharacterBody rose = merge.Rose;
        if (blu == null || rose == null ||
            !blu.gameObject.activeInHierarchy || !rose.gameObject.activeInHierarchy)
        {
            gazeTimer = 0f;
            return;
        }

        // Touching is required. A tiny tolerance keeps a close pass from
        // counting when the two are still a hair apart.
        if (!blu.Touches(rose, tactilityTouchTolerance))
        {
            gazeTimer = 0f;
            return;
        }

        // A tiny dead zone keeps the check from flipping on a single frame while
        // the characters are turning around.
        const float minDistance = 0.15f;
        float dx = rose.Position.x - blu.Position.x;
        bool bluFacesRose = Mathf.Abs(dx) > minDistance &&
                            Mathf.Sign(dx) == Mathf.Sign(blu.FacingDirection);
        bool roseFacesBlu = Mathf.Abs(dx) > minDistance &&
                            Mathf.Sign(-dx) == Mathf.Sign(rose.FacingDirection);

        // Gaze must hold for a moment; otherwise a turn through the other body
        // briefly charged the bar and stopped again.
        if (bluFacesRose && roseFacesBlu)
            gazeTimer += Time.deltaTime;
        else
            gazeTimer = Mathf.Max(0f, gazeTimer - Time.deltaTime * 2f);

        if (gazeTimer >= gazeHoldTime)
            tactility = Mathf.Clamp01(tactility + tactilityFillSpeed * Time.deltaTime);
    }

    private void HandleTactilityUse()
    {
        if (DeathRunMode.Active) return;
        if (!merge.IsMerged) return;
        if (merge.IsTransitioning || merge.AnyScripted()) return;
        if (tactility < 1f) return;
        if (healing) return;
        // Healing directly plays HealStart on Love's shared Animator. A raised
        // shield (including its recovery tail) must keep that ownership.
        if (merge.Love != null && PlayerShield.IsAnimationActiveFor(merge.Love)) return;

        if (PlayerInput.HealPressed())
        {
            BeginHeal();
        }
    }

    /// <summary>
    /// Starts the tactility heal: locks gameplay input, spawns the rising
    /// streaks and grants invulnerability for the whole drain.
    /// </summary>
    private void BeginHeal()
    {
        if (ReplayManager.IsPlaying || DeathRunMode.Active || merge == null || merge.Love == null)
            return;
        // Recheck immediately before taking ownership: the animator entry point
        // also rejects a shield-owned pose, and BeginHeal must not freeze the
        // body if that request is refused.
        if (PlayerShield.IsAnimationActiveFor(merge.Love)) return;
        healing = true;
        healTimer = healDuration;
        PlayerInput.HealingLocked = true;
        ScreenEffects.SetHealing(true);
        healingBody = merge != null ? merge.Love : null;
        if (healingBody != null)
        {
            // Healing owns the merged body, not just its input. Freezing it also
            // prevents gravity or a queued jump from making Love fall away while
            // the HP restore animation is running.
            healingBodyWasFrozen = healingBody.frozen;
            healingBody.frozen = true;
            if (healingBody.Body != null && !healingBody.Body.isKinematic)
            {
                healingBody.Body.linearVelocity = Vector3.zero;
                healingBody.Body.angularVelocity = Vector3.zero;
            }
            healFx = HealLinesFx.Attach(healingBody.transform);
            GameSfx.PlayAt(healingBody.transform.position, "Heal", 0.7f);
        }

        ReplayManager.RecordEvent("PlayerHealStarted");
        PlayerAnimator animator = LoveAnimator();
        if (animator != null) animator.PlayHealStart();
    }

    private PlayerAnimator LoveAnimator()
    {
        if (merge == null || merge.Love == null) return null;
        return merge.Love.GetComponent<PlayerAnimator>();
    }

    private void HealTick()
    {
        if (healingBody == null || merge == null || merge.Love != healingBody)
        {
            StopHeal();
            return;
        }

        healingBody.axisInput = 0f;
        if (healingBody.Body != null && !healingBody.Body.isKinematic)
        {
            healingBody.Body.linearVelocity = Vector3.zero;
            healingBody.Body.angularVelocity = Vector3.zero;
        }
        // The press that started the heal (or an action queued on the same frame)
        // must not fire while the character is locked.
        healingBody.jumpQueued = false;
        healingBody.dashQueued = false;
        healingBody.jumpHeld = false;
        healingBody.runHeld = false;
        healingBody.interactHeld = false;
        healingBody.interactPressed = false;

        healTimer -= Time.deltaTime;
        // The meter is consumed linearly over the whole heal, so it always reaches zero.
        tactility = Mathf.Clamp01(healTimer / Mathf.Max(0.01f, healDuration));

        if (healTimer <= 0f || tactility <= 0f)
        {
            bluHp = maxHp;
            roseHp = maxHp;
            tactility = 0f;
            StopHeal();
        }

        // The bar must animate while it is being spent, not only when the heal
        // finishes; this branch returns before the regular UpdateUI() call.
        UpdateUI();
    }

    /// <summary>Ends the heal, releases the input lock and lets the streaks fade.</summary>
    private void StopHeal()
    {
        healing = false;
        healTimer = 0f;
        PlayerInput.HealingLocked = false;
        ScreenEffects.SetHealing(false);
        if (healFx != null)
        {
            healFx.Stop();
            healFx = null;
        }

        if (healingBody != null)
        {
            healingBody.frozen = healingBodyWasFrozen;
            if (healingBody.Body != null && !healingBody.Body.isKinematic)
            {
                // Do not carry a stale fall/jump impulse out of the heal lock.
                healingBody.Body.linearVelocity = Vector3.zero;
                healingBody.Body.angularVelocity = Vector3.zero;
            }
            healingBody = null;
        }

        ReplayManager.RecordEvent("PlayerHealFinished");
        PlayerAnimator animator = LoveAnimator();
        if (animator != null && animator.IsHealing) animator.PlayHealEnd();
    }

    private void UpdateUI()
    {
        if (appliedBluHp != bluHp)
        {
            appliedBluHp = bluHp;
            if (bluHpCells != null)
            {
                for (int i = 0; i < bluHpCells.Length; i++)
                {
                    if (bluHpCells[i] != null)
                        bluHpCells[i].SetActive(i < bluHp);
                }
            }
        }

        if (appliedRoseHp != roseHp)
        {
            appliedRoseHp = roseHp;
            if (roseHpCells != null)
            {
                for (int i = 0; i < roseHpCells.Length; i++)
                {
                    if (roseHpCells[i] != null)
                        roseHpCells[i].SetActive(i < roseHp);
                }
            }
        }

        if (!ScreenEffects.ReplaySuppressed)
        {
            // ScreenEffects clears itself while replay is active and ignores writes
            // during it. Watching its clear counter makes us reapply the current
            // low-health target on the first frame after playback, even when this
            // component did not tick during the replay.
            int lowHealth = bluHp + roseHp <= maxHp ? 1 : 0;
            int clearVersion = ScreenEffects.VisualClearVersion;
            if (lowHealth != appliedLowHealth || clearVersion != appliedLowHealthVersion)
            {
                appliedLowHealth = lowHealth;
                appliedLowHealthVersion = clearVersion;
                ScreenEffects.SetLowHealth(lowHealth != 0);
            }
        }

        if (tactilitySlider != null)
        {
            // Animate the visible fill separately from the gameplay value so a
            // heal that spends the whole bar drains smoothly instead of snapping.
            displayedTactility = Mathf.MoveTowards(displayedTactility, tactility,
                tactilityLerpSpeed * Time.deltaTime);
            float targetValue = Mathf.Lerp(tactilitySlider.minValue, tactilitySlider.maxValue,
                displayedTactility);
            if (!tactilitySliderApplied || tactilityAppliedSliderValue != targetValue)
            {
                tactilitySliderApplied = true;
                tactilityAppliedSliderValue = targetValue;
                tactilitySlider.value = targetValue;
            }

            // A full bar breathes in the game's synerose pair (cyan and pink) so
            // the player notices the heal is ready; anything less stays calm.
            if (tactilityFillImage == null && tactilitySlider.fillRect != null)
            {
                tactilityFillImage = tactilitySlider.fillRect.GetComponent<Image>();
                tactilityColorApplied = false;
            }
            Image fill = tactilityFillImage;
            if (fill != null)
            {
                if (!tactilityColorCached)
                {
                    tactilityBaseColor = fill.color;
                    tactilityColorCached = true;
                }

                Color targetColor;
                if (tactility >= 1f)
                {
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 7.5f);
                    Color cyan = new Color(0.35f, 0.95f, 1f, 1f);
                    Color pink = new Color(1f, 0.22f, 0.72f, 1f);
                    Color synerose = Color.Lerp(cyan, pink, pulse);
                    synerose.a = tactilityBaseColor.a;
                    targetColor = Color.Lerp(tactilityBaseColor, synerose, 0.45f + 0.55f * pulse);
                }
                else
                {
                    targetColor = tactilityBaseColor;
                }

                if (!tactilityColorApplied || tactilityAppliedColor != targetColor)
                {
                    tactilityColorApplied = true;
                    tactilityAppliedColor = targetColor;
                    fill.color = targetColor;
                }
            }
        }
    }
}
