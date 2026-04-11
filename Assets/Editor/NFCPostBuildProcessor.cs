// NFCPostBuildProcessor.cs
// Automatically configures the Xcode project after a Unity iOS build:
//   1. Adds CoreNFC.framework
//   2. Adds NFCReaderUsageDescription to Info.plist
//   3. Adds NFC Tag Reading entitlement (com.apple.developer.nfc.readersession.formats)
//   4. Sets deployment target to iOS 15.0 minimum (required by Unity 6)
//   5. Enables NFC capability in entitlements

#if UNITY_EDITOR
using UnityEngine;
using UnityEditor;
using UnityEditor.Callbacks;

#if UNITY_IOS
using UnityEditor.iOS.Xcode;
using UnityEditor.iOS.Xcode.Extensions;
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

        // ----------------------------------------------------------------
        // 1. pbxproj — add CoreNFC framework + deployment target
        // ----------------------------------------------------------------
        string pbxPath = PBXProject.GetPBXProjectPath(buildPath);
        var proj = new PBXProject();
        proj.ReadFromFile(pbxPath);

        string mainTargetGuid  = proj.GetUnityMainTargetGuid();
        string frameworkTarget = proj.GetUnityFrameworkTargetGuid();

        // CoreNFC framework
        proj.AddFrameworkToProject(mainTargetGuid,  "CoreNFC.framework", false);
        proj.AddFrameworkToProject(frameworkTarget, "CoreNFC.framework", false);

        // iOS 15.0 minimum — required by Unity 6 (CoreNFC available since iOS 13)
        proj.SetBuildProperty(mainTargetGuid,  "IPHONEOS_DEPLOYMENT_TARGET", "15.0");
        proj.SetBuildProperty(frameworkTarget, "IPHONEOS_DEPLOYMENT_TARGET", "15.0");

        proj.WriteToFile(pbxPath);
        Debug.Log("[NFC PostBuild] CoreNFC.framework added, deployment target set to 15.0");

        // ----------------------------------------------------------------
        // 2. Info.plist — add NFCReaderUsageDescription
        // ----------------------------------------------------------------
        string plistPath = Path.Combine(buildPath, "Info.plist");
        var plist = new PlistDocument();
        plist.ReadFromFile(plistPath);
        PlistElementDict rootDict = plist.root;

        if (!rootDict.values.ContainsKey("NFCReaderUsageDescription"))
        {
            rootDict.SetString("NFCReaderUsageDescription",
                "Cette app lit des tags NFC pour récupérer leur identifiant et leur contenu mémoire.");
            Debug.Log("[NFC PostBuild] NFCReaderUsageDescription added to Info.plist");
        }

        plist.WriteToFile(plistPath);

        // ----------------------------------------------------------------
        // 3. Entitlements — add NFC Tag Reading capability
        // ----------------------------------------------------------------
        // Find or create entitlements file
        string entitlementsFileName = "Unity-iPhone.entitlements";
        string entitlementsPath     = Path.Combine(buildPath, entitlementsFileName);

        var entitlements = new PlistDocument();
        if (File.Exists(entitlementsPath))
        {
            entitlements.ReadFromFile(entitlementsPath);
        }
        else
        {
            entitlements.Create();
        }

        PlistElementDict entDict = entitlements.root;

        // com.apple.developer.nfc.readersession.formats — required for NFCTagReaderSession
        const string nfcKey = "com.apple.developer.nfc.readersession.formats";
        if (!entDict.values.ContainsKey(nfcKey))
        {
            var formatsArray = entDict.CreateArray(nfcKey);
            formatsArray.AddString("NDEF");
            formatsArray.AddString("TAG");
            Debug.Log("[NFC PostBuild] NFC entitlement added");
        }

        entitlements.WriteToFile(entitlementsPath);

        // Link entitlements file in pbxproj
        proj.ReadFromFile(pbxPath); // re-read after our first write
        proj.AddFile(entitlementsFileName, entitlementsFileName);
        proj.SetBuildProperty(mainTargetGuid,
            "CODE_SIGN_ENTITLEMENTS", entitlementsFileName);
        proj.WriteToFile(pbxPath);

        Debug.Log("[NFC PostBuild] Xcode project configured successfully.");
        Debug.Log("[NFC PostBuild] Remember to select your Team in Xcode Signing settings!");
    }
#else
    // Non-iOS stub so the file compiles on all platforms
    [UnityEditor.Callbacks.PostProcessBuild(100)]
    public static void OnPostProcessBuild(BuildTarget target, string buildPath)
    {
        // Nothing to do on non-iOS builds
    }
#endif
}
#endif
