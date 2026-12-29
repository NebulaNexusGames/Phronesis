using System.Collections;
using UnityEngine;

/// <summary>
/// The first MechaLove appearance, authored on the test-map crystal bridge.
/// The authored objects already exist on the bridge:
///  - "StartScene"       the trigger that starts the cutscene,
///  - "MechaLoveSpawn"   where the boss appears,
///  - "MechaLoveRunPoint" where he flees to,
///  - "Model1"/"Model2"/"Model3" intact, fallen and repaired bridge states,
///  - "Colision"         the only walkable collider,
///  - "EndCrashTrigger"  the volume under the bridge where the player lands,
///  - "BridgeRepairTrigger" the volume that restores the crossing afterwards.
///
/// When the player touches StartScene the camera takes over, the player is held
/// where they are, and the boss appears, turns to them, strikes the deck and runs while
/// the bridge shakes and cracks. The deck then breaks away, the player falls,
/// the camera stays put and the screen briefly goes black, revealing the player
/// already on the floor below.
/// </summary>
[DisallowMultipleComponent]
public class BridgeCutscene : MonoBehaviour
{
    [Header("Authored markers (auto-resolved by child name)")]
    [SerializeField] private Collider walkCollider;
    [SerializeField] private Collider crashTrigger;
    [SerializeField] private Collider repairTrigger;
    [SerializeField] private Collider startTrigger;
    [SerializeField] private Transform bossSpawn;
    [SerializeField] private Transform bossRunPoint;
    [SerializeField] private GameObject intactModel;
    [SerializeField] private GameObject fallenModel;
    [SerializeField] private GameObject repairModel;
    [SerializeField] private BossController boss;
    [SerializeField] private CharacterBody bossBody;
    [SerializeField] private PlayerAnimator bossAnim;

    [Header("Cutscene timing")]
    [SerializeField] private float cameraIntroDuration = 0.7f;
    [SerializeField] private float appearPause = 0.45f;
    [SerializeField] private float noticePause = 0.55f;
    [SerializeField] private float strikeDelay = 0.3f;
    [SerializeField] private float shakeDuration = 2.6f;
    [SerializeField] private float bossRunDelay = 0.18f;
    [SerializeField] private float bossRunSpeed = 18f;
    [SerializeField] private float bossHideDelay = 0.95f;
    [SerializeField] private float fallFadeDelay = 0.3f;
    [SerializeField] private float fadeOutDuration = 0.32f;
    [SerializeField] private float blackHold = 0.15f;
    [SerializeField] private float fadeInDuration = 0.55f;
    [Tooltip("Safety net if the landing volume is somehow missed.")]
    [SerializeField] private float landingTimeout = 8f;

    [Header("Debug")]
    [Tooltip("Log every cutscene beat to the Console (useful while tuning the timing).")]
    [SerializeField] private bool verboseLogs;

    [Header("Camera / shake")]
    [SerializeField] private float cameraHeight = 4.2f;
    [SerializeField] private float cameraMargin = 2.4f;
    [Tooltip("How much farther from the action the cutscene camera sits compared to gameplay.")]
    [SerializeField] private float cameraPullback = 9f;
    [SerializeField] private float minCameraFov = 46f;
    [SerializeField] private float maxCameraFov = 62f;
    [SerializeField] private float shakeMagnitude = 0.11f;
    [SerializeField] private string[] crackSounds = { "HammerImpact", "KnifeHit", "SwordHit" };
    [SerializeField] private string shatterSound = "AcidGlass";

    private bool startTriggerAuthoredEnabled = true;
    private bool crashTriggerAuthoredEnabled = true;
    private bool repairTriggerAuthoredEnabled = true;

    private bool started;
    private bool done;
    private bool bridgeBroken;
    private bool bridgeRepaired;
    private bool weBlockedInput;

    private Camera cam;
    private Vector3 savedCameraPosition;
    private Quaternion savedCameraRotation;
    private float savedFov = 55f;
    private FollowCamera[] followCameras;
    private bool[] followCameraStates;

