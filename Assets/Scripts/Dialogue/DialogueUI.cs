using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

public class DialogueUI : MonoBehaviour
{
    private enum DialogueMode
    {
        Line,
        ShopList,
        Purchase,
        Message
    }

    public static DialogueUI Instance { get; private set; }

    [Header("Окно диалога (изначально выключенный объект)")]
    [SerializeField] private GameObject window;

    [Header("Портреты")]
    [SerializeField] private Image npcPortrait;
    [SerializeField] private Image playerPortrait;
    [SerializeField] private Color activePortraitColor = Color.white;
    [SerializeField] private Color inactivePortraitColor = new Color(0.45f, 0.45f, 0.45f, 1f);

    [Header("Масштаб портретов")]
    [Tooltip("Во сколько раз портрет говорящего больше молчащего")]
    [SerializeField, Min(1f)] private float speakingPortraitScale = 1.15f;
    [SerializeField, Min(0f)] private float portraitScaleLerpSpeed = 12f;

    [Tooltip("Сдвиг говорящего портрета к окну текста и чуть вверх (в пикселях). Знак X задаёт направление")]
    [SerializeField] private Vector2 npcSpeakingOffset = new Vector2(40f, 25f);
    [SerializeField] private Vector2 playerSpeakingOffset = new Vector2(-40f, 25f);

    private Vector3 npcBaseScale = Vector3.one;
    private Vector3 playerBaseScale = Vector3.one;
    private float npcScaleTarget = 1f;
    private float playerScaleTarget = 1f;

    private RectTransform npcRect;
    private RectTransform playerRect;
    private Vector2 npcBaseAnchoredPos;
    private Vector2 playerBaseAnchoredPos;

    [Header("Текст")]
    [SerializeField] private TextMeshProUGUI speakerNameText;
    [SerializeField] private TextMeshProUGUI dialogueText;

    [Header("Скорость появления текста (символов в секунду)")]
    [SerializeField, Min(1f)] private float charactersPerSecond = 40f;
    [Tooltip("Скорость слов внутри {fast}...{/fast}.")]
    [SerializeField, Min(1f)] private float fastCharactersPerSecond = 80f;
    [Header("Паузы между словами")]
    [Tooltip("Пауза после запятой, двоеточия или точки с запятой.")]
    [SerializeField, Min(0f)] private float commaPause = 0.10f;
    [Tooltip("Пауза после точки, восклицательного или вопросительного знака.")]
    [SerializeField, Min(0f)] private float sentencePause = 0.26f;
    [Tooltip("Пауза после многоточия.")]
    [SerializeField, Min(0f)] private float ellipsisPause = 0.42f;
    [Tooltip("Дополнительная пауза после пробела. Даёт ровный ритм без замедления всей строки.")]
    [SerializeField, Min(0f)] private float wordPause = 0.035f;

    [Header("Голос (блип на каждую букву)")]
    [SerializeField] private AudioSource voiceSource;

    [Tooltip("Второй голос: Love говорит Blu и Rose одновременно")]
    [SerializeField] private AudioSource voiceSource2;

    [Tooltip("Сколько секунд звучит блип одного символа")]
    [SerializeField, Min(0.01f)] private float voiceBlipDuration = 0.25f;

    private AudioClip activeVoiceClip;
    private AudioClip activeVoiceClip2;
    private float voiceLineDuration;
    private bool voiceFullLine;

    // 0 = Love (Blu + Rose), 1 = Blu, 2 = Rose. Comes from DialogueTrigger.
    private int playerSpeaker;

    [Header("Варианты ответа и товары")]
    [SerializeField] private Transform choicesContainer;
    [SerializeField] private DialogueChoiceButton choiceButtonTemplate;
    [SerializeField] private WeaponPreviewRig previewRig;
    [Tooltip("Расстояние между кнопками вариантов")]
    [SerializeField, Min(0f)] private float choiceSpacing = 10f;
    [Tooltip("Объект, который включается, когда появляются варианты или товары")]
    [SerializeField] private GameObject choicesSection;

    [Header("Список магазина")]
    [SerializeField] private GameObject shopSection;
    [SerializeField] private Transform shopContainer;
    [SerializeField] private DialogueChoiceButton shopItemTemplate;
    [SerializeField] private Button shopExitButton;

    [Header("Продолжение диалога без выборов")]
    [SerializeField] private KeyCode continueKey = KeyCode.Space;
    [SerializeField] private bool continueOnMouseClick = true;

    [Header("События")]
    public UnityEvent onDialogueStarted;
    public UnityEvent onDialogueEnded;

    private DialogueAsset currentDialogue;
    private int currentIndex;
    private DialogueMode mode = DialogueMode.Line;

    private readonly List<GameObject> spawnedChoices = new List<GameObject>();
    private readonly List<GameObject> spawnedShopRows = new List<GameObject>();

    private ShopStock shopStock;
    private WeaponDefinition[] fallbackStockItems;
    private DialogueAsset fallbackStockDialogue;
    private PlayerInventory shopInventory;
    private ShopSellerAnimator sellerAnimator;
    private WeaponDefinition[] shopStockItems = Array.Empty<WeaponDefinition>();
    private DialogueFixedItem[] fixedShopItems = Array.Empty<DialogueFixedItem>();
    private bool useFixedItems;
    private int currentShopListIndex = -1;
    private int currentPurchaseIndex = -1;
    private WeaponDefinition selectedWeapon;
    private DialogueFixedItem selectedFixedItem;
    private int selectedPrice;
    private bool exitVoicePlayed;
    private Action pendingContinue;

    private Coroutine typingRoutine;
    private string currentRichText = string.Empty;

    private static readonly Regex ColorOpenRegex = new Regex(@"\[([0-9a-fA-F]{3}|[0-9a-fA-F]{6})\]");
    private static readonly Regex ColorCloseRegex = new Regex(@"\[/#\]");
    private static readonly Regex ColorTagSplitRegex = new Regex(
        @"(\[[0-9a-fA-F]{3}\]|\[[0-9a-fA-F]{6}\]|\[/#\])");

    public bool IsOpen => window != null && window.activeSelf;
    public bool IsTyping { get; private set; }
    public static bool IsDialogueBlockingInput => (Instance != null && Instance.IsOpen) || DialogueTrigger.IsAnyApproachActive;

