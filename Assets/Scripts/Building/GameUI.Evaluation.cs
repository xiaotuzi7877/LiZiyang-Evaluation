using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// GameUI side of Client Briefs &amp; Evaluation: the live brief (from
/// EvaluationService), locate, operation feedback, first-time tips and the
/// submit flow  Confirm -> commit (frozen result, one payout) -> client tour
/// (skip / replay) -> report (back / collect / next).
/// </summary>
public partial class GameUI
{
    EvaluationService eval;
    SubmissionState submitState = SubmissionState.Idle;
    CommissionResult submitted;
    int submitPreviousXP;
    bool reportAnnounced, newClientInvite;
    readonly Dictionary<string, int> locateCycle = new Dictionary<string, int>();

    public enum SubmissionState { Idle, Confirming, Touring, Report }
    public SubmissionState SubmitState => submitState;

    void InitEvaluation()
    {
        eval = EvaluationService.Ensure();
        eval.Changed -= OnEvaluationChanged;
        eval.Changed += OnEvaluationChanged;
        RoomOverlay.Ensure();
    }

    /// <summary>Show the live result of the current job in the brief.</summary>
    void RefreshJobBrief()
    {
        if (clientBrief == null || mission == null || mission.Current == null || eval == null) return;
        var res = eval.Live ?? eval.Refresh();
        if (res == null) return;
        clientBrief.ShowCommission(mission.Current, res, submitState == SubmissionState.Touring);
    }

    /// <summary>The brief panel just opened (called by ShowBrief once it is visible).</summary>
    void OnBriefShown()
    {
        if (clientBrief == null || !clientBrief.Visible || mission == null || !mission.HasBrief || mission.Current == null) return;
        // a message raised before the brief opened sits mid-screen, over the panel: move it aside
        if (toastPanel != null && toastPanel.gameObject.activeSelf && !string.IsNullOrEmpty(toastText.text)) // (it switches itself off once faded)
            ShowToast(toastText.text);
        if (PlayerPrefs.GetInt("uikea.eval.tip.0", 0) == 1) return;
        StartCoroutine(Tip0AfterToast());
    }

    /// <summary>The level-start message sits mid-screen for a few seconds: let it go first,
    /// so the brief's tip is not drawn over it.</summary>
    System.Collections.IEnumerator Tip0AfterToast()
    {
        float start = Time.unscaledTime, giveUp = start + 7f;
        while (Time.unscaledTime < giveUp &&
               (Time.unscaledTime - start < 0.4f || // the toast fades in from 0
                (toastPanel != null && toastPanel.gameObject.activeSelf && toastGroup.alpha > 0.05f)))
            yield return null;
        if (clientBrief == null || !clientBrief.Visible) yield break;
        Tip(0, "Must-haves decide if the client accepts the house; wishes only raise satisfaction. Click a line to find it.",
            (t, s) => t.ShowBeside(() => clientBrief != null ? clientBrief.BriefAnchor : null, s));
    }

    // the service pushes changes; nothing to poll here any more
    void UpdateJobBrief() { }

    void OnEvaluationChanged(CommissionResult prev, CommissionResult cur)
    {
        if (cur == null) return;
        if (clientBrief != null && clientBrief.Visible && mission != null && mission.HasBrief) RefreshJobBrief();
        if (prev == null || submitState == SubmissionState.Touring) return;
        OperationFeedback(prev, cur);
    }

