using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

public class DialogueGraphWindow : EditorWindow
{
    private DialogueAsset asset;
    private DialogueGraphView view;

    [MenuItem("Assets/Edit Dialogue Graph", priority = 2000)]
    private static void OpenFromProjectBrowser()
    {
        Open(Selection.activeObject as DialogueAsset);
    }

    [MenuItem("Assets/Edit Dialogue Graph", true)]
    private static bool ValidateOpenFromProjectBrowser()
    {
        return Selection.activeObject is DialogueAsset;
    }

    public static void Open(DialogueAsset dialogueAsset)
    {
        if (dialogueAsset == null) return;
        DialogueGraphWindow window = GetWindow<DialogueGraphWindow>();
        window.titleContent = new GUIContent((dialogueAsset.isShop ? "Магазин: " : "Диалог: ") + dialogueAsset.name);
        window.Load(dialogueAsset);
    }

    private void Load(DialogueAsset dialogueAsset)
    {
        asset = dialogueAsset;
        BuildInterface();
        if (view != null) view.Populate(asset);
    }

    private void BuildInterface()
    {
        rootVisualElement.Clear();

        view = new DialogueGraphView();
        view.StretchToParentSize();
        rootVisualElement.Add(view);

        Toolbar toolbar = new Toolbar();

        Label header = new Label(asset != null ? asset.name : "(нет ассета)");
        header.style.marginLeft = 8f;
        header.style.marginRight = 12f;
        header.style.unityFontStyleAndWeight = FontStyle.Bold;
        toolbar.Add(header);

        toolbar.Add(new ToolbarButton(view.AddNewLineNode) { text = "+ Реплика" });
        if (asset != null && asset.isShop)
        {
            toolbar.Add(new ToolbarButton(view.AddNewShopListNode) { text = "+ Список товаров" });
            toolbar.Add(new ToolbarButton(view.AddNewPurchaseNode) { text = "+ Покупка" });
            toolbar.Add(new ToolbarButton(view.EnsureSellerAnimationsNode) { text = "Анимации продавца" });
        }
        toolbar.Add(new ToolbarButton(Save) { text = "Сохранить" });
        toolbar.Add(new ToolbarButton(() => view.FrameAll()) { text = "Вписать в экран" });

        rootVisualElement.Add(toolbar);
        rootVisualElement.Add(BuildCharacterSettingsRow());
    }

    private VisualElement BuildCharacterSettingsRow()
    {
        Toolbar row = new Toolbar();

        Toggle shopToggle = new Toggle("IsShop (магазин)") { value = asset.isShop };
        shopToggle.style.width = 190f;
        shopToggle.RegisterValueChangedCallback(evt =>
        {
            asset.isShop = evt.newValue;
            EditorUtility.SetDirty(asset);
            titleContent = new GUIContent((asset.isShop ? "Магазин: " : "Диалог: ") + asset.name);
            Load(asset);
        });
        row.Add(shopToggle);

        TextField npcNameField = new TextField("Персонаж") { value = asset.npcName };
        npcNameField.style.width = 220f;
        npcNameField.RegisterValueChangedCallback(evt =>
        {
            asset.npcName = evt.newValue;
            EditorUtility.SetDirty(asset);
        });
        row.Add(npcNameField);

        if (!asset.isShop)
        {
            ObjectField npcPortraitField = new ObjectField("портрет") { objectType = typeof(Sprite), value = asset.npcPortrait };
            npcPortraitField.style.width = 250f;
            npcPortraitField.RegisterValueChangedCallback(evt =>
            {
                asset.npcPortrait = evt.newValue as Sprite;
                EditorUtility.SetDirty(asset);
            });
            row.Add(npcPortraitField);
        }

        TextField playerNameField = new TextField("Игрок") { value = asset.playerName };
        playerNameField.style.width = 220f;
        playerNameField.RegisterValueChangedCallback(evt =>
        {
            asset.playerName = evt.newValue;
            EditorUtility.SetDirty(asset);
        });
        row.Add(playerNameField);

        if (!asset.isShop)
        {
            ObjectField playerPortraitField = new ObjectField("портрет") { objectType = typeof(Sprite), value = asset.playerPortrait };
            playerPortraitField.style.width = 250f;
            playerPortraitField.RegisterValueChangedCallback(evt =>
            {
                asset.playerPortrait = evt.newValue as Sprite;
                EditorUtility.SetDirty(asset);
            });
            row.Add(playerPortraitField);
        }

        Toolbar voiceRow = new Toolbar();

        ObjectField npcVoiceField = new ObjectField("Голос персонажа") { objectType = typeof(AudioClip), value = asset.npcVoice };
        npcVoiceField.style.width = 300f;
        npcVoiceField.RegisterValueChangedCallback(evt =>
        {
            asset.npcVoice = evt.newValue as AudioClip;
            EditorUtility.SetDirty(asset);
        });
        voiceRow.Add(npcVoiceField);

        ObjectField playerVoiceField = new ObjectField("Голос игрока") { objectType = typeof(AudioClip), value = asset.playerVoice };
        playerVoiceField.style.width = 300f;
        playerVoiceField.RegisterValueChangedCallback(evt =>
        {
            asset.playerVoice = evt.newValue as AudioClip;
            EditorUtility.SetDirty(asset);
        });
        voiceRow.Add(playerVoiceField);

        VisualElement column = new VisualElement();
        column.Add(row);
        column.Add(voiceRow);
        if (asset.isShop)
        {
            Toolbar shopRow = new Toolbar();
            TextField exitPhrase = new TextField("Фраза выхода из магазина") { value = asset.shopExitPhrase };
            exitPhrase.style.width = 420f;
            exitPhrase.RegisterValueChangedCallback(evt =>
            {
                asset.shopExitPhrase = evt.newValue;
                EditorUtility.SetDirty(asset);
            });
            shopRow.Add(exitPhrase);
            column.Add(shopRow);
        }
        return column;
    }

