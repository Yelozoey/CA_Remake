using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityPilot
{
    public sealed class PilotWindowsVisuals : MonoBehaviour
    {
        [SerializeField] private Shader gradeShader, reflectionShader, characterContactShader;
        private readonly Dictionary<Material, Material> reflectionMaterials = new();
        private readonly HashSet<Texture2D> filtered = new();
        internal readonly Dictionary<Transform, (Renderer[] Renderers, Vector4 Shadow)> ContactActors = new();
        private ReflectionProbe[] probes;
        private ReflectionProbe sampledProbe;
        internal bool CharacterContactOnly => characterContactShader != null;

        public void SetShaders(Shader grade, Shader reflection)
        {
            gradeShader = grade;
            reflectionShader = reflection;
        }

        public void SetCharacterContactShader(Shader shader) => characterContactShader = shader;

        public void Apply(Camera camera, Scene scene)
        {
            if (CharacterContactOnly)
            {
                if (!camera.TryGetComponent<PilotCharacterContact>(out var contact))
                    contact = camera.gameObject.AddComponent<PilotCharacterContact>();
                contact.Configure(this, characterContactShader);
                return;
            }
            QualitySettings.antiAliasing = 4;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
            camera.allowMSAA = true;
            foreach (var root in scene.GetRootGameObjects())
                foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>())
                    if (renderer.enabled)
                        foreach (var material in renderer.sharedMaterials) FilterMaterial(material);

            if (!camera.TryGetComponent<PilotWindowsGrade>(out var effect))
                effect = camera.gameObject.AddComponent<PilotWindowsGrade>();
            LoadProbes(scene);
            effect.Configure(this, gradeShader);
            Debug.Log($"[CA Windows visuals] MSAA={QualitySettings.antiAliasing} filtered textures={filtered.Count} reflection probes={probes.Length}");
        }

        private void LoadProbes(Scene scene)
        {
            if (probes != null) return;
            var probeList = new List<ReflectionProbe>();
            foreach (var root in scene.GetRootGameObjects())
                probeList.AddRange(root.GetComponentsInChildren<ReflectionProbe>());
            probes = probeList.ToArray();
        }

        internal void SetContactActor(Transform actor, Renderer[] renderers, Vector3 feet)
        {
            const float maximumHeight = 1.55f;
            Vector4 shadow = new(feet.x, feet.y, feet.z, maximumHeight);
            if (Physics.Raycast(feet + Vector3.up * .22f, Vector3.down, out var ground,
                maximumHeight + .22f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                && ground.normal.y > .52f)
            {
                float height = Mathf.Max(0f, feet.y - ground.point.y);
                shadow = new Vector4(ground.point.x, ground.point.y, ground.point.z, height);
            }
            ContactActors[actor] = (renderers, shadow);
        }

        private void FilterMaterial(Material material)
        {
            if (material == null) return;
            foreach (string property in material.GetTexturePropertyNames())
            {
                if (material.GetTexture(property) is not Texture2D texture || texture.mipmapCount <= 1 || !filtered.Add(texture))
                    continue;
                texture.filterMode = FilterMode.Trilinear;
                texture.anisoLevel = 8;
            }
        }

        internal void BindWeaponReflection(Renderer renderer)
        {
            if (reflectionShader == null) return;
            var materials = renderer.sharedMaterials;
            if (materials.Length != 1 || materials[0] == null || materials[0].mainTexture == null) return;
            var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh == null || mesh.subMeshCount != 1) return;
            var original = materials[0];
            FilterMaterial(original);
            if (!reflectionMaterials.TryGetValue(original, out var reflection))
            {
                reflection = new Material(reflectionShader) { mainTexture = original.mainTexture,
                    mainTextureScale = original.mainTextureScale, mainTextureOffset = original.mainTextureOffset };
                if (original.HasProperty("_BumpMap") && original.GetTexture("_BumpMap") != null)
                    reflection.SetTexture("_BumpMap", original.GetTexture("_BumpMap"));
                reflectionMaterials.Add(original, reflection);
                Debug.Log($"[CA Windows visuals] weapon reflection pass on {original.name}");
            }
            // A second material renders the same one-submesh weapon part over the original shading.
            renderer.sharedMaterials = new[] { original, reflection };
        }

        internal void SelectReflection(Vector3 cameraPosition)
        {
            var nearest = ReflectionAt(cameraPosition);
            if (nearest == null || nearest == sampledProbe) return;
            sampledProbe = nearest;
            Shader.SetGlobalTexture("_CAWeaponReflection", nearest.texture);
            Shader.SetGlobalVector("_CAReflectionCenter", nearest.transform.position);
            Shader.SetGlobalVector("_CAReflectionMin", nearest.bounds.min);
            Shader.SetGlobalVector("_CAReflectionMax", nearest.bounds.max);
        }

        private ReflectionProbe ReflectionAt(Vector3 position)
        {
            LoadProbes(gameObject.scene);
            ReflectionProbe nearest = null;
            float shortest = float.PositiveInfinity;
            foreach (var probe in probes)
            {
                if (probe.texture == null) continue;
                float distance = (position - probe.transform.position).sqrMagnitude;
                if (distance >= shortest) continue;
                nearest = probe;
                shortest = distance;
            }
            return nearest;
        }

        private void OnDestroy()
        {
            foreach (var material in reflectionMaterials.Values) Destroy(material);
        }
    }
}
