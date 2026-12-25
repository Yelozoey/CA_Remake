using AuthorityPilot;
using UnityEngine;
using UnityEngine.Rendering;

namespace AuthorityFishNet
{
    public sealed class BloodstrikeRemoteVisual : MonoBehaviour
    {
        private Animation motion;
        [System.Serializable]
        public struct Region
        {
            public Transform Bone;
            public int Part, Axis;
            public Vector3 Center, Size;
            public float Radius, Height, Multiplier;
        }
        public Region[] Regions;
        internal SkinnedMeshRenderer Body { get; private set; }
        internal MeshFilter HeldMesh => (usingPistol ? pistol : rifle).GetComponentInChildren<MeshFilter>();
        private bool playbackHidden;
        internal void SetEchoHidden(bool hidden)
        {
            playbackHidden=hidden;
            if (hidden && contactLighting != null) contactLighting.ContactActors.Remove(transform);
            if (contactRenderers == null) return;
            foreach (var r in contactRenderers) if (r != null) r.forceRenderingOff = hidden;
        }
        [SerializeField] private GameObject rifle, pistol;
        private BloodstrikeLegacyProbes.RendererLighting[] lighting;
        private PilotWindowsVisuals contactLighting;
        private Renderer[] contactRenderers;

        private bool usingPistol;
        private string shown;
        internal string MotionName => shown;
        internal bool PistolShown => pistol.activeSelf && !rifle.activeSelf;
        internal bool HasVisibleSkin { get; private set; }

        private void Awake()
        {
            motion = GetComponentInChildren<Animation>();
            Body = GetComponentInChildren<SkinnedMeshRenderer>(true);
            foreach (var skin in GetComponentsInChildren<SkinnedMeshRenderer>())
                HasVisibleSkin |= skin.enabled && skin.sharedMesh != null && skin.sharedMesh.vertexCount > 0;
        }

        internal void UseLegacyLighting(BloodstrikeLegacyProbes probes)
        {
            var skins = GetComponentsInChildren<Renderer>(true);
            lighting = new BloodstrikeLegacyProbes.RendererLighting[skins.Length];
            contactRenderers = skins;
            if (probes.WindowsVisuals != null && probes.WindowsVisuals.CharacterContactOnly)
            {
                contactLighting = probes.WindowsVisuals;
                contactRenderers = skins;
            }
            for (int i = 0; i < skins.Length; i++)
            {
                var skin = skins[i];
                if (contactLighting != null) skin.shadowCastingMode = ShadowCastingMode.On;
                lighting[i] = new BloodstrikeLegacyProbes.RendererLighting(probes, skin);
            }
        }

        private void OnDisable()
        {
            if (contactLighting != null) contactLighting.ContactActors.Remove(transform);
        }

        internal void SelectPistol(bool enabled)
        {
            usingPistol = enabled;
            rifle.SetActive(!enabled);
            pistol.SetActive(enabled);
        }

        internal void ShowReplay(byte motionId,double tick)
        {
            SelectPistol(motionId >= 16);
            SampleMotion(motionId,tick);
            foreach (var skin in lighting) skin.Update();
            if (contactLighting != null) contactLighting.SetContactActor(transform,contactRenderers,transform.position);
        }

        internal void Show(BloodstrikePose pose, BloodstrikePose earlier, BloodstrikePose later, float tickDelta)
        {
            foreach (var skin in lighting) skin.Update();
            if (!playbackHidden && contactLighting != null) contactLighting.SetContactActor(transform, contactRenderers, pose.Feet);
            SampleMotion(pose.Motion,earlier.Tick + (later.Tick-earlier.Tick) * (double)pose.Fraction / ushort.MaxValue);
        }

        // Both peers sample the same original animation by server time, even on a headless server.
        private static readonly string[] Actions = {
            "Idle", "CrouchIdle", "JumpDown", "JumpUp", "Run_Right", "Run_Left", "Run_Front", "Run_Back",
            "Walk_Right", "Walk_Left", "Walk_Front", "Walk_Back",
            "CrouchWalk_Right", "CrouchWalk_Left", "CrouchWalk_Front", "CrouchWalk_Back"
        };
        private int previousAction = -1;
        private AnimationClip clip;
        internal static byte MotionFor(byte flags, float yaw, Vector3 velocity, bool pistol)
        {
            Vector3 v = Quaternion.Euler(0,-yaw,0) * velocity;
            float speed = new Vector2(v.x,v.z).magnitude;
            bool duck = (flags & 2) != 0;
            int direction = Mathf.Abs(v.x) > Mathf.Abs(v.z) ? (v.x > 0 ? 0 : 1) : (v.z > 0 ? 2 : 3);
            int action = (flags & 1)==0 ? (v.y<0 ? 2 : 3) : speed < .35f ? (duck ? 1 : 0)
                : (duck ? 12 : speed>4.8f ? 4 : 8) + direction;
            return (byte)(action + (pistol ? 16 : 0));
        }

        internal void SampleMotion(byte id, double tick)
        {
            if (previousAction != id)
            {
                previousAction = id;
                shown = Actions[id & 15] + (id >= 16 ? "_S" : "_L");
                clip = motion.GetClip(shown);
                motion.enabled = false;
            }
            clip.SampleAnimation(gameObject,(float)((tick / 30.0) % System.Math.Max(.001,clip.length)));
        }
    }
}
