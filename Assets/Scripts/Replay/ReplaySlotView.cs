using System;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>Replay browser row: left-click plays; holding right-click deletes.</summary>
public sealed class ReplaySlotView : MonoBehaviour, IPointerDownHandler, IPointerUpHandler,
    IPointerExitHandler
{
    public const float DeleteHoldSeconds = 1.2f;

    private static readonly Color DeleteFillColor = new Color(0.9f, 0.12f, 0.16f, 0.92f);

    private RectTransform row;
    private RectTransform deleteFillRect;
    private GameObject deleteFill;
    private string filePath;
    private Action onDeleted;
    private bool holding;
    private float holdProgress;

    public void Configure(string replayFilePath, Action deletedCallback)
    {
        filePath = replayFilePath;
        onDeleted = deletedCallback;
        row = transform as RectTransform;
        EnsureDeleteFill();
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Right || string.IsNullOrEmpty(filePath))
            return;

        EnsureDeleteFill();
        holding = true;
        holdProgress = 0f;
        if (deleteFill != null)
        {
            deleteFill.transform.SetAsFirstSibling();
            deleteFill.SetActive(true);
        }
        ApplyFillWidth(0f);
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Right && holding)
            CancelHold();
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (holding) CancelHold();
    }

    private void EnsureDeleteFill()
    {
        if (deleteFill != null || row == null) return;

        deleteFillRect = RuntimeUI.Rect(row, "DeleteFill");
        deleteFillRect.anchorMin = new Vector2(0f, 0f);
        deleteFillRect.anchorMax = new Vector2(0f, 1f);
        deleteFillRect.pivot = new Vector2(0f, 0.5f);
        deleteFillRect.anchoredPosition = Vector2.zero;
        deleteFillRect.sizeDelta = Vector2.zero;

        Image image = deleteFillRect.gameObject.AddComponent<Image>();
        image.color = DeleteFillColor;
        image.raycastTarget = false;

        deleteFill = deleteFillRect.gameObject;
        deleteFill.transform.SetAsFirstSibling();
        deleteFill.SetActive(false);
    }

    private void ApplyFillWidth(float amount)
    {
        if (deleteFillRect == null || row == null) return;
        deleteFillRect.SetSizeWithCurrentAnchors(
            RectTransform.Axis.Horizontal, row.rect.width * Mathf.Clamp01(amount));
    }

    private void CancelHold()
    {
        holding = false;
        holdProgress = 0f;
        if (deleteFill != null) deleteFill.SetActive(false);
        ApplyFillWidth(0f);
    }

    private void CompleteHold()
    {
        holding = false;
        holdProgress = 0f;
        if (deleteFill != null) deleteFill.SetActive(false);

        try
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            GameSfx.Play("UIClick", 0.8f);
            onDeleted?.Invoke();
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[Replay] Не удалось удалить реплей: " + exception.Message);
        }
    }

    private void Update()
    {
        if (!holding) return;

        holdProgress += Time.unscaledDeltaTime / DeleteHoldSeconds;
        ApplyFillWidth(holdProgress);
        if (holdProgress >= 1f) CompleteHold();
    }

    private void OnDisable()
    {
        CancelHold();
    }
}
