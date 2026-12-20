using System;
using System.Reflection;
using UnityEngine;

/// <summary>
/// Финал прототипа уровня. Проверяет, что все нужные рычаги/кнопки были
/// активированы хотя бы один раз, и только после этого разрешает завершение.
/// При входе игрока в триггер очищает консоль и пишет одно финальное сообщение.
/// </summary>
public class LevelCompletion : MonoBehaviour
{
    [Header("Условие завершения")]
    [Tooltip("Рычаги и кнопки, которые должны быть активированы за прохождение.")]
    [SerializeField] private MonoBehaviour[] requiredActivators;

    [Header("Сообщение")]
    [SerializeField] private string completionMessage =
        "[PrototypeLvl] Уровень пройден: игрок посетил все зоны и активировал все головоломки.";
    [SerializeField] private bool clearConsole = true;
    [Tooltip("После финального сообщения остальные логи игры больше не выводятся.")]
    [SerializeField] private bool suppressOtherLogs = true;

    public bool IsCompleted { get; private set; }

    private IPuzzleActivator[] gates;
    private bool[] completed;
    private Collider trigger;
    private static bool loggerCaptured;
    private static bool previousLogEnabled;

    private void Awake()
    {
        trigger = GetComponent<Collider>();
        gates = ResolveGates();
        completed = new bool[gates.Length];
        IsCompleted = false;

        for (int i = 0; i < gates.Length; i++)
            gates[i].StateChanged += OnActivatorChanged;
    }

    private void OnDestroy()
    {
        for (int i = 0; i < gates.Length; i++)
        {
            if (gates[i] != null) gates[i].StateChanged -= OnActivatorChanged;
        }
        if (loggerCaptured)
        {
            Debug.unityLogger.logEnabled = previousLogEnabled;
            loggerCaptured = false;
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (IsCompleted) return;
        if (other == null || other.GetComponentInParent<CharacterBody>() == null) return;
        if (!AllCompleted()) return;

        IsCompleted = true;
        if (clearConsole) ClearConsole();
        Debug.Log(completionMessage);

        if (suppressOtherLogs)
        {
            if (!loggerCaptured)
            {
                previousLogEnabled = Debug.unityLogger.logEnabled;
                loggerCaptured = true;
            }
            Debug.unityLogger.logEnabled = false;
        }

        if (trigger != null) trigger.enabled = false;
        enabled = false;
    }

    private IPuzzleActivator[] ResolveGates()
    {
        if (requiredActivators == null || requiredActivators.Length == 0)
            return new IPuzzleActivator[0];

        var result = new IPuzzleActivator[requiredActivators.Length];
        int count = 0;
        for (int i = 0; i < requiredActivators.Length; i++)
        {
            IPuzzleActivator gate = requiredActivators[i] as IPuzzleActivator;
            if (gate != null) result[count++] = gate;
        }
        Array.Resize(ref result, count);
        return result;
    }

    private void OnActivatorChanged(bool activated)
    {
        if (!activated) return;
        for (int i = 0; i < gates.Length; i++)
        {
            if (gates[i] == null) continue;
            if (object.ReferenceEquals(gates[i], null)) continue;
            // Event doesn't tell which gate fired, so latch every currently active one.
            if (gates[i].IsActivated) completed[i] = true;
        }
    }

    private bool AllCompleted()
    {
        for (int i = 0; i < gates.Length; i++)
        {
            if (gates[i] != null && gates[i].IsActivated) completed[i] = true;
        }

        for (int i = 0; i < completed.Length; i++)
        {
            if (!completed[i]) return false;
        }
        return true;
    }

    private static void ClearConsole()
    {
#if UNITY_EDITOR
        Type logEntries = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.LogEntries");
        MethodInfo clear = logEntries != null
            ? logEntries.GetMethod("Clear", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            : null;
        if (clear != null) clear.Invoke(null, null);
#endif
    }
}
