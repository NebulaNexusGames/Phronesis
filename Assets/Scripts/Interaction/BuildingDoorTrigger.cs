using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Walk-through building entrance. While the player stays inside the trigger,
/// pressing interact moves the active character(s) to the opposite point:
/// outside -> EnterPoint, inside -> ExitPoint. The destination is chosen by
/// which point is currently closer, so the same trigger can be used both ways.
///
/// The traversal is a scripted route driven by this component. It uses the same
/// Rigidbody movement (XZ velocity + gravity) as normal player movement, so
/// collisions and the walk animation keep working. Split parties are moved as
/// a group, so one character entering never leaves the other outside.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public class BuildingDoorTrigger : MonoBehaviour, IInteractionPromptSource
{
    [Header("Points")]
    [SerializeField] private Transform enterPoint;
    [SerializeField] private Transform exitPoint;

    [Header("Prompt points")]
    [Tooltip("Где показать подсказку «Зайти» (со стороны входа).")]
    [SerializeField] private Transform enterPromptPoint;
    [Tooltip("Где показать подсказку «Выйти» (со стороны выхода).")]
    [SerializeField] private Transform exitPromptPoint;

    [Header("Route")]
    [Tooltip("Промежуточные точки маршрута. При выходе маршрут проходится в обратном порядке.")]
    [SerializeField] private Transform[] routePoints;
    [SerializeField, Min(0.1f)] private float moveSpeed = 5f;
    [SerializeField, Min(0.01f)] private float arriveDistance = 0.12f;
    [SerializeField, Min(0.1f)] private float maxTravelTime = 20f;
    [SerializeField] private bool animateWalk = true;

    [Header("Model")]
    [Tooltip("Поворот модели по Y при входе (спиной к камере).")]
    [SerializeField] private float enterModelYaw = 90f;
    [Tooltip("Поворот модели по Y при выходе (лицом к камере).")]
    [SerializeField] private float exitModelYaw = -90f;
    [Tooltip("Длительность поворота на месте в начале прохода в глубину.")]
    [SerializeField, Min(0f)] private float turnDuration = 0.25f;

    [Header("Party")]
    [Tooltip("Если персонажи разделены, второй тоже проходит через дверь.")]
    [SerializeField] private bool moveAllActiveCharacters = true;
    [Tooltip("Максимальное боковое расстояние между персонажами в группе.")]
    [SerializeField, Min(0f)] private float maxGroupOffset = 1.5f;

    [Header("Input")]
    [SerializeField] private string playerTag = "Player";

    private sealed class Traveler
    {
        public CharacterBody Body;
        public readonly List<Vector3> Route = new List<Vector3>();
        public int Index;
        public bool Done;
        public bool Turning;
        public float TurnElapsed;
        public Quaternion TurnFrom;
        public Quaternion TurnTo;
        public RigidbodyConstraints SavedConstraints;
        public readonly List<Collider> IgnoredColliders = new List<Collider>();
    }

    private readonly Dictionary<CharacterBody, int> inside = new Dictionary<CharacterBody, int>();
    private readonly List<Traveler> travelers = new List<Traveler>();
    private static readonly Collider[] OccupantBuffer = new Collider[64];

    private bool moving;
    private bool goingInside;
    private float activeModelYaw;

    private void Awake()
    {
        // A building entrance is a volume trigger, never a solid blocker.
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
    }

    private void OnEnable()
    {
        ReplayManager.RegisterCommandReplayActor(transform);
        InteractionPromptManager.Register(this);
    }

    private void OnDisable()
    {
        InteractionPromptManager.Unregister(this);
        if (moving) FinishTravel();
        inside.Clear();
    }

    public bool IsPromptBodyInRange(CharacterBody body)
    {
        if (body == null) return false;
        Collider volume = GetComponent<Collider>();
        if (volume == null) return false;

        Collider bodyCollider = body.ActiveCollider;
        return bodyCollider != null
            ? volume.bounds.Intersects(bodyCollider.bounds)
            : volume.bounds.Contains(body.Position);
    }

    public bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor)
    {
        action = null;
        anchor = transform.position;

        if (moving || body == null || !body.gameObject.activeInHierarchy) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;
        if (!CanUse(body)) return false;

        Transform destination = ChooseDestination(body);
        if (destination == null) return false;

        bool entering = destination == enterPoint;
        action = entering ? "Зайти" : "Выйти";

        // Entering shows the prompt at the entrance-side point, leaving at the
        // exit-side point. Falls back to the trigger pivot when unassigned.
        Transform promptPoint = entering ? enterPromptPoint : exitPromptPoint;
        if (promptPoint != null) anchor = promptPoint.position;

        return true;
    }

    private CharacterBody GetBody(Collider other)
    {
        if (other == null) return null;
        if (!string.IsNullOrEmpty(playerTag) && !other.CompareTag(playerTag) &&
            !other.transform.root.CompareTag(playerTag))
            return null;

        // A corpse still carries its player tag and collider. It must never be
        // selected for a scripted walk.
        if (other.GetComponent<Corpse>() != null ||
            other.GetComponentInParent<Corpse>() != null)
            return null;

        CharacterBody body = other.GetComponent<CharacterBody>();
        if (body == null) body = other.GetComponentInParent<CharacterBody>();
        return body;
    }

    private void Update()
    {
        if (moving) return;

        RefreshOccupants();
        if (inside.Count == 0) return;
        if (DialogueUI.IsDialogueBlockingInput) return;

        foreach (KeyValuePair<CharacterBody, int> pair in inside)
        {
            CharacterBody body = pair.Key;
            if (!CanUse(body)) continue;

            ControlLayout layout = GetLayout(body);
            if (layout == ControlLayout.None) continue;
            if (!PlayerInput.InteractPressed(layout)) continue;

            Transform destination = ChooseDestination(body);
            if (destination == null) continue;

            StartTravel(body, destination);
            return;
        }
    }

    /// <summary>
    /// Rebuild the bodies currently touching the doorway from the real physics
    /// overlap. Trigger enter/exit events are lost when split/merge disables one
    /// body and enables another, which could otherwise leave a stale body in
    /// this set and let interaction start from far away.
    /// </summary>
    private void RefreshOccupants()
    {
        Collider volume = GetComponent<Collider>();
        if (volume == null) return;

        Bounds bounds = volume.bounds;
        int hitCount = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents,
            OccupantBuffer, Quaternion.identity, ~0, QueryTriggerInteraction.Collide);

        inside.Clear();
        for (int i = 0; i < hitCount; i++)
        {
            CharacterBody body = GetBody(OccupantBuffer[i]);
            if (body == null || !body.gameObject.activeInHierarchy) continue;
            inside[body] = 1;
        }
    }

    private bool CanUse(CharacterBody body)
    {
        if (body == null || !body.gameObject.activeInHierarchy || body.scriptedMove)
            return false;

        // The doorway can only be used while standing on the ground. A jump or
        // fall must not start a building transition (and must not queue one for
        // the moment the character lands).
        if (!body.groundedNow) return false;
        if (body.Body != null && body.Body.linearVelocity.y > 0.05f) return false;

        PlayerAnimator animator = body.GetComponent<PlayerAnimator>();
        return animator == null || !animator.IsInteracting;
    }

    private Transform ChooseDestination(CharacterBody body)
    {
        if (enterPoint == null) return exitPoint;
        if (exitPoint == null) return enterPoint;

        Vector3 position = body.Position;
        float enterDistance = (position - enterPoint.position).sqrMagnitude;
        float exitDistance = (position - exitPoint.position).sqrMagnitude;

        // Near the inside point -> leave. Near the outside point -> enter.
        return enterDistance <= exitDistance ? exitPoint : enterPoint;
    }

    private void StartTravel(CharacterBody initiator, Transform destination)
    {
        if (initiator == null || destination == null || moving) return;

        goingInside = destination == enterPoint;
        activeModelYaw = goingInside ? enterModelYaw : exitModelYaw;

        List<CharacterBody> active = CollectActiveBodies(initiator);
        if (active.Count == 0) return;

        GameSfx.PlayAt(transform.position, "DoorStone", 0.7f);

        travelers.Clear();
        float maxDistance = 0f;

        for (int i = 0; i < active.Count; i++)
        {
            CharacterBody body = active[i];
            if (body == null || !body.gameObject.activeInHierarchy) continue;

            Vector3 offset = GroupOffset(body, initiator, active);
            Vector3 target = destination.position + offset;

            Traveler traveler = new Traveler { Body = body };
            BuildRoute(traveler, target, offset);
            BeginTraveler(traveler);

            float distance = Flat(target - body.Position).magnitude;
            if (distance > maxDistance) maxDistance = distance;
            travelers.Add(traveler);
        }

        if (travelers.Count == 0) return;

        // Split characters stay close together on the same route. Their normal
        // colliders would otherwise push each other off the waypoint at speed.
        SetPartyCollisionsIgnored(true);

        moving = true;
        StartCoroutine(TravelRoutine(maxDistance));
    }

    private List<CharacterBody> CollectActiveBodies(CharacterBody initiator)
    {
        List<CharacterBody> result = new List<CharacterBody>();

        MergeController merge = MergeController.Instance;
        if (moveAllActiveCharacters && merge != null)
        {
            if (merge.IsMerged)
            {
                AddActive(result, merge.Love);
            }
            else
            {
                AddActive(result, merge.Blu);
                AddActive(result, merge.Rose);
            }
        }

        if (result.Count == 0 || !result.Contains(initiator))
            AddActive(result, initiator);

        return result;
    }

    private static void AddActive(List<CharacterBody> list, CharacterBody body)
    {
        if (body == null || !body.gameObject.activeInHierarchy) return;
        if (!list.Contains(body)) list.Add(body);
    }

    private Vector3 GroupOffset(CharacterBody body, CharacterBody initiator, List<CharacterBody> group)
    {
        if (body == initiator) return Vector3.zero;

        Vector3 offset = Flat(body.Position - initiator.Position);
        if (offset.sqrMagnitude < 0.0001f)
        {
            int index = group.IndexOf(body);
            float side = index <= 0 ? -1f : 1f;
            offset = new Vector3(side * 0.35f, 0f, 0f);
        }

        float limit = maxGroupOffset;
        if (limit > 0f && offset.magnitude > limit)
            offset = offset.normalized * limit;

        return new Vector3(offset.x, 0f, offset.z);
    }

    private void BuildRoute(Traveler traveler, Vector3 destination, Vector3 offset)
    {
        traveler.Route.Clear();
        Vector3 start = traveler.Body.Position;

        if (routePoints != null && routePoints.Length > 0)
        {
            for (int i = 0; i < routePoints.Length; i++)
            {
                int index = goingInside ? i : routePoints.Length - 1 - i;
                Transform point = routePoints[index];
                if (point == null) continue;

                Vector3 position = point.position + offset;
                if (Flat(position - start).sqrMagnitude <= arriveDistance * arriveDistance)
                    continue;
                traveler.Route.Add(position);
            }
        }
        else
        {
            // Walk straight to the point's X line first, then straight into the
            // building's depth. This avoids a diagonal "slide" toward the door.
            Vector3 align = new Vector3(destination.x, start.y, start.z);
            if (Flat(align - start).magnitude > arriveDistance)
                traveler.Route.Add(align);

            Vector3 depth = new Vector3(destination.x, start.y, destination.z);
            if (traveler.Route.Count == 0 ||
                Flat(depth - traveler.Route[traveler.Route.Count - 1]).magnitude > arriveDistance)
                traveler.Route.Add(depth);
        }

        // Final point keeps the authored destination X/Z.
        if (traveler.Route.Count == 0 ||
            Flat(destination - traveler.Route[traveler.Route.Count - 1]).magnitude > 0.001f)
            traveler.Route.Add(destination);
    }

    private void BeginTraveler(Traveler traveler)
    {
        CharacterBody body = traveler.Body;

        body.scriptedMove = true;
        body.scriptedMoveSpeed = moveSpeed;
        body.axisInput = 0f;
        body.jumpQueued = false;
        body.dashQueued = false;
        body.dashing = false;
        body.dashTimer = 0f;
        body.attackMoveLock = 0f;

        // Character rigidbodies freeze Z in normal gameplay; release it for the
        // depth route, then restore it when the scripted walk finishes.
        traveler.SavedConstraints = body.Body.constraints;
        body.Body.constraints = traveler.SavedConstraints & ~RigidbodyConstraints.FreezePositionZ;
        SetBuildingCollisionIgnored(body, traveler.IgnoredColliders, true);
        body.SetModelYawOffset(0f);

        // Do not pre-turn into the building here. The character first walks to
        // the Enter/Exit point normally, then turns on the spot only when the
        // depth segment actually begins.
        Vector3 first = traveler.Route.Count > 0 ? traveler.Route[0] : body.Position;
        Vector3 firstDirection = Flat(first - body.Position);
        if (!IsDepthSegment(firstDirection))
            ApplyNormalFacing(body, firstDirection);

        PlayerAnimator animator = body.GetComponent<PlayerAnimator>();
        if (animateWalk && animator != null) animator.PlayStateNow("Walk");
    }

    private static bool IsDepthSegment(Vector3 flatDirection)
    {
        return Mathf.Abs(flatDirection.z) > Mathf.Abs(flatDirection.x) + 0.05f;
    }

    private static void ApplyNormalFacing(CharacterBody body, Vector3 flatDirection)
    {
        // Align phase: normal side walk toward the door/exit point. Facing is a
        // model mirror only; rotating the root here would fight ApplyFacing and
        // show the character's front/back instead of its side.
        if (Mathf.Abs(flatDirection.x) > 0.01f)
            body.FacingDirection = Mathf.Sign(flatDirection.x);
        body.ApplyFacing();
    }

    private void BeginDepthTurn(Traveler traveler)
    {
        CharacterBody body = traveler.Body;
        traveler.Turning = true;
        traveler.TurnElapsed = 0f;
        traveler.TurnFrom = body.transform.localRotation;
        traveler.TurnTo = Quaternion.Euler(0f, activeModelYaw, 0f);
        body.FacingDirection = 0f;
        body.scriptedMoveDirection = Vector3.zero;

        // Stand still during the turn. Gravity is kept so the character does
        // not float above the floor.
        Vector3 velocity = body.Body.linearVelocity;
        if (!body.Body.isKinematic)
            body.Body.linearVelocity = new Vector3(0f, velocity.y, 0f);
    }

    private void StepDepthTurn(Traveler traveler, float dt)
    {
        CharacterBody body = traveler.Body;
        traveler.TurnElapsed += dt;

        float duration = Mathf.Max(0.0001f, turnDuration);
        float t = Mathf.Clamp01(traveler.TurnElapsed / duration);
        // Smooth ease-in/out without depending on animation clips.
        float eased = t * t * (3f - 2f * t);
        body.transform.localRotation = Quaternion.Slerp(traveler.TurnFrom, traveler.TurnTo, eased);

        float vy = body.Body.linearVelocity.y + Physics.gravity.y * dt;
        bool grounded = body.IsGrounded(0.12f, ~0);
        if (grounded && vy < 0f) vy = -1f;
        if (!body.Body.isKinematic) body.Body.linearVelocity = new Vector3(0f, vy, 0f);
        body.groundedNow = grounded;

        if (t >= 1f)
        {
            body.transform.localRotation = traveler.TurnTo;
            traveler.Turning = false;
        }
    }

    private bool NeedsDepthTurn(CharacterBody body)
    {
        Quaternion target = Quaternion.Euler(0f, activeModelYaw, 0f);
        return Quaternion.Angle(body.transform.localRotation, target) > 0.5f;
    }

    private static void UpdateWalkAnimator(CharacterBody body, Vector3 velocity, bool grounded)
    {
        // Drive walk animation even if the animator uses X-only speed.
        Animator animator = body.GetComponent<Animator>();
        if (animator == null) return;

        AnimatorSafety.SetFloat(animator, "Speed", new Vector2(velocity.x, velocity.z).magnitude);
        AnimatorSafety.SetBool(animator, "Grounded", grounded);
        AnimatorSafety.SetBool(animator, "Crouch", false);
    }

    private IEnumerator TravelRoutine(float maxDistance)
    {
        float elapsed = 0f;
        float timeout = Mathf.Max(maxTravelTime, maxDistance / Mathf.Max(0.1f, moveSpeed) + 4f);

        while (moving && elapsed < timeout)
        {
            float dt = Time.fixedDeltaTime;
            bool anyMoving = false;

            for (int i = 0; i < travelers.Count; i++)
            {
                Traveler traveler = travelers[i];
                CharacterBody body = traveler.Body;
                if (body == null || !body.gameObject.activeInHierarchy)
                {
                    traveler.Done = true;
                    continue;
                }
                if (traveler.Done) continue;
                if (traveler.Index >= traveler.Route.Count)
                {
                    StopTraveler(traveler);
                    continue;
                }

                anyMoving = true;

                if (traveler.Turning)
                {
                    StepDepthTurn(traveler, dt);
                    UpdateWalkAnimator(body, Vector3.zero, body.groundedNow);
                    continue;
                }

                Vector3 current = body.Position;
                Vector3 target = traveler.Route[traveler.Index];
                Vector3 toTarget = Flat(target - current);
                float distance = toTarget.magnitude;
                float step = Mathf.Max(0.01f, moveSpeed * dt);

                // At high speed a whole step can pass the waypoint. Snap onto
                // it and advance, instead of overshooting and reversing forever.
                if (distance <= Mathf.Max(arriveDistance, step * 1.05f))
                {
                    body.Body.position = new Vector3(target.x, body.Body.position.y, target.z);
                    if (!body.Body.isKinematic)
                        body.Body.linearVelocity = new Vector3(0f, body.Body.linearVelocity.y, 0f);
                    traveler.Index++;

                    if (traveler.Index >= traveler.Route.Count)
                    {
                        StopTraveler(traveler);
                        continue;
                    }

                    target = traveler.Route[traveler.Index];
                    current = body.Body.position;
                    toTarget = Flat(target - current);
                    distance = toTarget.magnitude;
                }

                if (distance <= 0.0001f)
                {
                    traveler.Index++;
                    if (traveler.Index >= traveler.Route.Count) StopTraveler(traveler);
                    continue;
                }

                Vector3 direction = toTarget / distance;
                body.scriptedMoveDirection = direction;

                // Turn on the spot only when the depth segment begins. The
                // preceding X-alignment walk keeps the normal side facing.
                bool depth = IsDepthSegment(direction);
                if (depth && NeedsDepthTurn(body))
                {
                    BeginDepthTurn(traveler);
                    StepDepthTurn(traveler, 0f);
                    UpdateWalkAnimator(body, Vector3.zero, body.groundedNow);
                    continue;
                }

                if (!depth)
                    ApplyNormalFacing(body, direction);

                // Never request more velocity than the remaining distance this
                // fixed step, so changing moveSpeed cannot introduce oscillation.
                float speed = Mathf.Min(moveSpeed, distance / Mathf.Max(0.0001f, dt));
                float vy = body.Body.linearVelocity.y + Physics.gravity.y * dt;
                bool grounded = body.IsGrounded(0.12f, ~0);
                if (grounded && vy < 0f) vy = -1f;

                Vector3 velocity = new Vector3(direction.x * speed, vy, direction.z * speed);
                if (!body.Body.isKinematic) body.Body.linearVelocity = velocity;
                body.groundedNow = grounded;
                UpdateWalkAnimator(body, velocity, grounded);
            }

            if (!anyMoving) break;

            elapsed += dt;
            yield return new WaitForFixedUpdate();
        }

        FinishTravel();
    }

    private void StopTraveler(Traveler traveler)
    {
        if (traveler == null || traveler.Body == null) return;

        traveler.Done = true;
        Vector3 velocity = traveler.Body.Body.linearVelocity;
        if (!traveler.Body.Body.isKinematic)
            traveler.Body.Body.linearVelocity = new Vector3(0f, velocity.y, 0f);
    }

    private void FinishTravel()
    {
        SetPartyCollisionsIgnored(false);

        for (int i = 0; i < travelers.Count; i++)
        {
            Traveler traveler = travelers[i];
            CharacterBody body = traveler.Body;
            if (body == null) continue;

            Vector3 velocity = body.Body.linearVelocity;
            if (!body.Body.isKinematic)
                body.Body.linearVelocity = new Vector3(0f, velocity.y, 0f);
            body.Body.constraints = traveler.SavedConstraints;
            SetBuildingCollisionIgnored(body, traveler.IgnoredColliders, false);

            body.scriptedMove = false;
            body.scriptedMoveDirection = Vector3.zero;
            body.scriptedMoveSpeed = -1f;
            body.axisInput = 0f;
            body.RestoreAuthoredFacing();
        }

        travelers.Clear();
        moving = false;
        goingInside = false;
    }

    private void SetPartyCollisionsIgnored(bool ignore)
    {
        for (int a = 0; a < travelers.Count; a++)
        {
            CharacterBody first = travelers[a].Body;
            if (first == null) continue;

            for (int b = a + 1; b < travelers.Count; b++)
            {
                CharacterBody second = travelers[b].Body;
                if (second == null) continue;

                Collider[] firstColliders = first.GetComponentsInChildren<Collider>(true);
                Collider[] secondColliders = second.GetComponentsInChildren<Collider>(true);

                for (int i = 0; i < firstColliders.Length; i++)
                {
                    Collider colA = firstColliders[i];
                    if (colA == null || colA.isTrigger) continue;

                    for (int j = 0; j < secondColliders.Length; j++)
                    {
                        Collider colB = secondColliders[j];
                        if (colB == null || colB.isTrigger) continue;
                        Physics.IgnoreCollision(colA, colB, ignore);
                    }
                }
            }
        }
    }

    private void SetBuildingCollisionIgnored(CharacterBody body, List<Collider> ignored, bool ignore)
    {
        if (body == null) return;

        if (!ignore)
        {
            for (int i = 0; i < ignored.Count; i++)
            {
                Collider other = ignored[i];
                if (other == null) continue;

                Collider[] ownCols = body.GetComponentsInChildren<Collider>(true);
                for (int c = 0; c < ownCols.Length; c++)
                    if (ownCols[c] != null) Physics.IgnoreCollision(ownCols[c], other, false);
            }

            ignored.Clear();
            return;
        }

        ignored.Clear();
        Transform building = transform.root;
        Collider[] buildingColliders = building.GetComponentsInChildren<Collider>(true);
        Collider[] ownColliders = body.GetComponentsInChildren<Collider>(true);

        for (int i = 0; i < buildingColliders.Length; i++)
        {
            Collider other = buildingColliders[i];
            if (other == null || other.isTrigger) continue;
            if (other.transform.IsChildOf(body.transform)) continue;

            for (int c = 0; c < ownColliders.Length; c++)
            {
                Collider own = ownColliders[c];
                if (own == null || own.isTrigger) continue;
                Physics.IgnoreCollision(own, other, true);
            }

            ignored.Add(other);
        }
    }

    private static Vector3 Flat(Vector3 value)
    {
        return new Vector3(value.x, 0f, value.z);
    }

    private static ControlLayout GetLayout(CharacterBody body)
    {
        MergeController merge = MergeController.Instance;
        if (merge == null || body == null) return ControlLayout.None;

        PlayerController controller = merge.GetComponent<PlayerController>();
        if (controller != null) return controller.GetLayoutFor(body);

        if (body == merge.Love || body == merge.Blu)
            return ControlLayout.Player1Standard;
        if (body == merge.Rose)
            return ControlLayout.Player2Arrows;
        return ControlLayout.None;
    }
}