    private CharacterBody player;
    private PlayerAnimator playerAnim;
    private Vector3 pinPosition;
    private bool playerPinned;
    private bool playerWasFrozen;
    private bool playerWasKinematic;
    private bool playerWasUseGravity;
    private bool playerWasCutsceneFall;
    private Vector3 bossHome;
    private Vector3 intactHome;
    private float deckTop;
    private float deckBottom;
    private Coroutine routine;
    private Coroutine shakeRoutine;
    private Coroutine bossFleeRoutine;
    private Coroutine bossChargeRoutine;
    private bool interruptedCutscene;

    /// <summary>True as soon as the intro has been consumed, even if a save happens mid-cutscene.</summary>
    public bool HasPlayed => done || started || bridgeBroken || bridgeRepaired;
    public bool BridgeBroken => bridgeBroken;
    public bool BridgeRepaired => bridgeRepaired;

    private void Awake()
    {
        AutoBind();
        if (startTrigger != null) startTriggerAuthoredEnabled = startTrigger.enabled;
        if (crashTrigger != null) crashTriggerAuthoredEnabled = crashTrigger.enabled;
        if (repairTrigger != null) repairTriggerAuthoredEnabled = repairTrigger.enabled;

        if (boss != null) bossHome = boss.transform.position;
        if (walkCollider != null)
        {
            deckTop = walkCollider.bounds.max.y;
            deckBottom = walkCollider.bounds.min.y;
        }
        if (intactModel != null)
            intactHome = intactModel.transform.localPosition;
    }

    /// <summary>Resolves the authored children so the scene needs no manual wiring.</summary>
    public void AutoBind()
    {
        if (walkCollider == null)
        {
            Transform t = transform.Find("Colision");
            if (t != null) walkCollider = t.GetComponent<Collider>();
        }

        if (crashTrigger == null)
        {
            Transform t = transform.Find("EndCrashTrigger");
            if (t != null) crashTrigger = t.GetComponent<Collider>();
        }

        if (repairTrigger == null)
        {
            Transform t = transform.Find("BridgeRepairTrigger");
            if (t != null) repairTrigger = t.GetComponent<Collider>();
        }

        if (startTrigger == null)
        {
            Transform t = transform.Find("StartScene");
            if (t != null) startTrigger = t.GetComponent<Collider>();
        }
        if (bossSpawn == null) bossSpawn = transform.Find("MechaLoveSpawn");
        if (bossRunPoint == null) bossRunPoint = transform.Find("MechaLoveRunPoint");

        if (intactModel == null)
        {
            Transform t = transform.Find("Model1");
            if (t != null) intactModel = t.gameObject;
        }
        if (fallenModel == null)
        {
            Transform t = transform.Find("Model2");
            if (t != null) fallenModel = t.gameObject;
        }
        if (repairModel == null)
        {
            Transform t = transform.Find("Model3");
            if (t != null) repairModel = t.gameObject;
        }

        if (boss == null)
        {
            Transform t = transform.Find("MechaLove");
            if (t != null) boss = t.GetComponent<BossController>();
        }
        if (boss != null)
        {
            if (bossBody == null) bossBody = boss.GetComponent<CharacterBody>();
            if (bossAnim == null) bossAnim = boss.GetComponent<PlayerAnimator>();
        }

        BridgePhysics.MakeWalkable(walkCollider);
    }

    private void StopCutsceneRoutines()
    {
        if (routine != null)
        {
            StopCoroutine(routine);
            routine = null;
        }
        if (shakeRoutine != null)
        {
            StopCoroutine(shakeRoutine);
            shakeRoutine = null;
        }
        if (bossFleeRoutine != null)
        {
            StopCoroutine(bossFleeRoutine);
            bossFleeRoutine = null;
        }
        // IntroChargeTo is started on the boss, not on this component. Stop that
        // nested coroutine explicitly; stopping BossFlees alone would leave it running.
        if (bossChargeRoutine != null)
        {
            if (boss != null) boss.StopCoroutine(bossChargeRoutine);
            bossChargeRoutine = null;
        }
    }

