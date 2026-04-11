#if UNITY_EDITOR
using UnityEngine;
using UnityEditor;
using UnityEditor.Callbacks;
#if UNITY_IOS
using UnityEditor.iOS.Xcode;
using System.IO;
#endif

public static class NFCPostBuildProcessor
{
#if UNITY_IOS
    [PostProcessBuild(100)]
    public static void OnPostProcessBuild(BuildTarget target, string buildPath)
    {
        if (target != BuildTarget.iOS) return;

        Debug.Log("[NFC PostBuild] Configuring Xcode project for CoreNFC...");

        // 1. pbxproj — CoreNFC framework + deployment target
        string pbxPath = PBXProject.GetPBXProjectPath(buildPath);
        var proj = new PBXProject();
        proj.ReadFromFile(pbxPath);

        string mainTargetGuid  = proj.GetUnityMainTargetGuid();
        string frameworkTarget = proj.GetUnityFrameworkTargetGuid();

        proj.AddFrameworkToProject(mainTargetGuid,  "CoreNFC.framework", false);
        proj.AddFrameworkToProject(frameworkTarget, "CoreNFC.framework", false);

        proj.SetBuildProperty(mainTargetGuid,  "IPHONEOS_DEPLOYMENT_TARGET", "15.0");
        proj.SetBuildProperty(frameworkTarget, "IPHONEOS_DEPLOYMENT_TARGET", "15.0");

        // Clear any manually-set provisioning profile to avoid conflict with Automatic signing
        proj.SetBuildProperty(mainTargetGuid, "PROVISIONING_PROFILE", "");
        proj.SetBuildProperty(mainTargetGuid, "PROVISIONING_PROFILE_SPECIFIER", "");

        proj.WriteToFile(pbxPath);
        Debug.Log("[NFC PostBuild] CoreNFC.framework added, deployment target 15.0");

        // 2. Info.plist — NFCReaderUsageDescription
        string plistPath = Path.Combine(buildPath, "Info.plist");
        var plist = new PlistDocument();
        plist.ReadFromFile(plistPath);
        if (!plist.root.values.ContainsKey("NFCReaderUsageDescription"))
        {
            plist.root.SetString("NFCReaderUsageDescription",
                "Cette app lit des tags NFC pour récupérer leur identifiant et leur contenu mémoire.");
        }
        plist.WriteToFile(plistPath);

        // 3. Entitlements — add NFC key to existing file, or create one
        string entitlementsPath = FindEntitlementsFile(buildPath);
        if (entitlementsPath == null)
        {
            string rel = "Unity-iPhone/Unity-iPhone.entitlements";
            entitlementsPath = Path.Combine(buildPath, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(entitlementsPath));
            proj.ReadFromFile(pbxPath);
            proj.AddFile(rel, rel);
            proj.SetBuildProperty(mainTargetGuid, "CODE_SIGN_ENTITLEMENTS", rel);
            proj.WriteToFile(pbxPath);
            Debug.Log("[NFC PostBuild] Created entitlements file");
        }
        else
        {
            Debug.Log("[NFC PostBuild] Using entitlements: " + entitlementsPath);
        }

        var ent = new PlistDocument();
        if (File.Exists(entitlementsPath)) ent.ReadFromFile(entitlementsPath);
        else ent.Create();

        const string nfcKey = "com.apple.developer.nfc.readersession.formats";
        if (!ent.root.values.ContainsKey(nfcKey))
        {
            var arr = ent.root.CreateArray(nfcKey);
            arr.AddString("NDEF");
            arr.AddString("TAG");
            Debug.Log("[NFC PostBuild] NFC entitlement added");
        }
        ent.WriteToFile(entitlementsPath);

        Debug.Log("[NFC PostBuild] Done. Select your Team in Xcode Signing settings.");
    }

    private static string FindEntitlementsFile(string buildPath)
    {
        string[] candidates = {
            Path.Combine(buildPath, "Unity-iPhone", "Unity-iPhone.entitlements"),
            Path.Combine(buildPath, "Unity-iPhone.entitlements"),
        };
        foreach (string p in candidates)
            if (File.Exists(p)) return p;

        foreach (string p in Directory.GetFiles(buildPath, "*.entitlements",
                                                 SearchOption.AllDirectories))
            return p;
        return null;
    }

#else
    [PostProcessBuild(100)]
    public static void OnPostProcessBuild(BuildTarget target, string buildPath) { }
#endif
}
#endif