    private void Save()
    {
        if (view == null || asset == null) return;
        view.SaveToAsset();
        EditorUtility.SetDirty(asset);
        AssetDatabase.SaveAssetIfDirty(asset);
        ShowNotification(new GUIContent("Сохранено"), 0.7f);
    }

    private void OnDisable()
    {
        if (view == null || !view.Populated || asset == null) return;
        view.SaveToAsset();
        EditorUtility.SetDirty(asset);
    }
}

public class DialogueGraphView : GraphView
{
    public bool Populated { get; private set; }

    private DialogueAsset asset;
    private StartMarkerNode startNode;
    private readonly List<LineNode> lineNodes = new List<LineNode>();
    private readonly List<ShopListNode> shopListNodes = new List<ShopListNode>();
    private readonly List<PurchaseNode> purchaseNodes = new List<PurchaseNode>();
    private SellerAnimationsNode sellerAnimationsNode;

    public DialogueGraphView()
    {
        SetupZoom(ContentZoomer.DefaultMinScale, ContentZoomer.DefaultMaxScale);
        this.AddManipulator(new ContentDragger());
        this.AddManipulator(new SelectionDragger());
        this.AddManipulator(new RectangleSelector());

        GridBackground grid = new GridBackground();
        Insert(0, grid);
        grid.StretchToParentSize();
    }

    public override List<Port> GetCompatiblePorts(Port startPort, NodeAdapter nodeAdapter)
    {
        return ports
            .Where(port => port.direction != startPort.direction && port.node != startPort.node)
            .ToList();
    }

    public override void BuildContextualMenu(ContextualMenuPopulateEvent evt)
    {
        evt.menu.MenuItems().Clear();
        Vector2 position = LocalToGraphPosition(evt.localMousePosition);
        evt.menu.AppendAction("Добавить реплику", a => AddLineNode(position, NewLine()));
        if (asset != null && asset.isShop)
        {
            evt.menu.AppendAction("Добавить список товаров", a => AddShopListNode(position, NewShopList()));
            evt.menu.AppendAction("Добавить покупку", a => AddPurchaseNode(position, NewPurchase()));
            evt.menu.AppendAction("Анимации продавца", a => EnsureSellerAnimationsNode(position));
        }
    }

    private Vector2 LocalToGraphPosition(Vector2 localPosition)
    {
        Vector3 result = viewTransform.matrix.inverse.MultiplyPoint3x4(localPosition);
        return new Vector2(result.x, result.y);
    }

    private static DialogueLine NewLine()
    {
        return new DialogueLine
        {
            text = "...",
            nextLineIndex = DialogueLine.AutoNextLine
        };
    }

    private static DialogueShopList NewShopList()
    {
        return new DialogueShopList
        {
            items = DialogueShopList.CreateItems()
        };
    }

    private static DialoguePurchase NewPurchase()
    {
        return new DialoguePurchase
        {
            selectedPhrase = "Хороший выбор.",
            purchasedPhrase = "Спасибо за покупку!",
            choices = DialoguePurchase.CreateChoices()
        };
    }

    public void AddNewLineNode()
    {
        Rect center = contentRect;
        Vector2 position = LocalToGraphPosition(new Vector2(center.width * 0.5f, center.height * 0.5f));
        AddLineNode(position, NewLine());
    }

    public void AddNewShopListNode()
    {
        Vector2 position = LocalToGraphPosition(new Vector2(contentRect.width * 0.5f, contentRect.height * 0.5f));
        AddShopListNode(position, NewShopList());
    }

    public void AddNewPurchaseNode()
    {
        Vector2 position = LocalToGraphPosition(new Vector2(contentRect.width * 0.5f, contentRect.height * 0.5f));
        AddPurchaseNode(position, NewPurchase());
    }