    /// <summary>
    /// Restores a save snapshot without playing the collapse or repair animation.
    /// SaveGameLoader calls this from Start, before the first gameplay Update.
    /// </summary>
    public void RestoreState(bool cutscenePlayed, bool broken, bool repaired)
    {
        AutoBind();

        // Applying a save over an already running scene is unusual, but must not
        // leave the player pinned or the gameplay camera detached.
        if (started && !done) OnDisable();
        else StopCutsceneRoutines();
        // OnDisable records an interruption for its next gameplay Update. A
        // explicit restore has already chosen the snapshot state, so consume
        // that notification instead of finalizing the bridge a second time.
        interruptedCutscene = false;

        bool consumed = cutscenePlayed || broken || repaired;
        // This authored cutscene always breaks the deck. A save taken between
        // StartCutscene and BreakDeck must not reload an intact bridge with its
        // start trigger disabled: that would leave no way to finish the sequence.
        // Restore the final broken state instead, while preserving the repair flag.
        bridgeBroken = broken || repaired || cutscenePlayed;
        bridgeRepaired = bridgeBroken && repaired;
        started = consumed;
        done = consumed;
        // Also cover an inconsistent mid-cutscene snapshot where done was already
        // set but the player pin was never released.
        ReleasePlayer();
        weBlockedInput = false;
        player = null;
        playerAnim = null;
        playerPinned = false;

        if (startTrigger != null)
            startTrigger.enabled = startTriggerAuthoredEnabled && !consumed;
        ApplyBridgeState();

        // The intro boss is a one-shot actor. Do not leave him standing in a
        // restored scene (or let a separately started flee coroutine keep him
        // visible) after the cutscene has been consumed.
        if (consumed && boss != null) boss.gameObject.SetActive(false);
    }

    private void ApplyBridgeState()
    {
        bool repaired = bridgeBroken && bridgeRepaired;

        if (walkCollider != null) walkCollider.enabled = !bridgeBroken || repaired;
        if (crashTrigger != null)
            crashTrigger.enabled = crashTriggerAuthoredEnabled || bridgeBroken;
        if (repairTrigger != null)
            repairTrigger.enabled = repairTriggerAuthoredEnabled || (bridgeBroken && !repaired);

        if (intactModel != null)
        {
            intactModel.transform.localPosition = intactHome;
            intactModel.SetActive(!bridgeBroken);
        }
        // Model2 is the fallen debris. It remains visible after Model3 repairs
        // the walkable deck, matching the authored repair behaviour.
        if (fallenModel != null) fallenModel.SetActive(bridgeBroken);
        if (repairModel != null) repairModel.SetActive(repaired);
    }

    private void Update()
    {
        if (interruptedCutscene && !ReplayManager.IsPlaying &&
            !GameFlow.Paused && !GameFlow.PhotoModePaused)
        {
            interruptedCutscene = false;
            FinalizeInterruptedCutscene();
            return;
        }
        if (ReplayManager.IsPlaying) return;

        // The repair volume is the only thing left to do after the deck breaks:
        // touching it restores the crossing and the Model3 deck.
        if (bridgeBroken && !bridgeRepaired && !GameFlow.Paused && !GameFlow.PhotoModePaused)
            TryRepairBridge();

        if (started || HasPlayed || GameFlow.Paused || GameFlow.PhotoModePaused) return;
        if (startTrigger == null || !startTrigger.enabled) return;
        if (walkCollider != null && !walkCollider.enabled) return;

        PlayerHealth health = PlayerHealth.Instance;
        if (health == null || health.BothDead) return;

        CharacterBody body = ActivePlayerBody();
        if (body == null || !body.gameObject.activeInHierarchy) return;
        Collider playerCollider = body.ActiveCollider;
        if (playerCollider == null || !playerCollider.enabled ||
            !startTrigger.bounds.Intersects(playerCollider.bounds)) return;

        // The StartScene collider is the sole start condition. No stand marker or
        // time-on-bridge fallback moves the player to a second location.
        StartCutscene(body);
    }

