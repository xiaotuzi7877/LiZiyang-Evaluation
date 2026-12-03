using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

/// <summary>
/// Tool-mode building: raycast the mouse onto the current level's plane, snap to
/// grid, show a ghost preview, place/erase. Floors use rectangle drag; walls use
/// drag painting; door/window use single clicks. [ ] / PgUp / PgDn change level;
/// levels above the current one are hidden (cutaway view).
/// Touch mapping comes later; the prototype drives with mouse + keyboard.
/// </summary>
public class BuildManager : MonoBehaviour
{
    // Append only (scene-serialized by index). HalfWall/Railing/Fence/Shoji are
    // variants shown under the Wall and Door toolbar groups.
    public enum Tool
    {
        Wall, Floor, Erase, Door, Window, Stair, Roof, Furniture, HalfWall, Railing, Fence, Shoji, Pillar, Balcony,
        FlatRoof, GableRoof, LowWall, FenceGate, ArchedDoor, Tokonoma, Engawa, SplitLevel, Skylight, Chimney,
    }

    public static RoofFixtureKind? FixtureKindOf(Tool t) =>
        t == Tool.Skylight ? RoofFixtureKind.Skylight : t == Tool.Chimney ? RoofFixtureKind.Chimney : (RoofFixtureKind?)null;

    public static PlatformKind? PlatformKindOf(Tool t) =>
        t == Tool.Engawa ? PlatformKind.Engawa : t == Tool.SplitLevel ? PlatformKind.SplitLevel : (PlatformKind?)null;

    static RoofShape RoofShapeOf(Tool t) =>
        t == Tool.FlatRoof ? RoofShape.Flat : t == Tool.GableRoof ? RoofShape.Gable : RoofShape.Hip;

    /// <summary>Low-edge kind for the edge tools, null for every other tool.</summary>
    public static EdgeKind? EdgeKindOf(Tool t)
    {
        switch (t)
        {
            case Tool.HalfWall: return EdgeKind.HalfWall;
            case Tool.Railing: return EdgeKind.Railing;
            case Tool.Fence: return EdgeKind.Fence;
            case Tool.LowWall: return EdgeKind.LowWall;
            case Tool.FenceGate: return EdgeKind.FenceGate;
            default: return null;
        }
    }

    static Tool ToolForEdge(EdgeKind k)
    {
        switch (k)
        {
            case EdgeKind.HalfWall: return Tool.HalfWall;
            case EdgeKind.Railing: return Tool.Railing;
            case EdgeKind.LowWall: return Tool.LowWall;
            case EdgeKind.FenceGate: return Tool.FenceGate;
            default: return Tool.Fence;
        }
    }

    /// <summary>Wall feature for the door-group / window tools.</summary>
    static WallOpening OpeningOf(Tool t)
    {
        switch (t)
        {
            case Tool.Door: return WallOpening.Door;
            case Tool.Shoji: return WallOpening.Shoji;
            case Tool.ArchedDoor: return WallOpening.ArchedDoor;
            case Tool.Tokonoma: return WallOpening.Tokonoma;
            default: return WallOpening.Window;
        }
    }

    static Tool ToolForOpening(WallOpening o)
    {
        switch (o)
        {
            case WallOpening.Door: return Tool.Door;
            case WallOpening.Window: return Tool.Window;
            case WallOpening.Shoji: return Tool.Shoji;
            case WallOpening.ArchedDoor: return Tool.ArchedDoor;
            case WallOpening.Tokonoma: return Tool.Tokonoma;
            default: return Tool.Wall;
        }
    }

    static FeedbackFX.Piece FxPieceFor(WallOpening o) =>
        o == WallOpening.Window ? FeedbackFX.Piece.Window
        : o == WallOpening.Shoji || o == WallOpening.Tokonoma ? FeedbackFX.Piece.Shoji
        : FeedbackFX.Piece.Door;

    public GridSystem grid;
    public Tool tool = Tool.Wall;
    public int currentLevel;

    Camera cam;
    IsoCameraController camController;
    Transform ghost;
    MeshRenderer ghostRenderer;
    Material ghostOkMat, ghostBadMat;

    bool floorDragging;
    Vector2Int dragStart;
    RectInt dragRect;

    public float flyDuration = 0.3f;
    bool overviewMode;
    float[] reveal;
    float gridLineY;

    int stairRot;
    Transform stairGhost;
    MeshRenderer[] stairGhostRenderers;

    Transform roofGhost;
    int roofFootprintHash;
    int roofFootprintLevel = -1;

    public string saveSlot = "building_story";
    string autoSlot = "autosave_story";
    BuildingData initialPlot;
    BuildingData sessionStart;
    public bool SessionStarted { get; private set; }
    public bool FreeMode { get; private set; }

    FurnitureItem selectedFurniture;
    FurniturePiece movingPiece;
    enum FurnitureEdit { None, Move, Amber, Teal }
    FurnitureEdit pickEdit;
    int furnRot;
    string selectedFloorStyle; // empty = lay default style, never repaint
    string selectedWallStyle;   // empty = build default style, never repaint
    // per-kind catalogs: door walls pick door styles, windows window styles, ...
    readonly System.Collections.Generic.Dictionary<WallOpening, string> selectedOpeningStyle =
        new System.Collections.Generic.Dictionary<WallOpening, string>();
    string selectedPillarStyle;
    string selectedBalconyStyle;
    readonly System.Collections.Generic.Dictionary<EdgeKind, string> selectedEdgeStyle =
        new System.Collections.Generic.Dictionary<EdgeKind, string>();
    WalkController walk;

    // Confirm-flow placement (furniture & stairs): tap parks the ghost, the
    // Rotate/Confirm/Cancel buttons drive it; nothing is placed until Confirm.
    bool hasPendingFurn;
    int pendingSx, pendingSz;
    bool hasPendingStair;
    Vector2Int pendingStairCell;

    // Single-pointer gesture: short press = tap (build), long move = camera pan
    bool gestureActive, gestureIsPan;
    Vector2 gestureStartPos, lastPointerPos;

    // Hold-to-erase locks onto the first category hit, so deleting furniture
    // can't cascade into the floor beneath it on the next held frame.
    enum EraseKind { None, Wall, Stair, Furniture, Roof, Floor, Edge, Pillar, Balcony, Platform, Fixture }
    EraseKind eraseLock;
    bool Allow(EraseKind k) => eraseLock == EraseKind.None || eraseLock == k;

    // Walk mode: quick taps on the look side of the screen build; drags look around.
    Vector2 walkTapStart;
    float walkTapTime;
    bool walkTapValid;

    void Start()
    {
        cam = Camera.main;
        camController = FindFirstObjectByType<IsoCameraController>();
        walk = FindFirstObjectByType<WalkController>();
        mission = FindFirstObjectByType<MissionManager>();
        if (grid == null) grid = FindFirstObjectByType<GridSystem>();
        // ambient highlights (room glow, floor flash, roof shimmer, support warnings)
        if (FindFirstObjectByType<StructureHighlights>() == null)
            new GameObject("StructureHighlights").AddComponent<StructureHighlights>();
        // tour mode (constant-speed walk-through before submitting; T previews it)
        if (FindFirstObjectByType<TourCamera>() == null)
            new GameObject("TourCamera").AddComponent<TourCamera>();

        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = "PlacementGhost";
        Destroy(go.GetComponent<Collider>());
        ghost = go.transform;
        ghostRenderer = go.GetComponent<MeshRenderer>();
        ghostOkMat = CreateGhostMaterial(new Color(0.30f, 0.90f, 0.50f, 0.45f));
        ghostBadMat = CreateGhostMaterial(new Color(0.95f, 0.35f, 0.30f, 0.45f));
        SetPreviewContrast(GameUI.HighContrastEnabled);
        ghost.gameObject.SetActive(false);

        if (grid != null)
        {
            var sg = new GameObject("StairGhost");
            grid.BuildStairChildren(sg.transform, ghostOkMat);
            foreach (var col in sg.GetComponentsInChildren<Collider>()) Destroy(col);
            stairGhostRenderers = sg.GetComponentsInChildren<MeshRenderer>();
            stairGhost = sg.transform;
            sg.SetActive(false);
        }

        reveal = new float[grid != null ? Mathf.Max(1, grid.maxLevels) : 1];
        ApplyLevel(true);
        // Loading waits for the main menu: BeginSession() picks the mode's save.
    }

    /// <summary>True when the last BeginSession found a saved plot to restore.</summary>
    public bool LastSessionRestored { get; private set; }

    /// <summary>Enter story or free mode from the main menu; each mode keeps its
    /// own building saves. Story levels (storyLevel >= 0) each get their own slots.</summary>
    public void BeginSession(bool freeMode, int storyLevel = -1, int workshopSlot = -1)
    {
        if (SessionStarted || grid == null) return;
        FreeMode = freeMode;
        string folder = System.IO.Path.GetDirectoryName(saveSlot) ?? "";
        string story = storyLevel >= 0 ? "story_L" + storyLevel : "story";
        string slot = workshopSlot >= 0 ? "workshop_" + workshopSlot : freeMode ? "free" : story;
        saveSlot = System.IO.Path.Combine(folder, "building_" + slot);
        autoSlot = System.IO.Path.Combine(folder, "autosave_" + slot);
        bool firstEntry = initialPlot == null;
        if (firstEntry) initialPlot = BuildingSerializer.Capture(grid);
        LastSessionRestored = BuildingSerializer.LoadFromFile(grid, autoSlot);
        if (!LastSessionRestored && workshopSlot < 0 && !freeMode && storyLevel == 1)
            LastSessionRestored = BuildingSerializer.LoadFromFile(grid, System.IO.Path.Combine(folder, "autosave_story"));
        if (LastSessionRestored) ShowToast("Progress restored");
        else if (storyLevel >= 0 || workshopSlot >= 0) grid.ClearAll();
        else if (!firstEntry) BuildingSerializer.Apply(grid, initialPlot);
        sessionStart = BuildingSerializer.Capture(grid);
        currentLevel = 0;
        overviewMode = false;
        ApplyLevel(true);
        ClearUndo(); // history belongs to one plot
        SessionStarted = true;
        PlotEpoch++;
    }

