using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

/// <summary>
/// Plays the client's walk-through after a submit. It only reads the frozen
/// CommissionResult (the verdict is already decided and paid): the client
/// walks from the street through the front door to each room they can reach,
/// reacts to it (too dark, too noisy, cramped, love it), complains about what
/// is missing (nowhere to sleep, can't get upstairs), and ends with the
/// verdict mood. Four flags change the route: it lingers and strolls in a room
/// it loves, hurries out of a dark one, searches back through the house when
/// there is no bedroom, and heads for the broken stairs when it can't go up. Esc skips; Replay simply plays it again.
/// </summary>
public class ClientTourDirector : MonoBehaviour
{
    public static ClientTourDirector Instance { get; private set; }
    public static bool Active => Instance != null && Instance.running;
    public ClientNPC Npc => npc;

    public float maxSeconds = 50f;
    NavMeshPath probe;

    bool running;
    Action onDone;
    ClientNPC npc;
    Coroutine routine;
    GridSystem grid;
    BuildManager bm;
    IsoCameraController iso;
    Vector3 pivotBefore;
    int levelBefore;

    public static ClientTourDirector Ensure()
    {
        if (Instance != null) return Instance;
        var host = EvaluationService.Ensure().gameObject;
        var c = host.GetComponent<ClientTourDirector>();
        return c != null ? c : host.AddComponent<ClientTourDirector>();
    }

    void Awake() => Instance = this;

    /// <summary>The NPC tour needs a front door, flat-screen play (VR keeps the
    /// short camera tour) and a NavMesh that bakes.</summary>
    public bool CanPlay(CommissionResult res)
    {
        if (res == null) return false; // VR too: the client walks through the tabletop model
        grid = FindAnyObjectByType<GridSystem>();
        return grid != null && Camera.main != null;
    }

    public void Play(CommissionResult res, Brief brief, Action done)
    {
        if (running) Finish();
        Skipped = false;
        onDone = done;
        probe ??= new NavMeshPath();
        bm = FindAnyObjectByType<BuildManager>();
        iso = Camera.main != null ? Camera.main.GetComponent<IsoCameraController>() : null;
        var space = new SpaceAnalysis(grid, EvaluationConfig.Active, brief != null ? brief.styleTags : null);
        if (!HouseNavMesh.Build(space)) { Finish(); return; }
        if (iso != null && iso.pivot != null) pivotBefore = iso.pivot.position;
        if (!VRModeManager.Active) TakeCamera(); // never move the headset camera
        levelBefore = bm != null ? bm.currentLevel : 0;
        if (GameUI.Instance != null) GameUI.Instance.SetHudHidden(true);
        if (bm != null) bm.SnapReveal();
        running = true;
        routine = StartCoroutine(Tour(res, space));
    }

    /// <summary>Skip the rest of the tour (Esc does the same).</summary>
    /// <summary>True when the last tour was cut short by the player (Esc / Skip).</summary>
    public bool Skipped { get; private set; }

    public void Skip() { if (running) { Skipped = true; Finish(); } }

    static InputAction vrSkip;

    void Update()
    {
        if (!running) return;
        var kb = Keyboard.current;
        if (kb != null && kb.escapeKey.wasPressedThisFrame) Skip();
        if (VRModeManager.Active)
        {
            if (vrSkip == null)
            {
                vrSkip = new InputAction(type: InputActionType.Button, binding: "<XRController>{RightHand}/{GripButton}");
                vrSkip.Enable();
            }
            if (vrSkip.WasPressedThisFrame()) Skip(); // right grip skips in the headset
        }
    }

    // ---- follow camera: a steep perspective view so the client is visible inside rooms
    Camera cam;
    bool camWasOrtho;
    float camFov;
    Vector3 camPos;
    Quaternion camRot;
    float camYaw;

    void TakeCamera()
    {
        cam = Camera.main;
        if (cam == null) return;
        camWasOrtho = cam.orthographic; camFov = cam.fieldOfView;
        camPos = cam.transform.position; camRot = cam.transform.rotation;
        camYaw = cam.transform.eulerAngles.y;
        if (iso != null) iso.enabled = false;
        cam.orthographic = false;
        cam.fieldOfView = 50f;
    }

