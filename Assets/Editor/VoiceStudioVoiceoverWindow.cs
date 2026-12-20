using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Generates dialogue voiceovers with a locally running VoiceStudio
/// (https://github.com/debpalash/VoiceStudio) through its native /generate API.
///
/// Why /generate and not the ElevenLabs-compatible route: the ElevenLabs route
/// truncates Cyrillic text (a Russian sentence comes back as a fraction of a
/// second), while /generate renders it correctly. VoiceStudio stays a separate
/// desktop app; nothing of it is copied into the Unity project.
///
/// Clips are written next to the existing takes and DialogueUI finds them by
/// node id, no scene wiring needed:
///   Assets/Resources/Dialogue/Vimbimbrare/&lt;nodeId&gt;.wav      (Russian)
///   Assets/Resources/Dialogue/Vimbimbrare/&lt;nodeId&gt;_en.wav   (English)
/// Replaced .mp3 takes are moved to VoiceBackups/VoiceStudioReplaced/ instead
/// of being deleted.
/// </summary>
public class VoiceStudioVoiceoverWindow : EditorWindow
{
    private const string PrefPrefix = "Phronesis.VoiceStudio.";
    private const string VoiceFolder = "Assets/Resources/Dialogue/Vimbimbrare";
    private const string BackupFolder = "VoiceBackups/VoiceStudioReplaced";

    [Serializable]
    private class EngineInfo
    {
        public string id;
        public string display_name;
        public bool available;
        public string reason;
        public string[] preset_voices;
    }

    [Serializable]
    private class EngineList
    {
        public string family;
        public string active;
        public EngineInfo[] backends;
    }

    private class Job
    {
        public string NodeId;
        public string Text;
        public string Voice;
        public string Language;
        public string BaseName;
        public float Speed = 1f;
    }

    private static readonly string[] SpeakerNameHintsRose = { "Роза", "Роз", "Rose" };
    private static readonly string[] SpeakerNameHintsBlu = { "Блу", "Blu" };
    private static readonly string[] SpeakerNameHintsKeeper = { "Кипер", "Keeper" };
    private static readonly string[] SpeakerNameHintsMapper = { "Картограф", "Cartographer", "Mapper" };

    private string baseUrl;
    private string engineId;
    private string defaultVoice;
    private string roseVoice;
    private string bluVoice;
    private string keeperVoice;
    private string mapperVoice;
    private float keeperSpeed = 1f;
    private float mapperSpeed = 0.95f;
    private bool overwriteExisting = true;
    private bool generateRussian = true;
    private bool generateEnglish = true;
    private bool skipPlayerLines;

    private DialogueAsset dialogueAsset;
    private string testText = "Привет! Это тестовая озвучка из VoiceStudio.";
    private string testVoice;

    private string activeEngine = "";
    private string availableVoices = "";
    private Vector2 scroll;

    // Async job runner
    private readonly Queue<Job> queue = new Queue<Job>();
    private UnityWebRequest activeRequest;
    private Job activeJob;
    private int totalJobs;
    private int doneJobs;
    private int failedJobs;
    private bool processing;

    [MenuItem("Tools/Phronesis/VoiceStudio Voiceover")]
    public static void Open()
    {
        var window = GetWindow<VoiceStudioVoiceoverWindow>("VoiceStudio");
        window.minSize = new Vector2(520f, 460f);
    }

