using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Движущийся объект, следующий точкам маршрута. В обычном режиме все заданные
/// активаторы управляют движением к началу/вперёд; опциональные этапы позволяют
/// каждому условию открывать отдельную точку маршрута и фиксировать импульсные
/// активаторы вроде напольной кнопки.
/// </summary>
public class MovingWaypointObject : MonoBehaviour
{
    [System.Serializable]
    private sealed class WaypointActivationStage
    {
        [Tooltip("Активаторы, открывающие этот этап. Все условия проверяются вместе.")]
        public MonoBehaviour[] activators = System.Array.Empty<MonoBehaviour>();
        [Tooltip("Точка маршрута, к которой платформа движется на этом этапе.")]
        [Min(0)] public int targetWaypointIndex = 1;
        [Tooltip("Если включено, достаточно одного активного активатора; иначе нужны все.")]
        public bool requireAllActivators = true;
        [Tooltip("Зафиксировать достигнутый этап, даже если активатор выключится (например, краткое нажатие кнопки).")]
        public bool latchWhenActivated;
        [Tooltip("Снять фиксацию, если предыдущий этап перестал быть активным.")]
        public bool resetLatchWhenPreviousStageInactive = true;

        [System.NonSerialized] public IPuzzleActivator[] Gates = System.Array.Empty<IPuzzleActivator>();
        [System.NonSerialized] public bool Latched;
    }

    [Header("Движение")]
    [SerializeField] private Transform[] waypoints;
    [SerializeField] private float speed = 3f;
    [SerializeField] private bool loopMovement = true;
    [SerializeField] private float arriveDistance = 0.05f;

    [Header("Условие включения")]
    [Tooltip("Если рычагов/кнопок нет, объект стартует по этому флагу.")]
    [SerializeField] private bool startActiveWithoutActivators;
    [Tooltip("Требовать активировать ВСЕ рычаги/кнопки за время таймера.")]
    [SerializeField] private bool requireAllWithinTimer;
    [SerializeField] private float timerDuration = 5f;
    [Tooltip("Объект движется вперёд, когда активны все назначенные рычаги/кнопки; " +
             "выключение любого возвращает его к первой точке.")]
    [SerializeField] private MonoBehaviour[] activators;

    [Header("Этапы маршрута (необязательно)")]
    [Tooltip("Если этапы заданы, каждый последовательный этап открывает указанную точку и останавливает объект там. " +
             "Например: рычаг → точка 1, кнопка → точка 2 (для кнопки включите фиксацию). " +
             "Незаполненные этапы блокируют следующие; без этапов действует условие включения выше.")]
    [SerializeField] private WaypointActivationStage[] activationStages =
        System.Array.Empty<WaypointActivationStage>();
    [Tooltip("Точка, к которой объект возвращается, когда первый этап закрыт.")]
    [SerializeField, Min(0)] private int defaultTargetWaypointIndex;

    [Header("Звук движения")]
    [Tooltip("Одноразовый звук в начале движения. Пусто — без звука.")]
    [SerializeField] private string moveStartSound = "ElevatorStart";
    [Tooltip("Зацикленный звук во время движения. Пусто — без петли (двери, рычаги).")]
    [SerializeField] private string moveLoopSound = "ElevatorLoop";
    [Tooltip("Одноразовый звук в конце движения. Пусто — без звука.")]
    [SerializeField] private string moveStopSound;
    [SerializeField] private float moveStartVolume = 0.55f;
    [SerializeField] private float moveLoopVolume = 0.3f;
    [SerializeField] private float moveStopVolume = 0.45f;
    [SerializeField] private float moveLoopMaxDistance = 30f;

    public bool IsMoving { get; private set; }
    public bool TimerRunning => timerActive;
    public float TimerRemaining => timerRemaining;

    private static int movingCount;
    private bool countedMoving;

    /// <summary>True while any platform, door or lever is travelling.</summary>
    public static bool AnyMoving => movingCount > 0;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetMovingRegistry() => movingCount = 0;

