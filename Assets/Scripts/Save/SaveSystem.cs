using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>State of one of the three save slots shown on the Saves screen.</summary>
public enum SaveSlotStatus
{
    /// <summary>No file yet: the slot creates a brand new playthrough.</summary>
    Empty,
    /// <summary>A valid save that has been created/launched at least once.</summary>
    Launched,
    /// <summary>The playthrough reached the ending. Shown but cannot be launched.</summary>
    Completed,
    /// <summary>The file exists but cannot be read: shown in red, can only be deleted.</summary>
    Broken
}

public sealed class SaveSlotInfo
{
    public int Index;
    public SaveSlotStatus Status;
    public SaveData Data;

    public bool CanLaunch => Status == SaveSlotStatus.Launched;
}

/// <summary>
    /// Progress written by a save point: respawn position and inventory.
/// Plain serializable fields only, so Unity's JsonUtility can round-trip it.
/// </summary>
[Serializable]
public class SaveData
{
    public int version = 1;
    public string createdAtUtc = "";
    public string lastLoadedUtc = "";
    public bool hasRespawn;
    public Vector3 respawnPosition;
    public float respawnFacing = 1f;
    /// <summary>Scene the respawn point belongs to (death returns here).</summary>
    public string respawnScene = "";
    public string[] ownedWeapons = Array.Empty<string>();
    public string quickSlot0 = "";
    public string quickSlot1 = "";
    public string quickSlot2 = "";
    public string equippedWeapon = "";
    public int activeQuickSlot;

    /// <summary>Cartographer goods and the last map waypoint.</summary>
    public bool mapOwned;
    public bool locatorOwned;
    public bool beaconOwned;
    public bool hasMapWaypoint;
    public Vector2 mapWaypoint;

    /// <summary>Player HP split between Blu and Rose at the moment of saving.</summary>
    public bool hasPlayerState;
    public int bluHp;
    public int roseHp;
    /// <summary>True when the party saved while merged into Love.</summary>
    public bool merged = true;

    /// <summary>
    /// The player has walked past the intro trigger (left the stasis pool).
    /// Once any slot has this flag the main menu keeps the Chapter One
    /// background forever.
    /// </summary>
    public bool introCompleted;

    /// <summary>
    /// The player touched the end trigger and finished this playthrough.
    /// A completed save is listed but can never be launched again.
    /// </summary>
    public bool completed;

    /// <summary>Death-screen data: last cause, zone and the run's death history.</summary>
    public string lastDeathCause = "";
    public string lastDeathZone = "";
    public bool pendingDeathScene;
    public string lastZone = "";
    public string[] deathCauses = Array.Empty<string>();

    /// <summary>Killed mobs, collected pickups and other deactivated objects.</summary>
    public SceneObjectState[] sceneObjects = Array.Empty<SceneObjectState>();
    /// <summary>Mob positions, active state and HP at the moment saving began.</summary>
    public MobState[] mobs = Array.Empty<MobState>();
    /// <summary>Levers the player has thrown.</summary>
    public LeverState[] levers = Array.Empty<LeverState>();
    /// <summary>Platform positions at the moment of saving.</summary>
    public PlatformState[] platforms = Array.Empty<PlatformState>();
    /// <summary>Bridge collision, visuals and cutscene consumption at save time.</summary>
    public BridgeState[] bridges = Array.Empty<BridgeState>();

    public string LastLoadedIso => string.IsNullOrEmpty(lastLoadedUtc) ? createdAtUtc : lastLoadedUtc;
}

/// <summary>
/// Three JSON save slots under <see cref="Application.persistentDataPath"/>.
/// The active slot survives scene loads statically; the Prototype scene applies
/// it on start (<see cref="SaveGameLoader"/>).
///
/// Slot rules:
///  - Empty: no file (click creates a new save and launches the game),
///  - Launched: a readable file that has been launched at least once,
///  - Broken: the file is damaged and can only be deleted.
/// </summary>
public static class SaveSystem
{
    public const int SlotCount = 3;
    private const int CurrentVersion = 1;

