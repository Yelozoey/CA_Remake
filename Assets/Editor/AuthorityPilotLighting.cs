using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AuthorityPilot;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public static class AuthorityPilotLighting
{
    private const string Map = "Assets/08_Scenes/Scene/S_bloodstrike.unity";
    private const string LegacyAtlas = "Assets/04_Textures/General/Scene/S_bloodstrike/LightmapFar-0.png";
    private const string PreviewFolder = "Assets/AuthorityPilot/LightingPreview";
    private const string RebakeFolder = PreviewFolder + "/RebakeLit";
    internal const string BakedMap = RebakeFolder + "/S_bloodstrike_Baked.unity";
    private const string WindowsFolder = PreviewFolder + "/FishNetWindows";
    internal const string WindowsMap = WindowsFolder + "/S_bloodstrike_WindowsVisual.unity";
    private const string LegacyMap = AuthorityPilotBuild.LegacyMap;
    private const string WindowsOriginalFolder = PreviewFolder + "/WindowsOriginal";
    internal const string WindowsOriginalMap = WindowsOriginalFolder + "/S_bloodstrike_LegacyAtlas.unity";
    private static readonly (string Name, Vector3 From, Vector3 At)[] Views =
    {
        ("alliance", new Vector3(22.47f, 1.73f, 9.78f), new Vector3(10.7f, 1.63f, 9.78f)),
        ("rival", new Vector3(-16.57f, 1.73f, -8.36f), new Vector3(-16.57f, 1.63f, 3.8f)),
        ("corridor", new Vector3(-6f, 1.73f, -8.36f), new Vector3(8f, 1.63f, -8.36f)),
    };
    private static readonly (string Name, Vector3 From, Vector3 At)[] WindowsViews =
    {
        Views[0], Views[1],
        ("corridor", new Vector3(-16.57f, 1.73f, -4.15f), new Vector3(-15.8f, 1.64f, -10.7f)),
    };

    public static void Compare()
    {
        string output = OutputPath();
        var scene = EditorSceneManager.OpenScene(Map, OpenSceneMode.Single);
        var meshes = SceneComponents<MeshRenderer>(scene);
        Report("imported", meshes);
        Capture(output, "imported");
        BindLegacyAtlas(meshes);
        Report("legacy-atlas", meshes);
        Capture(output, "legacy-atlas");
    }

    public static void Bake()
    {
        string output = OutputPath();
        if (!AssetDatabase.IsValidFolder(PreviewFolder))
            AssetDatabase.CreateFolder("Assets/AuthorityPilot", "LightingPreview");
        if (!AssetDatabase.IsValidFolder(RebakeFolder))
            AssetDatabase.CreateFolder(PreviewFolder, Path.GetFileName(RebakeFolder));
        if (File.Exists(BakedMap) || !AssetDatabase.CopyAsset(Map, BakedMap))
            throw new IOException($"The lighting bake needs a fresh preview scene at {BakedMap}");

        var scene = EditorSceneManager.OpenScene(BakedMap, OpenSceneMode.Single);
        Lightmapping.Clear();
        var meshes = SceneComponents<MeshRenderer>(scene);
        var settings = new LightingSettings
        {
            lightmapper = LightingSettings.Lightmapper.ProgressiveCPU,
            bakedGI = true,
            realtimeGI = false,
            lightmapResolution = 7f,
            lightmapMaxSize = 1024,
            directSampleCount = 16,
            indirectSampleCount = 32,
            environmentSampleCount = 32,
            maxBounces = 2,
            ao = true,
            aoMaxDistance = 1.3f,
        };
        AssetDatabase.CreateAsset(settings, RebakeFolder + "/Preview.lighting");
        Lightmapping.lightingSettings = settings;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(.28f, .30f, .33f);

        int contributors = 0;
        var converted = new Dictionary<Mesh, Mesh>();
        var proxyRoot = new GameObject("Static surfaces for the lighting preview").transform;
        foreach (var renderer in meshes)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = filter?.sharedMesh;
            if (mesh == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                renderer.gameObject.name.IndexOf("sky", StringComparison.OrdinalIgnoreCase) >= 0 ||
                !renderer.sharedMaterials.Any(material => material != null && material.renderQueue < 2500))
                continue;
            if (!converted.TryGetValue(mesh, out var compatible))
            {
                compatible = NormalizeMeshForBaking(mesh);
                converted.Add(mesh, compatible);
            }
            AddBakeSurface(renderer, compatible, proxyRoot, contributors, RebakeFolder);
            contributors++;
        }
        foreach (var mesh in converted.Values) UnityEngine.Object.DestroyImmediate(mesh);
        foreach (var light in SceneComponents<Light>(scene))
        {
            light.lightmapBakeType = LightmapBakeType.Baked;
            if (light.type == LightType.Point && light.intensity <= .11f)
                light.intensity = .25f;
        }
        var sun = new GameObject("Preview indirect daylight").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(.91f, .94f, 1f);
        sun.intensity = .75f;
        sun.shadows = LightShadows.Soft;
        sun.lightmapBakeType = LightmapBakeType.Baked;
        sun.transform.rotation = Quaternion.Euler(51f, -52f, 0f);
        Physics.SyncTransforms();
        foreach (float z in new[] { -8.1f, 8.2f })
            foreach (float x in new[] { -17f, -9f, -1f, 7f, 16f, 21f })
                AddCorridorFill(x, z);
        AddCorridorFill(-16f, -.7f);
        AddCorridorFill(21f, 1.1f);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Capture(output, "bake-geometry");
        Debug.Log($"[Lighting preview] Baking {contributors} static mesh renderers");
        if (!Lightmapping.Bake())
            throw new InvalidOperationException("Unity lightmapping returned failure");
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();

        // Reopen the serialized scene so screenshots use the same asset bindings as a build.
        EditorSceneManager.OpenScene(Map, OpenSceneMode.Single);
        scene = EditorSceneManager.OpenScene(BakedMap, OpenSceneMode.Single);
        meshes = SceneComponents<MeshRenderer>(scene);
        int mapped = Report("baked", meshes);
        if (mapped == 0 || Lightmapping.lightingDataAsset == null)
            throw new InvalidDataException("The saved preview has no usable baked lightmap bindings");
        Capture(output, "baked");
    }

    private static void AddCorridorFill(float x, float z)
    {
        var point = new Vector3(x, 1.7f, z);
        if (Physics.Raycast(point, Vector3.up, out var ceiling, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            point.y = Mathf.Max(point.y, ceiling.point.y - .35f);
        else
            point.y = 2.35f;
        AddFill(point, 7f, 1.85f);
    }

    public static void BakeWindowsVisual()
    {
        string output = OutputPath("Reports/FishNet/WindowsVisual");
        if (!AssetDatabase.IsValidFolder(WindowsFolder))
            AssetDatabase.CreateFolder(PreviewFolder, Path.GetFileName(WindowsFolder));
        if (File.Exists(WindowsMap) || !AssetDatabase.CopyAsset(Map, WindowsMap))
            throw new IOException($"The Windows visual bake needs a fresh scene at {WindowsMap}");

        var scene = EditorSceneManager.OpenScene(WindowsMap, OpenSceneMode.Single);
        Lightmapping.Clear();
        var settings = new LightingSettings
        {
            lightmapper = LightingSettings.Lightmapper.ProgressiveCPU,
            bakedGI = true,
            realtimeGI = false,
            directionalityMode = LightmapsMode.CombinedDirectional,
            lightmapResolution = 13f,
            lightmapMaxSize = 1024,
            directSampleCount = 32,
            indirectSampleCount = 96,
            environmentSampleCount = 64,
            maxBounces = 3,
            ao = true,
            aoMaxDistance = .85f,
            aoExponentDirect = .12f,
            aoExponentIndirect = .95f,
        };
        AssetDatabase.CreateAsset(settings, WindowsFolder + "/WindowsGI.lighting");
        Lightmapping.lightingSettings = settings;
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(.29f, .31f, .33f);
        RenderSettings.ambientEquatorColor = new Color(.23f, .25f, .26f);
        RenderSettings.ambientGroundColor = new Color(.17f, .18f, .19f);

        var meshes = SceneComponents<MeshRenderer>(scene);
        var converted = new Dictionary<Mesh, Mesh>();
        var proxyRoot = new GameObject("Static surfaces for Windows GI").transform;
        int contributors = 0;
        foreach (var renderer in meshes)
        {
            var mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                renderer.name.IndexOf("sky", StringComparison.OrdinalIgnoreCase) >= 0 ||
                !renderer.sharedMaterials.Any(material => material != null && material.renderQueue < 2500))
                continue;
            if (!converted.TryGetValue(mesh, out var compatible))
            {
                compatible = NormalizeMeshForBaking(mesh);
                converted.Add(mesh, compatible);
            }
            AddBakeSurface(renderer, compatible, proxyRoot, contributors++, WindowsFolder);
        }
        foreach (var mesh in converted.Values) UnityEngine.Object.DestroyImmediate(mesh);
        foreach (var light in SceneComponents<Light>(scene))
        {
            light.lightmapBakeType = LightmapBakeType.Baked;
            if (light.type == LightType.Point && light.intensity <= .11f)
                light.intensity = .23f;
        }

        var skyFill = new GameObject("Neutral indirect daylight").AddComponent<Light>();
        skyFill.type = LightType.Directional;
        skyFill.color = new Color(.94f, .96f, 1f);
        skyFill.intensity = .63f;
        skyFill.shadows = LightShadows.Soft;
        skyFill.lightmapBakeType = LightmapBakeType.Baked;
        skyFill.transform.rotation = Quaternion.Euler(51f, -52f, 0f);

        // Supplemental ceiling fills keep the inner corridor readable after AO, using the original fixtures as key lights.
        Physics.SyncTransforms();
        foreach (float z in new[] { -8.2f, 8.8f })
            foreach (float x in new[] { -19f, -13f, -7f, -1f, 5f, 11f, 17f, 22f })
                AddWindowsCeilingFill(x, z);
        foreach (float x in new[] { -16.6f, 21.4f })
            foreach (float z in new[] { -3.4f, 1.8f, 6f })
                AddWindowsCeilingFill(x, z);

        const string probeSource = "Assets/08_Scenes/LegacyBake/Lighting/S_bloodstrike/LightProbes.asset";
        var raw = File.ReadAllText(probeSource);
        int start = raw.IndexOf("  bakedPositions:", StringComparison.Ordinal);
        int end = raw.IndexOf("  bakedCoefficients:", StringComparison.Ordinal);
        var positions = Regex.Matches(raw[start..end], @"\{x: ([^,]+), y: ([^,]+), z: ([^}]+)\}")
            .Cast<Match>().Select(match => new Vector3(ProbeCoordinate(match, 1), ProbeCoordinate(match, 2), ProbeCoordinate(match, 3))).ToArray();
        if (positions.Length == 0) throw new InvalidDataException("The original map has no probe positions.");
        new GameObject("Windows GI probe positions").AddComponent<LightProbeGroup>().probePositions = positions;

        // Remove map cameras from the captures and leave lighting available to the gameplay camera.
        foreach (var originalCamera in SceneComponents<Camera>(scene)) originalCamera.enabled = false;
        EditorSceneManager.SaveScene(scene);
        Debug.Log($"[Windows visuals] baking surfaces={contributors} light probes={positions.Length}");
        if (!Lightmapping.Bake()) throw new InvalidOperationException("The Windows GI bake failed.");
        EditorSceneManager.SaveScene(scene);
        if (Report("windows-gi", SceneComponents<MeshRenderer>(scene)) == 0)
            throw new InvalidDataException("The Windows GI bake has no lightmap bindings.");
        LightProbes.Tetrahedralize();
        Debug.Log($"[Windows visuals] baked light probes={LightmapSettings.lightProbes?.count ?? 0}");

        BakeReflection("Rival", new Vector3(-16.57f, 1.7f, -4.5f), new Vector3(19f, 7f, 31f));
        BakeReflection("Alliance", new Vector3(18.5f, 1.7f, 9.78f), new Vector3(20f, 7f, 24f));
        BakeReflection("Corridor", new Vector3(-2.0f, 1.7f, -8.4f), new Vector3(24f, 7f, 21f));
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Capture(output, "windows-gi", views: WindowsViews);
    }

    private static float ProbeCoordinate(Match match, int index) => float.Parse(match.Groups[index].Value, CultureInfo.InvariantCulture);

    public static void CompareWindowsVisual()
    {
        string output = OutputPath("Reports/FishNet/WindowsVisual");
        var baseline = EditorSceneManager.OpenScene(LegacyMap, OpenSceneMode.Single);
        foreach (var binding in SceneComponents<PilotLegacyLightmap>(baseline)) binding.Apply();
        Capture(output, "apk-reference", originalQuality: true, views: WindowsViews);

        var profile = PrepareWindowsVisualScene();
        Capture(output, "windows-tuned", profile, views: WindowsViews);
    }

    internal static void PrepareWindowsOriginal()
    {
        if (!AssetDatabase.IsValidFolder(WindowsOriginalFolder))
            AssetDatabase.CreateFolder(PreviewFolder, Path.GetFileName(WindowsOriginalFolder));
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(WindowsOriginalMap) == null &&
            !AssetDatabase.CopyAsset(LegacyMap, WindowsOriginalMap))
            throw new IOException($"Could not copy the original atlas scene to {WindowsOriginalMap}");

        string output = Array.IndexOf(Environment.GetCommandLineArgs(), "-pilotLightingOutput") >= 0
            ? OutputPath("Reports/FishNet/WindowsOriginal") : null;
        if (output != null)
        {
            var baseline = EditorSceneManager.OpenScene(LegacyMap, OpenSceneMode.Single);
            foreach (var binding in SceneComponents<PilotLegacyLightmap>(baseline)) binding.Apply();
            Capture(output, "original", originalQuality: true, views: WindowsViews);
        }

        var scene = EditorSceneManager.OpenScene(WindowsOriginalMap, OpenSceneMode.Single);
        // Only strip unresolved components on this generated Windows scene, never on the imported source.
        int removed = 0;
        foreach (var node in SceneComponents<Transform>(scene))
            if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(node.gameObject) != 0)
                removed += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(node.gameObject);
        if (removed > 0) Debug.Log($"[CA Build] Windows map removed {removed} unresolved legacy component references.");
        var profile = SceneComponents<PilotWindowsVisuals>(scene).SingleOrDefault();
        if (profile == null) profile = new GameObject("Character contact lighting").AddComponent<PilotWindowsVisuals>();
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/AuthorityPilot/CharacterContact.shader");
        if (shader == null) throw new InvalidDataException("Missing character contact shader.");
        profile.SetCharacterContactShader(shader);
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save the Windows original lighting scene.");
        if (output != null)
        {
            foreach (var binding in SceneComponents<PilotLegacyLightmap>(scene)) binding.Apply();
            Capture(output, "character-contact", profile, originalQuality: true, views: WindowsViews);
        }
    }

    internal static PilotWindowsVisuals PrepareWindowsVisualScene()
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(WindowsMap) == null)
            throw new FileNotFoundException("Bake the Windows visual scene before building.", WindowsMap);
        var scene = EditorSceneManager.OpenScene(WindowsMap, OpenSceneMode.Single);
        var profile = SceneComponents<PilotWindowsVisuals>(scene).SingleOrDefault();
        if (profile == null)
            profile = new GameObject("Windows visual settings").AddComponent<PilotWindowsVisuals>();
        var grade = AssetDatabase.LoadAssetAtPath<Shader>("Assets/AuthorityPilot/WindowsGrade.shader");
        var reflection = AssetDatabase.LoadAssetAtPath<Shader>("Assets/AuthorityPilot/WindowsWeaponReflection.shader");
        if (grade == null || reflection == null) throw new InvalidDataException("Missing the Windows visual shaders.");
        profile.SetShaders(grade, reflection);
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save the Windows visual scene.");
        return profile;
    }

    private static void AddWindowsCeilingFill(float x, float z)
    {
        var point = new Vector3(x, 1.7f, z);
        point.y = Physics.Raycast(point, Vector3.up, out var ceiling, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
            ? Mathf.Max(point.y, ceiling.point.y - .42f) : 2.35f;
        var light = new GameObject("Neutral ceiling bounce").AddComponent<Light>();
        light.transform.position = point;
        light.type = LightType.Point;
        light.lightmapBakeType = LightmapBakeType.Baked;
        light.color = new Color(.97f, .98f, 1f);
        light.range = 9f;
        light.intensity = 1.65f;
        light.shadows = LightShadows.Soft;
    }

    private static void BakeReflection(string name, Vector3 position, Vector3 size)
    {
        var probe = new GameObject(name + " reflections").AddComponent<ReflectionProbe>();
        probe.transform.position = position;
        probe.mode = ReflectionProbeMode.Custom;
        probe.size = size;
        probe.boxProjection = true;
        probe.blendDistance = 2.5f;
        probe.resolution = 128;
        probe.clearFlags = UnityEngine.Rendering.ReflectionProbeClearFlags.SolidColor;
        probe.backgroundColor = new Color(.15f, .16f, .17f);
        probe.shadowDistance = 20f;
        probe.farClipPlane = 60f;
        string path = $"{WindowsFolder}/{name}Reflection.exr";
        if (!Lightmapping.BakeReflectionProbe(probe, path))
            throw new InvalidOperationException($"The reflection bake failed for {name}.");
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        probe.customBakedTexture = AssetDatabase.LoadAssetAtPath<Cubemap>(path);
        if (probe.customBakedTexture == null) throw new InvalidDataException($"No cubemap was imported for {name}.");
        Debug.Log($"[Windows visuals] reflection {name} {probe.customBakedTexture.width}px");
    }

    private static void AddBakeSurface(MeshRenderer source, Mesh compatible, Transform root, int index, string folder)
    {
        // The old mesh positions are already in the static batch's space.
        // Use that space and keep exactly the submeshes assigned to this renderer.
        var original = new SerializedObject(source);
        int first = original.FindProperty("m_StaticBatchInfo.firstSubMesh").intValue;
        int count = original.FindProperty("m_StaticBatchInfo.subMeshCount").intValue;
        bool combined = count > 0;
        var batchRoot = original.FindProperty("m_StaticBatchRoot").objectReferenceValue as Transform;
        Matrix4x4 world = combined ? (batchRoot != null ? batchRoot.localToWorldMatrix : Matrix4x4.identity)
            : source.transform.localToWorldMatrix;
        if (!combined) count = compatible.subMeshCount;
        var instances = new CombineInstance[count];
        for (int submesh = 0; submesh < count; submesh++)
            instances[submesh] = new CombineInstance { mesh = compatible, subMeshIndex = first + submesh, transform = world };
        var mesh = new Mesh { name = source.name + " bake surface", indexFormat = IndexFormat.UInt32 };
        mesh.CombineMeshes(instances, mergeSubMeshes: false, useMatrices: true);
        AssetDatabase.CreateAsset(mesh, $"{folder}/Surface-{index}.asset");

        var proxy = new GameObject(source.name + " bake surface");
        proxy.transform.SetParent(root, false);
        proxy.layer = source.gameObject.layer;
        proxy.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = proxy.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = source.sharedMaterials;
        renderer.shadowCastingMode = source.shadowCastingMode;
        renderer.receiveShadows = source.receiveShadows;
        GameObjectUtility.SetStaticEditorFlags(proxy, StaticEditorFlags.ContributeGI);
        renderer.receiveGI = ReceiveGI.Lightmaps;
        source.enabled = false;
    }

    public static void PrepareLegacyScene()
    {
        if (!AssetDatabase.IsValidFolder(PreviewFolder))
            AssetDatabase.CreateFolder("Assets/AuthorityPilot", "LightingPreview");
        if (File.Exists(LegacyMap) || !AssetDatabase.CopyAsset(Map, LegacyMap))
            throw new IOException($"The original atlas needs a fresh preview scene at {LegacyMap}");
        var scene = EditorSceneManager.OpenScene(LegacyMap, OpenSceneMode.Single);
        var meshes = SceneComponents<MeshRenderer>(scene);
        BindLegacyAtlas(meshes);
        if (Report("legacy-build-scene", meshes) == 0)
            throw new InvalidDataException("No compatible original atlas bindings were recovered");
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        string output = OutputPath();
        Capture(output, "legacy-package");
    }

    private static Mesh NormalizeMeshForBaking(Mesh source)
    {
        var mesh = new Mesh { name = source.name + " bake copy", indexFormat = source.indexFormat };
        mesh.vertices = source.vertices;
        mesh.normals = source.normals;
        mesh.tangents = source.tangents;
        mesh.colors32 = source.colors32;
        var uv = new List<Vector2>();
        for (int channel = 0; channel <= 1; channel++)
        {
            source.GetUVs(channel, uv);
            if (uv.Count > 0) mesh.SetUVs(channel, uv);
        }
        mesh.subMeshCount = source.subMeshCount;
        for (int index = 0; index < source.subMeshCount; index++)
            mesh.SetIndices(source.GetIndices(index), source.GetTopology(index), index, false);
        mesh.bounds = source.bounds;
        if (mesh.normals.Length == 0) mesh.RecalculateNormals();
        return mesh;
    }

    private static void AddFill(Vector3 position, float range, float intensity)
    {
        var light = new GameObject("Preview corridor fill").AddComponent<Light>();
        light.type = LightType.Point;
        light.lightmapBakeType = LightmapBakeType.Baked;
        light.color = new Color(1f, .91f, .80f);
        light.range = range;
        light.intensity = intensity;
        light.shadows = LightShadows.Soft;
        light.transform.position = position;
    }

    private static T[] SceneComponents<T>(Scene scene) where T : Component =>
        scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true)).ToArray();

    private static int Report(string label, MeshRenderer[] meshes)
    {
        var atlases = LightmapSettings.lightmaps;
        int mapped = meshes.Count(renderer => renderer.lightmapIndex >= 0 && renderer.lightmapIndex < atlases.Length);
        int uv2 = meshes.Count(renderer => renderer.GetComponent<MeshFilter>()?.sharedMesh?.HasVertexAttribute(VertexAttribute.TexCoord1) == true);
        string shaders = string.Join(", ", meshes.SelectMany(renderer => renderer.sharedMaterials)
            .Where(material => material != null && material.shader != null).Select(material => material.shader.name).Distinct().OrderBy(name => name));
        Debug.Log($"[Lighting preview] {label}: atlases={atlases.Length} mapped={mapped}/{meshes.Length} uv2={uv2} data={Lightmapping.lightingDataAsset != null}; {shaders}");
        return mapped;
    }

    private static void BindLegacyAtlas(MeshRenderer[] meshes)
    {
        var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(LegacyAtlas);
        if (atlas == null)
            throw new FileNotFoundException("Missing the imported lightmap atlas", LegacyAtlas);
        var offsets = new Dictionary<ulong, Vector4>();
        const string rendererBlock = @"^--- !u!23 &(\d+)\r?\n(?<body>[\s\S]*?)(?=^--- |\z)";
        const string offsetField = @"m_LightmapTilingOffset: \{x: ([^,]+), y: ([^,]+), z: ([^,]+), w: ([^}]+)\}";
        foreach (Match block in Regex.Matches(File.ReadAllText(Map), rendererBlock, RegexOptions.Multiline))
        {
            string body = block.Groups["body"].Value;
            if (!Regex.IsMatch(body, @"(?m)^  m_LightmapIndex: 0\r?$")) continue;
            var match = Regex.Match(body, offsetField);
            if (!match.Success) continue;
            float Read(int index) => float.Parse(match.Groups[index].Value, CultureInfo.InvariantCulture);
            offsets.Add(ulong.Parse(block.Groups[1].Value, CultureInfo.InvariantCulture),
                new Vector4(Read(1), Read(2), Read(3), Read(4)));
        }
        var surfaces = new List<Renderer>();
        var tiling = new List<Vector4>();
        foreach (var renderer in meshes)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(renderer);
            if (!offsets.TryGetValue(id.targetObjectId, out var offset)) continue;
            surfaces.Add(renderer);
            tiling.Add(offset);
        }
        var binding = new GameObject("Legacy lightmap binding").AddComponent<PilotLegacyLightmap>();
        binding.SetSource(atlas, surfaces.ToArray(), tiling.ToArray());
        binding.Apply();
    }

    private static string OutputPath(string fallback = null)
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-pilotLightingOutput");
        if (index < 0 && fallback == null || index >= 0 && index + 1 >= args.Length)
            throw new ArgumentException("Supply -pilotLightingOutput followed by an output directory");
        string output = Path.GetFullPath(index < 0 ? fallback : args[index + 1]);
        Directory.CreateDirectory(output);
        return output;
    }

    private static void Capture(string output, string method, PilotWindowsVisuals profile = null, bool originalQuality = false,
        (string Name, Vector3 From, Vector3 At)[] views = null)
    {
        const int width = 1280, height = 720;
        var camera = new GameObject("Temporary lighting comparison camera").AddComponent<Camera>();
        var frame = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
        var resolved = profile != null ? new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) : null;
        var pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
        var prior = RenderTexture.active;
        int previousAa = QualitySettings.antiAliasing;
        var previousAniso = QualitySettings.anisotropicFiltering;
        try
        {
            if (originalQuality)
            {
                QualitySettings.antiAliasing = 0;
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
            }
            if (profile != null)
            {
                profile.Apply(camera, SceneManager.GetActiveScene());
                frame.antiAliasing = Mathf.Max(1, QualitySettings.antiAliasing);
            }
            camera.targetTexture = frame;
            camera.aspect = width / (float)height;
            camera.fieldOfView = 65f;
            camera.nearClipPlane = .05f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.21f, .27f, .32f);
            foreach (var view in views ?? Views)
            {
                camera.transform.SetPositionAndRotation(view.From, Quaternion.LookRotation(view.At - view.From));
                camera.Render();
                if (resolved != null) Graphics.Blit(frame, resolved);
                RenderTexture.active = resolved != null ? resolved : frame;
                pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                File.WriteAllBytes(Path.Combine(output, $"{view.Name}-{method}.png"), pixels.EncodeToPNG());
            }
        }
        finally
        {
            RenderTexture.active = prior;
            QualitySettings.antiAliasing = previousAa;
            QualitySettings.anisotropicFiltering = previousAniso;
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
            UnityEngine.Object.DestroyImmediate(frame);
            if (resolved != null) UnityEngine.Object.DestroyImmediate(resolved);
            UnityEngine.Object.DestroyImmediate(pixels);
        }
    }
}