    /// <summary>Goes up whenever the whole plot is swapped out (session start, Load,
    /// Reset), so highlights and alerts re-baseline quietly instead of reacting.</summary>
    public int PlotEpoch { get; private set; }

    /// <summary>Back to the main menu: save this mode's world and pause input.</summary>
    public void EndSession()
    {
        if (!SessionStarted) return;
        if (grid != null) BuildingSerializer.SaveToFile(grid, autoSlot);
        ClearLayoutInteraction();
        SessionStarted = false;
    }

    void OnDestroy()
    {
        if (SessionStarted && grid != null) BuildingSerializer.SaveToFile(grid, autoSlot);
    }

    void ShowToast(string msg)
    {
        if (GameUI.Instance != null) GameUI.Instance.ShowToast(msg);
    }

    MissionManager mission;

    /// <summary>Error catch: the action is refused — "nope" sound + red puff + a
    /// message that says why and how to fix it.</summary>
    void Reject(string msg, Vector3 at)
    {
        FeedbackFX.I.Invalid(at);
        if (!string.IsNullOrEmpty(msg)) ShowToast(msg);
    }

    /// <summary>Out-of-budget / out-of-supplies catch (story commissions only; free
    /// mode has neither). Null when both the money and the materials still fit.</summary>
    string BudgetError(int addCost, string what, GridSystem.MaterialBill bill = default)
    {
        if (grid == null || mission == null || !mission.HasBrief || mission.Current == null)
            return null;
        if (addCost > 0)
        {
            int left = mission.Current.budget - grid.ComputeTotalCost();
            if (addCost > left)
                return "Out of budget: " + what + " costs $" + addCost.ToString("N0") + " but only $"
                     + Mathf.Max(left, 0).ToString("N0") + " is left. Erase something or build smaller.";
        }
        var b = mission.Current;
        if (!b.HasSupplies) return null;
        var used = grid.ComputeMaterialUse();
        return Short("wood", bill.wood, b.wood - used.wood, what)
            ?? Short("plaster", bill.plaster, b.plaster - used.plaster, what)
            ?? Short("glass", bill.glass, b.glass - used.glass, what)
            ?? Short("roof tile", bill.tile, b.roofTile - used.tile, what);
    }

    static string Short(string supply, int need, int left, string what) =>
        need <= 0 || need <= left ? null
        : "Out of " + supply + ": " + what + " needs " + need + " " + supply + " but only "
          + Mathf.Max(left, 0) + " is left. Erase something or pick pieces that use other materials.";

    // ---- inspect (TDD 1d): View mode taps select a piece for the stats panel ----

    Component inspected;
    /// <summary>The piece shown in the inspect panel (null = panel closed).</summary>
    public Component Inspected => inspected != null ? inspected : null; // Unity-null after erase
    public void CloseInspect() => inspected = null;
    /// <summary>Counts every View-mode tap (the chimney secret listens for repeats).</summary>
    public int InspectTaps { get; private set; }

    /// <summary>Nearest structural piece under the ray (null on ground, furniture, sky).</summary>
    static Component PickPiece(Ray ray)
    {
        RaycastHit best = default;
        bool any = false;
        foreach (var h in Physics.RaycastAll(ray, 500f))
        {
            if (h.collider is CharacterController) continue; // the walker / XR rig
            if (!any || h.distance < best.distance) { best = h; any = true; }
        }
        return any ? GridSystem.PieceOf(best.collider) : null;
    }

    /// <summary>Green ghost box around the inspected piece.</summary>
    void OutlineInspected()
    {
        bool got = false;
        Bounds b = default;
        foreach (var r in inspected.GetComponentsInChildren<Renderer>())
        {
            if (!got) { b = r.bounds; got = true; }
            else b.Encapsulate(r.bounds);
        }
        if (got) ShowGhost(b.center, b.size + Vector3.one * 0.06f, true);
    }

    int OpeningPrice(WallOpening o) => grid.OpeningPrice(o);

    // ---- Public API shared by keyboard shortcuts and UI buttons ----

    public void SetPreviewContrast(bool high)
    {
        if (ghostOkMat == null || ghostBadMat == null) return;
        ghostOkMat.SetColor("_BaseColor", high ? new Color(0, 1, 1, 0.85f) : new Color(0.30f, 0.90f, 0.50f, 0.45f));
        ghostBadMat.SetColor("_BaseColor", high ? new Color(1, 0.55f, 0, 0.9f) : new Color(0.95f, 0.35f, 0.30f, 0.45f));
    }

    public void SetTool(Tool t)
    {
        if (tool != t && (tool == Tool.Furniture || tool == Tool.Stair)) ClearPlacement(false);
        tool = t;
    }

    public void BeginFurnitureEdit(FurnitureFinish finish = FurnitureFinish.Original)
    {
        var studio = InteriorWorkshop.Instance;
        if (!SessionStarted || studio == null) return;
        bool moving = finish == FurnitureFinish.Original;
        if (moving ? !studio.MoveUnlocked : !studio.FinishUnlocked) return;
        CancelPlacement();
        tool = Tool.Furniture;
        pickEdit = moving ? FurnitureEdit.Move : finish == FurnitureFinish.Teal ? FurnitureEdit.Teal : FurnitureEdit.Amber;
        ShowToast(moving ? "Select a piece to move." : "Select a piece to apply the finish.");
    }

    void PickFurnitureForEdit(Vector3 point)
    {
        if (!grid.TryGetFurnitureAt(point, currentLevel, out var piece))
        {
            ShowToast("Select furniture already on the floor.");
            return;
        }
        var edit = pickEdit;
        pickEdit = FurnitureEdit.None;
        if (edit == FurnitureEdit.Move)
        {
            selectedFurniture = grid.FindItem(piece.itemName);
            if (selectedFurniture == null) return;
            movingPiece = piece;
            furnRot = piece.rot;
            ShowToast("Choose the new location, then confirm.");
            return;
        }
        var finish = edit == FurnitureEdit.Teal ? FurnitureFinish.Teal : FurnitureFinish.Amber;
        if (grid.SetFurnitureFinish(piece, finish))
        {
            StudioFeedback.Play(piece.transform.position, StudioCue.Finish);
            InteriorWorkshop.Instance?.RecordFinished(piece);
            ShowToast(piece.itemName + " finished in " + finish + ".");
        }
        else ShowToast("That finish is already applied.");
    }

    /// <summary>Apply an unlocked workbench swatch to one piece as an undoable edit.</summary>
    public bool ApplySampleFinish(FurniturePiece piece, FurnitureFinish finish)
    {
        if (!SessionStarted || grid == null || piece == null || piece.finish == finish ||
            (int)finish < (int)FurnitureFinish.Linen || !System.Enum.IsDefined(typeof(FurnitureFinish), finish))
            return false;
        BeginUndoable();
        bool changed = grid.SetFurnitureFinish(piece, finish);
        EndUndoable("Applied " + finish + " sample");
        if (changed) StudioFeedback.Play(piece.transform.position, StudioCue.Finish);
        return changed;
    }

    /// <summary>True while the Rotate/Confirm/Cancel buttons should be visible.
    /// Stays up during walk (placing furniture in first person is allowed);
    /// hidden in view mode, which suppresses all building.</summary>
    public bool ShowPlacementControls =>
        !overviewMode
        && ((tool == Tool.Furniture && selectedFurniture != null) || tool == Tool.Stair);

    public void RotatePlacement()
    {
        if (tool == Tool.Furniture)
        {
            if (selectedFurniture != null && hasPendingFurn)
            {
                // rotate around the footprint center so the ghost stays put
                var oldFpt = GridSystem.FurnFootprint(selectedFurniture, furnRot);
                float s = grid != null ? grid.SubCell : 0.25f;
                float cx = pendingSx * s + oldFpt.x * 0.5f;
                float cz = pendingSz * s + oldFpt.y * 0.5f;
                furnRot = (furnRot + 1) & 3;
                var newFpt = GridSystem.FurnFootprint(selectedFurniture, furnRot);
                pendingSx = Mathf.RoundToInt((cx - newFpt.x * 0.5f) / s);
                pendingSz = Mathf.RoundToInt((cz - newFpt.y * 0.5f) / s);
            }
            else furnRot = (furnRot + 1) & 3;
        }
        else stairRot = (stairRot + 1) & 3;
        RefreshPendingGhost();
        if (tool == Tool.Furniture && hasPendingFurn) StudioFeedback.Play(ghost.position, StudioCue.Rotate);
        else FeedbackFX.I.Rotated(FeedbackPos());
    }

    /// <summary>Where to anchor a sound/puff that has no piece of its own:
    /// the visible ghost, else the plot centre on the current level.</summary>
    Vector3 FeedbackPos()
    {
        if (stairGhost != null && stairGhost.gameObject.activeSelf) return stairGhost.position;
        if (ghost != null && ghost.gameObject.activeSelf) return ghost.position;
        if (grid == null) return transform.position;
        return grid.transform.position + new Vector3(
            grid.width * grid.cellSize * 0.5f, grid.LevelBaseY(currentLevel), grid.height * grid.cellSize * 0.5f);
    }

    public void ConfirmPlacement()
    {
        if (grid == null) return;
        bool moving = movingPiece != null;
        BeginUndoable();
        ConfirmPlacementCore();
        EndUndoable(moving ? "Moved furniture" : null);
    }

