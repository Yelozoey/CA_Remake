using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace AuthorityPilot
{
    [ExecuteAlways]
    [RequireComponent(typeof(Camera))]
    public sealed class PilotCharacterContact : MonoBehaviour
    {
        private const int MaxActors = 16;
        private readonly Vector4[] visibleShadows = new Vector4[MaxActors];
        private readonly List<Material> rendererMaterials = new();
        private Camera worldCamera;
        private CommandBuffer actorPass;
        private Material material;
        private RenderTexture actorDepth;
        private PilotWindowsVisuals profile;
        private int visibleCount;
        private string captureDirectory;

        internal void Configure(PilotWindowsVisuals visuals, Shader shader)
        {
            if (actorPass != null || !shader.isSupported || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat))
                return;
            profile = visuals;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            worldCamera = GetComponent<Camera>();
            worldCamera.depthTextureMode |= DepthTextureMode.Depth;
            actorPass = new CommandBuffer { name = "Bloodstrike character depth" };
            worldCamera.AddCommandBuffer(CameraEvent.BeforeImageEffects, actorPass);
            Debug.Log("[CA Character Contact] original map with character AO and contact shadows");
        }

        internal void CaptureNextFrame(string directory) => captureDirectory = directory;

        private void OnPreCull()
        {
            if (actorPass == null || profile == null) return;
            actorPass.Clear();
            visibleCount = 0;
            if (profile.ContactActors.Count == 0) return;

            int width = Mathf.Max(1, worldCamera.pixelWidth);
            int height = Mathf.Max(1, worldCamera.pixelHeight);
            if (actorDepth == null || actorDepth.width != width || actorDepth.height != height)
            {
                DisposeObject(actorDepth);
                actorDepth = new RenderTexture(width, height, 24, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
                {
                    name = "Bloodstrike character depth",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
            }

            actorPass.SetRenderTarget(actorDepth);
            actorPass.ClearRenderTarget(true, true, Color.clear);
            foreach (var actor in profile.ContactActors.Values)
            {
                var screen = worldCamera.WorldToViewportPoint((Vector3)actor.Shadow);
                if (screen.z < .12f || screen.z > 28f ||
                    screen.x < -.4f || screen.x > 1.4f || screen.y < -.55f || screen.y > 1.4f) continue;
                visibleShadows[visibleCount++] = actor.Shadow;
                foreach (var renderer in actor.Renderers)
                    if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy)
                    {
                        renderer.GetSharedMaterials(rendererMaterials);
                        for (int i = 0; i < rendererMaterials.Count; i++)
                            actorPass.DrawRenderer(renderer, material, i, 0);
                    }
                if (visibleCount == MaxActors) break;
            }
            actorPass.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (visibleCount == 0 || material == null)
            {
                Graphics.Blit(source, destination);
                return;
            }

            var contact = RenderTexture.GetTemporary(Mathf.Max(1, source.width / 2), Mathf.Max(1, source.height / 2),
                0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            try
            {
                contact.filterMode = FilterMode.Bilinear;
                var projection = worldCamera.projectionMatrix;
                material.SetVector("_ContactProjection", new Vector4(projection.m00, projection.m11, 0f, 0f));
                material.SetVector("_ContactTexel", new Vector4(1f / source.width, 1f / source.height, 0f, 0f));
                material.SetMatrix("_ContactViewToWorld", worldCamera.cameraToWorldMatrix);
                material.SetVectorArray("_ContactShadows", visibleShadows);
                material.SetInt("_ContactShadowCount", visibleCount);
                material.SetTexture("_CharacterDepth", actorDepth);
                Graphics.Blit(source, contact, material, 2);
                material.SetTexture("_ContactLighting", contact);
                if (captureDirectory != null) CaptureComparison(source, contact);
                Graphics.Blit(source, destination, material, 1);
            }
            finally { RenderTexture.ReleaseTemporary(contact); }
        }

        private void CaptureComparison(RenderTexture source, RenderTexture contact)
        {
            string directory = captureDirectory;
            captureDirectory = null;
            var frame = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(source, frame);
                DisposeObject(SaveFrame(frame, Path.Combine(directory, "character-effect-off.png")));
                Graphics.Blit(source, frame, material, 1);
                DisposeObject(SaveFrame(frame, Path.Combine(directory, "character-effect-on.png")));
                var mask = SaveFrame(contact, Path.Combine(directory, "character-effect-mask.png"));
                int occluded = 0, shadowed = 0;
                foreach (var pixel in mask.GetPixels32())
                {
                    if (pixel.r < 250) occluded++;
                    if (pixel.g < 250) shadowed++;
                }
                DisposeObject(mask);
                Debug.Log($"[CA Character Contact] frame: AO pixels={occluded} shadow pixels={shadowed}");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(frame);
            }
        }

        private static Texture2D SaveFrame(RenderTexture frame, string path)
        {
            RenderTexture.active = frame;
            var image = new Texture2D(frame.width, frame.height, TextureFormat.RGB24, false, true);
            image.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0, false);
            File.WriteAllBytes(path, image.EncodeToPNG());
            return image;
        }

        private void OnDestroy()
        {
            if (actorPass != null)
            {
                worldCamera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, actorPass);
                actorPass.Release();
            }
            DisposeObject(actorDepth);
            DisposeObject(material);
        }

        private static void DisposeObject(Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value);
            else DestroyImmediate(value);
        }
    }
}
