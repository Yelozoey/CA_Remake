using UnityEngine;

namespace AuthorityPilot
{
    public sealed class PilotLegacyLightmap : MonoBehaviour
    {
        [SerializeField] private Texture2D atlas;
        [SerializeField] private Renderer[] surfaces;
        [SerializeField] private Vector4[] offsets;

        public void SetSource(Texture2D texture, Renderer[] renderers, Vector4[] tilingOffsets)
        {
            atlas = texture;
            surfaces = renderers;
            offsets = tilingOffsets;
        }

        public void Apply()
        {
            if (atlas == null || surfaces == null || offsets == null || surfaces.Length != offsets.Length)
                throw new System.InvalidOperationException("The scene's lightmap binding is incomplete");
            LightmapSettings.lightmapsMode = LightmapsMode.NonDirectional;
            LightmapSettings.lightmaps = new[] { new LightmapData { lightmapColor = atlas } };
            for (int index = 0; index < surfaces.Length; index++)
            {
                surfaces[index].lightmapIndex = 0;
                // Combined meshes have the atlas transform in their UVs already.
                if (!surfaces[index].isPartOfStaticBatch)
                    surfaces[index].lightmapScaleOffset = offsets[index];
            }
        }
    }
}