    public void EnsureSellerAnimationsNode()
    {
        EnsureSellerAnimationsNode(LocalToGraphPosition(new Vector2(contentRect.width * 0.5f, contentRect.height * 0.5f)));
    }

    private void AddLineNode(Vector2 position, DialogueLine line)
    {
        LineNode node = new LineNode(this, line, asset);
        node.SetPosition(new Rect(position, new Vector2(340f, 240f)));
        AddElement(node);
        lineNodes.Add(node);
    }

    private void AddShopListNode(Vector2 position, DialogueShopList list)
    {
        ShopListNode node = new ShopListNode(this, list);
        node.SetPosition(new Rect(position, new Vector2(330f, 250f)));
        AddElement(node);
        shopListNodes.Add(node);
    }

    private void AddPurchaseNode(Vector2 position, DialoguePurchase purchase)
    {
        PurchaseNode node = new PurchaseNode(this, purchase);
        node.SetPosition(new Rect(position, new Vector2(340f, 320f)));
        AddElement(node);
        purchaseNodes.Add(node);
    }

    private void EnsureSellerAnimationsNode(Vector2 position)
    {
        if (sellerAnimationsNode != null && Contains(sellerAnimationsNode)) return;
        if (asset.sellerAnimations == null) asset.sellerAnimations = new ShopSellerAnimationSettings();
        sellerAnimationsNode = new SellerAnimationsNode(asset.sellerAnimations);
        sellerAnimationsNode.SetPosition(new Rect(position, new Vector2(340f, 320f)));
        AddElement(sellerAnimationsNode);
    }

    public void RemoveEdge(Edge edge)
    {
        RemoveElement(edge);
    }

    public void Populate(DialogueAsset source)
    {
        DeleteElements(graphElements.ToList());
        startNode = null;
        lineNodes.Clear();
        shopListNodes.Clear();
        purchaseNodes.Clear();
        sellerAnimationsNode = null;
        asset = source;

        if (asset.lines.Count == 0)
        {
            asset.lines.Add(NewLine());
            asset.startIndex = 0;
        }

        if (asset.isShop && asset.shopLists.Count == 0) asset.shopLists.Add(NewShopList());
        if (asset.isShop && asset.purchases.Count == 0) asset.purchases.Add(NewPurchase());

        for (int i = 0; i < asset.lines.Count; i++)
        {
            DialogueLine line = asset.lines[i];
            if (string.IsNullOrEmpty(line.nodeId)) line.nodeId = GUID.Generate().ToString();
            if (line.nodePosition == Vector2.zero)
                line.nodePosition = new Vector2(160f + 380f * Mathf.FloorToInt(i / 8f), 60f + 260f * (i % 8));
        }

        foreach (DialogueLine line in asset.lines) AddLineNode(line.nodePosition, line);

        if (asset.isShop)
        {
            for (int i = 0; i < asset.shopLists.Count; i++)
            {
                DialogueShopList list = asset.shopLists[i];
                if (string.IsNullOrEmpty(list.nodeId)) list.nodeId = GUID.Generate().ToString();
                while (list.items.Count < 3) list.items.Add(new DialogueShopItem());
                if (list.items.Count > 3) list.items.RemoveRange(3, list.items.Count - 3);
                if (list.nodePosition == Vector2.zero) list.nodePosition = new Vector2(560f, 60f + 300f * i);
                AddShopListNode(list.nodePosition, list);
            }

            for (int i = 0; i < asset.purchases.Count; i++)
            {
                DialoguePurchase purchase = asset.purchases[i];
                if (string.IsNullOrEmpty(purchase.nodeId)) purchase.nodeId = GUID.Generate().ToString();
                while (purchase.choices.Count < 2) purchase.choices.Add(new DialogueChoice());
                if (purchase.choices.Count > 2) purchase.choices.RemoveRange(2, purchase.choices.Count - 2);
                if (purchase.nodePosition == Vector2.zero) purchase.nodePosition = new Vector2(960f, 60f + 360f * i);
                AddPurchaseNode(purchase.nodePosition, purchase);
            }

            if (asset.sellerAnimations == null) asset.sellerAnimations = new ShopSellerAnimationSettings();
            EnsureSellerAnimationsNode(new Vector2(960f, 500f));
        }

        startNode = new StartMarkerNode();
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        foreach (LineNode node in lineNodes)
        {
            Rect rect = node.GetPosition();
            if (rect.x < minX) minX = rect.x;
            if (rect.y < minY) minY = rect.y;
        }
        if (minX == float.MaxValue)
        {
            minX = 0f;
            minY = 0f;
        }
        startNode.SetPosition(new Rect(minX - 280f, minY + 40f, 150f, 50f));
        AddElement(startNode);

        for (int i = 0; i < asset.lines.Count && i < lineNodes.Count; i++)
        {
            DialogueLine line = asset.lines[i];
            LineNode node = lineNodes[i];

            int next = line.nextLineIndex;
            if (next == DialogueLine.AutoNextLine) next = i + 1;
            if (next >= 0 && next < lineNodes.Count) Connect(node.NextOutput, lineNodes[next].Input);

            IReadOnlyList<LineNode.ChoiceRow> rows = node.Rows;
            for (int c = 0; c < line.choices.Count && c < rows.Count; c++)
            {
                DialogueChoice choice = line.choices[c];
                if (choice.shopListIndex >= 0 && choice.shopListIndex < shopListNodes.Count)
                    Connect(rows[c].Port, shopListNodes[choice.shopListIndex].Input);
                else if (choice.nextLineIndex >= 0 && choice.nextLineIndex < lineNodes.Count)
                    Connect(rows[c].Port, lineNodes[choice.nextLineIndex].Input);
            }

            if (asset.isShop && line.showShopList && node.ShopOutput != null &&
                line.shopListIndex >= 0 && line.shopListIndex < shopListNodes.Count)
            {
                Connect(node.ShopOutput, shopListNodes[line.shopListIndex].Input);
            }
        }

        if (asset.isShop)
        {
            for (int i = 0; i < asset.shopLists.Count && i < shopListNodes.Count; i++)
            {
                IReadOnlyList<ShopListNode.ShopItemRow> rows = shopListNodes[i].Rows;
                for (int r = 0; r < asset.shopLists[i].items.Count && r < rows.Count; r++)
                {
                    int target = asset.shopLists[i].items[r].purchaseIndex;
                    if (target >= 0 && target < purchaseNodes.Count)
                        Connect(rows[r].Port, purchaseNodes[target].Input);
                }
            }

            for (int i = 0; i < asset.purchases.Count && i < purchaseNodes.Count; i++)
            {
                IReadOnlyList<PurchaseNode.ChoiceRow> rows = purchaseNodes[i].Rows;
                for (int c = 0; c < asset.purchases[i].choices.Count && c < rows.Count; c++)
                {
                    DialogueChoice choice = asset.purchases[i].choices[c];
                    if (choice.shopListIndex >= 0 && choice.shopListIndex < shopListNodes.Count)
                        Connect(rows[c].Port, shopListNodes[choice.shopListIndex].Input);
                    else if (choice.nextLineIndex >= 0 && choice.nextLineIndex < lineNodes.Count)
                        Connect(rows[c].Port, lineNodes[choice.nextLineIndex].Input);
                }
            }
        }

        schedule.Execute(() => FrameAll());
        Populated = true;
    }