    private static SaveData current;
    private static int activeSlot = -1;
    private static WeaponDefinition[] weaponCatalog;
    private static bool worldCaptured;
    public static bool RespawnedAfterDeath;

    /// <summary>Save loaded for the current playthrough, or null.</summary>
    public static SaveData Current => current;

    /// <summary>Slot index of the current playthrough, or -1.</summary>
    public static int ActiveSlot => activeSlot;

    public static bool HasActiveSave => current != null && activeSlot >= 0;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        // Domain reload is disabled in this project, so statics persist between
        // play sessions unless they are cleared on subsystem registration.
        current = null;
        activeSlot = -1;
        weaponCatalog = null;
        worldCaptured = false;
        RespawnedAfterDeath = false;
    }

    public static string SlotPath(int index)
    {
        return Path.Combine(Application.persistentDataPath, "saves", "save" + (index + 1) + ".json");
    }

    public static string SlotName(int index)
    {
        return "Save " + (index + 1);
    }

    // ---------------------------------------------------------------- reading

    public static SaveSlotInfo Inspect(int index)
    {
        SaveSlotInfo info = new SaveSlotInfo { Index = index, Status = SaveSlotStatus.Empty };
        string path = SlotPath(index);
        if (!File.Exists(path)) return info;

        try
        {
            string json = File.ReadAllText(path);
            SaveData data = JsonUtility.FromJson<SaveData>(json);
            if (!IsValid(data)) throw new InvalidDataException("Unsupported save data");
            info.Data = data;
            info.Status = data.completed ? SaveSlotStatus.Completed : SaveSlotStatus.Launched;
        }
        catch (Exception)
        {
            info.Data = null;
            info.Status = SaveSlotStatus.Broken;
        }
        return info;
    }

    private static bool IsValid(SaveData data)
    {
        if (data == null) return false;
        if (data.version <= 0 || data.version > CurrentVersion) return false;
        // A valid save always records when it was created.
        return !string.IsNullOrEmpty(data.createdAtUtc);
    }

    // --------------------------------------------------------------- lifetime

    /// <summary>Creates a fresh save in an empty slot and makes it current.</summary>
    public static bool CreateNew(int index)
    {
        if (index < 0 || index >= SlotCount) return false;

        SaveData data = new SaveData
        {
            version = CurrentVersion,
            createdAtUtc = DateTime.UtcNow.ToString("o"),
            lastLoadedUtc = DateTime.UtcNow.ToString("o"),
            hasRespawn = false,
            respawnFacing = 1f,
            ownedWeapons = Array.Empty<string>(),
            quickSlot0 = "",
            quickSlot1 = "",
            quickSlot2 = "",
            activeQuickSlot = 0
        };

        if (!Write(index, data)) return false;
        current = data;
        activeSlot = index;
        worldCaptured = false;
        GameRunTimer.ResetSession();
        return true;
    }

    /// <summary>Loads an existing slot and refreshes its launch timestamp.</summary>
    public static bool Load(int index)
    {
        if (index < 0 || index >= SlotCount) return false;

        SaveSlotInfo info = Inspect(index);
        if (info.Status != SaveSlotStatus.Launched || info.Data == null) return false;

        info.Data.lastLoadedUtc = DateTime.UtcNow.ToString("o");
        Write(index, info.Data);
        current = info.Data;
        activeSlot = index;
        worldCaptured = false;
        GameRunTimer.ResetSession();
        return true;
    }

    /// <summary>
    /// True when at least one readable save records the end of the intro. The
    /// menu only needs this fact, so slots are inspected without loading them.
    /// </summary>
    public static bool AnySlotIntroCompleted()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            SaveSlotInfo info = Inspect(i);
            if (info.Data == null) continue;
            if (info.Data.introCompleted) return true;
        }
        return false;
    }

    /// <summary>
    /// True when at least one readable save has finished the game. The menu
    /// then shows the completed-run backdrop.
    /// </summary>
    public static bool AnySlotCompleted()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            SaveSlotInfo info = Inspect(i);
            if (info.Data == null) continue;
            if (info.Data.completed) return true;
        }
        return false;
    }

    /// <summary>
    /// Marks the intro as passed in the active save and writes it immediately.
    /// Called by <see cref="IntroProgressTrigger"/> when the party first walks
    /// out of the stasis pool.
    /// </summary>
    public static bool MarkIntroCompleted()
    {
        if (!HasActiveSave) return false;
        if (current.introCompleted) return true;

        current.introCompleted = true;
        bool ok = Write(activeSlot, current);
        if (ok) Debug.Log("[SaveSystem] Intro completed in slot " + (activeSlot + 1));
        return ok;
    }

    /// <summary>
    /// Flags the active save as completed and writes it immediately. Called by
    /// the EndTrigger when the player reaches the ending. A completed save is
    /// listed in the menu but can no longer be loaded.
    /// </summary>
    public static bool MarkCompleted()
    {
        if (!HasActiveSave) return false;
        if (current.completed) return true;

        current.completed = true;
        bool ok = Write(activeSlot, current);
        if (ok) Debug.Log("[SaveSystem] Run completed in slot " + (activeSlot + 1));
        return ok;
    }

    /// <summary>Deletes a slot file (used by corrupted saves).</summary>
    public static bool Delete(int index)
    {
        string path = SlotPath(index);
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[SaveSystem] Could not delete " + path + ": " + exception.Message);
            return false;
        }

        if (activeSlot == index)
        {
            activeSlot = -1;
            current = null;
        }
        return true;
    }

    /// <summary>
    /// Snapshots the moving/functional world the instant the save interaction
    /// starts: mob positions, their HP, platforms, levers, pickups and the
    /// party's own HP/merge state. <see cref="SaveProgress"/> later writes the
    /// respawn point and inventory without overwriting this snapshot.
    /// </summary>
    public static void CaptureWorldSnapshot()
    {
        if (!HasActiveSave) return;

        MergeController merge = MergeController.Instance;
        UnityEngine.SceneManagement.Scene scene = merge != null
            ? merge.gameObject.scene
            : UnityEngine.SceneManagement.SceneManager.GetActiveScene();

        SceneStateSave.Capture(scene, current);

        PlayerHealth health = UnityEngine.Object.FindAnyObjectByType<PlayerHealth>();
        if (health != null)
        {
            current.hasPlayerState = true;
            current.bluHp = health.BluHp;
            current.roseHp = health.RoseHp;
        }

        current.merged = merge == null || merge.IsMerged;
        worldCaptured = true;
    }

    /// <summary>
    /// Writes the current progress into the active slot. Called by the save
    /// point trigger after the splash, and on demand by gameplay.
    /// </summary>
    public static bool SaveProgress(Vector3 respawnPosition, float facing)
    {
        if (!HasActiveSave) return false;

        // A save made without an explicit capture still stores the world as it
        // is right now, never an empty snapshot.
        if (!worldCaptured) CaptureWorldSnapshot();

        MergeController merge = MergeController.Instance;
        PlayerInventory inventory = UnityEngine.Object.FindAnyObjectByType<PlayerInventory>();

        current.hasRespawn = true;
        current.respawnPosition = respawnPosition;
        current.respawnFacing = facing >= 0f ? 1f : -1f;
        current.respawnScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (string.IsNullOrEmpty(current.lastZone))
            current.lastZone = DeathLog.LastZone;
        current.ownedWeapons = CaptureWeapons(inventory, out string slot0, out string slot1,
            out string slot2, out int active);
        current.quickSlot0 = slot0;
        current.quickSlot1 = slot1;
        current.quickSlot2 = slot2;
        current.activeQuickSlot = active;
        current.equippedWeapon = inventory != null && inventory.EquippedWeapon != null
            ? inventory.EquippedWeapon.kind.ToString() : "";

        PlayerMap.GetOwnership(out bool mapOwned, out bool locatorOwned, out bool beaconOwned,
            out bool hasWaypoint, out Vector2 waypoint);
        current.mapOwned = mapOwned;
        current.locatorOwned = locatorOwned;
        current.beaconOwned = beaconOwned;
        current.hasMapWaypoint = hasWaypoint;
        current.mapWaypoint = waypoint;

        bool ok = Write(activeSlot, current);
        worldCaptured = false;
        if (ok) Debug.Log("[SaveSystem] Progress saved to slot " + (activeSlot + 1));
        return ok;
    }

    /// <summary>
    /// Writes the active slot after a non-save-point change (the death log).
    /// </summary>
    public static bool WriteActive()
    {
        if (!HasActiveSave) return false;
        return Write(activeSlot, current);
    }

    public static void SetPendingDeathScene(bool pending)
    {
        if (!HasActiveSave) return;
        current.pendingDeathScene = pending;
        Write(activeSlot, current);
    }

    private static string[] CaptureWeapons(PlayerInventory inventory, out string slot0,
        out string slot1, out string slot2, out int active)
    {
        slot0 = "";
        slot1 = "";
        slot2 = "";
        active = 0;
        if (inventory == null) return Array.Empty<string>();

        IReadOnlyList<WeaponDefinition> owned = inventory.OwnedWeapons;
        List<string> kinds = new List<string>(owned.Count);
        for (int i = 0; i < owned.Count; i++)
        {
            if (owned[i] == null) continue;
            string kind = owned[i].kind.ToString();
            if (!kinds.Contains(kind)) kinds.Add(kind);
        }

        WeaponDefinition quick0 = inventory.QuickSlotWeapon(0);
        WeaponDefinition quick1 = inventory.QuickSlotWeapon(1);
        WeaponDefinition quick2 = inventory.QuickSlotWeapon(2);
        slot0 = quick0 != null ? quick0.kind.ToString() : "";
        slot1 = quick1 != null ? quick1.kind.ToString() : "";
        slot2 = quick2 != null ? quick2.kind.ToString() : "";
        active = inventory.ActiveQuickSlot;
        return kinds.ToArray();
    }

    /// <summary>Applies the loaded save to the newly started scene.</summary>
    public static void ApplyToScene()
    {
        if (!HasActiveSave) return;

        MergeController merge = MergeController.Instance;
        if (merge == null) return;

        // Restore the world before the party: dead mobs, thrown levers and
        // partially travelled platforms must already match the save when the
        // first gameplay frame runs.
        SceneStateSave.Apply(merge.gameObject.scene, current);
        worldCaptured = false;

        // The party's merge state and HP belong to the same snapshot. Restore
        // the shape first so the respawn teleport moves the right bodies.
        if (current.hasPlayerState)
        {
            merge.RestoreMergedState(current.merged);

            PlayerHealth health = UnityEngine.Object.FindAnyObjectByType<PlayerHealth>();
            if (health != null) health.RestoreState(current.bluHp, current.roseHp);
        }

        if (RespawnedAfterDeath)
        {
            PlayerHealth deathHealth = UnityEngine.Object.FindAnyObjectByType<PlayerHealth>();
            if (deathHealth != null) deathHealth.RestoreState(1, 1);
            RespawnedAfterDeath = false;
        }

        // Wallet is session progress and deliberately does not come from disk.
        // A death respawn costs one life from each half, while a normal launch
        // restores the saved health snapshot unchanged.

        PlayerInventory inventory = UnityEngine.Object.FindAnyObjectByType<PlayerInventory>();
        if (inventory != null)
        {
            WeaponDefinition slot0 = ResolveWeapon(current.quickSlot0);
            WeaponDefinition slot1 = ResolveWeapon(current.quickSlot1);
            WeaponDefinition slot2 = ResolveWeapon(current.quickSlot2);

            List<WeaponDefinition> owned = new List<WeaponDefinition>();
            if (current.ownedWeapons != null)
            {
                for (int i = 0; i < current.ownedWeapons.Length; i++)
                {
                    WeaponDefinition weapon = ResolveWeapon(current.ownedWeapons[i]);
                    if (weapon != null && !owned.Contains(weapon)) owned.Add(weapon);
                }
            }
            if (owned.Count == 0)
            {
                // A save created from the menu has no snapshot yet: keep the
                // starting loadout and only remember where to appear.
                owned.AddRange(inventory.OwnedWeapons);
                if (slot0 == null) slot0 = inventory.QuickSlotWeapon(0);
                if (slot1 == null) slot1 = inventory.QuickSlotWeapon(1);
                if (slot2 == null) slot2 = inventory.QuickSlotWeapon(2);
            }

            inventory.RestoreContent(owned, slot0, slot1, slot2, current.activeQuickSlot);
            WeaponDefinition equipped = ResolveWeapon(current.equippedWeapon);
            if (equipped != null)
            {
                inventory.SelectWeapon(equipped);
            }
        }

        PlayerMap map = UnityEngine.Object.FindAnyObjectByType<PlayerMap>();
        if (map != null)
        {
            map.RestoreOwnership(current.mapOwned, current.locatorOwned, current.beaconOwned,
                current.hasMapWaypoint, current.mapWaypoint);
        }

        if (current.hasRespawn)
            TeleportParty(merge, current.respawnPosition, current.respawnFacing);
        else
            ApplyStartTrigger(merge);
    }

    /// <summary>A brand new save starts at the trigger marked "Start save".</summary>
    private static void ApplyStartTrigger(MergeController merge)
    {
        SavePointTrigger[] triggers = UnityEngine.Object.FindObjectsByType<SavePointTrigger>(
            FindObjectsInactive.Exclude);

        for (int i = 0; i < triggers.Length; i++)
        {
            if (triggers[i] == null || !triggers[i].StartSave) continue;

            Vector3 point = triggers[i].RespawnPosition;
            TeleportParty(merge, point, triggers[i].Facing);
            return;
        }
    }

    private static void TeleportParty(MergeController merge, Vector3 position, float facing)
    {
        if (merge == null) return;

        CharacterBody love = merge.Love;
        if (love != null)
        {
            love.Teleport(position);
            love.FacingDirection = facing >= 0f ? 1f : -1f;
            love.ApplyFacing();
        }

        if (!merge.IsMerged)
        {
            if (merge.Blu != null) merge.Blu.Teleport(position + new Vector3(-0.2f, 0f, 0f));
            if (merge.Rose != null) merge.Rose.Teleport(position + new Vector3(0.2f, 0f, 0f));
        }
    }

    // ----------------------------------------------------------------- writes

    private static bool Write(int index, SaveData data)
    {
        try
        {
            string path = SlotPath(index);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonUtility.ToJson(data, true));
            return true;
        }
        catch (Exception exception)
        {
            Debug.LogError("[SaveSystem] Could not write slot " + (index + 1) + ": " + exception.Message);
            return false;
        }
    }

    // --------------------------------------------------------------- weapons

    private static WeaponDefinition ResolveWeapon(string kindName)
    {
        if (string.IsNullOrEmpty(kindName)) return null;
        if (!Enum.TryParse(kindName, out WeaponKind kind)) return null;

        WeaponDefinition[] catalog = WeaponCatalog;
        for (int i = 0; i < catalog.Length; i++)
        {
            if (catalog[i] != null && catalog[i].kind == kind) return catalog[i];
        }
        return null;
    }

    private static WeaponDefinition[] WeaponCatalog
    {
        get
        {
            if (weaponCatalog != null) return weaponCatalog;
            weaponCatalog = Resources.LoadAll<WeaponDefinition>("Weapons");
            if (weaponCatalog == null) weaponCatalog = Array.Empty<WeaponDefinition>();
            return weaponCatalog;
        }
    }
}
