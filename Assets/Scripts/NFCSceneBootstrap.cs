// NFCSceneBootstrap.cs
// Attach this to ANY GameObject in your scene.
// It creates the NFCManager and NFCUIController at runtime automatically.
// No manual wiring needed.

using UnityEngine;

public class NFCSceneBootstrap : MonoBehaviour
{
    void Awake()
    {
        // Create NFCManager singleton (must be named "NFCManager" for UnitySendMessage)
        if (NFCManager.Instance == null)
        {
            var managerGo = new GameObject("NFCManager");
            managerGo.AddComponent<NFCManager>();
        }
    }

    void Start()
    {
        // Create UI controller — it will auto-build the UI
        var uiGo = new GameObject("NFCUIController");
        uiGo.AddComponent<NFCUIController>();
    }
}
