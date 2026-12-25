using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class AuthorityPilotOriginalVisuals
{
    private static readonly (string Name, string Rig)[] Sources =
    {
        ("AK47", "Assets/07_Prefabs/AK47_0.prefab"),
        ("G17", "Assets/07_Prefabs/G17_0.prefab"),
    };
    private const string Destination = "Assets/AuthorityPilot/OriginalPresentation";
    private const string Lobby = "Assets/AuthorityPilot/PilotLobby.unity";
    private static readonly string[] ArmMeshes = { "girlBody3", "boyBody" };
    private static readonly string[] ArmSkins = { "CH_F_W001", "CH_F_M002" };

    public static void BuildWindowsPresentation()
    {
        AuditWeapons();
        PrepareBattleHud();
        AuthorityPilotBuild.BuildWindows();
    }

    public static void PreparePresentation()
    {
        PrepareWeapons();
        PrepareBattleHud();
    }

    private static void PrepareBattleHud()
    {
        string path = $"{Destination}/BattleHudAtlas.png";
        var rgb = new Texture2D(2, 2);
        var alpha = new Texture2D(2, 2);
        try
        {
            var directory = "Assets/04_Textures/General";
            if (!rgb.LoadImage(File.ReadAllBytes($"{directory}/AtlasUI.png")) ||
                !alpha.LoadImage(File.ReadAllBytes($"{directory}/AtlasUIAlpaha.png")) ||
                rgb.width != alpha.width || rgb.height != alpha.height)
                throw new InvalidDataException("Invalid legacy battle atlas color/alpha pair");
            Color32[] colors = rgb.GetPixels32(), opacity = alpha.GetPixels32();
            for (int pixel = 0; pixel < colors.Length; pixel++) colors[pixel].a = opacity[pixel].r;
            rgb.SetPixels32(colors);
            File.WriteAllBytes(path, rgb.EncodeToPNG());
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(rgb);
            UnityEngine.Object.DestroyImmediate(alpha);
        }
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.mipmapEnabled = false;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.maxTextureSize = 2048;
        importer.SaveAndReimport();
        var scene = EditorSceneManager.OpenScene(Lobby);
        var pilot = scene.GetRootGameObjects().Select(g => g.GetComponent<AuthorityPilot.PilotGame>()).First(g => g != null);
        var serialized = new SerializedObject(pilot);
        serialized.FindProperty("originalBattleAtlas").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        serialized.ApplyModifiedPropertiesWithoutUndo();
        EditorSceneManager.SaveScene(scene);
    }

    public static void PrepareWeapons()
    {
        Directory.CreateDirectory(Destination);
        var meshes = new[] { UpgradeArmMesh(0), UpgradeArmMesh(1) };
        var scene = EditorSceneManager.OpenScene(Lobby);
        var pilot = scene.GetRootGameObjects().Select(g => g.GetComponent<AuthorityPilot.PilotGame>()).First(g => g != null);
        var serialized = new SerializedObject(pilot);
        for (int i = 0; i < Sources.Length; i++)
        {
            var source = Sources[i];
            var root = PrefabUtility.LoadPrefabContents(source.Rig);
            try
            {
                foreach (var node in root.GetComponentsInChildren<Transform>(true))
                    GameObjectUtility.RemoveMonoBehavioursWithMissingScript(node.gameObject);
                foreach (var collider in root.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                foreach (var lens in root.GetComponentsInChildren<Camera>(true)) lens.enabled = false;
                foreach (var light in root.GetComponentsInChildren<Light>(true)) light.enabled = false;
                foreach (var effect in root.GetComponentsInChildren<ParticleSystem>(true))
                {
                    var main = effect.main;
                    main.playOnAwake = false;
                }
                foreach (var audio in root.GetComponentsInChildren<AudioSource>(true)) audio.playOnAwake = false;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                }
                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                root.transform.localScale = Vector3.one;
                root.transform.GetChild(0).localPosition = new Vector3(0f, -.01f, 0f);
                var arms = Arms(root);
                string materialPath = $"{Destination}/{source.Name}Arms.mat";
                var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
                if (material == null)
                {
                    material = new Material(Shader.Find("Mobile/Diffuse"));
                    AssetDatabase.CreateAsset(material, materialPath);
                }
                // Keep the source UVs and exact body textures on a shader Unity 6 can compile.
                arms.sharedMaterial = material;
                arms.sharedMesh = meshes[1];
                arms.quality = SkinQuality.Bone4;
                arms.updateWhenOffscreen = true;
                var animation = root.GetComponentInChildren<Animation>(true);
                animation.playAutomatically = false;
                animation.cullingType = AnimationCullingType.AlwaysAnimate;
                foreach (string action in new[] { "Idle", "TakeIn", "Fire", "Reload" })
                    if (animation.GetClip(action) == null)
                        throw new InvalidDataException($"{source.Rig} has no {action} clip");
                var ready = PrefabUtility.SaveAsPrefabAsset(root, $"{Destination}/{source.Name}.prefab");
                serialized.FindProperty(i == 0 ? "originalAk47" : "originalG17").objectReferenceValue = ready;
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
        for (int i = 0; i < ArmMeshes.Length; i++)
        {
            serialized.FindProperty($"body{i}").objectReferenceValue = meshes[i];
            serialized.FindProperty($"bodySkin{i}").objectReferenceValue = ArmSkin(i);
        }
        string roles = File.ReadAllText("Server/crisisfire/gamedata/Role.json");
        var body1Ids = JsonUtility.FromJson<Roles>("{\"items\":" + roles + "}")
            .items.Where(role => role.gender == 1).Select(role => role.id).ToArray();
        var ids = serialized.FindProperty("body1Actors");
        ids.arraySize = body1Ids.Length;
        for (int i = 0; i < body1Ids.Length; i++) ids.GetArrayElementAtIndex(i).intValue = body1Ids[i];
        serialized.ApplyModifiedPropertiesWithoutUndo();
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
    }

    [Serializable] private sealed class Roles { public Role[] items = Array.Empty<Role>(); }
    [Serializable] private sealed class Role { public int id; public int gender; }

    private static Mesh ArmMesh(int variant) =>
        AssetDatabase.LoadAssetAtPath<Mesh>($"{Destination}/{ArmMeshes[variant]}.asset");

    private static Mesh UpgradeArmMesh(int variant)
    {
        string name = ArmMeshes[variant];
        var source = AssetDatabase.LoadAssetAtPath<Mesh>($"Assets/02_Geometry/{name}.asset");
        if (source == null || source.vertexCount == 0 || source.boneWeights.Length != source.vertexCount)
            throw new InvalidDataException($"Unreadable legacy hand mesh {name}");
        var mesh = new Mesh
        {
            name = name,
            vertices = source.vertices,
            normals = source.normals,
            uv = source.uv,
            subMeshCount = source.subMeshCount,
        };
        for (int submesh = 0; submesh < source.subMeshCount; submesh++)
            mesh.SetIndices(source.GetIndices(submesh), source.GetTopology(submesh), submesh, false);
        var bindPoses = source.bindposes;
        int originalCount = bindPoses.Length;
        if (originalCount != 36 && originalCount != 38)
            throw new InvalidDataException($"Unexpected hand skeleton size {originalCount} for {name}");
        // The original boy mesh uses the same 38-slot renderer and leaves two slots unweighted.
        Array.Resize(ref bindPoses, 38);
        for (int index = originalCount; index < bindPoses.Length; index++) bindPoses[index] = Matrix4x4.identity;
        mesh.bindposes = bindPoses;
        mesh.boneWeights = source.boneWeights;
        mesh.bounds = source.bounds;
        string path = $"{Destination}/{name}.asset";
        var existing = ArmMesh(variant);
        if (existing == null)
        {
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }
        EditorUtility.CopySerialized(mesh, existing);
        UnityEngine.Object.DestroyImmediate(mesh);
        return existing;
    }

    private static Texture2D ArmSkin(int variant) =>
        AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/04_Textures/General/{ArmSkins[variant]}.png");

    private static SkinnedMeshRenderer Arms(GameObject root) =>
        root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(s => s.name == "Body");

    public static void AuditWeapons()
    {
        PrepareWeapons();
        var args = Environment.GetCommandLineArgs();
        int flag = Array.IndexOf(args, "-pilotVisualEvidence");
        string output = Path.GetFullPath(args[flag + 1]);
        Directory.CreateDirectory(output);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var camera = new GameObject("Weapon evidence camera").AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(.11f, .16f, .19f);
        camera.fieldOfView = 45f;
        camera.nearClipPlane = .015f;
        camera.farClipPlane = 4f;
        var light = new GameObject("Weapon evidence light").AddComponent<Light>();
        light.type = LightType.Directional;
        light.transform.rotation = Quaternion.Euler(29f, -25f, 0f);
        light.intensity = 1.25f;
        RenderSettings.ambientLight = new Color(.45f, .45f, .45f);

        foreach (var source in Sources)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>($"{Destination}/{source.Name}.prefab");
            if (asset == null) throw new FileNotFoundException(source.Rig);
            var obj = UnityEngine.Object.Instantiate(asset);
            obj.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            obj.transform.localScale = Vector3.one;
            obj.transform.GetChild(0).localPosition = new Vector3(0f, -.01f, 0f);
            var sequence = obj.GetComponentInChildren<Animation>(true);
            if (sequence == null) throw new InvalidDataException($"No legacy Animation in {source.Rig}");
            var arms = Arms(obj);
            var baked = new Mesh();
            for (int variant = 0; variant < ArmMeshes.Length; variant++)
            {
                var mesh = ArmMesh(variant);
                var skin = ArmSkin(variant);
                if (mesh == null || skin == null)
                    throw new InvalidDataException($"Invalid source arms for {source.Name}, body{variant}");
                AuthorityPilot.PilotGame.ApplyOriginalArms(arms, mesh);
                var visibleArmMesh = AuthorityPilot.PilotGame.CreateArmRenderer(arms, skin);
                sequence.GetClip("Idle").SampleAnimation(sequence.gameObject, 0f);
                arms.BakeMesh(baked);
                var idle = baked.vertices;
                foreach (AnimationState state in sequence)
                {
                    var clip = state.clip;
                    var missing = AnimationUtility.GetCurveBindings(clip).Select(b => b.path)
                        .Where(path => path.Length > 0 && sequence.transform.Find(path) == null).Distinct().ToArray();
                    float peak = 0f, pose = 0f;
                    for (int step = 0; step < 20; step++)
                    {
                        float time = clip.length * step / 20f;
                        clip.SampleAnimation(sequence.gameObject, time);
                        arms.BakeMesh(baked);
                        Vector3[] vertices = baked.vertices;
                        for (int vertex = 0; vertex < vertices.Length; vertex++)
                        {
                            float delta = Vector3.Distance(vertices[vertex], idle[vertex]);
                            if (delta <= peak) continue;
                            peak = delta;
                            pose = time;
                        }
                    }
                    if (clip.name != "Idle" && peak < .001f)
                        throw new InvalidDataException($"{source.Name} body{variant} does not deform during {clip.name}");
                    Debug.Log($"[Original arms] {source.Name} body{variant} {clip.name} vertices={idle.Length} bones={arms.bones.Length} maxDelta={peak:F4} peakTime={pose:F3} missingPaths={string.Join(",", missing)}");
                    clip.SampleAnimation(sequence.gameObject, clip.name == "Idle" ? 0f :
                        clip.name == "TakeIn" ? clip.length * .45f : pose);
                    arms.BakeMesh(visibleArmMesh);
                    Capture(camera, Path.Combine(output, $"{source.Name}-body{variant}-{clip.name}.png"));
                    if (clip.name == "Reload")
                    {
                        // An inspection angle includes forearms cropped by the gameplay lens.
                        camera.fieldOfView = 65f;
                        camera.transform.SetPositionAndRotation(new Vector3(.14f, -.09f, -.63f), Quaternion.Euler(12f, 0f, 0f));
                        Capture(camera, Path.Combine(output, $"{source.Name}-body{variant}-Reload-inspection.png"));
                        camera.fieldOfView = 45f;
                        camera.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    }
                }
                UnityEngine.Object.DestroyImmediate(arms.transform.Find("First-person hands").gameObject);
                UnityEngine.Object.DestroyImmediate(visibleArmMesh);
            }
            UnityEngine.Object.DestroyImmediate(baked);
            UnityEngine.Object.DestroyImmediate(obj);
        }
    }

    private static void Capture(Camera camera, string path)
    {
        const int width = 960, height = 540;
        var frame = new RenderTexture(width, height, 24);
        var pixels = new Texture2D(width, height, TextureFormat.RGB24, false);
        var previous = RenderTexture.active;
        try
        {
            camera.targetTexture = frame;
            camera.Render();
            RenderTexture.active = frame;
            pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            File.WriteAllBytes(path, pixels.EncodeToPNG());
        }
        finally
        {
            camera.targetTexture = null;
            RenderTexture.active = previous;
            UnityEngine.Object.DestroyImmediate(pixels);
            UnityEngine.Object.DestroyImmediate(frame);
        }
    }
}
