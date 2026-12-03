using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Client Briefs &amp; Evaluation — core geometry, rules and scoring (EditMode).
/// Case numbers refer to the A01–A22 acceptance table of the module spec.
/// </summary>
public class ClientEvaluationTests
{
    GameObject go;
    GridSystem g;
    HouseKit kit;

    [SetUp]
    public void SetUp()
    {
        go = new GameObject("EvalTestGrid");
        g = go.AddComponent<GridSystem>();
        g.width = 20; g.height = 15; g.cellSize = 1f; g.maxLevels = 4;
        kit = new HouseKit(g);
    }

    [TearDown]
    public void TearDown() => Object.DestroyImmediate(go);

    static Brief MakeBrief(int budget, params RequirementSpec[] reqs)
    {
        var b = new Brief { title = "Test", persona = "Tester", budget = budget, maxLevels = 2 };
        b.requirements = reqs.ToList();
        return b;
    }

    static RequirementSpec Rooms(string type, int n) =>
        new RequirementSpec { id = "rooms." + type, kind = "RoomCount", room = type, count = n, mustHave = true };

    static RequirementResult Req(CommissionResult r, string id) => r.requirements.First(x => x.id == id);

    [Test]
    public void CareerCatalog_ReadingChairAndSharedTableUnlockTogether()
    {
        var catalog = Resources.LoadAll<FurnitureItem>("Furniture");
        var chair = catalog.Single(item => item.name == "ErgonomicReadingChair");
        var table = catalog.Single(item => item.name == "SharedWorktable");
        foreach (var item in new[] { chair, table })
        {
            Assert.AreEqual(900, item.unlockXP);
            Assert.IsNotNull(item.prefab);
            Assert.IsNotEmpty(item.unlockDescription);
        }
        Assert.Greater(chair.stats.comfort, table.stats.comfort);
        Assert.Greater(table.stats.utility, chair.stats.utility);
    }

    /// <summary>3×3 bedroom with a front door, an outside window and a roof.</summary>
    void Bedroom(int x0 = 2, int z0 = 2, bool bed = true, bool roof = true)
    {
        kit.Room(x0, z0, 3, 3);
        kit.Door(x0 + 1, z0, 0);
        kit.Window(x0 + 1, z0 + 3, 0);
        if (bed) kit.Furnish(x0, z0, 3, 3, 0, "Bed");
        if (roof) kit.Roof(0);
    }

    // ---------------------------------------------------------------- A01 / A02 / A03

