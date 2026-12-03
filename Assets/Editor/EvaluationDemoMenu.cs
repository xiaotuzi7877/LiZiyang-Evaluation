using System.Reflection;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Demo helpers for Client Briefs &amp; Evaluation (Play mode only):
/// start a story level, build its passing reference house, or build the same
/// house with the bed missing (the fail-then-fix demo). Note: they replace the
/// level's current plot, and the level autosave follows.
/// </summary>
public static class EvaluationDemoMenu
{
    const string Root = "UIKEA/Evaluation/";

    [MenuItem(Root + "Start Level 1 (First Client)")] static void Start1() => StartLevel(1);
    [MenuItem(Root + "Start Level 2 (Growing Family)")] static void Start2() => StartLevel(2);
    [MenuItem(Root + "Start Level 3 (Sunlit Living)")] static void Start3() => StartLevel(3);
    [MenuItem(Root + "Start Level 7 (Family Reunion)")] static void Start7() => StartLevel(7);
    [MenuItem(Root + "Start Level 4 (Dream House)")] static void Start4() => StartLevel(4);

    [MenuItem(Root + "Start Level 1 (First Client)", true)]
    [MenuItem(Root + "Start Level 2 (Growing Family)", true)]
    [MenuItem(Root + "Start Level 3 (Sunlit Living)", true)]
    [MenuItem(Root + "Start Level 7 (Family Reunion)", true)]
    [MenuItem(Root + "Start Level 4 (Dream House)", true)]
    [MenuItem(Root + "Build Two-Storey Dream House (level 4)", true)]
    [MenuItem(Root + "Locate First Problem", true)]
    [MenuItem(Root + "Skip Tour", true)]
    [MenuItem(Root + "Build Reference House (current level)", true)]
    [MenuItem(Root + "Build House Missing The Bed (fail-then-fix)", true)]
    [MenuItem(Root + "Open Brief", true)]
    [MenuItem(Root + "Submit (opens the confirm dialog)", true)]
    [MenuItem(Root + "Dialog: Submit", true)]
    [MenuItem(Root + "Dialog: Replay tour", true)]
    [MenuItem(Root + "Dialog: Back to build", true)]
    [MenuItem(Root + "Dialog: Collect & next", true)]
    [MenuItem(Root + "Dialog: Cancel", true)]
    [MenuItem(Root + "Problems/1 No bedroom (level 1)", true)]
    [MenuItem(Root + "Problems/2 Bedroom too small (level 1)", true)]
    [MenuItem(Root + "Problems/3 Kitchen not connected to dining (level 2)", true)]
    [MenuItem(Root + "Problems/4 No bathroom (level 1)", true)]
    [MenuItem(Root + "Problems/5 Can't get upstairs (level 4)", true)]
    [MenuItem(Root + "Problems/6 Stairs for a client who can't climb (level 1)", true)]
    [MenuItem(Root + "Problems/7 Bedrooms without windows (level 2)", true)]
    [MenuItem(Root + "Problems/8 Over budget (level 1)", true)]
    [MenuItem(Root + "Reset First-Time Tips", true)]
    [MenuItem(Root + "Start Workshop (default challenge)", true)]
    [MenuItem(Root + "Start Free Mode", true)]
    static bool Playing() => Application.isPlaying;