    private void FinalizeInterruptedCutscene()
    {
        // OnDisable has already released the pin and restored the gameplay
        // camera/input. Finish the world state as well: otherwise done=true with
        // an intact deck would consume the only cutscene trigger permanently.
        started = true;
        done = true;
        bridgeBroken = true;
        bridgeRepaired = false;
        if (startTrigger != null) startTrigger.enabled = false;
        ApplyBridgeState();
        ReleasePlayer();
        if (boss != null) boss.gameObject.SetActive(false);
    }

    private void StartCutscene(CharacterBody body)
    {
        if (started || HasPlayed) return;
        started = true;
        player = body;

        if (boss == null)
        {
            done = true;
            return;
        }

        weBlockedInput = !GameFlow.InputBlockedWithoutTransition;
        if (weBlockedInput) GameFlow.InputBlocked = true;

        // The gameplay HUD leaves the screen for the whole cutscene.
        HudPresence.SetCutsceneHidden(true);

        CacheCamera();
        DisableFollowCameras();
        PinPlayer();
        Log("start player=" + (player != null ? player.Position.ToString() : "none"));

        StopCutsceneRoutines();
        routine = StartCoroutine(CutsceneRoutine());
    }

    private IEnumerator CutsceneRoutine()
    {
        Vector3 spawn = BossSpawnPosition();
        PlaceBoss(spawn);

        // 1. Take the camera to the bridge while the boss settles on the deck.
        yield return MoveCameraToBridge(spawn);
        Log("framed cam=" + (cam != null ? cam.transform.position + " fov=" + cam.fieldOfView : "none") +
            " boss=" + spawn + " facing=" + (bossBody != null ? bossBody.FacingDirection : 0f));

        // 2. He is already there, turned away; give the shot a beat, then he
        //    turns around and notices the player.
        yield return new WaitForSeconds(appearPause);
        FaceBossTowards(spawn, player != null ? player.Position : spawn + Vector3.right);
        Log("noticed facing=" + (bossBody != null ? bossBody.FacingDirection : 0f));
        yield return new WaitForSeconds(noticePause);

        // 3. The downward sword strike. The impact starts the deck shaking and
        //    cracking; the boss immediately runs for the far end.
        yield return new WaitForSeconds(strikeDelay);
        if (bossAnim != null) bossAnim.PlaySwordAttack(Vector3.down, 0.35f);
        yield return new WaitForSeconds(0.28f);

        PlaySwordImpact(spawn);
        if (shakeRoutine != null) StopCoroutine(shakeRoutine);
        shakeRoutine = StartCoroutine(ShakeDeck(shakeDuration));
        if (bossFleeRoutine != null) StopCoroutine(bossFleeRoutine);
        bossFleeRoutine = StartCoroutine(BossFlees(spawn));
        Log("sword impact; shaking for " + shakeDuration + "s");

        // 4. The shaking continues while he escapes. Then the deck gives way.
        yield return new WaitForSeconds(shakeDuration);
        BreakDeck(spawn);
        Log("deck broke; player=" + (player != null ? player.Position + " grounded=" + player.groundedNow : "none"));

        // 5. The player drops. The camera does not follow: it stays exactly
        //    where the cutscene framing left it, then the screen goes black.
        yield return new WaitForSeconds(fallFadeDelay);
        SceneFade.FadeToBlack(fadeOutDuration);
        yield return new WaitForSeconds(fadeOutDuration);
        SceneFade.SetBlack(true);
        Log("black; player=" + (player != null ? player.Position + " grounded=" + player.groundedNow : "none"));

        // 6. Wait until the player has actually reached the floor below.
        float waited = 0f;
        while (waited < landingTimeout && !PlayerHasLanded())
        {
            waited += Time.deltaTime;
            yield return null;
        }
        Log("landed after " + waited + "s; player=" +
            (player != null ? player.Position + " grounded=" + player.groundedNow : "none"));
        yield return new WaitForSeconds(blackHold);

        // 7. Move the camera onto the grounded player while the screen is still
        //    black, then reveal the scene on them.
        SnapCameraToPlayer();
        SceneFade.FadeFromBlack(fadeInDuration);
        yield return new WaitForSeconds(fadeInDuration);
        SceneFade.SetBlack(false);

        FinishCutscene();
        Log("finished cam=" + (cam != null ? cam.transform.position + " fov=" + cam.fieldOfView : "none") +
            " blocked=" + GameFlow.InputBlocked);
    }