    private void Connect(Port output, Port input)
    {
        Edge edge = output.ConnectTo(input);
        AddElement(edge);
    }

    public void SaveToAsset()
    {
        if (!Populated || asset == null) return;

        List<LineNode> aliveLines = lineNodes.Where(Contains).ToList();
        aliveLines.Sort((a, b) => RankInAsset(a.Line).CompareTo(RankInAsset(b.Line)));
        Dictionary<LineNode, int> lineIndex = new Dictionary<LineNode, int>();
        for (int i = 0; i < aliveLines.Count; i++) lineIndex[aliveLines[i]] = i;

        List<ShopListNode> aliveShops = shopListNodes.Where(Contains).ToList();
        aliveShops.Sort((a, b) => asset.shopLists.IndexOf(a.List).CompareTo(asset.shopLists.IndexOf(b.List)));
        Dictionary<ShopListNode, int> shopIndex = new Dictionary<ShopListNode, int>();
        for (int i = 0; i < aliveShops.Count; i++) shopIndex[aliveShops[i]] = i;

        List<PurchaseNode> alivePurchases = purchaseNodes.Where(Contains).ToList();
        alivePurchases.Sort((a, b) => asset.purchases.IndexOf(a.Purchase).CompareTo(asset.purchases.IndexOf(b.Purchase)));
        Dictionary<PurchaseNode, int> purchaseIndex = new Dictionary<PurchaseNode, int>();
        for (int i = 0; i < alivePurchases.Count; i++) purchaseIndex[alivePurchases[i]] = i;

        foreach (LineNode node in aliveLines)
        {
            DialogueLine line = node.Line;
            if (string.IsNullOrEmpty(line.nodeId)) line.nodeId = GUID.Generate().ToString();

            Rect rect = node.GetPosition();
            line.nodePosition = new Vector2(rect.x, rect.y);

            int nextLine;
            int ignoredShop;
            int ignoredPurchase;
            ResolveEdge(node.NextOutput.connections.FirstOrDefault(), lineIndex, shopIndex, purchaseIndex,
                out nextLine, out ignoredShop, out ignoredPurchase);
            line.nextLineIndex = nextLine;

            if (asset.isShop && node.ShopOutput != null)
            {
                line.showShopList = node.ShopToggle != null && node.ShopToggle.value;
                ResolveEdge(node.ShopOutput.connections.FirstOrDefault(), lineIndex, shopIndex, purchaseIndex,
                    out int ignoredLine, out int shopTarget, out ignoredPurchase);
                line.shopListIndex = shopTarget;
            }
            else
            {
                line.showShopList = false;
                line.shopListIndex = -1;
            }

            for (int r = 0; r < node.Rows.Count; r++)
            {
                int targetLine;
                int targetShop;
                int targetPurchase;
                ResolveEdge(node.Rows[r].Port.connections.FirstOrDefault(), lineIndex, shopIndex, purchaseIndex,
                    out targetLine, out targetShop, out targetPurchase);
                node.LinesChoice(r).nextLineIndex = targetLine;
                node.LinesChoice(r).shopListIndex = targetShop;
            }
        }

        asset.lines = aliveLines.Select(n => n.Line).ToList();

        if (asset.isShop)
        {
            foreach (ShopListNode node in aliveShops)
            {
                DialogueShopList list = node.List;
                if (string.IsNullOrEmpty(list.nodeId)) list.nodeId = GUID.Generate().ToString();
                Rect rect = node.GetPosition();
                list.nodePosition = new Vector2(rect.x, rect.y);
                while (list.items.Count < 3) list.items.Add(new DialogueShopItem());

                for (int r = 0; r < node.Rows.Count && r < list.items.Count; r++)
                {
                    int ignoredLine;
                    int ignoredShop;
                    int targetPurchase;
                    ResolveEdge(node.Rows[r].Port.connections.FirstOrDefault(), lineIndex, shopIndex, purchaseIndex,
                        out ignoredLine, out ignoredShop, out targetPurchase);
                    list.items[r].purchaseIndex = targetPurchase;
                }
            }
            asset.shopLists = aliveShops.Select(n => n.List).ToList();

            foreach (PurchaseNode node in alivePurchases)
            {
                DialoguePurchase purchase = node.Purchase;
                if (string.IsNullOrEmpty(purchase.nodeId)) purchase.nodeId = GUID.Generate().ToString();
                Rect rect = node.GetPosition();
                purchase.nodePosition = new Vector2(rect.x, rect.y);
                while (purchase.choices.Count < 2) purchase.choices.Add(new DialogueChoice());

                for (int c = 0; c < node.Rows.Count && c < purchase.choices.Count; c++)
                {
                    int targetLine;
                    int targetShop;
                    int ignoredPurchase;
                    ResolveEdge(node.Rows[c].Port.connections.FirstOrDefault(), lineIndex, shopIndex, purchaseIndex,
                        out targetLine, out targetShop, out ignoredPurchase);
                    purchase.choices[c].nextLineIndex = targetLine;
                    purchase.choices[c].shopListIndex = targetShop;
                }
            }
            asset.purchases = alivePurchases.Select(n => n.Purchase).ToList();
        }

        Edge startEdge = startNode != null && Contains(startNode)
            ? startNode.Output.connections.FirstOrDefault()
            : null;
        LineNode startTarget = startEdge != null ? startEdge.input.node as LineNode : null;
        if (startTarget != null && lineIndex.TryGetValue(startTarget, out int startIndex))
        {
            asset.startIndex = startIndex;
        }
        else
        {
            asset.startIndex = Mathf.Clamp(asset.startIndex, 0, Mathf.Max(0, asset.lines.Count - 1));
        }

        EditorUtility.SetDirty(asset);
    }

