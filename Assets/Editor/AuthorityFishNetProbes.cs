using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;

internal static class AuthorityFishNetProbes
{
    private const string Source = "Assets/08_Scenes/LegacyBake/Lighting/S_bloodstrike/LightProbes.asset";
    private const string Output = "Assets/AuthorityFishNet/BloodstrikeProbes.bytes";

    internal static UnityEngine.TextAsset Prepare()
    {
        string legacy = File.ReadAllText(Source);
        int positions = legacy.IndexOf("  bakedPositions:", StringComparison.Ordinal);
        int coefficients = legacy.IndexOf("  bakedCoefficients:", StringComparison.Ordinal);
        int tetrahedra = legacy.IndexOf("  tetrahedra:", StringComparison.Ordinal);
        int hull = legacy.IndexOf("  hullRays:", StringComparison.Ordinal);
        if (positions < 0 || coefficients <= positions || tetrahedra <= coefficients || hull <= tetrahedra)
            throw new BuildFailedException("血战回廊缺少原版动态光照数据。");

        var points = Regex.Matches(legacy[positions..coefficients], @"\{x: ([^,]+), y: ([^,]+), z: ([^}]+)\}");
        var sh = Regex.Matches(legacy[coefficients..tetrahedra], @"sh\[\d+\]: (\S+)");
        string cells = legacy[tetrahedra..hull];
        var indices = Regex.Matches(cells, @"indices\[\d+\]: (-?\d+)");
        var matrix = Regex.Matches(cells, @"e\d\d: (\S+)");
        if (points.Count == 0 || sh.Count != points.Count * 27 || indices.Count % 4 != 0 || matrix.Count != indices.Count * 3)
            throw new BuildFailedException("原版光照探针系数与四面体数量不匹配。");

        using (var writer = new BinaryWriter(File.Create(Output)))
        {
            writer.Write(points.Count);
            writer.Write(indices.Count / 4);
            foreach (Match point in points)
                for (int axis = 1; axis <= 3; axis++) writer.Write(Float(point, axis));
            foreach (Match coefficient in sh) writer.Write(Float(coefficient, 1));
            foreach (Match index in indices) writer.Write(int.Parse(index.Groups[1].Value, CultureInfo.InvariantCulture));
            foreach (Match value in matrix) writer.Write(Float(value, 1));
        }
        AssetDatabase.ImportAsset(Output, ImportAssetOptions.ForceSynchronousImport);
        return AssetDatabase.LoadAssetAtPath<UnityEngine.TextAsset>(Output);
    }

    private static float Float(Match match, int group) => float.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
}
