using System;
using System.IO;
using AuthorityFishNet;
using AuthorityPilot;
using FishNet.Component.Transforming;
using FishNet.Managing;
using FishNet.Managing.Object;
using FishNet.Managing.Predicting;
using FishNet.Managing.Timing;
using FishNet.Object;
using FishNet.Transporting.Tugboat;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class AuthorityFishNetBuild
{
    private const string DirectoryPath = "Assets/AuthorityFishNet";
    private const string Entry = DirectoryPath + "/FishNetEntry.unity";
    private const string Actor = DirectoryPath + "/BloodstrikePlayer.prefab";
    private const string Collection = DirectoryPath + "/BloodstrikeSpawnables.asset";
    private const string BattleView = DirectoryPath + "/BloodstrikeBattleView.prefab";
    private const string PresentationSource = "Assets/AuthorityPilot/PilotLobby.unity";
    private const string Map = "Assets/AuthorityPilot/LightingPreview/S_bloodstrike_LegacyAtlas.unity";

    [MenuItem("CA/FishNet/Prepare local entry")]
    public static void Prepare()
    {
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            return;
        PrepareBattleView();
        var actor = PrepareActor();
        var probes = AuthorityFishNetProbes.Prepare();
        var hands = AuthorityFishNetCharacters.PrepareArmMaterial();
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Entry) != null)
        {
            var existing = EditorSceneManager.OpenScene(Entry);
            var battleView = LoadBattleView();
            foreach (var root in existing.GetRootGameObjects())
            {
                var existingSession = root.GetComponent<BloodstrikeSession>();
                if (existingSession == null) continue;
                var fields = new SerializedObject(existingSession);
                var field = fields.FindProperty("battleViewPrefab");
                field.objectReferenceValue = battleView;
                fields.FindProperty("originalProbes").objectReferenceValue = probes;
                fields.FindProperty("originalProbeArms").objectReferenceValue = hands;
                fields.ApplyModifiedPropertiesWithoutUndo();
                ConfigurePrediction(root);
                if (!EditorSceneManager.SaveScene(existing))
                    throw new BuildFailedException("无法保存 FishNet 战斗视图绑定。");
                AssetDatabase.SaveAssets();
                return;
            }
            throw new BuildFailedException("FishNet 入口场景缺少会话组件。");
        }
        var collection = AssetDatabase.LoadAssetAtPath<SinglePrefabObjects>(Collection);
        if (collection == null)
        {
            collection = ScriptableObject.CreateInstance<SinglePrefabObjects>();
            collection.AddObject(actor.GetComponent<NetworkObject>());
            AssetDatabase.CreateAsset(collection, Collection);
        }

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var node = new GameObject("Bloodstrike FishNet");
        var transport = node.AddComponent<Tugboat>();
        var transportFields = new SerializedObject(transport);
        transportFields.FindProperty("_enableIpv6").boolValue = false;
        transportFields.ApplyModifiedPropertiesWithoutUndo();
        var manager = node.AddComponent<NetworkManager>();
        ConfigurePrediction(node);
        manager.SpawnablePrefabs = collection;
        var session = new SerializedObject(node.AddComponent<BloodstrikeSession>());
        session.FindProperty("network").objectReferenceValue = manager;
        session.FindProperty("playerPrefab").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<GameObject>(Actor).GetComponent<NetworkObject>();
        session.FindProperty("battleViewPrefab").objectReferenceValue = LoadBattleView();
        session.FindProperty("originalProbes").objectReferenceValue = probes;
        session.FindProperty("originalProbeArms").objectReferenceValue = hands;
        session.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssets();
        if (!EditorSceneManager.SaveScene(scene, Entry))
            throw new BuildFailedException("无法保存 FishNet 入口场景。");
    }

    private static void ConfigurePrediction(GameObject node)
    {
        var prediction = node.GetComponent<PredictionManager>();
        if (prediction == null) prediction = node.AddComponent<PredictionManager>();
        var settings = new SerializedObject(prediction);
        // This room predicts owned movement only. Remote players use independent authoritative snapshots.
        settings.FindProperty("_stateInterpolation").intValue = 1;
        // Bound input queue latency at 30 Hz so bursts cannot leave a half-second movement backlog.
        settings.FindProperty("_maximumServerReplicates").intValue = 3;
        settings.ApplyModifiedPropertiesWithoutUndo();
        var time = node.GetComponent<TimeManager>();
        if (time == null) time = node.AddComponent<TimeManager>();
        var timing = new SerializedObject(time);
        var mode = timing.FindProperty("_timingType");
        // Pump transport per frame while FishNet continues to run gameplay on its simulation ticks.
        mode.enumValueIndex = Array.IndexOf(mode.enumNames, "Variable");
        var order = timing.FindProperty("_updateOrder");
        order.enumValueIndex = Array.IndexOf(order.enumNames, "BeforeTick");
        timing.ApplyModifiedPropertiesWithoutUndo();
    }

    private static GameObject PrepareActor()
    {
        // Role.json defaults for the Alliance and Rebels.
        var team0 = AuthorityFishNetCharacters.Prepare("CH_M003");
        var team1 = AuthorityFishNetCharacters.Prepare("CH_M002");
        var actor = AssetDatabase.LoadAssetAtPath<GameObject>(Actor);
        if (actor == null)
        {
            var temporary = new GameObject("Bloodstrike network player");
            var nob = temporary.AddComponent<NetworkObject>();
            temporary.AddComponent<BloodstrikePlayer>();
            var nobFields = new SerializedObject(nob);
            nobFields.FindProperty("_enablePrediction").boolValue = true;
            nobFields.FindProperty("_enableStateForwarding").boolValue = false;
            nobFields.ApplyModifiedPropertiesWithoutUndo();
            actor = PrefabUtility.SaveAsPrefabAsset(temporary, Actor);
            UnityEngine.Object.DestroyImmediate(temporary);
        }
        if (actor == null) throw new BuildFailedException("无法生成 FishNet 网络角色。");
        if (actor.GetComponent<NetworkTransform>() != null)
        {
            var contents = PrefabUtility.LoadPrefabContents(Actor);
            try
            {
                var fields = new SerializedObject(contents.GetComponent<NetworkObject>());
                fields.FindProperty("_networkTransform").objectReferenceValue = null;
                fields.ApplyModifiedPropertiesWithoutUndo();
                UnityEngine.Object.DestroyImmediate(contents.GetComponent<NetworkTransform>());
                if (PrefabUtility.SaveAsPrefabAsset(contents, Actor) == null)
                    throw new BuildFailedException("无法更新 FishNet 角色预制体的远端呈现。");
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
            actor = AssetDatabase.LoadAssetAtPath<GameObject>(Actor);
        }
        var appearance = new SerializedObject(actor.GetComponent<BloodstrikePlayer>());
        appearance.FindProperty("remoteTeam0").objectReferenceValue = team0;
        appearance.FindProperty("remoteTeam1").objectReferenceValue = team1;
        appearance.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssets();
        return actor;
    }

    private static PilotGame LoadBattleView()
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(BattleView);
        if (asset == null || !asset.TryGetComponent<PilotGame>(out var view))
            throw new BuildFailedException("无法加载 FishNet 战斗视图预制体。");
        return view;
    }

    private static void PrepareBattleView()
    {
        if (AssetDatabase.LoadAssetAtPath<GameObject>(BattleView) != null) return;
        var source = SceneManager.GetSceneByPath(PresentationSource);
        bool openedHere = !source.isLoaded;
        if (openedHere)
            source = EditorSceneManager.OpenScene(PresentationSource, OpenSceneMode.Additive);
        var template = new GameObject("Bloodstrike battle view");
        try
        {
            PilotGame original = null;
            foreach (var root in source.GetRootGameObjects())
            {
                original = root.GetComponent<PilotGame>();
                if (original != null) break;
            }
            if (original == null)
                throw new BuildFailedException("原版战斗表现的绑定组件缺失。");
            var fields = new SerializedObject(original);
            foreach (string name in new[] { "originalBattleAtlas", "originalAk47", "originalG17", "body0",
                         "body1", "bodySkin0", "bodySkin1" })
                if (fields.FindProperty(name).objectReferenceValue == null)
                    throw new BuildFailedException($"原版战斗表现缺少 {name} 的资源。");
            EditorUtility.CopySerialized(original, template.AddComponent<PilotGame>());
            if (PrefabUtility.SaveAsPrefabAsset(template, BattleView) == null)
                throw new BuildFailedException("无法保存 FishNet 战斗视图预制体。");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(template);
            if (openedHere) EditorSceneManager.CloseScene(source, true);
        }
    }

    [MenuItem("CA/FishNet/Build Windows local")]
    public static void Build()
    {
        AuthorityPilotLighting.PrepareWindowsOriginal();
        BuildPlayer(BuildTarget.StandaloneWindows64, "Reports/FishNet/Windows/BloodstrikeLocal.exe",
            AuthorityPilotLighting.WindowsOriginalMap);
    }

    [MenuItem("CA/FishNet/Build Windows release")]
    public static void BuildWindowsRelease()
    {
        AuthorityPilotLighting.PrepareWindowsOriginal();
        BuildPlayer(BuildTarget.StandaloneWindows64, "Reports/FishNet/WindowsRelease/BloodstrikeLocal.exe",
            AuthorityPilotLighting.WindowsOriginalMap, BuildOptions.None);
    }

    [MenuItem("CA/FishNet/Build Windows visual comparison")]
    public static void BuildWindowsVisual()
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-pilotLightingOutput") >= 0)
            AuthorityPilotLighting.CompareWindowsVisual();
        else AuthorityPilotLighting.PrepareWindowsVisualScene();
        BuildPlayer(BuildTarget.StandaloneWindows64, "Reports/FishNet/WindowsVisual/Windows/BloodstrikeLocal.exe",
            AuthorityPilotLighting.WindowsMap);
    }

    [MenuItem("CA/FishNet/Build Android ARM64")]
    public static void BuildAndroid()
    {
        var target = NamedBuildTarget.Android;
        var backend = PlayerSettings.GetScriptingBackend(target);
        var architectures = PlayerSettings.Android.targetArchitectures;
        var internet = PlayerSettings.Android.forceInternetPermission;
        var orientation = PlayerSettings.defaultInterfaceOrientation;
        string app = PlayerSettings.GetApplicationIdentifier(target);
        bool bundle = EditorUserBuildSettings.buildAppBundle;
        try
        {
            PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            PlayerSettings.SetApplicationIdentifier(target, "local.crisisfire.fishnet");
            EditorUserBuildSettings.buildAppBundle = false;
            BuildPlayer(BuildTarget.Android, "Reports/FishNet/Android/BloodstrikeLocal.apk");
        }
        finally
        {
            PlayerSettings.SetScriptingBackend(target, backend);
            PlayerSettings.Android.targetArchitectures = architectures;
            PlayerSettings.Android.forceInternetPermission = internet;
            PlayerSettings.defaultInterfaceOrientation = orientation;
            PlayerSettings.SetApplicationIdentifier(target, app);
            EditorUserBuildSettings.buildAppBundle = bundle;
            AssetDatabase.SaveAssets();
        }
    }

    private static void BuildPlayer(BuildTarget target, string defaultOutput, string map = Map, BuildOptions options = BuildOptions.Development)
    {
        Prepare();
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Entry) == null) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(map) == null)
            throw new BuildFailedException("缺少血战回廊场景。");
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-fishOutput");
        if (index >= 0 && (index + 1 == args.Length || args[index + 1].StartsWith("-", StringComparison.Ordinal)))
            throw new BuildFailedException("请为 -fishOutput 指定输出文件。");
        string output = Path.GetFullPath(index < 0 ? defaultOutput : args[index + 1]);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(output));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { Entry, map },
            target = target,
            options = options,
            locationPathName = output,
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new BuildFailedException($"FishNet 构建失败（{report.summary.result}）。");
        Debug.Log($"[CA FishNet] built {output}");
    }
}

