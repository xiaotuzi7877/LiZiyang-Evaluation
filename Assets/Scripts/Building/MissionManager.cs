using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// Mission loop state: the story levels, the current brief, submit/verdict.
/// Story mode is a fixed row of levels (a tutorial plus client jobs of rising
/// difficulty), picked from the level-select screen. Each level keeps its own
/// mission_L{n}.json, so the current contract of every level survives restarts.
/// AI review plugs in at Submit() later; for now scoring is fully local.
/// </summary>
public class MissionManager : MonoBehaviour
{
    /// <summary>One story level on the level-select screen.</summary>
    [Serializable]
    public struct LevelDef
    {
        public string name;
        public string blurb;
        public int difficulty, budget;
        public string client;
        public bool tutorial;
        public FurnitureStats goals;
        // Client evaluation (appended fields; absent in older catalogs = defaults)
        public string id;
        public string background;
        public string[] style;
        public int maxFloors;
        public RequirementSpec[] requirements;
    }

    [Serializable] class Catalog { public LevelDef[] levels; }
    static LevelDef[] storyLevels;
    // Array positions are persistent plot/save IDs. Append commissions to preserve old saves.
    public static LevelDef[] Levels => storyLevels ??= JsonUtility.FromJson<Catalog>(
        Resources.Load<TextAsset>("StoryCommissions").text).levels;

    public Brief Current { get; private set; }
    public int difficulty;
    public List<CheckResult> lastResults;
    /// <summary>The frozen evaluation of the last Submit (report, client tour and payout read this one).</summary>
    public CommissionResult LastResult { get; private set; }
    public int lastScore;
    public int lastMaxScore;
    public bool HasResult => lastResults != null;

    GridSystem grid;
    bool passedCurrent;
    int bestScore, bestMax;
    bool hasPassingBest;
    int bestLevelXP;
    public int CareerXP { get; private set; }
    public int EarnedXP { get; private set; }
    public bool LastPassed { get; private set; }
    public const int BudgetPerXP = 100;

    public bool CanBuy(FurnitureItem item) => item != null && (!StoryActive || CareerXP >= item.unlockXP);

    [Serializable]
    class MissionSave
    {
        public int difficulty;
        public bool passedCurrent;
        public int bestLevelXP;
        public bool hasBrief;
        public Brief brief;
        public bool passedEver;
        public int bestScore, bestMax;
        public bool hasPassingBest;
        public int bestRank, bestStars; // client evaluation v2; 0 in older saves
    }

    /// <summary>What the level-select card shows.</summary>
    public struct LevelStatus
    {
        public bool started;
        public bool passed;
        public string client;
        public int bestScore, bestMax;
        public int bestRank, bestStars;
    }

    public bool IsWorkshop { get; private set; }
    public bool HasBrief => StoryActive || IsWorkshop;
    public bool StoryActive { get; private set; }
    public int LevelIndex { get; private set; } = -1;
    public bool IsTutorial => StoryActive && LevelIndex >= 0 && Levels[LevelIndex].tutorial;
    public bool HasNextLevel => StoryActive && LevelIndex + 1 < Levels.Length;

    static string SavePathFor(int level) => Path.Combine(Application.persistentDataPath, $"mission_L{level}.json");
    static string LegacySavePath => Path.Combine(Application.persistentDataPath, "mission.json");

    /// <summary>Level 1 inherits the single save the game had before levels existed.</summary>
    static string ExistingSavePath(int level)
    {
        string p = SavePathFor(level);
        if (File.Exists(p)) return p;
        return level == 1 && File.Exists(LegacySavePath) ? LegacySavePath : null;
    }

    static MissionSave ReadSave(int level)
    {
        string p = ExistingSavePath(level);
        if (p == null) return null;
        try { return JsonUtility.FromJson<MissionSave>(File.ReadAllText(p)); }
        catch (Exception) { return null; }
    }

    public static (int xp, int stars) ReadCareerTotals()
    {
        int xp = 0, stars = 0;
        for (int i = 0; i < Levels.Length; i++)
        {
            var save = ReadSave(i);
            if (save == null) continue;
            xp += save.bestLevelXP;
            stars += save.bestStars;
        }
        return (xp, stars);
    }

    public static int SavedCareerXP() => ReadCareerTotals().xp;