    void ReleaseCamera()
    {
        if (cam == null) return;
        cam.orthographic = camWasOrtho; cam.fieldOfView = camFov;
        cam.transform.SetPositionAndRotation(camPos, camRot);
        if (iso != null) iso.enabled = true;
        cam = null;
    }

    void LateUpdate()
    {
        if (!running || npc == null) return;
        var p = npc.transform.position;
        if (cam != null)
        {
            var rot = Quaternion.Euler(72f, camYaw, 0f);
            var want = p + Vector3.up * 0.8f - rot * Vector3.forward * 8.5f;
            cam.transform.position = Vector3.Lerp(cam.transform.position, want, 1f - Mathf.Exp(-4f * Time.deltaTime));
            cam.transform.rotation = Quaternion.Slerp(cam.transform.rotation, rot, 1f - Mathf.Exp(-4f * Time.deltaTime));
        }
        // the revealed storeys follow the client's floor
        if (bm != null && grid != null)
        {
            int level = Mathf.Clamp(Mathf.FloorToInt((grid.transform.InverseTransformPoint(p).y + 0.3f) / grid.wallHeight), 0, grid.maxLevels - 1);
            if (level != bm.currentLevel) bm.StepLevel(level - bm.currentLevel);
        }
    }

    Vector3 World(Vector3 local) => grid.transform.TransformPoint(local);

