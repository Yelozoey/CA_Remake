using UnityEngine;

namespace AuthorityPilot
{
    [ExecuteAlways]
    [RequireComponent(typeof(Camera))]
    public sealed class PilotWindowsGrade : MonoBehaviour
    {
        private Material material;
        private PilotWindowsVisuals profile;

        internal void Configure(PilotWindowsVisuals visuals, Shader shader)
        {
            profile = visuals;
            if (material == null && shader != null && shader.isSupported) material = new Material(shader);
        }

        private void OnPreCull()
        {
            if (profile != null) profile.SelectReflection(transform.position);
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (material == null)
            {
                Graphics.Blit(source, destination);
                return;
            }

            var highlights = RenderTexture.GetTemporary(Mathf.Max(1, source.width / 2), Mathf.Max(1, source.height / 2),
                0, source.format);
            try
            {
                highlights.filterMode = FilterMode.Bilinear;
                Graphics.Blit(source, highlights, material, 0);
                material.SetTexture("_Highlights", highlights);
                Graphics.Blit(source, destination, material, 1);
            }
            finally { RenderTexture.ReleaseTemporary(highlights); }
        }

        private void OnDestroy()
        {
            if (material == null) return;
            if (Application.isPlaying) Destroy(material);
            else DestroyImmediate(material);
        }
    }
}
