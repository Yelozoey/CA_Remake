using System;
using System.IO;
using System.Linq;
using AuthorityPilot;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class AuthorityPilotBuild
{
    private const string Lobby = "Assets/AuthorityPilot/PilotLobby.unity";
    private const string Bloodstrike = "Assets/08_Scenes/Scene/S_bloodstrike.unity";
    internal const string LegacyMap = "Assets/AuthorityPilot/LightingPreview/S_bloodstrike_LegacyAtlas.unity";

    public static void Prepare()
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Bloodstrike) == null)
            throw new InvalidOperationException("Missing Bloodstrike scene");
        var scene = EditorSceneManager.OpenScene(Bloodstrike, OpenSceneMode.Single);
        int renderers = 0, colliders = 0;
        foreach (var root in scene.GetRootGameObjects())
        {
            renderers += root.GetComponentsInChildren<Renderer>(true).Length;
            colliders += root.GetComponentsInChildren<Collider>(true).Length;
        }
        if (renderers == 0 || colliders == 0)
            throw new InvalidOperationException("Bloodstrike has no renderers or colliders");
        Debug.Log($"[Authority pilot] Bloodstrike renderers={renderers} colliders={colliders}");
        Physics.SyncTransforms();
        VerifyFloor(new Vector3(22.47f, 0.2f, 9.78f));
        VerifyFloor(new Vector3(-16.57f, 0.2f, -8.36f));

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Lobby) == null)
        {
            var lobby = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("Bloodstrike pilot").AddComponent<PilotGame>();
            if (!EditorSceneManager.SaveScene(lobby, Lobby))
                throw new IOException("Unable to save pilot lobby");
        }
        else
            EditorSceneManager.OpenScene(Lobby, OpenSceneMode.Single);
    }

    private static void VerifyFloor(Vector3 spawn)
    {
        if (!Physics.Raycast(spawn + Vector3.up, Vector3.down, out var floor, 1.5f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            throw new InvalidOperationException($"No map collider under Bloodstrike spawn {spawn}");
        Debug.Log($"[Authority pilot] Spawn {spawn} has ground at {floor.point}");
    }

    public static void BuildWindows()
    {
        Prepare();
        string product = PlayerSettings.productName;
        try
        {
            PlayerSettings.productName = "Bloodstrike Authority Pilot";
            Build(BuildTarget.StandaloneWindows64, "Reports/IL2CPPPilot/Windows/AuthorityPilot.exe", SelectedMap());
        }
        finally
        {
            PlayerSettings.productName = product;
            AssetDatabase.SaveAssets();
        }
    }

    public static void BuildAndroid()
    {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
            throw new InvalidOperationException("Android Build Support is required for this Unity editor");
        Prepare();
        var backend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Android);
        var architectures = PlayerSettings.Android.targetArchitectures;
        var internetPermission = PlayerSettings.Android.forceInternetPermission;
        var cleartext = PlayerSettings.insecureHttpOption;
        var orientation = PlayerSettings.defaultInterfaceOrientation;
        string applicationId = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
        string product = PlayerSettings.productName;
        try
        {
            var abi = Argument("-pilotAndroidAbi") switch
            {
                null or "arm64" => AndroidArchitecture.ARM64,
                "armv7" => AndroidArchitecture.ARMv7,
                _ => throw new ArgumentException("Use arm64 or armv7 for -pilotAndroidAbi"),
            };
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = abi;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "local.crisisfire.authoritypilot");
            PlayerSettings.productName = "Bloodstrike Authority Pilot";
            string filename = abi == AndroidArchitecture.ARM64 ? "ca-authority-arm64.apk" : "ca-authority-armv7.apk";
            Build(BuildTarget.Android, $"Reports/IL2CPPPilot/{filename}", SelectedMap());
        }
        finally
        {
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, backend);
            PlayerSettings.Android.targetArchitectures = architectures;
            PlayerSettings.Android.forceInternetPermission = internetPermission;
            PlayerSettings.insecureHttpOption = cleartext;
            PlayerSettings.defaultInterfaceOrientation = orientation;
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, applicationId);
            PlayerSettings.productName = product;
            AssetDatabase.SaveAssets();
        }
    }

    public static void StageAndroid()
    {
        Prepare();
        string stage = Path.GetFullPath(Argument("-pilotStage") ??
            throw new ArgumentException("Supply a new directory with -pilotStage"));
        if (Directory.Exists(stage) || File.Exists(stage))
            throw new IOException($"Choose a new staging directory: {stage}");
        var dependencies = AssetDatabase.GetDependencies(new[] { Lobby, Bloodstrike, SelectedMap() }, true)
            .Where(path => path.StartsWith("Assets/", StringComparison.Ordinal))
            .Concat(Directory.GetFiles("Assets/AuthorityPilot", "*.cs", SearchOption.TopDirectoryOnly))
            .Append("Assets/AuthorityPilot/link.xml")
            .Append("Assets/Editor/AuthorityPilotBuild.cs")
            .Select(path => path.Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (string path in dependencies)
        {
            CopyToStage(path, stage);
            if (File.Exists(path + ".meta"))
                CopyToStage(path + ".meta", stage);
            for (string dir = Path.GetDirectoryName(path); dir != null && dir != "Assets";
                 dir = Path.GetDirectoryName(dir))
                if (File.Exists(dir + ".meta") && !File.Exists(Path.Combine(stage, dir + ".meta")))
                    CopyToStage(dir + ".meta", stage);
        }
        foreach (string folder in new[] { "Packages", "ProjectSettings" })
            foreach (string path in Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly))
                CopyToStage(path, stage);
        Debug.Log($"[Authority pilot] Staged {dependencies.Length} project assets at {stage}");
    }

    private static void CopyToStage(string relativePath, string stage)
    {
        string destination = Path.Combine(stage, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        File.Copy(relativePath, destination);
    }

    private static string Argument(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static string SelectedMap() => Argument("-pilotLevel") == "legacy-atlas" ? LegacyMap : Bloodstrike;

    private static void Build(BuildTarget target, string defaultOutput, string map = Bloodstrike)
    {
        string output = Path.GetFullPath(Argument("-pilotOutput") ?? defaultOutput);
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { Lobby, map },
            target = target,
            options = BuildOptions.Development,
            locationPathName = output,
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException($"Build {target} ended with {report.summary.result}");
        Debug.Log($"[Authority pilot] Built {target} successfully");
    }
}

#if UNITY_ANDROID
public sealed class AuthorityPilotAndroidManifest : UnityEditor.Android.IPostGenerateGradleAndroidProject
{
    public int callbackOrder => 10;

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        if (PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android) != "local.crisisfire.authoritypilot")
            return;
        string manifest = Path.Combine(path, "src", "main", "AndroidManifest.xml");
        var xml = System.Xml.Linq.XDocument.Load(manifest);
        var app = xml.Root?.Element("application") ??
            throw new InvalidDataException("Generated Android manifest has no application element");
        System.Xml.Linq.XNamespace android = "http://schemas.android.com/apk/res/android";
        app.SetAttributeValue(android + "usesCleartextTraffic", true);
        xml.Save(manifest);
    }
}
#endif
