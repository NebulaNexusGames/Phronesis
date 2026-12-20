using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Why the party died and the paintings shown on the death screen. The six
/// causes match the authored painting prefabs exactly. The current run's history
/// lives in the active save, so the gallery survives a restart.
/// </summary>
public static class DeathLog
{
    public const string Crash = "Crash";
    public const string CrystalRoller = "CrystalRoller";
    public const string CrystalFrog = "CrystalFrog";
    public const string CrystalFrogMother = "CrystalFrogMother";
    public const string Falling = "Falling";
    public const string MechaLove = "MechaLove";

    private const int MaxHistory = 32;

    private static readonly List<string> history = new List<string>();
    private static string lastCause = Crash;
    private static string pendingCause = Crash;
    private static string currentZone = string.Empty;
    private static int loadedSlot = int.MinValue;
    private static SaveData loadedData;

    public static string LastCause => string.IsNullOrEmpty(lastCause) ? Crash : lastCause;
    public static string PendingCause => string.IsNullOrEmpty(pendingCause) ? Crash : pendingCause;
    public static string LastZone => currentZone;

    /// <summary>Cause of the damage that is about to land on the party.</summary>
    public static void SetPendingCause(string cause)
    {
        if (!string.IsNullOrEmpty(cause)) pendingCause = cause;
    }

    public static IReadOnlyList<string> History
    {
        get
        {
            EnsureLoaded();
            return history;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        history.Clear();
        lastCause = Crash;
        pendingCause = Crash;
        currentZone = string.Empty;
        loadedSlot = int.MinValue;
        loadedData = null;
    }

    /// <summary>Called by the zone banner whenever the player enters a named area.</summary>
    public static void NoteZone(string zone)
    {
        EnsureLoaded();
        if (!string.IsNullOrEmpty(zone)) currentZone = zone;
    }

    /// <summary>Reads the history of the active save once per session.</summary>
    public static void EnsureLoaded()
    {
        SaveData data = SaveSystem.Current;
        int slot = SaveSystem.ActiveSlot;
        if (loadedSlot == slot && loadedData == data) return;

        // Static state survives scene changes, so selecting another slot must
        // replace the in-memory gallery instead of appending to the prior run.
        history.Clear();
        lastCause = Crash;
        pendingCause = Crash;
        currentZone = string.Empty;
        loadedSlot = slot;
        loadedData = data;
        if (data == null) return;

        if (!string.IsNullOrEmpty(data.lastDeathCause)) lastCause = data.lastDeathCause;
        if (!string.IsNullOrEmpty(data.lastDeathZone)) currentZone = data.lastDeathZone;
        if (data.deathCauses == null) return;

        for (int i = 0; i < data.deathCauses.Length; i++)
        {
            string cause = data.deathCauses[i];
            if (!string.IsNullOrEmpty(cause)) history.Add(cause);
        }
    }

    /// <summary>Records a death and writes the history into the active save.</summary>
    public static void Record(string cause)
    {
        if (string.IsNullOrEmpty(cause)) cause = Crash;
        EnsureLoaded();

        lastCause = cause;
        pendingCause = cause;
        history.Add(cause);
        if (history.Count > MaxHistory)
            history.RemoveRange(0, history.Count - MaxHistory);

        SaveData data = SaveSystem.Current;
        if (data == null) return;

        data.lastDeathCause = cause;
        data.lastDeathZone = currentZone;
        if (!string.IsNullOrEmpty(currentZone)) data.lastZone = currentZone;
        data.deathCauses = history.ToArray();
        SaveSystem.WriteActive();
    }

    /// <summary>Resources path (without extension) of the painting for a cause.</summary>
    public static string PaintingNameFor(string cause)
    {
        switch (cause)
        {
            case CrystalRoller: return "CrystalRollerDeathPainting";
            case CrystalFrog: return "CrystalFrogDeathPainting";
            case CrystalFrogMother: return "CrystalFrogMotherDeathPainting";
            case Falling: return "FallingDeathPainting";
            case MechaLove: return "MechaLoveDeathPainting";
            case Crash:
            default: return "CrashDeathPainting";
        }
    }

    /// <summary>Localised human-readable cause for the death card.</summary>
    public static string CauseLabel(string cause)
    {
        switch (cause)
        {
            case CrystalRoller: return Localization.T("Кристаллический роллер");
            case CrystalFrog: return Localization.T("Кристаллическая жаба");
            case CrystalFrogMother: return Localization.T("Мать кристаллических жаб");
            case Falling: return Localization.T("Падение в бездну");
            case MechaLove: return Localization.T("Меха-Лав");
            case Crash:
            default: return Localization.T("Смертельный удар");
        }
    }
}