    private void OnEnable()
    {
        baseUrl = EditorPrefs.GetString(PrefPrefix + "Url", "http://127.0.0.1:3900");
        engineId = EditorPrefs.GetString(PrefPrefix + "Engine", "cosyvoice");
        // Older projects stored the previous engine. CosyVoice 3 is the voice
        // every installed take was generated with, so upgrade the stale value.
        if (engineId == "supertonic3") engineId = "cosyvoice";
        defaultVoice = EditorPrefs.GetString(PrefPrefix + "DefaultVoice", "F3");
        roseVoice = EditorPrefs.GetString(PrefPrefix + "RoseVoice", "F3");
        bluVoice = EditorPrefs.GetString(PrefPrefix + "BluVoice", "M3");
        keeperVoice = EditorPrefs.GetString(PrefPrefix + "KeeperVoice", "M1");
        mapperVoice = EditorPrefs.GetString(PrefPrefix + "MapperVoice", "M5");
        keeperSpeed = EditorPrefs.GetFloat(PrefPrefix + "KeeperSpeed", 1f);
        mapperSpeed = EditorPrefs.GetFloat(PrefPrefix + "MapperSpeed", 0.95f);
        overwriteExisting = EditorPrefs.GetBool(PrefPrefix + "Overwrite", true);
        generateRussian = EditorPrefs.GetBool(PrefPrefix + "Russian", true);
        generateEnglish = EditorPrefs.GetBool(PrefPrefix + "English", true);
        skipPlayerLines = EditorPrefs.GetBool(PrefPrefix + "SkipPlayer", false);
        EditorApplication.update += Tick;
    }

    private void OnDisable()
    {
        EditorApplication.update -= Tick;
        if (activeRequest != null)
        {
            activeRequest.Dispose();
            activeRequest = null;
        }
        processing = false;
    }

    private void SavePrefs()
    {
        EditorPrefs.SetString(PrefPrefix + "Url", baseUrl);
        EditorPrefs.SetString(PrefPrefix + "Engine", engineId);
        EditorPrefs.SetString(PrefPrefix + "DefaultVoice", defaultVoice);
        EditorPrefs.SetString(PrefPrefix + "RoseVoice", roseVoice);
        EditorPrefs.SetString(PrefPrefix + "BluVoice", bluVoice);
        EditorPrefs.SetString(PrefPrefix + "KeeperVoice", keeperVoice);
        EditorPrefs.SetString(PrefPrefix + "MapperVoice", mapperVoice);
        EditorPrefs.SetFloat(PrefPrefix + "KeeperSpeed", keeperSpeed);
        EditorPrefs.SetFloat(PrefPrefix + "MapperSpeed", mapperSpeed);
        EditorPrefs.SetBool(PrefPrefix + "Overwrite", overwriteExisting);
        EditorPrefs.SetBool(PrefPrefix + "Russian", generateRussian);
        EditorPrefs.SetBool(PrefPrefix + "English", generateEnglish);
        EditorPrefs.SetBool(PrefPrefix + "SkipPlayer", skipPlayerLines);
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.LabelField("VoiceStudio", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Локальная бесплатная озвучка. Запусти VoiceStudio (API на порту 3900) и " +
            "выбери движок во вкладке Models. Инструмент пишет wav прямо в " +
            "Assets/Resources/Dialogue/Vimbimbrare; старые mp3 уходят в " +
            "VoiceBackups/VoiceStudioReplaced, а не удаляются.",
            MessageType.Info);

        EditorGUILayout.Space();
        EditorGUI.BeginChangeCheck();
        baseUrl = EditorGUILayout.TextField("API URL", baseUrl);
        engineId = EditorGUILayout.TextField("Движок", engineId);
        defaultVoice = EditorGUILayout.TextField("Голос по умолчанию", defaultVoice);
        roseVoice = EditorGUILayout.TextField("Голос Розы", roseVoice);
        bluVoice = EditorGUILayout.TextField("Голос Блу", bluVoice);
        keeperVoice = EditorGUILayout.TextField("Голос Кипера", keeperVoice);
        mapperVoice = EditorGUILayout.TextField("Голос Картографа", mapperVoice);
        keeperSpeed = EditorGUILayout.Slider("Темп Кипера", keeperSpeed, 0.7f, 1.3f);
        mapperSpeed = EditorGUILayout.Slider("Темп Картографа", mapperSpeed, 0.7f, 1.3f);
        if (EditorGUI.EndChangeCheck()) SavePrefs();

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Проверить подключение", GUILayout.Height(24f))) CheckConnection();
            if (GUILayout.Button("Открыть VoiceStudio", GUILayout.Height(24f))) LaunchApp();
        }

