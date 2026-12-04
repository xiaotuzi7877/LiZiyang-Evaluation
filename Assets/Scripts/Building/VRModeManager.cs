using System.Collections;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UnityEngine.XR.Management;

/// <summary>
/// VR front end for the builder. Two phases:
/// <list type="bullet">
/// <item><b>Tabletop (build)</b>: the XR Origin is scaled up, so the house reads as a
/// miniature model at waist height, seen from above like the desktop iso camera.
/// The world itself is never scaled, so all grid maths stays untouched.</item>
/// <item><b>Walk (interior)</b>: the rig returns to 1:1 inside the house and the XRI
/// Starter locomotion (move / turn / teleport / gravity) takes over.</item>
/// </list>
/// Bootstraps itself when the scene has an XR Origin and an XR loader is running;
/// without a headset the XR Origin is switched off and the desktop iso camera is used.
///
/// Controls — right trigger: build (same as a click/tap) · right grip: cancel ·
/// A: rotate · B: confirm · left menu: switch build / walk.
/// Tabletop only — left stick: pan · right stick ←/→: orbit 90° · right stick ↑/↓: zoom ·
/// X / Y: level down / up · right stick click: recenter · left stick click: furniture catalog.
/// </summary>
public class VRModeManager : MonoBehaviour
{
    public static VRModeManager Instance { get; private set; }
    public static bool Active => Instance != null && Instance.isActiveAndEnabled;

    /// <summary>Recording branch: editor-only "headset view without a headset" (the VR layout
    /// with a still camera at standing height), to check what the player will see.</summary>
    public const string SimulateKey = "uikea.debug.simulateVR";
    public static bool Simulated { get; private set; }

    [Header("Tabletop (build phase)")]
    public float startScale = 18f;
    public float minScale = 4f;
    public float maxScale = 40f;
    [Tooltip("Height of the model above the real floor, in player metres.")]
    public float tableHeight = 0.75f;
    [Tooltip("Horizontal distance from the head to the model centre, in player metres.")]
    public float viewDistance = 0.9f;
    const float EyeAboveTable = 0.55f; // player metres from the eyes down to the model
    public float zoomRate = 1.2f;
    [Tooltip("Pan speed in player metres per second.")]
    public float panSpeed = 0.6f;
    public float stickDeadzone = 0.25f;

    [Header("UI panel (rig space, player metres)")]
    public Vector3 uiLocalPos = new Vector3(-0.34f, 1.15f, 0.72f);
    public float uiYaw = -25f;
    public float uiPitch = 10f;
    public float uiWidth = 1.1f;

    XROrigin origin;
    Transform rig;
    Camera xrCam;
    GameObject locomotion;
    CharacterController rigCC;
    NearFarInteractor rightRay;
    Transform rightHand;
    readonly List<(CurveInteractionCaster caster, float baseDistance)> casters = new();
    readonly List<(CurveVisualController line, float maxLen, float rest)> lines = new();
    float camNear, camFar;

    GridSystem grid;
    BuildManager bm;
    WalkController walk;

    bool tabletop;
    float scale = 1f;
    Vector3 pivot;
    float pivotLevelY;
    bool orbitLatched;

    InputAction trigger, grip, leftStick, rightStick, rightStickClick, catalogToggle, btnA, btnB, btnX, btnY, menu;

    // ---------------------------------------------------------------- bootstrap

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        // Runs after the scene's Awake but before any Start, so BuildManager /
        // WalkController see the headset camera when they cache Camera.main.
        var o = FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
        if (o == null || Instance != null) return;

