using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

// The card owns this off-screen set. Only meshes and materials are copied from a
// catalog prefab, so opening a reward never starts a furniture interaction.
public sealed class CareerRewardDisplay : MonoBehaviour
{
    static int DisplayLayer => LayerMask.NameToLayer("CareerRewardPreview");
    GameObject stage;
    RenderTexture texture;
    Camera view;
    Material podiumMaterial;

    public void Show(FurnitureItem item)
    {
        stage = new GameObject("Reward stage");
        stage.transform.position = new Vector3(1400, 1400, 1400);
        var model = new GameObject("Reward model").transform;
        model.SetParent(stage.transform, false);
        if (item.prefab != null) CopyMeshes(item.prefab.transform, model);
        var meshes = model.GetComponentsInChildren<MeshRenderer>();
        if (meshes.Length == 0)
        {
            var box = Shape(model, PrimitiveType.Cube, item.size, out var mesh);
            box.localPosition = Vector3.up * item.size.y / 2;
            var tint = new MaterialPropertyBlock();
            tint.SetColor("_BaseColor", item.color);
            mesh.SetPropertyBlock(tint);
            meshes = new[] { mesh };
        }
        Bounds bounds = meshes[0].bounds;
        foreach (var mesh in meshes) bounds.Encapsulate(mesh.bounds);
        float scale = 1.65f / Mathf.Max(.01f, bounds.size.x, bounds.size.y, bounds.size.z);
        Vector3 foot = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        model.localPosition = (stage.transform.position - foot) * scale;
        model.localScale = Vector3.one * scale;

        var stand = Shape(stage.transform, PrimitiveType.Cylinder, new Vector3(2.45f, .07f, 2.45f), out var surface);
        stand.localPosition = Vector3.down * .07f;
        podiumMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        podiumMaterial.color = new Color(.54f,.39f,.24f);
        surface.sharedMaterial = podiumMaterial;

        view = new GameObject("Reward camera").AddComponent<Camera>();
        view.transform.SetParent(stage.transform, false);
        view.transform.localPosition = new Vector3(2.4f, 1.9f, 3.4f);
        view.transform.LookAt(stage.transform.position + Vector3.up * .62f);
        view.orthographic = true;
        view.orthographicSize = 1.35f;
        view.nearClipPlane = .1f;
        view.farClipPlane = 9;
        view.cullingMask = 1 << DisplayLayer;
        view.stereoTargetEye = StereoTargetEyeMask.None;
        view.GetUniversalAdditionalCameraData().allowXRRendering = false;
        view.clearFlags = CameraClearFlags.SolidColor;
        view.backgroundColor = new Color(.15f,.17f,.18f);
        texture = new RenderTexture(512, 256, 24);
        view.targetTexture = texture;
        GetComponent<RawImage>().texture = texture;
        Burst();
    }

    static Transform Shape(Transform parent, PrimitiveType type, Vector3 size, out MeshRenderer mesh)
    {
        var shape = GameObject.CreatePrimitive(type);
        shape.transform.SetParent(parent, false);
        shape.transform.localScale = size;
        shape.layer = DisplayLayer;
        shape.GetComponent<Collider>().enabled = false;
        mesh = shape.GetComponent<MeshRenderer>();
        return shape.transform;
    }

    static void CopyMeshes(Transform source, Transform parent)
    {
        if (!source.gameObject.activeSelf) return;
        var node = new GameObject(source.name).transform;
        node.SetParent(parent, false);
        node.localPosition = source.localPosition;
        node.localRotation = source.localRotation;
        node.localScale = source.localScale;
        node.gameObject.layer = DisplayLayer;
        if (source.TryGetComponent<MeshFilter>(out var geometry) &&
            source.TryGetComponent<MeshRenderer>(out var renderer) && renderer.enabled && geometry.sharedMesh != null)
        {
            node.gameObject.AddComponent<MeshFilter>().sharedMesh = geometry.sharedMesh;
            node.gameObject.AddComponent<MeshRenderer>().sharedMaterials = renderer.sharedMaterials;
        }
        foreach (Transform child in source) CopyMeshes(child, node);
    }

    void Burst()
    {
        var emitter = new GameObject("Reward confetti");
        emitter.transform.SetParent(stage.transform, false);
        emitter.transform.localPosition = Vector3.up * .8f;
        emitter.layer = DisplayLayer;
        var particles = emitter.AddComponent<ParticleSystem>();
        particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = particles.main;
        main.loop = false;
        main.useUnscaledTime = true;
        main.gravityModifier = .5f;
        main.startLifetime = .8f;
        main.startSize = .065f;
        var emission = particles.emission;
        emission.enabled = false;
        particles.GetComponent<ParticleSystemRenderer>().sharedMaterial = Resources.Load<Material>("CareerConfetti");
        particles.Play();
        for (int i = 0; i < 24; i++)
        {
            float angle = i * Mathf.PI / 12;
            particles.Emit(new ParticleSystem.EmitParams {
                position = Vector3.zero,
                velocity = new Vector3(Mathf.Cos(angle) * 1.6f, 1.8f + .25f * (i % 3), Mathf.Sin(angle) * 1.6f),
                startColor = i % 2 == 0 ? new Color(1,.73f,.25f) : new Color(.46f,.92f,.82f)
            }, 1);
        }
    }

    void OnEnable()
    {
        // Both tour modes reuse the active desktop or XR main camera.
        var playerView = Camera.main;
        if (playerView != null) playerView.cullingMask &= ~(1 << DisplayLayer);
        if (stage != null) stage.SetActive(true);
    }

    void OnDisable() { if (stage != null) stage.SetActive(false); }
    void OnDestroy()
    {
        if (view != null) view.targetTexture = null;
        if (stage != null) Destroy(stage);
        if (texture != null) { texture.Release(); Destroy(texture); }
        if (podiumMaterial != null) Destroy(podiumMaterial);
    }
}
