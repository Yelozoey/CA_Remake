using System.IO;
using System.Linq;
using AuthorityFishNet;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

internal static class AuthorityFishNetCharacters
{
    private const string Output = "Assets/AuthorityFishNet/Characters";
    private const string ProbeShader = "Assets/AuthorityFishNet/LegacyProbeDiffuse.shader";
    private static readonly string[] Clips =
    {
        "Idle", "CrouchIdle", "JumpUp", "JumpDown", "Run_Front", "Run_Back", "Run_Left", "Run_Right",
        "Walk_Front", "Walk_Back", "Walk_Left", "Walk_Right",
        "CrouchWalk_Front", "CrouchWalk_Back", "CrouchWalk_Left", "CrouchWalk_Right"
    };

    [System.Serializable] private class Coefficients { public Row[] rows; }
    [System.Serializable] private class Row { public int hitPartId; public float Coefficient; }

    // Port of the Mono client's APenetrator.Part. Profile is a layer-16 movement/visibility proxy.
    private static int Part(string bone) => bone switch
    {
        "Bip01 Head" => 1,
        "Bip01 Spine2" or "Bip01 Neck" => 2,
        "Bip01 Spine" => 3,
        "Bip01 L Thigh" or "Bip01 L Calf" or "Bip01 R Thigh" or "Bip01 R Calf" => 4,
        "Bip01 L UpperArm" or "Bip01 L Forearm" or "Bip01 R UpperArm" or "Bip01 R Forearm" => 5,
        _ => throw new BuildFailedException("Unknown hit region " + bone)
    };

    private static BloodstrikeRemoteVisual.Region[] ReadRegions(GameObject root)
    {
        var data = File.ReadAllText("Server/crisisfire/gamedata/DamageCoefficient.json");
        var coefficients = JsonUtility.FromJson<Coefficients>("{\"rows\":" + data + "}").rows;
        var regions = root.GetComponentsInChildren<Collider>(true)
            .Where(c => c.enabled && (c.gameObject.layer == 8 || c.gameObject.layer == 21))
            .Select(c => {
                int id = Part(c.name);
                var r = new BloodstrikeRemoteVisual.Region {
                    Bone = c.transform, Part = id, Multiplier = coefficients.Single(v => v.hitPartId == id).Coefficient
                };
                if (c is BoxCollider box) { r.Center = box.center; r.Size = box.size; }
                else if (c is CapsuleCollider capsule)
                {
                    r.Center = capsule.center; r.Axis = capsule.direction;
                    r.Radius = capsule.radius; r.Height = capsule.height;
                }
                else throw new BuildFailedException("Unsupported hit collider " + c.name);
                return r;
            }).ToArray();
        if (regions.Length != 11 || regions.Count(r => r.Radius > 0) != 9 || regions.Any(r=>r.Multiplier<=0))
            throw new BuildFailedException("Missing legacy body volumes " + root.name);
        return regions;
    }