        var mgr = XRGeneralSettings.Instance != null ? XRGeneralSettings.Instance.Manager : null;
        bool xrRunning = mgr != null && mgr.activeLoader != null;
        Simulated = !xrRunning && Application.isEditor && PlayerPrefs.GetInt(SimulateKey, 0) == 1;
        if (!xrRunning && !Simulated)
        {
            o.gameObject.SetActive(false); // desktop: keep the iso camera as the only camera
            return;
        }
        new GameObject("VRModeManager").AddComponent<VRModeManager>().Init(o);
    }

    void Init(XROrigin o)
    {
        Instance = this;
        origin = o;
        rig = o.transform;
        o.gameObject.SetActive(true);
        xrCam = o.Camera;
        camNear = xrCam.nearClipPlane;
        camFar = xrCam.farClipPlane;

        // Retire the desktop camera(s) so Camera.main resolves to the headset.
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None))
            if (c != xrCam && c.CompareTag("MainCamera")) c.gameObject.SetActive(false);

        var loc = rig.Find("Locomotion");
        locomotion = loc != null ? loc.gameObject : null;
        rigCC = o.GetComponent<CharacterController>();

        foreach (var nf in o.GetComponentsInChildren<NearFarInteractor>(true))
            if (nf.handedness == InteractorHandedness.Right || (rightRay == null && nf.name.Contains("Right")))
                rightRay = nf;
        var rh = FindChildRecursive(rig, "Right Controller");
        rightHand = rh != null ? rh : (rightRay != null ? rightRay.transform : null);

        foreach (var c in o.GetComponentsInChildren<CurveInteractionCaster>(true))
            casters.Add((c, c.castDistance));
        // the rays: straight, always drawn, and sized with the rig (a 3 mm line seen by an
        // 18x giant is a hair; a 10 m line is half a metre)
        foreach (var v in o.GetComponentsInChildren<CurveVisualController>(true))
        {
            v.lineDynamicsMode = LineDynamicsMode.Traditional;
            foreach (var lp in new[] { v.noValidHitProperties, v.uiHitProperties, v.uiPressHitProperties, v.selectHitProperties, v.hoverHitProperties })
                if (lp != null) lp.smoothlyCurveLine = false;
            lines.Add((v, v.maxVisualCurveDistance, v.restingVisualLineLength));
        }

        CreateActions();
    }

    void CreateActions()
    {
        trigger = Button("<XRController>{RightHand}/{TriggerButton}");
        grip = Button("<XRController>{RightHand}/{GripButton}");
        btnA = Button("<XRController>{RightHand}/{PrimaryButton}");
        btnB = Button("<XRController>{RightHand}/{SecondaryButton}");
        btnX = Button("<XRController>{LeftHand}/{PrimaryButton}");
        btnY = Button("<XRController>{LeftHand}/{SecondaryButton}");
        menu = Button("<XRController>{LeftHand}/{MenuButton}");
        rightStickClick = Button("<XRController>{RightHand}/{Primary2DAxisClick}");
        catalogToggle = Button("<XRController>{LeftHand}/{Primary2DAxisClick}");
        leftStick = new InputAction(type: InputActionType.Value, binding: "<XRController>{LeftHand}/{Primary2DAxis}", expectedControlType: "Vector2");
        rightStick = new InputAction(type: InputActionType.Value, binding: "<XRController>{RightHand}/{Primary2DAxis}", expectedControlType: "Vector2");
        leftStick.Enable();
        rightStick.Enable();
    }

    static InputAction Button(string path)
    {
        var a = new InputAction(type: InputActionType.Button, binding: path);
        a.Enable();
        return a;
    }

    void Start()
    {
        grid = FindFirstObjectByType<GridSystem>();
        bm = FindFirstObjectByType<BuildManager>();
        walk = FindFirstObjectByType<WalkController>();

        pivot = grid != null
            ? grid.transform.position + new Vector3(grid.width * grid.cellSize * 0.5f, 0f, grid.height * grid.cellSize * 0.5f)
            : rig.position;
        pivotLevelY = pivot.y;
        scale = startScale;
        BeginTabletop();
        StartCoroutine(SetupWorldSpaceUI());
        StartCoroutine(RecenterWhenTracked());
    }

    /// <summary>On the first frame the headset pose is not tracked yet (head at the rig
    /// origin, facing its forward), so the first recenter put the model and the panel
    /// wherever the play-area origin happened to face. Do it again once tracking is live.</summary>
    IEnumerator RecenterWhenTracked()
    {
        if (Simulated)
        {
            var c = xrCam.transform;
            float offsetY = c.parent != null && c.parent != rig ? c.parent.localPosition.y : 0f;
            c.localPosition = new Vector3(0f, 1.6f - offsetY, 0f); // eyes 1.6 m above the rig floor
            c.localRotation = Quaternion.Euler(25f, 0f, 0f);         // glancing down at the table
        }
        float giveUp = Time.unscaledTime + 4f;
        while (!Simulated && Time.unscaledTime < giveUp && xrCam.transform.localPosition.sqrMagnitude < 0.04f)
            yield return null;
        yield return new WaitForSecondsRealtime(0.4f); // let the pose settle
        if (tabletop && DemoDirector.Running)
        {
            var v = Views[view]; // demo: start in the first fixed view, not the build scale
            scale = v.scale; eyeAbove = v.eye; viewDist = v.dist;
        }
        if (tabletop) Recenter(true);
        PlacePanel(true);
    }

    void OnDestroy()
    {
        foreach (var a in new[] { trigger, grip, leftStick, rightStick, rightStickClick, catalogToggle, btnA, btnB, btnX, btnY, menu })
            a?.Dispose();
        if (Instance == this) Instance = null;
    }

    // ---------------------------------------------------------------- phases

    /// <summary>Build phase: giant rig over a miniature house.</summary>
    public void BeginTabletop()
    {
        tabletop = true;
        if (locomotion != null) locomotion.SetActive(false);
        if (rigCC != null) rigCC.enabled = false;
        Recenter();
    }

    /// <summary>Interior phase: 1:1 rig standing on <paramref name="floorPoint"/>.</summary>
    public void BeginWalk(Vector3 floorPoint)
    {
        tabletop = false;
        SetScale(1f);
        PlaceHead(floorPoint, floorPoint.y);
        if (rigCC != null) rigCC.enabled = true;
        if (locomotion != null) locomotion.SetActive(true);
    }

    /// <summary>The rig root (feet) — WalkController exposes this as the walker.</summary>
    public Transform RigTransform => rig;

    /// <summary>Recording demo: bring the model and the panel back in front of the player.</summary>
    public void RecenterModel() { if (tabletop) Recenter(); }

    // ---- recording demo: fixed viewpoints, switched with a stick flick
    //      (model scale, eyes above the storey floor and horizontal distance, in player metres)
    static readonly (string name, float scale, float eye, float dist)[] Views =
    {
        // the house centre stays 35–50° below the horizon: looking much further down at the
        // floor can lose headset tracking
        ("Table view", 12f, 0.55f, 0.75f),    // ~36° down
        ("Top-down view", 10f, 0.85f, 0.72f), // ~50° down, smaller: the whole floor plan
        ("Close-up view", 5f, 1.25f, 1.55f),  // ~39° down: into the rooms, the client large
    };
    int view;
    float eyeAbove = EyeAboveTable, viewDist = -1f;
    bool viewLatched;
    Vector3? lastHeadLocal;
    float relayoutAt;

    public string ViewName => Views[view].name;

    /// <summary>Recording demo: aim every view at this point (the house, not the plot).</summary>
    public void FocusModel(Vector3 center)
    {
        if (!tabletop) return;
        pivot = new Vector3(center.x, pivot.y, center.z);
        SetView(view);
    }

    public void SetView(int i)
    {
        view = (i % Views.Length + Views.Length) % Views.Length;
        scale = Views[view].scale;
        eyeAbove = Views[view].eye;
        viewDist = Views[view].dist;
        if (tabletop) Recenter();
    }

    /// <summary>Put the model straight in front of the player at table height.</summary>
    void Recenter() => Recenter(false);

    /// <summary>Recording demo: turn the rig about the head so the player faces world +Z,
    /// the plot's axis (the house front). Everything after that is placed along the plot's
    /// axes, never along wherever the head happens to point.</summary>
    void AlignFacing()
    {
        float headYaw = xrCam.transform.eulerAngles.y;
        rig.RotateAround(xrCam.transform.position, Vector3.up, -headYaw);
    }

    void Recenter(bool alignFacing)
    {
        SyncPivotToLevel();
        SetScale(scale);
        // demo: views are laid out along the plot's axes (the head's yaw made every Next / Fix
        // swing the model toward the panel the player was looking at, a little further each time)
        if (DemoDirector.Running && alignFacing) AlignFacing();
        float headYaw = xrCam.transform.eulerAngles.y;
        Vector3 fwd = DemoDirector.Running ? Vector3.forward : Quaternion.Euler(0f, headYaw, 0f) * Vector3.forward;
        // the table top sits a fixed distance below the eyes, whatever height the headset
        // reports (floor or device tracking origin, sitting or standing)
        float eyeAboveRig = xrCam.transform.position.y - rig.position.y;
        float floorY = pivot.y + eyeAbove * scale - eyeAboveRig;
        if (eyeAboveRig < 0.3f * scale && !DemoDirector.Running) floorY = pivot.y - tableHeight * scale; // not tracked yet (the demo lays out again once it is)
        PlaceHead(pivot - fwd * ((viewDist >= 0f ? viewDist : viewDistance) * scale), floorY);
        PlacePanel(true);
    }

    // ---------------------------------------------------------------- panel placement

    RectTransform panelRt;
    bool panelFollowing, lastMenuPhase = true;

    /// <summary>Head yaw and position in rig space (the panel lives in rig space).</summary>
    void HeadInRig(out float yaw, out Vector3 pos)
    {
        var local = Quaternion.Inverse(rig.rotation) * xrCam.transform.rotation;
        yaw = local.eulerAngles.y;
        pos = rig.InverseTransformPoint(xrCam.transform.position); // through the Camera Offset
    }

    // before a level starts the panel is the main menu: straight ahead, nothing else to see
    bool MenuPhase => bm == null || !bm.SessionStarted;

    Vector3 PanelSpot(float yaw, Vector3 head) =>
        new Vector3(head.x, 0f, head.z)
        + Quaternion.Euler(0f, yaw, 0f) * (MenuPhase ? new Vector3(0f, 0f, 1.2f) : new Vector3(uiLocalPos.x, 0f, uiLocalPos.z))
        + Vector3.up * (MenuPhase ? head.y - 0.1f : Mathf.Max(0.9f, head.y - (DemoDirector.Running ? 0.08f : 0.2f))); // above the model, which sits 0.55 m below the eyes

    Quaternion PanelRot(float yaw) => MenuPhase ? Quaternion.Euler(0f, yaw, 0f) : Quaternion.Euler(uiPitch, yaw + uiYaw, 0f);

    /// <summary>Front-left of where the player is looking (not of the play-area origin).
    /// <paramref name="snap"/>: jump there; otherwise glide (used when it is left behind).</summary>
    void PlacePanel(bool snap)
    {
        if (panelRt == null || handPanel) return;
        HeadInRig(out float yaw, out Vector3 head);
        if (DemoDirector.Running) yaw = -rig.eulerAngles.y; // demo: fixed along the plot's axes, not the head
        var pos = PanelSpot(yaw, head);
        var rot = PanelRot(yaw);
        float k = snap ? 1f : 1f - Mathf.Exp(-3f * Time.unscaledDeltaTime);
        panelRt.localPosition = Vector3.Lerp(panelRt.localPosition, pos, k);
        panelRt.localRotation = Quaternion.Slerp(panelRt.localRotation, rot, k);
    }

    // ---- recording demo: the panel is a book held in the left hand
    Transform leftHand;
    GameObject leftInteractor;
    bool handPanel;
    const float HandPanelWidth = 0.55f; // player metres

    void HoldPanelInLeftHand()
    {
        if (leftHand == null)
        {
            leftHand = FindChildRecursive(rig, "Left Controller");
            foreach (var nf in origin.GetComponentsInChildren<NearFarInteractor>(true))
                if (nf.handedness == InteractorHandedness.Left) leftInteractor = nf.gameObject;
        }
        // the left ray would poke the book it holds: the right hand is the only pointer
        if (leftInteractor != null && leftInteractor.activeSelf) leftInteractor.SetActive(false);

        bool tracked = leftHand != null && leftHand.gameObject.activeInHierarchy && leftHand.localPosition.sqrMagnitude > 0.0001f;
        if (!tracked)
        {
            if (handPanel) { handPanel = false; panelRt.localScale = Vector3.one * (uiWidth / 1600f); PlacePanel(true); }
            return; // no left hand (simulated headset): the panel stays where it was laid out
        }
        float unit = HandPanelWidth / 1600f;
        // rig space throughout (the rig is scaled; the panel lives in it)
        Vector3 hand = rig.InverseTransformPoint(leftHand.position);
        Vector3 head = rig.InverseTransformPoint(xrCam.transform.position);
        Vector3 toHead = head - hand; toHead.y = 0f;
        if (toHead.sqrMagnitude < 1e-6f) toHead = Vector3.back;
        // the book floats a little above the hand, tilted to face the eyes
        Vector3 centre = hand + Vector3.up * 0.16f + toHead.normalized * 0.02f;
        var rot = Quaternion.LookRotation(centre - head, Vector3.up);
        // the brief and the demo bar fill the right half of the canvas: put them over the hand
        Vector3 pos = centre - rot * Vector3.right * (400f * unit) - rot * Vector3.up * (20f * unit);
        if (!handPanel)
        {
            handPanel = true;
            panelRt.localScale = Vector3.one * unit;
            panelRt.localPosition = pos; panelRt.localRotation = rot;
            return;
        }
        // calm, not twitchy: ignore tremor, then ease toward the hand
        float dt = Time.unscaledDeltaTime;
        if ((panelRt.localPosition - pos).sqrMagnitude > 0.008f * 0.008f)
            panelRt.localPosition = Vector3.Lerp(panelRt.localPosition, pos, 1f - Mathf.Exp(-7f * dt));
        panelRt.localRotation = Quaternion.Slerp(panelRt.localRotation, rot, 1f - Mathf.Exp(-5f * dt));
    }

    void LateUpdate()
    {
        if (panelRt == null) return;
        if (DemoDirector.Running) { HoldPanelInLeftHand(); return; }
        // tag-along: when the player has turned well away from the panel, it slides back into view
        HeadInRig(out float yaw, out Vector3 head);
        var toPanel = panelRt.localPosition - head; toPanel.y = 0f;
        float off = Mathf.Abs(Mathf.DeltaAngle(yaw, Mathf.Atan2(toPanel.x, toPanel.z) * Mathf.Rad2Deg));
        if (off > 75f) panelFollowing = true;
        if (MenuPhase != lastMenuPhase) { lastMenuPhase = MenuPhase; panelFollowing = true; } // menu -> level: glide aside
        if (panelFollowing)
        {
            PlacePanel(false);
            if (Vector3.Distance(panelRt.localPosition, PanelSpot(yaw, head)) < 0.03f) panelFollowing = false;
        }
    }

    /// <summary>Move the rig so the head lands above <paramref name="headXZ"/> and the
    /// rig floor sits at <paramref name="floorY"/>.</summary>
    void PlaceHead(Vector3 headXZ, float floorY)
    {
        Vector3 headOffset = xrCam.transform.position - rig.position;
        headOffset.y = 0f;
        rig.position = new Vector3(headXZ.x - headOffset.x, floorY, headXZ.z - headOffset.z);
    }

    void SetScale(float s)
    {
        rig.localScale = Vector3.one * s;
        xrCam.nearClipPlane = camNear * s;
        xrCam.farClipPlane = camFar * Mathf.Max(1f, s);
        foreach (var (caster, baseDistance) in casters)
            if (caster != null) caster.castDistance = baseDistance * s;
        foreach (var (line, maxLen, rest) in lines)
        {
            if (line == null) continue;
            line.maxVisualCurveDistance = maxLen * s;
            line.restingVisualLineLength = rest * s;
            if (line.lineRenderer != null) line.lineRenderer.widthMultiplier = 1.6f * s;
        }
    }

    void SyncPivotToLevel()
    {
        if (grid == null || bm == null) return;
        float y = grid.transform.position.y + grid.LevelBaseY(bm.currentLevel);
        float dy = y - pivotLevelY;
        if (Mathf.Abs(dy) < 0.0001f) return;
        pivot.y += dy;
        pivotLevelY = y;
        rig.position += Vector3.up * dy; // ride up/down with the edited storey
    }

    // ---------------------------------------------------------------- input

    void Update()
    {
        if (GameUI.InteriorModalOpen) return;
        if (DemoDirector.Running)
        {
            // recording demo: fixed views of the model. Trigger clicks buttons and inspects rooms,
            // grip skips the tour, either stick left/right switches the view, stick click recenters.
            if (!tabletop) return;
            SyncPivotToLevel();
            // the headset lost and re-found tracking (it re-scans the room): the head pose jumps
            // and the house ends up at the player's feet or behind them. Lay it out again.
            var headNow = xrCam.transform.localPosition;
            if (lastHeadLocal.HasValue && (headNow - lastHeadLocal.Value).sqrMagnitude > 0.4f * 0.4f)
                relayoutAt = Time.unscaledTime + 0.5f;
            lastHeadLocal = headNow;
            if (relayoutAt > 0f && Time.unscaledTime >= relayoutAt) { relayoutAt = 0f; Recenter(true); }
            if (btnB.WasPressedThisFrame()) Recenter(true); // face the house again (a stick click moved the player by surprise)
            float sx = rightStick.ReadValue<Vector2>().x;
            float lx = leftStick.ReadValue<Vector2>().x;
            float flick = Mathf.Abs(sx) > Mathf.Abs(lx) ? sx : lx;
            if (Mathf.Abs(flick) > 0.7f && !viewLatched)
            {
                viewLatched = true;
                SetView(view + (flick > 0f ? 1 : -1));
                DemoDirector.Say("View: " + ViewName + "   (stick left / right to switch)");
            }
            else if (Mathf.Abs(flick) < 0.3f) viewLatched = false;
            return;
        }
        if (menu.WasPressedThisFrame() && walk != null && (bm == null || bm.SessionStarted))
            walk.Toggle(); // WalkController calls back into BeginWalk / BeginTabletop

        if (bm != null && bm.SessionStarted)
        {
            if (catalogToggle.WasPressedThisFrame() && GameUI.Instance != null)
                GameUI.Instance.ToggleCatalog(true);
            if (btnA.WasPressedThisFrame()) bm.RotatePlacement();
            if (btnB.WasPressedThisFrame()) bm.ConfirmPlacement();
            if (grip.WasPressedThisFrame() && bm.ShowPlacementControls) bm.CancelPlacement();
        }

        if (!tabletop) return;

        float dt = Time.deltaTime;

        if (bm != null && bm.SessionStarted)
        {
            if (btnX.WasPressedThisFrame()) bm.StepLevel(-1);
            if (btnY.WasPressedThisFrame()) bm.StepLevel(1);
        }
        SyncPivotToLevel();

        if (rightStickClick.WasPressedThisFrame()) Recenter();

        // Right stick ←/→: orbit 90° around the model (instant snap = comfortable).
        Vector2 rs = rightStick.ReadValue<Vector2>();
        if (Mathf.Abs(rs.x) > 0.7f && !orbitLatched)
        {
            rig.RotateAround(pivot, Vector3.up, rs.x > 0f ? -90f : 90f);
            orbitLatched = true;
        }
        else if (Mathf.Abs(rs.x) < 0.3f) orbitLatched = false;

        // Right stick ↑/↓: zoom = rescale the rig around the model centre.
        if (Mathf.Abs(rs.y) > stickDeadzone && Mathf.Abs(rs.y) > Mathf.Abs(rs.x))
        {
            float newScale = Mathf.Clamp(scale * Mathf.Exp(-rs.y * zoomRate * dt), minScale, maxScale);
            float k = newScale / scale;
            if (!Mathf.Approximately(k, 1f))
            {
                rig.position = pivot + (rig.position - pivot) * k;
                scale = newScale;
                SetScale(scale);
            }
        }

        // Left stick: pan, relative to where the head is facing.
        Vector2 ls = leftStick.ReadValue<Vector2>();
        if (ls.sqrMagnitude > stickDeadzone * stickDeadzone)
        {
            Quaternion yawRot = Quaternion.Euler(0f, xrCam.transform.eulerAngles.y, 0f);
            Vector3 delta = yawRot * new Vector3(ls.x, 0f, ls.y) * (panSpeed * scale * dt);
            rig.position += delta;
            pivot += delta;
        }
    }

    /// <summary>Build pointer for BuildManager: right-hand ray + trigger.
    /// <paramref name="overUI"/> is true while the ray is on the menu panel.</summary>
    public bool TryGetBuildPointer(out Ray ray, out bool press, out bool pressedNow,
        out bool releasedNow, out bool cancelNow, out bool overUI)
    {
        ray = default;
        press = trigger.IsPressed();
        pressedNow = trigger.WasPressedThisFrame();
        releasedNow = trigger.WasReleasedThisFrame();
        cancelNow = grip.WasPressedThisFrame();
        overUI = rightRay != null && rightRay.TryGetCurrentUIRaycastResult(out _);

        Transform o = rightRay != null && rightRay.curveOrigin != null ? rightRay.curveOrigin : rightHand;
        if (o == null || !o.gameObject.activeInHierarchy) return false;
        ray = new Ray(o.position, o.forward);
        return true;
    }

    // ---------------------------------------------------------------- UI

    /// <summary>GameUI builds a Screen Space Overlay canvas, which a headset can't
    /// show. Turn it into a panel floating front-left of the player and let the
    /// controller rays click it.</summary>
    IEnumerator SetupWorldSpaceUI()
    {
        yield return null; // GameUI.Start has created its canvas and EventSystem by now

        var canvasGo = GameObject.Find("GameCanvas");
        if (canvasGo != null)
        {
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = xrCam;
            var rt = (RectTransform)canvas.transform;
            rt.SetParent(rig, false);
            rt.sizeDelta = new Vector2(1600f, 900f); // GameUI's CanvasScaler reference resolution
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one * (uiWidth / 1600f);
            rt.localPosition = uiLocalPos;
            rt.localRotation = Quaternion.Euler(uiPitch, uiYaw, 0f);
            panelRt = rt;
            PlacePanel(true);
            if (canvasGo.GetComponent<TrackedDeviceGraphicRaycaster>() == null)
                canvasGo.AddComponent<TrackedDeviceGraphicRaycaster>();

            // Submit and client-choice controls share the wrist panel in VR.
            var brief = FindFirstObjectByType<ClientBriefPanel>();
            if (brief != null && brief.Canvas != null)
            {
                var panel = (RectTransform)brief.Canvas.transform;
                panel.SetParent(rt, false);
                panel.anchorMin = Vector2.zero;
                panel.anchorMax = Vector2.one;
                panel.offsetMin = panel.offsetMax = Vector2.zero;
                panel.localScale = Vector3.one;
                brief.Canvas.worldCamera = xrCam;
                brief.Canvas.overrideSorting = true;
                brief.Canvas.sortingOrder = 50;
                if (panel.GetComponent<TrackedDeviceGraphicRaycaster>() == null)
                    panel.gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
                // the panel hangs front-left: put the brief on its right side, nearest the view
                brief.SetPlacement(new Vector2(1f, 1f), new Vector2(-20f, -122f));
            }
        }

        var es = EventSystem.current;
        if (es != null && es.GetComponent<XRUIInputModule>() == null)
        {
            var old = es.GetComponent<InputSystemUIInputModule>();
            if (old != null) DestroyImmediate(old);
            var xrModule = es.gameObject.AddComponent<XRUIInputModule>();
            xrModule.enableXRInput = true;
            xrModule.enableMouseInput = true; // the desktop mirror stays clickable
        }
    }

    static Transform FindChildRecursive(Transform t, string name)
    {
        foreach (Transform c in t)
        {
            if (c.name == name) return c;
            var r = FindChildRecursive(c, name);
            if (r != null) return r;
        }
        return null;
    }
}