    private int RankInAsset(DialogueLine line)
    {
        int i = asset.lines.IndexOf(line);
        return i >= 0 ? i : int.MaxValue;
    }

    private static void ResolveEdge(Edge edge,
        Dictionary<LineNode, int> lineIndex,
        Dictionary<ShopListNode, int> shopIndex,
        Dictionary<PurchaseNode, int> purchaseIndex,
        out int lineTarget, out int shopTarget, out int purchaseTarget)
    {
        lineTarget = DialogueLine.EndDialogue;
        shopTarget = -1;
        purchaseTarget = -1;
        if (edge == null || edge.input == null || edge.input.node == null) return;

        Node node = edge.input.node;
        if (node is LineNode lineNode && lineIndex.TryGetValue(lineNode, out lineTarget)) return;
        if (node is ShopListNode shopNode && shopIndex.TryGetValue(shopNode, out shopTarget)) return;
        if (node is PurchaseNode purchaseNode && purchaseIndex.TryGetValue(purchaseNode, out purchaseTarget)) return;
    }
}

public class LineNode : Node
{
    public class ChoiceRow
    {
        public DialogueChoice Choice;
        public Port Port;
        public VisualElement Root;
    }

    public DialogueLine Line { get; }
    public Port Input { get; }
    public Port NextOutput { get; }
    public Port ShopOutput { get; }
    public Toggle ShopToggle { get; }
    public IReadOnlyList<ChoiceRow> Rows => rows;

