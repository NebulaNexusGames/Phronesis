using System.Collections.Generic;
using UnityEngine;

public enum GameLanguage
{
    Russian = 0,
    English = 1
}

/// <summary>
/// Tiny runtime localization. Authored game text is Russian, so text is looked
/// up in both directions: Russian source -> English when English is active, and
/// English source (weapon names, death screen) -> Russian when Russian is active.
/// Unknown strings are returned unchanged, so it is safe to pass anything.
/// </summary>
public static class Localization
{
    private static readonly Dictionary<string, string> RuToEn = new Dictionary<string, string>();
    private static readonly Dictionary<string, string> EnToRu = new Dictionary<string, string>();

    public static GameLanguage Language { get; private set; } = GameLanguage.Russian;
    public static event System.Action LanguageChanged;

    static Localization()
    {
        // ---- Pause menu / settings UI ----
        Pair("Пауза", "Paused");
        Pair("Продолжить", "Resume");
        Pair("Настройки", "Settings");
        Pair("Загрузка", "Loading");
        Pair("Фото режим", "Photo Mode");
        Pair("Повтор ACE (F5)", "ACE Replay (F5)");
        Pair("Начать запись (F5)", "Start recording (F5)");
        Pair("Остановить и сохранить (F5)", "Stop and save (F5)");
        Pair("Запись реплея началась", "Replay recording started");
        Pair("Реплей ACE сохранён", "ACE replay saved");
        Pair("Не удалось сохранить реплей", "Could not save replay");
        Pair("Сейчас нельзя начать запись реплея", "Replay recording cannot start right now");
        Pair("Реплеи ACE", "ACE Replays");
        Pair("Обновить", "Refresh");
        Pair("Открыть", "Open");
        Pair("В меню", "To Menu");
        Pair("Сначала", "Restart");
        Pair("Свободная камера", "Free Camera");
        Pair("Камера игрока", "Player Camera");
        Pair("Камера сцены", "Scene Camera");
        Pair("След. камера", "Next Camera");
        Pair("Скрыть (Tab)", "Hide UI (Tab)");
        Pair("Пока нет реплеев. Запись реплеев отключена.", "No replays yet. Replay recording is disabled.");
        Pair("Запись реплеев отключена.", "Replay recording is disabled.");
        Pair("ЛКМ — открыть реплей • записи хранятся на этом устройстве", "Click to open a replay • clips are stored on this device");
        Pair("Не удалось прочитать реплей", "Could not read replay");
        Pair("В этой сцене не удалось найти актёров реплея", "Could not find replay actors in this scene");
        Pair("Не удалось запустить ACE реплей", "Could not start ACE replay");
        Pair("Выход в главное меню", "Exit to Main Menu");
        Pair("Назад", "Back");
        Pair("Управление", "Controls");
        Pair("Игрок 1", "Player 1");
        Pair("Игрок 2", "Player 2");
        Pair("Игрок 1 (Blu/Love)", "Player 1 (Blu/Love)");
        Pair("Игрок 2 (Rose)", "Player 2 (Rose)");
        Pair("Язык", "Language");
        Pair("Звук", "Audio");
        Pair("Русский", "Russian");
        Pair("Английский", "English");
        Pair("Общая громкость", "Master Volume");
        Pair("Громкость музыки", "Music Volume");
        Pair("Громкость эффектов", "SFX Volume");
        Pair("Нажмите клавишу...", "Press a key...");
        Pair("Отмена (Esc)", "Cancel (Esc)");
        Pair("Сбросить", "Reset");

        // ---- Graphics settings ----
        Pair("Графика", "Graphics");
        Pair("Качество графики", "Graphics Quality");
        Pair("Низкое", "Low");
        Pair("Среднее", "Medium");
        Pair("Высокое", "High");
        Pair("Ультра", "Ultra");
        Pair("Масштаб рендера", "Render Scale");
        Pair("Сглаживание", "Anti-Aliasing");
        Pair("Выкл", "Off");
        Pair("Вкл", "On");
        Pair("Тени", "Shadows");
        Pair("Вертикальная синхронизация", "V-Sync");
        Pair("Полноэкранный режим", "Fullscreen Mode");
        Pair("Оконный", "Windowed");
        Pair("Полный", "Fullscreen");
        Pair("Ограничение FPS", "FPS Limit");
        Pair("Без ограничения", "Unlimited");

        // ---- Gameplay settings ----
        Pair("Геймплей", "Gameplay");
        Pair("Показатель урона", "Damage Numbers");
        Pair("Игровое время", "Game Time");

        // ---- Actions (settings rows) ----
        Pair("Право", "Right");
        Pair("Лево", "Left");
        Pair("Прыжок", "Jump");
        Pair("Дэш", "Dash");
        Pair("Присяд", "Crouch");
        Pair("Взаимодействие", "Interact");
        Pair("Бег", "Run");
        Pair("Восстановление ХП (Love)", "Heal (Love)");
        Pair("Разделение/Слияние (Love)", "Split/Merge (Love)");
        Pair("Атака (Love)", "Attack (Love)");
        Pair("Щит (Love)", "Shield (Love)");

        // ---- Photo mode overlay ----
        Pair("P-Пауза", "P-Pause");
        Pair("C-Скрыть интерфейс фото режима", "C-Hide photo mode UI");
        Pair("F12-Скриншот", "F12-Screenshot");
        Pair("Скриншот сохранён", "Screenshot saved");
        Pair("Не удалось сохранить скриншот", "Failed to save screenshot");

        // ---- In-world interaction prompts ----
        Pair("Подобрать", "Pick up");
        Pair("Торговать", "Trade");
        Pair("Говорить", "Talk");
        Pair("Зайти", "Enter");
        Pair("Выйти", "Exit");
        Pair("Нажать", "Press");
        Pair("Отодвинуть", "Move aside");
        Pair("Не хватает шардов.", "Not enough shards.");
        Pair("Разбей стазис-кристалл: жми", "Break the stasis crystal: press");
        Pair("Сохранить", "Save");
        Pair("Воскресить", "Revive");

        // ---- Main menu / saves ----
        Pair("Играть", "Play");
        Pair("Выход", "Exit");
        Pair("Сохранения", "Saves");
        Pair("Прогресс сохранён", "Progress saved");
        Pair("Удалить ли файл?", "Delete this file?");
        Pair("Да", "Yes");
        Pair("Нет", "No");

        // ---- Shop UI ----
        Pair("Выход ", "Exit ");

        // ---- Death screen ----
        Pair("Вы мертвы, не большой сюрприз", "You Are Dead, not big surprise");
        Pair("Нажмите R, чтобы перезапустить", "Press R to restart");

        // ---- Weapons ----
        Pair("Меч", "Sword");
        Pair("Молот", "Hammer");
        Pair("Фрисби", "Frisbee");
        Pair("Кислота", "Acid");
        Pair("Коса", "Scythe");
        Pair("Нож", "Knife");
        Pair("Пусто", "Empty");

        // ---- Weapon tooltip descriptions & stats ----
        Pair("+1 урон", "+1 damage");
        Pair("+2 урона", "+2 damage");
        Pair("Нельзя использовать за блу", "Cannot be used as Blu");
        Pair("Нельзя использовать за розу", "Cannot be used as Rose");
        Pair("В момент удара создается ударная волна которая несется вперед пока не столкнется с чем либо нанеся урон",
            "When striking, a shockwave is created that travels forward until it hits something, dealing damage");
        Pair("+1 урон от ударной волны", "+1 shockwave damage");
        Pair("Нож позволяет делать рывки даже в воздухе. Во время рывка любой кто попадется на пути получит урон. Но остановит владельца",
            "The knife allows dashing even in midair. During a dash, anyone in its path takes damage, but stops its wielder");
        Pair("В момент атаки заставляет владельца подлететь. урон накапливается с длительностью полета в атаке.",
            "On attack, it makes its wielder fly up. Damage builds up with the duration of flight in the attack.");
        Pair("Урона", "Damage");
        Pair("При броске пролетает какое то расстояние а после возвращается к владельцу",
            "When thrown, it flies a certain distance and then returns to its owner");
        Pair("Проходит сквозь врагов", "Passes through enemies");
        Pair("При броске отскакивает от любых препятствий.", "When thrown, it bounces off any obstacles.");
        Pair("+1 доп урон от отскакивания от врагов", "+1 bonus damage from bouncing off enemies");
        Pair("-1 урон от отскакивания от неодушевленных объектов (Ниже стартового показателя урон не падает)",
            "-1 damage from bouncing off inanimate objects (Damage never drops below its starting value)");
        Pair("При броске разбивается если столкнется с чем либо и выпускает облако кислотного дыма",
            "When thrown, it shatters upon hitting anything and releases a cloud of acid smoke");
        Pair("+1 урон в секунду от нахождения в дыму", "+1 damage per second while in the smoke");
        Pair("Наносит урон игроку", "Damages the player");

        // ---- Boss HUD ----
        Pair("Меха любовь", "Mecha Love");
        Pair("Меха Розы", "Mecha Rose");
        Pair("Меха Блу", "Mecha Blu");

        // ---- Saves ----
        Pair("Прохождение завершено", "Run completed");
        Pair("Завершённое прохождение нельзя загрузить", "A completed run cannot be loaded");

        // ---- Ending credits ----
        Pair("Спасибо за прохождение Alpha Версии!\nВ будущем все будет куда лучше.",
            "Thanks for playing the Alpha version!\nEverything will be much better in the future.");
        Pair("Список произведений откуда бралось различное медиа:\nEna\nEna Dream BBQ\nDoors(Roblox)\nOVERCHESS",
            "Works that provided various media:\nEna\nEna Dream BBQ\nDoors (Roblox)\nOVERCHESS");
        Pair("Список тех частей игры над которыми работала нейросеть:\nКод\nЗвук\nАнимации торговцев",
            "Parts of the game made with the help of AI:\nCode\nSound\nMerchant animations");
        Pair("Если хотите повеселиться\nВ следующем прохождении\nНапишите на клавиатуре фразу\nDevMode",
            "If you want to have some fun,\nin your next playthrough\ntype the phrase\nDevMode");
        Pair("Спасибо за прохождение.\nУвидимся в Beta 1",
            "Thanks for playing.\nSee you in Beta 1");
        Pair("Пробел / Enter — пропустить", "Space / Enter — skip");
        Pair("Идём в меню...", "Returning to the menu...");

        // ---- Dialogue: VimbimbrareTest ----
        Pair("Кипер", "Keeper");
        Pair("Игрок", "Player");
        Pair("Привет! Чего хочешь?", "Hi! What do you want?");
        Pair("Хочу что нибудь преобрести", "I'd like to buy something");
        Pair("Расскажи что нибудь", "Tell me something");
        Pair("Вот весь мой арсенал. выбирайте на любой вкус и цвет.",
            "This is my whole arsenal. Choose whatever suits your taste.");
        Pair("Окей! о чем рассказать?", "Okay! What would you like to hear about?");
        Pair("Где мы?", "Where are we?");
        Pair("Кто я?", "Who am I?");
        Pair("Кто ты?", "Who are you?");
        Pair("Что продаешь?", "What do you sell?");
        Pair("Это пещеры кристально чистой любви! Разве вам как филгрейту этих мест не должно быть известно?",
            "These are the caves of crystal-pure love! As a Feelgrate of these lands, shouldn't you know that?");
        Pair("Не велите казнить но это совершенно глупый вопрос. Вы воплощение любви! Филгрейт этого региона!",
            "Don't have me executed, but that's a truly silly question. You are the embodiment of love! The Feelgrate of this region!");
        Pair("Простой продавец. кто еще? правда сейчас мой бизнес настолько в упадке... Оно и понятно. тут кроме кристаликатов и той пугающей машины похожей на вас нет ничего уже 10 лет.",
            "Just a simple merchant. Who else? Though my business is in such decline now... Understandably. For ten years there has been nothing here but crystallites and that scary machine that looks like you.");
        Pair("Раньше всяким торговал. но после того как эта жестянка психанула пришлось начать торговать оружием. Надеюсь проблемами мне это не обернется. после вашего ухода в стазис без оружия тут стало не возможно выжить. Вам бы тоже не помешало что нибудь купить.",
            "I used to trade all sorts of things. But after that tin can lost its mind, I had to start selling weapons. I hope it won't bring me trouble. After you went into stasis, surviving here without weapons became impossible. You could use a purchase too.");

        // ---- Dialogue: hero reactions (Blu/Rose/Love) ----
        // These two fragments are translated independently so the authored
        // blue/pink colour boundary in "Любовь" survives a language change.
        Pair("Люб", "Lo");
        Pair("овь", "ve");
        Pair("Любовь", "Love");
        Pair("Кристальные пещеры... {pause:0.4}Вот это да. {slow}Столько света под землёй{/slow}, и всё это — из кристаллов?",
            "The crystal caves... {pause:0.4}Wow. {slow}So much light underground{/slow}, and all of it from crystals?");
        Pair("Воплощение любви?.. {pause:0.35}{slow}Вот это новость.{/slow} Услышать такое от торговца оружием — вдвойне.",
            "The embodiment of love?.. {pause:0.35}{slow}That's news.{/slow} Hearing it from a weapons merchant makes it even stranger.");
        Pair("Простой продавец... {pause:0.3}{slow}А выглядишь так, будто знаешь здесь каждый камень.{/slow}",
            "A simple merchant... {pause:0.3}{slow}You look like you know every stone in this place.{/slow}");
        Pair("Столько оружия... {pause:0.3}Оно всё настоящее? {slow}И вы правда этим торгуете?{/slow}",
            "All these weapons... {pause:0.3}Are they all real? {slow}And you actually sell them?{/slow}");

        Pair("До скорого!", "See you soon!");
        Pair("Хороший выбор.", "A good choice.");
        Pair("Спасибо за покупку!", "Thanks for the purchase!");
        Pair("Купить", "Buy");
        Pair("Вернуться к товарам", "Back to goods");
        Pair("Кчау!", "Kchau!");
        Pair("Напоминает мне о чем то более квадратном чем этот мир... Не  важно.",
            "Reminds me of something more square than this world... Never mind.");
        Pair("ХАОС! ХАОС!", "CHAOS! CHAOS!");
        Pair("Как оно  вообще  может отскакивать если это огромное лезвие в виде диска?",
            "How can it even bounce if it's a huge disc-shaped blade?");
        Pair("ПС3 и коиши фумо в комплект НЕ ИДЕТ!", "PS3 and Koishi Fumo are NOT included!");

        // ---- Cartographer shop ----
        Pair("Картограф", "Cartographer");
        Pair("Карта", "Map");
        Pair("Локатор", "Locator");
        Pair("Волшебный маяк", "Magic Beacon");
        Pair("А, путники! Я картограф этих земель. Карты, локаторы и волшебные маяки — всё у меня.",
            "Ah, travelers! I am the cartographer of these lands. Maps, locators and magic beacons — all here.");
        Pair("Берегите себя. Без карты здесь легко заблудиться.",
            "Take care. Without a map it is easy to get lost here.");
        Pair("Говорят первые карты начали рисовать по приказу некого клавишного инструмента с ножками. Филгрейты его прогоняли а когда он ушел филгрейты начали самовоспломинятся каждое утро... Интересная история но кажется неканоничной. ты же не горишь каждое утро ведь так?",
            "They say the first maps were drawn on the orders of some keyed instrument with legs. The Feelgrates chased it away, and when it left, the Feelgrates began to spontaneously combust every morning... An interesting story, but it seems non-canonical. You don't catch fire every morning, do you?");
        Pair("Неизвестное изобретение. откуда оно в этом мире? Ладно оно будет в любом случае полезным.",
            "An unknown invention. Where did it come from in this world? Well, it will be useful in any case.");
        Pair("Оно было бесполезным но я внес некоторые правки.",
            "It was useless, but I made some adjustments.");
        Pair("Локатор не куплен — положение на карте неизвестно",
            "No locator — your position on the map is unknown");
        Pair("Волшебный маяк не куплен — метки ставить нельзя",
            "No magic beacon — you cannot place markers");
        Pair("Розовая метка — вы · ЛКМ по карте — поставить метку",
            "Pink marker is you · LMB on the map to place a marker");
        Pair("До метки: {0} м · ПКМ — убрать",
            "Distance to marker: {0} m · RMB to remove");
        Pair("Уже куплено.", "Already purchased.");

        // ---- Boss arena intro ----
        Pair("Роза", "Rose");
        Pair("Блу", "Blu");
        Pair("Это еще кто?", "Who is this?");
        Pair("Он слишком похож на нас...", "He looks too much like us...");
        Pair("Не важно кто это. смотри. оно разрушило кнопку вызова фуникулера. нам теперь не покинуть пещеры.",
            "It doesn't matter who it is. Look. It destroyed the funicular call button. We can't leave the caves now.");
        Pair("И что же нам делать?", "So what do we do?");
        Pair("Не знаю но мне кажется...", "I don't know, but it seems to me...");
        Pair("ОНО НАС ХОЧЕТ УБИТЬ!", "IT WANTS TO KILL US!");
    }