    private void Awake()
    {
        Instance = this;
        if (window != null) window.SetActive(false);
        if (choiceButtonTemplate != null) choiceButtonTemplate.gameObject.SetActive(false);
        if (choicesSection != null) choicesSection.SetActive(false);
        StyleDialogueUi();

        if (voiceSource == null)
        {
            voiceSource = gameObject.AddComponent<AudioSource>();
            voiceSource.playOnAwake = false;
            voiceSource.spatialBlend = 0f;
        }

        if (voiceSource2 == null)
        {
            voiceSource2 = gameObject.AddComponent<AudioSource>();
            voiceSource2.playOnAwake = false;
            voiceSource2.spatialBlend = 0f;
        }

        if (previewRig == null) previewRig = FindAnyObjectByType<WeaponPreviewRig>();

        if (npcPortrait != null)
        {
            npcBaseScale = npcPortrait.transform.localScale;
            npcRect = npcPortrait.transform as RectTransform;
            if (npcRect != null) npcBaseAnchoredPos = npcRect.anchoredPosition;
        }
        if (playerPortrait != null)
        {
            playerBaseScale = playerPortrait.transform.localScale;
            playerRect = playerPortrait.transform as RectTransform;
            if (playerRect != null) playerBaseAnchoredPos = playerRect.anchoredPosition;
        }

        Localization.LanguageChanged += HandleLanguageChanged;
    }