    private readonly DialogueGraphView owner;
    private readonly DialogueAsset asset;
    private readonly List<ChoiceRow> rows = new List<ChoiceRow>();

    public LineNode(DialogueGraphView ownerView, DialogueLine line, DialogueAsset sourceAsset)
    {
        owner = ownerView;
        Line = line;
        asset = sourceAsset;

        viewDataKey = line.nodeId;
        title = TitleText();
        expanded = true;

        Input = Port.Create<Edge>(Orientation.Horizontal, Direction.Input, Port.Capacity.Multi, typeof(bool));
        Input.portName = "вход";
        inputContainer.Add(Input);

        Toggle playerToggle = new Toggle("Говорит игрок") { value = line.isPlayerSpeaking };
        playerToggle.RegisterValueChangedCallback(evt =>
        {
            line.isPlayerSpeaking = evt.newValue;
            title = TitleText();
        });
        mainContainer.Add(playerToggle);

        TextField textField = new TextField { value = line.text, multiline = true };
        textField.style.height = 90f;
        textField.style.flexGrow = 1f;
        textField.RegisterValueChangedCallback(evt => line.text = evt.newValue);
        mainContainer.Add(textField);

        Toggle endToggle = new Toggle("Закончить диалог на этой реплике") { value = line.endDialogueOnThisLine };
        endToggle.RegisterValueChangedCallback(evt => line.endDialogueOnThisLine = evt.newValue);
        mainContainer.Add(endToggle);

        if (asset != null && asset.isShop)
        {
            ShopToggle = new Toggle("Показать список товаров") { value = line.showShopList };
            ShopToggle.RegisterValueChangedCallback(evt => line.showShopList = evt.newValue);
            mainContainer.Add(ShopToggle);

            ShopOutput = Port.Create<Edge>(Orientation.Horizontal, Direction.Output, Port.Capacity.Single, typeof(bool));
            ShopOutput.portName = "список товаров";
            outputContainer.Add(ShopOutput);
        }
        else
        {
            Foldout portraits = new Foldout { text = "Портреты и имена", value = false };
            ObjectField npcPortrait = new ObjectField("Портрет персонажа") { objectType = typeof(Sprite), value = line.npcPortraitOverride };
            npcPortrait.RegisterValueChangedCallback(evt => line.npcPortraitOverride = evt.newValue as Sprite);
            TextField npcNameField = new TextField("Имя персонажа") { value = line.npcNameOverride ?? string.Empty };
            npcNameField.RegisterValueChangedCallback(evt =>
            {
                line.npcNameOverride = evt.newValue;
                title = TitleText();
            });
            ObjectField playerPortrait = new ObjectField("Портрет игрока") { objectType = typeof(Sprite), value = line.playerPortraitOverride };
            playerPortrait.RegisterValueChangedCallback(evt => line.playerPortraitOverride = evt.newValue as Sprite);
            TextField playerNameField = new TextField("Имя игрока") { value = line.playerNameOverride ?? string.Empty };
            playerNameField.RegisterValueChangedCallback(evt =>
            {
                line.playerNameOverride = evt.newValue;
                title = TitleText();
            });
            portraits.Add(npcPortrait);
            portraits.Add(npcNameField);
            portraits.Add(playerPortrait);
            portraits.Add(playerNameField);
            mainContainer.Add(portraits);
        }

        Foldout voiceFoldout = new Foldout { text = "Голос", value = false };
        ObjectField npcVoice = new ObjectField("Голос персонажа") { objectType = typeof(AudioClip), value = line.npcVoiceOverride };
        npcVoice.RegisterValueChangedCallback(evt => line.npcVoiceOverride = evt.newValue as AudioClip);
        ObjectField playerVoice = new ObjectField("Голос игрока") { objectType = typeof(AudioClip), value = line.playerVoiceOverride };
        playerVoice.RegisterValueChangedCallback(evt => line.playerVoiceOverride = evt.newValue as AudioClip);
        voiceFoldout.Add(npcVoice);
        voiceFoldout.Add(playerVoice);
        mainContainer.Add(voiceFoldout);

        NextOutput = Port.Create<Edge>(Orientation.Horizontal, Direction.Output, Port.Capacity.Single, typeof(bool));
        NextOutput.portName = "далее";
        outputContainer.Add(NextOutput);

        Button addChoiceButton = new Button(AddNewChoice) { text = "+ вариант" };
        extensionContainer.Add(addChoiceButton);
        foreach (DialogueChoice choice in line.choices.ToList()) BuildChoiceRow(choice);

        RefreshExpandedState();
        RefreshPorts();
    }

    public DialogueChoice LinesChoice(int index)
    {
        return Line.choices[index];
    }

    private string TitleText()
    {
        if (Line.isPlayerSpeaking) return ResolveName(Line.playerNameOverride, asset.playerName);
        return ResolveName(Line.npcNameOverride, asset.npcName);
    }