    /// <summary>Tell the player what their last edit did to the brief.</summary>
    void OperationFeedback(CommissionResult prev, CommissionResult cur)
    {
        var before = new Dictionary<string, RequirementResult>();
        foreach (var r in prev.requirements) before[r.id] = r;
        RequirementResult gained = null, lost = null;
        foreach (var r in cur.requirements)
        {
            if (!before.TryGetValue(r.id, out var p)) continue;
            if (r.pass && !p.pass && (gained == null || (r.MustHave && !gained.MustHave))) gained = r;
            if (!r.pass && p.pass && (lost == null || (r.MustHave && !lost.MustHave))) lost = r;
        }
        Vector3 at = gained != null && gained.focus.valid ? eval.WorldOf(gained.focus.level, gained.focus.cell)
                   : lost != null && lost.focus.valid ? eval.WorldOf(lost.focus.level, lost.focus.cell) : Vector3.zero;

        // 1-2: a requirement became met / broke
        if (lost != null)
        {
            ShowToast((lost.MustHave ? "Must-have lost: " : "Wish lost: ") + lost.label + ". " + lost.reason);
            if (FeedbackFX.I != null) FeedbackFX.I.Invalid(at);
        }
        else if (gained != null)
        {
            ShowToast((gained.MustHave ? "Must-have met: " : "Wish granted: ") + gained.label);
            if (FeedbackFX.I != null) FeedbackFX.I.Chime(at, gained.MustHave ? 1f : 1.25f);
            if (RoomOverlay.Instance != null && gained.focus.valid) RoomOverlay.Instance.Flash(gained.focus, true);
            var line = gained;
            Tip(2, "First line ticked! Red lines say what is still missing: click one and the camera shows you where.",
                (t, s) => t.ShowBeside(() => clientBrief != null ? clientBrief.RowRect(line.id) : null, s,
                                       line.focus.valid ? at + Vector3.up * 3f : (Vector3?)null));
        }
        // 3: every must-have is now met
        if (cur.mustMet == cur.mustTotal && prev.mustMet < prev.mustTotal)
        {
            ShowToast("Every must-have is met. Submit when you are happy with it.");
            if (FeedbackFX.I != null) FeedbackFX.I.Chime(at, 1.5f);
        }
        // 4: the money ran out
        if (cur.cost >= cur.budget && prev.cost < prev.budget)
            ShowToast($"Over the budget: ${cur.cost:N0} of ${cur.budget:N0}. The client wants money left.");
        // 5-6: a new room was recognised / a room changed its use
        var known = new Dictionary<int, string>();
        foreach (var r in prev.rooms) known[r.id * 8 + r.level] = r.type;
        foreach (var r in cur.rooms)
        {
            if (string.IsNullOrEmpty(r.type) || !r.habitable) continue;
            if (!known.TryGetValue(r.id * 8 + r.level, out var was) || string.IsNullOrEmpty(was))
            {
                ShowToast("Room recognised: " + r.label);
                FlashRoom(r);
                var above = eval.WorldOf(r.level, r.heart) + Vector3.up * 3.6f; // just over the room's label
                Tip(1, "A room counts once it is closed by walls (doors are fine), fully floored and has its core furniture inside.",
                    (t, s) => t.ShowAt(above, s));
                break;
            }
            if (was != r.type) { ShowToast($"This room now reads as a {RoomTypes.Name(r.type).ToLowerInvariant()}"); FlashRoom(r); break; }
        }
        // 7: satisfaction moved a full rank
        var cfg = EvaluationConfig.Active;
        if (cur.mustMet == cur.mustTotal && cfg.RankFor(cur.score) > cfg.RankFor(prev.score) && prev.mustMet == prev.mustTotal)
            ShowToast($"Satisfaction {cur.score}: rank {cfg.RankFor(cur.score)} if you submit now");
    }

    void FlashRoom(RoomReport r)
    {
        if (RoomOverlay.Instance != null) RoomOverlay.Instance.Flash(EvalFocus.At(r.level, r.heart, r.id, r.label), true);
        if (FeedbackFX.I != null) FeedbackFX.I.Chime(eval.WorldOf(r.level, r.heart), 1.15f);
    }

    /// <summary>One-time hint (stored in PlayerPrefs), shown in a pop-up next to the
    /// thing it explains (<paramref name="place"/>); in VR, or with nothing to point
    /// at, it falls back to the toast.</summary>
    void Tip(int id, string text, System.Action<TipCallout, string> place = null)
    {
        string key = "uikea.eval.tip." + id;
        if (PlayerPrefs.GetInt(key, 0) == 1) return;
        PlayerPrefs.SetInt(key, 1);
        PlayerPrefs.Save();
        if (place == null || VRModeManager.Active) { ShowToast("Tip: " + text); return; }
        place(TipCallout.Ensure(), text);
    }