    void ConfirmPlacementCore()
    {
        if (tool == Tool.Furniture && selectedFurniture != null && hasPendingFurn)
        {
            string error = FurniturePlacementError(pendingSx, pendingSz);
            if (error == null)
            {
                if (movingPiece != null)
                {
                    var piece = movingPiece;
                    bool moved = piece.sx != pendingSx || piece.sz != pendingSz || piece.level != currentLevel;
                    if (!grid.TryMoveFurniture(piece, pendingSx, pendingSz, furnRot, currentLevel)) return;
                    ClearFurnitureEdit();
                    StudioFeedback.Play(piece.transform.position, StudioCue.Move);
                    ShowToast(piece.itemName + " repositioned.");
                    if (moved) InteriorWorkshop.Instance?.RecordMoved(piece);
                }
                else
                {
                    var piece = grid.PlaceFurniture(selectedFurniture, pendingSx, pendingSz, furnRot, currentLevel);
                    if (piece == null) return;
                    StudioFeedback.Play(piece.transform.position, StudioCue.Place);
                    ShowToast(selectedFurniture.DisplayName + " placed.");
                    InteriorWorkshop.Instance?.RecordPlaced(piece, selectedFurniture.workshopReward);
                }
                hasPendingFurn = false;
                HideGhost();
            }
            else { StudioFeedback.Play(ghost.position, StudioCue.Reject); ShowToast(error); }
        }
        else if (tool == Tool.Furniture && selectedFurniture != null)
            ShowToast("Tap a location first.");
        else if (tool == Tool.Stair && hasPendingStair)
        {
            string err = grid.StairRuleError(pendingStairCell.x, pendingStairCell.y, stairRot, currentLevel)
                         ?? BudgetError(grid.stairPrice, "a staircase", GridSystem.BillForStair());
            if (err != null) Reject(err, FeedbackPos());
            else if (grid.CanPlaceStair(pendingStairCell.x, pendingStairCell.y, stairRot, currentLevel))
            {
                var stair = grid.PlaceStair(pendingStairCell.x, pendingStairCell.y, stairRot, currentLevel);
                hasPendingStair = false;
                HideStairGhost();
                FeedbackFX.I.Placed(stair, FeedbackFX.Piece.Stair);
            }
            else
            {
                FeedbackFX.I.Invalid(FeedbackPos());
                ShowToast("Doesn't fit here");
            }
        }
    }

    void ClearFurnitureEdit()
    {
        if (movingPiece != null) selectedFurniture = null;
        movingPiece = null;
        pickEdit = FurnitureEdit.None;
    }

    public void CancelPlacement() => ClearPlacement(true);

    void ClearPlacement(bool playFeedback)
    {
        if (playFeedback && hasPendingFurn && ghost != null) StudioFeedback.Play(ghost.position, StudioCue.Cancel);
        ClearFurnitureEdit();
        hasPendingFurn = false;
        hasPendingStair = false;
        if (tool == Tool.Furniture) selectedFurniture = null;
        else if (tool == Tool.Stair) tool = Tool.Wall;
        HideGhost();
        HideStairGhost();
    }

    /// <summary>Redraw the parked ghost from pending state (also called from the
    /// Rotate button, when no pointer event would refresh it).</summary>
    void RefreshPendingGhost()
    {
        if (grid == null) return;
        if (tool == Tool.Furniture && selectedFurniture != null && hasPendingFurn)
        {
            var fpt = GridSystem.FurnFootprint(selectedFurniture, furnRot);
            float s = grid.SubCell;
            bool ok = FurniturePlacementError(pendingSx, pendingSz) == null;
            Vector3 center = grid.transform.TransformPoint(new Vector3(
                pendingSx * s + fpt.x * 0.5f,
                grid.LevelBaseY(currentLevel) + 0.12f + selectedFurniture.size.y * 0.5f,
                pendingSz * s + fpt.y * 0.5f));
            ShowGhost(center, new Vector3(fpt.x, selectedFurniture.size.y, fpt.y) * 1.02f, ok);
        }
        else if (tool == Tool.Stair && hasPendingStair)
        {
            bool ok = grid.StairRuleError(pendingStairCell.x, pendingStairCell.y, stairRot, currentLevel) == null;
            ShowStairGhost(grid.StairCenterWorld(pendingStairCell.x, pendingStairCell.y, stairRot, currentLevel),
                GridSystem.StairYaw(stairRot), ok);
        }
    }

    public bool WorkshopMode => mission != null && mission.IsWorkshop;
    public int FurnitureXP => mission != null && mission.StoryActive ? mission.CareerXP : 0;
    public bool FurnitureUnlocked(FurnitureItem item) => item != null
        && (mission == null || mission.CanBuy(item))
        && (!item.workshopReward || (InteriorWorkshop.Instance != null && InteriorWorkshop.Instance.PremiumUnlocked));

    string FurniturePlacementError(int sx, int sz)
    {
        // Moving an owned piece still checks its footprint, but costs nothing.
        string fit = grid.GetFurniturePlacementError(selectedFurniture, sx, sz, furnRot, currentLevel, movingPiece);
        if (fit != null || movingPiece != null) return fit;
        if (selectedFurniture.workshopReward && (InteriorWorkshop.Instance == null || !InteriorWorkshop.Instance.PremiumUnlocked))
            return "Complete the Interior Workshop to unlock this furniture.";
        if (!FurnitureUnlocked(selectedFurniture)) return $"Requires {selectedFurniture.unlockXP} career XP.";
        return BudgetError(selectedFurniture.price, selectedFurniture.DisplayName);
    }

    public void SelectFurniture(FurnitureItem item)
    {
        if (item == null || !FurnitureUnlocked(item)) return;
        ClearPlacement(false);
        selectedFurniture = item;
        tool = Tool.Furniture;
    }

    public void SelectFloorStyle(string styleName)
    {
        selectedFloorStyle = styleName;
        SetTool(Tool.Floor);
    }

    public void SelectWallStyle(WallOpening kind, string styleName)
    {
        if (kind == WallOpening.None) { selectedWallStyle = styleName; SetTool(Tool.Wall); return; }
        selectedOpeningStyle[kind] = styleName;
        SetTool(ToolForOpening(kind));
    }

    public void SelectPillarStyle(string styleName) { selectedPillarStyle = styleName; SetTool(Tool.Pillar); }
    public void SelectBalconyStyle(string styleName) { selectedBalconyStyle = styleName; SetTool(Tool.Balcony); }

    readonly System.Collections.Generic.Dictionary<PlatformKind, string> selectedPlatformStyle =
        new System.Collections.Generic.Dictionary<PlatformKind, string>();

    readonly System.Collections.Generic.Dictionary<RoofFixtureKind, string> selectedFixtureStyle =
        new System.Collections.Generic.Dictionary<RoofFixtureKind, string>();

    public void SelectFixtureStyle(RoofFixtureKind kind, string styleName)
    {
        selectedFixtureStyle[kind] = styleName;
        SetTool(kind == RoofFixtureKind.Skylight ? Tool.Skylight : Tool.Chimney);
    }

    public void SelectPlatformStyle(PlatformKind kind, string styleName)
    {
        selectedPlatformStyle[kind] = styleName;
        SetTool(kind == PlatformKind.Engawa ? Tool.Engawa : Tool.SplitLevel);
    }

    public void SelectEdgeStyle(EdgeKind kind, string styleName)
    {
        selectedEdgeStyle[kind] = styleName;
        SetTool(ToolForEdge(kind));
    }
    public bool OverviewOn => overviewMode;
    public string FurniturePlacementHint
    {
        get
        {
            if (!SessionStarted || !ShowPlacementControls || tool != Tool.Furniture || grid == null) return "";
            if (!hasPendingFurn) return "Tap a location to preview furniture.";
            return FurniturePlacementError(pendingSx, pendingSz)
                ?? "Ready: rotate or confirm placement.";
        }
    }
    public bool DraggingRect => floorDragging;
    public RectInt DragRect => dragRect;

    public void StepLevel(int delta)
    {
        if (walk != null && walk.Walking) return; // walking sees the whole house
        currentLevel += delta;
        overviewMode = false;
        ApplyLevel();
    }

    /// <summary>Instantly apply the current reveal targets (walk entry wants the
    /// complete house immediately, like toggling View).</summary>
    public void SnapReveal() => ApplyLevel(true);

    public void ToggleOverviewMode()
    {
        overviewMode = !overviewMode;
        if (grid != null) grid.SetGridLinesVisible(!overviewMode);
        if (!overviewMode && inspected != null) { inspected = null; HideGhost(); } // panel only lives in View mode
    }

    public void SaveGame()
    {
        if (grid == null) return;
        BuildingSerializer.SaveToFile(grid, saveSlot);
        ShowToast("Saved");
    }

    /// <summary>Restart option (TDD 1l): wipe the plot and start over from the
    /// ground floor. The manual save slot is left alone so Load can undo it.</summary>
    public void ResetPlot()
    {
        if (grid == null) return;
        if (walk != null && walk.Walking) walk.ExitWalk();
        ClearLayoutInteraction();

        Vector3 centre = grid.transform.position + new Vector3(
            grid.width * grid.cellSize * 0.5f, 0f, grid.height * grid.cellSize * 0.5f);
        BeginUndoable(); // a Reset can be undone too
        grid.ClearAll();
        EndUndoable("Reset plot");
        PlotEpoch++;
        if (SessionStarted) BuildingSerializer.SaveToFile(grid, autoSlot); // the restart sticks across sessions

        currentLevel = 0;
        overviewMode = false;
        ApplyLevel(true);
        FeedbackFX.I.Deleted(centre, Mathf.Max(grid.width, grid.height) * grid.cellSize * 0.5f);
        ShowToast("Plot cleared. Start again by laying a floor.");
    }

    public void LoadGame()
    {
        if (grid == null) return;
        BeginUndoable(); // Load can be undone back to what was on the plot
        if (BuildingSerializer.LoadFromFile(grid, saveSlot))
        {
            ClearLayoutInteraction();
            ApplyLevel(true);
            ShowToast("Loaded");
            PlotEpoch++; // whole plot swapped: highlights and alerts re-baseline quietly
        }
        else ShowToast("No saved layout. Use Save to create one first.");
        EndUndoable("Loaded save");
    }