    public static LevelStatus PeekLevel(int level)
    {
        var s = ReadSave(level);
        if (s == null) return default;
        return new LevelStatus
        {
            started = s.hasBrief,
            passed = s.passedEver || s.passedCurrent,
            client = s.hasBrief && s.brief != null ? s.brief.persona : null,
            bestScore = s.bestScore,
            bestMax = s.bestMax,
            bestRank = s.bestRank,
            bestStars = s.bestStars,
        };
    }

    void Start()
    {
        grid = FindFirstObjectByType<GridSystem>();
        // Briefs only exist in story mode; BeginSession / BeginLevel decide.
    }

    /// <summary>Free mode (story = false) runs without missions or budget.
    /// Story without a level picks level 1, for callers from before levels existed.</summary>
    public void BeginSession(bool story)
    {
        if (story) { BeginLevel(1); return; }
        IsWorkshop = false;
        StoryActive = false;
        LevelIndex = -1;
        Current = null;
        lastResults = null;
    }

    /// <summary>Enter a story level: restore its saved contract or create one.</summary>
    public void BeginLevel(int level)
    {
        IsWorkshop = false;
        StoryActive = true;
        LevelIndex = Mathf.Clamp(level, 0, Levels.Length - 1);
        difficulty = Levels[LevelIndex].difficulty;
        Current = null;
        lastResults = null;
        LastResult = null;
        passedCurrent = false;
        bestScore = bestMax = 0;
        hasPassingBest = false;
        bestRank = bestStars = 0;
        LastPassed = false;
        EarnedXP = 0;
        CareerXP = 0;
        bestLevelXP = 0;
        for (int i = 0; i < Levels.Length; i++)
            if (i != LevelIndex) CareerXP += ReadSave(i)?.bestLevelXP ?? 0;

        var s = ReadSave(LevelIndex);
        if (s != null)
        {
            passedCurrent = s.passedCurrent || s.passedEver;
            bestLevelXP = s.bestLevelXP;
            CareerXP += bestLevelXP;
            bestScore = s.bestScore;
            bestMax = s.bestMax;
            hasPassingBest = s.hasPassingBest;
            bestRank = s.bestRank;
            bestStars = s.bestStars;
            if (s.hasBrief) Current = s.brief;
            if (Current != null)
            {
                Current.furnitureGoals = Levels[LevelIndex].goals;
                // first jobs saved before the budget raise get the current first-job budget
                if (difficulty == 0 && Current.budget < BriefGenerator.FirstJobBudget)
                    Current.budget = BriefGenerator.FirstJobBudget;
                // briefs saved before building supplies existed get their stock now
                if (!Current.HasSupplies) BriefGenerator.FillSupplies(Current, difficulty);
                ApplyLevelDefinition(Current, Levels[LevelIndex], LevelIndex);
            }
        }
        if (Current == null) NewBrief();
        else { Persist(); NotifyBackdrop(); }
    }

    /// <summary>A fresh contract for the current level (same difficulty).</summary>
    public void NewBrief()
    {
        Current = Levels[Mathf.Max(LevelIndex, 0)].tutorial
            ? BriefGenerator.Tutorial()
            : BriefGenerator.Generate(difficulty);
        var level = Levels[Mathf.Max(0, LevelIndex)];
        Current.furnitureGoals = level.goals;
        if (!string.IsNullOrEmpty(level.client))
        {
            Current.persona = level.client;
            Current.title = level.name + " / " + level.client;
            Current.special = new List<string> { level.blurb };
        }
        if (level.budget > 0) Current.budget = level.budget;
        ApplyLevelDefinition(Current, level, Mathf.Max(0, LevelIndex));
        lastResults = null;
        LastResult = null;
        Persist();
        NotifyBackdrop();
    }

    public void BeginWorkshop(WorkshopChallenge challenge)
    {
        BeginSession(false);
        IsWorkshop = true;
        Current = challenge.CreateBrief();
        LastResult = null;
        LastPassed = false;
        EarnedXP = 0;
        NotifyBackdrop();
    }

    // Each contract gets its own procedural city around the plot.
    void NotifyBackdrop()
    {
        var cb = FindFirstObjectByType<CityBackdrop>();
        if (cb != null) cb.GenerateForBrief(Current);
    }

