#if UNITY_EDITOR
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Build iOS en ligne de commande (mode batch) :
/// Unity -batchmode -quit -buildTarget iOS -projectPath . -executeMethod BuildiOS.Build
/// Génère le projet Xcode dans Build/ en mode « Append » (garde les réglages faits dans Xcode).
/// </summary>
public static class BuildiOS
{
    public static void Build()
    {
        var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
        var options = new BuildPlayerOptions
        {
            scenes           = scenes,
            locationPathName = "Build",
            target           = BuildTarget.iOS,
            options          = BuildOptions.AcceptExternalModificationsToPlayer,
        };
        BuildReport report = BuildPipeline.BuildPlayer(options);
        Debug.Log($"[BuildiOS] Résultat : {report.summary.result}, {report.summary.totalErrors} erreur(s)");
        if (Application.isBatchMode)
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
    }
}
#endif