    /// <summary>Restore the layout captured after this mode's autosave was opened.</summary>
    public void RestartLayout()
    {
        if (!SessionStarted || grid == null || sessionStart == null) return;
        if (walk != null && walk.Walking) walk.ExitWalk();
        ClearLayoutInteraction();
        BeginUndoable();
        BuildingSerializer.Apply(grid, sessionStart);
        EndUndoable("Restored starting layout");
        PlotEpoch++; // whole plot swapped: highlights and alerts re-baseline quietly
        BuildingSerializer.SaveToFile(grid, autoSlot);
        currentLevel = 0;
        overviewMode = false;
        tool = Tool.Furniture;
        ApplyLevel(true);
        ShowToast("Session starting layout restored.");
    }

    void ClearLayoutInteraction()
    {
        ClearPlacement(false);
        inspected = null;
        selectedFurniture = null;
        furnRot = stairRot = 0;
        floorDragging = gestureActive = gestureIsPan = walkTapValid = false;
        eraseLock = EraseKind.None;
        roofFootprintLevel = -1;
        HideRoofGhost();
    }

    float TargetReveal(int level) =>
        (overviewMode || (walk != null && walk.Walking) || TourCamera.Active || level <= currentLevel) ? 1f : 0f;

    void ApplyLevel(bool snap = false)
    {
        if (grid == null) return;
        currentLevel = Mathf.Clamp(currentLevel, 0, grid.maxLevels - 1);
        if (camController != null)
            camController.SetFocusHeight(grid.transform.position.y + grid.LevelBaseY(currentLevel), snap);
        if (snap)
        {
            for (int i = 0; i < reveal.Length; i++)
            {
                reveal[i] = TargetReveal(i);
                grid.ApplyLevelReveal(i, reveal[i]);
            }
            gridLineY = grid.LevelBaseY(currentLevel);
            grid.SetGridLinesHeight(gridLineY);
            grid.SetGridLinesVisible(!overviewMode);
        }
        // Non-snap changes animate toward their targets in Update.
    }

