using System.Collections.Generic;
using Unity.Profiling;
using AuthorityFishNet;
using UnityEngine;
using UnityEngine.Rendering;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        private const int WeaponLayer = 30;
        private static readonly int Tint = Shader.PropertyToID("_Color");
        private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        private static readonly Vector3 Hold = new Vector3(.215f, -.185f, .35f);
        [SerializeField] private Shader previewSurface;
        [SerializeField] private GameObject originalAk47, originalG17;
        [SerializeField] private Mesh body0, body1;
        [SerializeField] private Texture2D bodySkin0, bodySkin1;
        [SerializeField] private int[] body1Actors;
        private Material previewMaterial;
        private Light mapFill;
        private Transform weaponMount;
        private Camera weaponCamera;
        private PilotWindowsVisuals windowsVisuals;
        private GameObject longGun, sidearm;
        private GameObject originalWeapon;
        private Animation weaponAnimation;
        private SkinnedMeshRenderer originalArms;
        private Mesh renderedArms;
        private BloodstrikeLegacyProbes legacyProbes;
        private Material legacyProbeArms;
        // Two slots scoped to this view. Only the selected rig samples its skin and lighting.
        private sealed class HandRig
        {
            internal GameObject Root;
            internal Animation Motion;
            internal SkinnedMeshRenderer Arms;
            internal Mesh Baked;
            internal Renderer[] Renderers;

            internal void SetVisible(bool visible)
            {
                // Keep bone hierarchies attached. Hiding a slot suspends both animation and rendering.
                if (!visible) Motion.Stop();
                Motion.enabled = visible;
                foreach (var renderer in Renderers) renderer.forceRenderingOff = !visible;
            }

            internal readonly List<BloodstrikeLegacyProbes.RendererLighting> Lighting = new();
        }

        private readonly HandRig[] handRigs = new HandRig[2];
        private HandRig activeRig;
        private int rigActor;
        private static readonly ProfilerMarker SwitchSample = new("Bloodstrike.Client.BindView");
        private static readonly ProfilerMarker BakeSample = new("Bloodstrike.Client.BakeHands");
        private int viewItem, viewLife, viewActor, actorId;
        private float recoil;

        internal void UseLegacyLighting(BloodstrikeLegacyProbes probes, Material arms)
        {
            legacyProbes = probes;
            legacyProbeArms = arms;
        }

        private void SetBattleLighting(bool visible)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                return;
            if (visible)
            {
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.34f, .36f, .38f);
                if (mapFill == null)
                {
                    mapFill = view.gameObject.AddComponent<Light>();
                    mapFill.type = LightType.Point;
                    mapFill.range = 19f;
                    mapFill.intensity = 1.35f;
                    mapFill.renderMode = LightRenderMode.ForcePixel;
                    mapFill.cullingMask = ~(1 << WeaponLayer);
                }
            }
            if (mapFill != null)
                mapFill.enabled = visible;
        }

        private void RecoilViewWeapon()
        {
            if (weaponAnimation == null)
                recoil = 1f;
            else if (!weaponAnimation.IsPlaying("Reload"))
                PlayWeaponAction("Fire");
        }

        private void PlayWeaponAction(string action)
        {
            if (weaponAnimation == null)
                return;
            weaponAnimation.Stop();
            if (weaponAnimation.Play(action))
            {
                ObserveHandAction(action, viewItem);
#if UNITY_EDITOR || DEBUG
                if (action == "Reload")
                    Debug.Log($"[Original weapon action] item={viewItem} action={action}");
#endif
            }
        }

        partial void ObserveHandAction(string action, int item);

        private void UpdateViewWeapon()
        {
            int shownSlot = PresentedWeaponSlot;
            bool visible = loaded && life != 0 && !matchEnding && shownSlot != 0;
            if (weaponMount == null)
            {
                if (!visible || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                    return;
                CreateViewWeapon();
            }
            int item = visible ? spawnedLoadout.ItemAt(shownSlot) : 0;
            if (item != viewItem || viewLife != life || viewActor != actorId)
                SetOriginalWeapon(item);
            bool useOriginal = originalWeapon != null;
            weaponCamera.enabled = visible && !DemoSpectator;
            weaponCamera.fieldOfView = useOriginal ? 45f : 59f;
            weaponCamera.nearClipPlane = useOriginal ? .015f : .027f;
            if (visible && !useOriginal && longGun == null)
            {
                longGun = BuildShape(isSidearm: false);
                sidearm = BuildShape(isSidearm: true);
            }
            if (longGun != null)
            {
                longGun.SetActive(visible && !useOriginal && shownSlot == PilotSession.Primary);
                sidearm.SetActive(visible && !useOriginal && shownSlot == PilotSession.Secondary);
            }
            if (!visible)
            {
                recoil = 0f;
                return;
            }
            weaponMount.localPosition = useOriginal ? Vector3.zero : Hold + Vector3.back * (.035f * recoil);
            weaponMount.localRotation = useOriginal ? Quaternion.identity : Quaternion.Euler(-3f - 6f * recoil, -5f, -3f);
            if (activeRig != null)
            {
                // PlayQueued clones an AnimationState on every action. Reuse the looping idle state.
                if (!weaponAnimation.isPlaying) weaponAnimation.Play("Idle");
                foreach (var lighting in activeRig.Lighting) lighting.Update();
            }
            recoil = Mathf.MoveTowards(recoil, 0f, Time.unscaledDeltaTime * 7f);
        }

        private void BakeActiveHands()
        {
            if (originalArms == null || DemoSpectator) return;
            using var sample = BakeSample.Auto();
            originalArms.BakeMesh(renderedArms);
        }

        partial void ObserveBinding(bool created);

        private void SetOriginalWeapon(int item)
        {
            using var sample = SwitchSample.Auto();
            viewItem = item;
            viewLife = life;
            viewActor = actorId;
            recoil = 0f;
            activeRig?.SetVisible(false);
            activeRig = null;
            originalWeapon = null;
            weaponAnimation = null;
            originalArms = null;
            renderedArms = null;
            if (rigActor != actorId)
            {
                ReleaseHandRigs();
                rigActor = actorId;
            }
            int index = item switch { 403061 => 0, 105021 => 1, _ => -1 };
            if (index < 0) return;
            var source = index == 0 ? originalAk47 : originalG17;
            if (source == null) return;
            ObserveBinding(handRigs[index] == null);
            activeRig = handRigs[index] ??= CreateHandRig(source);
            originalWeapon = activeRig.Root;
            weaponAnimation = activeRig.Motion;
            originalArms = activeRig.Arms;
            renderedArms = activeRig.Baked;
            activeRig.SetVisible(true);
            PlayWeaponAction("TakeIn");
            // A switch can follow animation evaluation. Do not display a stale reload pose.
            weaponAnimation.Sample();
        }

        private HandRig CreateHandRig(GameObject source)
        {
            var rig = new HandRig { Root = Instantiate(source, weaponMount, false) };
            try
            {
                rig.Motion = rig.Root.GetComponentInChildren<Animation>();
                foreach (var node in rig.Root.GetComponentsInChildren<Transform>(true))
                    node.gameObject.layer = WeaponLayer;
                rig.Arms = System.Array.Find(rig.Root.GetComponentsInChildren<SkinnedMeshRenderer>(true),
                    skin => skin.name == "Body");
                bool alternate = body1Actors != null && System.Array.IndexOf(body1Actors, actorId) >= 0;
                ApplyOriginalArms(rig.Arms, alternate ? body1 : body0);
                if (legacyProbeArms != null) rig.Arms.sharedMaterial = legacyProbeArms;
                rig.Baked = CreateArmRenderer(rig.Arms, alternate ? bodySkin1 : bodySkin0);
                rig.Renderers = rig.Root.GetComponentsInChildren<Renderer>(true);
                foreach (var renderer in rig.Renderers)
                {
                    if (!renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                        !(renderer is SkinnedMeshRenderer || renderer is MeshRenderer)) continue;
                    if (windowsVisuals != null && renderer.gameObject != rig.Arms.gameObject &&
                        renderer.sharedMaterial != legacyProbeArms)
                        windowsVisuals.BindWeaponReflection(renderer);
                    if (legacyProbes != null)
                        rig.Lighting.Add(new BloodstrikeLegacyProbes.RendererLighting(legacyProbes, renderer));
                }
                rig.Motion["Idle"].wrapMode = WrapMode.Loop;
#if UNITY_EDITOR || DEBUG
                Debug.Log($"[Original weapon] item={viewItem} actor={actorId} arms={rig.Arms.sharedMesh.name} bones={rig.Arms.bones.Length}");
#endif
                return rig;
            }
            catch
            {
                if (rig.Baked != null) Destroy(rig.Baked);
                Destroy(rig.Root);
                throw;
            }
        }

        private void ReleaseHandRigs()
        {
            for (int i = 0; i < handRigs.Length; i++)
            {
                var rig = handRigs[i];
                if (rig == null) continue;
                // MeshFilter.sharedMesh does not own the runtime mesh.
                if (rig.Baked != null) Destroy(rig.Baked);
                if (rig.Root != null) Destroy(rig.Root);
                handRigs[i] = null;
            }
        }

        public static void ApplyOriginalArms(SkinnedMeshRenderer body, Mesh mesh)
        {
            if (body.bones.Length != mesh.bindposes.Length)
                throw new System.InvalidOperationException($"The {mesh.name} mesh does not match the weapon's hand bones");
            body.sharedMesh = mesh;
        }

        public static Mesh CreateArmRenderer(SkinnedMeshRenderer source, Texture2D skin)
        {
            var node = new GameObject("First-person hands");
            node.transform.SetParent(source.transform, false);
            node.layer = source.gameObject.layer;
            var mesh = new Mesh { name = source.sharedMesh.name + " live pose" };
            mesh.MarkDynamic();
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = node.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = source.sharedMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            var properties = new MaterialPropertyBlock();
            properties.SetTexture(MainTexture, skin);
            renderer.SetPropertyBlock(properties);
            // Unity 6's skinned renderer drops these legacy arm meshes in some poses.
            // Bake the same evaluated bones and weights for the two small first-person meshes.
            source.enabled = false;
            source.BakeMesh(mesh);
            return mesh;
        }

        private void CreateViewWeapon()
        {
            int mask = 1 << WeaponLayer;
            view.cullingMask &= ~mask;
            var lens = new GameObject("View weapon camera");
            lens.transform.SetParent(view.transform, false);
            weaponCamera = lens.AddComponent<Camera>();
            weaponCamera.cullingMask = mask;
            weaponCamera.clearFlags = CameraClearFlags.Depth;
            weaponCamera.depth = view.depth + 1f;
            weaponCamera.nearClipPlane = .027f;
            weaponCamera.farClipPlane = 2f;
            weaponCamera.fieldOfView = 59f;

            var weaponLight = lens.AddComponent<Light>();
            weaponLight.type = LightType.Directional;
            weaponLight.cullingMask = mask;
            weaponLight.intensity = 1.15f;
            weaponLight.shadows = LightShadows.None;

            weaponMount = new GameObject("View weapon mount").transform;
            weaponMount.SetParent(view.transform, false);
        }

        private GameObject BuildShape(bool isSidearm)
        {
            var root = new GameObject(isSidearm ? "Sidearm silhouette" : "Primary silhouette");
            root.transform.SetParent(weaponMount, false);
            var graphite = new Color32(62, 75, 77, 255);
            var steel = new Color32(104, 128, 126, 255);
            var grip = new Color32(37, 45, 47, 255);
            var sight = new Color32(229, 180, 108, 255);
            float length = isSidearm ? .22f : .44f;
            AddWeaponBlock(root.transform, new Vector3(0f, 0f, length * .44f),
                new Vector3(isSidearm ? .073f : .088f, .073f, length), graphite);
            AddWeaponBlock(root.transform, new Vector3(0f, .041f, length * .46f),
                new Vector3(.057f, .017f, length * .88f), steel);
            AddWeaponBlock(root.transform, new Vector3(0f, -.06f, .015f),
                new Vector3(.056f, .115f, .065f), grip, -16f);
            AddWeaponBlock(root.transform, new Vector3(0f, .057f, length * .84f),
                new Vector3(.016f, .025f, .018f), sight);
            if (!isSidearm)
            {
                AddWeaponBlock(root.transform, new Vector3(0f, .004f, length),
                    new Vector3(.034f, .04f, .165f), grip);
                AddWeaponBlock(root.transform, new Vector3(0f, -.062f, .165f),
                    new Vector3(.067f, .103f, .094f), grip, 8f);
            }
            return root;
        }

        private void AddWeaponBlock(Transform parent, Vector3 position, Vector3 size, Color color, float angle = 0f)
        {
            var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.layer = WeaponLayer;
            block.transform.SetParent(parent, false);
            block.transform.localPosition = position;
            block.transform.localScale = size;
            block.transform.localRotation = Quaternion.Euler(angle, 0f, 0f);
            var visualCollider = block.GetComponent<BoxCollider>();
            if (visualCollider != null) visualCollider.enabled = false;
            var renderer = block.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            ApplyPreviewSurface(renderer, color);
        }

        private void ApplyPreviewSurface(Renderer renderer, Color color)
        {
            if (previewSurface == null || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                return;
            if (previewMaterial == null)
                previewMaterial = new Material(previewSurface);
            renderer.sharedMaterial = previewMaterial;
            var properties = new MaterialPropertyBlock();
            properties.SetColor(Tint, color);
            renderer.SetPropertyBlock(properties);
        }
    }
}
