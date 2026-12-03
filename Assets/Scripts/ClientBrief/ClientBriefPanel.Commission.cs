using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Commission view of the Client Brief panel: the current job's structured
/// brief (client, background, must-haves, wishes) ticked live from the shared
/// evaluator, with a locate action on every line, plus the submit confirmation
/// and the result report. Everything shown here comes from one CommissionResult.
/// </summary>
public partial class ClientBriefPanel
{
    public Action<RequirementResult> onLocate;

    /// <summary>True while the confirm dialog or the report covers the screen
    /// (building input pauses meanwhile).</summary>
    public static bool ModalOpen { get; private set; }

    /// <summary>Where a tip about the brief should point: the panel, or its collapsed tab.</summary>
    public RectTransform BriefAnchor =>
        panel != null && panel.gameObject.activeInHierarchy ? panel
        : briefTab != null && briefTab.gameObject.activeInHierarchy ? briefTab : null;

    /// <summary>The checklist line of requirement <paramref name="id"/> while the brief is open.</summary>
    public RectTransform RowRect(string id) =>
        panel != null && panel.gameObject.activeInHierarchy ? FindDeep(panel, "Locate_" + id) : null;

    /// <summary>The card of the open submit / report dialog.</summary>
    public RectTransform ModalCard => modal != null ? modal.Find("Card") as RectTransform : null;

    Brief jobBrief;
    CommissionResult jobResult;
    string jobSignature;
    bool submitBusy;

    static readonly Color WarmPanel = new Color(0.17f, 0.15f, 0.13f, 0.94f);
    static readonly Color WarmLine = new Color(1f, 0.86f, 0.62f, 0.16f);
    static readonly Color Accent = new Color(0.96f, 0.62f, 0.30f);
    static readonly Color SoftText = new Color(0.80f, 0.77f, 0.72f);
    static readonly Color RowHover = new Color(1f, 0.85f, 0.6f, 0.10f);

    public bool ShowsCommission => jobBrief != null;

    /// <summary>Show (or update) the current job. Rebuilds only when something
    /// the player can see changed.</summary>
    public void ShowCommission(Brief brief, CommissionResult res, bool busy = false)
    {
        if (brief == null || res == null) { ClearCommission(); return; }
        string sig = Signature(brief, res) + busy;
        bool newJob = jobBrief != brief;
        if (newJob) { verdictText = null; verdictPassed = canAdvance = false; }
        jobBrief = brief;
        jobResult = res;
        submitBusy = busy;
        if (sig == jobSignature && !newJob) return;
        jobSignature = sig;

        // which lines just changed state (not on a new job: nothing "changed" there)
        var changed = new List<(string id, bool nowMet)>();
        if (newJob) lastPass.Clear();
        foreach (var r in res.requirements)
        {
            if (lastPass.TryGetValue(r.id, out bool was) && was != r.pass) changed.Add((r.id, r.pass));
            lastPass[r.id] = r.pass;
        }
        if (built) BuildPanel();
        if (panel != null && isActiveAndEnabled)
            foreach (var (id, nowMet) in changed)
            {
                var row = FindDeep(panel, "Locate_" + id);
                if (row != null) StartCoroutine(GlowRow(row, nowMet));
            }
    }

    readonly Dictionary<string, bool> lastPass = new Dictionary<string, bool>();

