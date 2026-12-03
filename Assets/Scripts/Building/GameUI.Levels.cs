using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Story level select: STORY MODE on the main menu opens a row of level cards
/// (MissionManager.Levels) drawn in the menu's frosted-glass style. Each card
/// shows its number, name, blurb, the client of its saved contract and its
/// status (New / In progress / Passed).
/// </summary>
public partial class GameUI
{
    RectTransform levelSelect;
    readonly List<GameObject> menuMainItems = new List<GameObject>(); // main menu title + buttons
    readonly List<(TMP_Text status, TMP_Text client)> levelCards = new List<(TMP_Text, TMP_Text)>();

    static readonly Color PassedColor = new Color(0.55f, 0.88f, 0.62f);

    void BuildLevelSelect(Transform menu)
    {
        var go = new GameObject("LevelSelect", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(menu, false);
        levelSelect = (RectTransform)go.transform;
        levelSelect.anchorMin = Vector2.zero;
        levelSelect.anchorMax = Vector2.one;
        levelSelect.offsetMin = levelSelect.offsetMax = Vector2.zero;
        go.GetComponent<Image>().color = new Color(0.05f, 0.06f, 0.08f, 0.45f); // dims the title/buttons behind

        var title = MakeLabel(levelSelect, "STORY MODE", 52, new Vector2(0f, 310f), new Vector2(1200f, 70f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 6f;
        var sub = MakeLabel(levelSelect, "Choose a level", 24, new Vector2(0f, 252f), new Vector2(1200f, 34f), fontSerif);
        sub.color = new Color(1f, 1f, 1f, 0.75f);

        var levels = MissionManager.Levels;
        const float w = 230f, h = 300f;
        for (int i = 0; i < levels.Length; i++)
        {
            int index = i;
            float x = (i % 4 - 1.5f) * 216f;
            float y = 88f - (i / 4) * 254f;
            levelCards.Add(BuildLevelCard(levelSelect, levels[i], i, new Vector2(x, y), new Vector2(w, h), () => StartLevel(index)));
        }

        MakePillButton(levelSelect, "BACK", new Vector2(0f, -345f), new Vector2(220f, 64f), () => SetLevelSelectVisible(false));
        go.SetActive(false);
    }

    (TMP_Text, TMP_Text) BuildLevelCard(Transform parent, MissionManager.LevelDef def, int index, Vector2 pos, Vector2 size,
        UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject("Level_" + index, typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var bg = go.GetComponent<Image>();
        bg.sprite = PillSprite(false);
        bg.type = Image.Type.Sliced;
        bg.pixelsPerUnitMultiplier = 2.2f; // soft corners, not a capsule
        bg.color = def.tutorial ? new Color(AccentColor.r, AccentColor.g, AccentColor.b, 0.22f) : new Color(1f, 1f, 1f, 0.16f);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        rt.localScale = Vector3.one * 0.8f;
        go.GetComponent<Button>().onClick.AddListener(onClick);

        var oGo = new GameObject("Outline", typeof(Image));
        oGo.transform.SetParent(go.transform, false);
        var ol = oGo.GetComponent<Image>();
        ol.sprite = PillSprite(true);
        ol.type = Image.Type.Sliced;
        ol.pixelsPerUnitMultiplier = 2.2f;
        ol.color = new Color(1f, 1f, 1f, 0.75f);
        ol.raycastTarget = false;
        var ort = (RectTransform)oGo.transform;
        ort.anchorMin = Vector2.zero;
        ort.anchorMax = Vector2.one;
        ort.offsetMin = ort.offsetMax = Vector2.zero;

        float inner = size.x - 36f;
        TMP_Text Line(string text, float fontSize, float y, float height, TMP_FontAsset face = null)
        {
            var t = MakeLabel(go.transform, text, fontSize, new Vector2(0f, y), new Vector2(inner, height), face);
            t.alignment = TextAlignmentOptions.TopLeft;
            t.raycastTarget = false;
            return t;
        }

        // vertical rhythm (card is 300 tall, centre = 0): number, name, blurb, client, status
        var number = Line(def.tutorial ? "00" : index.ToString("00"), 56, 112f, 64f);
        number.color = def.tutorial ? AccentColor : new Color(1f, 1f, 1f, 0.9f);
        var name = Line(def.name, 24, 52f, 32f);
        name.fontStyle = FontStyles.Bold;
        name.textWrappingMode = TextWrappingModes.NoWrap; // one line; shrink instead of wrapping
        name.enableAutoSizing = true;
        name.fontSizeMin = 14f;
        name.fontSizeMax = 24f;
        var blurb = Line(def.blurb, 18, 2f, 52f, fontSerif); // up to two lines
        blurb.color = new Color(1f, 1f, 1f, 0.75f);
        var client = Line("", 16, -62f, 44f, fontSerif);
        client.fontStyle = FontStyles.Italic;
        client.color = new Color(1f, 1f, 1f, 0.65f);
        var status = Line("", 16, -112f, 54f);
        return (status, client);
    }

    void SetLevelSelectVisible(bool show)
    {
        if (levelSelect == null) return;
        if (show) RefreshLevelCards();
        levelSelect.gameObject.SetActive(show);
        if (show) levelSelect.SetAsLastSibling();
        foreach (var go in menuMainItems) if (go != null) go.SetActive(!show);
    }

    /// <summary>Status lines come from each level's save file.</summary>
    void RefreshLevelCards()
    {
        for (int i = 0; i < levelCards.Count; i++)
        {
            var (statusText, clientText) = levelCards[i];
            var st = MissionManager.PeekLevel(i);
            if (st.passed)
            {
                string best = st.bestMax > 0 ? "  " + st.bestScore + "/" + st.bestMax : "";
                statusText.text = "✓ PASSED" + best;
                if (st.bestRank > (int)RoomRank.None)
                    statusText.text += $"\nBest {(RoomRank)st.bestRank}  /  {st.bestStars} of 3 stars";
                statusText.color = PassedColor;
            }
            else if (st.started)
            {
                statusText.text = "IN PROGRESS";
                statusText.color = AccentColor;
            }
            else
            {
                statusText.text = "NEW";
                statusText.color = new Color(1f, 1f, 1f, 0.6f);
            }
            clientText.text = st.client != null ? "Client: " + st.client : "";
        }
    }

    /// <summary>Enter a story level from the level select (or Next Level).</summary>
    void StartLevel(int index)
    {
        SetLevelSelectVisible(false);
        if (clientBrief != null) clientBrief.SetVerdict(null, false, false);
        menuPanel.gameObject.SetActive(false);
        if (bm != null) bm.BeginSession(false, index);
        if (mission != null) mission.BeginLevel(index);
        studioAudio.SetStage(mission.CareerXP);
        var def = MissionManager.Levels[index];
        if (def.tutorial && bm != null && !bm.LastSessionRestored) ResetTutorialProgress(); // fresh tutorial
        ShowToast(def.tutorial
            ? "Tutorial: start by laying a floor"
            : "Level " + index + ": " + def.name + ". Tap Brief to see the client's needs");
    }

    /// <summary>Result panel's Next Level: save this level, open the next one.</summary>
    void GoToNextLevel()
    {
        CloseStudio();
        if (mission == null || !mission.HasNextLevel)
        {
            ReturnToMenu();
            SetLevelSelectVisible(true);
            return;
        }
        int next = mission.LevelIndex + 1;
        if (next + 1 < MissionManager.Levels.Length) OpenRouteChoice(next);
        else AcceptJob(next);
    }

    void AcceptJob(int next)
    {
        CloseStudio();
        ShowBrief(false);
        if (walkCtrl != null && walkCtrl.Walking) walkCtrl.Toggle();
        if (bm != null) bm.EndSession();
        StartLevel(next);
    }
}
