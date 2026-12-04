using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Recording branch only: the Client Briefs &amp; Evaluation demo, ready on Play.
/// Skips the main menu and opens a built house with one problem in it, with a demo bar
/// (on the desktop and on the headset panel) that steps through the prepared houses:
/// the eight problems the evaluation catches, a passing house and the two-storey house.
/// Building tools, the studio menu and the camera buttons are hidden — the demo is the
/// brief, the live checklist, the room inspect card, the client tour and the report.
/// </summary>
public class DemoDirector : MonoBehaviour
{
    public static bool Running => instance != null && instance.ready;
    static DemoDirector instance;

    struct Step
    {
        public string title, hint;
        public int level, showStorey;
        public Action<HouseKit, GridSystem> build, fix;
    }

    readonly List<Step> steps = new List<Step>();
    int index;
    bool ready;

    GameUI ui;
    BuildManager bm;
    GridSystem grid;
    MissionManager mission;
    RectTransform bar;
    TMP_Text titleText, hintText;
    readonly List<GameObject> hidden = new List<GameObject>();
    float nextOpacityPass;
    CanvasGroup briefGroup;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (instance != null || FindFirstObjectByType<GameUI>() == null) return;
        instance = new GameObject("DemoDirector").AddComponent<DemoDirector>();
    }

    IEnumerator Start()
    {
        while ((ui = GameUI.Instance) == null || GameObject.Find("GameCanvas") == null) yield return null;
        bm = FindFirstObjectByType<BuildManager>();
        grid = FindFirstObjectByType<GridSystem>();
        mission = FindFirstObjectByType<MissionManager>();
        yield return null; yield return null; // VRModeManager turns the canvas into the headset panel
        DefineSteps();
        BuildBar();
        ready = true;
        Go(0);
    }

    // ---------------------------------------------------------------- the prepared houses

    void DefineSteps()
    {
        Add("Problem 1 / No bedroom", 1,
            "Submit: the client tours and refuses (no bedroom). Then Fix and Submit again.",
            (k, g) => RemoveItems(g, "Bed"),
            (k, g) => { if (k.Furnish(5, 2, 3, 3, 0, "Bed").Count > 0) Rebuild(k, 1); });
        Add("Problem 2 / Bedroom too small", 1,
            "A wall splits the bedroom: it is 6 m2, the brief asks for 9 m2. Click the room to inspect it.",
            (k, g) => { k.Door(7, 2, 1); k.Solid(7, 3, 1); k.Solid(7, 4, 1); });
        Add("Problem 3 / Kitchen not next to dining", 2,
            "The kitchen-dining door became a wall: the adjacency rule fails. Locate shows where.",
            (k, g) => { k.Solid(5, 2, 1); k.Door(7, 5, 0); });
        Add("Problem 4 / No bathroom", 1,
            "Toilet and bathtub removed: the bathroom is no longer a bathroom.",
            (k, g) => RemoveItems(g, "Toilet", "Bathtub"));
        Add("Problem 5 / Can't get upstairs", 4,
            "Upper floor shown: a wall at the top of the stairs (arrows: switch floors). Upstairs is unreachable.",
            (k, g) => { k.Clear(); k.ReferenceTwoStorey(); k.Solid(7, 3, 1, 1); });
        { var p5 = steps[steps.Count - 1]; p5.showStorey = 1; steps[steps.Count - 1] = p5; } // the blocking wall is upstairs
        Add("Problem 6 / Stairs for a client who can't climb", 1,
            "A staircase (to nowhere) in the living room: this client wants everything on one level.",
            (k, g) => g.PlaceStair(2, 3, 0, 0));
        Add("Problem 7 / Bedrooms without windows", 2,
            "The 2 back-left rooms are the bedrooms: no windows (the ones you see are other rooms'). A wish: still accepted.",
            (k, g) => { k.Solid(3, 8, 0); k.Solid(6, 8, 0); });
        Add("Problem 8 / Over budget", 1,
            "An annex pushed the cost over the budget: see the red budget line.",
            (k, g) =>
            {
                int budget = mission != null && mission.Current != null ? mission.Current.budget : 0;
                for (int i = 0; i < 20 && budget > 0 && g.ComputeTotalCost() < budget; i++)
                    k.Room(2 + (i % 5) * 3, 6 + (i / 5) * 3, 3, 3);
                k.Roof(0);
            });
        Add("Passing house / Level 1", 1,
            "Every must-have met: Submit for the tour, the hearts and the rank.", null, null);
        Add("Two-storey house / Level 4", 4,
            "Use the arrows on the right to see each floor. Submit: the client climbs the stairs.",
            (k, g) => { k.Clear(); k.ReferenceTwoStorey(); }, null);
        var last = steps[steps.Count - 1]; last.fix = null; steps[steps.Count - 1] = last; // nothing to fix
    }

    void Add(string title, int level, string hint, Action<HouseKit, GridSystem> breakIt,
             Action<HouseKit, GridSystem> fix = null)
    {
        steps.Add(new Step
        {
            title = title, hint = hint, level = level, build = breakIt,
            // default fix: the level's passing house
            fix = fix ?? (breakIt == null ? null : (Action<HouseKit, GridSystem>)((k, g) => Rebuild(k, level))),
        });
    }

    static void Rebuild(HouseKit k, int level)
    {
        k.Clear();
        if (level == 4) k.ReferenceTwoStorey(); else k.Reference(level);
    }

    static void RemoveItems(GridSystem g, params string[] names)
    {
        var doomed = new List<FurniturePiece>();
        foreach (var f in g.EnumerateFurniture())
            if (Array.IndexOf(names, f.itemName) >= 0) doomed.Add(f);
        foreach (var f in doomed) g.RemoveFurniture(f);
    }

    void Go(int i)
    {
        if (ClientTourDirector.Instance != null && ClientTourDirector.Active) ClientTourDirector.Instance.Skip();
        index = (i % steps.Count + steps.Count) % steps.Count;
        var s = steps[index];
        Call("StartLevel", s.level);
        var kit = new HouseKit(grid);
        kit.Clear();
        kit.Reference(s.level);
        s.build?.Invoke(kit, grid);
        AfterChange();
        if (s.showStorey > 0) bm.StepLevel(s.showStorey);
        Call("ShowBrief", true);
        titleText.text = $"<color=#E8B86A>DEMO {index + 1}/{steps.Count}</color>   {s.title}";
        hintText.text = s.hint;
        fixButton.interactable = s.fix != null;
        StartCoroutine(FocusNextFrame());
    }

    IEnumerator FocusNextFrame()
    {
        yield return null; // the old house's pieces are destroyed at the end of the frame
        FocusHeadset();
    }

    /// <summary>Headset: aim the fixed views at the house (scenarios differ in size and place).</summary>
    void FocusHeadset()
    {
        if (!VRModeManager.Active) return;
        if (HouseBounds(out var b)) VRModeManager.Instance.FocusModel(b.center);
        else VRModeManager.Instance.RecenterModel();
    }

    bool HouseBounds(out Bounds b)
    {
        bool any = false; b = default;
        foreach (var r in grid.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || r.transform.parent == null || r.transform.parent.name != "Floors") continue;
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }
        return any;
    }

    /// <summary>A line on the demo bar (e.g. the headset view that was just picked).</summary>
    public static void Say(string line)
    {
        if (instance != null && instance.hintText != null) instance.hintText.text = line;
    }

    void Fix()
    {
        var s = steps[index];
        if (s.fix == null || ClientBriefPanel.ModalOpen || ClientTourDirector.Active) return;
        s.fix(new HouseKit(grid), grid);
        AfterChange();
        hintText.text = "Fixed: watch the checklist turn green, then Submit.";
    }

    void AfterChange()
    {
        if (EvaluationService.Instance != null) EvaluationService.Instance.Refresh();
        bm.currentLevel = 0;
        bm.SnapReveal();
        FrameHouse();
        StartCoroutine(FrameAgain());
    }

    IEnumerator FrameAgain()
    {
        yield return new WaitForSecondsRealtime(0.3f); // after the level start's own camera move
        FrameHouse();
    }

    void Submit()
    {
        if (ClientBriefPanel.ModalOpen || ClientTourDirector.Active) return;
        Call("SubmitMission");
    }

    void Locate()
    {
        var res = EvaluationService.Instance != null ? EvaluationService.Instance.Live : null;
        var first = res?.requirements.Find(r => !r.pass);
        if (first == null) { hintText.text = "Nothing to fix: every requirement is met."; return; }
        Call("LocateRequirement", first);
    }

    void Call(string method, params object[] args) =>
        typeof(GameUI).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?.Invoke(ui, args.Length == 0 ? null : args);

    /// <summary>Desktop: frame the house to the right of the brief (the headset frames itself).</summary>
    void FrameHouse()
    {
        var cam = Camera.main;
        var iso = cam != null ? cam.GetComponent<IsoCameraController>() : null;
        if (iso == null || iso.pivot == null || !iso.isActiveAndEnabled) return;
        bool any = false; Bounds b = default;
        foreach (var r in grid.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || r.transform.parent == null || r.transform.parent.name != "Floors") continue;
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }
        if (!any) return;
        cam.orthographicSize = Mathf.Clamp(Mathf.Max(b.size.x, b.size.z) * 0.75f, 7.5f, 13f);
        var right = Vector3.ProjectOnPlane(cam.transform.right, Vector3.up).normalized;
        float halfW = cam.orthographicSize * cam.aspect;
        var c = b.center; c.y = iso.pivot.position.y;
        iso.pivot.position = c - right * (0.36f * halfW);
        typeof(IsoCameraController).GetField("targetSize", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.SetValue(iso, cam.orthographicSize);
    }

    // ---------------------------------------------------------------- the demo bar

    Button fixButton;
    static readonly Color BarColor = new Color(0.09f, 0.10f, 0.12f, 0.97f);

    void BuildBar()
    {
        var canvas = GameObject.Find("GameCanvas").transform;
        foreach (Transform t in canvas)
        {
            var rt = (RectTransform)t;
            // the build toolbar (bottom centre), the camera buttons (top right), the file / studio
            // menu row (top left) and the Display button: not part of the evaluation demo
            bool toolbar = rt.anchorMin == new Vector2(0.5f, 0f) && rt.anchoredPosition == new Vector2(0f, 25f);
            bool topRow = rt.anchorMin.y == 1f && Mathf.Approximately(rt.anchoredPosition.y, -70f);
            bool display = t.Find("Btn_Display") != null;
            if (toolbar || topRow || display) hidden.Add(t.gameObject);
        }

        // the toast sits just above the bar (ShowToast keeps its height)
        var toast = canvas.Find("DynamicCanvas/Toast") as RectTransform;
        if (toast != null && !VRModeManager.Active) toast.anchoredPosition = new Vector2(toast.anchoredPosition.x, 196f);

        var go = new GameObject("DemoBar", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(canvas, false);
        bar = (RectTransform)go.transform;
        bool vr = VRModeManager.Active;
        if (vr)
        {
            // headset: the bottom of the panel dips behind the model, so the bar hangs right
            // under the brief (560 x 470 at the top right), where the player is already looking
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(1f, 1f);
            bar.anchoredPosition = new Vector2(-20f, -600f);
        }
        else
        {
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(0.5f, 0f);
            bar.anchoredPosition = new Vector2(300f, 16f);
        }
        float barW = vr ? 780f : 940f;
        bar.sizeDelta = new Vector2(barW, 150f);
        go.GetComponent<Image>().color = BarColor;

        titleText = ui.MakeLabel(bar, "", 24, new Vector2(0f, 50f), new Vector2(barW - 40f, 34f));
        hintText = ui.MakeLabel(bar, "", 18, new Vector2(0f, 17f), new Vector2(barW - 40f, 30f));
        hintText.color = new Color(0.85f, 0.85f, 0.85f);
        hintText.textWrappingMode = TextWrappingModes.Normal;

        string[] labels = { "< Prev", "Next >", "Fix it", "Locate", "Inspect", "Submit" };
        UnityEngine.Events.UnityAction[] actions =
        {
            () => Go(index - 1), () => Go(index + 1), Fix, Locate,
            () => { if (RoomOverlay.Instance != null) RoomOverlay.Instance.InspectNext(bm.currentLevel); },
            Submit,
        };
        float w = vr ? 118f : 140f, gap = vr ? 8f : 10f;
        float total = labels.Length * w + (labels.Length - 1) * gap;
        for (int i = 0; i < labels.Length; i++)
        {
            var b = ui.MakeButton(bar, labels[i], new Vector2(-total * 0.5f + w * 0.5f + i * (w + gap), -36f),
                                  new Vector2(w, 56f), actions[i]);
            var img = b.GetComponent<Image>();
            img.color = labels[i] == "Submit" ? new Color(0.62f, 0.40f, 0.20f, 1f)
                      : labels[i] == "Fix it" ? new Color(0.20f, 0.42f, 0.28f, 1f)
                      : new Color(0.22f, 0.24f, 0.28f, 1f);
            if (labels[i] == "Fix it") fixButton = b;
        }
    }

    void LateUpdate()
    {
        if (!ready) return;
        foreach (var g in hidden) if (g != null && g.activeSelf) g.SetActive(false);
        if (bar != null) bar.gameObject.SetActive(!ClientBriefPanel.ModalOpen && !ClientTourDirector.Active);
        if (VRModeManager.Active)
        {
            // headset: the brief and the submit / report card share the panel; the card wins
            if (briefGroup == null)
            {
                var bp = GameObject.Find("GameCanvas/ClientBriefCanvas/ClientBriefPanel");
                if (bp != null) { briefGroup = bp.GetComponent<CanvasGroup>(); if (briefGroup == null) briefGroup = bp.AddComponent<CanvasGroup>(); }
            }
            if (briefGroup != null)
            {
                bool modal = ClientBriefPanel.ModalOpen;
                briefGroup.alpha = modal ? 0f : 1f;
                briefGroup.blocksRaycasts = !modal;
            }
        }
        if (VRModeManager.Active && Time.unscaledTime > nextOpacityPass) { nextOpacityPass = Time.unscaledTime + 0.5f; Opaque(); }
    }

    /// <summary>Headset: see-through panels over a busy city are unreadable. Make the panels
    /// solid and drop the full-panel dimming sheets (they still catch clicks).</summary>
    void Opaque()
    {
        var canvas = GameObject.Find("GameCanvas");
        if (canvas == null) return;
        foreach (var img in canvas.GetComponentsInChildren<Image>(false))
        {
            var c = img.color;
            if (c.a < 0.05f || c.a > 0.95f) continue;
            var rt = img.rectTransform;
            bool sheet = rt.anchorMin == Vector2.zero && rt.anchorMax == Vector2.one && rt.parent != null
                         && (rt.parent.GetComponent<Canvas>() != null || rt.parent.parent == null);
            bool panel = rt.rect.width > 240f && rt.rect.height > 60f;
            bool dark = c.r + c.g + c.b < 1.2f;
            if (sheet) { c.a = 0f; img.color = c; }
            else if (panel && dark) { c.a = 0.97f; img.color = c; }
        }
    }
}