    // ------------------------------------------------------------- player ---

    /// <summary>
    /// Holds the player exactly where they stepped onto the bridge for the whole
    /// boss beat. Input blocking alone is not enough (a held key or another
    /// system can still move them), and a moving player would walk off the deck
    /// before it breaks, so the fall would never happen. The body is frozen and
    /// kinematic and its position is re-asserted every late frame.
    /// </summary>
    private void PinPlayer()
    {
        if (player == null) return;

        // The trigger only stops the player in place; there is no separate
        // StandPoint to snap or teleport them to.
        if (player.IsCrouched && player.CanStandUp(~0))
            player.SetCrouched(false, true);
        pinPosition = player.Position;
        playerWasFrozen = player.frozen;
        playerWasCutsceneFall = player.cutsceneFall;
        player.cutsceneFall = false;
        player.frozen = true;
        player.groundedNow = true;

        Rigidbody body = player.Body;
        if (body != null)
        {
            playerWasKinematic = body.isKinematic;
            playerWasUseGravity = body.useGravity;
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.isKinematic = true;
        }

        player.Teleport(pinPosition);

        if (boss != null)
            player.FaceTowards(boss.transform.position - pinPosition);

        playerAnim = player.GetComponent<PlayerAnimator>();
        if (playerAnim != null) playerAnim.SetCutsceneLocomotion(0f, true, 0f);

        playerPinned = true;
    }

    /// <summary>
    /// Releases the pin and restores the exact body state captured by PinPlayer.
    /// This is also called after the fall has finished or a cutscene is aborted.
    /// </summary>
    private void ReleasePlayer()
    {
        bool wasPinned = playerPinned;
        playerPinned = false;
        if (player == null || (!wasPinned && !player.cutsceneFall)) return;

        player.frozen = playerWasFrozen;
        player.cutsceneFall = playerWasCutsceneFall;
        player.groundedNow = false;

        Rigidbody body = player.Body;
        if (body != null)
        {
            body.isKinematic = playerWasKinematic;
            body.useGravity = playerWasUseGravity;
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
        }

        player.ResetGroundSupport();
    }

    /// <summary>Starts the vertical-only fall after the walk collider is removed.</summary>
    private void BeginCutsceneFall()
    {
        if (player == null) return;
        player.frozen = false;
        player.cutsceneFall = true;
        player.groundedNow = false;

        Rigidbody body = player.Body;
        if (body == null) return;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        body.isKinematic = false;
        body.useGravity = true;
    }

    /// <summary>
    /// Keeps the pinned body exactly on its mark. Runs after physics and after
    /// every other script in the frame, so nothing can nudge it off the deck.
    /// </summary>
    private void LateUpdate()
    {
        // Replay snapshots own the body pose. Do not let the live cutscene pin
        // compete with the sampled transform track.
        if (ReplayManager.IsPlaying || !playerPinned || player == null) return;

        Rigidbody body = player.Body;
        if (body == null) return;

        body.position = pinPosition;
        // The pinned body is kinematic; writing its velocity every LateUpdate
        // produces Unity warnings and has no effect.
        if (!body.isKinematic) body.linearVelocity = Vector3.zero;
    }

    // --------------------------------------------------------------- boss ---

    private Vector3 BossSpawnPosition()
    {
        Vector3 position = boss != null ? bossHome : transform.position;

        // The player is already standing on the deck, so their root height is
        // the exact height a character stands at here. Using it keeps the boss
        // on the same boards instead of floating above (or sinking into) them.
        if (player != null) position.y = player.Position.y;

        if (bossSpawn != null)
        {
            position.x = bossSpawn.position.x;
            position.z = bossSpawn.position.z;
        }
        return position;
    }