    private static string ResolveName(string overrideName, string fallback)
    {
        return string.IsNullOrEmpty(overrideName) ? fallback : overrideName;
    }

    private void AddNewChoice()
    {
        DialogueChoice choice = new DialogueChoice { choiceText = "вариант", nextLineIndex = DialogueLine.EndDialogue };
        Line.choices.Add(choice);
        BuildChoiceRow(choice);
    }

    private void BuildChoiceRow(DialogueChoice choice)
    {
        ChoiceRow row = new ChoiceRow { Choice = choice };

        Port port = Port.Create<Edge>(Orientation.Horizontal, Direction.Output, Port.Capacity.Single, typeof(bool));
        port.portName = choice.choiceText;
        row.Port = port;

        VisualElement root = new VisualElement();
        root.style.flexDirection = FlexDirection.Row;
        root.style.alignItems = Align.Center;
        root.style.marginTop = 2f;

        TextField field = new TextField { value = choice.choiceText };
        field.style.flexGrow = 1f;
        field.RegisterValueChangedCallback(evt =>
        {
            choice.choiceText = evt.newValue;
            port.portName = evt.newValue;
        });

        Button removeButton = new Button(() => RemoveChoiceRow(row)) { text = "−" };

        root.Add(port);
        root.Add(field);
        root.Add(removeButton);

        extensionContainer.Add(root);
        row.Root = root;
        rows.Add(row);

        RefreshPorts();
    }

    private void RemoveChoiceRow(ChoiceRow row)
    {
        foreach (Edge edge in row.Port.connections.ToList()) owner.RemoveEdge(edge);
        row.Root.RemoveFromHierarchy();
        Line.choices.Remove(row.Choice);
        rows.Remove(row);
        RefreshPorts();
    }
}

public class ShopListNode : Node
{
    public class ShopItemRow
    {
        public DialogueShopItem Item;
        public Port Port;
        public VisualElement Root;
    }

    public DialogueShopList List { get; }
    public Port Input { get; }
    public IReadOnlyList<ShopItemRow> Rows => rows;

    private readonly List<ShopItemRow> rows = new List<ShopItemRow>();

    public ShopListNode(DialogueGraphView owner, DialogueShopList list)
    {
        List = list;
        viewDataKey = list.nodeId;
        title = "СПИСОК ТОВАРОВ (3)";
        expanded = true;

        Input = Port.Create<Edge>(Orientation.Horizontal, Direction.Input, Port.Capacity.Multi, typeof(bool));
        Input.portName = "вход";
        inputContainer.Add(Input);

        Label hint = new Label("Три случайных оружия выбирает объект, открывший магазин.");
        hint.style.whiteSpace = WhiteSpace.Normal;
        hint.style.marginBottom = 6f;
        mainContainer.Add(hint);

        while (list.items.Count < 3) list.items.Add(new DialogueShopItem());
        for (int i = 0; i < 3; i++) BuildItemRow(owner, list.items[i], i);

        RefreshExpandedState();
        RefreshPorts();
    }

    private void BuildItemRow(DialogueGraphView owner, DialogueShopItem item, int index)
    {
        ShopItemRow row = new ShopItemRow { Item = item };

        Port port = Port.Create<Edge>(Orientation.Horizontal, Direction.Output, Port.Capacity.Single, typeof(bool));
        port.portName = "товар " + (index + 1);
        row.Port = port;

        VisualElement root = new VisualElement();
        root.style.flexDirection = FlexDirection.Row;
        root.style.alignItems = Align.Center;
        root.style.marginTop = 3f;

        IntegerField price = new IntegerField("Цена (шарды)") { value = item.price };
        price.style.flexGrow = 1f;
        price.RegisterValueChangedCallback(evt => item.price = Mathf.Max(0, evt.newValue));

        root.Add(port);
        root.Add(price);
        extensionContainer.Add(root);
        row.Root = root;
        rows.Add(row);

        RefreshPorts();
    }
}

public class PurchaseNode : Node
{
    public class ChoiceRow
    {
        public DialogueChoice Choice;
        public Port Port;
        public VisualElement Root;
    }

    public DialoguePurchase Purchase { get; }
    public Port Input { get; }
    public IReadOnlyList<ChoiceRow> Rows => rows;

    private readonly List<ChoiceRow> rows = new List<ChoiceRow>();

