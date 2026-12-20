using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// Directed TTS text for every voiced dialogue line.
///
/// Two jobs live here:
///
/// 1. Performance direction. Supertonic-3 has no emotion parameter, so the
///    delivery is shaped with punctuation, [pause], [slow] and [fast] — the
///    SSML-lite markers VoiceStudio renders on every engine. Authoring tags
///    from DialogueUI ({pause:0.4}, {slow}...{/slow}) are converted as well.
/// 2. Pronunciation. Respellings, expanded numbers and rewritten words that
///    the engine mangles ("10 лет" -> "десять лет", "не возможно" ->
///    "невозможно", English leading "It"). Subtitles keep the authored text;
///    only the text sent to the engine differs.
/// </summary>
public static class VoiceStudioDirection
{
    public sealed class Line
    {
        public readonly string Ru;
        public readonly string En;

        public Line(string ru, string en)
        {
            Ru = ru;
            En = en;
        }
    }

    /// <summary>A short phrase that is not a DialogueAsset line (shop barks).</summary>
    public sealed class ShortClip
    {
        public readonly string BaseName;
        public readonly string Speaker;
        public readonly float Speed;
        public readonly string Ru;
        public readonly string En;

        public ShortClip(string baseName, string speaker, float speed, string ru, string en)
        {
            BaseName = baseName;
            Speaker = speaker;
            Speed = speed;
            Ru = ru;
            En = en;
        }
    }

    private static readonly Dictionary<string, Line> Directed = new Dictionary<string, Line>(StringComparer.Ordinal)
    {
        // ---- Boss arena intro ----
        { "boss_intro_1", new Line(
            "Это ещё кто?",
            "Who is this?") },
        { "boss_intro_2", new Line(
            "[slow]Он слишком похож на нас…[/slow]",
            "[slow]He looks too much like us…[/slow]") },
        { "boss_intro_3", new Line(
            "Не важно, кто это. Смотри: оно разрушило кнопку вызова фуникулёра. [slow]Нам теперь не покинуть пещеры.[/slow]",
            "It doesn't matter who this is. Look — it destroyed the funicular call button. [slow]We can't leave the caves now.[/slow]") },
        { "boss_intro_4", new Line(
            "И что же нам делать?",
            "So what do we do?") },
        { "boss_intro_5", new Line(
            "Не знаю… [pause 250ms] но мне кажется…",
            "I don't know… [pause 250ms] but it seems to me…") },
        { "boss_intro_6", new Line(
            "[fast]Оно нас хочет убить![/fast]",
            "[fast]It wants to kill us![/fast]") },

        // ---- Keeper (VimbimbrareTest) ----
        { "bc797f9ebb64897489efce871e79cbaa", new Line(
            "Привет! [pause 150ms] Чего хочешь?",
            "Hi! [pause 150ms] What do you want?") },
        { "99c7528a03b4fa9439959766eda4af94", new Line(
            "Вот весь мой арсенал. [slow]Выбирайте на любой вкус и цвет.[/slow]",
            "This is my whole arsenal. [slow]Choose whatever suits your taste.[/slow]") },
        { "795349e6d26b43746bc5892f802b3e49", new Line(
            "Окей! О чём рассказать?",
            "Okay! What would you like to hear about?") },
        { "2228201f86b33594dac47f1f66f457ec", new Line(
            "Это пещеры кристально чистой любви! [pause 200ms] Разве вам, как филгрейту этих мест, не должно быть известно?",
            "These are the caves of crystal-pure love! [pause 200ms] As a Feelgrate of these lands, shouldn't you know that?") },
        { "9ea59e8a5f5cf8f43be309cf51da9d54", new Line(
            "Не велите казнить, но это совершенно глупый вопрос. [pause 150ms] Вы — воплощение любви! [slow]Филгрейт этого региона![/slow]",
            "Don't have me executed, but that's a truly silly question. [pause 150ms] You are the embodiment of love! [slow]The Feelgrate of this region![/slow]") },
        { "b725fabfd8817ef4f8e6b47852bfa97c", new Line(
            "Простой продавец. Кто ещё? Правда, сейчас мой бизнес настолько в упадке… [pause 200ms] Оно и понятно: тут, кроме кристаликатов и той пугающей машины, похожей на вас, нет ничего уже десять лет.",
            "Just a simple merchant. Who else? Though my business is in such decline now… [pause 200ms] Understandably: for ten years there has been nothing here but crystallites and that scary machine that looks like you.") },
        { "127220b8edebd394c945c00d728f5c75", new Line(
            "Раньше всяким торговал. Но после того, как эта жестянка психанула, пришлось начать торговать оружием. [pause 200ms] Надеюсь, проблемами мне это не обернётся. После вашего ухода в стазис без оружия тут стало невозможно выжить. [slow]Вам бы тоже не помешало что-нибудь купить.[/slow]",
            "I used to trade all sorts of things. But after that tin can lost its mind, I had to start selling weapons. [pause 200ms] I hope it won't bring me trouble. After you went into stasis, surviving here without weapons became impossible. [slow]You could use a purchase too.[/slow]") },

        // ---- Player duo (Blu + Rose) ----
        { "pl_where", new Line(
            "Кристальные пещеры… [pause 400ms] Вот это да. [slow]Столько света под землёй[/slow], и всё это — из кристаллов?",
            "The crystal caves… [pause 400ms] Wow. [slow]So much light underground[/slow], and all of it from crystals?") },
        { "pl_who", new Line(
            "Воплощение любви?.. [pause 350ms] [slow]Вот это новость.[/slow] Услышать такое от торговца оружием — вдвойне.",
            "The embodiment of love?.. [pause 350ms] [slow]That's news.[/slow] Hearing it from a weapons merchant makes it even stranger.") },
        { "pl_keeper", new Line(
            "Простой продавец… [pause 300ms] [slow]А выглядишь так, будто знаешь здесь каждый камень.[/slow]",
            "A simple merchant… [pause 300ms] [slow]You look like you know every stone in this place.[/slow]") },
        { "pl_wares", new Line(
            "Столько оружия… [pause 300ms] Оно всё настоящее? И вы правда этим торгуете?",
            "All these weapons… [pause 300ms] Are they all real? And you actually sell them?") },

        // ---- Cartographer ----
        { "mapper_greeting", new Line(
            "А, путники! [pause 200ms] Я картограф этих земель. [slow]Карты, локаторы и волшебные маяки[/slow] — всё у меня.",
            "Ah, travelers! [pause 200ms] I am the cartographer of these lands. [slow]Maps, locators and magic beacons[/slow] — all here.") }
    };