    // ---------------------------------------------------------------- locate

    void LocateRequirement(RequirementResult r)
    {
        if (r == null) return;
        var spots = new List<EvalFocus>();
        foreach (var p in r.problems) if (p.valid) spots.Add(p);
        if (spots.Count == 0 && r.focus.valid) spots.Add(r.focus);
        if (spots.Count == 0 && r.kind == RuleKind.RoomCount && eval.Live != null)
        {
            // the room doesn't exist yet: point at a finished room with no use, the likely candidate
            foreach (var room in eval.Live.rooms)
                if (room.habitable && string.IsNullOrEmpty(room.type))
                {
                    var f0 = EvalFocus.At(room.level, room.heart, room.id, "This room has no use yet");
                    FocusOn(f0);
                    if (RoomOverlay.Instance != null) RoomOverlay.Instance.Flash(f0, false);
                    ShowToast("This room has no use yet. " + r.fix);
                    return;
                }
        }
        if (spots.Count == 0)
        {
            ShowToast(r.pass ? r.label + " - done." : r.reason + (string.IsNullOrEmpty(r.fix) ? "" : " " + r.fix));
            return;
        }
        locateCycle.TryGetValue(r.id, out int n);
        var f = spots[n % spots.Count];
        locateCycle[r.id] = n + 1;
        FocusOn(f);
        if (RoomOverlay.Instance != null) RoomOverlay.Instance.Flash(f, r.pass);
        string where = string.IsNullOrEmpty(f.label) ? "" : f.label + ": ";
        ShowToast(where + (r.pass ? r.label : (string.IsNullOrEmpty(r.reason) ? r.label : r.reason))
                  + (spots.Count > 1 ? $"  ({n % spots.Count + 1}/{spots.Count}, click again for the next)" : ""));
        if (studioAudio != null) studioAudio.Tap();
    }

    void FocusOn(EvalFocus f)
    {
        if (bm == null || eval == null) return;
        if (bm.currentLevel != f.level && (walkCtrl == null || !walkCtrl.Walking)) bm.StepLevel(f.level - bm.currentLevel);
        var iso = Camera.main != null ? Camera.main.GetComponent<IsoCameraController>() : null;
        if (iso != null && iso.pivot != null)
        {
            var w = eval.WorldOf(f.level, f.cell);
            var p = new Vector3(w.x, iso.pivot.position.y, w.z);
            // the brief covers the left of the screen: put the spot right of centre, clear of it
            var cam = Camera.main;
            if (clientBrief != null && clientBrief.Visible && cam.orthographic)
                p -= Vector3.ProjectOnPlane(cam.transform.right, Vector3.up).normalized * (0.3f * cam.orthographicSize * cam.aspect);
            iso.pivot.position = p;
        }
    }

    // ---------------------------------------------------------------- submit flow

    void SubmitMission()
    {
        if (mission == null || mission.Current == null || eval == null || submitState != SubmissionState.Idle) return;
        var preview = eval.Refresh();
        if (preview == null) return;
        submitState = SubmissionState.Confirming;
        if (studioAudio != null) studioAudio.Tap();
        clientBrief.AskSubmit(preview, mission.Current.persona ?? "the client", ConfirmSubmit, () =>
        {
            submitState = SubmissionState.Idle;
            if (studioAudio != null) studioAudio.Tap();
            ShowToast("Not submitted. Keep building; the brief stays live.");
        });
        if (TipCallout.Instance != null) TipCallout.Instance.ClearAll(); // build-phase tips would queue ahead of this one
        Tip(3, "Submitting is never final: build on and submit again; a better result pays only the difference.",
            (t, s) => t.ShowBeside(() => clientBrief != null ? clientBrief.ModalCard : null, s));
    }

