using UnityEngine;

namespace AuthorityFishNet
{
    // The server keeps the original eleven independent shapes, without registering
    // colliders in the map physics scene or moving a live target during a history query.
    internal sealed class BloodstrikeRegions
    {
        internal struct Contact
        {
            public int Part;
            public float Distance, Multiplier;
            public bool Hit => Part != 0;
            public int Damage(int basic) => (int)(basic * Multiplier);
        }
        private struct Shape
        {
            public Vector3 Center, Size;
            public Quaternion Rotation;
            public float Radius, Height;
            public bool Test(Ray ray, float limit, out float distance)
            {
                var inverse = Quaternion.Inverse(Rotation);
                var local = new Ray(inverse * (ray.origin-Center), inverse * ray.direction);
                if (Radius > 0)
                {
                    var pose = new BloodstrikePose { Feet = Vector3.down * (Height*.5f), Height = Height };
                    return BloodstrikeCapsule.Raycast(local,pose,Radius,limit,out distance);
                }
                var bounds = new Bounds(Vector3.zero,Size);
                distance = 0;
                return !bounds.Contains(local.origin) && bounds.IntersectRay(local,out distance) && distance < limit;
            }
        }
        private sealed class Snapshot
        {
            internal uint Tick, Epoch;
            internal readonly Shape[] Shapes = new Shape[11];
        }
        private readonly Snapshot current = new();
        private readonly Snapshot[] history = new Snapshot[16];
        private readonly BloodstrikeRemoteVisual model;
        private int next;
        private Vector3 previous;
        private uint lastEpoch;
        internal byte Motion { get; private set; }
        internal uint SampleTick => current.Tick;