        if (!string.IsNullOrEmpty(activeEngine))
        {
            EditorGUILayout.HelpBox("Активный движок: " + activeEngine +
                                    (string.IsNullOrEmpty(availableVoices) ? string.Empty : "\nГолоса: " + availableVoices),
                                    MessageType.None);
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Генерация из диалога", EditorStyles.boldLabel);
        dialogueAsset = (DialogueAsset)EditorGUILayout.ObjectField("Диалог", dialogueAsset, typeof(DialogueAsset), false);
        using (new EditorGUILayout.HorizontalScope())
        {
            generateRussian = EditorGUILayout.ToggleLeft("Русский", generateRussian, GUILayout.Width(90f));
            generateEnglish = EditorGUILayout.ToggleLeft("English", generateEnglish, GUILayout.Width(100f));
            overwriteExisting = EditorGUILayout.ToggleLeft("Перезаписывать", overwriteExisting, GUILayout.Width(120f));
            skipPlayerLines = EditorGUILayout.ToggleLeft("Пропускать реплики игрока", skipPlayerLines);
        }
        SavePrefs();

        using (new EditorGUI.DisabledScope(processing || dialogueAsset == null))
        {
            if (GUILayout.Button("Сгенерировать озвучку диалога", GUILayout.Height(28f)))
                GenerateDialogue(dialogueAsset);
        }
        using (new EditorGUI.DisabledScope(processing))
        {
            if (GUILayout.Button("Сгенерировать интро босса (Part One + Part Two)", GUILayout.Height(24f)))
                GenerateBossIntro();
        }
        EditorGUILayout.Space();
        using (new EditorGUI.DisabledScope(processing))
        {
            if (GUILayout.Button("Переозвучить ВСЁ: все диалоги + магазин", GUILayout.Height(32f)))
                GenerateAll();
        }
        EditorGUILayout.HelpBox(
            "«ВСЁ» берёт каждый DialogueAsset в проекте, все реплики Кипера, Розы, Блу и Картографа " +
            "(RU + EN), плюс короткие магазинные фразы (shop_selected / shop_purchased / shop_exit / " +
            "mapper_farewell). Интонация и произношение задаются в Assets/Editor/VoiceStudio/VoiceStudioDirection.cs.",
            MessageType.None);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Тестовая фраза", EditorStyles.boldLabel);
        testText = EditorGUILayout.TextArea(testText, GUILayout.MinHeight(48f));
        testVoice = EditorGUILayout.TextField("Голос для теста", testVoice);
        using (new EditorGUI.DisabledScope(processing))
        {
            if (GUILayout.Button("Озвучить тест → Vimbimbrare/_voicestudio_test.wav"))
                GenerateTest();
        }

        if (processing)
        {
            EditorGUILayout.Space();
            float progress = totalJobs > 0 ? (float)doneJobs / totalJobs : 0f;
            EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(false, 20f), progress,
                doneJobs + " / " + totalJobs + (failedJobs > 0 ? "  (ошибок: " + failedJobs + ")" : string.Empty));
            EditorGUILayout.LabelField("Текущая реплика: " + (activeJob != null ? activeJob.NodeId : "…"));
            if (GUILayout.Button("Остановить")) StopProcessing();
        }