    private static void Pair(string ru, string en)
    {
        if (!string.IsNullOrEmpty(ru) && !RuToEn.ContainsKey(ru)) RuToEn[ru] = en;
        if (!string.IsNullOrEmpty(en) && !EnToRu.ContainsKey(en)) EnToRu[en] = ru;
    }

    public static void SetLanguage(GameLanguage language)
    {
        if (Language == language) return;
        Language = language;
        LanguageChanged?.Invoke();
    }

    public static string T(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (Language == GameLanguage.Russian)
            return EnToRu.TryGetValue(text, out string ru) ? ru : text;
        return RuToEn.TryGetValue(text, out string en) ? en : text;
    }

    /// <summary>Russian source -> English, independent of the active language.</summary>
    public static string ToEnglish(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return RuToEn.TryGetValue(text, out string en) ? en : text;
    }

    /// <summary>English source -> Russian, independent of the active language.</summary>
    public static string ToRussian(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return EnToRu.TryGetValue(text, out string ru) ? ru : text;
    }

    public static string ActionLabel(PlayerAction action)
    {
        string ru;
        switch (action)
        {
            case PlayerAction.Right: ru = "Право"; break;
            case PlayerAction.Left: ru = "Лево"; break;
            case PlayerAction.Jump: ru = "Прыжок"; break;
            case PlayerAction.Dash: ru = "Дэш"; break;
            case PlayerAction.Crouch: ru = "Присяд"; break;
            case PlayerAction.Interact: ru = "Взаимодействие"; break;
            case PlayerAction.Run: ru = "Бег"; break;
            case PlayerAction.Heal: ru = "Восстановление ХП (Love)"; break;
            case PlayerAction.Merge: ru = "Разделение/Слияние (Love)"; break;
            case PlayerAction.Attack: ru = "Атака (Love)"; break;
            case PlayerAction.Shield: ru = "Щит (Love)"; break;
            default: ru = action.ToString(); break;
        }
        return T(ru);
    }

