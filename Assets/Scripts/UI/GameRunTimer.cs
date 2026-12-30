using UnityEngine;

/// <summary>
/// Elapsed gameplay time for the current playthrough. The clock is session
/// state, not scene state: loading Death or another gameplay scene must not
/// reset it, and touching the ending trigger freezes it immediately.
/// </summary>
public static class GameRunTimer
{
    private static bool started;
    private static bool stopped;
    private static float elapsed;

    public static bool IsStarted => started;
    public static bool IsRunning => started && !stopped;
    public static float Elapsed => elapsed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        ResetSession();
    }

    /// <summary>Clears the clock when a new playthrough is launched.</summary>
    public static void ResetSession()
    {
        started = false;
        stopped = false;
        elapsed = 0f;
    }

    /// <summary>Starts once, at the authored stasis crystal's first break.</summary>
    public static void Start()
    {
        // A stopped run must not be restarted by a later crystal in the same
        // session. A new playthrough calls ResetSession explicitly.
        if (started || stopped) return;
        started = true;
    }

    /// <summary>Stops at the ending trigger, before its fade/coroutine begins.</summary>
    public static void Stop()
    {
        if (!started || stopped) return;
        stopped = true;
    }

    /// <summary>
    /// Advances with scaled gameplay time, so pause, photo mode and a frozen
    /// parry do not add time to the run. The overlay calls this during gameplay
    /// scenes only, including while its canvas is hidden.
    /// </summary>
    public static void Tick()
    {
        if (!IsRunning) return;
        elapsed += Mathf.Max(0f, Time.deltaTime);
    }

    /// <summary>Formats seconds as mm:ss, or hh:mm:ss for longer runs.</summary>
    public static string FormatElapsed(float seconds)
    {
        if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0f)
            seconds = 0f;

        int totalSeconds = Mathf.FloorToInt(seconds);
        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds / 60) % 60;
        int secs = totalSeconds % 60;
        return hours > 0
            ? $"{hours:00}:{minutes:00}:{secs:00}"
            : $"{minutes:00}:{secs:00}";
    }
}