    private void PlaceBoss(Vector3 position)
    {
        if (boss == null) return;

        boss.gameObject.SetActive(true);
        boss.StopCombat();
        boss.SpawnAt(position);

        // Start with his back to the player; the turn comes later.
        if (bossBody != null && player != null)
        {
            float opposite = -Mathf.Sign(player.Position.x - position.x);
            if (Mathf.Abs(opposite) < 0.01f) opposite = -1f;
            bossBody.FacingDirection = opposite;
            bossBody.ApplyFacing();
        }
    }

    private void FaceBossTowards(Vector3 from, Vector3 target)
    {
        if (bossBody == null) return;

        float direction = target.x - from.x;
        if (Mathf.Abs(direction) < 0.01f) direction = 1f;
        bossBody.FaceTowards(new Vector3(direction, 0f, 0f));
    }

    private IEnumerator BossFlees(Vector3 from)
    {
        if (boss == null)
        {
            bossFleeRoutine = null;
            yield break;
        }

        Vector3 destination = from;
        if (bossRunPoint != null)
        {
            destination.x = bossRunPoint.position.x;
            destination.z = bossRunPoint.position.z;
        }
        else
        {
            destination.x -= 18f;
        }

        yield return new WaitForSeconds(bossRunDelay);

        if (boss == null || !boss.gameObject.activeInHierarchy)
        {
            bossFleeRoutine = null;
            yield break;
        }
        Log("boss flees to " + destination + " from " + boss.transform.position);
        // Wait for the authored run route to finish; hiding after a fixed short
        // interval made MechaLove disappear before reaching MechaLoveRunPoint.
        bossChargeRoutine = boss.StartCoroutine(boss.IntroChargeTo(destination, bossRunSpeed));
        yield return bossChargeRoutine;
        bossChargeRoutine = null;
        if (bossHideDelay > 0f) yield return new WaitForSeconds(bossHideDelay);
        if (boss != null)
        {
            Log("boss reached run point at " + boss.transform.position);
            boss.gameObject.SetActive(false);
        }
        bossFleeRoutine = null;
    }

    // ----------------------------------------------------------- collapse ---

    private void PlaySwordImpact(Vector3 position)
    {
        GameSfx.PlayAt(position + Vector3.down * 2f, "SwordHit", 0.9f, 0.7f, 45f, 0.05f, 0.85f);
        GameSfx.PlayAt(position + Vector3.down * 2f, "HammerImpact", 0.75f, 0.7f, 45f, 0.05f, 0.6f);
    }

    private IEnumerator ShakeDeck(float duration)
    {
        if (intactModel == null)
        {
            shakeRoutine = null;
            yield break;
        }

        float t = 0f;
        float nextCrack = 0f;

        while (t < duration)
        {
            t += Time.deltaTime;
            float falloff = Mathf.Clamp01(1f - t / Mathf.Max(0.01f, duration * 0.85f));
            Vector2 jitter = Random.insideUnitCircle * (shakeMagnitude * Mathf.Lerp(0.35f, 1f, falloff));
            intactModel.transform.localPosition = intactHome + new Vector3(jitter.x, jitter.y, 0f);

            if (t >= nextCrack)
            {
                nextCrack = t + Random.Range(0.10f, 0.22f);
                PlayCrack();
            }

            yield return null;
        }

        if (intactModel != null) intactModel.transform.localPosition = intactHome;
        shakeRoutine = null;
    }

    private void PlayCrack()
    {
        if (crackSounds == null || crackSounds.Length == 0) return;

        string clip = crackSounds[Random.Range(0, crackSounds.Length)];
        float centerX = walkCollider != null ? walkCollider.bounds.center.x : transform.position.x;
        Vector3 point = new Vector3(centerX, deckTop, transform.position.z);
        point += new Vector3(Random.Range(-8f, 8f), Random.Range(-1f, 1f), 0f);

        GameSfx.PlayAt(point, clip, Random.Range(0.45f, 0.7f), 0.6f, 40f, 0.06f,
            Random.Range(0.55f, 0.85f));
    }