    public static string KeyLabel(KeyCode key)
    {
        switch (key)
        {
            case KeyCode.Mouse0: return Language == GameLanguage.Russian ? "ЛКМ" : "LMB";
            case KeyCode.Mouse1: return Language == GameLanguage.Russian ? "ПКМ" : "RMB";
            case KeyCode.Mouse2: return Language == GameLanguage.Russian ? "СКМ" : "MMB";
            case KeyCode.LeftShift:
            case KeyCode.RightShift: return "Shift";
            case KeyCode.LeftControl:
            case KeyCode.RightControl: return "Ctrl";
            case KeyCode.LeftAlt:
            case KeyCode.RightAlt: return "Alt";
            case KeyCode.Return:
            case KeyCode.KeypadEnter: return "Enter";
            case KeyCode.Space: return "Space";
            case KeyCode.UpArrow: return Language == GameLanguage.Russian ? "Вверх" : "Up";
            case KeyCode.DownArrow: return Language == GameLanguage.Russian ? "Вниз" : "Down";
            case KeyCode.LeftArrow: return Language == GameLanguage.Russian ? "Влево" : "Left";
            case KeyCode.RightArrow: return Language == GameLanguage.Russian ? "Вправо" : "Right";
            default: return key.ToString();
        }
    }
}