    void Update()
    {
        if (!SessionStarted) return;
        if (GameUI.InteriorModalOpen)
        {
            floorDragging = gestureActive = gestureIsPan = walkTapValid = false;
            eraseLock = EraseKind.None;
            HideGhost(); HideStairGhost(); HideRoofGhost();
            return;
        }
        if (TourCamera.Active || ClientTourDirector.Active || ClientBriefPanel.ModalOpen) // tour / submit dialogs own the input
        {
            floorDragging = false;
            HideGhost(); HideStairGhost(); HideRoofGhost();
            // the tour steps the shown storey with the client: keep the fly-in running,
            // or the upper floor never appears when the client climbs the stairs
            if (reveal != null && flyDuration > 0.001f)
                for (int i = 0; i < reveal.Length; i++)
                {
                    float target = TargetReveal(i);
                    if (Mathf.Approximately(reveal[i], target)) continue;
                    reveal[i] = Mathf.MoveTowards(reveal[i], target, Time.deltaTime / flyDuration);
                    grid.ApplyLevelReveal(i, reveal[i]);
                }
            return;
        }

        var kb = Keyboard.current;
        if (kb != null)
        {
            if (kb.digit1Key.wasPressedThisFrame) SetTool(Tool.Wall);
            if (kb.digit2Key.wasPressedThisFrame) SetTool(Tool.Floor);
            if (kb.digit3Key.wasPressedThisFrame) SetTool(Tool.Erase);
            if (kb.digit4Key.wasPressedThisFrame) SetTool(Tool.Door);
            if (kb.digit5Key.wasPressedThisFrame) SetTool(Tool.Window);
            if (kb.digit6Key.wasPressedThisFrame) SetTool(Tool.Stair);
            if (kb.digit7Key.wasPressedThisFrame) SetTool(Tool.Roof);
            if (kb.digit8Key.wasPressedThisFrame) SetTool(Tool.Furniture);
            if (kb.rKey.wasPressedThisFrame) RotatePlacement();
            if (kb.rightBracketKey.wasPressedThisFrame || kb.pageUpKey.wasPressedThisFrame) StepLevel(1);
            if (kb.leftBracketKey.wasPressedThisFrame || kb.pageDownKey.wasPressedThisFrame) StepLevel(-1);
            if (kb.f5Key.wasPressedThisFrame) SaveGame();
            if (kb.f9Key.wasPressedThisFrame) LoadGame();
            if (kb.tabKey.wasPressedThisFrame) ToggleOverviewMode();
            if (kb.zKey.wasPressedThisFrame && (kb.ctrlKey.isPressed || kb.leftCommandKey.isPressed)) Undo();
        }
        // tutorial gate: a shortcut can't sneak past a locked tool
        if (GameUI.Instance != null && GameUI.Instance.IsToolLocked(tool)) SetTool(Tool.Floor);

        if (cam == null || grid == null) return;

        // While walking, tools operate on the storey under the walker's feet —
        // otherwise the level filter rejects everything after using the stairs.
        bool walking = walk != null && walk.Walking;
        if (walking && walk.WalkerTransform != null)
            currentLevel = Mathf.Clamp(
                Mathf.FloorToInt((walk.WalkerTransform.position.y - grid.transform.position.y + 0.3f) / grid.wallHeight),
                0, grid.maxLevels - 1);

        // Level fly-in/fly-out: linear progress here, quadratic lift in ApplyLevelReveal.
        // Frozen while walking so upper storeys don't fly away over your head.
        float step = flyDuration > 0.001f ? Time.deltaTime / flyDuration : 1f;
        if (reveal != null && !walking)
        {
            for (int i = 0; i < reveal.Length; i++)
            {
                float target = TargetReveal(i);
                if (!Mathf.Approximately(reveal[i], target))
                {
                    reveal[i] = Mathf.MoveTowards(reveal[i], target, step);
                    grid.ApplyLevelReveal(i, reveal[i]);
                }
            }
        }
        // grid lines: hidden in overview, while walking, and at/above roof levels
        grid.SetGridLinesVisible(!overviewMode
            && !(walk != null && walk.Walking)
            && !grid.LevelHasRoofAtOrBelow(currentLevel));

        float gk = 1f - Mathf.Exp(-10f * Time.deltaTime);
        float glTarget = grid.LevelBaseY(currentLevel);
        if (Mathf.Abs(gridLineY - glTarget) > 0.0005f)
        {
            gridLineY = Mathf.Lerp(gridLineY, glTarget, gk);
            if (Mathf.Abs(gridLineY - glTarget) < 0.005f) gridLineY = glTarget;
            grid.SetGridLinesHeight(gridLineY);
        }

        if (DemoDirector.Running) { HideGhost(); HideStairGhost(); HideRoofGhost(); return; } // recording demo: nothing is built

        // --- unified pointer: mouse in editor, single-finger touch on device.
        // A touch must also count on its release frame (isPressed is already false
        // then) — otherwise taps and drag-commits are invisible on touchscreens. ---
        bool pointerValid = false, press = false, pressedNow = false, releasedNow = false, cancelNow = false;
        Vector2 pointerPos = default;
        int uiPointerId = -1;

        // --- VR: the right-hand ray + trigger replaces mouse/touch entirely ---
        bool vrPointer = VRModeManager.Active;
        Ray vrRay = default;
        if (vrPointer)
        {
            pointerValid = VRModeManager.Instance.TryGetBuildPointer(
                out vrRay, out press, out pressedNow, out releasedNow, out cancelNow, out bool vrOverUI);
            if (pointerValid && vrOverUI)
            {
                // ray on the menu panel: never build through buttons
                if (!press) { floorDragging = false; gestureActive = false; gestureIsPan = false; }
                if (!hasPendingFurn) HideGhost();
                if (!hasPendingStair) HideStairGhost();
                HideRoofGhost();
                return;
            }
        }

        var ts = vrPointer ? null : Touchscreen.current;
        UnityEngine.InputSystem.Controls.TouchControl activeTouch = null;
        int activeTouches = 0;
        if (ts != null)
            foreach (var t in ts.touches)
                if (t.press.isPressed || t.press.wasReleasedThisFrame)
                {
                    activeTouches++;
                    if (activeTouch == null) activeTouch = t;
                }
        if (activeTouches >= 2)
        {
            // two fingers drive the camera
            floorDragging = false;
            gestureActive = false; gestureIsPan = false;
            if (!hasPendingFurn) HideGhost();
            if (!hasPendingStair) HideStairGhost();
            HideRoofGhost();
            return;
        }
        if (walking && activeTouch != null)
        {
            // Walk mode on touch: drags belong to the joystick/look zones, but a
            // quick tap on the look side becomes one build action (press + release
            // synthesized in the same frame, so every tool fires exactly once).
            Vector2 tpos = activeTouch.position.ReadValue();
            if (activeTouch.press.wasPressedThisFrame)
            {
                walkTapStart = tpos;
                walkTapTime = Time.unscaledTime;
                walkTapValid = tpos.x >= Screen.width * 0.4f;
            }
            if ((tpos - walkTapStart).magnitude > 30f) walkTapValid = false;
            if (activeTouch.press.wasReleasedThisFrame && walkTapValid && Time.unscaledTime - walkTapTime < 0.3f)
            {
                pointerValid = true;
                pointerPos = tpos;
                press = true;
                pressedNow = true;
                releasedNow = true;
                uiPointerId = activeTouch.touchId.ReadValue();
            }
            else
            {
                floorDragging = false;
                HideGhost(); HideStairGhost(); HideRoofGhost();
                return;
            }
        }
        else if (activeTouch != null)
        {
            pointerValid = true;
            pointerPos = activeTouch.position.ReadValue();
            press = activeTouch.press.isPressed;
            pressedNow = activeTouch.press.wasPressedThisFrame;
            releasedNow = activeTouch.press.wasReleasedThisFrame;
            uiPointerId = activeTouch.touchId.ReadValue();
        }
        else if (!vrPointer && Mouse.current != null)
        {
            var m = Mouse.current;
            pointerValid = true;
            pointerPos = m.position.ReadValue();
            press = m.leftButton.isPressed;
            pressedNow = m.leftButton.wasPressedThisFrame;
            releasedNow = m.leftButton.wasReleasedThisFrame;
            cancelNow = m.rightButton.wasPressedThisFrame;
        }
        if (!pointerValid)
        {
            gestureActive = false; gestureIsPan = false;
            if (!hasPendingFurn) HideGhost();
            if (!hasPendingStair) HideStairGhost();
            HideRoofGhost();
            return;
        }

        // pointer over UI: never build through buttons
        if (!vrPointer && EventSystem.current != null && EventSystem.current.IsPointerOverGameObject(uiPointerId))
        {
            if (!press) { floorDragging = false; gestureActive = false; gestureIsPan = false; }
            if (!hasPendingFurn) HideGhost();
            if (!hasPendingStair) HideStairGhost();
            HideRoofGhost();
            return;
        }

        // --- tap vs pan: a short press is a tap (build action on release); once the
        // pointer travels far enough it becomes a one-finger camera pan (except the
        // Floor tool, which keeps its rectangle drag) ---
        bool tapNow = false;
        if (pressedNow)
        {
            gestureActive = true;
            gestureIsPan = false;
            gestureStartPos = pointerPos;
            lastPointerPos = pointerPos;
        }
        if (gestureActive && press && !vrPointer) // VR pans with the stick, so a trigger press is always a tap
        {
            Vector2 frameDelta = pointerPos - lastPointerPos;
            lastPointerPos = pointerPos;
            if ((tool != Tool.Floor || overviewMode) && !gestureIsPan
                && Vector2.Distance(pointerPos, gestureStartPos) > Screen.height * 0.02f)
                gestureIsPan = true;
            if (gestureIsPan && camController != null && (walk == null || !walk.Walking))
                camController.PanByScreenDelta(frameDelta);
        }
        if (releasedNow && gestureActive)
        {
            tapNow = !gestureIsPan;
            gestureActive = false;
            gestureIsPan = false;
        }

        // View mode: free look — one-finger pan above still works, but every
        // build/erase interaction is suppressed. A tap inspects a piece instead.
        if (overviewMode)
        {
            floorDragging = false;
            if (!hasPendingStair) HideStairGhost();
            HideRoofGhost();
            if (tapNow)
            {
                inspected = PickPiece(vrPointer ? vrRay : cam.ScreenPointToRay(pointerPos));
                InspectTaps++;
            }
            if (Inspected != null) OutlineInspected();
            else if (!hasPendingFurn) HideGhost();
            return;
        }

        if (tool != Tool.Floor || cancelNow) floorDragging = false;
        if (tool != Tool.Erase) eraseLock = EraseKind.None;
        if (tool != Tool.Furniture) { hasPendingFurn = false; ClearFurnitureEdit(); }
        if (tool != Tool.Stair) { hasPendingStair = false; HideStairGhost(); }
        if (tool != Tool.Roof && tool != Tool.FlatRoof && tool != Tool.GableRoof) HideRoofGhost();

        float planeY = grid.transform.position.y + grid.LevelBaseY(currentLevel);
        var plane = new Plane(Vector3.up, new Vector3(0f, planeY, 0f));
        var ray = vrPointer ? vrRay : cam.ScreenPointToRay(pointerPos);

        // Geometry-first picking: aim at what you see (walls, furniture, stairs,
        // roofs are tall — the flat build plane alone would force aiming at their
        // base, unusable in first-person). Fall back to the plane over empty ground.
        Vector3 p = default;
        bool gotPoint = false;
        float bestDist = float.MaxValue;
        float lvBase = grid.LevelBaseY(currentLevel);
        foreach (var h in Physics.RaycastAll(ray, 200f))
        {
            if (h.collider is CharacterController) continue; // the walker itself
            float ly = h.point.y - grid.transform.position.y;
            if (ly < lvBase - 0.1f || ly > lvBase + grid.wallHeight + 0.2f) continue; // other levels
            if (h.distance < bestDist)
            {
                bestDist = h.distance;
                p = h.point;
                gotPoint = true;
            }
        }
        if (!gotPoint)
        {
            if (!plane.Raycast(ray, out float enter))
            {
                if (!press) floorDragging = false;
                HideGhost();
                return;
            }
            p = ray.GetPoint(enter);
        }

        // a tap / drag-release may change the building: snapshot it for Undo
        bool finishTap = tool == Tool.Furniture && (pickEdit == FurnitureEdit.Amber || pickEdit == FurnitureEdit.Teal);
        bool undoable = tapNow || releasedNow;
        if (undoable) BeginUndoable();

        switch (tool)
        {
            case Tool.Wall:
            {
                if (grid.TryGetEdgeAt(p, out int x, out int z, out int dir, out _))
                {
                    // Tap-only. Like the floor tool: with a style selected, tapping
                    // an existing wall repaints it instead of being blocked.
                    string ruleErr = grid.WallRuleError(x, z, dir, currentLevel);
                    bool canPlace = ruleErr == null && grid.CanPlaceWall(x, z, dir, currentLevel);
                    bool canPaint = !string.IsNullOrEmpty(selectedWallStyle) && grid.HasWall(x, z, dir, currentLevel);
                    bool ok = canPlace || canPaint;
                    Vector3 wc = grid.WallCenterWorld(x, z, dir, currentLevel);
                    ShowGhost(wc, grid.WallScaleFor(dir) * 1.02f, ok);
                    if (tapNow)
                    {
                        if (canPlace)
                        {
                            string money = BudgetError(grid.wallPrice, "a wall", GridSystem.BillForWall(WallOpening.None));
                            if (money != null) Reject(money, wc);
                            else FeedbackFX.I.Placed(grid.PlaceWall(x, z, dir, currentLevel, WallOpening.None, selectedWallStyle),
                                FeedbackFX.Piece.Wall);
                        }
                        else if (canPaint)
                        {
                            grid.SetWallStyle(x, z, dir, currentLevel, selectedWallStyle);
                            FeedbackFX.I.Restyled(wc, grid.cellSize);
                        }
                        else Reject(ruleErr, wc);
                    }
                }
                else
                {
                    HideGhost();
                    if (tapNow) Reject(GridSystem.OutsidePlot, p);
                }
                break;
            }
            case Tool.Floor:
            {
                grid.CellAtUnclamped(p, out int rawX, out int rawZ);
                int cx = Mathf.Clamp(rawX, 0, grid.width - 1);
                int cz = Mathf.Clamp(rawZ, 0, grid.height - 1);
                bool inPlot = rawX == cx && rawZ == cz;

                if (!floorDragging && pressedNow && inPlot)
                {
                    floorDragging = true;
                    dragStart = new Vector2Int(cx, cz);
                }
                else if (!floorDragging && pressedNow && !inPlot)
                    Reject(GridSystem.OutsidePlot, p);

                if (floorDragging)
                {
                    // Rectangle drag: anchor at press, live N x M preview, commit on release.
                    int x0 = Mathf.Min(dragStart.x, cx), x1 = Mathf.Max(dragStart.x, cx);
                    int z0 = Mathf.Min(dragStart.y, cz), z1 = Mathf.Max(dragStart.y, cz);
                    dragRect = new RectInt(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
                    Vector3 center = (grid.FloorCenterWorld(x0, z0, currentLevel) + grid.FloorCenterWorld(x1, z1, currentLevel)) * 0.5f;
                    Vector3 scale = new Vector3(dragRect.width * grid.cellSize, 0.12f, dragRect.height * grid.cellSize);
                    ShowGhost(center, scale * 1.01f, true);

                    if (releasedNow)
                    {
                        // Sort the rectangle into tiles to lay, tiles to repaint, and
                        // tiles a rule refuses (stairwell, no stair access...)
                        var toLay = new System.Collections.Generic.List<Vector2Int>();
                        bool repainted = false;
                        string firstErr = null;
                        for (int x = x0; x <= x1; x++)
                            for (int z = z0; z <= z1; z++)
                            {
                                if (!grid.HasFloor(x, z, currentLevel))
                                {
                                    string err = grid.FloorRuleError(x, z, currentLevel);
                                    if (err == null) toLay.Add(new Vector2Int(x, z));
                                    else if (firstErr == null) firstErr = err;
                                }
                                else if (!string.IsNullOrEmpty(selectedFloorStyle))
                                {
                                    grid.SetFloorStyle(x, z, currentLevel, selectedFloorStyle);
                                    repainted = true;
                                }
                            }

                        string money = BudgetError(toLay.Count * grid.floorPrice,
                            toLay.Count == 1 ? "a floor tile" : toLay.Count + " floor tiles",
                            GridSystem.BillForFloor() * toLay.Count);
                        if (money != null) { Reject(money, center); toLay.Clear(); }
                        foreach (var c in toLay)
                        {
                            // tiles ripple down outward from where the drag started
                            int ring = Mathf.Abs(c.x - dragStart.x) + Mathf.Abs(c.y - dragStart.y);
                            FeedbackFX.I.Placed(grid.PlaceFloor(c.x, c.y, currentLevel, selectedFloorStyle),
                                FeedbackFX.Piece.Floor, Mathf.Min(ring * 0.025f, 0.4f));
                        }
                        if (repainted) FeedbackFX.I.Restyled(center, Mathf.Max(dragRect.width, dragRect.height) * grid.cellSize);
                        if (firstErr != null && money == null)
                        {
                            // nothing laid at all = a refused action; partly laid = just explain the gaps
                            if (toLay.Count == 0 && !repainted) Reject(firstErr, center);
                            else ShowToast(firstErr);
                        }
                        floorDragging = false;
                    }
                }
                else if (inPlot)
                {
                    bool ok = grid.FloorRuleError(cx, cz, currentLevel) == null
                        || (!string.IsNullOrEmpty(selectedFloorStyle) && grid.HasFloor(cx, cz, currentLevel));
                    ShowGhost(grid.FloorCenterWorld(cx, cz, currentLevel), grid.FloorScale() * 1.02f, ok);
                }
                else HideGhost();
                break;
            }
            case Tool.Door:
            case Tool.Window:
            case Tool.Shoji:
            case Tool.ArchedDoor:
            case Tool.Tokonoma:
            {
                // Click semantics (no drag paint): solid wall -> add opening,
                // same opening -> revert to solid wall, other opening -> swap.
                if (grid.TryGetEdgeAt(p, out int x, out int z, out int dir, out _))
                {
                    var opening = OpeningOf(tool);
                    string ruleErr = grid.OpeningRuleError(x, z, dir, currentLevel, opening);
                    Vector3 wc = grid.WallCenterWorld(x, z, dir, currentLevel);
                    ShowGhost(wc, grid.WallScaleFor(dir) * 1.03f, ruleErr == null);
                    if (tapNow)
                    {
                        if (ruleErr != null) Reject(ruleErr, wc);
                        else
                        {
                            selectedOpeningStyle.TryGetValue(opening, out string style);
                            grid.TryGetWall(x, z, dir, currentLevel, out var wall);
                            // mirror ToggleOpening: same kind toggles back to solid (refund),
                            // except a restyle of the same kind
                            bool restyleOnly = wall.opening == opening && !string.IsNullOrEmpty(style) && wall.styleName != style;
                            var after = restyleOnly ? opening : (wall.opening == opening ? WallOpening.None : opening);
                            string money = BudgetError(OpeningPrice(after) - OpeningPrice(wall.opening),
                                (GridSystem.OpeningLabel(opening).StartsWith("a") ? "an " : "a ") + GridSystem.OpeningLabel(opening),
                                GridSystem.BillForWall(after) - GridSystem.BillForWall(wall.opening));
                            if (money != null) Reject(money, wc);
                            else
                            {
                                grid.ToggleOpening(x, z, dir, opening, currentLevel, style);
                                var kind = FxPieceFor(opening);
                                if (restyleOnly) FeedbackFX.I.Restyled(wc, grid.cellSize);
                                else FeedbackFX.I.Thunk(wc, kind, grid.cellSize);
                            }
                        }
                    }
                }
                else
                {
                    HideGhost();
                    if (tapNow) Reject(GridSystem.OutsidePlot, p);
                }
                break;
            }
            case Tool.HalfWall:
            case Tool.Railing:
            case Tool.Fence:
            case Tool.LowWall:
            case Tool.FenceGate:
            {
                // Same tap flow as walls: empty edge -> build, same kind + style -> repaint.
                var kind = EdgeKindOf(tool).Value;
                if (grid.TryGetEdgeAt(p, out int x, out int z, out int dir, out _))
                {
                    selectedEdgeStyle.TryGetValue(kind, out string style);
                    string ruleErr = grid.EdgeRuleError(kind, x, z, dir, currentLevel);
                    bool canPlace = ruleErr == null && grid.CanPlaceEdge(x, z, dir, currentLevel);
                    bool canPaint = !string.IsNullOrEmpty(style)
                        && grid.TryGetEdgePiece(x, z, dir, currentLevel, out var existing) && existing.kind == kind;
                    Vector3 ec = grid.EdgeCenterWorld(kind, x, z, dir, currentLevel);
                    ShowGhost(ec, grid.EdgeScaleFor(kind, dir) * 1.02f, canPlace || canPaint);
                    if (tapNow)
                    {
                        if (canPlace)
                        {
                            string money = BudgetError(grid.EdgePrice(kind), "a " + GridSystem.EdgeLabel(kind), GridSystem.BillForEdge(kind));
                            if (money != null) Reject(money, ec);
                            else FeedbackFX.I.Placed(grid.PlaceEdge(kind, x, z, dir, currentLevel, style), FeedbackFX.Piece.LowEdge);
                        }
                        else if (canPaint)
                        {
                            grid.SetEdgeStyle(x, z, dir, currentLevel, style);
                            FeedbackFX.I.Restyled(ec, grid.cellSize);
                        }
                        else Reject(ruleErr, ec);
                    }
                }
                else
                {
                    HideGhost();
                    if (tapNow) Reject(GridSystem.OutsidePlot, p);
                }
                break;
            }
            case Tool.Pillar:
            {
                // Grid points (cell corners), tap to build / repaint.
                if (grid.TryGetVertexAt(p, out int vx, out int vz, out _))
                {
                    string ruleErr = grid.PillarRuleError(vx, vz, currentLevel);
                    bool canPlace = ruleErr == null;
                    bool canPaint = !string.IsNullOrEmpty(selectedPillarStyle) && grid.HasPillar(vx, vz, currentLevel);
                    Vector3 pc = grid.PillarCenterWorld(vx, vz, currentLevel);
                    ShowGhost(pc, grid.PillarGhostScale() * 1.05f, canPlace || canPaint);
                    if (tapNow)
                    {
                        if (canPlace)
                        {
                            string money = BudgetError(grid.pillarPrice, "a pillar", GridSystem.BillForPillar());
                            if (money != null) Reject(money, pc);
                            else FeedbackFX.I.Placed(grid.PlacePillar(vx, vz, currentLevel, selectedPillarStyle), FeedbackFX.Piece.Pillar);
                        }
                        else if (canPaint)
                        {
                            grid.SetPillarStyle(vx, vz, currentLevel, selectedPillarStyle);
                            FeedbackFX.I.Restyled(pc, 0.6f);
                        }
                        else Reject(ruleErr, pc);
                    }
                }
                else
                {
                    HideGhost();
                    if (tapNow) Reject(GridSystem.OutsidePlot, p);
                }
                break;
            }
            case Tool.Balcony:
            {
                // One cell per tap on an upper storey; needs a pillar below a corner.
                if (grid.TryGetCellAt(p, out int bx, out int bz))
                {
                    string ruleErr = grid.BalconyRuleError(bx, bz, currentLevel);
                    bool canPlace = ruleErr == null;
                    bool canPaint = !string.IsNullOrEmpty(selectedBalconyStyle) && grid.HasBalcony(bx, bz, currentLevel);
                    Vector3 bc = grid.BalconyCenterWorld(bx, bz, currentLevel);
                    ShowGhost(bc, grid.BalconyScale() * 1.02f, canPlace || canPaint);
                    if (tapNow)
                    {
                        if (canPlace)
                        {
                            string money = BudgetError(grid.balconyPrice, "a balcony tile", GridSystem.BillForBalcony());
                            if (money != null) Reject(money, bc);
                            else FeedbackFX.I.Placed(grid.PlaceBalcony(bx, bz, currentLevel, selectedBalconyStyle), FeedbackFX.Piece.Balcony);
                        }
                        else if (canPaint)
                        {
                            grid.SetBalconyStyle(bx, bz, currentLevel, selectedBalconyStyle);
                            FeedbackFX.I.Restyled(bc, grid.cellSize);
                        }
                        else Reject(ruleErr, bc);
                    }
                }
                else
                {
                    HideGhost();
                    if (tapNow) Reject(GridSystem.OutsidePlot, p);
                }
                break;
            }
            case Tool.Skylight:
            case Tool.Chimney:
            {
                // One roof cell per tap; work on the roof's level (Level Up from the top storey).
                var kind = FixtureKindOf(tool).Value;
                if (grid.TryGetCellAt(p, out int rx, out int rz))
                {
                    selectedFixtureStyle.TryGetValue(kind, out string style);
                    string ruleErr = grid.FixtureRuleError(kind, rx, rz, currentLevel);
                    bool canPlace = ruleErr == null;
                    bool canPaint = !string.IsNullOrEmpty(style)
                        && grid.TryGetFixture(rx, rz, currentLevel, out var existing) && existing.kind == kind;
                    grid.FixtureGhostPose(kind, rx, rz, currentLevel, out Vector3 rc, out Quaternion rrot, out Vector3 rsize);
                    ShowGhost(rc, rsize * 1.05f, canPlace || canPaint, rrot); // lies in the slope like the real one
                    if (tapNow)
                    {
                        if (canPlace)
                        {
                            string money = BudgetError(grid.FixturePrice(kind), "a " + GridSystem.FixtureLabel(kind),
                                GridSystem.BillForFixture(kind));
                            if (money != null) Reject(money, rc);
                            else FeedbackFX.I.Placed(grid.PlaceFixture(kind, rx, rz, currentLevel, style), FeedbackFX.Piece.Roof);
                        }
                        else if (canPaint)
                        {
                            grid.SetFixtureStyle(rx, rz, currentLevel, style);
                            FeedbackFX.I.Restyled(rc, 0.8f);
                        }
                        else Reject(ruleErr, rc);
                    }
                }
                else
                {
                    HideGhost();
                    if (tapNow) Reject(GridSystem.OutsidePlot, p);
                }
                break;
            }
            case Tool.Engawa:
            case Tool.SplitLevel:
            {
                // One cell per tap, like balconies: build, repaint with a style, or explain.
                var kind = PlatformKindOf(tool).Value;
                if (grid.TryGetCellAt(p, out int qx, out int qz))
                {
                    selectedPlatformStyle.TryGetValue(kind, out string style);
                    string ruleErr = grid.PlatformRuleError(kind, qx, qz, currentLevel);
                    bool canPlace = ruleErr == null;
                    bool canPaint = !string.IsNullOrEmpty(style)
                        && grid.TryGetPlatform(qx, qz, currentLevel, out var existing) && existing.kind == kind;
                    Vector3 qc = grid.PlatformCenterWorld(kind, qx, qz, currentLevel);
                    ShowGhost(qc, grid.PlatformGhostScale(kind) * 1.02f, canPlace || canPaint);
                    if (tapNow)
                    {
                        if (canPlace)
                        {
                            string label = GridSystem.PlatformLabel(kind);
                            string money = BudgetError(grid.PlatformPrice(kind), (label.StartsWith("e") ? "an " : "a ") + label,
                                GridSystem.BillForPlatform(kind));
                            if (money != null) Reject(money, qc);
                            else FeedbackFX.I.Placed(grid.PlacePlatform(kind, qx, qz, currentLevel, style), FeedbackFX.Piece.Balcony);
                        }
                        else if (canPaint)
                        {
                            grid.SetPlatformStyle(qx, qz, currentLevel, style);
                            FeedbackFX.I.Restyled(qc, grid.cellSize);
                        }
                        else Reject(ruleErr, qc);
                    }
                }
                else
                {
                    HideGhost();
                    if (tapNow) Reject(GridSystem.OutsidePlot, p);
                }
                break;
            }
            case Tool.Stair:
            {
                // Confirm flow: a tap parks the stair ghost; Confirm builds it.
                HideGhost();
                if (tapNow && grid.TryGetCellAt(p, out int px, out int pz))
                {
                    pendingStairCell = new Vector2Int(px, pz);
                    hasPendingStair = true;
                }
                if (hasPendingStair) RefreshPendingGhost();
                else if (grid.TryGetCellAt(p, out int x, out int z))
                {
                    bool ok = grid.StairRuleError(x, z, stairRot, currentLevel) == null;
                    ShowStairGhost(grid.StairCenterWorld(x, z, stairRot, currentLevel), GridSystem.StairYaw(stairRot), ok);
                }
                else HideStairGhost();
                break;
            }
            case Tool.Roof:
            case Tool.FlatRoof:
            case Tool.GableRoof:
            {
                // One-click auto roof: the footprint is detected from the storey-below
                // walls; the ghost is a flat green plane over it.
                HideGhost();
                var cells = grid.ComputeRoofableCells(currentLevel);
                if (cells.Count == 0)
                {
                    HideRoofGhost();
                    if (tapNow) Reject(grid.RoofRuleError(currentLevel), p);
                    break;
                }

                int hash = 17;
                foreach (var fc in cells) hash = hash * 31 + fc.x * 53 + fc.y;
                if (roofGhost == null || hash != roofFootprintHash || currentLevel != roofFootprintLevel)
                {
                    roofFootprintHash = hash;
                    roofFootprintLevel = currentLevel;
                    if (roofGhost == null) roofGhost = new GameObject("RoofGhost").transform;
                    for (int i = roofGhost.childCount - 1; i >= 0; i--) Destroy(roofGhost.GetChild(i).gameObject);
                    grid.BuildFootprintPlane(roofGhost, cells, ghostOkMat);
                }
                // the roofable-cell preview only ever shows valid area, so it's always green
                foreach (var r in roofGhost.GetComponentsInChildren<MeshRenderer>())
                    r.sharedMaterial = ghostOkMat;
                roofGhost.gameObject.SetActive(true);
                roofGhost.position = grid.transform.position + new Vector3(0f, grid.LevelBaseY(currentLevel) + 0.05f, 0f);

                if (tapNow)
                {
                    string money = BudgetError(grid.RoofCostDelta(currentLevel), "this roof", grid.RoofBillDelta(currentLevel, RoofShapeOf(tool)));
                    if (money != null) Reject(money, p);
                    else
                    {
                        // re-tapping a roofed level with another shape swaps the shape
                        var roof = grid.PlaceAutoRoof(currentLevel, RoofShapeOf(tool));
                        if (roof != null) FeedbackFX.I.Placed(roof, FeedbackFX.Piece.Roof);
                        else Reject(grid.RoofRuleError(currentLevel), p);
                    }
                }
                break;
            }
            case Tool.Furniture:
                UpdateFurniturePointer(p, tapNow);
                break;
            case Tool.Erase:
            {
                if (pressedNow) eraseLock = EraseKind.None; // fresh gesture, fresh lock

                bool onEdge = grid.TryGetEdgeAt(p, out int ex, out int ez, out int edir, out float edist);
                if (Allow(EraseKind.Edge) && onEdge && edist < grid.cellSize * 0.3f
                    && grid.TryGetEdgePiece(ex, ez, edir, currentLevel, out var lowEdge))
                {
                    Vector3 lc = grid.EdgeCenterWorld(lowEdge.kind, ex, ez, edir, currentLevel);
                    ShowGhost(lc, grid.EdgeScaleFor(lowEdge.kind, edir) * 1.05f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(lc, grid.cellSize);
                        grid.RemoveEdge(ex, ez, edir, currentLevel);
                        eraseLock = EraseKind.Edge;
                    }
                }
                else if (Allow(EraseKind.Wall) && onEdge && edist < grid.cellSize * 0.3f && grid.HasWall(ex, ez, edir, currentLevel))
                {
                    ShowGhost(grid.WallCenterWorld(ex, ez, edir, currentLevel), grid.WallScaleFor(edir) * 1.05f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(grid.WallCenterWorld(ex, ez, edir, currentLevel), grid.cellSize);
                        grid.RemoveWall(ex, ez, edir, currentLevel);
                        eraseLock = EraseKind.Wall;
                    }
                }
                else if (Allow(EraseKind.Pillar) && grid.TryGetVertexAt(p, out int pvx, out int pvz, out float pvd)
                         && pvd < grid.cellSize * 0.25f && grid.HasPillar(pvx, pvz, currentLevel))
                {
                    Vector3 pc = grid.PillarCenterWorld(pvx, pvz, currentLevel);
                    ShowGhost(pc, grid.PillarGhostScale() * 1.1f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(pc, 0.8f);
                        grid.RemovePillar(pvx, pvz, currentLevel);
                        eraseLock = EraseKind.Pillar;
                    }
                }
                else if (Allow(EraseKind.Stair) && grid.TryGetCellAt(p, out int sx, out int sz) && grid.TryGetStair(sx, sz, currentLevel, out var sp))
                {
                    bool alongX = (sp.rot & 1) == 0;
                    Vector3 c = grid.StairCenterWorld(sp.x, sp.z, sp.rot, sp.level);
                    Vector3 sc = alongX
                        ? new Vector3(2f * grid.cellSize, 1.3f, grid.cellSize)
                        : new Vector3(grid.cellSize, 1.3f, 2f * grid.cellSize);
                    ShowGhost(c + Vector3.up * 0.65f, sc * 1.03f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(c + Vector3.up * 0.3f, 2f * grid.cellSize);
                        grid.RemoveStairAt(sx, sz, currentLevel);
                        eraseLock = EraseKind.Stair;
                    }
                }
                else if (Allow(EraseKind.Furniture) && grid.TryGetFurnitureAt(p, currentLevel, out var fu))
                {
                    var fit = grid.FindItem(fu.itemName);
                    if (fit != null)
                    {
                        var fd2 = GridSystem.FurnFootprint(fit, fu.rot);
                        float ss = grid.SubCell;
                        Vector3 fc = grid.transform.TransformPoint(new Vector3(
                            fu.sx * ss + fd2.x * 0.5f,
                            grid.LevelBaseY(currentLevel) + 0.12f + fit.size.y * 0.5f,
                            fu.sz * ss + fd2.y * 0.5f));
                        ShowGhost(fc, new Vector3(fd2.x, fit.size.y, fd2.y) * 1.05f, false);
                    }
                    if (tapNow) { StudioFeedback.Play(fu.transform.position, StudioCue.Remove); grid.RemoveFurniture(fu); eraseLock = EraseKind.Furniture; }
                }
                else if (Allow(EraseKind.Fixture) && grid.TryGetCellAt(p, out int fxx, out int fxz)
                         && grid.TryGetFixture(fxx, fxz, currentLevel, out var fixture))
                {
                    // before roofs: erasing a skylight must not take the whole roof with it
                    grid.FixtureGhostPose(fixture.kind, fxx, fxz, currentLevel, out Vector3 fc, out Quaternion frot, out Vector3 fsize);
                    ShowGhost(fc, fsize * 1.1f, false, frot);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(fc, 0.8f);
                        grid.RemoveFixture(fxx, fxz, currentLevel);
                        eraseLock = EraseKind.Fixture;
                    }
                }
                else if (Allow(EraseKind.Roof) && grid.TryGetCellAt(p, out int rx, out int rz) && grid.HasRoofAt(rx, rz, currentLevel))
                {
                    ShowGhost(grid.FloorCenterWorld(rx, rz, currentLevel) + Vector3.up * 0.5f,
                        new Vector3(grid.cellSize, 1.2f, grid.cellSize) * 1.03f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(grid.FloorCenterWorld(rx, rz, currentLevel) + Vector3.up * 0.5f, 2f * grid.cellSize);
                        grid.RemoveRoofAt(rx, rz, currentLevel);
                        eraseLock = EraseKind.Roof;
                    }
                }
                else if (Allow(EraseKind.Platform) && grid.TryGetCellAt(p, out int qx, out int qz)
                         && grid.TryGetPlatform(qx, qz, currentLevel, out var plat))
                {
                    // checked before floors: a split level sits on top of its floor tile
                    Vector3 qc = grid.PlatformCenterWorld(plat.kind, qx, qz, currentLevel);
                    ShowGhost(qc, grid.PlatformGhostScale(plat.kind) * 1.05f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(qc, grid.cellSize);
                        grid.RemovePlatform(qx, qz, currentLevel);
                        eraseLock = EraseKind.Platform;
                    }
                }
                else if (Allow(EraseKind.Balcony) && grid.TryGetCellAt(p, out int bx, out int bz) && grid.HasBalcony(bx, bz, currentLevel))
                {
                    Vector3 bc = grid.BalconyCenterWorld(bx, bz, currentLevel);
                    ShowGhost(bc, grid.BalconyScale() * 1.05f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(bc, grid.cellSize);
                        grid.RemoveBalcony(bx, bz, currentLevel);
                        eraseLock = EraseKind.Balcony;
                    }
                }
                else if (Allow(EraseKind.Floor) && grid.TryGetCellAt(p, out int cx, out int cz) && grid.HasFloor(cx, cz, currentLevel))
                {
                    ShowGhost(grid.FloorCenterWorld(cx, cz, currentLevel), grid.FloorScale() * 1.05f, false);
                    if (tapNow)
                    {
                        FeedbackFX.I.Deleted(grid.FloorCenterWorld(cx, cz, currentLevel), grid.cellSize);
                        grid.RemoveFloor(cx, cz, currentLevel);
                        eraseLock = EraseKind.Floor;
                    }
                }
                else HideGhost();
                break;
            }
        }
        if (undoable) EndUndoable(finishTap ? "Changed furniture finish" : null);
    }