        internal BloodstrikeRegions(BloodstrikeRemoteVisual visual)
        {
            model = visual;
            if (visual.Regions == null || visual.Regions.Length != 11)
                throw new System.InvalidOperationException("Rebuild both FishNet character prefabs with their original hit volumes.");
            foreach (var renderer in visual.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
            for (int i=0; i<history.Length; i++) history[i]=new Snapshot();
        }

        internal void Sample(Vector3 feet, float yaw, byte flags, bool pistol, uint tick, uint epoch)
        {
            Vector3 velocity = lastEpoch == epoch ? (feet-previous)*30f : Vector3.zero;
            lastEpoch = epoch;
            previous = feet;
            Motion = BloodstrikeRemoteVisual.MotionFor(flags,yaw,velocity,pistol);
            model.SampleMotion(Motion,tick);
            current.Tick = tick;
            current.Epoch = epoch;
            for (int i=0;i<model.Regions.Length;i++)
            {
                var r=model.Regions[i];
                Vector3 axis = r.Axis==0 ? Vector3.right : r.Axis==1 ? Vector3.up : Vector3.forward;
                var s = r.Bone.lossyScale;
                s = new Vector3(Mathf.Abs(s.x),Mathf.Abs(s.y),Mathf.Abs(s.z));
                float radius = r.Radius * Mathf.Max(s[(r.Axis+1)%3],s[(r.Axis+2)%3]);
                current.Shapes[i] = new Shape
                {
                    Center = r.Bone.TransformPoint(r.Center),
                    Rotation = r.Radius > 0 ? Quaternion.FromToRotation(Vector3.up,r.Bone.TransformDirection(axis)) : r.Bone.rotation,
                    Size = Vector3.Scale(s,r.Size), Radius = radius, Height = Mathf.Max(2*radius,r.Height*s[r.Axis])
                };
            }
        }

        internal void Publish()
        {
            var frame = history[next];
            next = (next+1)%history.Length;
            frame.Tick = current.Tick;
            frame.Epoch = current.Epoch;
            System.Array.Copy(current.Shapes,frame.Shapes,current.Shapes.Length);
        }

        private Snapshot Find(uint tick)
        {
            foreach (var frame in history)
                if (frame.Tick == tick && frame.Epoch == current.Epoch) return frame;
            return null;
        }

        // Probe-only reference check against Unity's native colliders. Never used for match queries.
        internal void CheckGeometry()
        {
            int cases = 0;
            float largest = 0;
            for (int pose=0; pose<3; pose++)
            {
                Vector3 feet = pose < 2 ? Vector3.zero : Vector3.forward * .25f;
                Sample(feet,0,(byte)(pose == 1 ? 3 : 1),false,17,999);
                for (int i = 0; i < model.Regions.Length; i++)
                {
                    var r = model.Regions[i];
                    var shape = current.Shapes[i];
                    Collider reference;
                    if (r.Radius > 0)
                    {
                        var cap = r.Bone.gameObject.AddComponent<CapsuleCollider>();
                        cap.direction = r.Axis; cap.center = r.Center; cap.radius = r.Radius; cap.height = r.Height;
                        reference = cap;
                    }
                    else
                    {
                        var box = r.Bone.gameObject.AddComponent<BoxCollider>();
                        box.center = r.Center; box.size = r.Size;
                        reference = box;
                    }
                    try
                    {
                        Physics.SyncTransforms();
                        foreach (var axis in new[] {Vector3.right,Vector3.up,Vector3.forward})
                        foreach (float offset in new[] {0f,.65f})
                        {
                            var ray = new Ray(shape.Center - axis * 2 + Vector3.one * offset,axis);
                            bool expected = reference.Raycast(ray,out var hit,4);
                            bool actual = shape.Test(ray,4,out float distance);
                            float error = expected ? Mathf.Abs(hit.distance-distance) : 0;
                            if (expected != actual || expected != (offset == 0) || error > .005f)
                                throw new System.InvalidOperationException($"Region mismatch {r.Bone.name} {model.MotionName} {axis} reference={hit.distance} actual={distance}");
                            largest = Mathf.Max(largest,error);
                            cases++;
                        }
                    }
                    finally { reference.enabled = false; Object.Destroy(reference); }
                }
            }
            Debug.Log($"[CA Anatomy] PASS model={model.name} capsules=9 boxes=2 poses=3 rays={cases} maxError={largest:F6}m");
        }

        internal Contact Trace(Ray ray, float limit, BloodstrikeShotView stamp = default)
        {
            var a = stamp.Earlier == 0 ? current : Find(stamp.Earlier);
            var b = stamp.Earlier == 0 ? current : Find(stamp.Later);
            if (a==null || b==null) return default;
            float ratio = stamp.Blend/(float)ushort.MaxValue;
            Contact best = default;
            for(int i=0;i<model.Regions.Length;i++)
            {
                Shape shape=a.Shapes[i];
                if(a!=b)
                {
                    shape.Center=Vector3.Lerp(shape.Center,b.Shapes[i].Center,ratio);
                    shape.Rotation=Quaternion.Slerp(shape.Rotation,b.Shapes[i].Rotation,ratio);
                }
                if(!shape.Test(ray,limit,out float distance)) continue;
                limit=distance;
                best=new Contact { Part=model.Regions[i].Part, Multiplier=model.Regions[i].Multiplier, Distance=distance };
            }
            return best;
        }
    }

    public sealed partial class BloodstrikePlayer
    {
        internal BloodstrikeRegions Regions { get; private set; }
        private void StartRegions()
        {
            var model = Instantiate(team == 0 ? remoteTeam0 : remoteTeam1,transform,false);
            Regions = new BloodstrikeRegions(model.GetComponent<BloodstrikeRemoteVisual>());
            if (Debug.isDebugBuild && BloodstrikeSession.Instance.RewindProbeServer && !BloodstrikeSession.Instance.Demo)
                Regions.CheckGeometry();
            UpdateRegions();
        }
        private void UpdateRegions() =>
            Regions.Sample(Motor.Position,facing,Motor.MovementFlags,equipment.Slot == PistolSlot,TimeManager.LocalTick,poseEpoch);
    }
}