    /// <summary>
    /// Replaces the authored flat black dialogue strips with the shared rounded
    /// dark-lava window and rounded translucent choice/shop buttons.
    /// </summary>
    private void StyleDialogueUi()
    {
        if (window == null) return;

        Image windowImage = window.GetComponent<Image>();
        if (windowImage != null)
        {
            RuntimeUI.ApplyLavaPanel(windowImage);
            windowImage.color = Color.white;
        }

        RectTransform windowRect = window.transform as RectTransform;
        if (windowRect != null &&
            Mathf.Approximately(windowRect.anchorMin.x, windowRect.anchorMax.x) &&
            Mathf.Approximately(windowRect.anchorMin.y, windowRect.anchorMax.y))
        {
            // Leave a tiny margin so the rounded corners read as a window.
            windowRect.sizeDelta += new Vector2(-32f, -12f);
            windowRect.anchoredPosition += new Vector2(0f, 6f);
        }

        // The flat black Name/Text backgrounds would cover the lava panel;
        // let the labels sit directly on it.
        ClearDialogueStrip(window.transform, "Name");
        ClearDialogueStrip(window.transform, "Text");

        Button[] buttons = window.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++) StyleDialogueButton(buttons[i]);
    }

    private static void ClearDialogueStrip(Transform parent, string name)
    {
        Transform child = parent.Find(name);
        Image image = child != null ? child.GetComponent<Image>() : null;
        if (image == null) return;
        image.color = Color.clear;
        image.raycastTarget = false;
    }

    private static void StyleDialogueButton(Button button)
    {
        if (button == null) return;
        Image image = button.targetGraphic as Image;
        if (image == null) image = button.GetComponent<Image>();
        if (image == null) return;
        RuntimeUI.ApplyRoundedPanel(image);
        image.color = new Color(0.03f, 0.04f, 0.09f, 0.78f);
    }

    private void HandleLanguageChanged()
    {
        if (!IsOpen || mode != DialogueMode.ShopList || currentDialogue == null) return;
        OpenShopList(currentShopListIndex);
    }

    private void Start()
    {
        // The dialogue window is inactive at startup, so GameObject.Find cannot
        // see its children. Resolve the authored shop rows from the Canvas root.
        if (shopSection == null) shopSection = FindInactiveChild("Dialogue/Items");

        if (shopExitButton == null)
        {
            GameObject exit = FindInactiveChild("Dialogue/Items/Text/Exit");
            if (exit != null) shopExitButton = exit.GetComponent<Button>();
        }
        if (shopExitButton != null)
        {
            shopExitButton.onClick.RemoveListener(HandleShopExit);
            shopExitButton.onClick.AddListener(HandleShopExit);
        }

        if (shopSection == null) return;
        if (shopContainer == null) shopContainer = shopSection.transform.Find("Text");
        if (shopItemTemplate == null && shopContainer != null)
        {
            Transform template = shopContainer.Find("VariantButton");
            if (template != null) shopItemTemplate = template.GetComponent<DialogueChoiceButton>();
        }
        if (shopItemTemplate != null) shopItemTemplate.gameObject.SetActive(false);
        SetShopSectionActive(false);
    }

    private void HandleShopExit()
    {
        if (currentDialogue == null || !currentDialogue.isShop)
        {
            EndDialogue();
            return;
        }

        string phrase = Localization.T(currentDialogue.shopExitPhrase);
        if (string.IsNullOrEmpty(phrase)) EndDialogue();
        else
        {
            // The farewell is voiced while its text is on screen, not after the
            // player dismisses it. EndDialogue must not repeat the clip.
            string exitNode = string.IsNullOrEmpty(currentDialogue.shopExitNode)
                ? "shop_exit"
                : currentDialogue.shopExitNode;
            PlayDialogueClip(exitNode, 0.85f);
            exitVoicePlayed = true;
            ShowMessage(ConvertColorTags(phrase), EndDialogue);
        }
    }

    private void SetShopSectionActive(bool active)
    {
        if (shopSection != null) shopSection.SetActive(active);
    }

    private GameObject FindInactiveChild(string path)
    {
        Transform child = transform.Find(path);
        return child != null ? child.gameObject : null;
    }

    private void OnDestroy()
    {
        Localization.LanguageChanged -= HandleLanguageChanged;
        if (Instance == this) Instance = null;
    }

    private void Update()
    {
        if (!IsOpen) return;

        UpdatePortraitScales();

        bool pressed = PlayerInput.KeyPressedRaw(continueKey) ||
                       PlayerInput.KeyPressedRaw(KeyCode.Space) ||
                       PlayerInput.KeyPressedRaw(KeyCode.Return) ||
                       PlayerInput.KeyPressedRaw(KeyCode.KeypadEnter) ||
                       PlayerInput.KeyPressedRaw(KeyCode.E);
        if (!pressed && continueOnMouseClick)
            pressed = PlayerInput.KeyPressedRaw(KeyCode.Mouse0);
        if (!pressed) return;

        if (IsTyping)
        {
            CompleteTyping();
            return;
        }

        if (mode == DialogueMode.Message)
        {
            Action action = pendingContinue;
            pendingContinue = null;
            if (action != null) action();
            else EndDialogue();
            return;
        }

        if (mode != DialogueMode.Line) return;

        DialogueLine line = GetCurrentLine();
        if (line == null)
        {
            EndDialogue();
            return;
        }
        if (line.choices.Count > 0) return;
        if (line.showShopList && line.shopListIndex >= 0) return;

        if (line.endDialogueOnThisLine) EndDialogue();
        else Advance();
    }

    public void StartDialogue(DialogueAsset dialogue)
    {
        StartDialogue(dialogue, null, null);
    }

    public void StartDialogue(DialogueAsset dialogue, ShopStock stock, ShopSellerAnimator seller)
    {
        StartDialogue(dialogue, stock, seller, 0);
    }

    /// <param name="playerSpeaker">0 = Love (Blu + Rose), 1 = Blu, 2 = Rose.</param>
    public void StartDialogue(DialogueAsset dialogue, ShopStock stock, ShopSellerAnimator seller,
        int playerSpeaker)
    {
        if (dialogue == null || dialogue.lines == null || dialogue.lines.Count == 0) return;
        this.playerSpeaker = Mathf.Clamp(playerSpeaker, 0, 2);
        StopTyping();
        ClearChoices();
        ClearShopRows();
        SetShopSectionActive(false);
        pendingContinue = null;
        currentDialogue = dialogue;
        currentIndex = Mathf.Clamp(dialogue.startIndex, 0, dialogue.lines.Count - 1);
        mode = DialogueMode.Line;
        currentShopListIndex = -1;
        currentPurchaseIndex = -1;
        selectedWeapon = null;
        selectedFixedItem = null;
        selectedPrice = 0;
        exitVoicePlayed = false;

        shopStock = stock;
        sellerAnimator = seller;
        useFixedItems = currentDialogue.isShop && currentDialogue.fixedItems != null &&
                        currentDialogue.fixedItems.Count > 0;
        if (currentDialogue.isShop)
        {
            if (useFixedItems)
            {
                fixedShopItems = currentDialogue.fixedItems.ToArray();
                shopStockItems = Array.Empty<WeaponDefinition>();
            }
            else
            {
                fixedShopItems = Array.Empty<DialogueFixedItem>();
                if (shopStock != null)
                {
                    shopStockItems = shopStock.PickRandom(3);
                }
                else
                {
                    // Keep the fallback shop stable across openings and across
                    // reloads of this save, even when no ShopStock component is
                    // wired to the dialogue trigger.
                    fallbackStockItems = ShopStock.PickRandomPersistent(
                        "dialogue:" + currentDialogue.name, PickStockFromRig(), 3);
                    fallbackStockDialogue = currentDialogue;
                    shopStockItems = fallbackStockItems;
                }
            }
            if (sellerAnimator != null) sellerAnimator.Play(ShopSellerAnimation.Greeting);
            GameSfx.Play("ShopBell", 0.65f, 0.02f);
        }
        else
        {
            fixedShopItems = Array.Empty<DialogueFixedItem>();
            shopStockItems = Array.Empty<WeaponDefinition>();
        }

        if (window != null) window.SetActive(true);
        onDialogueStarted.Invoke();
        // The scene's legacy event hides the HUD GameObject directly. Tell the
        // persistent HUD owner as well so F1 and stasis retain their own state.
        HudPresence.SetDialogueHidden(true);
        ShowLine();
    }

    public void EndDialogue()
    {
        StopTyping();
        StopVoice();
        if (currentDialogue != null && currentDialogue.isShop && !exitVoicePlayed)
        {
            string exitNode = string.IsNullOrEmpty(currentDialogue.shopExitNode)
                ? "shop_exit"
                : currentDialogue.shopExitNode;
            PlayDialogueClip(exitNode, 0.85f);
        }
        exitVoicePlayed = false;
        ClearChoices();
        ClearShopRows();
        SetShopSectionActive(false);
        if (currentDialogue != null && currentDialogue.isShop && sellerAnimator != null)
            sellerAnimator.Play(ShopSellerAnimation.Farewell);
        pendingContinue = null;
        currentDialogue = null;
        mode = DialogueMode.Line;
        if (window != null) window.SetActive(false);
        onDialogueEnded.Invoke();
        HudPresence.SetDialogueHidden(false);
    }

    private WeaponDefinition[] PickStockFromRig()
    {
        if (previewRig == null) return Array.Empty<WeaponDefinition>();
        List<WeaponDefinition> all = new List<WeaponDefinition>();
        for (int i = 0; i < 64; i++)
        {
            WeaponDefinition weapon = previewRig.WeaponAt(i);
            if (weapon == null) break;
            if (previewRig.HasModel(i)) all.Add(weapon);
        }
        for (int i = all.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            WeaponDefinition tmp = all[i];
            all[i] = all[j];
            all[j] = tmp;
        }
        int count = Mathf.Min(3, all.Count);
        WeaponDefinition[] result = new WeaponDefinition[count];
        for (int i = 0; i < count; i++) result[i] = all[i];
        return result;
    }

    private DialogueLine GetCurrentLine()
    {
        if (currentDialogue == null || currentIndex < 0 || currentIndex >= currentDialogue.lines.Count) return null;
        return currentDialogue.lines[currentIndex];
    }

    private DialogueShopList GetShopList(int index)
    {
        if (currentDialogue == null || index < 0 || index >= currentDialogue.shopLists.Count) return null;
        return currentDialogue.shopLists[index];
    }

    private DialoguePurchase GetPurchase(int index)
    {
        if (currentDialogue == null || index < 0 || index >= currentDialogue.purchases.Count) return null;
        return currentDialogue.purchases[index];
    }

    private void ShowLine()
    {
        ClearChoices();
        ClearShopRows();
        SetShopSectionActive(false);
        if (choicesSection != null) choicesSection.SetActive(false);
        mode = DialogueMode.Line;

        DialogueLine line = GetCurrentLine();
        if (line == null)
        {
            EndDialogue();
            return;
        }

        bool shop = currentDialogue.isShop;
        ApplyPortrait(npcPortrait, shop ? null : ResolveSprite(line.npcPortraitOverride, currentDialogue.npcPortrait), !line.isPlayerSpeaking);
        ApplyPortrait(playerPortrait, shop ? null : ResolveSprite(line.playerPortraitOverride, currentDialogue.playerPortrait), line.isPlayerSpeaking);

        npcScaleTarget = shop || line.isPlayerSpeaking ? 1f : speakingPortraitScale;
        playerScaleTarget = shop || !line.isPlayerSpeaking ? 1f : speakingPortraitScale;

        if (speakerNameText != null)
        {
            speakerNameText.text = line.isPlayerSpeaking
                ? LocalizeSpeakerName(ResolveName(line.playerNameOverride, currentDialogue.playerName))
                : LocalizeSpeakerName(ResolveName(line.npcNameOverride, currentDialogue.npcName));
        }

        AudioClip authoredVoice = line.isPlayerSpeaking
            ? (line.playerVoiceOverride != null ? line.playerVoiceOverride : currentDialogue.playerVoice)
            : (line.npcVoiceOverride != null ? line.npcVoiceOverride : currentDialogue.npcVoice);

        // Generated voiceovers are per dialogue node. The player keeps the
        // authored clip so the shopkeeper never speaks the player's lines.
        if (line.isPlayerSpeaking) PreparePlayerVoice(line.nodeId, authoredVoice);
        else PrepareVoice(line.nodeId, authoredVoice);

        StartTyping(ConvertColorTags(Localization.T(line.text)));
    }

    private static string VoicePath(string clipName)
    {
        return "Dialogue/Vimbimbrare/" + clipName;
    }

    private static string EnglishSuffix()
    {
        return Localization.Language == GameLanguage.English ? "_en" : string.Empty;
    }

    /// <summary>
    /// Picks the voice clip for an NPC line. Generated Epidemic Sound voiceovers
    /// are stored per dialogue node, so they win over the authored fallback clip.
    /// English builds prefer the *_en take and fall back to the Russian one.
    /// </summary>
    private void PrepareVoice(string nodeId, AudioClip fallback)
    {
        activeVoiceClip = null;
        activeVoiceClip2 = null;

        if (!string.IsNullOrEmpty(nodeId))
        {
            string suffix = EnglishSuffix();
            if (suffix.Length > 0)
                activeVoiceClip = Resources.Load<AudioClip>(VoicePath(nodeId + suffix));
            if (activeVoiceClip == null)
                activeVoiceClip = Resources.Load<AudioClip>(VoicePath(nodeId));
        }

        if (activeVoiceClip == null) activeVoiceClip = fallback;
    }

    /// <summary>
    /// Player lines carry separate Blu/Rose takes. Love (merged form) plays both
    /// clips at the same time so the duo always speaks in unison.
    /// </summary>
    private void PreparePlayerVoice(string nodeId, AudioClip fallback)
    {
        activeVoiceClip = null;
        activeVoiceClip2 = null;

        if (!string.IsNullOrEmpty(nodeId))
        {
            string lang = Localization.Language == GameLanguage.English ? "_en" : "_ru";
            bool love = playerSpeaker == 0;
            bool blu = love || playerSpeaker == 1;
            bool rose = love || playerSpeaker == 2;

            if (blu) activeVoiceClip = Resources.Load<AudioClip>(VoicePath(nodeId + "_blu" + lang));
            if (rose) activeVoiceClip2 = Resources.Load<AudioClip>(VoicePath(nodeId + "_rose" + lang));

            // Missing one half of the duo still speaks with the half we have.
            if (activeVoiceClip == null && activeVoiceClip2 == null)
                activeVoiceClip = Resources.Load<AudioClip>(VoicePath(nodeId));
        }

        // Only legacy player lines (no node id) use the authored clip. A node
        // without its generated take stays silent instead of speaking the
        // wrong recorded sentence.
        if (activeVoiceClip == null && activeVoiceClip2 == null && string.IsNullOrEmpty(nodeId))
            activeVoiceClip = fallback;
    }

    private void StopVoice()
    {
        if (voiceSource != null) voiceSource.Stop();
        if (voiceSource2 != null) voiceSource2.Stop();
    }

    /// <summary>Plays a short generated shop phrase through the dialogue voice source.</summary>
    private void PlayDialogueClip(string clipName, float volume)
    {
        if (voiceSource == null || string.IsNullOrEmpty(clipName)) return;

        AudioClip clip = Resources.Load<AudioClip>(VoicePath(clipName + EnglishSuffix()));
        if (clip == null) clip = Resources.Load<AudioClip>(VoicePath(clipName));
        if (clip == null) return;

        voiceSource.Stop();
        voiceSource.loop = false;
        voiceSource.PlayOneShot(clip, Mathf.Clamp01(volume));
    }

    private static string ConvertColorTags(string source)
    {
        if (string.IsNullOrEmpty(source)) return source ?? string.Empty;
        string result = ColorOpenRegex.Replace(source, ExpandHex);
        return ColorCloseRegex.Replace(result, "</color>");
    }

    /// <summary>
    /// Localizes the visible fragments without discarding the editor-authored
    /// [hex] colour tags. This is important for Love, whose blue and pink halves
    /// are separate fragments in the dialogue asset.
    /// </summary>
    private static string LocalizeSpeakerName(string source)
    {
        if (string.IsNullOrEmpty(source)) return source ?? string.Empty;
        string[] parts = ColorTagSplitRegex.Split(source);
        StringBuilder localized = new StringBuilder(source.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (ColorOpenRegex.IsMatch(part) || ColorCloseRegex.IsMatch(part))
                localized.Append(part);
            else
                localized.Append(Localization.T(part));
        }
        return ConvertColorTags(localized.ToString());
    }

    private static string ExpandHex(Match match)
    {
        string hex = match.Groups[1].Value;
        if (hex.Length == 3)
        {
            hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
        }
        return "<#" + hex + ">";
    }

    private void UpdatePortraitScales()
    {
        float dt = Time.unscaledDeltaTime;
        float t = portraitScaleLerpSpeed <= 0f ? 1f : Mathf.Min(1f, portraitScaleLerpSpeed * dt);

        float npcAmount = Mathf.InverseLerp(1f, speakingPortraitScale, npcScaleTarget);
        float playerAmount = Mathf.InverseLerp(1f, speakingPortraitScale, playerScaleTarget);

        if (npcPortrait != null)
        {
            Vector3 goalScale = Vector3.Scale(npcBaseScale, new Vector3(npcScaleTarget, npcScaleTarget, 1f));
            npcPortrait.transform.localScale = Vector3.Lerp(npcPortrait.transform.localScale, goalScale, t);
            if (npcRect != null)
            {
                Vector2 goalPos = npcBaseAnchoredPos + npcSpeakingOffset * npcAmount;
                npcRect.anchoredPosition = Vector2.Lerp(npcRect.anchoredPosition, goalPos, t);
            }
        }
        if (playerPortrait != null)
        {
            Vector3 goalScale = Vector3.Scale(playerBaseScale, new Vector3(playerScaleTarget, playerScaleTarget, 1f));
            playerPortrait.transform.localScale = Vector3.Lerp(playerPortrait.transform.localScale, goalScale, t);
            if (playerRect != null)
            {
                Vector2 goalPos = playerBaseAnchoredPos + playerSpeakingOffset * playerAmount;
                playerRect.anchoredPosition = Vector2.Lerp(playerRect.anchoredPosition, goalPos, t);
            }
        }
    }

    private static Sprite ResolveSprite(Sprite overrideSprite, Sprite fallback)
    {
        return overrideSprite != null ? overrideSprite : fallback;
    }

    private static string ResolveName(string overrideName, string fallback)
    {
        return string.IsNullOrEmpty(overrideName) ? fallback : overrideName;
    }

    private void ApplyPortrait(Image portrait, Sprite sprite, bool isSpeaking)
    {
        if (portrait == null) return;
        portrait.gameObject.SetActive(sprite != null);
        if (sprite == null) return;
        portrait.sprite = sprite;
        portrait.color = isSpeaking ? activePortraitColor : inactivePortraitColor;
    }

    private void StartTyping(string text)
    {
        StopTyping();
        StopVoice();

        float firstLength = activeVoiceClip != null ? activeVoiceClip.length : 0f;
        float secondLength = activeVoiceClip2 != null ? activeVoiceClip2.length : 0f;
        voiceLineDuration = Mathf.Max(firstLength, secondLength);

        // Full voice lines play once instead of a 0.25 s blip per character.
        voiceFullLine = voiceLineDuration > 0.75f;
        if (voiceFullLine)
        {
            // Both halves of Love are scheduled on the same clock, otherwise
            // Blu and Rose drift apart by a frame or two.
            double startTime = AudioSettings.dspTime + 0.04;
            PlayScheduledClip(voiceSource, activeVoiceClip, startTime);
            PlayScheduledClip(voiceSource2, activeVoiceClip2, startTime);
        }

        typingRoutine = StartCoroutine(TypeRoutine(text ?? string.Empty));
    }

    private static void PlayScheduledClip(AudioSource source, AudioClip clip, double startTime)
    {
        if (source == null || clip == null) return;
        source.Stop();
        source.clip = clip;
        source.timeSamples = 0;
        source.loop = false;
        source.PlayScheduled(startTime);
    }

    private void PlayVoiceBlip()
    {
        if (voiceFullLine || activeVoiceClip == null || voiceSource == null) return;

        voiceSource.Stop();
        voiceSource.clip = activeVoiceClip;
        voiceSource.timeSamples = activeVoiceClip.samples / 2;
        voiceSource.Play();
        voiceSource.SetScheduledEndTime(AudioSettings.dspTime + voiceBlipDuration);
    }

    private IEnumerator TypeRoutine(string text)
    {
        IsTyping = true;
        // Pacing markers are authoring-only and never rendered.
        currentRichText = StripPacingMarkers(text);
        if (dialogueText != null) dialogueText.text = string.Empty;

        // Typing speed is independent from the voice clip. A recorded line used
        // to stretch the whole line over the audio duration, which made long
        // voiced lines crawl and stutter. Now every line uses the same base
        // speed; punctuation and {slow}/{fast}/{pause} markers add local pauses.
        float speed = Mathf.Max(1f, charactersPerSecond);
        float pendingPause = 0f;
        StringBuilder shown = new StringBuilder(text.Length);

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (c == '{')
            {
                int close = text.IndexOf('}', i + 1);
                if (close != -1)
                {
                    string marker = text.Substring(i + 1, close - i - 1);
                    ApplyPacingMarker(marker, ref speed, ref pendingPause);
                    i = close;
                    continue;
                }
            }

            if (c == '<')
            {
                int close = text.IndexOf('>', i);
                if (close != -1)
                {
                    shown.Append(text, i, close - i + 1);
                    if (dialogueText != null) dialogueText.text = shown.ToString();
                    i = close;
                    continue;
                }
            }

            shown.Append(c);
            if (dialogueText != null) dialogueText.text = shown.ToString();
            if (!char.IsWhiteSpace(c)) PlayVoiceBlip();

            float delay = 1f / Mathf.Max(1f, speed);
            if (c == ',' || c == ';' || c == ':') delay += commaPause;
            else if (c == '!' || c == '?' || c == '…') delay += c == '…' ? ellipsisPause : sentencePause;
            else if (c == '.')
            {
                // "..." already reads as one long pause instead of three full stops.
                bool partOfEllipsis = (i + 1 < text.Length && text[i + 1] == '.') ||
                                      (i > 0 && text[i - 1] == '.');
                delay += partOfEllipsis ? commaPause : sentencePause;
            }
            else if (c == ' ') delay += wordPause;

            if (pendingPause > 0f)
            {
                delay += pendingPause;
                pendingPause = 0f;
            }

            if (delay > 0f)
            {
                float waitUntil = Time.unscaledTime + delay;
                while (Time.unscaledTime < waitUntil) yield return null;
            }
        }

        FinishLine();
    }

    /// <summary>Removes {slow}, {fast}, {pause:0.4} authoring markers from visible text.</summary>
    private static string StripPacingMarkers(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf('{') < 0) return text;

        StringBuilder clean = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                int close = text.IndexOf('}', i + 1);
                if (close != -1)
                {
                    i = close;
                    continue;
                }
            }
            clean.Append(text[i]);
        }
        return clean.ToString();
    }

    private void ApplyPacingMarker(string marker, ref float speed, ref float pendingPause)
    {
        if (string.IsNullOrEmpty(marker)) return;
        marker = marker.Trim().ToLowerInvariant();

        if (marker == "slow") { speed = Mathf.Max(1f, charactersPerSecond * 0.55f); return; }
        if (marker == "fast") { speed = Mathf.Max(1f, fastCharactersPerSecond); return; }
        if (marker == "/slow" || marker == "/fast" || marker == "normal")
        {
            speed = Mathf.Max(1f, charactersPerSecond);
            return;
        }
        if (marker == "w" || marker == "word") { pendingPause += 0.08f; return; }

        if (marker.StartsWith("pause") || marker.StartsWith("p:"))
        {
            int split = marker.IndexOf(':');
            float value = 0.35f;
            if (split >= 0) float.TryParse(marker.Substring(split + 1),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value);
            pendingPause += Mathf.Clamp(value, 0f, 5f);
            return;
        }

        if (marker.StartsWith("speed"))
        {
            int split = marker.IndexOf(':');
            if (split >= 0 && float.TryParse(marker.Substring(split + 1),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float value))
            {
                speed = Mathf.Clamp(value, 1f, 200f);
            }
        }
    }

    private void CompleteTyping()
    {
        StopTyping();
        // Skipping the text must skip the voice too, or the next line starts
        // while the previous take is still talking.
        StopVoice();
        if (dialogueText != null) dialogueText.text = currentRichText;
        FinishLine();
    }

    private static int CountVisibleCharacters(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '<' || text[i] == '{')
            {
                char closeChar = text[i] == '<' ? '>' : '}';
                int close = text.IndexOf(closeChar, i + 1);
                if (close != -1)
                {
                    i = close;
                    continue;
                }
            }
            count++;
        }
        return count;
    }

    private void StopTyping()
    {
        if (typingRoutine != null)
        {
            StopCoroutine(typingRoutine);
            typingRoutine = null;
        }
        IsTyping = false;
    }

    private void FinishLine()
    {
        IsTyping = false;

        if (mode == DialogueMode.ShopList || mode == DialogueMode.Message) return;

        if (mode == DialogueMode.Purchase)
        {
            DialoguePurchase purchase = GetPurchase(currentPurchaseIndex);
            if (purchase != null && purchase.choices.Count > 0) SpawnPurchaseChoices(purchase);
            return;
        }

        DialogueLine line = GetCurrentLine();
        if (line == null || line.endDialogueOnThisLine) return;

        if (line.showShopList && line.shopListIndex >= 0)
        {
            OpenShopList(line.shopListIndex);
            return;
        }

        if (line.choices.Count > 0) SpawnChoices(line.choices);
    }

    private void SpawnChoices(List<DialogueChoice> choices)
    {
        if (choiceButtonTemplate == null || choicesContainer == null) return;

        RectTransform templateRect = (RectTransform)choiceButtonTemplate.transform;
        Vector2 origin = templateRect.anchoredPosition;
        float step = templateRect.rect.height + choiceSpacing;

        for (int i = 0; i < choices.Count; i++)
        {
            DialogueChoice choice = choices[i];
            DialogueChoiceButton button = Instantiate(choiceButtonTemplate, choicesContainer);
            RectTransform rect = (RectTransform)button.transform;
            rect.anchorMin = templateRect.anchorMin;
            rect.anchorMax = templateRect.anchorMax;
            rect.pivot = templateRect.pivot;
            rect.sizeDelta = templateRect.sizeDelta;
            rect.anchoredPosition = origin - new Vector2(0f, step * i);
            button.Setup(Localization.T(choice.choiceText), choice.nextLineIndex, choice.shopListIndex);
            button.ClickedWithShopTarget += HandleChoiceClicked;
            button.gameObject.SetActive(true);
            spawnedChoices.Add(button.gameObject);
            DisableChildRaycasts(button);
        }

        if (choicesSection != null) choicesSection.SetActive(true);
        Canvas.ForceUpdateCanvases();
    }

    private void SpawnPurchaseChoices(DialoguePurchase purchase)
    {
        if (choiceButtonTemplate == null || choicesContainer == null) return;
        // FinishLine can be reached from both the typing coroutine and a skip
        // click; spawning twice would stack duplicate Buy buttons.
        ClearChoices();

        RectTransform templateRect = (RectTransform)choiceButtonTemplate.transform;
        Vector2 origin = templateRect.anchoredPosition;
        float step = templateRect.rect.height + choiceSpacing;

        for (int i = 0; i < purchase.choices.Count && i < 2; i++)
        {
            DialogueChoice choice = purchase.choices[i];
            DialogueChoiceButton button = Instantiate(choiceButtonTemplate, choicesContainer);
            RectTransform rect = (RectTransform)button.transform;
            rect.anchorMin = templateRect.anchorMin;
            rect.anchorMax = templateRect.anchorMax;
            rect.pivot = templateRect.pivot;
            rect.sizeDelta = templateRect.sizeDelta;
            rect.anchoredPosition = origin - new Vector2(0f, step * i);
            button.Setup(Localization.T(choice.choiceText), choice.nextLineIndex, i == 1 && choice.shopListIndex < 0 ? currentShopListIndex : choice.shopListIndex);
            int captured = i;
            button.Clicked += _ => HandlePurchaseChoice(captured);
            button.gameObject.SetActive(true);
            spawnedChoices.Add(button.gameObject);
            DisableChildRaycasts(button);
        }

        if (choicesSection != null) choicesSection.SetActive(true);
        Canvas.ForceUpdateCanvases();
    }

    private static void DisableChildRaycasts(Component button)
    {
        Graphic[] graphics = button.GetComponentsInChildren<Graphic>(true);
        for (int g = 0; g < graphics.Length; g++)
        {
            if (graphics[g] == null || graphics[g].GetComponent<Button>() != null) continue;
            graphics[g].raycastTarget = false;
        }
    }

    private void HandleChoiceClicked(int nextLineIndex, int shopListIndex)
    {
        ClearChoices();
        if (currentDialogue != null && currentDialogue.isShop && shopListIndex >= 0)
            OpenShopList(shopListIndex);
        else
            JumpTo(nextLineIndex);
    }

    private void HandlePurchaseChoice(int choiceIndex)
    {
        if (choiceIndex == 0) BuySelectedWeapon();
        else OpenShopList(currentShopListIndex);
    }

    private void OpenShopList(int shopListIndex)
    {
        DialogueShopList list = GetShopList(shopListIndex);
        if (list == null)
        {
            EndDialogue();
            return;
        }

        ClearChoices();
        ClearShopRows();
        mode = DialogueMode.ShopList;
        currentShopListIndex = shopListIndex;
        currentPurchaseIndex = -1;
        pendingContinue = null;
        SetSpeakerName(currentDialogue.npcName);
        if (sellerAnimator != null) sellerAnimator.Play(ShopSellerAnimation.Talk);
        SpawnShopRows(list);
    }

    private void SpawnShopRows(DialogueShopList list)
    {
        if (shopItemTemplate == null || shopContainer == null) return;

        RectTransform templateRect = (RectTransform)shopItemTemplate.transform;
        Vector2 origin = templateRect.anchoredPosition;
        float step = templateRect.rect.height + choiceSpacing;
        Sprite shardSprite = ShopIconCache.ShardIcon();

        int rowCount = useFixedItems
            ? Mathf.Min(list.items.Count, fixedShopItems.Length)
            : Mathf.Min(list.items.Count, shopStockItems.Length);

        for (int i = 0; i < rowCount; i++)
        {
            DialogueShopItem item = list.items[i];
            string displayName;
            int price;
            Sprite itemSprite;
            bool alreadyOwned;

            if (useFixedItems)
            {
                DialogueFixedItem fixedItem = fixedShopItems[i];
                if (fixedItem == null) continue;
                displayName = fixedItem.displayName;
                price = fixedItem.price;
                itemSprite = fixedItem.icon;
                alreadyOwned = PlayerMap.IsOwned(fixedItem.itemId);
            }
            else
            {
                WeaponDefinition weapon = shopStockItems[i];
                if (weapon == null) continue;
                displayName = weapon.weaponName;
                price = item.price;
                itemSprite = ShopIconCache.WeaponIcon(previewRig, weapon);
                alreadyOwned = IsWeaponOwned(weapon);
            }

            DialogueChoiceButton button = Instantiate(shopItemTemplate, shopContainer);
            RectTransform rect = (RectTransform)button.transform;
            rect.anchorMin = templateRect.anchorMin;
            rect.anchorMax = templateRect.anchorMax;
            rect.pivot = templateRect.pivot;
            rect.sizeDelta = templateRect.sizeDelta;
            rect.anchoredPosition = origin - new Vector2(0f, step * i);

            button.Setup(Localization.T(displayName), -1, -1);
            int captured = i;
            button.Clicked += _ => HandleShopItemClicked(captured);
            button.gameObject.SetActive(true);
            spawnedShopRows.Add(button.gameObject);
            DisableChildRaycasts(button);

            TMP_Text itemName = FindChildComponent<TMP_Text>(button.transform, "ItemName");
            if (itemName != null) itemName.text = Localization.T(displayName);

            TMP_Text priceText = FindChildComponent<TMP_Text>(button.transform, "Price");
            bool affordable = LoveShardCurrency.Count >= price;
            if (priceText != null)
            {
                if (alreadyOwned)
                {
                    // Keep the template font and its auto-sizing enabled so both
                    // "Уже куплено." and "Already purchased." fit the price rect.
                    // Rows are freshly instantiated from the untouched template,
                    // so non-purchased rows automatically get normal price style.
                    priceText.text = Localization.T("Уже куплено.");
                    priceText.color = new Color(0.86f, 0.78f, 0.52f, 1f);
                }
                else
                {
                    priceText.text = price.ToString();
                    priceText.color = affordable
                        ? new Color(0.78f, 0.94f, 0.68f, 1f)
                        : new Color(1f, 0.48f, 0.42f, 1f);
                }
            }

            Transform directIcon = button.transform.Find("Image");
            Image weaponIcon = directIcon != null ? directIcon.GetComponent<Image>() : null;
            if (weaponIcon != null)
            {
                if (itemSprite != null)
                {
                    weaponIcon.sprite = itemSprite;
                    weaponIcon.enabled = true;
                    weaponIcon.preserveAspect = true;
                    weaponIcon.color = alreadyOwned ? new Color(1f, 1f, 1f, 0.55f) : Color.white;
                }
                else
                {
                    // Weapon icons come from the preview rig; fixed items may
                    // legitimately have no icon, so hide the empty slot instead
                    // of leaving a stale sprite from the template.
                    weaponIcon.enabled = false;
                }
            }

            Image shardIcon = FindChildComponent<Image>(button.transform, "Price/Image");
            if (shardIcon != null)
            {
                if (alreadyOwned)
                {
                    shardIcon.enabled = false;
                }
                else if (shardSprite != null)
                {
                    shardIcon.sprite = shardSprite;
                    shardIcon.enabled = true;
                    shardIcon.preserveAspect = true;
                }
                else shardIcon.enabled = false;
            }

            Button unityButton = button.GetComponent<Button>();
            if (unityButton != null) unityButton.interactable = affordable && !alreadyOwned;
        }

        SetShopSectionActive(true);
        Canvas.ForceUpdateCanvases();
    }

    private static Transform FindChild(Transform root, string name)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == name) return child;
            Transform found = FindChild(child, name);
            if (found != null) return found;
        }
        return null;
    }

    private static T FindChildComponent<T>(Transform root, string path) where T : Component
    {
        if (root == null) return null;
        Transform child = root.Find(path);
        if (child == null) child = FindChild(root, path);
        return child != null ? child.GetComponent<T>() : null;
    }

    private void HandleShopItemClicked(int itemIndex)
    {
        DialogueShopList list = GetShopList(currentShopListIndex);
        if (list == null || itemIndex < 0 || itemIndex >= list.items.Count) return;

        if (!useFixedItems && itemIndex >= shopStockItems.Length) return;
        if (useFixedItems && itemIndex >= fixedShopItems.Length) return;

        bool alreadyOwnedHere = useFixedItems
            ? (fixedShopItems[itemIndex] != null && PlayerMap.IsOwned(fixedShopItems[itemIndex].itemId))
            : IsWeaponOwned(shopStockItems[itemIndex]);
        if (alreadyOwnedHere)
        {
            ShowMessage(Localization.T("Уже куплено."), () => OpenShopList(currentShopListIndex));
            return;
        }

        DialogueShopItem item = list.items[itemIndex];
        DialoguePurchase purchase = GetPurchase(item.purchaseIndex);
        if (purchase == null) return;

        selectedWeapon = useFixedItems ? null : shopStockItems[itemIndex];
        selectedFixedItem = useFixedItems ? fixedShopItems[itemIndex] : null;
        selectedPrice = useFixedItems ? selectedFixedItem.price : item.price;
        currentPurchaseIndex = item.purchaseIndex;
        mode = DialogueMode.Purchase;
        ClearShopRows();
        ClearChoices();
        SetSpeakerName(currentDialogue.npcName);
        if (sellerAnimator != null) sellerAnimator.Play(ShopSellerAnimation.Talk);

        string phrase = useFixedItems
            ? (selectedFixedItem != null ? selectedFixedItem.description : string.Empty)
            : WeaponDescription(selectedWeapon);
        if (string.IsNullOrEmpty(phrase)) phrase = purchase.selectedPhrase;

        // The cartographer has no voice for item descriptions; the Keeper keeps
        // his existing generated lines.
        if (currentDialogue.voiceItemDescriptions) PrepareVoice("shop_selected", null);
        else PrepareVoice(null, null);
        StartTyping(ConvertColorTags(Localization.T(phrase)));
    }

    private bool IsWeaponOwned(WeaponDefinition weapon)
    {
        if (weapon == null) return false;
        if (shopInventory == null) shopInventory = FindAnyObjectByType<PlayerInventory>();
        if (shopInventory == null || shopInventory.OwnedWeapons == null) return false;

        IReadOnlyList<WeaponDefinition> owned = shopInventory.OwnedWeapons;
        for (int i = 0; i < owned.Count; i++)
        {
            WeaponDefinition o = owned[i];
            if (o == null) continue;
            if (o == weapon || o.kind == weapon.kind) return true;
        }
        return false;
    }

    private string WeaponDescription(WeaponDefinition weapon)
    {
        if (currentDialogue == null || weapon == null || currentDialogue.weaponDescriptions == null) return string.Empty;
        for (int i = 0; i < currentDialogue.weaponDescriptions.Count; i++)
        {
            WeaponShopDescription entry = currentDialogue.weaponDescriptions[i];
            if (entry != null && entry.weapon == weapon) return Localization.T(entry.description ?? string.Empty);
        }
        return string.Empty;
    }

    private void BuySelectedWeapon()
    {
        // Never charge for anything the player already owns — neither map items
        // nor weapons (matched by kind too, since scene starting weapons and the
        // preview rig can reference different asset instances of one weapon).
        bool alreadyOwnedItem = useFixedItems
            ? (selectedFixedItem != null && PlayerMap.IsOwned(selectedFixedItem.itemId))
            : IsWeaponOwned(selectedWeapon);
        if (alreadyOwnedItem)
        {
            PrepareVoice(null, null);
            ShowMessage(Localization.T("Уже куплено."), () => OpenShopList(currentShopListIndex));
            return;
        }

        DialoguePurchase purchase = GetPurchase(currentPurchaseIndex);
        if (purchase == null || (useFixedItems ? selectedFixedItem == null : selectedWeapon == null))
        {
            OpenShopList(currentShopListIndex);
            return;
        }

        if (LoveShardCurrency.Count < selectedPrice)
        {
            PrepareVoice(null, null);
            ShowMessage(Localization.T("Не хватает шардов."), () => OpenShopList(currentShopListIndex));
            return;
        }

        LoveShardCurrency.Set(LoveShardCurrency.Count - selectedPrice);
        if (useFixedItems)
        {
            if (selectedFixedItem != null) PlayerMap.Unlock(selectedFixedItem.itemId);
        }
        else
        {
            PlayerInventory inventory = FindAnyObjectByType<PlayerInventory>();
            if (inventory != null) inventory.AddWeapon(selectedWeapon);
        }
        if (sellerAnimator != null) sellerAnimator.Play(ShopSellerAnimation.ThankYou);

        // The Keeper voices the thank-you; the cartographer only greets and says
        // goodbye, so fixed-item shops stay silent here.
        if (currentDialogue.voiceItemDescriptions) PrepareVoice("shop_purchased", null);
        else PrepareVoice(null, null);
        if (string.IsNullOrEmpty(purchase.purchasedPhrase)) OpenShopList(currentShopListIndex);
        else ShowMessage(ConvertColorTags(Localization.T(purchase.purchasedPhrase)), () => OpenShopList(currentShopListIndex));
    }

    private void ShowMessage(string text, Action onContinue)
    {
        ClearChoices();
        ClearShopRows();
        mode = DialogueMode.Message;
        pendingContinue = onContinue;
        SetSpeakerName(currentDialogue != null ? currentDialogue.npcName : string.Empty);
        StartTyping(text);
    }

    private void SetSpeakerName(string name)
    {
        if (speakerNameText != null) speakerNameText.text = LocalizeSpeakerName(name ?? string.Empty);
    }

    private void Advance()
    {
        DialogueLine line = GetCurrentLine();
        if (line == null)
        {
            EndDialogue();
            return;
        }
        if (line.nextLineIndex == DialogueLine.AutoNextLine) JumpTo(currentIndex + 1);
        else JumpTo(line.nextLineIndex);
    }

    private void JumpTo(int lineIndex)
    {
        if (currentDialogue == null || lineIndex < 0 || lineIndex >= currentDialogue.lines.Count)
        {
            EndDialogue();
            return;
        }
        currentIndex = lineIndex;
        ShowLine();
    }

    private void ClearChoices()
    {
        for (int i = 0; i < spawnedChoices.Count; i++)
        {
            if (spawnedChoices[i] != null) Destroy(spawnedChoices[i]);
        }
        spawnedChoices.Clear();
        if (choicesSection != null) choicesSection.SetActive(false);
    }

    private void ClearShopRows()
    {
        for (int i = 0; i < spawnedShopRows.Count; i++)
        {
            if (spawnedShopRows[i] != null) Destroy(spawnedShopRows[i]);
        }
        spawnedShopRows.Clear();

        // The shop section also owns the Exit button. Rows are cleared whenever
        // the UI leaves the item list (purchase description, purchase result,
        // exit phrase, normal dialogue line), so the Exit button must disappear
        // together with the rows and only return in SpawnShopRows.
        SetShopSectionActive(false);
    }
}