    internal static GameObject Prepare(string name)
    {
        string destination = $"{Output}/{name}.prefab";
        Directory.CreateDirectory(Output);
        AssetDatabase.Refresh();
        var root = PrefabUtility.LoadPrefabContents($"Assets/07_Prefabs/{name}.prefab");
        try
        {
            foreach (var node in root.GetComponentsInChildren<Transform>(true))
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(node.gameObject);
            var regions = ReadRegions(root);
            foreach (var joint in root.GetComponentsInChildren<Joint>(true)) Object.DestroyImmediate(joint);
            foreach (var body in root.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(body);
            foreach (var collider in root.GetComponentsInChildren<Collider>(true))
                Object.DestroyImmediate(collider);
            foreach (var sound in root.GetComponentsInChildren<AudioSource>(true))
                sound.playOnAwake = false;
            var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (skins.Length == 0) throw new BuildFailedException($"{name} 没有蒙皮网格。");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(ProbeShader);
            foreach (var skin in skins)
            {
                var materials = skin.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var original = materials[i];
                    if (original == null || original.mainTexture == null)
                        throw new BuildFailedException($"{name} 缺少第 {i} 个原版蒙皮材质。");
                    // Keep the original sorted-alpha shader on visor and overlay slots.
                    if (original.shader.name == "GWebtop/Sorted Alpha Blended") continue;
                    var material = ProbeMaterial($"{name}-{original.name}", shader);
                    material.mainTexture = original.mainTexture;
                    material.mainTextureScale = original.mainTextureScale;
                    material.mainTextureOffset = original.mainTextureOffset;
                    material.SetFloat("_BaseScale", original.GetFloat("_BaseScale"));
                    material.SetFloat("_SelfScale", original.GetFloat("_SelfScale"));
                    EditorUtility.SetDirty(material);
                    materials[i] = material;
                }
                skin.sharedMaterials = materials;
                skin.updateWhenOffscreen = true;
            }
            var animation = root.GetComponent<Animation>();
            if (animation == null) animation = root.AddComponent<Animation>();
            animation.playAutomatically = false;
            animation.cullingType = AnimationCullingType.AlwaysAnimate;
            // CsRoleMgr selects tpsAnim/M for these roles. Gun.json selects _L for AK47 and _S for G17.
            var nativeClips = AnimationUtility.GetAnimationClips(
                AssetDatabase.LoadAssetAtPath<GameObject>("Assets/07_Prefabs/M.prefab")).ToLookup(clip => clip.name);
            foreach (string suffix in new[] { "_L", "_S" })
            foreach (string action in Clips)
            {
                string clipName = action + suffix;
                var clip = nativeClips[clipName].SingleOrDefault();
                if (clip == null || !clip.legacy || !AnimationUtility.GetCurveBindings(clip).Any(binding =>
                    binding.type == typeof(Transform) && binding.path.Length != 0 && root.transform.Find(binding.path) != null))
                    throw new BuildFailedException($"找不到与 {name} 骨架对应的团竞动作 {clipName}。");
                animation.AddClip(clip, clipName);
                animation[clipName].wrapMode = action.StartsWith("Jump") ? WrapMode.ClampForever : WrapMode.Loop;
            }
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            const string rightHand = "Bip01/Bip01 Pelvis/Bip01 Spine/Bip01 Spine1/Bip01 Spine2/Bip01 Neck/" +
                "Bip01 R Clavicle/Bip01 R UpperArm/Bip01 R Forearm/Bip01 R Hand/Bone_S_weapon";
            var socket = root.transform.Find(rightHand);
            if (socket == null) throw new BuildFailedException($"{name} 缺少原版第三人称枪械挂点。");
            var actor = root.AddComponent<BloodstrikeRemoteVisual>();
            actor.Regions = regions;
            var visual = new SerializedObject(actor);
            visual.FindProperty("rifle").objectReferenceValue = AttachWeapon(socket, "AK47");
            visual.FindProperty("pistol").objectReferenceValue = AttachWeapon(socket, "G17");
            visual.ApplyModifiedPropertiesWithoutUndo();
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, destination);
            if (prefab == null) throw new BuildFailedException($"无法保存远端角色 {name}。");
            return prefab;
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    private static GameObject AttachWeapon(Transform hand, string name)
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/07_Prefabs/{name}.prefab");
        if (source == null) throw new BuildFailedException($"缺少原版第三人称武器 {name}。");
        var weapon = Object.Instantiate(source, hand, false);
        weapon.name = name;
        weapon.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.Euler(0f, -90f, 0f));
        weapon.transform.localScale = Vector3.one;
        var effects = weapon.transform.Find("Effets");
        if (effects != null) Object.DestroyImmediate(effects.gameObject);
        foreach (var node in weapon.GetComponentsInChildren<Transform>(true))
            GameObjectUtility.RemoveMonoBehavioursWithMissingScript(node.gameObject);
        foreach (var collider in weapon.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(collider);
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/AuthorityFishNet/LegacyProbeGun.shader");
        foreach (var renderer in weapon.GetComponentsInChildren<MeshRenderer>(true))
        {
            var original = renderer.sharedMaterial;
            if (original == null || original.mainTexture == null) continue;
            var material = ProbeMaterial(name + "ThirdPerson", shader);
            material.mainTexture = original.mainTexture;
            material.SetFloat("_SpecularFactor", original.GetFloat("_SpecularFactor"));
            renderer.sharedMaterial = material;
            EditorUtility.SetDirty(material);
        }
        weapon.SetActive(name == "AK47");
        return weapon;
    }

    internal static Material PrepareArmMaterial()
    {
        var material = ProbeMaterial("FirstPersonArms", AssetDatabase.LoadAssetAtPath<Shader>(ProbeShader));
        material.SetFloat("_BaseScale", 1f);
        material.SetFloat("_SelfScale", 0f);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static Material ProbeMaterial(string name, Shader shader)
    {
        if (shader == null) throw new BuildFailedException("无法加载原版 BRDFLit 兼容着色器。");
        string path = $"{Output}/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, path);
        }
        else material.shader = shader;
        return material;
    }
}
