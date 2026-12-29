using UnityEngine;

[RequireComponent(typeof(MergeController))]
public class PlayerController : MonoBehaviour
{
    [Header("Ссылка на скрипт слияния")]
    [SerializeField] private MergeController merge;

    [Header("Раскладки персонажей")]
    [SerializeField] private ControlLayout loveLayout = ControlLayout.Player1Standard;
    [SerializeField] private ControlLayout bluLayout = ControlLayout.Player1Standard;
    [SerializeField] private ControlLayout roseLayout = ControlLayout.Player2Arrows;


    public ControlLayout GetLayoutFor(CharacterBody body)
    {
        if (merge == null || body == null) return ControlLayout.None;
        if (body == merge.Love) return loveLayout;
        if (body == merge.Blu) return bluLayout;
        if (body == merge.Rose) return roseLayout;
        return ControlLayout.None;
    }
    [Header("Движение")]
    [SerializeField] private float walkSpeed = 7f;
    [SerializeField] private float runSpeed = 13f;
    [SerializeField] private float crouchSpeed = 3.5f;

    [Header("Разгон")]
    [Tooltip("Как быстро персонаж набирает скорость на земле, единиц в секунду².")]
    [SerializeField] private float groundAcceleration = 110f;
    [Tooltip("Как быстро персонаж останавливается на земле.")]
    [SerializeField] private float groundDeceleration = 140f;
    [Tooltip("Разгон/поворот в воздухе. Меньше наземного, чтобы прыжок сохранял импульс.")]
    [SerializeField] private float airAcceleration = 48f;

    [Header("Прыжок")]
    [SerializeField] private float jumpForce = 9f;
    [Tooltip("Прыжок запоминается на это время, поэтому нажатие чуть раньше приземления всё равно срабатывает.")]
    [SerializeField] private float jumpBufferTime = 0.13f;
    [SerializeField] private float coyoteTime = 0.12f;
    [SerializeField] private float maxJumpHoldTime = 0.2f;
    [SerializeField] private float jumpHoldForce = 20f;
    [SerializeField] private float fallMultiplier = 4.5f;
    [SerializeField] private float lowJumpMultiplier = 2f;

    [Header("Дэш")]
    [SerializeField] private float dashSpeed = 22f;
    [SerializeField] private float dashDuration = 0.2f;
    [SerializeField] private float dashCooldown = 0.8f;

    [Header("Проверки лучей")]
    [SerializeField] private LayerMask groundMask;
    [SerializeField] private LayerMask ceilingMask;
    [SerializeField] private float groundCheckDistance = 0.12f;
    [SerializeField] private float roofCheckDistance = 0.5f;

    [Header("Поглаживание кристаликата")]
    [SerializeField] private float petRange = 2.2f;
    [SerializeField] private float petLockDuration = 1f;

    private PlayerAnimator loveAnim;
    private PlayerAnimator bluAnim;
    private PlayerAnimator roseAnim;

    private void Awake()
    {
        if (merge == null) merge = GetComponent<MergeController>();
        loveAnim = merge.Love == null ? null : merge.Love.GetComponent<PlayerAnimator>();
        bluAnim = merge.Blu == null ? null : merge.Blu.GetComponent<PlayerAnimator>();
        roseAnim = merge.Rose == null ? null : merge.Rose.GetComponent<PlayerAnimator>();
    }

    private PlayerAnimator AnimatorFor(CharacterBody b)
    {
        if (b == null) return null;

        // MergeController may resolve its Blu/Rose links after this component's
        // Awake, so look the animators up lazily instead of caching nulls.
        if (b == merge.Love)
            return loveAnim != null ? loveAnim : (loveAnim = b.GetComponent<PlayerAnimator>());
        if (b == merge.Blu)
            return bluAnim != null ? bluAnim : (bluAnim = b.GetComponent<PlayerAnimator>());
        if (b == merge.Rose)
            return roseAnim != null ? roseAnim : (roseAnim = b.GetComponent<PlayerAnimator>());
        return b.GetComponent<PlayerAnimator>();
    }