    /// <summary>Evaluate the plot as it is now and commit the result (legacy entry point).</summary>
    public void Submit()
    {
        if (grid == null) grid = FindFirstObjectByType<GridSystem>();
        if (grid == null || Current == null) { NewTrophies = 0; return; }
        var res = CommissionEvaluator.Evaluate(grid, Current);
        res.frozen = true;
        Commit(res);
    }

    /// <summary>
    /// Record a frozen evaluation as this job's result and pay out. The only
    /// payout path: XP is the remaining budget / 100 (rounded up), and a replay
    /// pays only what beats the level's best, so repeated submits, skipped or
    /// replayed tours never pay twice.
    /// </summary>
    public void Commit(CommissionResult res)
    {
        NewTrophies = 0;
        if (grid == null) grid = FindFirstObjectByType<GridSystem>();
        if (grid == null || Current == null || res == null) return;
        res.frozen = true;
        LastResult = res;
        lastResults = CommissionEvaluator.ToCheckResults(res);
        lastScore = res.score;
        lastMaxScore = res.maxScore;
        LastPassed = res.passed;
        // Older saves mixed failed and passed scores. The next pass establishes a reliable baseline.
        bool improved = LastPassed && lastMaxScore > 0 && (!hasPassingBest ||
            (long)lastScore * bestMax > (long)bestScore * lastMaxScore);
        bool personalBest = hasPassingBest && improved;
        passedCurrent |= LastPassed;
        EarnedXP = 0;
        if (LastPassed && StoryActive)
        {
            EarnedXP = RewardDelta(res.budget - res.cost, bestLevelXP);
            bestLevelXP += EarnedXP;
            CareerXP += EarnedXP;
        }
        if (improved)
        {
            hasPassingBest = true;
            bestScore = lastScore;
            bestMax = lastMaxScore;
        }
        if (LastPassed && (int)res.rank > bestRank) bestRank = (int)res.rank;
        if (LastPassed && res.stars > bestStars) bestStars = res.stars;
        Persist();
        if (StoryActive)
        {
            Trophy bonuses = UpdateClientStreak();
            if (!IsTutorial)
            {
                if (personalBest) bonuses |= Trophy.PersonalBest;
                if (res.budget > 0 && 4L * (res.budget - res.cost) >= res.budget)
                    bonuses |= Trophy.Thrifty;
            }
            if (LastPassed) RecordTrophies(bonuses);
        }
    }

    int bestRank, bestStars;

    /// <summary>XP a pass pays: remaining budget / 100 rounded up, minus what this
    /// level already paid (replays only pay the improvement).</summary>
    public static int RewardDelta(int remainingBudget, int alreadyPaid) =>
        Mathf.Max(0, Mathf.CeilToInt(remainingBudget / (float)BudgetPerXP) - alreadyPaid);

    /// <summary>Attach the authored client, requirements, budget, storey limit and
    /// supplies of a story level to a brief (new or restored from an older save).</summary>
    public static void ApplyLevelDefinition(Brief b, LevelDef def, int index)
    {
        if (b == null) return;
        b.commissionId = !string.IsNullOrEmpty(def.id) ? def.id : "story." + index;
        b.background = def.background;
        b.styleTags = def.style ?? new string[0];
        b.furnitureGoals = def.goals;
        if (!string.IsNullOrEmpty(def.client))
        {
            b.persona = def.client;
            b.title = def.name + " / " + def.client;
        }
        // flavour only: generated "wishes" from older saves are dropped, since
        // anything that matters is a structured requirement now
        if (def.requirements != null && def.requirements.Length > 0)
            b.special = string.IsNullOrEmpty(def.blurb) ? new List<string>() : new List<string> { def.blurb };
        if (def.budget > 0) b.budget = def.budget;
        if (def.maxFloors > 0) b.maxLevels = def.maxFloors;
        b.requirements = new List<RequirementSpec>();
        if (def.requirements != null)
            foreach (var r in def.requirements) if (r != null) b.requirements.Add(r.Clone());
        // supplies scale with the rooms the client now asks for; never shrink a saved stock
        int rooms = 0;
        foreach (var r in b.requirements)
            if (r.Kind == RuleKind.RoomCount) rooms += Mathf.Max(1, r.count);
        if (rooms > 0)
        {
            int floors = Mathf.Max(1, b.maxLevels);
            b.wood = Mathf.Max(b.wood, 120 + rooms * 40 + floors * 30);
            b.plaster = Mathf.Max(b.plaster, 120 + rooms * 50 + floors * 30);
            b.glass = Mathf.Max(b.glass, 20 + rooms * 6);
            b.roofTile = Mathf.Max(b.roofTile, 90 + rooms * 30);
        }
    }

