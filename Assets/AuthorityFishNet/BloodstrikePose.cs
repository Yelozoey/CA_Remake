using UnityEngine;

namespace AuthorityFishNet
{
    public struct BloodstrikePose
    {
        public uint Tick, Epoch;
        public Vector3 Feet;
        public float Yaw, Height;
        public byte Flags, Motion;
        public ushort Fraction;

        internal static BloodstrikePose Interpolate(BloodstrikePose earlier, BloodstrikePose later, ushort blend)
        {
            float weight = blend / (float)ushort.MaxValue;
            return new BloodstrikePose
            {
                Tick = earlier.Tick,
                Epoch = earlier.Epoch,
                Feet = Vector3.Lerp(earlier.Feet, later.Feet, weight),
                Yaw = Mathf.LerpAngle(earlier.Yaw, later.Yaw, weight),
                Height = Mathf.Lerp(earlier.Height, later.Height, weight),
                Flags = weight < .5f ? earlier.Flags : later.Flags,
                Motion = weight < .5f ? earlier.Motion : later.Motion, Fraction = blend
            };
        }
    }

    public struct BloodstrikeShotView
    {
        public int TargetId;
        public uint Earlier, Later;
        public ushort Blend;

        internal double Tick => Earlier + ((double)Later - Earlier) * Blend / ushort.MaxValue;
    }

    internal sealed class BloodstrikePoseHistory
    {
        private readonly BloodstrikePose[] poses = new BloodstrikePose[16];
        private readonly double[] publishedAt = new double[16];
        private int next, count;

        private BloodstrikePose At(int age) => poses[(next + poses.Length - 1 - age) % poses.Length];

        internal bool Append(BloodstrikePose pose, double stamp = 0, bool discontinuity = false)
        {
            if (count != 0)
            {
                var latest = At(0);
                if (pose.Tick <= latest.Tick) return false;
                if (discontinuity || pose.Epoch != latest.Epoch) next = count = 0;
            }
            poses[next] = pose;
            publishedAt[next] = stamp;
            next = (next + 1) % poses.Length;
            count = Mathf.Min(count + 1, poses.Length);
            return true;
        }

        internal bool TryGet(uint tick, out BloodstrikePose pose, out double stamp)
        {
            for (int age = 0; age < count; age++)
            {
                int index = (next + poses.Length - 1 - age) % poses.Length;
                pose = poses[index];
                if (pose.Tick == tick)
                {
                    stamp = publishedAt[index];
                    return true;
                }
                if (pose.Tick < tick) break;
            }
            pose = default;
            stamp = 0;
            return false;
        }

        internal bool TrySample(double tick, out BloodstrikePose earlier, out BloodstrikePose later, out ushort blend)
        {
            earlier = later = default;
            blend = 0;
            if (count == 0) return false;
            earlier = later = At(0);
            for (int age = 1; tick < earlier.Tick && age < count; age++)
            {
                later = earlier;
                earlier = At(age);
            }
            if (tick <= earlier.Tick)
                later = earlier;
            if (earlier.Tick != later.Tick)
                blend = (ushort)Mathf.RoundToInt((float)((tick - earlier.Tick) / (later.Tick - earlier.Tick)) * ushort.MaxValue);
            return true;
        }
    }

    internal static class BloodstrikeCapsule
    {
        internal static bool Raycast(Ray ray, BloodstrikePose pose, float radius, float limit, out float distance)
        {
            Vector3 origin = ray.origin - pose.Feet;
            Vector3 direction = ray.direction;
            float bottom = radius, top = pose.Height - radius;
            if ((origin - Vector3.up * Mathf.Clamp(origin.y, bottom, top)).sqrMagnitude < radius * radius)
            {
                distance = 0f;
                return false;
            }
            float best = float.PositiveInfinity;
            float a = direction.x * direction.x + direction.z * direction.z;
            if (a > .000001f)
            {
                float b = origin.x * direction.x + origin.z * direction.z;
                float c = origin.x * origin.x + origin.z * origin.z - radius * radius;
                float discriminant = b * b - a * c;
                if (discriminant >= 0f)
                {
                    float root = Mathf.Sqrt(discriminant);
                    Cylinder((-b - root) / a);
                    Cylinder((-b + root) / a);
                }
            }
            Cap(bottom, upper: false);
            Cap(top, upper: true);
            distance = best;
            return best < limit;

            void Cylinder(float t)
            {
                float y = origin.y + t * direction.y;
                if (t >= 0f && y >= bottom && y <= top)
                    best = Mathf.Min(best, t);
            }

            void Cap(float center, bool upper)
            {
                var offset = origin - Vector3.up * center;
                float b = Vector3.Dot(offset, direction);
                float discriminant = b * b - offset.sqrMagnitude + radius * radius;
                if (discriminant < 0f) return;
                float root = Mathf.Sqrt(discriminant);
                Consider(-b - root);
                Consider(-b + root);

                void Consider(float t)
                {
                    float y = origin.y + t * direction.y;
                    if (t >= 0f && (upper ? y >= center : y <= center))
                        best = Mathf.Min(best, t);
                }
            }
        }
    }
}