    public PurchaseNode(DialogueGraphView owner, DialoguePurchase purchase)
    {
        Purchase = purchase;
        viewDataKey = purchase.nodeId;
        title = "ПОКУПКА";
        expanded = true;

        Input = Port.Create<Edge>(Orientation.Horizontal, Direction.Input, Port.Capacity.Multi, typeof(bool));
        Input.portName = "вход";
        inputContainer.Add(Input);

        TextField selected = new TextField("Фраза при выборе товара") { value = purchase.selectedPhrase, multiline = true };
        selected.style.height = 70f;
        selected.RegisterValueChangedCallback(evt => purchase.selectedPhrase = evt.newValue);
        mainContainer.Add(selected);

        TextField bought = new TextField("Фраза после покупки") { value = purchase.purchasedPhrase, multiline = true };
        bought.style.height = 70f;
        bought.RegisterValueChangedCallback(evt => purchase.purchasedPhrase = evt.newValue);
        mainContainer.Add(bought);

        Label hint = new Label("1-й вариант = покупка, 2-й вариант = возврат к товарам.");
        hint.style.whiteSpace = WhiteSpace.Normal;
        mainContainer.Add(hint);

        while (purchase.choices.Count < 2) purchase.choices.Add(new DialogueChoice());
        if (purchase.choices.Count > 2) purchase.choices.RemoveRange(2, purchase.choices.Count - 2);
        for (int i = 0; i < 2; i++) BuildChoiceRow(owner, purchase.choices[i], i);

        RefreshExpandedState();
        RefreshPorts();
    }

    private void BuildChoiceRow(DialogueGraphView owner, DialogueChoice choice, int index)
    {
        ChoiceRow row = new ChoiceRow { Choice = choice };

        Port port = Port.Create<Edge>(Orientation.Horizontal, Direction.Output, Port.Capacity.Single, typeof(bool));
        port.portName = index == 0 ? "купить" : "вернуться";
        row.Port = port;

        VisualElement root = new VisualElement();
        root.style.flexDirection = FlexDirection.Row;
        root.style.alignItems = Align.Center;
        root.style.marginTop = 2f;

        TextField field = new TextField { value = choice.choiceText };
        field.style.flexGrow = 1f;
        field.RegisterValueChangedCallback(evt =>
        {
            choice.choiceText = evt.newValue;
            port.portName = evt.newValue;
        });

        root.Add(port);
        root.Add(field);
        extensionContainer.Add(root);
        row.Root = root;
        rows.Add(row);

        RefreshPorts();
    }
}

public class SellerAnimationsNode : Node
{
    public ShopSellerAnimationSettings Settings { get; }

    public SellerAnimationsNode(ShopSellerAnimationSettings settings)
    {
        Settings = settings;
        title = "АНИМАЦИИ ПРОДАВЦА";
        viewDataKey = "__seller_animations__";
        expanded = true;
        capabilities &= ~Capabilities.Deletable;

        TextField sellerName = new TextField("Объект продавца") { value = settings.sellerObjectName };
        sellerName.RegisterValueChangedCallback(evt => settings.sellerObjectName = evt.newValue);
        mainContainer.Add(sellerName);

        ObjectField animator = new ObjectField("Animator") { objectType = typeof(Animator), value = settings.animator };
        animator.RegisterValueChangedCallback(evt => settings.animator = evt.newValue as Animator);
        mainContainer.Add(animator);

        AddAnimationRow("Приветствие", settings.greetingState, value => settings.greetingState = value,
            settings.greetingClip, clip => settings.greetingClip = clip);
        AddAnimationRow("Разговор", settings.talkState, value => settings.talkState = value,
            settings.talkClip, clip => settings.talkClip = clip);
        AddAnimationRow("Спасибо за покупку", settings.thankYouState, value => settings.thankYouState = value,
            settings.thankYouClip, clip => settings.thankYouClip = clip);
        AddAnimationRow("Прощание", settings.farewellState, value => settings.farewellState = value,
            settings.farewellClip, clip => settings.farewellClip = clip);

        RefreshExpandedState();
        RefreshPorts();
    }

    private void AddAnimationRow(string label, string state, System.Action<string> onState,
        AnimationClip clip, System.Action<AnimationClip> onClip)
    {
        Foldout foldout = new Foldout { text = label, value = false };
        TextField stateField = new TextField("Состояние/триггер") { value = state };
        stateField.RegisterValueChangedCallback(evt => onState(evt.newValue));
        ObjectField clipField = new ObjectField("Клип (без Animator)") { objectType = typeof(AnimationClip), value = clip };
        clipField.RegisterValueChangedCallback(evt => onClip(evt.newValue as AnimationClip));
        foldout.Add(stateField);
        foldout.Add(clipField);
        mainContainer.Add(foldout);
    }
}

public class StartMarkerNode : Node
{
    public Port Output { get; }

    public StartMarkerNode()
    {
        title = "СТАРТ";
        viewDataKey = "__start__";

        Output = Port.Create<Edge>(Orientation.Horizontal, Direction.Output, Port.Capacity.Single, typeof(bool));
        Output.portName = "";
        outputContainer.Add(Output);

        capabilities &= ~Capabilities.Deletable;
        mainContainer.style.backgroundColor = new Color(0.16f, 0.4f, 0.22f, 0.95f);
    }
}
