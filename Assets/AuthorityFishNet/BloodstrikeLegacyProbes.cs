using System.IO;
using AuthorityPilot;
using UnityEngine;
using UnityEngine.Rendering;

namespace AuthorityFishNet
{
    internal sealed class BloodstrikeLegacyProbes
    {
        private static readonly float[] Basis = { .282095f, -.488603f, .488603f, -.488603f, 1.092548f,
            -1.092548f, .315392f, -1.092548f, .546274f };
        private readonly Vector3[] positions;
        private readonly SphericalHarmonicsL2[] probes;
        private readonly int[] vertices;
        private readonly Vector3[] inverseCells;
        private readonly float bakedWeight;
        internal PilotWindowsVisuals WindowsVisuals { get; }

        internal BloodstrikeLegacyProbes(TextAsset data, PilotWindowsVisuals windowsVisuals = null)
        {
            WindowsVisuals = windowsVisuals;
            bakedWeight = windowsVisuals != null && !windowsVisuals.CharacterContactOnly &&
                LightmapSettings.lightProbes != null && LightmapSettings.lightProbes.count > 0 ? .35f : 0f;
            if (bakedWeight > 0f) LightProbes.Tetrahedralize();
            using var reader = new BinaryReader(new MemoryStream(data.bytes));
            positions = new Vector3[reader.ReadInt32()];
            int cells = reader.ReadInt32();
            probes = new SphericalHarmonicsL2[positions.Length];
            vertices = new int[cells * 4];
            inverseCells = new Vector3[cells * 3];
            for (int i = 0; i < positions.Length; i++) positions[i] = ReadVector(reader);
            for (int i = 0; i < probes.Length; i++)
                for (int band = 0; band < Basis.Length; band++)
                    for (int channel = 0; channel < 3; channel++) probes[i][channel, band] = reader.ReadSingle() * Basis[band];
            for (int i = 0; i < vertices.Length; i++) vertices[i] = reader.ReadInt32();
            for (int i = 0; i < inverseCells.Length; i++)
            {
                inverseCells[i] = ReadVector(reader);
                reader.ReadSingle(); // Legacy serialized matrices include a fourth value per row.
            }
            Debug.Log($"[CA Lighting] original probes={positions.Length} cells={cells} Windows GI weight={bakedWeight:F2}");
        }

        private static Vector3 ReadVector(BinaryReader reader) => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private bool InterpolateCell(int cell, Vector3 position, out SphericalHarmonicsL2 lighting)
        {
            lighting = default;
            int v = cell * 4, row = cell * 3;
            if (vertices[v] < 0 || vertices[v + 1] < 0 || vertices[v + 2] < 0 || vertices[v + 3] < 0) return false;
            Vector3 offset = position - positions[vertices[v + 3]];
            float a = Vector3.Dot(inverseCells[row], offset), b = Vector3.Dot(inverseCells[row + 1], offset);
            float c = Vector3.Dot(inverseCells[row + 2], offset), d = 1f - a - b - c;
            if (Mathf.Min(a, b) < -.0001f || Mathf.Min(c, d) < -.0001f) return false;
            lighting = probes[vertices[v]] * a + probes[vertices[v + 1]] * b + probes[vertices[v + 2]] * c + probes[vertices[v + 3]] * d;
            return true;
        }

        private SphericalHarmonicsL2 Sample(Vector3 position, ref int lastCell)
        {
            if (lastCell >= 0 && InterpolateCell(lastCell, position, out var lighting)) return lighting;
            for (int cell = 0; cell < vertices.Length / 4; cell++)
                if (InterpolateCell(cell, position, out lighting))
                {
                    lastCell = cell;
                    return lighting;
                }

            float distance = float.PositiveInfinity;
            int nearest = 0;
            for (int i = 0; i < positions.Length; i++)
            {
                float candidate = (positions[i] - position).sqrMagnitude;
                if (candidate >= distance) continue;
                distance = candidate;
                nearest = i;
            }
            return probes[nearest];
        }

        internal sealed class RendererLighting
        {
            private readonly BloodstrikeLegacyProbes source;
            private readonly Renderer renderer;
            private readonly MaterialPropertyBlock properties = new();
            private readonly SphericalHarmonicsL2[] sample = new SphericalHarmonicsL2[1];
            private int cell = -1;
            private Vector3 lastPosition = Vector3.positiveInfinity;

            internal RendererLighting(BloodstrikeLegacyProbes source, Renderer renderer)
            {
                this.source = source;
                this.renderer = renderer;
                renderer.lightProbeUsage = LightProbeUsage.CustomProvided;
            }

            internal void Update()
            {
                if (!renderer.gameObject.activeInHierarchy) return;
                Vector3 position = renderer.bounds.center;
                if ((position - lastPosition).sqrMagnitude < .000625f) return;
                lastPosition = position;
                sample[0] = source.Sample(position, ref cell);
                if (source.bakedWeight > 0f)
                {
                    LightProbes.GetInterpolatedProbe(position, null, out var baked);
                    sample[0] = sample[0] * (1f - source.bakedWeight) + baked * source.bakedWeight;
                }
                renderer.GetPropertyBlock(properties);
                properties.CopySHCoefficientArraysFrom(sample);
                renderer.SetPropertyBlock(properties);
            }
        }
    }
}