    static void StartLevel(int index)
    {
        var ui = Object.FindAnyObjectByType<GameUI>();
        if (ui == null) { Debug.LogWarning("No GameUI in the scene."); return; }
        typeof(GameUI).GetMethod("StartLevel", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(ui, new object[] { index });
        Tidy();
    }

    /// <summary>Recording polish after a house is built: hide the stray test sofa left in the
    /// scene, show the ground floor without its roof (a fresh roof stays up until the level
    /// view refreshes), and frame the house to the right of the brief panel.</summary>
    static void Tidy()
    {
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
            if (t.parent == null && t.name == "BrownSofa") t.gameObject.SetActive(false);
        var bm = Object.FindAnyObjectByType<BuildManager>();
        var grid = Object.FindAnyObjectByType<GridSystem>();
        if (bm == null || grid == null) return;
        bm.currentLevel = 0;
        bm.SnapReveal();
        FrameHouse(grid);
    }

    static void FrameHouse(GridSystem grid)
    {
        var cam = Camera.main;
        var iso = cam != null ? cam.GetComponent<IsoCameraController>() : null;
        if (iso == null || iso.pivot == null || !iso.isActiveAndEnabled) return; // VR: the rig frames itself
        bool any = false; Bounds b = default;
        foreach (var r in grid.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || r.transform.parent == null || r.transform.parent.name != "Floors") continue;
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }
        if (!any) return;
        cam.orthographicSize = Mathf.Clamp(Mathf.Max(b.size.x, b.size.z) * 0.62f, 6f, 12f);
        // the brief covers the left ~45% of the screen: put the house centre at about 68% across
        var right = Vector3.ProjectOnPlane(cam.transform.right, Vector3.up).normalized;
        float halfW = cam.orthographicSize * cam.aspect;
        var c = b.center; c.y = iso.pivot.position.y;
        iso.pivot.position = c - right * (0.36f * halfW);
        var zoom = typeof(IsoCameraController).GetField("targetSize", BindingFlags.Instance | BindingFlags.NonPublic);
        if (zoom != null) zoom.SetValue(iso, cam.orthographicSize);
    }

    [MenuItem(Root + "Build Reference House (current level)")]
    static void BuildReference() => Build(false);

    [MenuItem(Root + "Build House Missing The Bed (fail-then-fix)")]
    static void BuildBroken() => Build(true);