    /// <summary>Voiced phrases that DialogueUI loads by clip name, not by asset line.</summary>
    public static readonly ShortClip[] ShortClips =
    {
        new ShortClip("shop_selected", "Кипер", 1f,
            "Хороший выбор.",
            "A good choice."),
        new ShortClip("shop_purchased", "Кипер", 1f,
            "Спасибо за покупку!",
            "Thanks for the purchase!"),
        new ShortClip("shop_exit", "Кипер", 1f,
            "До скорого!",
            "See you soon!"),
        new ShortClip("mapper_farewell", "Картограф", 0.95f,
            "Берегите себя. [pause 200ms] Без карты здесь легко заблудиться.",
            "Take care. [pause 200ms] Without a map it is easy to get lost here.")
    };

    /// <summary>Directed text for a known node, if one exists.</summary>
    public static bool TryGet(string nodeId, bool english, out string text)
    {
        text = null;
        if (string.IsNullOrEmpty(nodeId)) return false;

        Line line;
        if (!Directed.TryGetValue(nodeId, out line) || line == null) return false;

        text = english ? line.En : line.Ru;
        return !string.IsNullOrEmpty(text);
    }

    /// <summary>
    /// Converts DialogueUI's authoring markers into VoiceStudio speech markup:
    /// {pause:0.4} -> [pause 400ms], {slow} -> [slow], {fast} -> [fast].
    /// Unknown markers are dropped instead of being spoken.
    /// </summary>
    public static string FromAuthoring(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        text = PauseMarker.Replace(text, delegate(Match match)
        {
            if (!match.Groups[1].Success) return "[pause]";

            double seconds;
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
                return "[pause]";

            int milliseconds = (int)Math.Round(seconds * 1000.0);
            if (milliseconds < 50) milliseconds = 50;
            return "[pause " + milliseconds + "ms]";
        });

        text = text.Replace("{slow}", "[slow]")
                   .Replace("{/slow}", "[/slow]")
                   .Replace("{fast}", "[fast]")
                   .Replace("{/fast}", "[/fast]")
                   .Replace("{normal}", string.Empty)
                   .Replace("{/normal}", string.Empty);

        text = AnyMarker.Replace(text, string.Empty);
        return Regex.Replace(text, @"[ \t]{2,}", " ").Trim();
    }

    private static readonly Regex PauseMarker =
        new Regex(@"\{pause\s*:?\s*([0-9]*\.?[0-9]+)?\s*\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AnyMarker =
        new Regex(@"\{[^{}]*\}", RegexOptions.CultureInvariant);
}