    void ConfirmSubmit()
    {
        var frozen = eval.EvaluateForSubmit();
        if (frozen == null) { submitState = SubmissionState.Idle; return; }
        submitPreviousXP = mission.CareerXP;
        reportAnnounced = false;
        newClientInvite = frozen.passed && mission.HasNextLevel && !MissionManager.PeekLevel(mission.LevelIndex).passed;
        mission.Commit(frozen);                 // the only payout; the tour and report only read it
        submitted = frozen;
        clientBrief.SetVerdict(mission.VerdictText(), frozen.passed, mission.HasNextLevel);
        if (frozen.passed && !mission.IsWorkshop)
        {
            if (furnitureCatalog != null) furnitureCatalog.RefreshIfOpen();
            studioAudio.SetStage(mission.CareerXP);
        }
        PlayTour();
    }

    /// <summary>The client walks the house (NPC on the NavMesh when possible,
    /// the camera glide otherwise), then the report opens.</summary>
    void PlayTour()
    {
        submitState = SubmissionState.Touring;
        ShowBrief(false);
        var director = ClientTourDirector.Ensure();
        if (director.CanPlay(submitted))
        {
            ShowToast(VRModeManager.Active ? "The client is looking around. Right grip to skip." : "The client is looking around. Esc to skip.");
            director.Play(submitted, mission.Current, ShowSubmissionReport);
            if (TipCallout.Instance != null) TipCallout.Instance.ClearAll(); // build-phase tips are stale now
            if (ClientTourDirector.Active)
                Tip(4, VRModeManager.Active
                        ? "The client walks through and reacts room by room. Right grip skips; the report can replay the tour."
                        : "The client walks through and reacts room by room. Esc skips; the report can replay the tour.",
                    (t, s) => t.ShowAt(() => director.Npc != null ? director.Npc.transform : null, Vector3.up * 3.4f, s));
        }
        else if (TourCamera.Instance != null && !TourCamera.Active)
        {
            ShowToast("Tour: the client walks through your house. Click or Esc to skip.");
            TourCamera.Instance.Play(ShowSubmissionReport);
        }
        else ShowSubmissionReport();
    }

    void ShowSubmissionReport()
    {
        if (submitted == null) { submitState = SubmissionState.Idle; return; }
        submitState = SubmissionState.Report;
        toastUntil = Mathf.Min(toastUntil, Time.unscaledTime); // the tour's "Esc to skip" is stale: fade it out
        bool skipped = ClientTourDirector.Instance != null && ClientTourDirector.Instance.Skipped;
        if (skipped && studioAudio != null) studioAudio.Tap();
        if (toastPanel != null && toastPanel.gameObject.activeSelf)
            toastUntil = Mathf.Min(toastUntil, Time.unscaledTime); // the tour hint ("Esc to skip") is done: fade it out
        SetHudHidden(false);
        var res = submitted;
        string xp = null;
        if (mission.StoryActive)
            xp = res.passed
                ? (mission.EarnedXP > 0 ? $"+{mission.EarnedXP} XP  (${res.budget - res.cost:N0} left / ${MissionManager.BudgetPerXP})"
                                        : "No new XP: this does not beat your best result for the level.")
                : "No XP until the client accepts the house.";
        if (skipped) xp = (string.IsNullOrEmpty(xp) ? "" : xp + "\n") + "<size=80%><color=#C8BCA8>Tour skipped - Replay tour to watch the client.</color></size>";
        var buttons = new List<ClientBriefPanel.ReportButton>
        {
            new ClientBriefPanel.ReportButton("Back to build", () => { CloseReport(); ShowBrief(true); }),
            new ClientBriefPanel.ReportButton("Replay tour", () => { if (studioAudio != null) studioAudio.Tap(); clientBrief.CloseModal(); PlayTour(); }),
        };
        if (res.passed && mission.StoryActive)
            buttons.Add(new ClientBriefPanel.ReportButton(mission.HasNextLevel ? "Collect & next" : "Collect", () =>
            {
                CloseReport();
                ShowCareerResult(submitPreviousXP);
            }, true));
        clientBrief.ShowReport(res, mission.Current.persona, xp, mission.ClientWords(), buttons, !reportAnnounced);
        if (!reportAnnounced && studioAudio != null) studioAudio.PlayCue(CareerCue.Report);
        reportAnnounced = true;
    }

    void CloseReport()
    {
        clientBrief.CloseModal();
        submitState = SubmissionState.Idle;
    }
}
