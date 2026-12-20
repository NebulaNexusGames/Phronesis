using System;
using System.Collections.Generic;
using UnityEngine;

[CreateAssetMenu(fileName = "NewDialogue", menuName = "Dialogue/Dialogue Asset")]
public class DialogueAsset : ScriptableObject
{
    [Header("Кто говорит")]
    public string npcName = "NPC";
    public string playerName = "Player";

    [Header("Портреты по умолчанию")]
    public Sprite npcPortrait;
    public Sprite playerPortrait;

    [Header("Голоса по умолчанию")]
    public AudioClip npcVoice;
    public AudioClip playerVoice;

    [Header("Магазин")]
    [Tooltip("Диалог работает как магазин: аватары скрыты, доступны ноды товаров и покупки")]
    public bool isShop;

    [Header("Реплики (nextLineIndex = -1 значит конец диалога)")]
    public int startIndex;
    public List<DialogueLine> lines = new List<DialogueLine>();

    public List<DialogueShopList> shopLists = new List<DialogueShopList>();
    public List<DialoguePurchase> purchases = new List<DialoguePurchase>();
    public ShopSellerAnimationSettings sellerAnimations = new ShopSellerAnimationSettings();

    [Header("Магазин: фраза при выходе")]
    [TextArea(2, 3)] public string shopExitPhrase = "До скорого!";

    [Header("Магазин: описания оружия")]
    public List<WeaponShopDescription> weaponDescriptions = new List<WeaponShopDescription>();

    [Header("Магазин: фиксированные предметы (не оружие)")]
    [Tooltip("Если список не пуст, магазин продаёт эти предметы вместо оружия. Цена берётся из предмета.")]
    public List<DialogueFixedItem> fixedItems = new List<DialogueFixedItem>();

    [Header("Магазин: озвучивать описания")]
    [Tooltip("Выключено у картографа: у него нет озвучки описаний и похвалы за покупку.")]
    public bool voiceItemDescriptions = true;

    [Header("Магазин: узел голоса при выходе")]
    [Tooltip("Имя голосового клипа прощания (пусто = shop_exit).")]
    public string shopExitNode = "";
}

[Serializable]
public class DialogueFixedItem
{
    [Tooltip("Идентификатор для PlayerMap.Unlock: map, locator, beacon")]
    public string itemId;
    public string displayName;

    [TextArea(2, 6)]
    public string description;

    [Min(0)] public int price = 10;
    public Sprite icon;
}

[Serializable]
public class DialogueLine
{
    public const int AutoNextLine = -2;
    public const int EndDialogue = -1;

    [Tooltip("Говорит игрок (иначе — персонаж)")]
    public bool isPlayerSpeaking;

    [Tooltip("Реплика покажется и диалог сразу на ней закончится")]
    public bool endDialogueOnThisLine;

    [Tooltip("-2 = авто (следующая строка по порядку), -1 = конец диалога, 0+ = перейти к строке с этим индексом")]
    public int nextLineIndex = AutoNextLine;

    [Tooltip("Показать список товаров сразу после этой реплики")]
    public bool showShopList;

    [HideInInspector] public int shopListIndex = -1;

    [HideInInspector] public string nodeId;
    [HideInInspector] public Vector2 nodePosition;

    [TextArea(2, 6)] public string text;

    public Sprite npcPortraitOverride;
    public Sprite playerPortraitOverride;

    [Tooltip("Пусто = дефолтное имя из настроек ассета")]
    public string npcNameOverride;

    [Tooltip("Пусто = дефолтное имя из настроек ассета")]
    public string playerNameOverride;

    [Tooltip("Пусто = дефолтный голос говорящего из ассета")]
    public AudioClip npcVoiceOverride;

    [Tooltip("Пусто = дефолтный голос говорящего из ассета")]
    public AudioClip playerVoiceOverride;

    [Tooltip("Пусто = реплика продолжается по кнопке/клику, иначе в конце появятся кнопки выбора")]
    public List<DialogueChoice> choices = new List<DialogueChoice>();
}

[Serializable]
public class DialogueChoice
{
    [TextArea(1, 3)] public string choiceText;
    public int nextLineIndex = -1;

    [Tooltip("Если >= 0, эта кнопка открывает список товаров, а не реплику")]
    public int shopListIndex = -1;
}

[Serializable]
public class DialogueShopList
{
    public string nodeId;
    public Vector2 nodePosition;

    public List<DialogueShopItem> items = CreateItems();

    public static List<DialogueShopItem> CreateItems()
    {
        List<DialogueShopItem> result = new List<DialogueShopItem>();
        for (int i = 0; i < 3; i++) result.Add(new DialogueShopItem());
        return result;
    }
}

[Serializable]
public class DialogueShopItem
{
    [Min(0)] public int price = 10;

    [HideInInspector] public int purchaseIndex = -1;
}

[Serializable]
public class DialoguePurchase
{
    public string nodeId;
    public Vector2 nodePosition;

    [TextArea(2, 4)]
    [Tooltip("Фраза продавца сразу после выбора товара")]
    public string selectedPhrase = "Хороший выбор.";

    [TextArea(2, 4)]
    [Tooltip("Фраза продавца после успешной покупки")]
    public string purchasedPhrase = "Спасибо за покупку!";

    public List<DialogueChoice> choices = CreateChoices();

    public static List<DialogueChoice> CreateChoices()
    {
        return new List<DialogueChoice>
        {
            new DialogueChoice { choiceText = "Купить", nextLineIndex = -1 },
            new DialogueChoice { choiceText = "Вернуться к товарам", nextLineIndex = -1, shopListIndex = -1 }
        };
    }
}

[Serializable]
public class WeaponShopDescription
{
    public WeaponDefinition weapon;

    [TextArea(2, 4)]
    public string description;
}

[Serializable]
public class ShopSellerAnimationSettings
{
    [Tooltip("Имя объекта продавца в сцене, если аниматор не указан явно")]
    public string sellerObjectName = "ShopKeeper";

    public Animator animator;

    [Tooltip("Состояние/триггер приветствия")]
    public string greetingState = "Greeting";

    [Tooltip("Состояние/триггер разговора")]
    public string talkState = "Talk";

    [Tooltip("Состояние/триггер благодарности за покупку")]
    public string thankYouState = "ThankYou";

    [Tooltip("Состояние/триггер прощания")]
    public string farewellState = "Farewell";

    public AnimationClip greetingClip;
    public AnimationClip talkClip;
    public AnimationClip thankYouClip;
    public AnimationClip farewellClip;
}
