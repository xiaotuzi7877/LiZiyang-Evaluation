using System.Collections;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public partial class GameUI
{
    static readonly (MissionManager.Trophy id, string title, string description)[] Honors =
    {
        (MissionManager.Trophy.FirstHome, "First keys", "Complete your first home."),
        (MissionManager.Trophy.Excellence, "Distinction", "Score at least 90% on a passing inspection."),
        (MissionManager.Trophy.Daylight, "Daylight designer", "Pass with a window in every enclosed room."),
        (MissionManager.Trophy.Budget, "Close estimate", "Pass with at most 1% of the budget left."),
        (MissionManager.Trophy.AllClients, "Housewarming", "Complete every story client commission."),
        (MissionManager.Trophy.BackToBack, "Back to back", "Pass two different client jobs in a row."),
        (MissionManager.Trophy.PersonalBest, "Second draft", "Beat your best score on a client job you have already passed."),
        (MissionManager.Trophy.Thrifty, "Room to spare", "Pass a client job with at least 25% of its budget left.")
    };

    static string GoalText(FurnitureStats s)
        => $"Comfort {s.comfort}   Utility {s.utility}   Design {s.design}   Trend {s.trendiness}";

    FurnitureItem[] CareerItems() => bm.grid.GetCatalog()
        .Where(item => item != null && item.unlockXP > 0)
        .OrderBy(item => item.unlockXP).ThenBy(item => item.DisplayName).ToArray();

    void OpenCareer(int page)
    {
        var sheet = StudioSheet("Career studio");
        var (xp, stars) = MissionManager.ReadCareerTotals();
        StudioLine(sheet, $"{xp:N0} career XP   /   {stars} total stars", 225, 25);
        StudioHint(sheet, "studio", "Preview your next unlock here. Money saved on a story job earns XP.", 175);
        var items = CareerItems();
        const int perPage = 5;
        for (int i = page * perPage; i < Mathf.Min(items.Length, (page + 1) * perPage); i++)
        {
            var item = items[i];
            string status = xp >= item.unlockXP ? "Unlocked" : $"{item.unlockXP - xp:N0} XP to go";
            float y = 105 - (i % perPage) * 69;
            StudioLine(sheet, $"{item.DisplayName}   /   {item.unlockXP:N0} XP   /   {status}", y);
            StudioLine(sheet, $"Shop ${item.price:N0}   /   {GoalText(item.stats)}", y - 28, 16).color = PassedColor;
        }
        if (page > 0) StudioButton(sheet, "<", -320, -227, 84, () => OpenCareer(page - 1));
        if ((page + 1) * perPage < items.Length) StudioButton(sheet, ">", 320, -227, 84, () => OpenCareer(page + 1));
        StudioButton(sheet, "Trophy shelf", -145, -285, 250, OpenTrophies);
        StudioButton(sheet, "Back", 145, -285, 210, CloseStudio);
    }

    void OpenTrophies()
    {
        var sheet = StudioSheet("Trophy shelf");
        var awards = MissionManager.Trophies;
        for (int i = 0; i < Honors.Length; i++)
        {
            var award = Honors[i];
            bool earned = (awards & award.id) != 0;
            float y = 225 - i * 62;
            var title = StudioLine(sheet, award.title + (earned ? "   /   Earned" : "   /   Locked"), y, 23);
            if (earned) title.color = PassedColor;
            StudioLine(sheet, award.description, y - 26, 17);
        }
        StudioButton(sheet, "Back", 0, -285, 220, () => OpenCareer(0));
    }

    void ShowCareerResult(int previousXP)
    {
        var sheet = StudioSheet("Commission complete");
        var unlocked = CareerItems().Where(item => item.unlockXP > previousXP && item.unlockXP <= mission.CareerXP).ToArray();
        var trophyNames = Honors.Where(h => (h.id & mission.NewTrophies) != 0).Select(h => h.title);
        string trophies = string.Join("  /  ", trophyNames);
        StudioLine(sheet, MissionManager.Levels[mission.LevelIndex].name, 220, 27);
        int remaining = mission.LastResult.budget - mission.LastResult.cost;
        var tally = StudioLine(sheet, "", 132, 24);
        var track = MakePanel(sheet, Middle, Middle, new Vector2(0,80), new Vector2(550,12));
        var fill = MakePanel(track, new Vector2(0,.5f), new Vector2(0,.5f), Vector2.zero, Vector2.zero);
        fill.GetComponent<Image>().color = AccentColor;
        var next = CareerItems().FirstOrDefault(item => item.unlockXP > mission.CareerXP);
        int target = next == null ? Mathf.Max(mission.CareerXP,1) : next.unlockXP;
        StudioLine(sheet, next == null ? "All catalog milestones reached" : $"Coming up: {next.DisplayName} at {target:N0} XP", 37, 20);
        var trophy = trophies.Length > 0 ? StudioLine(sheet, "Added to trophy shelf: " + trophies, -42, 19) : null;
        if (trophy != null) { trophy.color = PassedColor; trophy.alpha = 0; }
        TMP_Text invitation = null;
        if (mission.HasNextLevel)
        {
            var jobs = MissionManager.Levels;
            int first = mission.LevelIndex + 1;
            string invites = jobs[first].name;
            if (first + 1 < jobs.Length) invites += " or " + jobs[first + 1].name;
            invitation = StudioLine(sheet, (newClientInvite ? "New client invitation: " : "Next clients: ") + invites, -185, 19);
            invitation.color = AccentColor;
            if (newClientInvite) invitation.alpha = 0;
        }
        TMP_Text unlock = null;
        Button advance;
        if (unlocked.Length > 0)
        {
            unlock = StudioLine(sheet, "", -122, 24);
            advance = StudioButton(sheet, "Reveal furniture", 0, -264, 320, () => RevealItem(unlocked, 0));
        }
        else advance = StudioButton(sheet, CareerContinueLabel, 0, -264, 300, GoToNextLevel);
        advance.interactable = false;
        StartCoroutine(CountSettlement(tally, fill, previousXP, mission.CareerXP, remaining, target,
            unlocked, unlock, trophy, newClientInvite ? invitation : null, advance));
    }

    IEnumerator CountSettlement(TMP_Text tally, RectTransform fill, int start, int end, int cash, int target,
        FurnitureItem[] items, TMP_Text unlock, TMP_Text trophy, TMP_Text invitation, Button advance)
    {
        float t = 0;
        int reached = 0;
        while (tally != null && tally.gameObject.activeInHierarchy)
        {
            t = Mathf.Min(1, t + Time.unscaledDeltaTime);
            float eased = 1 - (1-t)*(1-t);
            int current = Mathf.RoundToInt(Mathf.Lerp(start,end,eased));
            int countingCash = Mathf.RoundToInt(Mathf.Lerp(cash, 0, eased));
            tally.text = t >= 1 ? $"${cash:N0} saved    +{end-start:N0} XP    {end:N0} total"
                : $"${countingCash:N0} remaining    +{current-start:N0} XP    {current:N0} total";
            fill.sizeDelta = new Vector2(550 * Mathf.Clamp01(current/(float)target),12);
            int before = reached;
            while (reached < items.Length && current >= items[reached].unlockXP) reached++;
            if (reached > before)
            {
                unlock.text = reached == 1 ? "Unlocked: " + items[0].DisplayName
                    : $"Unlocked: {items[reached - 1].DisplayName}  (+{reached - 1} more)";
                if (before == 0) StartCoroutine(RevealCareerCue(unlock, CareerCue.Furniture));
            }
            if (t >= 1) break;
            yield return null;
        }
        if (trophy != null) yield return RevealCareerCue(trophy, CareerCue.Trophy);
        if (invitation != null) yield return RevealCareerCue(invitation, CareerCue.Invitation);
        if (advance != null) advance.interactable = true;
    }

    IEnumerator RevealCareerCue(TMP_Text label, CareerCue cue)
    {
        if (label == null || !label.gameObject.activeInHierarchy) yield break;
        if (studioAudio != null) studioAudio.PlayCue(cue);
        var rect = label.rectTransform;
        Vector2 rest = rect.anchoredPosition;
        Vector2 offset = cue == CareerCue.Invitation ? Vector2.right * 75
            : cue == CareerCue.Trophy ? Vector2.down * 22 : Vector2.zero;
        const float duration = .48f;
        for (float t = 0; t < duration; t += Time.unscaledDeltaTime)
        {
            if (label == null || !label.gameObject.activeInHierarchy) yield break;
            float k = Mathf.SmoothStep(0, 1, t / duration);
            label.alpha = Mathf.Clamp01(k * 3);
            rect.anchoredPosition = rest + offset * (1 - k);
            if (cue == CareerCue.Furniture) rect.localScale = Vector3.one * (1 + .12f * Mathf.Sin(k * Mathf.PI));
            yield return null;
        }
        if (label == null) yield break;
        rect.anchoredPosition = rest;
        rect.localScale = Vector3.one;
        label.alpha = 1;
    }

    IEnumerator PresentReward(RectTransform display)
    {
        Canvas.ForceUpdateCanvases();
        var listener = FindFirstObjectByType<AudioListener>();
        if (studioAudio != null && listener != null)
        {
            Vector3 origin = display.position;
            if (rootCanvas.renderMode != RenderMode.WorldSpace)
            {
                var cam = rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : rootCanvas.worldCamera;
                Vector2 pixel = RectTransformUtility.WorldToScreenPoint(cam, origin);
                Vector2 offset = new Vector2(2 * pixel.x / Screen.width - 1, 2 * pixel.y / Screen.height - 1);
                origin = listener.transform.TransformPoint(new Vector3(offset.x * 1.8f, offset.y, 1.5f));
            }
            studioAudio.PlayRewardAt(origin);
        }
        for (float t = 0; t < .36f; t += Time.unscaledDeltaTime)
        {
            if (display == null || !display.gameObject.activeInHierarchy) yield break;
            display.localScale = Vector3.one * Mathf.SmoothStep(.82f, 1, t / .36f);
            yield return null;
        }
        if (display != null) display.localScale = Vector3.one;
    }

    string CareerContinueLabel => mission.HasNextLevel ? "Next commission" : "Story board";

    void RevealItem(FurnitureItem[] items, int index)
    {
        var item = items[index];
        var sheet = StudioSheet($"Furniture unlocked   {index+1}/{items.Length}");
        StudioHint(sheet, "unlock", "This item is now available in the catalog on every story job.", 210);
        var image = new GameObject("Furniture display", typeof(RectTransform), typeof(RawImage)).GetComponent<RawImage>();
        image.raycastTarget = false;
        var display = image.rectTransform;
        display.SetParent(sheet, false);
        display.anchoredPosition = new Vector2(0, 112);
        display.sizeDelta = new Vector2(292, 146);
        image.gameObject.AddComponent<CareerRewardDisplay>().Show(item);
        StartCoroutine(PresentReward(display));
        StudioLine(sheet, item.DisplayName, 8, 33);
        StudioLine(sheet, $"{item.unlockXP:N0} XP milestone   /   ${item.price:N0}", -40, 23);
        StudioLine(sheet, GoalText(item.stats), -115, 22);
        if (!string.IsNullOrEmpty(item.unlockDescription)) StudioLine(sheet, item.unlockDescription, -176, 19);
        bool last = index + 1 == items.Length;
        StudioButton(sheet, last ? CareerContinueLabel : "Next unlock", 0, -264, 300, () =>
        {
            if (last) GoToNextLevel(); else RevealItem(items,index+1);
        });
    }
}