    private void BreakDeck(Vector3 position)
    {
        Vector3 center = walkCollider != null ? walkCollider.bounds.center : position;

        bridgeBroken = true;
        bridgeRepaired = false;
        ApplyBridgeState();

        // The deck is gone: give the player back to physics and let them drop.
        ReleasePlayer();
        BeginCutsceneFall();

        GameSfx.PlayAt(center, shatterSound, 1f, 0.55f, 70f, 0.04f, 0.9f);
        GameSfx.PlayAt(center + Vector3.down * 3f, "HammerImpact", 0.9f, 0.6f, 55f, 0.05f, 0.5f);
        GameSfx.PlayAt(center, "KnifeHit", 0.8f, 0.6f, 45f, 0.05f, 0.6f);
    }

    private bool PlayerHasLanded()
    {
        if (player == null || !player.gameObject.activeInHierarchy) return true;

        if (!player.groundedNow) return false;

        if (crashTrigger != null && crashTrigger.bounds.Intersects(player.ActiveCollider.bounds))
            return true;

        // The floor is far below the deck; being grounded there is enough even
        // if the authored landing volume was skipped.
        return player.Position.y < deckBottom - 8f;
    }

    // ------------------------------------------------------------- repair ---

    private void TryRepairBridge()
    {
        if (repairTrigger == null || !repairTrigger.enabled) return;

        CharacterBody body = ActivePlayerBody();
        if (body == null) return;

        if (!repairTrigger.bounds.Intersects(body.ActiveCollider.bounds)) return;

        RepairBridge();
    }

    /// <summary>
    /// Restores the crossing after the player reaches the repair volume below:
    /// the walk collider comes back and the Model3 deck is shown. Model2 is the
    /// fallen debris and stays where it fell.
    /// </summary>
    private void RepairBridge()
    {
        if (!bridgeBroken || bridgeRepaired) return;
        bridgeRepaired = true;
        ApplyBridgeState();

        Log("bridge repaired: collision on, Model3 on");
    }

    // ------------------------------------------------------------- camera ---

    private void CacheCamera()
    {
        cam = Camera.main;
        if (cam == null) cam = FindAnyObjectByType<Camera>();
        if (cam == null) return;

        savedCameraPosition = cam.transform.position;
        savedCameraRotation = cam.transform.rotation;
        savedFov = cam.fieldOfView;
    }

    private void DisableFollowCameras()
    {
        followCameras = FindObjectsByType<FollowCamera>(FindObjectsInactive.Include);
        followCameraStates = new bool[followCameras.Length];
        for (int i = 0; i < followCameras.Length; i++)
        {
            if (followCameras[i] == null) continue;
            followCameraStates[i] = followCameras[i].enabled;
            followCameras[i].enabled = false;
        }
    }

