using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// Runtime-built uGUI layer: bottom tool bar, level switcher, view controls,
/// save/load and toast. Text is TextMeshPro (SDF, crisp at any scale) with two
/// faces: JetBrains Mono for the title and primary chrome (tool bar, top bars,
/// level switcher, system labels) and EB Garamond for secondary content (mode
/// buttons, pop-up panels, brief/verdict prose). Pre-baked "* SDF" assets in
/// Resources/Fonts carry the charset, with dynamic runtime fill as fallback.
/// Two canvas layers: the root canvas holds panels that rarely change; a
/// nested DynamicCanvas holds the toast/budget/drag labels so their frequent
/// updates only rebuild that tiny canvas. CanvasScaler keeps buttons a usable
/// size on any phone resolution. Buttons call the same public methods as the
/// editor keyboard shortcuts.
/// </summary>
public partial class GameUI : MonoBehaviour
{
    public static GameUI Instance { get; private set; }

    internal static readonly Color PanelColor = new Color(0.10f, 0.12f, 0.14f, 0.72f);
    internal static readonly Color ButtonColor = new Color(0.16f, 0.19f, 0.22f, 0.92f);
    internal static readonly Color AccentColor = new Color(0.95f, 0.55f, 0.25f, 0.95f);

    BuildManager bm;
    IsoCameraController isoCam;
    TMP_FontAsset fontMono;  // JetBrains Mono: title + primary chrome
    TMP_FontAsset fontSerif; // EB Garamond: secondary panels + prose
    TMP_Text toastText;
    float toastUntil;
    TMP_Text levelLabel;
    TMP_Text dragLabel;
    TMP_Text furniturePlacementHint;
    Image furnitureHintBackground;
    Image overviewBtnBg;
    [SerializeField] InteriorDecorationCatalog furnitureCatalog;
    RectTransform floorStylePanel;
    RectTransform wallStylePanel;
    RectTransform doorStylePanel;
    RectTransform windowStylePanel;
    WalkController walkCtrl;
    MissionManager mission;
    TMP_Text budgetText;
    RectTransform lvPanelRt;
    RectTransform viewPanelRt;
    RectTransform placePanelRt;
    RectTransform menuPanel;
    readonly List<GameObject> isoOnlyButtons = new List<GameObject>(); // RotL/RotR/Top: hidden in walk
    readonly List<GameObject> storyOnlyButtons = new List<GameObject>(); // Brief/Submit: hidden in free mode
    // normal = the un-selected tint: dark box for text tools, white for bare icons
    readonly List<(BuildManager.Tool tool, Image bg, Color normal)> toolButtons = new List<(BuildManager.Tool, Image, Color)>();
    readonly Dictionary<string, Sprite> iconCache = new Dictionary<string, Sprite>();
    Canvas rootCanvas;
    RawImage menuBackdrop;     // frosted glass: blurred capture of the scene
    RenderTexture menuBlurRT;
    Sprite pillFill, pillOutline; // runtime-generated capsule sprites

    void Awake()
    {
        Instance = this;
    }