    IEnumerator Tour(CommissionResult res, SpaceAnalysis space)
    {
        float start = Time.time;
        var cfg = EvaluationConfig.Active;
        npc = ClientNPC.Spawn(World(space.SpawnLocal), new Color(0.85f, 0.45f, 0.30f));
        npc.Say("Let's see my new home!", ClientNPC.Mood.Curious, 2.8f);
        yield return Pause(2.2f); // the camera glides in first: let the opening line be seen

        // rooms to visit: typed, reachable rooms, nearest first
        var visit = new List<SpaceRoom>();
        foreach (var r in space.rooms) if (r.habitable && r.reachable && r.hasInteraction) visit.Add(r);
        var pos = npc.transform.position;
        var ordered = new List<SpaceRoom>();
        while (visit.Count > 0 && ordered.Count < 9)
        {
            int best = 0; float bd = float.MaxValue;
            for (int i = 0; i < visit.Count; i++)
            {
                var w = World(visit[i].interactionLocal);
                float d = (w - pos).sqrMagnitude + Mathf.Abs(w.y - pos.y) * 20f; // finish a floor before climbing
                if (d < bd) { bd = d; best = i; }
            }
            ordered.Add(visit[best]);
            pos = World(visit[best].interactionLocal);
            visit.RemoveAt(best);
        }

        var visited = new List<Vector3>();
        foreach (var room in ordered)
        {
            if (Time.time - start > maxSeconds) break;
            var heart = World(space.CellCenterLocal(room.level, room.heart));
            // stand near the middle of the room (visible from above), else at the interaction point
            var spot = World(room.interactionLocal);
            if (NavMesh.SamplePosition(heart, out var mid, grid.cellSize * 0.75f, NavMesh.AllAreas)
                && NavMesh.CalculatePath(npc.transform.position, mid.position, NavMesh.AllAreas, probe)
                && probe.status == NavMeshPathStatus.PathComplete) spot = mid.position;
            yield return WalkTo(spot);
            npc.Agent.speed = WalkSpeed; // a hurried exit lasts one leg
            visited.Add(npc.transform.position);
            var flags = FlagsFor(room, cfg);
            npc.LookAt(heart);
            React(room, cfg);
            if (FeedbackFX.I != null) FeedbackFX.I.Chime(npc.transform.position, Reaction(room, cfg) >= ClientNPC.Mood.Happy && Reaction(room, cfg) <= ClientNPC.Mood.Delighted ? 1.3f : 0.8f);
            if (flags.lovesRoom)
            {
                // flag "I love this room!": lingers and strolls to the far side of the room to take it in
                yield return Pause(0.9f);
                if (FarSpot(space, room, out var far)) yield return WalkTo(far);
                npc.LookAt(null); // back to the player, beaming
                yield return Pause(1.8f);
            }
            else if (flags.tooDark)
            {
                // flag "too dark": doesn't stay; hurries on to the next room
                yield return Pause(0.8f);
                npc.Agent.speed = WalkSpeed * 1.7f;
            }
            else
            {
                yield return Pause(0.7f);
                npc.LookAt(null); // turns back to the player
                yield return Pause(1.0f);
            }
            npc.LookAt(null);
        }
        npc.Agent.speed = WalkSpeed;

        // what the client could not find
        var stairs = res.requirements.Find(r => r.kind == RuleKind.StairsConnect && !r.pass);
        if (stairs != null)
        {
            StairReport bad = space.stairs.Find(s => !string.IsNullOrEmpty(s.problem));
            if (bad != null && space.Reached(bad.piece.level, bad.entry.x * 4 + 1, bad.entry.y * 4 + 1))
                yield return WalkTo(World(space.CellCenterLocal(bad.piece.level, bad.entry)));
            npc.Say("I can't get upstairs!", ClientNPC.Mood.Upset, 2f);
            if (FeedbackFX.I != null) FeedbackFX.I.Invalid(npc.transform.position);
            yield return Pause(2f);
        }
        var sleep = res.requirements.Find(r => r.kind == RuleKind.RoomCount && r.id == "rooms.bedroom" && !r.pass);
        if (sleep != null)
        {
            // flag "nowhere to sleep": goes back through the rooms looking for a bed
            npc.Say("Is there a bedroom somewhere?", ClientNPC.Mood.Curious, 1.6f);
            for (int i = visited.Count - 2, n = 0; i >= 0 && n < 2 && Time.time - start < maxSeconds; i--, n++)
            {
                yield return WalkTo(visited[i]);
                npc.LookAt(npc.transform.position + Quaternion.Euler(0, n == 0 ? 60f : -60f, 0) * npc.transform.forward * 2f); // glances around
                yield return Pause(0.7f);
                npc.LookAt(null);
            }
            npc.Say("Where would I sleep?", ClientNPC.Mood.Upset, 2f);
            if (FeedbackFX.I != null) FeedbackFX.I.Invalid(npc.transform.position);
            yield return Pause(2f);
        }
        else
        {
            var missing = res.FirstFailedMustHave();
            if (missing != null && missing.kind != RuleKind.StairsConnect)
            {
                npc.Say(Short(missing), ClientNPC.Mood.Upset, 2.2f);
                yield return Pause(2.2f);
            }
        }

        // verdict: face the camera; hearts scale with satisfaction, rain when refused
        npc.LookAt(null); // faces the player for the verdict
        if (res.passed)
            npc.Say(res.stars >= 3 ? "I love it! Perfect!" : res.stars == 2 ? "This is lovely, thank you!" : "It works for us. Thanks!",
                res.stars >= 3 ? ClientNPC.Mood.Delighted : ClientNPC.Mood.Happy, 2.6f, res.satisfaction / 60f);
        else
            npc.Say("Not quite what we asked for...", ClientNPC.Mood.Upset, 2.6f, 1.5f);
        if (FeedbackFX.I != null) FeedbackFX.I.Chime(npc.transform.position, res.passed ? 1.5f : 0.6f);
        yield return Pause(2.6f);
        Finish();
    }

    static float WalkSpeed => DemoDirector.Running ? 3.2f : 1.6f; // recording demo: a brisker tour
    static WaitForSeconds Pause(float s) => new WaitForSeconds(DemoDirector.Running ? s * 0.7f : s);

    /// <summary>The client's per-room flags. Each one has a visible cue (bubble,
    /// face, particles, sound) and changes how the client moves through the house.</summary>
    struct RoomFlags { public bool tooDark, lovesRoom; }

    static RoomFlags FlagsFor(SpaceRoom r, EvaluationConfig cfg)
    {
        var a = r.attributes;
        bool dark = a.brightness < cfg.tooDarkBelow;
        return new RoomFlags { tooDark = dark, lovesRoom = !dark && Reaction(r, cfg) == ClientNPC.Mood.Delighted };
    }