    // ---- Undo (TDD 1g): whole-building snapshots -------------------------------
    // Each action that changes the building pushes the state from just before it,
    // serialized with the save format, so every piece kind is covered for free.

    const int UndoLimit = 50;

    /// <summary>One history step: the building just before it, and what it did.</summary>
    struct UndoEntry { public string before; public string label; public float time; }

    readonly System.Collections.Generic.List<UndoEntry> undoStack = new System.Collections.Generic.List<UndoEntry>();
    string undoCandidate;
    int[] countsBefore;

    public int UndoCount => undoStack.Count;
    /// <summary>Label of step i (0 = oldest).</summary>
    public string UndoLabel(int i) => undoStack[i].label;
    /// <summary>Seconds since step i happened.</summary>
    public float UndoAge(int i) => Time.unscaledTime - undoStack[i].time;

    void BeginUndoable()
    {
        if (grid == null) return;
        undoCandidate = BuildingSerializer.ToJson(grid);
        countsBefore = PieceCounts();
    }

    /// <summary>Keep the snapshot only if the action really changed something.
    /// The label is worked out from what changed unless one is given.</summary>
    void EndUndoable(string label = null)
    {
        if (undoCandidate == null || grid == null) return;
        if (BuildingSerializer.ToJson(grid) != undoCandidate)
        {
            undoStack.Add(new UndoEntry
            {
                before = undoCandidate,
                label = label ?? DescribeChange(countsBefore, PieceCounts()),
                time = Time.unscaledTime,
            });
            if (undoStack.Count > UndoLimit) undoStack.RemoveAt(0);
        }
        undoCandidate = null;
    }

