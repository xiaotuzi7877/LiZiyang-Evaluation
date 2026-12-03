using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// First-time tutorial pop-up placed next to the thing it explains: a card with a
/// pointer that follows a world point (a room), a moving object (the client) or
/// a UI element (the brief, a checklist line, the submit dialog). Non-blocking:
/// only the card itself takes clicks (click to dismiss); it also fades out on its
/// own, and hides when its target goes away. One tip at a time: tips raised
/// while one is up (one edit can trigger two) wait their turn.
/// </summary>
public class TipCallout : MonoBehaviour
{
    public static TipCallout Instance { get; private set; }

    const float CardWidth = 300f, Gap = 18f, Margin = 12f;

    Canvas canvas;
    RectTransform root, card, arrow;
    CanvasGroup group;
    TextMeshProUGUI body;
    Func<RectTransform> uiTarget;
    Func<Transform> objectTarget;
    Vector3 worldPoint, objectOffset;
    bool hasWorldPoint;
    float shownAt, until, lostSince = -1f;
    readonly System.Collections.Generic.Queue<Action> pending = new System.Collections.Generic.Queue<Action>();

    public static TipCallout Ensure()
    {
        if (Instance != null) return Instance;
        var host = EvaluationService.Ensure().gameObject;
        var c = host.GetComponent<TipCallout>();
        return c != null ? c : host.AddComponent<TipCallout>();
    }

    void Awake() => Instance = this;

    public bool Showing => card != null && card.gameObject.activeSelf;

    /// <summary>Point at a spot in the world (e.g. above a room).</summary>
    public void ShowAt(Vector3 world, string text)
    {
        if (Wait(() => ShowAt(world, text))) return;
        Show(text);
        worldPoint = world; hasWorldPoint = true;
    }

    /// <summary>Follow a moving object (hidden, then dropped, when it is gone).</summary>
    public void ShowAt(Func<Transform> target, Vector3 offset, string text)
    {
        if (Wait(() => ShowAt(target, offset, text))) return;
        Show(text);
        objectTarget = target; objectOffset = offset;
    }

    /// <summary>Sit beside a UI element (looked up every frame, so rebuilt panels still work).</summary>
    public void ShowBeside(Func<RectTransform> target, string text, Vector3? fallbackWorld = null)
    {
        if (Wait(() => ShowBeside(target, text, fallbackWorld))) return;
        Show(text);
        uiTarget = target;
        if (fallbackWorld.HasValue) { worldPoint = fallbackWorld.Value; hasWorldPoint = true; }
    }

    /// <summary>Close the current tip; the next waiting one (if any) follows.</summary>
    public void Hide()
    {
        Clear();
        if (pending.Count > 0) pending.Dequeue()();
    }

    /// <summary>Drop the current tip and everything waiting (a new phase, e.g. the tour, starts).</summary>
    public void ClearAll()
    {
        pending.Clear();
        Clear();
    }

    bool Wait(Action show)
    {
        if (!Showing) return false;
        pending.Enqueue(show);
        return true;
    }

    void Clear()
    {
        if (card != null) card.gameObject.SetActive(false);
        uiTarget = null; objectTarget = null; hasWorldPoint = false;
    }

    void Show(string text)
    {
        if (card == null) Build();
        Clear();
        body.text = "<b><color=#E8B86A>TIP</color></b>   " + text;
        float h = body.GetPreferredValues(body.text, CardWidth - 28f, 0f).y;
        card.sizeDelta = new Vector2(CardWidth, h + 38f);
        card.gameObject.SetActive(true);
        shownAt = Time.unscaledTime;
        until = shownAt + Mathf.Clamp(4f + text.Length * 0.045f, 6f, 11f);
        lostSince = -1f;
        group.alpha = 0f;
    }

    void Build()
    {
        var cgo = new GameObject("TipCanvas", typeof(RectTransform));
        cgo.transform.SetParent(transform, false);
        canvas = cgo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 520; // above the brief, the HUD and the submit / report dialogs (500)
        var scaler = cgo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280, 720);
        scaler.matchWidthOrHeight = 0.5f;
        cgo.AddComponent<GraphicRaycaster>();
        root = (RectTransform)cgo.transform;

        card = NewRect("TipCard", root);
        card.anchorMin = card.anchorMax = new Vector2(0.5f, 0.5f);
        card.pivot = new Vector2(0.5f, 0.5f);
        group = card.gameObject.AddComponent<CanvasGroup>();
        var bg = card.gameObject.AddComponent<Image>();
        bg.color = new Color(0.20f, 0.16f, 0.13f, 0.97f);
        card.gameObject.AddComponent<Button>().onClick.AddListener(Hide); // click to dismiss

        arrow = NewRect("Pointer", card);
        arrow.sizeDelta = new Vector2(16, 16);
        arrow.localRotation = Quaternion.Euler(0, 0, 45);
        var ai = arrow.gameObject.AddComponent<Image>();
        ai.color = bg.color; ai.raycastTarget = false;

        var edge = NewRect("Edge", card);
        edge.anchorMin = new Vector2(0, 0); edge.anchorMax = new Vector2(0, 1); edge.pivot = new Vector2(0, 0.5f);
        edge.sizeDelta = new Vector2(4, 0);
        var ei = edge.gameObject.AddComponent<Image>();
        ei.color = new Color(0.91f, 0.72f, 0.42f); ei.raycastTarget = false;