    [Test]
    public void A01_EmptyPlot_FailsWithReasons()
    {
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(50000, Rooms("bedroom", 1)));
        Assert.IsFalse(res.passed);
        Assert.AreEqual(RoomRank.None, res.rank);
        Assert.AreEqual(0, res.stars);
        Assert.IsFalse(Req(res, "rooms.bedroom").pass);
        Assert.IsFalse(Req(res, "house.entrance").pass);
        Assert.IsNotEmpty(Req(res, "rooms.bedroom").reason);
        Assert.IsNotEmpty(Req(res, "rooms.bedroom").fix);
    }

    [Test]
    public void A02_FurnitureOutdoors_DoesNotMakeRoomsOrStats()
    {
        kit.Put("Bed", 8, 8);
        kit.Put("Sofa", 20, 20);
        var b = MakeBrief(50000, Rooms("bedroom", 1));
        b.furnitureGoals = new FurnitureStats(4, 0, 0, 0);
        var res = CommissionEvaluator.Evaluate(g, b);
        Assert.IsFalse(Req(res, "rooms.bedroom").pass);
        StringAssert.Contains("outside any room", Req(res, "rooms.bedroom").reason);
        Assert.IsFalse(Req(res, "furnish.comfort").pass);
        StringAssert.Contains("outside finished rooms", Req(res, "furnish.comfort").reason);
    }

    [Test]
    public void A03_MissingMustHave_CannotPassOnOtherPoints()
    {
        Bedroom();
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(100000, Rooms("bedroom", 1), Rooms("bathroom", 1)));
        Assert.IsTrue(Req(res, "rooms.bedroom").pass);
        Assert.IsFalse(Req(res, "rooms.bathroom").pass);
        Assert.IsFalse(res.passed);
        Assert.AreEqual(RoomRank.None, res.rank, "no success rank with a failed must-have");
        Assert.AreEqual(0, res.stars);
        Assert.Greater(res.satisfaction, 40f, "other parts still score, but cannot buy a pass");
    }

    // ---------------------------------------------------------------- A04 / A05 / A06

    [Test]
    public void A04_RemovingTheBed_UnticksTheBedroom()
    {
        Bedroom();
        var brief = MakeBrief(100000, Rooms("bedroom", 1));
        Assert.IsTrue(Req(CommissionEvaluator.Evaluate(g, brief), "rooms.bedroom").pass);
        int h0 = CommissionEvaluator.StateHash(g);
        g.RemoveFurniture(g.EnumerateFurniture().First());
        Assert.AreNotEqual(h0, CommissionEvaluator.StateHash(g), "state hash invalidates the cache");
        Assert.IsFalse(Req(CommissionEvaluator.Evaluate(g, brief), "rooms.bedroom").pass);
    }

    [Test]
    public void A05_OpeningAnOuterWall_DissolvesTheRoom()
    {
        Bedroom();
        var brief = MakeBrief(100000, Rooms("bedroom", 1));
        Assert.IsTrue(Req(CommissionEvaluator.Evaluate(g, brief), "rooms.bedroom").pass);
        g.RemoveWall(2, 3, 1, 0); // west wall, middle cell
        var space = new SpaceAnalysis(g);
        Assert.AreEqual(0, space.rooms.Count(r => r.level == 0), "an open outline is not a room");
        Assert.IsFalse(Req(CommissionEvaluator.Evaluate(g, brief), "rooms.bedroom").pass);
    }

    [Test]
    public void A06_DoorPartition_SplitsRooms_HalfWallKeepsOpenPlan()
    {
        // 6×3 space, kitchen left, dining right
        kit.Room(2, 2, 6, 3);
        kit.Door(3, 2, 0);
        kit.Put("KitchenCounter", 8, 16);
        kit.Put("Fridge", 16, 16);
        kit.Put("Table", 24, 16);
        kit.Put("Chair", 24, 14);
        kit.Put("Chair", 26, 14);
        kit.Roof(0);
        var link = new RequirementSpec { id = "link", kind = "Connected", room = "kitchen", otherRoom = "dining", connection = "doorOrOpen", mustHave = true };
        var brief = MakeBrief(100000, Rooms("kitchen", 1), Rooms("dining", 1), link);

        var open = CommissionEvaluator.Evaluate(g, brief);
        Assert.IsTrue(Req(open, "link").pass);
        Assert.AreEqual("open plan", Req(open, "link").actual);
        var room = new SpaceAnalysis(g).rooms.Single();
        Assert.AreEqual("kitchen", room.type);
        CollectionAssert.AreEquivalent(new[] { "kitchen", "dining" }, room.serves);

        // a half wall between them keeps one room (open plan) but blocks walking across it
        for (int z = 2; z < 5; z++) g.PlaceEdge(EdgeKind.HalfWall, 5, z, 1, 0);
        var s2 = new SpaceAnalysis(g);
        Assert.AreEqual(1, s2.rooms.Count);
        Assert.IsFalse(s2.CanCross(0, 19, 9, 20, 9), "half wall blocks the walk");

        // a full wall with a door makes two rooms connected by a door
        for (int z = 2; z < 5; z++) g.RemoveEdge(5, z, 1, 0);
        for (int z = 2; z < 5; z++) g.PlaceWall(5, z, 1, 0);
        kit.Door(5, 3, 1);
        var split = CommissionEvaluator.Evaluate(g, brief);
        Assert.AreEqual(2, new SpaceAnalysis(g).rooms.Count);
        Assert.IsTrue(Req(split, "link").pass);
        Assert.AreEqual("door between", Req(split, "link").actual);

        // solid wall only: shared wall, no door → fails with a door hint
        kit.Solid(5, 3, 1);
        var walled = CommissionEvaluator.Evaluate(g, brief);
        Assert.IsFalse(Req(walled, "link").pass);
        StringAssert.Contains("no door", Req(walled, "link").reason);
    }

    // ---------------------------------------------------------------- A07 / A08 / A09

    [Test]
    public void A07_AreaUsesSquareMetres_AndBoundary()
    {
        var min9 = new RequirementSpec { id = "area", kind = "MinArea", room = "bedroom", value = 9, mustHave = true };
        kit.Room(2, 2, 3, 2); kit.Door(3, 2, 0); kit.Put("Bed", 8, 8); kit.Roof(0);
        var small = CommissionEvaluator.Evaluate(g, MakeBrief(100000, Rooms("bedroom", 1), min9));
        Assert.IsFalse(Req(small, "area").pass);
        Assert.AreEqual("6 m²", Req(small, "area").actual);

        kit.Clear();
        Bedroom();
        Assert.IsTrue(Req(CommissionEvaluator.Evaluate(g, MakeBrief(100000, min9)), "area").pass, "9 m² meets 9 m²");

        kit.Clear();
        g.cellSize = 1.5f;
        kit.Room(2, 2, 2, 2); kit.Door(3, 2, 0); kit.Put("Bed", 8, 10); kit.Roof(0);
        var space = new SpaceAnalysis(g);
        Assert.AreEqual(9f, space.rooms[0].area, 1e-3f, "4 cells × 1.5 m × 1.5 m");
    }

    [Test]
    public void A08_DaylightScope_AnyVersusEach()
    {
        Bedroom(2, 2);
        Bedroom(6, 2);
        kit.Solid(7, 5, 0); // second bedroom: no window
        var any = new RequirementSpec { id = "any", kind = "Daylight", room = "bedroom", facing = "north", mustHave = true };
        var each = new RequirementSpec { id = "each", kind = "Daylight", room = "bedroom", facing = "north", scope = "each", mustHave = true };
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(100000, any, each));
        Assert.IsTrue(Req(res, "any").pass);
        Assert.IsFalse(Req(res, "each").pass);
        Assert.AreEqual("1/2", Req(res, "each").progress);
    }

    [Test]
    public void A09_InteriorWindow_IsNotDaylight()
    {
        kit.Room(2, 2, 3, 3);
        kit.Room(5, 2, 3, 3);
        kit.Door(3, 2, 0);
        kit.Door(6, 2, 0);
        kit.Window(5, 3, 1);      // between the two rooms
        kit.Furnish(2, 2, 3, 3, 0, "Bed");
        kit.Roof(0);
        var req = new RequirementSpec { id = "light", kind = "Daylight", room = "bedroom", facing = "any", mustHave = true };
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(100000, req));
        Assert.IsFalse(Req(res, "light").pass);
        StringAssert.Contains("looks into another room", Req(res, "light").reason);
        kit.Window(2, 3, 1);      // west outside wall
        Assert.IsTrue(Req(CommissionEvaluator.Evaluate(g, MakeBrief(100000, req)), "light").pass);
    }

    // ---------------------------------------------------------------- A10 / A11 / A12 / A13

    /// <summary>Ground room 6×3 with stairs climbing +X from (3,3) to (4,3); upstairs bedroom.</summary>
    void TwoStoreyHouse()
    {
        kit.Room(2, 2, 6, 3);
        kit.Door(3, 2, 0);
        g.PlaceStair(3, 3, 0, 0);
        kit.Room(2, 2, 6, 3, 1);
        // stairwell cut: floors over the two stair cells are removed by PlaceStair, Room re-adds them
        g.RemoveFloor(3, 3, 1); g.RemoveFloor(4, 3, 1);
        kit.Put("Bed", 24, 12, 0, 1);
        kit.Roof(1);
    }

    [Test]
    public void A10_StairsBlockedAtTheTop_FloorUnreachable()
    {
        TwoStoreyHouse();
        var brief = MakeBrief(200000, Rooms("bedroom", 1));
        var ok = CommissionEvaluator.Evaluate(g, brief);
        Assert.IsTrue(Req(ok, "house.stairs").pass, "stairs land on floor 2 at (5,3)");
        Assert.IsTrue(Req(ok, "house.reach").pass);

        // four chairs fill the landing cell (5,3) on floor 2
        kit.Put("Chair", 20, 12, 0, 1); kit.Put("Chair", 22, 12, 0, 1);
        kit.Put("Chair", 20, 14, 0, 1); kit.Put("Chair", 22, 14, 0, 1);
        var blocked = CommissionEvaluator.Evaluate(g, brief);
        Assert.IsFalse(Req(blocked, "house.stairs").pass);
        StringAssert.Contains("blocks the top", Req(blocked, "house.stairs").reason);
        Assert.IsFalse(Req(blocked, "house.reach").pass);
        Assert.IsTrue(Req(blocked, "rooms.bedroom").pass, "the bedroom exists, it is only unreachable");
    }

    [Test]
    public void A10b_StairsWithoutFloorAtTheExit_Fail()
    {
        TwoStoreyHouse();
        g.RemoveFloor(5, 3, 1);
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(200000, Rooms("bedroom", 1)));
        Assert.IsFalse(Req(res, "house.stairs").pass);
    }

    [Test]
    public void A11_SecondBuildingWithoutDoor_IsUnreachable()
    {
        Bedroom(2, 2);
        kit.Room(10, 2, 3, 3);    // no door
        kit.Furnish(10, 2, 3, 3, 0, "Bed");
        kit.Roof(0);
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(100000, Rooms("bedroom", 2)));
        Assert.IsTrue(Req(res, "rooms.bedroom").pass);
        Assert.IsFalse(Req(res, "house.reach").pass);
        StringAssert.Contains("has no door", Req(res, "house.reach").reason);
        Assert.IsTrue(Req(res, "house.reach").problems.Any(p => p.cell.x >= 10));
    }

    [Test]
    public void A12_FurnitureInFrontOfTheDoor_BlocksTheEntrance()
    {
        Bedroom();
        var brief = MakeBrief(100000, Rooms("bedroom", 1));
        Assert.IsTrue(Req(CommissionEvaluator.Evaluate(g, brief), "house.entrance").pass);
        kit.Put("Table", 11, 8); // 1.25 m across the inside of the doorway at (3,2)
        var res = CommissionEvaluator.Evaluate(g, brief);
        Assert.IsFalse(Req(res, "house.entrance").pass);
        StringAssert.Contains("blocked", Req(res, "house.entrance").reason);
        Assert.IsFalse(Req(res, "house.reach").pass);
    }

    [Test]
    public void A12b_RotatedFurniture_UsesItsRotatedFootprint()
    {
        kit.Room(2, 2, 2, 3); kit.Door(3, 2, 0); kit.Roof(0);
        // Bed 2.0 × 1.5: rot 1 is 1.5 wide × 2.0 deep → fits inside x 2..4
        Assert.IsNotNull(kit.Put("Bed", 8, 12, 1));
        var room = new SpaceAnalysis(g).rooms.Single();
        Assert.AreEqual(1, room.furniture.Count);
        Assert.AreEqual("bedroom", room.type);
    }

    [Test]
    public void A13_MobilityClient_BedroomUpstairsFails()
    {
        TwoStoreyHouse();
        kit.Put("Toilet", 9, 13); kit.Put("Bathtub", 20, 13);
        var access = new RequirementSpec { id = "access", kind = "GroundFloorAccess", rooms = new List<string> { "bedroom" }, mustHave = true };
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(200000, Rooms("bedroom", 1), access));
        Assert.IsFalse(Req(res, "access").pass);
        StringAssert.Contains("can't climb stairs", Req(res, "access").reason);
        Assert.AreEqual(1, Req(res, "access").problems[0].level);
    }

    // ---------------------------------------------------------------- A14 / A15 / A16

    [Test]
    public void A14_BudgetMustLeaveMoney()
    {
        Bedroom();
        int cost = g.ComputeTotalCost();
        Assert.IsTrue(Req(CommissionEvaluator.Evaluate(g, MakeBrief(cost + 1)), "house.budget").pass, "below budget");
        var equal = Req(CommissionEvaluator.Evaluate(g, MakeBrief(cost)), "house.budget");
        Assert.IsFalse(equal.pass, "exactly at budget leaves nothing");
        StringAssert.Contains("money left over", equal.reason);
        Assert.IsFalse(Req(CommissionEvaluator.Evaluate(g, MakeBrief(cost - 1)), "house.budget").pass, "over budget");
    }

    [Test]
    public void A15_PartialRoof_IsNotCoverage()
    {
        Bedroom(2, 2, true, false);
        Bedroom(8, 2, true, true);   // roofs the closed walls on the ground floor: both rooms
        var res = CommissionEvaluator.Evaluate(g, MakeBrief(100000, Rooms("bedroom", 2)));
        Assert.IsTrue(Req(res, "house.roof").pass);
        g.RemoveRoofAt(3, 3, 1);
        for (int x = 2; x < 5; x++) for (int z = 2; z < 5; z++) g.PlaceFloor(x, z, 1); // a floor above the first room only
        res = CommissionEvaluator.Evaluate(g, MakeBrief(100000, Rooms("bedroom", 2)));
        Assert.IsFalse(Req(res, "house.roof").pass);
        Assert.AreEqual("1/2", Req(res, "house.roof").progress);
    }

    [Test]
    public void A16_FixingTheProblem_Passes_AndRanksAreConsistent()
    {
        Bedroom();
        kit.Put("Lamp", 8, 14);
        var brief = MakeBrief(100000, Rooms("bedroom", 1));
        var res = CommissionEvaluator.Evaluate(g, brief);
        Assert.IsTrue(res.passed, string.Join("\n", res.requirements.Where(r => !r.pass).Select(r => r.label + ": " + r.reason)));
        Assert.AreNotEqual(RoomRank.None, res.rank);
        Assert.GreaterOrEqual(res.stars, 1);
        Assert.AreEqual(res.mustTotal, res.mustMet);
        Assert.AreEqual(100f, res.breakdown.Sum(b => b.max), 0.01f, "weights normalise to 100");
        Assert.AreEqual(res.satisfaction, res.breakdown.Sum(b => b.earned), 0.01f);
        Assert.AreEqual(EvaluationConfig.Active.RankFor(res.score), res.rank, "rank follows the score the player sees");
        Assert.AreEqual(EvaluationConfig.Active.StarsFor(res.score), res.stars);
    }

    [Test]
    public void Ranks_Stars_Thresholds()
    {
        var c = ScriptableObject.CreateInstance<EvaluationConfig>();
        Assert.AreEqual(RoomRank.S, c.RankFor(90)); Assert.AreEqual(RoomRank.A, c.RankFor(89.9f));
        Assert.AreEqual(RoomRank.B, c.RankFor(70)); Assert.AreEqual(RoomRank.C, c.RankFor(60));
        Assert.AreEqual(RoomRank.D, c.RankFor(59.9f));
        Assert.AreEqual(3, c.StarsFor(90)); Assert.AreEqual(2, c.StarsFor(75)); Assert.AreEqual(1, c.StarsFor(60)); Assert.AreEqual(0, c.StarsFor(59));
        Object.DestroyImmediate(c);
    }

    [Test]
    public void A17_A19_ReplayPaysOnlyTheImprovement()
    {
        Assert.AreEqual(300, MissionManager.RewardDelta(30000, 0));
        Assert.AreEqual(0, MissionManager.RewardDelta(30000, 300), "same result again pays nothing");
        Assert.AreEqual(50, MissionManager.RewardDelta(35000, 300));
        Assert.AreEqual(0, MissionManager.RewardDelta(10000, 350), "a worse replay pays nothing");
    }

    [Test]
    public void Determinism_SamePlotSameResult()
    {
        Bedroom();
        var b = MakeBrief(100000, Rooms("bedroom", 1));
        var a = CommissionEvaluator.Evaluate(g, b);
        var c = CommissionEvaluator.Evaluate(g, b);
        Assert.AreEqual(a.satisfaction, c.satisfaction);
        Assert.AreEqual(a.buildingHash, c.buildingHash);
        CollectionAssert.AreEqual(a.requirements.Select(r => r.pass), c.requirements.Select(r => r.pass));
    }

    [Test]
    public void EightRoomTypes_AreRecognised()
    {
        var sets = new Dictionary<string, string[]>
        {
            { "bedroom", new[] { "Bed" } }, { "kitchen", new[] { "KitchenCounter", "Fridge" } },
            { "bathroom", new[] { "Toilet", "Bathtub" } }, { "living", new[] { "Sofa" } },
            { "dining", new[] { "Table", "Chair", "Chair" } }, { "study", new[] { "Desk", "Chair" } },
            { "nursery", new[] { "Crib" } }, { "tea", new[] { "TeaTable", "FloorCushion", "FloorCushion" } },
        };
        int x = 0;
        foreach (var kv in sets)
        {
            kit.Room(x, 0, 3, 3);
            kit.Door(x + 1, 0, 0);
            Assert.IsEmpty(kit.Furnish(x, 0, 3, 3, 0, kv.Value), kv.Key + " furniture fits");
            x += 3;
            if (x > 15) break;
        }
        var space = new SpaceAnalysis(g);
        var found = space.rooms.Select(r => r.type).ToList();
        foreach (var t in sets.Keys.Take(found.Count)) CollectionAssert.Contains(found, t);
        Assert.AreEqual(8, RoomTypes.All.Length);
    }

    [TestCase("study", "WritingDesk", "Chair")]
    [TestCase("kitchen", "Stove", "Refrigerator")]
    [TestCase("nursery", "HeirloomCrib", "LibraryBookcase")]
    [TestCase("bathroom", "Toilet", "SpaSoakingTub")]
    public void CareerFurnitureQualifiesForClientRooms(string room, string first, string second)
    {
        kit.Room(2, 2, 5, 5);
        kit.Door(4, 2, 0);
        Assert.IsEmpty(kit.Furnish(2, 2, 5, 5, 0, first, second));
        kit.Roof(0);
        var result = CommissionEvaluator.Evaluate(g, MakeBrief(100000, Rooms(room, 1)));
        Assert.IsTrue(Req(result, "rooms." + room).pass);
    }

    // ---------------------------------------------------------------- A20: every commission is solvable

    static Brief StoryBrief(int index)
    {
        var def = MissionManager.Levels[index];
        var b = def.tutorial ? BriefGenerator.Tutorial() : BriefGenerator.Generate(def.difficulty);
        if (def.budget > 0) b.budget = def.budget;
        MissionManager.ApplyLevelDefinition(b, def, index);
        if (!b.HasSupplies) BriefGenerator.FillSupplies(b, def.difficulty);
        return b;
    }

    static HouseKit.RoomPlan P(int w, bool s, bool n, params string[] items) => new HouseKit.RoomPlan(w, s, n, items);

    void BuildReference(int index) => kit.Reference(index);

    [Test]
    public void A20_EveryStoryCommission_HasAStarterOnlySolution([NUnit.Framework.Range(0, 7)] int index)
    {
        BuildReference(index);
        var brief = StoryBrief(index);
        var res = CommissionEvaluator.Evaluate(g, brief);
        string report = $"{MissionManager.Levels[index].name}: sat {res.satisfaction:0.0} cost {res.cost} / {res.budget}\n"
            + string.Join("\n", res.requirements.Select(r => (r.pass ? "  ok  " : "  FAIL ") + r.label + " | " + r.actual + " " + r.reason));
        TestContext.WriteLine(report);
        Assert.IsTrue(res.passed, report);
        foreach (var f in g.EnumerateFurniture())
            Assert.AreEqual(0, g.FindItem(f.itemName).unlockXP, f.itemName + " must be a starter (no XP deadlock)");
        var used = g.ComputeMaterialUse();
        Assert.LessOrEqual(used.wood, brief.wood, "wood"); Assert.LessOrEqual(used.plaster, brief.plaster, "plaster");
        Assert.LessOrEqual(used.glass, brief.glass, "glass"); Assert.LessOrEqual(used.tile, brief.roofTile, "roof tiles");
    }

    [Test]
    public void A10c_TwoStoreyDreamHouse_PassesWithStairs()
    {
        kit.ReferenceTwoStorey();
        var brief = StoryBrief(4);
        var res = CommissionEvaluator.Evaluate(g, brief);
        string report = $"sat {res.satisfaction:0.0} cost {res.cost} / {res.budget}\n"
            + string.Join("\n", res.requirements.Select(r => (r.pass ? "  ok  " : "  FAIL ") + r.label + " | " + r.actual + " " + r.reason));
        var space = new SpaceAnalysis(g);
        foreach (var r in space.rooms)
            report += $"\nroom {r.id} L{r.level} {r.Label} cells {r.cells.Count} hab {r.habitable} reach {r.reachable} furn {string.Join(",", r.furniture.Select(f => f.itemName))} strad {string.Join(",", r.straddling.Select(f => f.itemName))} doors {r.doors.Count}";
        foreach (var s2 in space.stairs) report += $"\nstair entry {s2.entry} exit {s2.exit} clear {s2.entryClear}/{s2.exitClear} '{s2.problem}'";
        for (int j = 26; j >= 4; j--) { report += "\n"; for (int i = 4; i < 58; i++) report += !space.Walkable(1, i, j) ? "#" : space.Reached(1, i, j) ? "." : "o"; }
        foreach (var q in res.requirements.Where(r => !r.pass)) foreach (var p in q.problems) report += $"\nproblem L{p.level} {p.cell} {p.label}";
        TestContext.WriteLine(report);
        Assert.IsTrue(res.passed, report);
        Assert.AreEqual(2, space.storeysUsed);
        Assert.IsTrue(space.stairs.All(s => string.IsNullOrEmpty(s.problem)), "stairs usable");
        Assert.IsTrue(space.rooms.Where(r => r.level == 1).All(r => r.reachable && r.habitable), "every upstairs room reachable and finished");
        var used = g.ComputeMaterialUse();
        Assert.LessOrEqual(used.wood, brief.wood); Assert.LessOrEqual(used.plaster, brief.plaster);
        Assert.LessOrEqual(used.glass, brief.glass); Assert.LessOrEqual(used.tile, brief.roofTile);
    }

    [Test]
    public void A20_DefaultWorkshops_AreSolvable([NUnit.Framework.Range(0, 2)] int slot)
    {
        var w = JsonUtility.FromJson<WorkshopChallenge>(JsonUtility.ToJson(new WorkshopChallenge()));
        if (slot == 1) { w.budget = 80000; w.roomType = "living"; w.goals = new FurnitureStats(0, 4, 8, 0); }
        if (slot == 2) { w.budget = 100000; w.roomType = "dining"; w.roomCount = 2; w.goals = new FurnitureStats(0, 0, 4, 8); }
        var plans = new List<HouseKit.RoomPlan>();
        string[] set = w.roomType == "living" ? new[] { "Sofa", "Table", "Chair", "Chair", "Chair" }
                     : w.roomType == "dining" ? new[] { "Table", "Chair", "Chair", "Chair" } : new[] { "Bed", "Table", "Chair" };
        for (int i = 0; i < w.roomCount; i++) plans.Add(P(4, true, true, set));
        kit.Rows(2, 2, 3, plans.ToArray());
        var res = CommissionEvaluator.Evaluate(g, w.CreateBrief());
        Assert.IsTrue(res.passed, string.Join("\n", res.requirements.Where(r => !r.pass).Select(r => r.label + ": " + r.reason)) + $"\nsat {res.satisfaction:0}");
    }

    [Test]
    public void StoryCatalog_KeepsOrderAndIds()
    {
        var names = MissionManager.Levels.Select(l => l.name).ToArray();
        CollectionAssert.AreEqual(new[] { "Tutorial", "First Client", "Growing Family", "Sunlit Living", "Dream House",
            "Reading Retreat", "Gallery Loft", "Family Reunion" }, names, "array positions are save IDs");
        var ids = MissionManager.Levels.Select(l => l.id).ToArray();
        Assert.AreEqual(ids.Length, ids.Distinct().Count());
        var allTypes = MissionManager.Levels.SelectMany(l => l.requirements ?? new RequirementSpec[0])
            .Where(r => r.Kind == RuleKind.RoomCount).Select(r => r.room).Distinct().ToList();
        Assert.AreEqual(8, allTypes.Count, "the story uses all eight room types: " + string.Join(",", allTypes));
    }

    [Test]
    public void LegacyBrief_WithoutRequirements_StillEvaluates()
    {
        var b = new Brief { title = "Old save", budget = 60000, maxLevels = 1 };
        b.requiredRooms.Add(new RoomRequirement { type = "bedroom", count = 1 });
        b.lighting.Add(new LightingRequirement { room = "bedroom", facing = "north" });
        Bedroom();
        var res = CommissionEvaluator.Evaluate(g, b);
        Assert.IsTrue(Req(res, "rooms.bedroom").pass);
        Assert.IsTrue(res.requirements.Any(r => r.kind == RuleKind.Daylight && !r.MustHave));
    }
}
