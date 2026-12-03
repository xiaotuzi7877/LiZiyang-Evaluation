using UnityEngine;

/// <summary>
/// Recording branch only: hides the stray test sofa that sits loose in SampleScene
/// (a prefab dropped next to the plot), so it does not float over the main menu,
/// the build view or the tour in the video.
/// </summary>
static class RecordingTidy
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void HideStrayProps()
    {
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
            if (t.parent == null && t.name == "BrownSofa") t.gameObject.SetActive(false);
    }
}