    public void ClearUndo()
    {
        undoStack.Clear();
        undoCandidate = null;
    }

    // walls, floor tiles, staircases, pillars, balcony tiles, roofs, furniture, then one slot per EdgeKind
    static readonly string[] CountNames = BuildCountNames();

    static string[] BuildCountNames()
    {
        var names = new System.Collections.Generic.List<string>
            { "wall", "floor tile", "staircase", "pillar", "balcony tile", "roof", "furniture piece" };
        foreach (EdgeKind k in System.Enum.GetValues(typeof(EdgeKind))) names.Add(GridSystem.EdgeLabel(k));
        foreach (PlatformKind k in System.Enum.GetValues(typeof(PlatformKind))) names.Add(GridSystem.PlatformLabel(k));
        foreach (RoofFixtureKind k in System.Enum.GetValues(typeof(RoofFixtureKind))) names.Add(GridSystem.FixtureLabel(k));
        return names.ToArray();
    }

    const int EdgeCountBase = 7;
    static readonly int PlatformCountBase = EdgeCountBase + System.Enum.GetValues(typeof(EdgeKind)).Length;
    static readonly int FixtureCountBase = PlatformCountBase + System.Enum.GetValues(typeof(PlatformKind)).Length;

    int[] PieceCounts()
    {
        var c = new int[CountNames.Length];
        c[0] = grid.WallCount; c[1] = grid.FloorCount; c[2] = grid.StairCount;
        c[3] = grid.PillarCount; c[4] = grid.BalconyCount; c[5] = grid.RoofCount;
        foreach (var _ in grid.EnumerateFurniture()) c[6]++;
        foreach (var e in grid.EnumerateEdges()) c[EdgeCountBase + (int)e.kind]++;
        foreach (var pf in grid.EnumeratePlatforms()) c[PlatformCountBase + (int)pf.kind]++;
        foreach (var fx in grid.EnumerateFixtures()) c[FixtureCountBase + (int)fx.kind]++;
        return c;
    }