        EditorGUILayout.EndScrollView();
    }

    // ------------------------------------------------------------------ actions

    private void CheckConnection()
    {
        string url = TrimBase(baseUrl) + "/engines/tts";
        using (var req = UnityWebRequest.Get(url))
        {
            req.timeout = 15;
            var op = req.SendWebRequest();
            while (!op.isDone) { }

            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError("[VoiceStudio] Не удалось подключиться: " + DescribeError(req) +
                               "\nЗапущен ли VoiceStudio?");
                activeEngine = "";
                return;
            }

            try
            {
                var list = JsonUtility.FromJson<EngineList>(req.downloadHandler.text);
                activeEngine = list != null ? list.active : "";
                var info = list != null ? FindEngine(list.backends, list.active) : null;
                availableVoices = info != null && info.preset_voices != null
                    ? string.Join(", ", info.preset_voices)
                    : "";
                Debug.Log("[VoiceStudio] Подключено. Активный движок: " + activeEngine +
                          (string.IsNullOrEmpty(availableVoices) ? "" : " · голоса: " + availableVoices));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[VoiceStudio] Ответ получен, но разобрать не удалось: " + e.Message);
            }
        }
    }

    private static EngineInfo FindEngine(EngineInfo[] backends, string id)
    {
        if (backends == null) return null;
        foreach (var backend in backends)
            if (backend != null && backend.id == id) return backend;
        return null;
    }

    private void GenerateDialogue(DialogueAsset asset)
    {
        if (asset == null) return;
        var jobs = new List<Job>();
        AddAssetJobs(jobs, asset, skipPlayerLines);
        StartJobs(jobs);
    }

    /// <summary>Every DialogueAsset in the project plus the voiced shop barks.</summary>
    private void GenerateAll()
    {
        var jobs = new List<Job>();
        string[] guids = AssetDatabase.FindAssets("t:DialogueAsset");
        var paths = new List<string>(guids.Length);
        foreach (string guid in guids) paths.Add(AssetDatabase.GUIDToAssetPath(guid));
        paths.Sort(StringComparer.OrdinalIgnoreCase);

        foreach (string path in paths)
        {
            var asset = AssetDatabase.LoadAssetAtPath<DialogueAsset>(path);
            if (asset == null) continue;
            AddAssetJobs(jobs, asset, false);
        }

        foreach (var clip in VoiceStudioDirection.ShortClips)
        {
            string voice = ResolveVoice(clip.Speaker);
            if (generateRussian)
                jobs.Add(new Job { NodeId = clip.BaseName, Text = clip.Ru, Voice = voice, Language = "ru", BaseName = clip.BaseName, Speed = clip.Speed });
            if (generateEnglish)
                jobs.Add(new Job { NodeId = clip.BaseName, Text = clip.En, Voice = voice, Language = "en", BaseName = clip.BaseName + "_en", Speed = clip.Speed });
        }

        Debug.Log("[VoiceStudio] Полная переозвучка: диалогов " + paths.Count + ", файлов " + jobs.Count + ".");
        StartJobs(jobs);
    }

    private void AddAssetJobs(List<Job> jobs, DialogueAsset asset, bool skipPlayer)
    {
        foreach (var line in asset.lines)
        {
            if (line == null || string.IsNullOrEmpty(line.nodeId) || string.IsNullOrWhiteSpace(line.text)) continue;

            if (line.isPlayerSpeaking)
            {
                if (skipPlayer)
                {
                    Debug.Log("[VoiceStudio] Пропуск реплики игрока: " + line.nodeId);
                    continue;
                }
                AddDuoTakes(jobs, line.nodeId, line.text);
                continue;
            }

            string speaker = !string.IsNullOrEmpty(line.npcNameOverride) ? line.npcNameOverride : asset.npcName;
            string voice = ResolveVoice(speaker);
            float speed = SpeedForSpeaker(speaker);

            if (generateRussian)
                jobs.Add(new Job { NodeId = line.nodeId, Text = TextFor(line.nodeId, false, line.text), Voice = voice, Language = "ru", BaseName = line.nodeId, Speed = speed });
            if (generateEnglish)
                jobs.Add(new Job { NodeId = line.nodeId, Text = TextFor(line.nodeId, true, line.text), Voice = voice, Language = "en", BaseName = line.nodeId + "_en", Speed = speed });
        }
    }

    /// <summary>Player (duo) takes: Blu and Rose clips for one node, RU and EN.</summary>
    private void AddDuoTakes(List<Job> jobs, string nodeId, string ruText)
    {
        if (generateRussian)
        {
            string ru = TextFor(nodeId, false, ruText);
            jobs.Add(new Job { NodeId = nodeId + "_blu", Text = ru, Voice = BluVoice(), Language = "ru", BaseName = nodeId + "_blu_ru" });
            jobs.Add(new Job { NodeId = nodeId + "_rose", Text = ru, Voice = RoseVoice(), Language = "ru", BaseName = nodeId + "_rose_ru" });
        }
        if (generateEnglish)
        {
            string en = TextFor(nodeId, true, ruText);
            jobs.Add(new Job { NodeId = nodeId + "_blu", Text = en, Voice = BluVoice(), Language = "en", BaseName = nodeId + "_blu_en" });
            jobs.Add(new Job { NodeId = nodeId + "_rose", Text = en, Voice = RoseVoice(), Language = "en", BaseName = nodeId + "_rose_en" });
        }
    }

    private void GenerateBossIntro()
    {
        string[] paths =
        {
            "Assets/Scripts/Dialogue/BossIntroPartOne.asset",
            "Assets/Scripts/Dialogue/BossIntroPartTwo.asset"
        };
        var jobs = new List<Job>();
        foreach (string path in paths)
        {
            var asset = AssetDatabase.LoadAssetAtPath<DialogueAsset>(path);
            if (asset == null)
            {
                Debug.LogWarning("[VoiceStudio] Не найден диалог: " + path);
                continue;
            }
            AddAssetJobs(jobs, asset, false);
        }
        StartJobs(jobs);
    }

    /// <summary>
    /// Directed text for one line: performance/pronunciation direction when the
    /// line has it, otherwise the authored text with DialogueUI markers converted.
    /// The subtitle itself is never changed.
    /// </summary>
    private static string TextFor(string nodeId, bool english, string authoredRu)
    {
        string directed;
        if (VoiceStudioDirection.TryGet(nodeId, english, out directed)) return directed;

        string source = english ? Localization.ToEnglish(authoredRu) : authoredRu;
        source = VoiceStudioDirection.FromAuthoring(source);
        return english ? TtsEnglish(source) : source;
    }

    private float SpeedForSpeaker(string speaker)
    {
        if (ContainsAny(speaker, SpeakerNameHintsMapper)) return mapperSpeed;
        if (ContainsAny(speaker, SpeakerNameHintsKeeper)) return keeperSpeed;
        return 1f;
    }

    private void GenerateTest()
    {
        string voice = !string.IsNullOrEmpty(testVoice) ? testVoice : defaultVoice;
        StartJobs(new List<Job>
        {
            new Job
            {
                NodeId = "_voicestudio_test",
                Text = testText,
                Voice = voice,
                Language = "ru",
                BaseName = "_voicestudio_test"
            }
        });
    }

    private string ResolveVoice(string speaker)
    {
        if (ContainsAny(speaker, SpeakerNameHintsRose)) return RoseVoice();
        if (ContainsAny(speaker, SpeakerNameHintsBlu)) return BluVoice();
        if (ContainsAny(speaker, SpeakerNameHintsKeeper)) return KeeperVoice();
        if (ContainsAny(speaker, SpeakerNameHintsMapper)) return MapperVoice();
        return string.IsNullOrEmpty(defaultVoice) ? "M1" : defaultVoice;
    }

    private string RoseVoice()
    {
        return string.IsNullOrEmpty(roseVoice) ? (string.IsNullOrEmpty(defaultVoice) ? "F3" : defaultVoice) : roseVoice;
    }

    private string BluVoice()
    {
        return string.IsNullOrEmpty(bluVoice) ? (string.IsNullOrEmpty(defaultVoice) ? "M3" : defaultVoice) : bluVoice;
    }

    private string KeeperVoice()
    {
        return string.IsNullOrEmpty(keeperVoice) ? (string.IsNullOrEmpty(defaultVoice) ? "M1" : defaultVoice) : keeperVoice;
    }

    private string MapperVoice()
    {
        return string.IsNullOrEmpty(mapperVoice) ? (string.IsNullOrEmpty(defaultVoice) ? "M5" : defaultVoice) : mapperVoice;
    }

    private static bool ContainsAny(string text, string[] needles)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (string needle in needles)
            if (text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    /// <summary>
    /// Text sent to the TTS engine for an English line. De-shouts ALL CAPS
    /// lines, which Supertonic otherwise spells out ("IT WANTS TO KILL US!"
    /// comes back garbled). The displayed subtitle is untouched.
    /// </summary>
    private static string TtsEnglish(string english)
    {
        return IsShouting(english) ? ToSentenceCase(english) : english;
    }

    private static bool IsShouting(string text)
    {
        int upper = 0, lower = 0;
        foreach (char c in text)
        {
            if (char.IsUpper(c)) upper++;
            else if (char.IsLower(c)) lower++;
        }
        return upper >= 6 && upper > lower * 3;
    }

    private static string ToSentenceCase(string text)
    {
        var sb = new StringBuilder(text.ToLowerInvariant());
        bool capitalize = true;
        for (int i = 0; i < sb.Length; i++)
        {
            char c = sb[i];
            if (capitalize && char.IsLetter(c))
            {
                sb[i] = char.ToUpperInvariant(c);
                capitalize = false;
            }
            else if (c == '.' || c == '!' || c == '?')
            {
                capitalize = true;
            }
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------- async runner

    private void StartJobs(List<Job> jobs)
    {
        if (processing)
        {
            Debug.LogWarning("[VoiceStudio] Генерация уже идёт.");
            return;
        }
        if (jobs.Count == 0)
        {
            Debug.LogWarning("[VoiceStudio] Нет реплик для генерации.");
            return;
        }

        queue.Clear();
        foreach (var job in jobs) queue.Enqueue(job);
        totalJobs = jobs.Count;
        doneJobs = 0;
        failedJobs = 0;
        processing = true;
        Directory.CreateDirectory(VoiceFolder);
        Debug.Log("[VoiceStudio] Старт генерации: " + totalJobs + " файл(ов).");
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
    }

    private void StopProcessing()
    {
        if (activeRequest != null)
        {
            activeRequest.Abort();
            activeRequest.Dispose();
            activeRequest = null;
        }
        queue.Clear();
        processing = false;
        EditorUtility.ClearProgressBar();
        Debug.LogWarning("[VoiceStudio] Генерация остановлена.");
    }

    private void Tick()
    {
        if (!processing) return;

        if (activeRequest == null)
        {
            if (queue.Count == 0)
            {
                FinishBatch();
                return;
            }
            StartNext();
        }

        if (activeRequest != null && activeRequest.isDone)
        {
            FinishActive();
            return;
        }

        if (activeRequest != null)
        {
            float progress = totalJobs > 0 ? (float)doneJobs / totalJobs : 0f;
            EditorUtility.DisplayProgressBar("VoiceStudio", "Генерация " + activeJob.NodeId, progress);
        }
    }

    private void StartNext()
    {
        activeJob = queue.Dequeue();
        string wavPath = Path.Combine(VoiceFolder, activeJob.BaseName + ".wav");
        if (!overwriteExisting && File.Exists(wavPath))
        {
            Debug.Log("[VoiceStudio] Уже существует, пропуск: " + wavPath);
            doneJobs++;
            activeJob = null;
            return;
        }

        if (string.IsNullOrEmpty(activeJob.Voice))
        {
            Debug.LogError("[VoiceStudio] Не задан голос для " + activeJob.NodeId + "; пропуск.");
            failedJobs++;
            doneJobs++;
            activeJob = null;
            return;
        }

        string url = TrimBase(baseUrl) + "/generate";
        var form = new List<IMultipartFormSection>
        {
            new MultipartFormDataSection("text", activeJob.Text),
            new MultipartFormDataSection("language", activeJob.Language),
            new MultipartFormDataSection("engine", engineId)
        };

        if (LooksLikePresetVoice(activeJob.Voice))
            form.Add(new MultipartFormDataSection("preset_voice", activeJob.Voice));
        else
            form.Add(new MultipartFormDataSection("profile_id", activeJob.Voice));

        if (Math.Abs(activeJob.Speed - 1f) > 0.001f)
            form.Add(new MultipartFormDataSection("speed",
                activeJob.Speed.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));

        activeRequest = UnityWebRequest.Post(url, form);
        activeRequest.downloadHandler = new DownloadHandlerBuffer();
        // CPU voice models can take a while on the first, cold render.
        activeRequest.timeout = 300;
        activeRequest.SendWebRequest();
    }

    private static bool LooksLikePresetVoice(string voice)
    {
        if (string.IsNullOrEmpty(voice) || voice.Length != 2) return false;
        if (voice[0] != 'M' && voice[0] != 'F') return false;
        return voice[1] >= '1' && voice[1] <= '5';
    }

    private void FinishActive()
    {
        var req = activeRequest;
        var job = activeJob;
        activeRequest = null;
        activeJob = null;

        if (req.result == UnityWebRequest.Result.Success)
        {
            byte[] audio = req.downloadHandler.data;
            if (audio != null && audio.Length > 1000)
            {
                Directory.CreateDirectory(VoiceFolder);
                string wavPath = Path.Combine(VoiceFolder, job.BaseName + ".wav");
                MoveAsideOldTakes(job.BaseName);
                File.WriteAllBytes(wavPath, audio);
                doneJobs++;
                Debug.Log("[VoiceStudio] OK: " + wavPath + " (" + audio.Length + " байт)");
            }
            else
            {
                failedJobs++;
                doneJobs++;
                Debug.LogError("[VoiceStudio] Пустой аудиоответ для " + job.NodeId);
            }
        }
        else
        {
            failedJobs++;
            doneJobs++;
            Debug.LogError("[VoiceStudio] Ошибка для " + job.NodeId + ": " + DescribeError(req));
        }

        req.Dispose();
        EditorUtility.ClearProgressBar();

        if (queue.Count == 0)
        {
            FinishBatch();
        }
    }

    private void FinishBatch()
    {
        processing = false;
        EditorUtility.ClearProgressBar();
        AssetDatabase.Refresh();
        Debug.Log("[VoiceStudio] Готово. Файлов: " + doneJobs + ", ошибок: " + failedJobs + ".");
    }

    /// <summary>
    /// Moves an existing take with the same base name (mp3/ogg/wav) out of
    /// Resources so Unity never sees two clips for one dialogue node. Nothing
    /// is deleted: files land in VoiceBackups/VoiceStudioReplaced.
    /// </summary>
    private static void MoveAsideOldTakes(string baseName)
    {
        string[] extensions = { ".mp3", ".ogg", ".wav", ".aiff" };
        foreach (string ext in extensions)
        {
            string source = Path.Combine(VoiceFolder, baseName + ext);
            if (!File.Exists(source)) continue;

            Directory.CreateDirectory(BackupFolder);
            string target = Path.Combine(BackupFolder, baseName + ext);
            if (File.Exists(target)) target = Path.Combine(BackupFolder, baseName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ext);

            try
            {
                File.Move(source, target);
                Debug.Log("[VoiceStudio] Старый файл сохранён: " + target);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[VoiceStudio] Не удалось убрать старый " + source + ": " + e.Message);
            }
        }
    }

    // -------------------------------------------------------------------- utils

    private static string TrimBase(string value)
    {
        return (string.IsNullOrEmpty(value) ? "http://127.0.0.1:3900" : value).TrimEnd('/');
    }

    private static string DescribeError(UnityWebRequest req)
    {
        string body = req.downloadHandler != null ? req.downloadHandler.text : string.Empty;
        if (!string.IsNullOrEmpty(body) && body.Length > 500) body = body.Substring(0, 500) + "…";
        return req.responseCode + " " + req.error + (string.IsNullOrEmpty(body) ? string.Empty : " | " + body);
    }

    private static void LaunchApp()
    {
        string exe = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "VoiceStudio", "VoiceStudio.exe");
        if (File.Exists(exe))
        {
            System.Diagnostics.Process.Start(exe);
        }
        else
        {
            EditorUtility.DisplayDialog(
                "VoiceStudio",
                "VoiceStudio.exe не найден.\n\nУстанови VoiceStudio 0.6.0:\n" +
                "https://github.com/debpalash/VoiceStudio/releases/tag/v0.6.0",
                "OK");
        }
    }
}