    private void OnEnable()
    {
        if (IsMoving && !countedMoving)
        {
            countedMoving = true;
            movingCount++;
        }
    }

    private void OnDisable()
    {
        if (!countedMoving) return;
        countedMoving = false;
        movingCount = Mathf.Max(0, movingCount - 1);
    }

    private IPuzzleActivator[] gates = System.Array.Empty<IPuzzleActivator>();
    private IPuzzleActivator[] subscribedGates = System.Array.Empty<IPuzzleActivator>();
    private Rigidbody body;
    private int currentWaypoint;
    private bool returningToStart;
    private int returnWaypoint;

    // Staged movement follows the authored waypoint order in either direction,
    // stopping at the currently unlocked stage instead of looping automatically.
    private int stagedCurrentWaypoint;
    private int stagedSegmentFrom;
    private int stagedSegmentTo;
    private int stagedTargetWaypoint = int.MinValue;
    private bool stagedRouteInitialized;
    private bool stagedSegmentActive;
    private bool timerActive;
    private float timerRemaining;
    private bool suppressGateCallback;
    private AudioSource moveLoop;
    private GameObject moveLoopHost;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        gates = ResolveGates(activators);

        List<IPuzzleActivator> allGates = new List<IPuzzleActivator>(gates);
        HashSet<IPuzzleActivator> uniqueGates = new HashSet<IPuzzleActivator>(gates);
        if (activationStages != null)
        {
            for (int stageIndex = 0; stageIndex < activationStages.Length; stageIndex++)
            {
                WaypointActivationStage stage = activationStages[stageIndex];
                if (stage == null) continue;
                stage.Gates = ResolveGates(stage.activators);
                for (int gateIndex = 0; gateIndex < stage.Gates.Length; gateIndex++)
                {
                    IPuzzleActivator gate = stage.Gates[gateIndex];
                    if (gate != null && uniqueGates.Add(gate)) allGates.Add(gate);
                }
            }
        }