    [MenuItem(Root + "Open Brief")]
    static void OpenBrief()
    {
        var ui = Object.FindAnyObjectByType<GameUI>();
        typeof(GameUI).GetMethod("ShowBrief", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(ui, new object[] { true });
    }

    [MenuItem(Root + "Submit (opens the confirm dialog)")]
    static void Submit()
    {
        var ui = Object.FindAnyObjectByType<GameUI>();
        typeof(GameUI).GetMethod("SubmitMission", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(ui, null);
    }

    [MenuItem(Root + "Dialog: Submit")] static void DSubmit() => Press("Button_Submit");
    [MenuItem(Root + "Dialog: Replay tour")] static void DReplay() => Press("Button_Replay tour");
    [MenuItem(Root + "Dialog: Back to build")] static void DBack() => Press("Button_Back to build");
    [MenuItem(Root + "Dialog: Collect & next")] static void DCollect() => Press("Button_Collect & next");
    [MenuItem(Root + "Dialog: Cancel")] static void DCancel() => Press("Button_Cancel");

    /// <summary>Click a button of the open confirm / report card.</summary>
    static void Press(string name)
    {
        foreach (var b in Object.FindObjectsByType<UnityEngine.UI.Button>())
            if (b.name == name && b.isActiveAndEnabled) { b.onClick.Invoke(); return; }
        Debug.LogWarning("No open dialog button " + name);
    }

    [MenuItem(Root + "Build Two-Storey Dream House (level 4)")]
    static void BuildTwoStorey()
    {
        var grid = Object.FindAnyObjectByType<GridSystem>();
        if (grid == null) return;
        var kit = new HouseKit(grid);
        kit.Clear();
        kit.ReferenceTwoStorey();
        Tidy();
        Debug.Log("Built the two-storey Dream House.");
    }

    // ---- problem scenarios: the level's passing reference house with exactly one thing broken,
    //      built through the same GridSystem calls a player's tools use (for recording the error catches)

    [MenuItem(Root + "Problems/1 No bedroom (level 1)")]
    static void P1() => Scenario(1, (kit, g) => RemoveItems(g, "Bed"));

    [MenuItem(Root + "Problems/2 Bedroom too small (level 1)")]
    static void P2() => Scenario(1, (kit, g) =>
    {
        // a wall across the bedroom (x 5-7) leaves it 2 x 3 = 6 m²; a door keeps the bathroom reachable
        kit.Door(7, 2, 1); kit.Solid(7, 3, 1); kit.Solid(7, 4, 1);
    });

    [MenuItem(Root + "Problems/3 Kitchen not connected to dining (level 2)")]
    static void P3() => Scenario(2, (kit, g) =>
    {
        kit.Solid(5, 2, 1);   // the kitchen-dining door becomes a wall
        kit.Door(7, 5, 0);    // the dining room is still reached, through the bedroom behind it
    });

    [MenuItem(Root + "Problems/4 No bathroom (level 1)")]
    static void P4() => Scenario(1, (kit, g) => RemoveItems(g, "Toilet", "Bathtub"));

    [MenuItem(Root + "Problems/5 Can't get upstairs (level 4)")]
    static void P5() => Scenario(4, (kit, g) =>
    {
        kit.Clear();
        kit.ReferenceTwoStorey();
        kit.Solid(7, 3, 1, 1); // a wall upstairs at the top of the stairs: the client can't get up
    });

    [MenuItem(Root + "Problems/6 Stairs for a client who can't climb (level 1)")]
    static void P6() => Scenario(1, (kit, g) =>
    {
        if (g.PlaceStair(2, 3, 0, 0) == null) Debug.LogWarning("Could not place the staircase.");
    });

    [MenuItem(Root + "Problems/7 Bedrooms without windows (level 2)")]
    static void P7() => Scenario(2, (kit, g) => { kit.Solid(3, 8, 0); kit.Solid(6, 8, 0); });

    [MenuItem(Root + "Problems/8 Over budget (level 1)")]
    static void P8() => Scenario(1, (kit, g) =>
    {
        var mission = Object.FindAnyObjectByType<MissionManager>();
        int budget = mission != null && mission.Current != null ? mission.Current.budget : 0;
        // an annex of extra rooms behind the house (roofed) until the money runs out
        for (int i = 0; i < 20 && budget > 0 && g.ComputeTotalCost() < budget; i++)
            kit.Room(2 + (i % 5) * 3, 6 + (i / 5) * 3, 3, 3);
        kit.Roof(0);
        Debug.Log($"Cost {g.ComputeTotalCost():N0} of {budget:N0}.");
    });

    static void RemoveItems(GridSystem g, params string[] names)
    {
        var doomed = new System.Collections.Generic.List<FurniturePiece>();
        foreach (var f in g.EnumerateFurniture())
            if (System.Array.IndexOf(names, f.itemName) >= 0) doomed.Add(f);
        foreach (var f in doomed) g.RemoveFurniture(f);
    }

    /// <summary>Start the level (its save loads at once), build its reference house over it,
    /// break it, open the brief.</summary>
    static void Scenario(int level, System.Action<HouseKit, GridSystem> breakIt)
    {
        StartLevel(level);
        var grid = Object.FindAnyObjectByType<GridSystem>();
        if (grid == null) return;
        var kit = new HouseKit(grid);
        kit.Clear();
        kit.Reference(level);
        breakIt(kit, grid);
        if (EvaluationService.Instance != null) EvaluationService.Instance.Refresh();
        Tidy();
        OpenBrief();
    }

    // ---- desktop / VR: this recording branch starts on the desktop even with a headset
    //      plugged in (the client tour, tips and inspect card are desktop features)

    const string VrItem = Root + "Start In VR When A Headset Is Connected";

    static UnityEngine.XR.Management.XRGeneralSettings StandaloneXR() =>
        UnityEditor.XR.Management.XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Standalone);

    [MenuItem(VrItem)]
    static void ToggleVr()
    {
        var s = StandaloneXR();
        if (s == null) { Debug.LogWarning("No XR settings for Standalone."); return; }
        s.InitManagerOnStart = !s.InitManagerOnStart;
        EditorUtility.SetDirty(s);
        AssetDatabase.SaveAssets();
        Debug.Log(s.InitManagerOnStart ? "Next Play starts in VR when a headset is connected."
                                       : "Next Play starts on the desktop (headset ignored).");
    }

    [MenuItem(VrItem, true)]
    static bool ToggleVrCheck()
    {
        var s = StandaloneXR();
        Menu.SetChecked(VrItem, s != null && s.InitManagerOnStart);
        return !Application.isPlaying; // takes effect on the next Play
    }

    const string SimItem = Root + "Simulate Headset View (no headset needed)";

    /// <summary>Check the VR layout without a headset: the next Play runs the VR front end
    /// with a still camera at standing height (the controllers do nothing).</summary>
    [MenuItem(SimItem)]
    static void ToggleSimulate()
    {
        bool on = PlayerPrefs.GetInt(VRModeManager.SimulateKey, 0) == 0;
        PlayerPrefs.SetInt(VRModeManager.SimulateKey, on ? 1 : 0);
        PlayerPrefs.Save();
        Debug.Log(on ? "Next Play shows the headset layout (simulated)." : "Simulated headset view off.");
    }

    [MenuItem(SimItem, true)]
    static bool ToggleSimulateCheck()
    {
        Menu.SetChecked(SimItem, PlayerPrefs.GetInt(VRModeManager.SimulateKey, 0) == 1);
        return !Application.isPlaying;
    }

    /// <summary>Show the five first-time tips again (they are stored in PlayerPrefs).</summary>
    [MenuItem(Root + "Reset First-Time Tips")]
    static void ResetTips()
    {
        for (int i = 0; i < 5; i++) PlayerPrefs.DeleteKey("uikea.eval.tip." + i);
        PlayerPrefs.Save();
        Debug.Log("The five evaluation tips will show again.");
    }

    [MenuItem(Root + "Skip Tour")]
    static void SkipTour() { if (ClientTourDirector.Instance != null) ClientTourDirector.Instance.Skip(); }

    [MenuItem(Root + "Locate First Problem")]
    static void LocateFirst()
    {
        var res = EvaluationService.Instance != null ? EvaluationService.Instance.Live : null;
        var ui = Object.FindAnyObjectByType<GameUI>();
        if (res == null || ui == null) { Debug.LogWarning("No live result."); return; }
        var first = res.requirements.Find(r => !r.pass);
        if (first == null) { Debug.Log("Nothing to fix."); return; }
        typeof(GameUI).GetMethod("LocateRequirement", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(ui, new object[] { first });
        Debug.Log("Located: " + first.label);
    }

    [MenuItem(Root + "Start Workshop (default challenge)")]
    static void StartWorkshop()
    {
        var bm = Object.FindAnyObjectByType<BuildManager>();
        var mission = Object.FindAnyObjectByType<MissionManager>();
        var ui = Object.FindAnyObjectByType<GameUI>();
        HideMenu(ui);
        bm.BeginSession(false, -1, 2);
        mission.BeginWorkshop(new WorkshopChallenge());
        OpenBrief();
    }

    [MenuItem(Root + "Start Free Mode")]
    static void StartFree()
    {
        var bm = Object.FindAnyObjectByType<BuildManager>();
        var mission = Object.FindAnyObjectByType<MissionManager>();
        var ui = Object.FindAnyObjectByType<GameUI>();
        HideMenu(ui);
        bm.BeginSession(true);
        mission.BeginSession(false);
        OpenBrief();
    }

    static void HideMenu(GameUI ui)
    {
        var f = typeof(GameUI).GetField("menuPanel", BindingFlags.Instance | BindingFlags.NonPublic);
        var panel = f?.GetValue(ui) as Component;
        if (panel != null) panel.gameObject.SetActive(false);
    }

    static void Build(bool withoutBed)
    {
        var grid = Object.FindAnyObjectByType<GridSystem>();
        var mission = Object.FindAnyObjectByType<MissionManager>();
        if (grid == null || mission == null || !mission.StoryActive) { Debug.LogWarning("Start a story level first."); return; }
        var kit = new HouseKit(grid);
        kit.Clear();
        kit.Reference(Mathf.Max(0, mission.LevelIndex));
        if (withoutBed)
            foreach (var f in grid.EnumerateFurniture())
                if (f.itemName == "Bed") { grid.RemoveFurniture(f); break; }
        Tidy();
        Debug.Log($"Built the {(withoutBed ? "bed-less" : "reference")} house for level {mission.LevelIndex}.");
    }
}