        var t = NewRect("Text", card);
        t.anchorMin = Vector2.zero; t.anchorMax = Vector2.one;
        t.offsetMin = new Vector2(16, 22); t.offsetMax = new Vector2(-12, -10);
        body = t.gameObject.AddComponent<TextMeshProUGUI>();
        body.fontSize = 15;
        body.color = new Color(0.95f, 0.91f, 0.85f);
        body.alignment = TextAlignmentOptions.TopLeft;
        body.textWrappingMode = TextWrappingModes.Normal;
        body.raycastTarget = false;

        var hint = NewRect("Hint", card);
        hint.anchorMin = new Vector2(0, 0); hint.anchorMax = new Vector2(1, 0); hint.pivot = new Vector2(0.5f, 0);
        hint.offsetMin = new Vector2(16, 6); hint.offsetMax = new Vector2(-12, 22);
        var ht = hint.gameObject.AddComponent<TextMeshProUGUI>();
        ht.text = "click to dismiss";
        ht.fontSize = 11;
        ht.color = new Color(0.70f, 0.63f, 0.55f);
        ht.alignment = TextAlignmentOptions.BottomRight;
        ht.raycastTarget = false;
        card.gameObject.SetActive(false);
    }

    static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    void LateUpdate()
    {
        if (!Showing) return;
        float now = Time.unscaledTime;
        if (now > until) { Hide(); return; }

        bool placed = false;
        var rt = uiTarget != null ? uiTarget() : null;
        if (rt != null && rt.gameObject.activeInHierarchy && ScreenRect(rt, out var r)) placed = PlaceBeside(r);
        else if (objectTarget != null)
        {
            var tr = objectTarget();
            if (tr != null) placed = PlaceAbove(tr.position + objectOffset);
        }
        else if (hasWorldPoint) placed = PlaceAbove(worldPoint);

        if (!placed)
        {
            // the target went away (dialog closed, brief hidden): give it a moment, then drop the tip
            group.alpha = 0f;
            if (lostSince < 0f) lostSince = now;
            else if (now - lostSince > 0.6f) Hide();
            return;
        }
        lostSince = -1f;
        float fadeIn = Mathf.Clamp01((now - shownAt) / 0.2f), fadeOut = Mathf.Clamp01((until - now) / 0.4f);
        group.alpha = Mathf.Min(fadeIn, fadeOut);
        float s = Mathf.Lerp(0.92f, 1f, 1f - (1f - fadeIn) * (1f - fadeIn)); // eases in
        card.localScale = new Vector3(s, s, 1f);
    }

    /// <summary>The target's rect in screen pixels (works for overlay and camera / world canvases).</summary>
    static bool ScreenRect(RectTransform rt, out Rect r)
    {
        r = default;
        var c = rt.GetComponentInParent<Canvas>();
        if (c == null) return false;
        var root = c.rootCanvas;
        Camera cam = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : (root.worldCamera != null ? root.worldCamera : Camera.main);
        var corners = new Vector3[4];
        rt.GetWorldCorners(corners);
        Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
        foreach (var w in corners)
        {
            var p = RectTransformUtility.WorldToScreenPoint(cam, w);
            min = Vector2.Min(min, p); max = Vector2.Max(max, p);
        }
        r = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return r.width > 1f && r.height > 1f;
    }

    Vector2 ToLocal(Vector2 screen)
    {
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, screen, null, out var local);
        return local;
    }

    /// <summary>Right of the target if there is room, else left; pointer on the facing side.</summary>
    bool PlaceBeside(Rect target)
    {
        var size = card.sizeDelta;
        Vector2 lo = ToLocal(target.min), hi = ToLocal(target.max);
        var half = root.rect.size * 0.5f;
        float cy = Mathf.Clamp((lo.y + hi.y) * 0.5f, -half.y + size.y * 0.5f + Margin, half.y - size.y * 0.5f - Margin);
        bool right = hi.x + Gap + size.x < half.x - Margin;
        float cx = right ? hi.x + Gap + size.x * 0.5f : lo.x - Gap - size.x * 0.5f;
        cx = Mathf.Clamp(cx, -half.x + size.x * 0.5f + Margin, half.x - size.x * 0.5f - Margin);
        card.anchoredPosition = new Vector2(cx, cy);
        float pointY = Mathf.Clamp((lo.y + hi.y) * 0.5f - cy, -size.y * 0.5f + 14f, size.y * 0.5f - 14f);
        arrow.anchoredPosition = new Vector2(right ? -size.x * 0.5f : size.x * 0.5f, pointY);
        return true;
    }

    /// <summary>Above a world point, pointer down at it; hidden while the point is behind the camera.</summary>
    bool PlaceAbove(Vector3 world)
    {
        var cam = Camera.main;
        if (cam == null) return false;
        var sp = cam.WorldToScreenPoint(world);
        if (sp.z <= 0f) return false;
        var size = card.sizeDelta;
        var half = root.rect.size * 0.5f;
        var p = ToLocal(sp);
        float cx = Mathf.Clamp(p.x, -half.x + size.x * 0.5f + Margin, half.x - size.x * 0.5f - Margin);
        float cy = Mathf.Clamp(p.y + Gap + size.y * 0.5f, -half.y + size.y * 0.5f + Margin, half.y - size.y * 0.5f - Margin);
        card.anchoredPosition = new Vector2(cx, cy);
        arrow.anchoredPosition = new Vector2(Mathf.Clamp(p.x - cx, -size.x * 0.5f + 14f, size.x * 0.5f - 14f), -size.y * 0.5f);
        return true;
    }
}