        subscribedGates = allGates.ToArray();
        for (int i = 0; i < subscribedGates.Length; i++)
            if (subscribedGates[i] != null)
                subscribedGates[i].StateChanged += OnGateStateChanged;
    }

    private void Start()
    {
        IsMoving = false;
        if (!ReplayManager.IsPlaying) Evaluate();
    }

    private void OnDestroy()
    {
        // Awake may never have run (the object was destroyed/never activated
        // before its first enable), which used to throw every scene unload.
        if (subscribedGates != null)
        {
            for (int i = 0; i < subscribedGates.Length; i++)
            {
                if (subscribedGates[i] != null)
                    subscribedGates[i].StateChanged -= OnGateStateChanged;
            }
        }
        StopTimer();
    }

    private void Update()
    {
        // During replay, recorded transform samples own the platform. Running
        // activator/timer logic here could move a platform that stayed still in
        // the recording, or pull a staged lift away from its recorded position.
        if (ReplayManager.IsPlaying) return;

        if (timerActive)
        {
            timerRemaining -= Time.deltaTime;
            if (timerRemaining <= 0f) OnTimerExpired();
        }
    }

    private void FixedUpdate()
    {
        // Platforms and the characters riding them are simulated in the same
        // fixed step. Moving in Update let a fast lift advance between physics
        // steps and lose the player standing on it.
        if (!ReplayManager.IsPlaying && IsMoving)
        {
            if (HasActivationStages) MoveStaged(Time.fixedDeltaTime);
            else Move(Time.fixedDeltaTime);
        }
    }

    private bool HasActivationStages => activationStages != null && activationStages.Length > 0;

    private bool HasAnyWaypoint()
    {
        if (waypoints == null) return false;
        for (int i = 0; i < waypoints.Length; i++)
            if (waypoints[i] != null) return true;
        return false;
    }

    private static IPuzzleActivator[] ResolveGates(MonoBehaviour[] sources)
    {
        if (sources == null || sources.Length == 0) return System.Array.Empty<IPuzzleActivator>();

        List<IPuzzleActivator> result = new List<IPuzzleActivator>(sources.Length);
        for (int i = 0; i < sources.Length; i++)
        {
            IPuzzleActivator gate = sources[i] as IPuzzleActivator;
            if (gate != null) result.Add(gate);
        }
        return result.ToArray();
    }

    private void OnGateStateChanged(bool activated)
    {
        if (suppressGateCallback || ReplayManager.IsPlaying) return;
        Evaluate();
    }

    private void Evaluate()
    {
        if (ReplayManager.IsPlaying) return;

        if (HasActivationStages)
        {
            StopTimer();
            EvaluateActivationStages();
            return;
        }

        if (gates.Length == 0)
        {
            StopTimer();
            SetMoving(startActiveWithoutActivators);
            return;
        }

        if (AllActivated())
        {
            StopTimer();
            SetMovingForward();
            return;
        }

        if (requireAllWithinTimer && AnyActivated())
        {
            if (!timerActive) StartTimer();
        }
        else
        {
            StopTimer();
        }

        ReturnToStart();
    }

    private void EvaluateActivationStages()
    {
        if (!HasAnyWaypoint())
        {
            SetMoving(false);
            return;
        }

        int targetWaypoint = ResolveWaypointIndex(defaultTargetWaypointIndex);
        bool previousStagesSatisfied = true;
        for (int i = 0; i < activationStages.Length; i++)
        {
            WaypointActivationStage stage = activationStages[i];
            if (stage == null)
            {
                previousStagesSatisfied = false;
                continue;
            }

            if (!previousStagesSatisfied)
            {
                if (stage.resetLatchWhenPreviousStageInactive) stage.Latched = false;
                continue;
            }

            bool conditionMet = StageConditionMet(stage);
            if (stage.latchWhenActivated && conditionMet) stage.Latched = true;
            bool stageSatisfied = stage.latchWhenActivated ? stage.Latched : conditionMet;
            if (!stageSatisfied)
            {
                previousStagesSatisfied = false;
                continue;
            }

            targetWaypoint = ResolveWaypointIndex(stage.targetWaypointIndex);
        }

        SetStagedTarget(targetWaypoint);
    }

    private static bool StageConditionMet(WaypointActivationStage stage)
    {
        IPuzzleActivator[] stageGates = stage.Gates;
        if (stageGates == null || stageGates.Length == 0) return false;

        if (stage.requireAllActivators)
        {
            for (int i = 0; i < stageGates.Length; i++)
                if (stageGates[i] == null || !stageGates[i].IsActivated) return false;
            return true;
        }

        for (int i = 0; i < stageGates.Length; i++)
            if (stageGates[i] != null && stageGates[i].IsActivated) return true;
        return false;
    }

    private int ResolveWaypointIndex(int requestedIndex)
    {
        if (waypoints == null || waypoints.Length == 0) return 0;
        int requested = Mathf.Clamp(requestedIndex, 0, waypoints.Length - 1);
        if (waypoints[requested] != null) return requested;

        for (int offset = 1; offset < waypoints.Length; offset++)
        {
            int lower = requested - offset;
            if (lower >= 0 && waypoints[lower] != null) return lower;
            int upper = requested + offset;
            if (upper < waypoints.Length && waypoints[upper] != null) return upper;
        }
        return requested;
    }

    private bool AllActivated()
    {
        for (int i = 0; i < gates.Length; i++)
            if (gates[i] == null || !gates[i].IsActivated) return false;
        return true;
    }

    private bool AnyActivated()
    {
        for (int i = 0; i < gates.Length; i++)
            if (gates[i] != null && gates[i].IsActivated) return true;
        return false;
    }

    private void StartTimer()
    {
        timerActive = true;
        timerRemaining = Mathf.Max(0.1f, timerDuration);
    }

    private void StopTimer()
    {
        if (!timerActive) return;
        timerActive = false;
        timerRemaining = 0f;
    }

    private void OnTimerExpired()
    {
        StopTimer();
        ReturnToStart();

        suppressGateCallback = true;
        for (int i = 0; i < gates.Length; i++)
        {
            if (gates[i] != null && gates[i].IsActivated)
                gates[i].SetActivated(false, true);
        }
        suppressGateCallback = false;
    }

    private void SetMovingForward()
    {
        // Keep the forward destination that was active when the reversal began.
        // Choosing the nearest waypoint here can send the platform back toward
        // the start once more before it resumes its normal route.
        returningToStart = false;
        SetMoving(true);
    }

    private void ReturnToStart()
    {
        if (waypoints == null || waypoints.Length == 0 || waypoints[0] == null)
        {
            returningToStart = false;
            SetMoving(false);
            return;
        }

        Vector3 start = waypoints[0].position;
        Vector3 position = CurrentPosition();
        float arriveSqr = arriveDistance * arriveDistance;
        if ((position - start).sqrMagnitude <= arriveSqr)
        {
            SetPosition(start);
            currentWaypoint = 0;
            returnWaypoint = 0;
            returningToStart = false;
            SetMoving(false);
            return;
        }

        if (!returningToStart)
        {
            if (IsMoving)
            {
                returnWaypoint = FindReturnWaypoint(position);
            }
            else
            {
                // An idle platform can be between waypoints after loading a
                // save or being retargeted. Do not travel forward to the nearest
                // (often final) point before reversing: head for the start now.
                currentWaypoint = ClosestWaypoint(position);
                bool alreadyAtWaypoint = currentWaypoint >= 0 &&
                    currentWaypoint < waypoints.Length && waypoints[currentWaypoint] != null &&
                    (position - waypoints[currentWaypoint].position).sqrMagnitude <= arriveSqr;
                returnWaypoint = alreadyAtWaypoint ? currentWaypoint : 0;
            }

            returningToStart = true;
        }

        if (!IsMoving) SetMoving(true);
    }

    private int FindReturnWaypoint(Vector3 position)
    {
        int target = Mathf.Clamp(currentWaypoint, 0, waypoints.Length - 1);
        if (waypoints[target] == null)
            target = ClosestWaypoint(position);

        if (waypoints[target] != null &&
            (position - waypoints[target].position).sqrMagnitude <= arriveDistance * arriveDistance)
            return target;

        // currentWaypoint is the forward destination, so a reversal while
        // between points must target the last waypoint behind the platform.
        return PreviousWaypoint(target);
    }

    private int PreviousWaypoint(int index)
    {
        // On a looping route, waypoint zero is the forward destination while
        // travelling from the last point back to the beginning. Reversing there
        // means heading back to the last valid point, not carrying on to zero.
        if (index == 0 && loopMovement)
        {
            for (int i = waypoints.Length - 1; i > 0; i--)
                if (waypoints[i] != null) return i;
        }

        for (int i = index - 1; i > 0; i--)
        {
            if (waypoints[i] != null) return i;
        }

        return 0;
    }

    private Vector3 CurrentPosition()
    {
        return body != null ? body.position : transform.position;
    }

    private void SetPosition(Vector3 position)
    {
        if (body != null) body.position = position;
        else transform.position = position;
    }

    private void SetMoving(bool moving)
    {
        if (IsMoving == moving) return;
        IsMoving = moving;

        if (moving && !countedMoving)
        {
            countedMoving = true;
            movingCount++;
        }
        else if (!moving && countedMoving)
        {
            countedMoving = false;
            movingCount = Mathf.Max(0, movingCount - 1);
        }

        if (!IsMoving)
        {
            StopMoveLoop();
            if (!string.IsNullOrEmpty(moveStopSound))
                GameSfx.PlayAt(transform.position, moveStopSound, moveStopVolume);
            return;
        }

        if (!string.IsNullOrEmpty(moveStartSound))
            GameSfx.PlayAt(transform.position, moveStartSound, moveStartVolume);
        StartMoveLoop();

        currentWaypoint = 0;
        if (waypoints == null || waypoints.Length == 0) return;
        currentWaypoint = ClosestWaypoint(CurrentPosition());
    }

    private void SetStagedTarget(int targetWaypoint)
    {
        if (waypoints == null || waypoints.Length == 0)
        {
            stagedRouteInitialized = false;
            stagedSegmentActive = false;
            SetMoving(false);
            return;
        }

        targetWaypoint = ResolveWaypointIndex(targetWaypoint);
        if (targetWaypoint == stagedTargetWaypoint) return;
        stagedTargetWaypoint = targetWaypoint;

        if (!stagedRouteInitialized)
        {
            stagedCurrentWaypoint = ClosestWaypoint(CurrentPosition());
            stagedRouteInitialized = true;
        }

        if (stagedSegmentActive)
        {
            int direction = System.Math.Sign(stagedSegmentTo - stagedSegmentFrom);
            int requestedDirection = System.Math.Sign(targetWaypoint - stagedSegmentFrom);
            if (requestedDirection != direction)
            {
                // Reverse along the segment the platform is currently on, then
                // continue toward the newly selected stage at the next waypoint.
                int previousFrom = stagedSegmentFrom;
                stagedSegmentFrom = stagedSegmentTo;
                stagedSegmentTo = previousFrom;
            }
            return;
        }

        stagedCurrentWaypoint = ClosestWaypoint(CurrentPosition());
        Transform currentPoint = waypoints[stagedCurrentWaypoint];
        if (stagedCurrentWaypoint == targetWaypoint && currentPoint != null &&
            (CurrentPosition() - currentPoint.position).sqrMagnitude <=
            arriveDistance * arriveDistance)
        {
            SetPosition(currentPoint.position);
            SetMoving(false);
            return;
        }

        BeginNextStagedSegment();
    }

    private void BeginNextStagedSegment()
    {
        int direction = System.Math.Sign(stagedTargetWaypoint - stagedCurrentWaypoint);
        if (direction == 0)
        {
            // A restored platform can be between waypoints even though its
            // closest waypoint is already the selected target. Finish the small
            // remaining correction instead of leaving it stranded mid-route.
            stagedSegmentFrom = stagedCurrentWaypoint;
            stagedSegmentTo = stagedCurrentWaypoint;
            stagedSegmentActive = true;
        }
        else
        {
            int next = FindNextStagedWaypoint(stagedCurrentWaypoint, direction,
                stagedTargetWaypoint);
            if (next < 0)
            {
                SetMoving(false);
                return;
            }

            stagedSegmentFrom = stagedCurrentWaypoint;
            stagedSegmentTo = next;
            stagedSegmentActive = true;
        }

        if (!IsMoving) SetMoving(true);
    }

    private int FindNextStagedWaypoint(int from, int direction, int target)
    {
        for (int index = from + direction;
             direction > 0 ? index <= target : index >= target;
             index += direction)
        {
            if (index >= 0 && index < waypoints.Length && waypoints[index] != null)
                return index;
        }
        return -1;
    }

    private void MoveStaged(float dt)
    {
        if (!stagedSegmentActive || stagedSegmentTo < 0 ||
            stagedSegmentTo >= waypoints.Length)
        {
            SetMoving(false);
            return;
        }

        Transform point = waypoints[stagedSegmentTo];
        if (point == null)
        {
            stagedCurrentWaypoint = stagedSegmentTo;
            stagedSegmentActive = false;
            BeginNextStagedSegment();
            return;
        }

        Vector3 target = point.position;
        Vector3 current = CurrentPosition();
        Vector3 next = Vector3.MoveTowards(current, target, speed * dt);
        if (body != null && body.isKinematic) body.MovePosition(next);
        else if (body != null) body.position = next;
        else transform.position = next;

        if ((next - target).sqrMagnitude > arriveDistance * arriveDistance) return;

        SetPosition(target);
        stagedCurrentWaypoint = stagedSegmentTo;
        stagedSegmentActive = false;
        if (stagedCurrentWaypoint == stagedTargetWaypoint)
        {
            SetMoving(false);
            return;
        }

        BeginNextStagedSegment();
    }

    private void StartMoveLoop()
    {
        if (string.IsNullOrEmpty(moveLoopSound)) return;

        if (moveLoop != null)
        {
            if (!moveLoop.isPlaying) moveLoop.Play();
            return;
        }

        if (moveLoopHost == null)
        {
            moveLoopHost = new GameObject("GameSfxLoop_Platform");
            moveLoopHost.transform.SetParent(transform, false);
        }
        moveLoop = GameSfx.AttachLoop(moveLoopHost, moveLoopSound,
            moveLoopVolume, 1f, moveLoopMaxDistance);
    }

    private void StopMoveLoop()
    {
        if (moveLoop != null && moveLoop.isPlaying) moveLoop.Stop();
    }

    private int ClosestWaypoint(Vector3 from)
    {
        int best = 0;
        float bestSqr = float.MaxValue;
        for (int i = 0; i < waypoints.Length; i++)
        {
            if (waypoints[i] == null) continue;
            float sqr = (waypoints[i].position - from).sqrMagnitude;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best = i;
            }
        }
        return best;
    }

    /// <summary>
    /// Moves the platform to a saved point without playing movement sounds, and
    /// retargets the next waypoint from there. Used when a save is applied.
    /// </summary>
    public void RestorePosition(Vector3 position)
    {
        if (body == null) body = GetComponent<Rigidbody>();

        if (body != null) body.position = position;
        else transform.position = position;

        if (waypoints != null && waypoints.Length > 0)
        {
            currentWaypoint = ClosestWaypoint(position);
            if (returningToStart) returnWaypoint = currentWaypoint;
        }
    }

    private void MoveBackToStart(float dt)
    {
        if (returnWaypoint < 0 || returnWaypoint >= waypoints.Length)
        {
            returningToStart = false;
            SetMoving(false);
            return;
        }

        Transform point = waypoints[returnWaypoint];
        if (point == null)
        {
            if (returnWaypoint == 0)
            {
                returningToStart = false;
                SetMoving(false);
                return;
            }
            returnWaypoint = PreviousWaypoint(returnWaypoint);
            return;
        }

        Vector3 target = point.position;
        Vector3 current = CurrentPosition();
        Vector3 next = Vector3.MoveTowards(current, target, speed * dt);

        if (body != null && body.isKinematic) body.MovePosition(next);
        else if (body != null) body.position = next;
        else transform.position = next;

        if ((next - target).sqrMagnitude > arriveDistance * arriveDistance) return;

        if (returnWaypoint == 0)
        {
            SetPosition(target);
            currentWaypoint = 0;
            returningToStart = false;
            SetMoving(false);
            return;
        }

        returnWaypoint = PreviousWaypoint(returnWaypoint);
    }

    private void Move(float dt)
    {
        if (waypoints == null || waypoints.Length == 0) return;
        if (returningToStart)
        {
            MoveBackToStart(dt);
            return;
        }
        if (currentWaypoint < 0 || currentWaypoint >= waypoints.Length) return;

        Transform point = waypoints[currentWaypoint];
        if (point == null) return;

        Vector3 target = point.position;
        Vector3 current = body != null ? body.position : transform.position;
        Vector3 next = Vector3.MoveTowards(current, target, speed * dt);

        if (body != null && body.isKinematic) body.MovePosition(next);
        else if (body != null) body.position = next;
        else transform.position = next;

        if ((next - target).sqrMagnitude > arriveDistance * arriveDistance) return;

        currentWaypoint++;
        if (currentWaypoint < waypoints.Length) return;

        if (loopMovement) currentWaypoint = 0;
        else
        {
            currentWaypoint = waypoints.Length - 1;
            SetMoving(false);
        }
    }
}