    /// <summary>"+6 floor tiles", "−1 pillar, +1 wall", or for a change that adds and
    /// removes nothing, what the active tool edited ("Changed door", "Restyled wall").</summary>
    string DescribeChange(int[] before, int[] after)
    {
        var parts = new System.Collections.Generic.List<string>();
        for (int i = 0; i < CountNames.Length; i++)
        {
            int d = after[i] - before[i];
            if (d == 0) continue;
            string name = CountNames[i] + (Mathf.Abs(d) == 1 ? "" : (CountNames[i].EndsWith("s") ? "es" : "s"));
            parts.Add((d > 0 ? "+" : "−") + Mathf.Abs(d) + " " + name);
        }
        if (parts.Count > 0) return string.Join(", ", parts);
        switch (tool)
        {
            case Tool.Door: case Tool.Window: case Tool.Shoji: case Tool.ArchedDoor: case Tool.Tokonoma:
                return "Changed " + GridSystem.OpeningLabel(OpeningOf(tool));
            case Tool.Roof: case Tool.FlatRoof: case Tool.GableRoof: return "Changed roof shape";
            default:
                var ek = EdgeKindOf(tool);
                return "Restyled " + (ek.HasValue ? GridSystem.EdgeLabel(ek.Value) : tool.ToString().ToLowerInvariant());
        }
    }

    /// <summary>Step the building back to before the last change.</summary>
    public void Undo() => UndoTo(undoStack.Count - 1);

    /// <summary>Go back to just before step <paramref name="index"/> (0 = oldest),
    /// undoing it and every step after it in one go.</summary>
    public void UndoTo(int index)
    {
        if (grid == null || !SessionStarted) return;
        if (undoStack.Count == 0 || index < 0 || index >= undoStack.Count)
        {
            Reject("Nothing to undo yet.", FeedbackPos());
            return;
        }
        ClearLayoutInteraction();
        int steps = undoStack.Count - index;
        string json = undoStack[index].before;
        undoStack.RemoveRange(index, steps);
        BuildingSerializer.Apply(grid, JsonUtility.FromJson<BuildingData>(json));
        ApplyLevel(true);
        inspected = null;
        FeedbackFX.I.Undone(FeedbackPos());
        string undid = steps == 1 ? "Undone." : "Undid " + steps + " steps.";
        ShowToast(undoStack.Count == 0 ? undid + " Nothing left to undo."
                                       : undid + " " + undoStack.Count + " more step" + (undoStack.Count == 1 ? "" : "s") + " in history.");
    }

    void ShowGhost(Vector3 worldPos, Vector3 scale, bool ok) => ShowGhost(worldPos, scale, ok, Quaternion.identity);

    /// <summary>Ghost box with an orientation (e.g. a skylight lying in the roof slope);
    /// every other caller gets an axis-aligned box.</summary>
    void ShowGhost(Vector3 worldPos, Vector3 scale, bool ok, Quaternion rotation)
    {
        ghost.gameObject.SetActive(true);
        ghost.SetPositionAndRotation(worldPos, rotation);
        ghost.localScale = scale;
        ghostRenderer.sharedMaterial = ok ? ghostOkMat : ghostBadMat;
    }

    void UpdateFurniturePointer(Vector3 p, bool tapNow)
    {
        if (pickEdit != FurnitureEdit.None)
        {
            HideGhost();
            if (tapNow) PickFurnitureForEdit(p);
            return;
        }
        // Confirm flow: a tap parks the ghost; Confirm places it, Cancel exits.
        if (selectedFurniture == null) { HideGhost(); return; }
        if (tapNow)
        {
            var fpt = GridSystem.FurnFootprint(selectedFurniture, furnRot);
            Vector3 lp = grid.transform.InverseTransformPoint(p);
            float s = grid.SubCell;
            int sx = Mathf.RoundToInt((lp.x - fpt.x * 0.5f) / s);
            int sz = Mathf.RoundToInt((lp.z - fpt.y * 0.5f) / s);
            grid.SnapFurnitureToWall(selectedFurniture, ref sx, ref sz, furnRot, currentLevel);
            pendingSx = sx; pendingSz = sz;
            hasPendingFurn = true;
        }
        if (hasPendingFurn)
        {
            RefreshPendingGhost();
            if (tapNow)
            {
                StudioFeedback.Play(ghost.position, StudioCue.Preview);
                GameUI.Instance?.TeachPlacement("confirm");
            }
        }
        else
        {
            // hover preview before the first tap (desktop nicety)
            var fpt = GridSystem.FurnFootprint(selectedFurniture, furnRot);
            Vector3 lp = grid.transform.InverseTransformPoint(p);
            float s = grid.SubCell;
            int sx = Mathf.RoundToInt((lp.x - fpt.x * 0.5f) / s);
            int sz = Mathf.RoundToInt((lp.z - fpt.y * 0.5f) / s);
            grid.SnapFurnitureToWall(selectedFurniture, ref sx, ref sz, furnRot, currentLevel);
            bool ok = FurniturePlacementError(sx, sz) == null;
            Vector3 center = grid.transform.TransformPoint(new Vector3(
                sx * s + fpt.x * 0.5f,
                grid.LevelBaseY(currentLevel) + 0.12f + selectedFurniture.size.y * 0.5f,
                sz * s + fpt.y * 0.5f));
            ShowGhost(center, new Vector3(fpt.x, selectedFurniture.size.y, fpt.y) * 1.02f, ok);
        }
    }

    void HideGhost()
    {
        if (ghost != null) ghost.gameObject.SetActive(false);
    }

    void ShowStairGhost(Vector3 worldPos, float yaw, bool ok)
    {
        if (stairGhost == null) return;
        stairGhost.gameObject.SetActive(true);
        stairGhost.position = worldPos;
        stairGhost.rotation = Quaternion.Euler(0f, yaw, 0f);
        var m = ok ? ghostOkMat : ghostBadMat;
        foreach (var r in stairGhostRenderers) r.sharedMaterial = m;
    }

    void HideStairGhost()
    {
        if (stairGhost != null) stairGhost.gameObject.SetActive(false);
    }

    void HideRoofGhost()
    {
        if (roofGhost != null) roofGhost.gameObject.SetActive(false);
    }

    static Material CreateGhostMaterial(Color c)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.SetFloat("_Surface", 1f);
        m.SetOverrideTag("RenderType", "Transparent");
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = (int)RenderQueue.Transparent;
        m.SetColor("_BaseColor", c);
        return m;
    }

}