    /// <summary>The reachable point of the room farthest from where the client stands.</summary>
    bool FarSpot(SpaceAnalysis space, SpaceRoom room, out Vector3 far)
    {
        far = default;
        float best = (grid.cellSize * 1.2f) * (grid.cellSize * 1.2f);
        bool found = false;
        var from = npc.transform.position;
        foreach (var c in room.cells)
        {
            var w = World(space.CellCenterLocal(room.level, c));
            float d = (w - from).sqrMagnitude;
            if (d <= best || !NavMesh.SamplePosition(w, out var hit, grid.cellSize * 0.5f, NavMesh.AllAreas)) continue;
            if (!NavMesh.CalculatePath(from, hit.position, NavMesh.AllAreas, probe) || probe.status != NavMeshPathStatus.PathComplete) continue;
            best = d; far = hit.position; found = true;
        }
        return found;
    }

    static string Short(RequirementResult r) =>
        r.label.Length <= 38 ? "Missing: " + r.label.ToLowerInvariant() : "Something important is missing...";

    IEnumerator WalkTo(Vector3 target)
    {
        var agent = npc.Agent;
        if (agent == null || !agent.isOnNavMesh) yield break;
        if (NavMesh.SamplePosition(target, out var hit, 1f, NavMesh.AllAreas)) target = hit.position;
        if (!agent.SetDestination(target)) yield break;
        float t0 = Time.time, lastMove = Time.time;
        Vector3 last = npc.transform.position;
        while (Time.time - t0 < 14f)
        {
            // the agent settles a little short of the sampled point (its radius): close enough counts,
            // or every leg ended on the 2.5 s "stuck" timeout below
            if (!agent.pathPending && agent.remainingDistance <= agent.stoppingDistance + 0.25f) break;
            if ((npc.transform.position - last).sqrMagnitude > 0.01f) { last = npc.transform.position; lastMove = Time.time; }
            if (Time.time - lastMove > 2.5f) break; // stuck: move on
            yield return null;
        }
    }

    static ClientNPC.Mood Reaction(SpaceRoom r, EvaluationConfig cfg)
    {
        var a = r.attributes;
        var def = RoomTypes.Get(r.type);
        if (a.brightness < cfg.tooDarkBelow || (def != null && def.quiet && a.noise > cfg.quietRoomLimit) || r.freeShare < cfg.crampedFreeShare)
            return ClientNPC.Mood.Unhappy;
        if (string.IsNullOrEmpty(r.type)) return ClientNPC.Mood.Curious;
        return a.QualityIndex(a.style >= 0) >= 70f ? ClientNPC.Mood.Delighted : ClientNPC.Mood.Happy;
    }

    void React(SpaceRoom r, EvaluationConfig cfg)
    {
        var a = r.attributes;
        var def = RoomTypes.Get(r.type);
        string name = string.IsNullOrEmpty(r.type) ? "room" : RoomTypes.Name(r.type).ToLowerInvariant();
        if (a.brightness < cfg.tooDarkBelow) npc.Say("It's too dark in here.", ClientNPC.Mood.Unhappy);
        else if (def != null && def.quiet && a.noise > cfg.quietRoomLimit) npc.Say("Too noisy to rest...", ClientNPC.Mood.Unhappy);
        else if (r.freeShare < cfg.crampedFreeShare) npc.Say("A bit cramped.", ClientNPC.Mood.Unhappy);
        else if (string.IsNullOrEmpty(r.type)) npc.Say("What is this room for?", ClientNPC.Mood.Curious);
        else if (a.QualityIndex(a.style >= 0) >= 70f) npc.Say($"I love this {name}!", ClientNPC.Mood.Delighted, 2f, a.QualityIndex(true) / 70f);
        else npc.Say($"A nice {name}.", ClientNPC.Mood.Happy);
    }

    void Finish()
    {
        if (routine != null) StopCoroutine(routine);
        routine = null;
        if (npc != null) Destroy(npc.gameObject);
        npc = null;
        HouseNavMesh.Clear();
        if (running)
        {
            ReleaseCamera();
            if (iso != null && iso.pivot != null) iso.pivot.position = pivotBefore;
            if (bm != null && bm.currentLevel != levelBefore) bm.StepLevel(levelBefore - bm.currentLevel);
        }
        running = false;
        var cb = onDone;
        onDone = null;
        cb?.Invoke();
    }
}