    private void Update()
    {
        // ACE owns transforms, Rigidbody state and Animator snapshots while
        // playback is active. Do not write live input state underneath it,
        // including the loading/transition interval before ReplayMode starts.
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsReplayActive) return;

        if (PlayerShield.IsParrying)
        {
            // Parry owns the whole freeze + camera-pullback sequence. Poll no
            // hardware input and remove actions queued before the hit. The
            // scaled FixedUpdate/Drive path remains a physics guard during the
            // pullback; no unscaled manual movement step is needed here.
            ClearActiveInput(rootForParry: true);
            return;
        }

        if (EntityAnimationGroup.IsFrozen || GameFlow.Paused || GameFlow.PhotoModePaused)
        {
            // Do not leave a jump/dash/interact queued while a menu owns the
            // frame; otherwise it can execute on the first resumed physics step.
            ClearActiveInput();
            return;
        }

        if (GameFlow.PhotoMode)
        {
            // P may resume simulation behind the free camera, but gameplay
            // input remains owned by the photo UI. Keep physics running while
            // clearing input instead of treating PhotoModePaused as the UI gate.
            ClearActiveInput();
            return;
        }

        if (merge.IsMerged)
        {
            Poll(merge.Love, loveLayout);
        }
        else
        {
            Poll(merge.Blu, bluLayout);
            Poll(merge.Rose, roseLayout);
        }
    }

    private void Poll(CharacterBody body, ControlLayout layout)
    {
        if (body.scriptedMove)
        {
            // A scripted route supplies its own direction. Suppress independent
            // player actions but keep the body's route velocity untouched.
            body.axisInput = 0f;
            body.runHeld = false;
            body.crouchHeld = false;
            body.jumpHeld = false;
            body.interactHeld = false;
            body.jumpQueued = false;
            body.dashQueued = false;
            body.interactPressed = false;
            return;
        }

        if (body.dialogueControl)
        {
            body.axisInput = body.dialogueAxis;
            body.runHeld = false;
            body.crouchHeld = false;
            body.jumpHeld = false;
            body.interactHeld = false;
            body.jumpQueued = false;
            body.dashQueued = false;
            body.interactPressed = false;
            return;
        }

        if (DialogueUI.IsDialogueBlockingInput)
        {
            ClearInput(body);
            return;
        }

        body.axisInput = PlayerInput.Horizontal(layout);
        body.runHeld = PlayerInput.RunHeld(layout);
        body.crouchHeld = PlayerInput.CrouchHeld(layout);

        // A crouch key still held over from the stasis mash must be released
        // once before it can crouch again.
        if (body.crouchNeedsRelease)
        {
            if (!body.crouchHeld) body.crouchNeedsRelease = false;
            else body.crouchHeld = false;
        }

        body.jumpHeld = PlayerInput.JumpHeld(layout);
        body.interactHeld = PlayerInput.InteractHeld(layout);
        if (PlayerInput.JumpPressed(layout)) body.jumpQueued = true;
        if (PlayerInput.DashPressed(layout)) body.dashQueued = true;
        if (PlayerInput.InteractPressed(layout)) body.interactPressed = true;

        // Shield ownership roots Love and suppresses movement/action input,
        // including a steady RMB hold.
        if (PlayerShield.IsAnimationActiveFor(body)) ClearInput(body);

        if (DeathRunMode.Active)
        {
            // The death walk is only walking: no run, crouch, dash or interact.
            body.runHeld = false;
            body.crouchHeld = false;
            body.dashQueued = false;
            body.interactPressed = false;
            body.interactHeld = false;
        }
    }

    private void ClearActiveInput(bool rootForParry = false)
    {
        if (merge == null) return;
        if (rootForParry && DeathRunMode.Active) return;
        if (merge.IsMerged)
        {
            ClearCharacterInput(merge.Love, rootForParry);
        }
        else
        {
            ClearCharacterInput(merge.Blu, rootForParry);
            ClearCharacterInput(merge.Rose, rootForParry);
        }
    }

    private static void ClearCharacterInput(CharacterBody body, bool rootForParry)
    {
        if (body == null) return;
        ClearInput(body);
        if (!rootForParry) return;

        // A parry roots Love even if a dash was already in progress. Keep the
        // vertical component for the normal physics step, but remove horizontal
        // momentum so the character cannot slide through the parry pose.
        body.dashing = false;
        body.dashTimer = 0f;
        Rigidbody rigidbody = body.Body;
        if (rigidbody == null || rigidbody.isKinematic) return;
        Vector3 velocity = rigidbody.linearVelocity;
        rigidbody.linearVelocity = new Vector3(0f, velocity.y, 0f);
    }

    private static void ClearInput(CharacterBody body)
    {
        if (body == null) return;
        body.axisInput = 0f;
        body.runHeld = false;
        body.crouchHeld = false;
        body.jumpHeld = false;
        body.jumpQueued = false;
        body.dashQueued = false;
        body.interactHeld = false;
        body.interactPressed = false;
        body.jumpBufferTimer = 0f;
    }

    private void FixedUpdate()
    {
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused || PlayerShield.WorldFrozen) return;

        float dt = Time.fixedDeltaTime;
        if (merge.IsMerged)
        {
            Drive(merge.Love, dt);
        }
        else
        {
            Drive(merge.Blu, dt);
            Drive(merge.Rose, dt);
        }
    }

    private void DriveCutsceneFall(CharacterBody b)
    {
        b.axisInput = 0f;
        b.runHeld = false;
        b.crouchHeld = false;
        b.jumpHeld = false;
        b.interactHeld = false;
        b.jumpQueued = false;
        b.dashQueued = false;
        b.interactPressed = false;
        b.dashing = false;
        b.dashTimer = 0f;
        b.coyoteCounter = 0f;
        b.jumpHoldTimer = 0f;
        b.jumpBufferTimer = 0f;
        b.attackMoveLock = 0f;
        b.attackFacingLock = 0f;

        Rigidbody body = b.Body;
        if (body == null) return;
        if (body.isKinematic) body.isKinematic = false;
        body.useGravity = true;

        // Keep grounding information for BridgeCutscene's landing wait, but do
        // not call ApplyGroundMotion or WallSlide: neither may add horizontal
        // displacement while the character is meant only to fall.
        bool grounded = b.IsGrounded(groundCheckDistance, groundMask);
        b.groundedNow = grounded;
        Vector3 velocity = body.linearVelocity;
        if (!body.isKinematic)
        {
            body.linearVelocity = grounded
                ? Vector3.zero
                : new Vector3(0f, Mathf.Min(0f, velocity.y), 0f);
        }
    }

    private void Drive(CharacterBody b, float dt)
    {
        if (b == null || !b.gameObject.activeInHierarchy) return;

        // The bridge cutscene owns a vertical-only fall. Resolve it before the
        // normal frozen/input path so the body can leave the removed deck while
        // horizontal input and scripted movement remain suppressed.
        if (b.cutsceneFall)
        {
            DriveCutsceneFall(b);
            return;
        }

        // The spawn stasis holds the body completely still: no input, no gravity,
        // no velocity. Without this the character would fall out of the crystal
        // before the player has a chance to break it.
        if (b.frozen)
        {
            b.groundedNow = b.IsGrounded(groundCheckDistance, groundMask);
            if (!PlayerShield.IsAnimationActiveFor(b)) b.ApplyGroundMotion();
            b.axisInput = 0f;
            b.runHeld = false;
            b.crouchHeld = false;
            b.jumpHeld = false;
            b.interactHeld = false;
            b.jumpQueued = false;
            b.dashQueued = false;
            b.interactPressed = false;
            b.dashing = false;
            b.dashTimer = 0f;
            b.coyoteCounter = 0f;
            b.jumpHoldTimer = 0f;
            b.jumpBufferTimer = 0f;
            b.Body.useGravity = false;
            if (!b.Body.isKinematic) b.Body.linearVelocity = Vector3.zero;
            return;
        }

        // Resolve ownership before scripted routes as well as normal input.
        // Shield clips, parries and a steady RMB hold all root Love.
        bool shieldLock = PlayerShield.IsParrying || PlayerShield.IsAnimationActiveFor(b);

        // Scripted routes are driven by BuildingDoorTrigger itself. The normal
        // controller must not add a second velocity or gravity pass: doing both
        // makes fast transitions oscillate between waypoints and soft-lock.
        if (b.scriptedMove)
        {
            b.axisInput = 0f;
            b.runHeld = false;
            b.crouchHeld = false;
            b.jumpHeld = false;
            b.interactHeld = false;
            b.jumpQueued = false;
            b.dashQueued = false;
            b.interactPressed = false;
            b.dashing = false;
            b.jumpBufferTimer = 0f;
            Vector3 velocity = b.Body.linearVelocity;
            if (shieldLock)
            {
                if (!b.Body.isKinematic)
                    b.Body.linearVelocity = new Vector3(0f, velocity.y, 0f);
                return;
            }
            Vector3 route = b.scriptedMoveDirection;
            float routeSpeed = b.scriptedMoveSpeed > 0f ? b.scriptedMoveSpeed : walkSpeed;
            if (!b.Body.isKinematic)
                b.Body.linearVelocity = new Vector3(route.x * routeSpeed, velocity.y, route.z * routeSpeed);
            return;
        }

        PlayerAnimator pa = AnimatorFor(b);

        // A shield clip, parry or steady hold roots Love and cancels any knife
        // dash that was already in progress. Jump and dash stay locked for as
        // long as the shield is up.
        bool parryLock = PlayerShield.IsParrying;
        if (shieldLock)
        {
            // Clear movement as well as queued actions for a rooted shield
            // stance, and remove horizontal velocity left by the previous step.
            b.axisInput = 0f;
            b.runHeld = false;
            b.crouchHeld = false;
            b.jumpHeld = false;
            b.interactHeld = false;
            b.interactPressed = false;
            Vector3 velocity = b.Body.linearVelocity;
            if (!b.Body.isKinematic)
                b.Body.linearVelocity = new Vector3(0f, velocity.y, 0f);

            b.jumpQueued = false;
            b.dashQueued = false;
            b.jumpBufferTimer = 0f;
            b.dashing = false;
            b.dashTimer = 0f;
        }

        if (parryLock)
        {
            // IsParrying also covers the camera pullback after WorldFrozen has
            // been cleared. Do not fall through to platform motion, wall
            // depenetration, timers or ApplyFacing during that phase. Do not
            // change useGravity here: normal Drive owns manual gravity, while
            // cutsceneFall explicitly owns Unity gravity and must keep it.
            b.coyoteCounter = 0f;
            b.jumpHoldTimer = 0f;
            return;
        }

        if (pa != null && pa.IsInteracting)
        {
            // Even a locked/idling character must keep riding an elevator, but
            // the shield's rooted stance takes precedence over that movement.
            b.groundedNow = b.IsGrounded(groundCheckDistance, groundMask);
            if (!shieldLock) b.ApplyGroundMotion();

            b.jumpQueued = false;
            b.dashQueued = false;
            b.interactPressed = false;
            b.coyoteCounter = 0f;
            b.jumpHoldTimer = 0f;
            b.jumpBufferTimer = 0f;
            if (!b.Body.isKinematic)
                b.Body.linearVelocity = new Vector3(0f, b.Body.linearVelocity.y, 0f);
            return;
        }

        if (b.tongueFrozen)
        {
            b.groundedNow = b.IsGrounded(groundCheckDistance, groundMask);
            if (!shieldLock) b.ApplyGroundMotion();

            b.axisInput = 0f;
            b.runHeld = false;
            b.crouchHeld = false;
            b.jumpHeld = false;
            b.interactHeld = false;
            b.jumpQueued = false;
            b.dashQueued = false;
            b.interactPressed = false;
            b.dashing = false;
            b.dashTimer = 0f;
            b.coyoteCounter = 0f;
            b.jumpHoldTimer = 0f;
            b.jumpBufferTimer = 0f;
            b.Body.useGravity = false;
            if (!b.Body.isKinematic) b.Body.linearVelocity = Vector3.zero;
            return;
        }

        if (!b.gravityCached)
        {
            b.baseGravityScale = 1f;
            b.gravityCached = true;
        }
        b.Body.useGravity = false;

        bool grounded = b.IsGrounded(groundCheckDistance, groundMask) &&
                        b.Body.linearVelocity.y <= 0.01f;
        b.groundedNow = grounded;
        b.coyoteCounter = grounded ? coyoteTime : b.coyoteCounter - dt;

        // A rooted shield stance takes precedence over moving platforms and
        // elevators, including while RMB is held.
        if (!shieldLock) b.ApplyGroundMotion();

        // Crouching is a ground action: while falling it must not change the
        // collider, the speed or the jump. (The speed branch below also ignores
        // crouch entirely in the air.)
        bool airborne = !grounded;

        if (!shieldLock && !airborne && b.crouchHeld && !b.IsCrouched &&
            b.Body.linearVelocity.y <= 0.01f)
        {
            b.SetCrouched(true);
        }
        // Standing is only allowed when the whole tall collider fits: a
        // single roof ray let the character rise through low ceilings.
        else if (!shieldLock && !b.crouchHeld && b.IsCrouched && b.CanStandUp(ceilingMask) &&
                 !b.HasCeilingAbove(roofCheckDistance, ceilingMask))
        {
            b.SetCrouched(false, keepVerticalVelocity: b.Body.linearVelocity.y > 0.01f);
        }

        if (b.IsCrouched)
        {
            // A jump out of a crouch used to be cleared here. Inside a narrow
            // spawn pool the character could not stand, so the jump was dropped
            // every frame and the party stayed slow and trapped forever. Try to
            // stand first; when there is no headroom a short crouched hop still
            // fits and lets the player leave.
            b.dashQueued = false;
            if (b.jumpQueued && b.CanStandUp(ceilingMask) &&
                !b.HasCeilingAbove(roofCheckDistance, ceilingMask))
            {
                b.SetCrouched(false, keepVerticalVelocity: true);
            }
        }

        if (b.interactPressed && pa != null)
        {
            CrystalRoller roller = CrystalRoller.FindNearestPet(b.Position, petRange);
            if (roller != null && roller.TryBeginPet(b))
            {
                pa.BeginPet(petLockDuration);
            }
        }

        if (b.dashQueued && !b.dashing && !b.IsCrouched && !shieldLock &&
            b.attackMoveLock <= 0f && b.dashCooldownTimer <= 0f)
        {
            b.dashing = true;
            b.dashTimer = dashDuration;
            b.dashCooldownTimer = dashCooldown;
        }
        if (b.dashCooldownTimer > 0f) b.dashCooldownTimer -= dt;
        if (b.attackMoveLock > 0f) b.attackMoveLock -= dt;
        if (b.attackFacingLock > 0f) b.attackFacingLock -= dt;

        if (!b.dashing && !shieldLock && b.attackMoveLock <= 0f && b.attackFacingLock <= 0f && b.axisInput != 0f)
        {
            b.FacingDirection = Mathf.Sign(b.axisInput);
        }

        float vy = b.Body.linearVelocity.y;

        // Jump buffer: a press a hair before touching the ground still jumps,
        // which is what makes the controls feel like Hollow Knight.
        if (b.jumpQueued)
            b.jumpBufferTimer = jumpBufferTime;
        else if (b.jumpBufferTimer > 0f)
            b.jumpBufferTimer = Mathf.Max(0f, b.jumpBufferTimer - dt);

        bool wantsJump = b.jumpQueued || b.jumpBufferTimer > 0f;

        if (!shieldLock && b.attackMoveLock <= 0f &&
            wantsJump && !b.dashing && b.coyoteCounter > 0f)
        {
            vy = jumpForce;
            grounded = false;
            airborne = true;
            b.groundedNow = false;
            b.coyoteCounter = 0f;
            b.jumpBufferTimer = 0f;
            b.jumpHoldTimer = maxJumpHoldTime;
        }
        if (b.jumpHeld && b.jumpHoldTimer > 0f && vy > 0f)
        {
            vy += jumpHoldForce * dt;
            b.jumpHoldTimer -= dt;
        }
        else
        {
            b.jumpHoldTimer = 0f;
        }

        float vx;
        if (b.dashing)
        {
            vx = b.FacingDirection * dashSpeed;
            vy = 0f;
            b.dashTimer -= dt;
            if (b.dashTimer <= 0f) b.dashing = false;
        }
        else if (b.attackMoveLock > 0f || shieldLock)
        {
            vx = 0f;
        }
        else
        {
            float currentVx = b.Body.linearVelocity.x;
            float topSpeed = DeathRunMode.Active
                ? DeathRunMode.WalkSpeed
                : b.runHeld ? runSpeed : walkSpeed;

            if (DeathRunMode.Active)
            {
                // Keep movement in game-time units. Unity runs more physics steps
                // per real second when the Death scene's time scale is increased,
                // so Love genuinely travels faster instead of being divided back
                // down to the normal walking speed.
                vx = Mathf.MoveTowards(currentVx, b.axisInput * topSpeed,
                    groundAcceleration * dt);
            }
            else if (!grounded)
            {
                // Falling ignores crouch completely: a crouch (or jump release)
                // must never slow the party down in the air. Momentum is kept
                // when there is no input, and air steering is gentler.
                if (Mathf.Abs(b.axisInput) > 0.01f)
                {
                    float targetSpeed = Mathf.Max(topSpeed, Mathf.Abs(currentVx));
                    vx = Mathf.MoveTowards(currentVx, b.axisInput * targetSpeed,
                        airAcceleration * dt);
                }
                else
                {
                    vx = currentVx;
                }
            }
            else
            {
                // Grounded: snappy acceleration/deceleration for a Hollow-Knight
                // weight, with crouch speed only while actually crouched.
                float target = b.axisInput * (b.IsCrouched ? crouchSpeed : topSpeed);
                float rate = Mathf.Abs(target) > 0.01f ? groundAcceleration : groundDeceleration;
                vx = Mathf.MoveTowards(currentVx, target, rate * dt);
            }
        }

        float gs = b.baseGravityScale;
        if (!b.dashing)
        {
            if (vy < 0f) gs *= fallMultiplier;
            else if (vy > 0f && !b.jumpHeld) gs *= lowJumpMultiplier;
        }
        else
        {
            gs = 0f;
        }

        if (gs > 0f)
        {
            // 3D Rigidbody has no per-body gravity scale, so gravity is applied manually.
            // Use the same game-time units as horizontal movement. The accelerated
            // Death world clock therefore accelerates falling as well.
            vy += Physics.gravity.y * gs * dt;
        }

        Vector3 stepVelocity = new Vector3(vx, vy, 0f);
        if (!b.Body.isKinematic) b.Body.linearVelocity = stepVelocity;

        // Walls must never wedge the party. Push out of any real overlap
        // and keep only the part of the step that slides along the surface;
        // gravity still carries the body down the wall. A rooted shield
        // stance skips even zero-speed depenetration, which can otherwise
        // push the body sideways without any player input.
        if (!shieldLock)
            WallSlide.Resolve(b.Body, b.ActiveCollider, new Vector3(vx, 0f, 0f), Mathf.Abs(vx), dt, true);
        b.ApplyFacing();

        b.jumpQueued = false;
        b.dashQueued = false;
        b.interactPressed = false;
    }
}