    void Start()
    {
        bm = FindFirstObjectByType<BuildManager>();
        isoCam = FindFirstObjectByType<IsoCameraController>();
        walkCtrl = FindFirstObjectByType<WalkController>();
        mission = FindFirstObjectByType<MissionManager>();
        fontMono = LoadFontAsset("JetBrainsMono SDF", "JetBrainsMono");
        fontSerif = LoadFontAsset("EBGaramond SDF", "EBGaramond");

        if (EventSystem.current == null && FindAnyObjectByType<EventSystem>() == null)
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));

        var canvasGo = new GameObject("GameCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasGo.GetComponent<Canvas>();
        // Screen Space - Overlay: always on top, no camera/render-pipeline dependency
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600f, 900f);
        scaler.matchWidthOrHeight = 0.5f;
        rootCanvas = canvas;
        var root = canvas.transform;

        // ---- bottom tool bar ----
        var tools = new (BuildManager.Tool tool, string label)[]
        {
            (BuildManager.Tool.Wall, "Wall"),
            (BuildManager.Tool.Floor, "Floor"),
            (BuildManager.Tool.Door, "Door"),
            (BuildManager.Tool.Window, "Window"),
            (BuildManager.Tool.Stair, "Stair"),
            (BuildManager.Tool.Roof, "Roof"),
            (BuildManager.Tool.Pillar, "Pillar"),
            (BuildManager.Tool.Balcony, "Balcony"),
            (BuildManager.Tool.Furniture, "Furn"),
            (BuildManager.Tool.Erase, "Erase"),
        };
        //底部工具栏bh：按钮高度，bw：按钮宽度，gap：按钮间距
        const float bw = 100f, bh = 80f, gap = 10f; // 100 wide: fits "Balcony" in the mono face
        float total = tools.Length * bw + (tools.Length - 1) * gap;
        var bar = MakePanel(root, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 25f), new Vector2(total + 24f, bh + 20f));
        for (int i = 0; i < tools.Length; i++)
        {
            var entry = tools[i];
            float x = -total * 0.5f + bw * 0.5f + i * (bw + gap);
            UnityEngine.Events.UnityAction onClick = () =>
            {
                if (IsToolLocked(entry.tool)) { ShowLockedHint(entry.tool); return; } // tutorial gate
                bm.SetTool(entry.tool);
                if (entry.tool == BuildManager.Tool.Furniture) ToggleCatalog();
                else SetCatalogVisible(false);
                if (entry.tool == BuildManager.Tool.Floor) ToggleFloorStyles();
                else SetFloorStylesVisible(false);
                // per-kind style panels: wall / door / window each has its own catalog;
                // the Wall and Door groups also show a variant row above it
                if (lastVariant.TryGetValue(entry.tool, out var remembered)) bm.SetTool(remembered);
                bool isGroup = entry.tool == BuildManager.Tool.Wall || entry.tool == BuildManager.Tool.Door
                               || entry.tool == BuildManager.Tool.Window || entry.tool == BuildManager.Tool.Pillar
                               || entry.tool == BuildManager.Tool.Balcony || entry.tool == BuildManager.Tool.Roof;
                openGroup = isGroup && openGroup != entry.tool ? entry.tool : (BuildManager.Tool?)null;
                ApplyGroupPanels();
            };
            // Erase has shipped icon art; the rest stay text boxes until theirs exists
            bool hasIcon = entry.tool == BuildManager.Tool.Erase;
            var btn = hasIcon
                ? MakeIconButton(bar, "Erase", new Vector2(x, 0f), new Vector2(52f, 52f), onClick)
                : MakeButton(bar, entry.label, new Vector2(x, 0f), new Vector2(bw, bh), onClick);
            toolButtons.Add((entry.tool, btn.GetComponent<Image>(), hasIcon ? Color.white : ButtonColor));
        }
        gameObject.AddComponent<InteriorWorkshop>().Initialize(this, bm, root);
        InitializeFurnitureCatalog(root);
        BuildFloorStylePanel(root, bh);
        wallStylePanel = BuildKindStylePanel(root, bh, WallOpening.None);
        doorStylePanel = BuildKindStylePanel(root, bh, WallOpening.Door);
        windowStylePanel = BuildKindStylePanel(root, bh, WallOpening.Window);
        BuildVariantPanels(root, bh);

        // ---- level switcher, right edge: bare icons, no panel box ----
        var lvPanel = MakeBar(root, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(104f, 240f));
        MakeIconButton(lvPanel, "Up_1", new Vector2(0f, 78f), new Vector2(56f, 56f), () => bm.StepLevel(1));
        levelLabel = MakeLabel(lvPanel, "1/4", 30, new Vector2(0f, 18f), new Vector2(84f, 40f));
        var downBtn = MakeIconButton(lvPanel, "Up_1", new Vector2(0f, -42f), new Vector2(56f, 56f), () => bm.StepLevel(-1));
        downBtn.transform.localEulerAngles = new Vector3(0f, 0f, 180f); // Up flipped = Down
        lvPanelRt = lvPanel;

        // ---- placement confirm flow: rotate / confirm / cancel ----
        placePanelRt = MakeBar(root, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-14f, 130f), new Vector2(150f, 200f));
        MakeIconButton(placePanelRt, "Rotate", new Vector2(0f, 64f), new Vector2(56f, 56f), () => bm.RotatePlacement());
        var confirmBtn = MakeIconButton(placePanelRt, "OK", new Vector2(0f, 0f), new Vector2(56f, 56f), () => bm.ConfirmPlacement());
        confirmBtn.GetComponent<Image>().color = new Color(0.55f, 0.95f, 0.6f, 1f); // green-tinted confirm
        MakeIconButton(placePanelRt, "Canel", new Vector2(0f, -64f), new Vector2(56f, 56f), () => bm.CancelPlacement());
        placePanelRt.gameObject.SetActive(false);


        //最后一个参数是view control面板高度
        //第二个Vector()：第一个负数是x轴偏移量，第二个负数是y轴偏移量
        var viewPanel = MakeBar(root, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-14f, -70f), new Vector2(7f * 78f + 24f, 76f));
        string[] vLabels = { "RotL", "RotR", "Top", "View", "Walk", "+", "-" };
        string[] vIcons = { "RotL", "RotR", "Top", "View", "Walk_2", "+", "-" };
        for (int i = 0; i < vLabels.Length; i++)
        {
            float x = -(7f * 78f) * 0.5f + 39f + i * 78f;
            string label = vLabels[i];
            var btn = MakeIconButton(viewPanel, vIcons[i], new Vector2(x, 0f), new Vector2(48f, 48f), () =>
            {
                switch (label)
                {
                    case "RotL": isoCam.RotateStep(-1); break;
                    case "RotR": isoCam.RotateStep(1); break;
                    case "Top": isoCam.ToggleBirdView(); break;
                    case "View": bm.ToggleOverviewMode(); break;
                    case "Walk": if (walkCtrl != null) walkCtrl.Toggle(); break;
                    case "+": isoCam.ZoomBy(0.8f); break;
                    case "-": isoCam.ZoomBy(1.25f); break;
                }
            });
            if (label == "View") overviewBtnBg = btn.GetComponent<Image>();
            if (label == "RotL" || label == "RotR" || label == "Top") isoOnlyButtons.Add(btn.gameObject);
        }
        viewPanelRt = viewPanel;

        //最后一个参数是save/load面板高度
        //第二个Vector()：第一个负数是x轴偏移量，第二个负数是y轴偏移量
        var filePanel = MakeBar(root, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -70f), new Vector2(642f, 76f));
        MakeIconButton(filePanel, "Save", new Vector2(-265f, 0f), new Vector2(48f, 48f), () => bm.SaveGame());
        // Load / Undo / Reset have no icon art yet: boxless text buttons keep the row uniform
        var loadBtn = MakeButton(filePanel, "Load", new Vector2(-159f, 0f), new Vector2(92f, 56f), () => bm.LoadGame());
        loadBtn.GetComponent<Image>().color = Color.clear; // invisible, still the raycast target
        var undoBtn = MakeButton(filePanel, "Undo", new Vector2(-53f, 0f), new Vector2(92f, 56f), ToggleHistory); // history list; Ctrl+Z undoes one step
        undoBtn.GetComponent<Image>().color = Color.clear;
        var resetBtn = MakeButton(filePanel, "Reset", new Vector2(53f, 0f), new Vector2(92f, 56f), () => SetResetDialogVisible(true));
        resetBtn.GetComponent<Image>().color = Color.clear;
        // Brief holds the job's live checklist, score and the Submit button (story);
        // in free mode it opens the Client Brief panel's own client list
        briefIconBtn = MakeIconButton(filePanel, "Brief", new Vector2(159f, 0f), new Vector2(48f, 48f), ToggleBriefPanel);
        MakeIconButton(filePanel, "Menu", new Vector2(265f, 0f), new Vector2(48f, 48f), OpenPause);

        BuildMissionPanels(root);
        BuildInspectPanel(root); // View-mode piece stats
        BuildResetDialog(root); // above the HUD, below the main menu
        BuildTutorialCard(root);
        BuildHistoryPanel(root); // Undo history list
        BuildMainMenu(root); // draws on top of every static panel

        // ---- dynamic layer: nested canvas for the high-frequency labels
        // (toast fade, drag size, budget). A nested Canvas isolates mesh
        // rebuilds, so these updates never re-tessellate the whole UI. No
        // raycaster: display-only, never blocks clicks. Built after the menu,
        // so it draws above it — Update blanks the budget while the menu is up.
        var dynGo = new GameObject("DynamicCanvas", typeof(RectTransform), typeof(Canvas));
        dynGo.transform.SetParent(root, false);
        var dynRt = (RectTransform)dynGo.transform;
        dynRt.anchorMin = Vector2.zero;
        dynRt.anchorMax = Vector2.one;
        dynRt.offsetMin = Vector2.zero;
        dynRt.offsetMax = Vector2.zero;
        var dyn = dynGo.transform;

        // ---- budget display, top-center ----
        budgetText = MakeLabel(dyn, "", 26, Vector2.zero, new Vector2(500f, 32f));
        budgetText.raycastTarget = false;
        var brt = (RectTransform)budgetText.transform;
        brt.anchorMin = brt.anchorMax = brt.pivot = new Vector2(0.5f, 1f);
        brt.anchoredPosition = new Vector2(0f, -56f);
        BuildSuppliesLabel(dyn); // building supplies, under the budget
        BuildMilestoneHud(dyn);  // tutorial progress scoreboard

        var hintPanel = MakePanel(dyn, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -146f), new Vector2(700f, 48f));
        furnitureHintBackground = hintPanel.GetComponent<Image>();
        furnitureHintBackground.raycastTarget = false;
        furnitureHintBackground.enabled = false;
        furniturePlacementHint = MakeLabel(hintPanel, "", 22, Vector2.zero, new Vector2(680f, 44f));
        furniturePlacementHint.raycastTarget = false;

        // ---- toast: centred capsule in the menu's pill style + drag-size label ----
        BuildToast(dyn);

        dragLabel = MakeLabel(dyn, "", 30, Vector2.zero, new Vector2(240f, 40f));
        dragLabel.raycastTarget = false;
        var dragRt = (RectTransform)dragLabel.transform;
        dragRt.anchorMin = dragRt.anchorMax = dragRt.pivot = new Vector2(0.5f, 0f);
        dragRt.anchoredPosition = new Vector2(0f, bh + 48f);
        BuildAccessibility(root);
    }

    void Update()
    {
        if (bm == null) return;
        if (furniturePlacementHint != null)
        {
            string placement = bm.FurniturePlacementHint;
            furniturePlacementHint.text = placement.Length == 0 && bm.SessionStarted && !MenuOpen && !InteriorModalOpen &&
                Time.unscaledTime < showComfortUntil ? comfortNotice : placement;
            furnitureHintBackground.enabled = furniturePlacementHint.text.Length > 0;
        }
        if (bm.tool != BuildManager.Tool.Furniture) SetCatalogVisible(false);
        foreach (var (tool, bg, normal) in toolButtons)
            bg.color = ToolbarGroupOf(bm.tool) == tool ? AccentColor : normal;
        foreach (var (tool, bg) in variantButtons)
            bg.color = bm.tool == tool ? AccentColor : ButtonColor;
        UpdateTutorial(); // after the tints: greys out locked tools, pops first-use cards
        if (overviewBtnBg != null)
            overviewBtnBg.color = bm.OverviewOn ? AccentColor : Color.white;
        if (levelLabel != null && bm.grid != null)
            levelLabel.text = (bm.currentLevel + 1) + "/" + bm.grid.maxLevels;
        UpdateToast();
        if (dragLabel != null)
            dragLabel.text = bm.DraggingRect ? bm.DragRect.width + " x " + bm.DragRect.height : "";
        if (budgetText != null)
        {
            // the dynamic canvas draws above the main menu, so blank it there
            bool menuOpen = menuPanel != null && menuPanel.gameObject.activeSelf;
            if (!menuOpen && mission != null && mission.HasBrief && mission.Current != null && bm.grid != null)
            {
                int cost = bm.grid.ComputeTotalCost();
                budgetText.text = "$ " + cost.ToString("N0") + " / " + mission.Current.budget.ToString("N0");
                budgetText.color = cost > mission.Current.budget ? new Color(1f, 0.4f, 0.35f)
                                 : cost >= mission.Current.budget * 0.85f ? new Color(1f, 0.76f, 0.4f) // running low
                                 : Color.white;
            }
            else budgetText.text = "";
            UpdateSupplies(menuOpen);
        }
        UpdateInspectPanel();
        UpdateJobBrief();
        UpdateHistory();
        UpdateMilestones(); // scoreboard, ambient alerts, achievements, secret

        // free mode hides mission buttons
        bool story = mission != null && mission.HasBrief;
        foreach (var go in storyOnlyButtons)
            if (go.activeSelf != story) go.SetActive(story);

        // walk mode: level panel + iso-only view buttons hidden;
        // View / Walk(=exit) / + / - stay available
        bool walking = walkCtrl != null && walkCtrl.Walking;
        if (lvPanelRt != null && lvPanelRt.gameObject.activeSelf == walking)
            lvPanelRt.gameObject.SetActive(!walking);
        foreach (var go in isoOnlyButtons)
            if (go.activeSelf == walking) go.SetActive(!walking);
        bool showPlace = bm.ShowPlacementControls;
        if (placePanelRt != null && placePanelRt.gameObject.activeSelf != showPlace)
            placePanelRt.gameObject.SetActive(showPlace);
    }

    // ---- restart option (TDD 1l) ------------------------------------------------

    RectTransform resetDialog;

    /// <summary>"Restart this plot?" confirmation: a dimmed full-screen blocker
    /// (so no click reaches the build plane) with a centred panel.</summary>
    void BuildResetDialog(Transform root)
    {
        var dimGo = new GameObject("ResetDialog", typeof(RectTransform), typeof(Image));
        dimGo.transform.SetParent(root, false);
        resetDialog = (RectTransform)dimGo.transform;
        resetDialog.anchorMin = Vector2.zero;
        resetDialog.anchorMax = Vector2.one;
        resetDialog.offsetMin = resetDialog.offsetMax = Vector2.zero;
        dimGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.45f); // also eats clicks

        var panel = MakePanel(resetDialog, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 20f), new Vector2(640f, 292f));
        panel.GetComponent<Image>().color = new Color(PanelColor.r, PanelColor.g, PanelColor.b, 0.94f);

        var title = MakeLabel(panel, "Reset this plot?", 32, new Vector2(0f, 88f), new Vector2(500f, 44f));
        title.fontStyle = FontStyles.Bold;
        var body = MakeLabel(panel,
            "Restore start brings back the layout you opened this session with. Clear plot removes all pieces. Both keep your manual save.",
            21, new Vector2(0f, 14f), new Vector2(578f, 105f), fontSerif);
        body.lineSpacing = 6f;

        MakeButton(panel, "Cancel", new Vector2(-202f, -88f), new Vector2(174f, 56f), () => SetResetDialogVisible(false));
        BuildRecoveryControl(panel);
        var clearBtn = MakeButton(panel, "Clear plot", new Vector2(202f, -88f), new Vector2(182f, 56f), () =>
        {
            SetResetDialogVisible(false);
            bm.ResetPlot();
            if (mission != null && mission.IsTutorial) ResetTutorialProgress(); // replay the tutorial from the start
        });
        clearBtn.GetComponent<Image>().color = new Color(0.78f, 0.30f, 0.26f, 0.95f); // destructive: red, not the orange accent

        dimGo.SetActive(false);
    }

    void SetResetDialogVisible(bool on)
    {
        if (resetDialog == null) return;
        resetDialog.gameObject.SetActive(on);
        if (on) resetDialog.SetAsLastSibling();
    }

    // ---- toast ---------------------------------------------------------------

    RectTransform toastPanel;
    CanvasGroup toastGroup;
    float toastShownAt;
    const float ToastMaxTextWidth = 820f, ToastPadX = 34f, ToastPadY = 18f;
    const float ToastFadeIn = 0.14f, ToastFadeOut = 0.3f;

    /// <summary>Message capsule at screen centre: dark frosted fill + thin white
    /// outline (same capsule as the main-menu buttons), sized to its text.</summary>
    void BuildToast(Transform parent)
    {
        var go = new GameObject("Toast", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
        go.transform.SetParent(parent, false);
        toastPanel = (RectTransform)go.transform;
        // recording branch: just above the tool bar, so messages never cover the house
        toastPanel.anchorMin = toastPanel.anchorMax = new Vector2(0.5f, 0f);
        toastPanel.pivot = new Vector2(0.5f, 0f);
        toastPanel.anchoredPosition = new Vector2(0f, 140f);
        toastGroup = go.GetComponent<CanvasGroup>();
        toastGroup.alpha = 0f;
        toastGroup.blocksRaycasts = false;
        toastGroup.interactable = false;

        var bg = go.GetComponent<Image>();
        bg.sprite = PillSprite(false);
        bg.type = Image.Type.Sliced;
        bg.pixelsPerUnitMultiplier = 1.6f; // tighter corners than the tall menu pills
        bg.color = new Color(PanelColor.r, PanelColor.g, PanelColor.b, 0.88f);
        bg.raycastTarget = false;

        var oGo = new GameObject("Outline", typeof(Image));
        oGo.transform.SetParent(go.transform, false);
        var ol = oGo.GetComponent<Image>();
        ol.sprite = PillSprite(true);
        ol.type = Image.Type.Sliced;
        ol.pixelsPerUnitMultiplier = 1.6f;
        ol.color = new Color(1f, 1f, 1f, 0.55f);
        ol.raycastTarget = false;
        var ort = (RectTransform)oGo.transform;
        ort.anchorMin = Vector2.zero;
        ort.anchorMax = Vector2.one;
        ort.offsetMin = ort.offsetMax = Vector2.zero;

        toastText = MakeLabel(go.transform, "", 24, Vector2.zero, new Vector2(ToastMaxTextWidth, 40f));
        toastText.raycastTarget = false;
        toastText.textWrappingMode = TextWrappingModes.Normal;
        toastText.lineSpacing = 8f;

        go.SetActive(false);
    }

    public void ShowToast(string msg)
    {
        if (toastText == null || toastPanel == null || string.IsNullOrEmpty(msg)) return;
        bool alreadyUp = toastPanel.gameObject.activeSelf && toastGroup.alpha > 0.5f;
        toastPanel.gameObject.SetActive(true); // measure while active
        toastText.text = msg;

        // fit the capsule to the text: one line when it fits, wrapped otherwise
        // recording branch: while the brief fills the left of the screen, the message sits
        // in the free area to its right instead of over the panel
        bool briefUp = clientBrief != null && clientBrief.Visible && !VRModeManager.Active;
        float maxW = briefUp ? 720f : ToastMaxTextWidth;
        toastPanel.anchoredPosition = new Vector2(briefUp ? 362f : 0f, toastPanel.anchoredPosition.y);
        Vector2 pref = toastText.GetPreferredValues(msg, maxW, 0f);
        float w = Mathf.Min(pref.x, maxW);
        float h = toastText.GetPreferredValues(msg, w, 0f).y;
        ((RectTransform)toastText.transform).sizeDelta = new Vector2(w, h);
        toastPanel.sizeDelta = new Vector2(w + ToastPadX * 2f, Mathf.Max(h + ToastPadY * 2f, 56f));

        // longer messages (the "why + how to fix" ones) stay up longer
        float hold = Mathf.Clamp(1.6f + msg.Length * 0.035f, 2f, 6f);
        toastShownAt = alreadyUp ? Time.unscaledTime - ToastFadeIn : Time.unscaledTime; // no re-pop when replacing
        toastUntil = Time.unscaledTime + hold;
        toastPanel.SetAsLastSibling();
    }

    void UpdateToast()
    {
        if (toastPanel == null || !toastPanel.gameObject.activeSelf) return;
        float now = Time.unscaledTime;
        float tIn = Mathf.Clamp01((now - toastShownAt) / ToastFadeIn);
        float tOut = Mathf.Clamp01((now - toastUntil) / ToastFadeOut);
        if (tOut >= 1f)
        {
            toastGroup.alpha = 0f;
            toastPanel.gameObject.SetActive(false);
            return;
        }
        toastGroup.alpha = Mathf.Min(tIn, 1f - tOut);
        // small pop on arrival (ease-out-back), gentle sink while fading
        float c = 1.70158f, u = tIn - 1f;
        float pop = 1f + (c + 1f) * u * u * u + c * u * u;
        toastPanel.localScale = Vector3.one * Mathf.LerpUnclamped(0.9f, 1f, pop) * (1f - 0.04f * tOut);
    }

    static TMP_FontAsset LoadFontAsset(string sdfName, string sourceName)
    {
        // Editor-baked SDF asset first: charset pre-generated, so no runtime
        // glyph rasterization stutter and crisp text at any scale.
        var baked = Resources.Load<TMP_FontAsset>("Fonts/" + sdfName);
        if (baked != null) return baked;

        // Fallback: build a dynamic SDF asset from the bundled TTF — glyphs get
        // added on demand (slower first display, but nothing is ever missing).
        var bundled = Resources.Load<Font>("Fonts/" + sourceName);
        if (bundled != null) return TMP_FontAsset.CreateFontAsset(bundled);
        return TMP_Settings.defaultFontAsset;
    }

    /// <summary>Quit Option: leaves the game (stops play mode in the Editor).</summary>
    static void QuitGame()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    // main-menu grid: both button columns share these rows and this size
    static readonly float[] MenuRowY = { -20f, -130f, -240f };
    static readonly Vector2 MenuButtonSize = new Vector2(390f, 84f);

    void BuildMainMenu(Transform root)
    {
        // the panel Image itself is invisible but still swallows clicks;
        // the look comes from the blurred-scene backdrop child below
        var go = new GameObject("MainMenu", typeof(Image));
        go.transform.SetParent(root, false);
        go.GetComponent<Image>().color = Color.clear;
        menuPanel = (RectTransform)go.transform;
        menuPanel.anchorMin = Vector2.zero;
        menuPanel.anchorMax = Vector2.one;
        menuPanel.offsetMin = Vector2.zero;
        menuPanel.offsetMax = Vector2.zero;

        var bgGo = new GameObject("Backdrop", typeof(RawImage));
        bgGo.transform.SetParent(menuPanel, false);
        menuBackdrop = bgGo.GetComponent<RawImage>();
        menuBackdrop.color = new Color(0.60f, 0.62f, 0.66f, 1f); // darken so white text reads
        menuBackdrop.raycastTarget = false;
        var bgRt = (RectTransform)bgGo.transform;
        bgRt.anchorMin = Vector2.zero;
        bgRt.anchorMax = Vector2.one;
        bgRt.offsetMin = Vector2.zero;
        bgRt.offsetMax = Vector2.zero;

        // title in the mono face; 60pt so the long English title stays on screen
        var title = MakeLabel(menuPanel, "Concrete Heart", 60, new Vector2(-400f, 150f), new Vector2(800f, 90f));
        title.fontStyle = FontStyles.Bold;

        var storyBtn = MakePillButton(menuPanel, "STORY MODE", new Vector2(-500f, MenuRowY[0]), MenuButtonSize, () => SetLevelSelectVisible(true));
        var freeBtn = MakePillButton(menuPanel, "FREE BUILD", new Vector2(-500f, MenuRowY[1]), MenuButtonSize, () => StartSession(true));
        var quitBtn = MakePillButton(menuPanel, "QUIT", new Vector2(-500f, MenuRowY[2]), MenuButtonSize, QuitGame);
        // hidden while the level select is up, so they don't show through its cards
        menuMainItems.Add(title.gameObject);
        menuMainItems.Add(storyBtn.gameObject);
        menuMainItems.Add(freeBtn.gameObject);
        menuMainItems.Add(quitBtn.gameObject);
        BuildStudioMenu();
        BuildLevelSelect(menuPanel); // story levels, side by side

        StartCoroutine(CaptureMenuBackdrop());
    }

    /// <summary>Frosted-glass capsule: milky fill + thin white outline over the
    /// blurred backdrop, wide-tracked mono caps — matches the reference art.</summary>
    Button MakePillButton(Transform parent, string label, Vector2 anchoredPos, Vector2 size, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject("Btn_" + label, typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var bg = go.GetComponent<Image>();
        bg.sprite = PillSprite(false);
        bg.type = Image.Type.Sliced;
        bg.color = new Color(1f, 1f, 1f, 0.16f);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        go.GetComponent<Button>().onClick.AddListener(() => studioAudio?.Tap());
        go.GetComponent<Button>().onClick.AddListener(onClick);

        var oGo = new GameObject("Outline", typeof(Image));
        oGo.transform.SetParent(go.transform, false);
        var ol = oGo.GetComponent<Image>();
        ol.sprite = PillSprite(true);
        ol.type = Image.Type.Sliced;
        ol.color = new Color(1f, 1f, 1f, 0.8f);
        ol.raycastTarget = false;
        var ort = (RectTransform)oGo.transform;
        ort.anchorMin = Vector2.zero;
        ort.anchorMax = Vector2.one;
        ort.offsetMin = Vector2.zero;
        ort.offsetMax = Vector2.zero;

        var txt = MakeLabel(go.transform, label, 26, Vector2.zero, size);
        txt.raycastTarget = false;
        txt.characterSpacing = 12f;
        txt.textWrappingMode = TextWrappingModes.NoWrap;
        return go.GetComponent<Button>();
    }

    /// <summary>Runtime-built 9-sliced capsule sprite (fill or ~2px outline):
    /// an SDF rounded-rect rasterized once into an 88px texture, so any button
    /// size stays crisp and no art asset is needed.</summary>
    Sprite PillSprite(bool outline)
    {
        var cached = outline ? pillOutline : pillFill;
        if (cached != null) return cached;
        const int n = 88;
        const float half = 44f, box = 2f, radius = 40f; // 2px pad; slice border = 42
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
        var px = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float qx = Mathf.Max(Mathf.Abs(x + 0.5f - half) - box, 0f);
                float qy = Mathf.Max(Mathf.Abs(y + 0.5f - half) - box, 0f);
                float d = Mathf.Sqrt(qx * qx + qy * qy) - radius; // SDF rounded rect
                float a = outline
                    ? Mathf.Clamp01(1.6f - Mathf.Abs(d))  // ~2px ring on the edge
                    : Mathf.Clamp01(0.5f - d);            // soft-edged solid
                px[y * n + x] = new Color(1f, 1f, 1f, a);
            }
        tex.SetPixels(px);
        tex.Apply(false, true);
        tex.wrapMode = TextureWrapMode.Clamp;
        var sp = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0,
                               SpriteMeshType.FullRect, new Vector4(42f, 42f, 42f, 42f));
        if (outline) pillOutline = sp; else pillFill = sp;
        return sp;
    }

    /// <summary>Grab one clean frame of the 3D scene (UI hidden), cheap-blur it
    /// by bilinear ping-pong downsampling, and use it as the menu backdrop.
    /// No custom shader involved, so it works under URP + Screen Space Overlay.</summary>
    System.Collections.IEnumerator CaptureMenuBackdrop()
    {
        // Batch Play Mode has no end-of-frame presentation event.
        if (Application.isBatchMode) yield break;
        rootCanvas.enabled = false; // this frame renders scene-only
        yield return new WaitForEndOfFrame();
        int w = Mathf.Max(Screen.width, 16), h = Mathf.Max(Screen.height, 16);
        var full = RenderTexture.GetTemporary(w, h, 0);
        ScreenCapture.CaptureScreenshotIntoRenderTexture(full);
        if (menuBlurRT == null || menuBlurRT.width != w / 4 || menuBlurRT.height != h / 4)
        {
            if (menuBlurRT != null) menuBlurRT.Release();
            menuBlurRT = new RenderTexture(w / 4, h / 4, 0);
        }
        // strict 2x-per-step cascade: every bilinear tap covers all source
        // pixels, so the result is smooth instead of blocky-aliased
        var half2 = RenderTexture.GetTemporary(w / 2, h / 2, 0);
        var eighth = RenderTexture.GetTemporary(w / 8, h / 8, 0);
        var sixteenth = RenderTexture.GetTemporary(w / 16, h / 16, 0);
        Graphics.Blit(full, half2);
        Graphics.Blit(half2, menuBlurRT);      // 1/4
        Graphics.Blit(menuBlurRT, eighth);     // 1/8
        Graphics.Blit(eighth, sixteenth);      // 1/16
        Graphics.Blit(sixteenth, eighth);      // back up, smoothing as it goes
        Graphics.Blit(eighth, menuBlurRT);     // final 1/4
        RenderTexture.ReleaseTemporary(sixteenth);
        RenderTexture.ReleaseTemporary(eighth);
        RenderTexture.ReleaseTemporary(half2);
        RenderTexture.ReleaseTemporary(full);
        menuBackdrop.texture = menuBlurRT;
        // capture APIs hand back a bottom-up image on some graphics backends
        menuBackdrop.uvRect = SystemInfo.graphicsUVStartsAtTop ? new Rect(0f, 1f, 1f, -1f) : new Rect(0f, 0f, 1f, 1f);
        rootCanvas.enabled = true;
    }

    void StartSession(bool freeMode)
    {
        menuPanel.gameObject.SetActive(false);
        if (bm != null) bm.BeginSession(freeMode);
        if (mission != null) mission.BeginSession(!freeMode);
        ShowToast(freeMode ? "Free build: no budget, build as you like" : "Story mode: tap Brief to see the client's needs");
    }

    void ReturnToMenu()
    {
        SetResetDialogVisible(false);
        if (walkCtrl != null && walkCtrl.Walking) walkCtrl.Toggle();
        if (bm != null) bm.EndSession();
        ShowBrief(false);
        SetCatalogVisible(false);
        SetFloorStylesVisible(false);
        SetHistoryVisible(false);
        openGroup = null;
        ApplyGroupPanels(); // hides wall / door / window style panels and variant rows
        menuPanel.gameObject.SetActive(true);
        StartCoroutine(CaptureMenuBackdrop()); // re-blur: the scene has changed
    }

    void BuildMissionPanels(Transform root)
    {
        // The brief uses the Client Brief panel (Ziyang's UI), opened from the Brief
        // button and hung just under the top-left button row.
        clientBrief = FindAnyObjectByType<ClientBriefPanel>();
        if (clientBrief == null)
            clientBrief = new GameObject("ClientEvaluationRoot").AddComponent<ClientBriefPanel>();
        clientBrief.Build();
        clientBrief.panelSize = new Vector2(560f, 240f); // job lines are longer than the sample checklist
        clientBrief.SetPlacement(new Vector2(0f, 1f), new Vector2(20f, -122f)); // its canvas is 1280x720-referenced
        clientBrief.SetVisible(false);
        // Submit and the result (score, verdict, Next Level) live inside the brief
        clientBrief.onSubmit = SubmitMission;
        clientBrief.onNextLevel = GoToNextLevel;
        clientBrief.onLocate = LocateRequirement;
        InitEvaluation();
    }

    /// <summary>Masked, vertically scrollable text area: long briefs/verdicts
    /// scroll instead of overflowing the panel. The returned TMP text is the
    /// scroll content; its height follows the text via ContentSizeFitter.</summary>
    TMP_Text MakeScrollText(RectTransform panel, Vector2 anchoredPos, Vector2 size, float fontSize, TMP_FontAsset face = null)
    {
        var go = new GameObject("Scroll", typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
        go.transform.SetParent(panel, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        go.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.18f); // inset look; also the drag hit area

        var text = MakeLabel(go.transform, "", fontSize, Vector2.zero, new Vector2(size.x - 20f, 10f), face);
        text.alignment = TextAlignmentOptions.TopLeft;
        var trt = (RectTransform)text.transform;
        trt.anchorMin = trt.anchorMax = trt.pivot = new Vector2(0.5f, 1f);
        trt.anchoredPosition = new Vector2(0f, -8f);
        text.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var scroll = go.GetComponent<ScrollRect>();
        scroll.content = trt;
        scroll.viewport = rt;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 30f;
        return text;
    }

    /// <summary>Reset a scroll-text back to the top (content pivot sits at the
    /// viewport top, so restoring the build-time offset shows the first line).</summary>
    static void ScrollToTop(TMP_Text t) =>
        ((RectTransform)t.transform).anchoredPosition = new Vector2(0f, -8f);

    ClientBriefPanel clientBrief;

    void ToggleBriefPanel()
    {
        ShowBrief(clientBrief == null || !clientBrief.Visible);
        if (studioAudio != null) studioAudio.Tap(); // open / close brief feedback
    }

    /// <summary>Open/close the merged brief. Story mode shows the current job;
    /// free mode shows the Client Brief panel's own client list.</summary>
    void ShowBrief(bool show)
    {
        if (clientBrief == null) return;
        if (show)
        {
            bool story = mission != null && mission.HasBrief && mission.Current != null;
            if (story) RefreshJobBrief(); else { clientBrief.ClearCommission(); clientBrief.ClearExternalBrief(); }
            if (historyPanel != null) historyPanel.gameObject.SetActive(false); // same corner as the history
        }
        clientBrief.SetVisible(show);
        if (RoomOverlay.Instance != null) RoomOverlay.Instance.labelsVisible = show && mission != null && mission.HasBrief;
        if (show) OnBriefShown();
    }

    // RefreshJobBrief / UpdateJobBrief / SubmitMission: see GameUI.Evaluation.cs

    public bool MenuOpen => menuPanel != null && menuPanel.gameObject.activeSelf;

    internal bool CanShowFurnitureLessons => !MenuOpen && !InteriorModalOpen && !HistoryOpen &&
        !IsToolLocked(BuildManager.Tool.Furniture) && (clientBrief == null || !clientBrief.Visible) &&
        (inspectPanel == null || !inspectPanel.gameObject.activeSelf);

    /// <summary>Hide the HUD for the tour (the brief is closed separately).</summary>
    public void SetHudHidden(bool hidden)
    {
        if (rootCanvas != null) rootCanvas.enabled = !hidden;
    }

    void InitializeFurnitureCatalog(Transform root)
    {
        if (furnitureCatalog == null) furnitureCatalog = FindAnyObjectByType<InteriorDecorationCatalog>();
        // Older scenes can still build their catalog without a serialized prefab reference.
        if (furnitureCatalog == null)
            furnitureCatalog = new GameObject("InteriorDecorationRoot", typeof(RectTransform))
                .AddComponent<InteriorDecorationCatalog>();
        furnitureCatalog.Initialize(this, bm, root, fontSerif);
    }

    /// <summary>Shared entry point for the controller shortcut and furniture toolbar.</summary>
    public void ToggleCatalog() => ToggleCatalog(false);

    public void ToggleCatalog(bool quickAccess)
    {
        if (bm == null || !bm.SessionStarted || MenuOpen || InteriorModalOpen) return;
        if (IsToolLocked(BuildManager.Tool.Furniture)) { ShowLockedHint(BuildManager.Tool.Furniture); return; }
        bm.SetTool(BuildManager.Tool.Furniture);
        SetFloorStylesVisible(false);
        openGroup = null;
        ApplyGroupPanels();
        if (furnitureCatalog != null) furnitureCatalog.ToggleVisible(quickAccess);
    }

    void SetCatalogVisible(bool visible)
    {
        if (furnitureCatalog != null) furnitureCatalog.SetVisible(visible);
    }

    void BuildFloorStylePanel(Transform root, float toolbarH)
    {
        var styles = bm != null && bm.grid != null ? bm.grid.GetFloorStyles() : null;
        if (styles == null || styles.Length == 0) return;
        const float iw = 96f, ih = 86f, gap = 8f;
        float total = styles.Length * iw + (styles.Length - 1) * gap;
        floorStylePanel = MakePanel(root, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, toolbarH + 44f), new Vector2(total + 20f, ih + 16f));
        for (int i = 0; i < styles.Length; i++)
        {
            var style = styles[i];
            float x = -total * 0.5f + iw * 0.5f + i * (iw + gap);
            var btn = MakeButton(floorStylePanel, "", new Vector2(x, 0f), new Vector2(iw, ih), () => bm.SelectFloorStyle(style.name));
            btn.GetComponent<Image>().color = new Color(style.color.r, style.color.g, style.color.b, 0.95f);
            var nameLabel = MakeLabel(btn.transform, string.IsNullOrEmpty(style.displayName) ? style.name : style.displayName, 18, new Vector2(0f, -ih * 0.5f + 14f), new Vector2(iw, 22f), fontSerif);
            nameLabel.raycastTarget = false;
            nameLabel.color = Color.black;
        }
        floorStylePanel.gameObject.SetActive(false);
    }

    void ToggleFloorStyles()
    {
        if (floorStylePanel != null) floorStylePanel.gameObject.SetActive(!floorStylePanel.gameObject.activeSelf);
    }

    void SetFloorStylesVisible(bool v)
    {
        if (floorStylePanel != null) floorStylePanel.gameObject.SetActive(v);
    }

    RectTransform BuildKindStylePanel(Transform root, float toolbarH, WallOpening kind)
    {
        var styles = bm != null && bm.grid != null ? bm.grid.GetWallKindStyles(kind) : null;
        return BuildStylePanel(root, toolbarH, styles, name => bm.SelectWallStyle(kind, name));
    }

    RectTransform BuildEdgeStylePanel(Transform root, float toolbarH, EdgeKind kind)
    {
        var styles = bm != null && bm.grid != null ? bm.grid.GetEdgeStyles(kind) : null;
        return BuildStylePanel(root, toolbarH, styles, name => bm.SelectEdgeStyle(kind, name));
    }

    /// <summary>A row of colour swatches above the toolbar, one per SurfaceStyle.</summary>
    RectTransform BuildStylePanel(Transform root, float toolbarH, SurfaceStyle[] styles, System.Action<string> onPick)
    {
        if (styles == null || styles.Length == 0) return null;
        const float iw = 96f, ih = 86f, gap = 8f;
        float total = styles.Length * iw + (styles.Length - 1) * gap;
        var panel = MakePanel(root, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, toolbarH + 44f), new Vector2(total + 20f, ih + 16f));
        for (int i = 0; i < styles.Length; i++)
        {
            var style = styles[i];
            float x = -total * 0.5f + iw * 0.5f + i * (iw + gap);
            var btn = MakeButton(panel, "", new Vector2(x, 0f), new Vector2(iw, ih), () => onPick(style.name));
            btn.GetComponent<Image>().color = new Color(style.color.r, style.color.g, style.color.b, 0.95f);
            var nameLabel = MakeLabel(btn.transform, string.IsNullOrEmpty(style.displayName) ? style.name : style.displayName, 18, new Vector2(0f, -ih * 0.5f + 14f), new Vector2(iw, 22f), fontSerif);
            nameLabel.raycastTarget = false;
            nameLabel.color = Color.black;
        }
        panel.gameObject.SetActive(false);
        return panel;
    }

    // ---- Wall / Door groups: variant row + per-variant style swatches ----------

    BuildManager.Tool? openGroup;   // toolbar group whose panels are open (Wall / Door / Window)
    // per toolbar group: the variant its button re-selects (last one picked)
    readonly Dictionary<BuildManager.Tool, BuildManager.Tool> lastVariant = new Dictionary<BuildManager.Tool, BuildManager.Tool>
    {
        { BuildManager.Tool.Wall, BuildManager.Tool.Wall },
        { BuildManager.Tool.Door, BuildManager.Tool.Door },
        { BuildManager.Tool.Roof, BuildManager.Tool.Roof },
        { BuildManager.Tool.Balcony, BuildManager.Tool.Balcony },
    };
    RectTransform wallVariantBar, doorVariantBar, roofVariantBar, balconyVariantBar;
    readonly Dictionary<BuildManager.Tool, RectTransform> variantStylePanels = new Dictionary<BuildManager.Tool, RectTransform>();
    readonly List<(BuildManager.Tool tool, Image bg)> variantButtons = new List<(BuildManager.Tool, Image)>();

    /// <summary>Which toolbar button a tool lives under.</summary>
    static BuildManager.Tool ToolbarGroupOf(BuildManager.Tool t)
    {
        if (BuildManager.EdgeKindOf(t).HasValue) return BuildManager.Tool.Wall; // half/low wall, railing, fence, gate
        switch (t)
        {
            case BuildManager.Tool.Shoji:
            case BuildManager.Tool.ArchedDoor:
            case BuildManager.Tool.Tokonoma: return BuildManager.Tool.Door;
            case BuildManager.Tool.FlatRoof:
            case BuildManager.Tool.GableRoof:
            case BuildManager.Tool.Skylight:
            case BuildManager.Tool.Chimney: return BuildManager.Tool.Roof;
            case BuildManager.Tool.Engawa:
            case BuildManager.Tool.SplitLevel: return BuildManager.Tool.Balcony;
            default: return t;
        }
    }

    void BuildVariantPanels(Transform root, float toolbarH)
    {
        variantStylePanels[BuildManager.Tool.Wall] = wallStylePanel;
        variantStylePanels[BuildManager.Tool.HalfWall] = BuildEdgeStylePanel(root, toolbarH, EdgeKind.HalfWall);
        variantStylePanels[BuildManager.Tool.Railing] = BuildEdgeStylePanel(root, toolbarH, EdgeKind.Railing);
        variantStylePanels[BuildManager.Tool.Fence] = BuildEdgeStylePanel(root, toolbarH, EdgeKind.Fence);
        variantStylePanels[BuildManager.Tool.LowWall] = BuildEdgeStylePanel(root, toolbarH, EdgeKind.LowWall);
        variantStylePanels[BuildManager.Tool.FenceGate] = BuildEdgeStylePanel(root, toolbarH, EdgeKind.FenceGate);
        variantStylePanels[BuildManager.Tool.Door] = doorStylePanel;
        variantStylePanels[BuildManager.Tool.Shoji] = BuildKindStylePanel(root, toolbarH, WallOpening.Shoji);
        variantStylePanels[BuildManager.Tool.ArchedDoor] = BuildKindStylePanel(root, toolbarH, WallOpening.ArchedDoor);
        variantStylePanels[BuildManager.Tool.Tokonoma] = BuildKindStylePanel(root, toolbarH, WallOpening.Tokonoma);
        variantStylePanels[BuildManager.Tool.Window] = windowStylePanel;
        variantStylePanels[BuildManager.Tool.Pillar] = BuildStylePanel(root, toolbarH,
            bm != null && bm.grid != null ? bm.grid.GetPillarStyles() : null, n => bm.SelectPillarStyle(n));
        variantStylePanels[BuildManager.Tool.Balcony] = BuildStylePanel(root, toolbarH,
            bm != null && bm.grid != null ? bm.grid.GetBalconyStyles() : null, n => bm.SelectBalconyStyle(n));
        foreach (PlatformKind k in System.Enum.GetValues(typeof(PlatformKind)))
        {
            var kind = k;
            variantStylePanels[kind == PlatformKind.Engawa ? BuildManager.Tool.Engawa : BuildManager.Tool.SplitLevel] =
                BuildStylePanel(root, toolbarH, bm != null && bm.grid != null ? bm.grid.GetPlatformStyles(kind) : null,
                    n => bm.SelectPlatformStyle(kind, n));
        }
        foreach (RoofFixtureKind k in System.Enum.GetValues(typeof(RoofFixtureKind)))
        {
            var kind = k;
            variantStylePanels[kind == RoofFixtureKind.Skylight ? BuildManager.Tool.Skylight : BuildManager.Tool.Chimney] =
                BuildStylePanel(root, toolbarH, bm != null && bm.grid != null ? bm.grid.GetFixtureStyles(kind) : null,
                    n => bm.SelectFixtureStyle(kind, n));
        }

        // the variant row sits just above the swatch row (swatch panel: ih 86 + 16 padding)
        float y = toolbarH + 44f + 102f + 8f;
        wallVariantBar = BuildVariantBar(root, y, new[]
        {
            (BuildManager.Tool.Wall, "Wall"), (BuildManager.Tool.HalfWall, "Half wall"),
            (BuildManager.Tool.LowWall, "Low wall"), (BuildManager.Tool.Railing, "Railing"),
            (BuildManager.Tool.Fence, "Fence"), (BuildManager.Tool.FenceGate, "Gate"),
        });
        doorVariantBar = BuildVariantBar(root, y, new[]
        {
            (BuildManager.Tool.Door, "Door"), (BuildManager.Tool.Shoji, "Shoji"),
            (BuildManager.Tool.ArchedDoor, "Arched"), (BuildManager.Tool.Tokonoma, "Tokonoma"),
        });
        balconyVariantBar = BuildVariantBar(root, y, new[]
        {
            (BuildManager.Tool.Balcony, "Balcony"), (BuildManager.Tool.Engawa, "Engawa"),
            (BuildManager.Tool.SplitLevel, "Split level"),
        });
        // roof shapes have no swatches, but skylights / chimneys do: same row height as the others
        roofVariantBar = BuildVariantBar(root, y, new[]
        {
            (BuildManager.Tool.Roof, "Hip"), (BuildManager.Tool.FlatRoof, "Flat"), (BuildManager.Tool.GableRoof, "Gable"),
            (BuildManager.Tool.Skylight, "Skylight"), (BuildManager.Tool.Chimney, "Chimney"),
        });
    }

    RectTransform BuildVariantBar(Transform root, float y, (BuildManager.Tool tool, string label)[] items)
    {
        const float w = 132f, h = 48f, gap = 8f;
        float total = items.Length * w + (items.Length - 1) * gap;
        var bar = MakePanel(root, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, y), new Vector2(total + 16f, h + 12f));
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            float x = -total * 0.5f + w * 0.5f + i * (w + gap);
            var btn = MakeButton(bar, item.label, new Vector2(x, 0f), new Vector2(w, h), () =>
            {
                bm.SetTool(item.tool);
                lastVariant[ToolbarGroupOf(item.tool)] = item.tool;
                ApplyGroupPanels();
            });
            btn.GetComponentInChildren<TMP_Text>().fontSize = 20;
            variantButtons.Add((item.tool, btn.GetComponent<Image>()));
        }
        bar.gameObject.SetActive(false);
        return bar;
    }

    /// <summary>Show the open group's variant row and the swatches of the active
    /// variant; hide everything else.</summary>
    void ApplyGroupPanels()
    {
        HidePanel(wallVariantBar);
        HidePanel(doorVariantBar);
        HidePanel(roofVariantBar);
        HidePanel(balconyVariantBar);
        foreach (var p in variantStylePanels.Values) HidePanel(p);
        HidePanel(wallStylePanel);
        HidePanel(doorStylePanel);
        HidePanel(windowStylePanel);
        if (openGroup == null || bm == null) return;

        if (openGroup == BuildManager.Tool.Wall && wallVariantBar != null) wallVariantBar.gameObject.SetActive(true);
        if (openGroup == BuildManager.Tool.Door && doorVariantBar != null) doorVariantBar.gameObject.SetActive(true);
        if (openGroup == BuildManager.Tool.Roof && roofVariantBar != null) roofVariantBar.gameObject.SetActive(true);
        if (openGroup == BuildManager.Tool.Balcony && balconyVariantBar != null) balconyVariantBar.gameObject.SetActive(true);
        if (ToolbarGroupOf(bm.tool) == openGroup
            && variantStylePanels.TryGetValue(bm.tool, out var panel) && panel != null)
            panel.gameObject.SetActive(true);
    }

    static void TogglePanel(RectTransform p)
    {
        if (p != null) p.gameObject.SetActive(!p.gameObject.activeSelf);
    }

    static void HidePanel(RectTransform p)
    {
        if (p != null) p.gameObject.SetActive(false);
    }

    Sprite Icon(string name)
    {
        if (!iconCache.TryGetValue(name, out var s))
        {
            s = Resources.Load<Sprite>("Icons/" + name);
            if (s == null) Debug.LogWarning("GameUI: missing icon Resources/Icons/" + name);
            iconCache[name] = s;
        }
        return s;
    }

    /// <summary>Bare icon button: the white sprite itself is the whole visual
    /// and the raycast target — no box, no label. Selected/state tinting goes
    /// through Image.color (white sprite × color = any color).</summary>
    Button MakeIconButton(Transform parent, string iconName, Vector2 anchoredPos, Vector2 size, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject("Icon_" + iconName, typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
        img.sprite = Icon(iconName);
        img.preserveAspect = true;
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        var btn = go.GetComponent<Button>();
        btn.onClick.AddListener(onClick);
        return btn;
    }

    /// <summary>Invisible layout container: anchors like MakePanel but draws
    /// nothing, so bare icons sit directly over the 3D view.</summary>
    internal static RectTransform MakeBar(Transform parent, Vector2 anchor, Vector2 pivot, Vector2 anchoredPos, Vector2 size)
    {
        var go = new GameObject("Bar", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        return rt;
    }

    internal static RectTransform MakePanel(Transform parent, Vector2 anchor, Vector2 pivot, Vector2 anchoredPos, Vector2 size)
    {
        var go = new GameObject("Panel", typeof(Image));
        go.transform.SetParent(parent, false);
        go.GetComponent<Image>().color = PanelColor;
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        return rt;
    }

    internal Button MakeButton(Transform parent, string label, Vector2 anchoredPos, Vector2 size, UnityEngine.Events.UnityAction onClick, TMP_FontAsset face = null)
    {
        var go = new GameObject("Btn_" + label, typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        go.GetComponent<Image>().color = ButtonColor;
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        go.GetComponent<Button>().onClick.AddListener(() => studioAudio?.Tap());
        go.GetComponent<Button>().onClick.AddListener(onClick);
        var txt = MakeLabel(go.transform, label, 24, Vector2.zero, size, face);
        txt.raycastTarget = false;
        txt.textWrappingMode = TextWrappingModes.NoWrap; // button labels stay single-line
        return go.GetComponent<Button>();
    }

    internal TMP_Text MakeLabel(Transform parent, string content, float fontSize, Vector2 anchoredPos, Vector2 size, TMP_FontAsset face = null)
    {
        var go = new GameObject("Label", typeof(TextMeshProUGUI));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = size;
        var t = go.GetComponent<TextMeshProUGUI>();
        t.font = face != null ? face : fontMono;
        t.fontSize = fontSize;
        t.alignment = TextAlignmentOptions.Center;
        t.color = Color.white;
        t.text = content;
        // Small rects (level label, button labels) must never clip to nothing
        // when the CJK line height exceeds the rect.
        t.overflowMode = TextOverflowModes.Overflow;
        return t;
    }
}