    private IEnumerator MoveCameraToBridge(Vector3 bossPosition)
    {
        if (cam == null) yield break;

        Vector3 start = cam.transform.position;
        float startFov = cam.fieldOfView;
        Vector3 goal = BridgeCameraPosition(bossPosition);
        float goalFov = BridgeCameraFov(bossPosition);

        float duration = Mathf.Max(0.01f, cameraIntroDuration);
        float t = 0f;
        while (t < duration)
        {
            t += Time.deltaTime;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / duration));
            cam.transform.position = Vector3.Lerp(start, goal, k);
            cam.fieldOfView = Mathf.Lerp(startFov, goalFov, k);
            yield return null;
        }

        cam.transform.position = goal;
        cam.fieldOfView = goalFov;
    }

    private Vector3 BridgeCameraPosition(Vector3 bossPosition)
    {
        float playerX = player != null ? player.Position.x : bossPosition.x + 16f;
        float centerX = (playerX + bossPosition.x) * 0.5f;
        return new Vector3(centerX, deckTop + cameraHeight, CutsceneCameraZ());
    }

    /// <summary>
    /// Gameplay keeps the camera at a fixed depth; the cutscene pulls it farther
    /// away so the whole bridge, boss and player fit and the shot reads wider.
    /// The saved gameplay Z is restored once the cutscene ends.
    /// </summary>
    private float CutsceneCameraZ()
    {
        float gameplayZ = cam != null ? savedCameraPosition.z : -15f;
        return gameplayZ - Mathf.Max(0f, cameraPullback);
    }

    private float BridgeCameraFov(Vector3 bossPosition)
    {
        if (cam == null) return savedFov;

        float playerX = player != null ? player.Position.x : bossPosition.x + 16f;
        float width = Mathf.Abs(playerX - bossPosition.x) + cameraMargin * 2f;
        float distance = Mathf.Max(0.5f, Mathf.Abs(CutsceneCameraZ()));

        float halfHeight = Mathf.Max(0.1f, width * 0.5f / Mathf.Max(0.1f, cam.aspect));
        float fov = 2f * Mathf.Atan(halfHeight / distance) * Mathf.Rad2Deg;
        return Mathf.Clamp(fov, minCameraFov, maxCameraFov);
    }

    private void SnapCameraToPlayer()
    {
        if (cam == null || player == null) return;

        Transform cameraPoint = player.transform.Find("CameraPoint");
        Vector3 anchor = cameraPoint != null ? cameraPoint.position : player.Position;

        // Restore the gameplay depth here, while the screen is still black, so
        // the reveal and the re-enabled follow camera use the normal framing.
        cam.transform.position = new Vector3(anchor.x, anchor.y, savedCameraPosition.z);
        cam.fieldOfView = savedFov;
    }

    private void FinishCutscene()
    {
        RestoreFollowCameras();

        if (cam != null)
        {
            Vector3 position = cam.transform.position;
            position.z = savedCameraPosition.z;
            cam.transform.position = position;
            cam.fieldOfView = savedFov;
            cam.transform.rotation = savedCameraRotation;
        }

        if (weBlockedInput)
        {
            weBlockedInput = false;
            GameFlow.InputBlocked = false;
        }

        HudPresence.SetCutsceneHidden(false);
        ReleasePlayer();

        done = true;
        routine = null;
    }

    private void RestoreFollowCameras()
    {
        if (followCameras == null || followCameraStates == null) return;

        for (int i = 0; i < followCameras.Length && i < followCameraStates.Length; i++)
        {
            if (followCameras[i] == null) continue;
            followCameras[i].enabled = followCameraStates[i];
        }

        followCameras = null;
        followCameraStates = null;
    }

    private void Log(string message)
    {
        if (verboseLogs) Debug.Log("[BridgeCutscene] " + message, this);
    }

    private static CharacterBody ActivePlayerBody()
    {
        MergeController merge = MergeController.Instance;
        if (merge != null)
        {
            if (merge.IsMerged && merge.Love != null) return merge.Love;
            if (merge.Blu != null && merge.Blu.gameObject.activeInHierarchy) return merge.Blu;
            if (merge.Rose != null && merge.Rose.gameObject.activeInHierarchy) return merge.Rose;
        }

        PlayerHealth health = PlayerHealth.Instance;
        return health != null ? health.GetComponent<CharacterBody>() : null;
    }

    private void OnDisable()
    {
        // A scene reload or disabling the bridge mid-cutscene must not leave the
        // player locked and the camera detached.
        StopCutsceneRoutines();

        if (started && !done)
        {
            interruptedCutscene = true;
            RestoreFollowCameras();
            ReleasePlayer();
            HudPresence.SetCutsceneHidden(false);
            if (cam != null)
            {
                // Loading during the intro must restore the complete gameplay
                // camera, not just its depth/FOV while X/Y remain detached.
                cam.transform.position = savedCameraPosition;
                cam.transform.rotation = savedCameraRotation;
                cam.fieldOfView = savedFov;
            }
            if (weBlockedInput)
            {
                weBlockedInput = false;
                GameFlow.InputBlocked = false;
            }
            done = true;
        }
    }
}