    /// <summary>The client's own words about the last result (no numbers).</summary>
    public string ClientWords()
    {
        if (!HasResult) return "";
        if (!LastPassed)
        {
            var missing = LastResult != null ? LastResult.FirstFailedMustHave() : null;
            return missing != null ? "We can't move in yet: " + missing.label.ToLowerInvariant() + "."
                                   : "It's close, but it isn't the home we pictured yet.";
        }
        return BriefGenerator.Verdict(lastMaxScore > 0 ? (float)lastScore / lastMaxScore : 0f);
    }

    public string VerdictText()
    {
        if (!HasResult) return "";
        if (!LastPassed)
        {
            var missing = LastResult != null ? LastResult.FirstFailedMustHave() : null;
            if (missing != null) return missing.label + ": " + (string.IsNullOrEmpty(missing.reason) ? missing.actual : missing.reason);
            return $"The client is only {lastScore}% satisfied; {EvaluationConfig.Active.passThreshold:0}% is needed.";
        }
        if (IsWorkshop) return "Custom challenge completed.";
        float pct = lastMaxScore > 0 ? (float)lastScore / lastMaxScore : 0f;
        return $"+{EarnedXP} XP / {CareerXP} total. " + BriefGenerator.Verdict(pct);
    }

    [Flags] public enum Trophy
    {
        FirstHome = 1, Excellence = 2, Daylight = 4, Budget = 8, AllClients = 16,
        BackToBack = 32, PersonalBest = 64, Thrifty = 128
    }
    const string TrophyKey = "career.trophies";
    const string LastClientKey = "career.lastAcceptedClient";
    public static Trophy Trophies => (Trophy)PlayerPrefs.GetInt(TrophyKey, 0);
    public Trophy NewTrophies { get; private set; }

    Trophy UpdateClientStreak()
    {
        int previous = PlayerPrefs.GetInt(LastClientKey, -1);
        if (previous >= 0 && Trophies == 0)
        {
            PlayerPrefs.DeleteKey(LastClientKey);
            PlayerPrefs.Save();
            previous = -1;
        }
        if (IsTutorial) return 0;
        int next = LastPassed ? LevelIndex : -1;
        if (next == previous) return 0;
        PlayerPrefs.SetInt(LastClientKey, next);
        PlayerPrefs.Save();
        return previous >= 0 && LastPassed ? Trophy.BackToBack : 0;
    }

    void RecordTrophies(Trophy bonuses)
    {
        Trophy previous = Trophies;
        Trophy earned = Trophy.FirstHome | bonuses;
        if (lastScore >= lastMaxScore * 0.9f) earned |= Trophy.Excellence;
        int remaining = LastResult != null ? LastResult.budget - LastResult.cost : Current.budget - grid.ComputeTotalCost();
        if (remaining > 0 && remaining <= Current.budget / 100) earned |= Trophy.Budget;
        // every finished room has a window to the outside (interior windows don't count)
        var rooms = LastResult != null ? LastResult.rooms.FindAll(r => r.habitable) : new List<RoomReport>();
        if (rooms.Count > 0 && rooms.TrueForAll(r => r.attributes.exteriorWindows > 0)) earned |= Trophy.Daylight;
        bool all = true;
        for (int i = 1; i < Levels.Length; i++) all &= PeekLevel(i).passed;
        if (all) earned |= Trophy.AllClients;
        NewTrophies = earned & ~previous;
        if (NewTrophies == 0) return;
        PlayerPrefs.SetInt(TrophyKey, (int)(previous | earned));
        PlayerPrefs.Save();
    }

    void Persist()
    {
        if (!StoryActive || LevelIndex < 0) return;
        var s = new MissionSave
        {
            difficulty = difficulty, passedCurrent = passedCurrent, passedEver = passedCurrent,
            bestLevelXP = bestLevelXP, hasBrief = Current != null, brief = Current, bestScore = bestScore, bestMax = bestMax,
            bestRank = bestRank, bestStars = bestStars, hasPassingBest = hasPassingBest,
        };
        File.WriteAllText(SavePathFor(LevelIndex), JsonUtility.ToJson(s, true));
    }
}
