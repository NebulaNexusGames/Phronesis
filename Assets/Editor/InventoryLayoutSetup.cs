#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Rebuilds the inventory panel as 25 item cells on the left and three larger
/// quick-access slots on the right. Existing cell/quick-slot visuals are cloned,
/// so fonts, materials and the 3D preview plumbing stay untouched.
/// </summary>
internal static class InventoryLayoutSetup
{
    private const string ScenePath = "Assets/Scenes/GameTestScene.unity";
    private const int CellCount = 25;
    private const int QuickSlotCount = 3;

    private static readonly Vector2 CellSize = new Vector2(136f, 136f);
    private static readonly Vector2 QuickSize = new Vector2(210f, 210f);

    public static void Build()
    {
        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        BuildInScene(scene);
    }

    /// <summary>Runs in an already-open editor without switching scenes.</summary>
    public static void BuildActive()
    {
        Scene scene = EditorSceneManager.GetActiveScene();
        if (scene.path != ScenePath)
        {
            Debug.LogWarning("[InventoryLayoutSetup] Active scene is " + scene.path +
                             "; expected " + ScenePath + ". Nothing changed.");
            return;
        }
        BuildInScene(scene);
    }

    private static void BuildInScene(Scene scene)
    {
        PlayerInventory inventory = UnityEngine.Object.FindAnyObjectByType<PlayerInventory>();
        if (inventory == null) throw new InvalidOperationException("PlayerInventory not found in scene.");

        GameObject sectionObject = FindSceneObject("WeaponsSection", scene);
        if (sectionObject == null) throw new InvalidOperationException("WeaponsSection not found.");
        Transform section = sectionObject.transform;

        GameObject panelObject = FindSceneObject("InventoryPanel", scene);
        if (panelObject == null) throw new InvalidOperationException("InventoryPanel not found.");
        RectTransform panel = panelObject.GetComponent<RectTransform>();
        panel.anchoredPosition = Vector2.zero;
        panel.sizeDelta = new Vector2(1160f, 860f);

        GameObject cellTemplate = FindCellTemplate(section);
        if (cellTemplate == null) throw new InvalidOperationException("Cell template not found.");

        // The HUD quick slots are display-only, so reuse the clickable cell template
        // for the large inventory quick slots.
        GameObject quickTemplate = cellTemplate;

        // Keep detached copies: on repeated runs the template itself lives inside ItemGrid.
        GameObject cellTemplateCopy = (GameObject)UnityEngine.Object.Instantiate(cellTemplate);
        GameObject quickTemplateCopy = (GameObject)UnityEngine.Object.Instantiate(quickTemplate);
        cellTemplateCopy.name = "InventoryCellTemplate_TEMP";
        quickTemplateCopy.name = "InventoryQuickTemplate_TEMP";
        cellTemplateCopy.SetActive(false);
        quickTemplateCopy.SetActive(false);

        DestroyNamedChild(section, "ItemGrid");
        DestroyNamedChild(section, "InventoryQuickSlots");

        Transform grid = CreateGrid(section);
        Transform quickColumn = CreateQuickColumn(section);

        var cells = new GameObject[CellCount];
        for (int i = 0; i < CellCount; i++)
        {
            cells[i] = CloneSlot(cellTemplateCopy, grid, "Cell_" + i, CellSize,
                inventory, "AssignCellToActiveQuickSlot", i);
        }

        var quick = new GameObject[QuickSlotCount];
        for (int i = 0; i < QuickSlotCount; i++)
        {
            quick[i] = CloneSlot(quickTemplateCopy, quickColumn, "InventoryQuickSlot_" + (i + 1), QuickSize,
                inventory, "SelectSlot", i);
        }

        DestroyCells(section);
        UnityEngine.Object.DestroyImmediate(cellTemplateCopy);
        UnityEngine.Object.DestroyImmediate(quickTemplateCopy);

        LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)grid);
        LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)quickColumn);

        SerializedObject so = new SerializedObject(inventory);
        WriteSlotArray(so, "cells", cells);
        WriteSlotArray(so, "inventoryQuickSlots", quick);
        so.ApplyModifiedPropertiesWithoutUndo();

        EditorUtility.SetDirty(inventory);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log("[InventoryLayoutSetup] Built 25 item cells and 3 large quick slots.");
    }

    private static Transform CreateGrid(Transform parent)
    {
        GameObject go = new GameObject("ItemGrid", typeof(RectTransform), typeof(GridLayoutGroup));
        go.layer = 5;
        RectTransform rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.anchoredPosition = new Vector2(32f, 0f);
        rect.sizeDelta = new Vector2(760f, -96f);
        rect.localScale = Vector3.one;

        GridLayoutGroup layout = go.GetComponent<GridLayoutGroup>();
        layout.cellSize = CellSize;
        layout.spacing = new Vector2(8f, 8f);
        layout.padding = new RectOffset(8, 8, 8, 8);
        layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        layout.constraintCount = 5;
        layout.startCorner = GridLayoutGroup.Corner.UpperLeft;
        layout.startAxis = GridLayoutGroup.Axis.Horizontal;
        layout.childAlignment = TextAnchor.MiddleCenter;
        return rect;
    }

    private static Transform CreateQuickColumn(Transform parent)
    {
        GameObject go = new GameObject("InventoryQuickSlots", typeof(RectTransform), typeof(VerticalLayoutGroup));
        go.layer = 5;
        RectTransform rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(1f, 0.5f);
        rect.anchoredPosition = new Vector2(-32f, 0f);
        rect.sizeDelta = new Vector2(264f, -96f);
        rect.localScale = Vector3.one;

        VerticalLayoutGroup layout = go.GetComponent<VerticalLayoutGroup>();
        layout.spacing = 24f;
        layout.padding = new RectOffset(16, 16, 16, 16);
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = false;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        return rect;
    }

    private static GameObject CloneSlot(GameObject template, Transform parent, string name, Vector2 size,
        PlayerInventory inventory, string method, int argument)
    {
        GameObject clone = (GameObject)UnityEngine.Object.Instantiate(template, parent);
        clone.name = name;
        clone.layer = 5;
        clone.SetActive(true);

        // The source scene has a missing-script component on the Preview child.
        // Replace it with a real RawImage so 3D weapon renders can be assigned.
        Transform previewChild = clone.transform.Find("Preview");
        if (previewChild != null)
        {
            GameObjectUtility.RemoveMonoBehavioursWithMissingScript(previewChild.gameObject);
            if (previewChild.GetComponent<RawImage>() == null)
                previewChild.gameObject.AddComponent<RawImage>();
        }

        RectTransform rect = clone.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = size;
        rect.localScale = Vector3.one;

        Button button = clone.GetComponent<Button>();
        if (button != null)
        {
            while (button.onClick.GetPersistentEventCount() > 0)
                UnityEventTools.RemovePersistentListener(button.onClick, 0);
            AddIntPersistentListener(button, inventory, method, argument);
        }

        return clone;
    }

    private static void AddIntPersistentListener(Button button, PlayerInventory inventory,
        string method, int argument)
    {
        UnityAction<int> call = (UnityAction<int>)Delegate.CreateDelegate(
            typeof(UnityAction<int>), inventory, method);
        UnityEventTools.AddIntPersistentListener(button.onClick, call, argument);
    }

    private static void WriteSlotArray(SerializedObject so, string propertyName, GameObject[] sources)
    {
        SerializedProperty array = so.FindProperty(propertyName);
        if (array == null) throw new InvalidOperationException("Missing field: " + propertyName);
        array.arraySize = sources.Length;

        for (int i = 0; i < sources.Length; i++)
        {
            SerializedProperty element = array.GetArrayElementAtIndex(i);
            element.FindPropertyRelative("preview").objectReferenceValue =
                sources[i].GetComponentInChildren<RawImage>(true);
            element.FindPropertyRelative("frame").objectReferenceValue =
                sources[i].GetComponent<Image>();
            element.FindPropertyRelative("label").objectReferenceValue =
                FindTextComponent(sources[i]);
        }
    }

    private static Component FindTextComponent(GameObject root)
    {
        Component[] components = root.GetComponentsInChildren<Component>(true);
        for (int i = 0; i < components.Length; i++)
        {
            if (components[i] == null) continue;
            if (components[i].GetType().GetProperty("text") != null) return components[i];
        }
        return null;
    }

    private static GameObject FindCellTemplate(Transform section)
    {
        Transform found = FindChildRecursive(section, "Cell_0");
        return found == null ? null : found.gameObject;
    }

    private static GameObject FindSceneObject(string name, Scene scene)
    {
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            Transform found = FindChildRecursive(roots[i].transform, name);
            if (found != null) return found.gameObject;
        }
        return null;
    }

    private static Transform FindChildRecursive(Transform root, string name)
    {
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < all.Length; i++) if (all[i].name == name) return all[i];
        return null;
    }

    private static void DestroyNamedChild(Transform parent, string name)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            Transform child = parent.GetChild(i);
            if (child.name == name) UnityEngine.Object.DestroyImmediate(child.gameObject);
        }
    }

    private static void DestroyCells(Transform parent)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
        {
            Transform child = parent.GetChild(i);
            if (child.name.StartsWith("Cell_", StringComparison.Ordinal))
                UnityEngine.Object.DestroyImmediate(child.gameObject);
        }
    }
}
#endif
