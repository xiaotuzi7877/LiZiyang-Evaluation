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
    [MenuItem(Root + "Start Level 7 (Family Reunion)")] static void Start7() => StartLevel(7);
    [MenuItem(Root + "Start Level 4 (Dream House)")] static void Start4() => StartLevel(4);

    [MenuItem(Root + "Start Level 1 (First Client)", true)]
    [MenuItem(Root + "Start Level 2 (Growing Family)", true)]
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
    [MenuItem(Root + "Start Workshop (default challenge)", true)]
    [MenuItem(Root + "Start Free Mode", true)]
    static bool Playing() => Application.isPlaying;

    static void StartLevel(int index)
    {
        var ui = Object.FindAnyObjectByType<GameUI>();
        if (ui == null) { Debug.LogWarning("No GameUI in the scene."); return; }
        typeof(GameUI).GetMethod("StartLevel", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(ui, new object[] { index });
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
        Debug.Log("Built the two-storey Dream House.");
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
        Debug.Log($"Built the {(withoutBed ? "bed-less" : "reference")} house for level {mission.LevelIndex}.");
    }
}
