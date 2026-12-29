using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The hand-off from gameplay death to the death scene. The last cause is
/// written to the save, a white flash covers the frame, and then the "Death"
/// scene loads. Only one transition can be in flight.
/// </summary>
public static class DeathFlow
{
    public const string DeathScene = "Death";
    public const string MenuScene = "Menu";
    public const string FallbackScene = "Prototype";

    public static bool Busy;

    /// <summary>
    /// True while the run is in the death walk. If the player leaves the death
    /// screen for the main menu, pressing Play must return to the beginning of
    /// the death screen instead of dropping back into the gameplay scene.
    /// </summary>
    public static bool DeathScenePending;

    private static DeathFlowRunner runner;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Busy = false;
        DeathScenePending = false;
        runner = null;
    }

    public static bool InDeathScene =>
        SceneManager.GetActiveScene().name == DeathScene;

    public static void Begin(string cause)
    {
        if (Busy || InDeathScene) return;
        Busy = true;
        DeathScenePending = true;
        // Currency is lost as soon as death starts, before the death scene or
        // any respawn transition can run.
        LoveShardCurrency.Set(0);
        SaveSystem.SetPendingDeathScene(true);

        DeathLog.Record(cause);
        ScreenEffects.FlashWhite(0.10f, 0.16f, 0.45f);
        EnsureRunner().StartCoroutine(TransitionRoutine());
    }

    /// <summary>Returns to the respawn stored by the last save point.</summary>
    public static void ReturnToLastSave(float fade = 0.9f)
    {
        // Reaching the light resolves the death: the next Play starts gameplay.
        DeathScenePending = false;
        SaveSystem.SetPendingDeathScene(false);
        SaveSystem.RespawnedAfterDeath = true;

        SaveData data = SaveSystem.Current;
        string scene = data != null ? data.respawnScene : string.Empty;
        if (string.IsNullOrEmpty(scene)) scene = FallbackScene;
        if (scene == DeathScene) scene = FallbackScene;

        GameFlow.InputBlocked = true;
        SceneFade.LoadScene(scene, fade);
    }

    public static void ReturnToMenu(float fade = 1.1f)
    {
        // The death is unresolved: the menu must lead back into the death walk.
        DeathScenePending = true;
        SaveSystem.SetPendingDeathScene(true);
        GameFlow.InputBlocked = true;
        SceneFade.LoadScene(MenuScene, fade);
    }

    private static DeathFlowRunner EnsureRunner()
    {
        if (runner != null) return runner;

        GameObject host = new GameObject("[DeathFlow]");
        Object.DontDestroyOnLoad(host);
        runner = host.AddComponent<DeathFlowRunner>();
        return runner;
    }

    private static IEnumerator TransitionRoutine()
    {
        // Let the flash reach full white before the scene starts loading.
        yield return new WaitForSecondsRealtime(0.24f);
        GameFlow.InputBlocked = true;
        SceneFade.LoadScene(DeathScene, 0.55f);
        // Do not clear the lock on a timer here. A slow async load can outlive
        // 1.2 seconds. SceneFade keeps GameFlow.InputBlocked true through the
        // reveal; the new scene then owns the caller's subsequent input state.
    }
}

internal sealed class DeathFlowRunner : MonoBehaviour
{
}
