using UnityEngine;
using UnityEngine.Rendering;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikePlayer
    {
        internal BloodstrikeRemoteVisual EchoSource => remoteVisual;
        internal GameObject EchoLocalModel => Combat.Team == 0 ? remoteTeam0 : remoteTeam1;
    }

    // Render-only geometry. No extra network object, body, collider or gameplay simulation.
    [DefaultExecutionOrder(1200)]
    public sealed partial class BloodstrikeEchoView : MonoBehaviour
    {
        private sealed class Figure
        {
            internal readonly Mesh skin = new Mesh { name = "Echo pose" };
            internal Mesh prop;
            internal Matrix4x4 skinFromRoot, propFromRoot;
            internal void Bake(BloodstrikeRemoteVisual source)
            {
                var renderer = source.Body;
                var basis = source.transform.worldToLocalMatrix;
                renderer.BakeMesh(skin,false);
                skinFromRoot = basis * renderer.transform.localToWorldMatrix;
                var socket = source.HeldMesh;
                prop = socket != null ? socket.sharedMesh : null;
                if (socket != null) propFromRoot = basis * socket.transform.localToWorldMatrix;
            }
            internal void Dispose() => Destroy(skin);
        }

        private readonly Figure[] poses = new Figure[32];
        private readonly Figure[] requests = new Figure[16];
        private readonly uint[] keys = new uint[16];
        private Figure moving;
        private Figure local, latest;
        private BloodstrikeRemoteVisual sampler;
        private uint lastTick;
        private byte lastAction;
        private GameObject sampledPrefab;

        // Resample the other snapshot instead of sliding a copy of the historical pose.
        private Figure Snapshot(BloodstrikePlayer other, byte motion, uint tick)
        {
            if (sampler == null || sampledPrefab != other.EchoLocalModel)
            {
                if (sampler != null) Destroy(sampler.gameObject);
                sampledPrefab = other.EchoLocalModel;
                sampler = Instantiate(sampledPrefab).GetComponent<BloodstrikeRemoteVisual>();
                foreach (var r in sampler.GetComponentsInChildren<Renderer>(true)) r.enabled=false;
                latest ??= new Figure();
                lastTick = uint.MaxValue;
            }
            if (tick != lastTick || motion != lastAction)
            {
                sampler.SelectPistol(motion >= 16);
                sampler.SampleMotion(motion,tick);
                latest.Bake(sampler);
                lastTick = tick;
                lastAction = motion;
            }
            return latest;
        }
        private Camera lens;
        private Material effect;
        private MaterialPropertyBlock props;
        private Mesh disc;
        private BloodstrikeRemoteVisual concealed, replayBody;
        internal Vector3 ReplayedFeet { get; private set; }
        internal bool HasBody => replayBody != null && replayBody.gameObject.activeSelf;
        internal Vector2 LabelAnchor(Vector3 feet)
        {
            Vector3 v=lens.WorldToScreenPoint(feet+Vector3.up*1.94f);
            float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
            return new Vector2(v.x,Screen.height-v.y)/scale;
        }
        private BloodstrikeSession room;
        private static readonly Color Cyan = new(.03f,.98f,.93f,1), Gold = new(1f,.53f,.08f,1);
        private static readonly int Tint = Shader.PropertyToID("_Tint"), FX = Shader.PropertyToID("_FX");
        private float started;
        private int lastMode = -1;
        private bool logged;

        internal void Bind(BloodstrikeSession session)
        {
            room = session;
            lens = GetComponent<Camera>();
            var shader = Resources.Load<Shader>("BloodstrikeEcho");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError("[CA Echo] unsupported shader");
                return;
            }
            effect = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            props = new MaterialPropertyBlock();
            moving = new Figure();
            moving.skin.MarkDynamic();
            disc = new Mesh { name = "Position ripple" };
            disc.vertices = new[] { new Vector3(-1,0,-1),new Vector3(-1,0,1),new Vector3(1,0,1),new Vector3(1,0,-1) };
            disc.uv = new[] { new Vector2(-1,-1),new Vector2(-1,1),new Vector2(1,1),new Vector2(1,-1) };
            disc.normals = new[] { Vector3.up,Vector3.up,Vector3.up,Vector3.up };
            disc.triangles = new[]{0,1,2,0,2,3};
            Debug.Log("[CA Echo] Fresnel ready");
        }

        internal void Capture(uint key, BloodstrikeRemoteVisual target)
        {
            if (target == null || target.Body == null || effect == null) return;
            int slot = (int)(key % (uint)requests.Length);
            keys[slot] = key;
            (requests[slot] ??= new Figure()).Bake(target);
        }

        internal void Commit(uint key, int index)
        {
            int slot = (int)(key % (uint)requests.Length);
            Figure reuse = null;
            if (index == poses.Length)
            {
                reuse = poses[3];
                System.Array.Copy(poses,4,poses,3,poses.Length-4);
                index--;
            }
            if (keys[slot] == key)
            {
                poses[index] = requests[slot];
                requests[slot] = reuse;
                keys[slot] = 0;
            }
            else { reuse?.Dispose(); poses[index] = null; }
        }

        private void Draw(Mesh mesh, Matrix4x4 matrix)
        {
            if (mesh == null || mesh.vertexCount == 0) return;
            for (int i=0; i<mesh.subMeshCount; i++)
                Graphics.DrawMesh(mesh,matrix,effect,0,lens,i,props,ShadowCastingMode.Off,false,null,LightProbeUsage.Off);
        }

        private void Emit(Figure f, Vector3 feet, Quaternion facing, Color tint, float strength,
            float fill, float phase, float scale = 1f, bool ring = true)
        {
            if (strength < .01f) return;
            var transformAt = Matrix4x4.TRS(feet,facing,Vector3.one*scale);
            tint.a = Mathf.Clamp01(strength);
            props.SetColor(Tint,tint);
            props.SetVector(FX,new Vector4(feet.y,phase,fill,0));
            Draw(f.skin,transformAt * f.skinFromRoot);
            Draw(f.prop,transformAt * f.propFromRoot);
            if (!ring) return;
            props.SetVector(FX,new Vector4(feet.y,phase,fill,1));
            Draw(disc,transformAt * Matrix4x4.TRS(Vector3.up*.035f,Quaternion.identity,Vector3.one*.56f));
        }

        internal void SetConcealed(BloodstrikeRemoteVisual target)
        {
            if (stageBody!=null && stageBody.gameObject.activeSelf) stageBody.gameObject.SetActive(false);
            if (target == null && HasBody) replayBody.gameObject.SetActive(false);
            if (concealed == target) return;
            if (concealed != null) concealed.SetEchoHidden(false);
            concealed = target;
            if (target != null) target.SetEchoHidden(true);
        }

        private void LateUpdate()
        {
            if (effect != null && room != null) room.DrawEcho(this);
            else SetConcealed(null);
        }

        private float Phase(int mode)
        {
            if (mode != lastMode) { started = Time.unscaledTime; lastMode = mode; }
            return Time.unscaledTime-started;
        }

        internal void ShowRemote(BloodstrikePlayer other)
        {
            var source = other.EchoSource;
            SetConcealed(null);
            moving.Bake(source);
            var raw = other.LatestPose;
            var pose = other.PresentedPose;
            float gap = Vector3.Distance(raw.Feet,pose.Feet);
            float sweep = Mathf.Repeat(Phase(1),2.1f)*1.6f;
            Emit(Snapshot(other,raw.Motion,raw.Tick),raw.Feet,Quaternion.Euler(0,raw.Yaw,0),Gold,Mathf.Clamp01(gap*5)*.85f,1,sweep);
            Emit(moving,pose.Feet,Quaternion.Euler(0,pose.Yaw,0),Cyan,.74f,.09f,sweep,1,false);
        }

        // In the guided shot, replace the patrolling visual with a fully lit playback
        // actor. Never rewind the network root or move the combat controller.
        internal void ShowShot(BloodstrikePlayer other, BloodstrikePlayer.DemoShot shot, int index,
            bool showPast, bool isolate, float age)
        {
            var frozen = poses[index];
            if (frozen == null || !shot.HistoryValid) { ResetEcho(); return; }
            if (isolate)
            {
                if (replayBody == null)
                {
                    replayBody = Instantiate(other.EchoLocalModel).GetComponent<BloodstrikeRemoteVisual>();
                    replayBody.UseLegacyLighting(room.LegacyProbes);
                }
                replayBody.gameObject.SetActive(true);
                float move = Mathf.Clamp01((age-4)/4f);
                ReplayedFeet = Vector3.Lerp(shot.History,shot.Live,move);
                replayBody.transform.SetPositionAndRotation(ReplayedFeet,Quaternion.Euler(0,
                    Mathf.LerpAngle(shot.HistoryYaw,shot.LiveYaw,move),0));
                double tick = shot.Stamp.Tick + (shot.LiveTick-shot.Stamp.Tick)*move;
                replayBody.ShowReplay(move < .5f ? shot.PastMotion : shot.LiveMotion,tick);
                SetConcealed(other.EchoSource);
                lens.transform.SetPositionAndRotation(shot.Origin,Quaternion.LookRotation(shot.Direction));
                if (!logged)
                {
                    logged = true;
                    Debug.Log($"[CA Stage] solid={replayBody.HasVisibleSkin} past={shot.History} now={shot.Live} tick={shot.Stamp.Tick:F2}/{shot.LiveTick}");
                }
            }
            else SetConcealed(null);
            if (!showPast || (isolate && age < 12) || (shot.Live-shot.History).sqrMagnitude < .0036f) return;
            float t = isolate ? age-12 : Phase(10+index);
            Emit(frozen,shot.History,Quaternion.Euler(0,shot.HistoryYaw,0),Cyan,
                Mathf.SmoothStep(0,.91f,t/.52f),1.15f,Mathf.Repeat(t,3f)*1.12f);
        }

        internal void ShowCorrection(GameObject prefab, float begin, float remaining)
        {
            SetConcealed(null);
            if (local == null)
            {
                var proxy = Instantiate(prefab);
                var anim = proxy.GetComponentInChildren<Animation>();
                anim.Play("Idle_L");
                anim.Sample();
                local = new Figure();
                local.Bake(proxy.GetComponent<BloodstrikeRemoteVisual>());
                proxy.SetActive(false);
                Destroy(proxy);
            }
            // Small camera-relative model for the player's own correction in first person.
            float depth = Mathf.Max(.65f,lens.nearClipPlane+.3f);
            float scale = Mathf.Tan(lens.fieldOfView*.5f*Mathf.Deg2Rad)*depth*.30f;
            Vector3 feet = lens.ViewportToWorldPoint(new Vector3(.102f,.52f,depth));
            var q = lens.transform.rotation * Quaternion.Euler(0,135,0);
            var offset = lens.transform.right*scale;
            float t = Mathf.Max(0,Time.unscaledTime-begin);
            float fade = Mathf.Clamp01((2.6f-t)*4);
            Emit(local,feet + offset*.55f,q,Gold,.52f*fade,1.2f,2,scale,false);
            Emit(local,feet + offset*remaining,q,Cyan,fade,1.6f,t*1.6f,scale,false);
        }

        internal void ResetEcho() { lastMode = -1; SetConcealed(null); }
        private void OnDisable() => SetConcealed(null);
        private void OnDestroy()
        {
            foreach (var m in poses) m?.Dispose();
            foreach (var m in requests) m?.Dispose();
            moving?.Dispose();
            local?.Dispose();
            latest?.Dispose();
            if (sampler != null) Destroy(sampler.gameObject);
            if (replayBody != null) Destroy(replayBody.gameObject);
            if (stageBody != null) Destroy(stageBody.gameObject);
            if (effect != null) Destroy(effect);
            if (disc != null) Destroy(disc);
        }
    }
}