    static RectTransform FindDeep(Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<RectTransform>(true))
            if (t.name == name) return t;
        return null;
    }

    /// <summary>A line that just became met glows green, one that broke glows red,
    /// with an accent bar at its left edge; both fade out in about a second.</summary>
    static System.Collections.IEnumerator GlowRow(RectTransform row, bool good)
    {
        var c = good ? new Color(0.45f, 0.85f, 0.55f) : new Color(0.95f, 0.45f, 0.40f);
        var glow = NewGlow(row, "Glow", Vector2.zero, Vector2.one);
        var edge = NewGlow(row, "GlowEdge", Vector2.zero, new Vector2(0, 1));
        edge.rectTransform.sizeDelta = new Vector2(4, 0);
        edge.rectTransform.pivot = new Vector2(0, 0.5f);
        const float dur = 1.3f;
        for (float t = 0f; t < dur; t += Time.unscaledDeltaTime)
        {
            if (glow == null) yield break;
            float k = t / dur;
            float a = k < 0.15f ? k / 0.15f : 1f - (k - 0.15f) / 0.85f; // quick rise, slow fade
            glow.color = new Color(c.r, c.g, c.b, 0.30f * a);
            edge.color = new Color(c.r, c.g, c.b, a);
            yield return null;
        }
        if (glow != null) Destroy(glow.gameObject);
        if (edge != null) Destroy(edge.gameObject);
    }

    static Image NewGlow(RectTransform parent, string name, Vector2 min, Vector2 max)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = min; rt.anchorMax = max;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        var img = go.AddComponent<Image>();
        img.raycastTarget = false;
        img.color = Color.clear;
        return img;
    }

    public void ClearCommission()
    {
        if (jobBrief == null) return;
        jobBrief = null;
        jobResult = null;
        jobSignature = null;
        lastPass.Clear();
        if (built) BuildPanel();
    }

    static string Signature(Brief b, CommissionResult r)
    {
        var sb = new System.Text.StringBuilder(b.title).Append('|').Append(r.satisfaction.ToString("0")).Append('|').Append(r.cost);
        foreach (var q in r.requirements) sb.Append('|').Append(q.id).Append(q.pass).Append(q.progress).Append(q.actual).Append(q.reason);
        return sb.ToString();
    }

    // ---------------------------------------------------------------- panel

    void BuildCommissionPanel()
    {
        panel = NewUI("ClientBriefPanel", Canvas.transform);
        panel.anchorMin = panel.anchorMax = panel.pivot = panelAnchor;
        panel.anchoredPosition = panelOffset;
        panel.gameObject.AddComponent<Image>().color = WarmPanel;
        float width = Mathf.Max(panelSize.x, 560f);
        var res = jobResult;
        var b = jobBrief;

        float y = -14;
        var tag = NewText("Tag", panel, "UIKEA / CLIENT BRIEF  -  CURRENT JOB", 14, Accent, ref y, 20);
        tag.characterSpacing = 4; tag.raycastTarget = false;
        var title = NewText("ClientName", panel, b.title, 26, TitleColor, ref y, 36);
        title.fontStyle = FontStyles.Bold; title.raycastTarget = false;
        if (!string.IsNullOrEmpty(b.background))
        {
            var bg = Wrapped(panel, "Background", b.background, 15, SoftText, ref y, width - 40);
            bg.fontStyle = FontStyles.Italic;
        }

        // status strip: the numbers the report will use
        y -= 6;
        string sat = res.mustMet < res.mustTotal ? $"{res.score}" : $"{res.score} ({Preview(res)})";
        var strip = NewText("Status", panel,
            $"<color=#F5A04D>MUST-HAVES</color> {res.mustMet}/{res.mustTotal}     <color=#F5A04D>WISHES</color> {res.prefMet}/{res.prefTotal}     <color=#F5A04D>SATISFACTION</color> {sat}",
            16, TitleColor, ref y, 26);
        strip.raycastTarget = false;
        // the same counter the original panel had, for players used to it
        counterLabel = strip;
        var barBg = NewUI("ProgressBar", panel);
        barBg.anchorMin = new Vector2(0, 1); barBg.anchorMax = new Vector2(1, 1); barBg.pivot = new Vector2(0, 1);
        barBg.offsetMin = new Vector2(20, y - 6); barBg.offsetMax = new Vector2(-20, y);
        barBg.gameObject.AddComponent<Image>().color = BarBgColor;
        barFill = NewUI("Fill", barBg);
        barFill.anchorMin = Vector2.zero; barFill.anchorMax = new Vector2(Mathf.Clamp01(res.satisfaction / 100f), 1);
        barFill.offsetMin = barFill.offsetMax = Vector2.zero;
        barFill.gameObject.AddComponent<Image>().color = res.mustMet == res.mustTotal ? MetColor : Accent;
        y -= 12;

        // requirement list
        float listTop = y;
        var viewport = NewUI("RequirementList", panel);
        viewport.anchorMin = new Vector2(0, 1); viewport.anchorMax = new Vector2(1, 1); viewport.pivot = new Vector2(0.5f, 1);
        viewport.gameObject.AddComponent<RectMask2D>();
        viewport.gameObject.AddComponent<Image>().color = Color.clear;
        var content = NewUI("Content", viewport);
        content.anchorMin = new Vector2(0, 1); content.anchorMax = new Vector2(1, 1); content.pivot = new Vector2(0.5f, 1);
        content.offsetMin = content.offsetMax = Vector2.zero;

        float ly = 0;
        met.Clear(); rowLabels.Clear(); rowPoints.Clear();
        Section(content, "MUST-HAVE  -  the client refuses the house without these", ref ly);
        foreach (var r in res.requirements) if (r.MustHave) Row(content, r, ref ly, width);
        if (res.prefTotal > 0)
        {
            ly -= 6;
            Section(content, "WISHES  -  raise satisfaction", ref ly);
            foreach (var r in res.requirements) if (!r.MustHave) Row(content, r, ref ly, width);
        }
        float contentH = -ly;
        // the panel must end above the build toolbar: about 610 px from the top of the
        // 720-high reference canvas, minus where the list starts and the ~150 px footer
        float roomForList = 600f + panelOffset.y - (-listTop) - (string.IsNullOrEmpty(verdictText) ? 120f : 160f);
        float viewH = Mathf.Min(contentH, Mathf.Clamp(roomForList, 110f, 300f));
        content.sizeDelta = new Vector2(0, contentH);
        viewport.offsetMin = new Vector2(0, listTop - viewH);
        viewport.offsetMax = new Vector2(0, listTop);
        var scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.content = content; scroll.viewport = viewport; scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 28;
        y = listTop - viewH - 4;
        if (contentH > viewH + 1)
        {
            float hy = y;
            var more = NewText("ScrollHint", panel, "scroll for more", 13, SoftText, ref hy, 18);
            more.alignment = TextAlignmentOptions.MidlineRight; more.raycastTarget = false;
        }
        var hint = NewText("LocateHint", panel, "Click a line to see where it is in the house.", 13, SoftText, ref y, 18);
        hint.raycastTarget = false;

        // budget: the rule is "money left", so say it in those words
        int left = res.budget - res.cost;
        var money = NewText("Budget", panel,
            left > 0 ? $"Spent ${res.cost:N0} of ${res.budget:N0}  -  <color=#8CD9B3>${left:N0} left</color>  (each ${MissionManager.BudgetPerXP} left = 1 XP)"
                     : $"Spent ${res.cost:N0} of ${res.budget:N0}  -  <color=#E8908A>keep some money left</color>",
            15, TextColor, ref y, 24);
        money.raycastTarget = false;

        // footer: submit state, next level, verdict
        y -= 8;
        float rowY = y;
        bool ready = res.mustMet == res.mustTotal;
        scoreLabel = NewText("Score", panel, submitBusy ? "Client is touring the house..."
                : ready ? "<color=#8CD9B3>Ready to hand over</color>"
                : $"<color=#E8908A>{res.mustTotal - res.mustMet} must-have(s) missing</color>", 17, TitleColor, ref y, 34);
        scoreLabel.raycastTarget = false;
        var submit = FooterButton("SubmitButton", "Submit", 20, rowY, 120,
            ready ? new Color(0.30f, 0.55f, 0.42f, 0.95f) : new Color(0.55f, 0.40f, 0.25f, 0.95f), () => { if (!submitBusy) onSubmit?.Invoke(); });
        submit.GetComponent<Button>().interactable = !submitBusy;
        nextLevelButton = FooterButton("NextLevelButton", "Next Level", 150, rowY, 130, ButtonColor * 2f,
            () => onNextLevel?.Invoke()).gameObject;
        y -= 4;
        verdictLabel = NewText("Verdict", panel, "", 16, MetColor, ref y, string.IsNullOrEmpty(verdictText) ? 4 : 40);
        verdictLabel.fontStyle = FontStyles.Italic;
        verdictLabel.alignment = TextAlignmentOptions.TopLeft;
        verdictLabel.raycastTarget = false;
        ApplyVerdict();

        panel.sizeDelta = new Vector2(width, -y + 16);
        panel.gameObject.SetActive(visible);
        ShowBriefPanel(); // collapses behind the "Client brief" tab while the catalog is open
    }

    static string Preview(CommissionResult r) =>
        (r.score >= EvaluationConfig.Active.passThreshold ? EvaluationConfig.Active.RankFor(r.score).ToString() : "below pass");

    void Section(RectTransform parent, string text, ref float y)
    {
        var s = NewText("Section", parent, text, 13, Accent, ref y, 22);
        s.fontStyle = FontStyles.Bold; s.characterSpacing = 2; s.raycastTarget = false;
    }

    void Row(RectTransform parent, RequirementResult r, ref float y, float width)
    {
        float top = y;
        string mark = r.pass ? "<color=#8CD9B3>[x]</color>" : (r.MustHave ? "<color=#E8908A>[!]</color>" : "<color=#C9B89A>[  ]</color>");
        float rowTop = y;
        var label = NewText("Req_" + r.id, parent, $"{mark} {r.label}", 17, r.pass ? MetColor : TextColor, ref y, 26);
        label.raycastTarget = false;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.rectTransform.offsetMax = new Vector2(-90, label.rectTransform.offsetMax.y); // room for the progress column
        if (!string.IsNullOrEmpty(r.progress))
        {
            var prog = NewText("Progress", parent, r.progress, 16, r.pass ? MetColor : new Color(0.91f, 0.56f, 0.54f), ref rowTop, 26);
            prog.alignment = TextAlignmentOptions.MidlineRight;
            prog.textWrappingMode = TextWrappingModes.NoWrap;
            prog.overflowMode = TextOverflowModes.Ellipsis;
            prog.rectTransform.offsetMin = new Vector2(-100, prog.rectTransform.offsetMin.y);
            prog.rectTransform.anchorMin = new Vector2(1, 1);
            prog.raycastTarget = false;
        }
        met.Add(r.pass); rowLabels.Add(label); rowPoints.Add(r.progress ?? "");
        if (!r.pass && !string.IsNullOrEmpty(r.reason))
        {
            string fix = string.IsNullOrEmpty(r.fix) ? "" : "  <color=#F5C98A>Fix: " + r.fix + "</color>";
            var why = Wrapped(parent, "Why", r.reason + fix, 14, new Color(0.93f, 0.66f, 0.60f), ref y, width - 70, 38f);
            why.raycastTarget = false;
        }
        y -= 4;
        // the whole row is the locate button
        var hit = NewUI("Locate_" + r.id, parent);
        hit.anchorMin = new Vector2(0, 1); hit.anchorMax = new Vector2(1, 1); hit.pivot = new Vector2(0.5f, 1);
        hit.offsetMin = new Vector2(10, y); hit.offsetMax = new Vector2(-10, top);
        hit.SetAsFirstSibling();
        var img = hit.gameObject.AddComponent<Image>();
        img.color = Color.clear;
        var btn = hit.gameObject.AddComponent<Button>();
        var cb = btn.colors; cb.normalColor = Color.clear; cb.highlightedColor = RowHover; cb.pressedColor = RowHover * 2f;
        cb.selectedColor = Color.clear; cb.colorMultiplier = 1; btn.colors = cb;
        btn.targetGraphic = img;
        btn.onClick.AddListener(() => onLocate?.Invoke(r));
    }

    TextMeshProUGUI Wrapped(RectTransform parent, string name, string text, float size, Color color, ref float y, float width, float indent = 20f)
    {
        float probe = 0;
        var t = NewText(name, parent, text, size, color, ref probe, 10);
        t.textWrappingMode = TextWrappingModes.Normal;
        t.alignment = TextAlignmentOptions.TopLeft;
        float h = Mathf.Ceil(t.GetPreferredValues(text, width - indent, 0).y) + 2;
        var rt = t.rectTransform;
        rt.offsetMin = new Vector2(indent, y - h); rt.offsetMax = new Vector2(-20, y);
        y -= h;
        return t;
    }

    // ---------------------------------------------------------------- modal cards

    RectTransform modal;

    RectTransform OpenModal(string name, Vector2 size)
    {
        CloseModal();
        modal = NewUI(name, Canvas.transform);
        modal.anchorMin = Vector2.zero; modal.anchorMax = Vector2.one; modal.offsetMin = modal.offsetMax = Vector2.zero;
        // its own canvas above every HUD layer, so nothing else can be clicked meanwhile
        var mc = modal.gameObject.AddComponent<Canvas>();
        mc.overrideSorting = true;
        mc.sortingOrder = 500;
        modal.gameObject.AddComponent<GraphicRaycaster>();
        if (Canvas.renderMode == RenderMode.WorldSpace) // VR: the brief hangs in the world, rays must reach the dialog too
        {
            mc.worldCamera = Canvas.worldCamera;
            modal.gameObject.AddComponent<UnityEngine.XR.Interaction.Toolkit.UI.TrackedDeviceGraphicRaycaster>();
        }
        modal.gameObject.AddComponent<Image>().color = new Color(0.05f, 0.04f, 0.03f, 0.55f); // swallows clicks
        var card = NewUI("Card", modal);
        card.anchorMin = card.anchorMax = card.pivot = new Vector2(0.5f, 0.5f);
        card.sizeDelta = size;
        card.gameObject.AddComponent<Image>().color = WarmPanel;
        var stripe = NewUI("Stripe", card);
        stripe.anchorMin = new Vector2(0, 1); stripe.anchorMax = new Vector2(1, 1); stripe.pivot = new Vector2(0.5f, 1);
        stripe.sizeDelta = new Vector2(0, 5);
        stripe.gameObject.AddComponent<Image>().color = Accent;
        ModalOpen = true;
        if (isActiveAndEnabled) StartCoroutine(PopIn(card));
        return card;
    }

    /// <summary>The report plays out: bars fill one by one while the satisfaction
    /// counts up, then the rank lands and the earned stars pop in with rising chimes.
    /// Any frame can be the last (card closed): everything ends at the final state.</summary>
    System.Collections.IEnumerator RevealReport(CommissionResult res, TMP_Text sat, string finalSat,
        RectTransform rank, List<Image> stars, List<(RectTransform fill, float target)> fills)
    {
        string tail = finalSat.Substring(finalSat.IndexOf('/') - 1); // " / 100     Must-haves ..."
        foreach (var f in fills) f.fill.anchorMax = new Vector2(0, 1);
        rank.localScale = Vector3.zero;
        var earned = new List<Color>();
        foreach (var st in stars) { earned.Add(st.color); st.color = new Color(1, 1, 1, 0.15f); }

        const float perBar = 0.22f;
        float barsDur = perBar * Mathf.Max(1, fills.Count);
        for (float t = 0f; t < barsDur; t += Time.unscaledDeltaTime)
        {
            if (sat == null) yield break;
            for (int i = 0; i < fills.Count; i++)
            {
                float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - i * perBar) / (perBar * 1.6f)));
                fills[i].fill.anchorMax = new Vector2(fills[i].target * k, 1);
            }
            sat.text = "Satisfaction " + Mathf.RoundToInt(res.score * Mathf.Clamp01(t / barsDur)) + tail;
            yield return null;
        }
        if (sat == null) yield break;
        foreach (var f in fills) f.fill.anchorMax = new Vector2(f.target, 1);
        sat.text = finalSat;

        // the rank lands with a small overshoot
        for (float t = 0f; t < 0.3f; t += Time.unscaledDeltaTime)
        {
            if (rank == null) yield break;
            float k = t / 0.3f;
            rank.localScale = Vector3.one * (k < 0.7f ? Mathf.Lerp(1.6f, 0.92f, k / 0.7f) : Mathf.Lerp(0.92f, 1f, (k - 0.7f) / 0.3f));
            yield return null;
        }
        if (rank == null) yield break;
        rank.localScale = Vector3.one;

        for (int i = 0; i < stars.Count; i++)
        {
            if (stars[i] == null) yield break;
            stars[i].color = earned[i];
            if (i < res.stars)
            {
                if (FeedbackFX.I != null) FeedbackFX.I.Chime(Vector3.zero, 1f + 0.18f * i);
                var rt = stars[i].rectTransform;
                for (float t = 0f; t < 0.18f && rt != null; t += Time.unscaledDeltaTime)
                {
                    rt.localScale = Vector3.one * (1f + 0.6f * Mathf.Sin(Mathf.PI * t / 0.18f));
                    yield return null;
                }
                if (rt != null) rt.localScale = Vector3.one;
            }
        }
    }

    /// <summary>Short fade + scale-in (brief panel and dialogs).</summary>
    static System.Collections.IEnumerator PopIn(RectTransform p)
    {
        if (p == null) yield break;
        var g = p.GetComponent<CanvasGroup>();
        if (g == null) g = p.gameObject.AddComponent<CanvasGroup>(); // not ??: Unity's fake null
        const float dur = 0.16f;
        for (float t = 0f; t < dur && p != null; t += Time.unscaledDeltaTime)
        {
            float k = Mathf.SmoothStep(0f, 1f, t / dur);
            g.alpha = k;
            p.localScale = Vector3.one * (0.96f + 0.04f * k);
            yield return null;
        }
        if (p == null) yield break;
        g.alpha = 1f;
        p.localScale = Vector3.one;
    }

    public void CloseModal()
    {
        if (modal != null) Destroy(modal.gameObject);
        modal = null;
        ModalOpen = false;
    }

    RectTransform CardButton(RectTransform card, string text, float x, float width, Color color, Action onClick)
    {
        var b = NewUI("Button_" + text, card);
        b.anchorMin = b.anchorMax = b.pivot = new Vector2(0.5f, 0);
        b.anchoredPosition = new Vector2(x, 22);
        b.sizeDelta = new Vector2(width, 40);
        b.gameObject.AddComponent<Image>().color = color;
        b.gameObject.AddComponent<Button>().onClick.AddListener(() => onClick?.Invoke());
        float by = 0;
        var label = NewText("Label", b, text, 18, TitleColor, ref by, 40);
        label.rectTransform.offsetMin = new Vector2(0, -40); label.rectTransform.offsetMax = Vector2.zero;
        label.alignment = TextAlignmentOptions.Center; label.fontStyle = FontStyles.Bold; label.raycastTarget = false;
        return b;
    }

    /// <summary>Submit step 1: say what will happen, Confirm or Cancel.</summary>
    public void AskSubmit(CommissionResult preview, string client, Action confirm, Action cancel)
    {
        var card = OpenModal("SubmitConfirm", new Vector2(560, 300));
        float y = -22;
        Wrapped(card, "Title", "Hand the house over to " + client + "?", 24, TitleColor, ref y, 520).fontStyle = FontStyles.Bold;
        y -= 6;
        string body;
        if (preview.mustMet == preview.mustTotal)
            body = $"All {preview.mustTotal} must-haves are met. Expected satisfaction <b>{preview.score}</b> "
                 + $"({(preview.score >= EvaluationConfig.Active.passThreshold ? "rank " + EvaluationConfig.Active.RankFor(preview.score) : "below the pass mark of " + EvaluationConfig.Active.passThreshold)}).";
        else
        {
            var first = preview.FirstFailedMustHave();
            body = $"<color=#E8908A>{preview.mustTotal - preview.mustMet} must-have(s) are not met</color>, so the client will not accept it yet.\n"
                 + $"First problem: {first.label}. {first.reason}";
        }
        body += "\n\nThe client walks through the house, then gives the verdict. You can keep building afterwards; a later, better result only pays the difference.";
        Wrapped(card, "Body", body, 16, TextColor, ref y, 520);
        CardButton(card, "Cancel", -100, 160, ButtonColor * 2.5f, () => { CloseModal(); cancel?.Invoke(); });
        CardButton(card, "Submit", 100, 160, new Color(0.30f, 0.55f, 0.42f, 0.95f), () => { CloseModal(); confirm?.Invoke(); });
    }

    public struct ReportButton
    {
        public string label; public Action action; public bool primary;
        public ReportButton(string l, Action a, bool p = false) { label = l; action = a; primary = p; }
    }

    /// <summary>Submit step 3: the frozen result as a report card.</summary>
    public void ShowReport(CommissionResult res, string client, string xpLine, string clientWords, List<ReportButton> buttons, bool newlyReady = false)
    {
        var card = OpenModal("CommissionReport", new Vector2(720, 560));
        float y = -22;
        var tag = NewText("Tag", card, newlyReady ? "COMMISSION REPORT  /  READY" : "COMMISSION REPORT", 14, Accent, ref y, 20);
        tag.characterSpacing = 4;
        if (newlyReady && isActiveAndEnabled) StartCoroutine(StampReport(tag));
        NewText("Title", card, res.title, 24, TitleColor, ref y, 34).fontStyle = FontStyles.Bold;

        // verdict + rank + stars
        float top = y;
        var verdict = NewText("Verdict", card, res.passed ? "ACCEPTED" : "NOT ACCEPTED YET", 30,
            res.passed ? MetColor : new Color(0.95f, 0.55f, 0.50f), ref y, 44);
        verdict.fontStyle = FontStyles.Bold;
        var satText = NewText("Satisfaction", card, $"Satisfaction {res.score} / 100     Must-haves {res.mustMet}/{res.mustTotal}     Wishes {res.prefMet}/{res.prefTotal}",
            16, TextColor, ref y, 26);
        float ry = top + 6;
        var rank = NewText("Rank", card, res.RankText, 64, res.passed ? Accent : SoftText, ref ry, 72);
        rank.alignment = TextAlignmentOptions.MidlineRight; rank.fontStyle = FontStyles.Bold;
        rank.rectTransform.offsetMax = new Vector2(-130, rank.rectTransform.offsetMax.y);
        var stars = new List<Image>();
        for (int i = 0; i < 3; i++)
        {
            var star = NewUI("Star" + i, card);
            star.anchorMin = star.anchorMax = new Vector2(1, 1); star.pivot = new Vector2(0.5f, 0.5f);
            star.anchoredPosition = new Vector2(-96 + i * 30, top - 38);
            star.sizeDelta = new Vector2(18, 18);
            star.localRotation = Quaternion.Euler(0, 0, 45);
            var img = star.gameObject.AddComponent<Image>();
            img.color = i < res.stars ? Accent : new Color(1, 1, 1, 0.15f);
            stars.Add(img);
        }
        if (!string.IsNullOrEmpty(clientWords))
            Wrapped(card, "Words", $"{client}: “{clientWords}”", 16, TitleColor, ref y, 680).fontStyle = FontStyles.Italic;

        // breakdown bars
        var fills = new List<(RectTransform fill, float target)>();
        y -= 6;
        foreach (var line in res.breakdown)
        {
            float lineY = y;
            NewText("Line_" + line.name, card, $"{line.name}", 15, SoftText, ref y, 22).raycastTarget = false;
            var bar = NewUI("Bar", card);
            bar.anchorMin = new Vector2(0, 1); bar.anchorMax = new Vector2(0, 1); bar.pivot = new Vector2(0, 1);
            bar.anchoredPosition = new Vector2(260, lineY - 7); bar.sizeDelta = new Vector2(300, 8);
            bar.gameObject.AddComponent<Image>().color = BarBgColor;
            var fill = NewUI("Fill", bar);
            fill.anchorMin = Vector2.zero; fill.anchorMax = new Vector2(line.max > 0 ? Mathf.Clamp01(line.earned / line.max) : 0, 1);
            fills.Add((fill, fill.anchorMax.x));
            fill.offsetMin = fill.offsetMax = Vector2.zero;
            fill.gameObject.AddComponent<Image>().color = Accent;
            float vy = lineY;
            var v = NewText("Value", card, $"{line.earned:0.0} / {line.max:0}", 15, TextColor, ref vy, 22);
            v.alignment = TextAlignmentOptions.MidlineRight;
        }

        // what to fix (failed lines, must-haves first)
        var failed = res.requirements.FindAll(r => !r.pass);
        failed.Sort((a, b) => b.MustHave.CompareTo(a.MustHave));
        if (failed.Count > 0)
        {
            y -= 6;
            NewText("FixTitle", card, res.passed ? "Could be better:" : "To fix before the client accepts:", 15, Accent, ref y, 22);
            for (int i = 0; i < Mathf.Min(3, failed.Count); i++)
                Wrapped(card, "Fail", (failed[i].MustHave ? "[!] " : "[  ] ") + failed[i].label + " - " + failed[i].reason, 14,
                    failed[i].MustHave ? new Color(0.93f, 0.66f, 0.60f) : SoftText, ref y, 680);
            if (failed.Count > 3) NewText("More", card, $"...and {failed.Count - 3} more in the brief.", 14, SoftText, ref y, 20);
        }
        if (!string.IsNullOrEmpty(xpLine)) { y -= 4; NewText("XP", card, xpLine, 17, MetColor, ref y, xpLine.Contains("\n") ? 46 : 26).fontStyle = FontStyles.Bold; }

        float total = buttons.Count * 170 - 10;
        for (int i = 0; i < buttons.Count; i++)
        {
            var bt = buttons[i];
            CardButton(card, bt.label, -total / 2 + 80 + i * 170, 160,
                bt.primary ? new Color(0.30f, 0.55f, 0.42f, 0.95f) : ButtonColor * 2.5f, () => bt.action?.Invoke());
        }
        card.sizeDelta = new Vector2(720, Mathf.Max(360, -y + 90));
        if (isActiveAndEnabled)
            StartCoroutine(RevealReport(res, satText, satText.text, rank.rectTransform, stars, fills));
    }

    static System.Collections.IEnumerator StampReport(TMP_Text tag)
    {
        var rect = tag.rectTransform;
        Vector2 rest = rect.anchoredPosition;
        for (float t = 0; t < .32f && tag != null; t += Time.unscaledDeltaTime)
        {
            float k = Mathf.SmoothStep(0, 1, t / .32f);
            rect.anchoredPosition = rest + Vector2.up * (10 * (1 - k));
            tag.alpha = k;
            yield return null;
        }
        if (tag == null) yield break;
        rect.anchoredPosition = rest;
        tag.alpha = 1;
    }
}
