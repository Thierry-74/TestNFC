using System;
using System.Collections.Generic;
using UnityEngine;
using System.Runtime.InteropServices;

/// <summary>
/// NFC Manager — singleton Unity-side interface to the native iOS CoreNFC plugin.
/// Attach this to a GameObject named exactly "NFCManager" in your scene.
/// </summary>
public class NFCManager : MonoBehaviour
{
    // ----------------------------------------------------------------
    // Singleton
    // ----------------------------------------------------------------
    public static NFCManager Instance { get; private set; }

    // ----------------------------------------------------------------
    // Events
    // ----------------------------------------------------------------
    public event Action<NFCTagData> OnTagDetected;
    public event Action<string>     OnError;
    public event Action             OnSessionStarted;
    public event Action             OnSessionEnded;
    public event Action<int>        OnWriteSuccess;
    /// <summary>Continuous session closed by iOS after its ~60 s limit (restart it to go on).</summary>
    public event Action             OnSessionTimedOut;

    // ----------------------------------------------------------------
    // State
    // ----------------------------------------------------------------
    public bool IsScanning { get; private set; }
    public bool IsContinuous { get; private set; }
    public bool IsAvailable
    {
        get
        {
#if UNITY_IOS && !UNITY_EDITOR
            return NFC_IsAvailable();
#else
            return false;
#endif
        }
    }

    // ----------------------------------------------------------------
    // Native imports (iOS only)
    // ----------------------------------------------------------------
#if UNITY_IOS && !UNITY_EDITOR
    [DllImport("__Internal")] private static extern void NFC_StartSession(string alertMessage);
    [DllImport("__Internal")] private static extern void NFC_StartWriteSession(int value, string alertMessage);
    [DllImport("__Internal")] private static extern void NFC_StopSession(string reason);
    [DllImport("__Internal")] private static extern bool NFC_IsAvailable();
    [DllImport("__Internal")] private static extern void NFC_StartContinuousSession(string alertMessage);
    [DllImport("__Internal")] private static extern void NFC_SetAlertMessage(string alertMessage);
    [DllImport("__Internal")] private static extern void NFC_Feedback(int kind);
#else
    private static void NFC_StartSession(string _)           { }
    private static void NFC_StartWriteSession(int _, string __) { }
    private static void NFC_StopSession(string _)            { }
    private static bool NFC_IsAvailable()                    => false;
    private static void NFC_StartContinuousSession(string _) { }
    private static void NFC_SetAlertMessage(string _)        { }
    private static void NFC_Feedback(int _)                  { }
#endif

    // ----------------------------------------------------------------
    // Unity lifecycle
    // ----------------------------------------------------------------
    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);

        // The GameObject MUST be named "NFCManager" for UnitySendMessage to work
        gameObject.name = "NFCManager";
    }

    // ----------------------------------------------------------------
    // Public API
    // ----------------------------------------------------------------

    /// <summary>Start an NFC scanning session.</summary>
    /// <param name="alertMessage">Message shown in the iOS NFC sheet.</param>
    public void StartScan(string alertMessage = "Approchez une carte")
    {
        if (IsScanning)
        {
            Debug.LogWarning("[NFC] Session already active");
            return;
        }

#if UNITY_IOS && !UNITY_EDITOR
        NFC_StartSession(alertMessage);
#else
        Debug.Log("[NFC] StartScan called (not iOS — simulating)");
        OnSessionStarted?.Invoke();
        SimulateTagDetection();
#endif
    }

    /// <summary>Start an NFC write session to store a value (0-254) on the tag.</summary>
    public void StartWrite(int value, string alertMessage = "Approchez une carte pour écrire")
    {
        if (IsScanning)
        {
            Debug.LogWarning("[NFC] Session already active");
            return;
        }
        value = Mathf.Clamp(value, 0, 254);
#if UNITY_IOS && !UNITY_EDITOR
        NFC_StartWriteSession(value, alertMessage);
#else
        Debug.Log($"[NFC] StartWrite({value}) called (not iOS — simulating)");
        OnSessionStarted?.Invoke();
        OnNFCWriteSuccess(value.ToString());
#endif
    }

    /// <summary>
    /// Start a continuous reading session: the iOS sheet stays open and every new
    /// card fires OnTagDetected, until StopScan() or the ~60 s iOS limit (OnSessionTimedOut).
    /// The same card read twice in a row is ignored by the native side.
    /// </summary>
    public void StartContinuousScan(string alertMessage)
    {
        if (IsScanning)
        {
            Debug.LogWarning("[NFC] Session already active");
            return;
        }
        IsContinuous = true;
#if UNITY_IOS && !UNITY_EDITOR
        NFC_StartContinuousSession(alertMessage);
#else
        Debug.Log("[NFC] StartContinuousScan called (not iOS — simulating)");
        IsScanning = true;
        OnSessionStarted?.Invoke();
        _simulationRoutine = StartCoroutine(SimulateContinuousReads());
#endif
    }

    /// <summary>Change the text shown in the iOS NFC sheet while a session is open.</summary>
    public void SetAlertMessage(string alertMessage)
    {
        NFC_SetAlertMessage(alertMessage);
    }

    /// <summary>
    /// Sound + vibration via iOS system sounds (they play even while the NFC sheet is open).
    /// Returns false when not on iOS (the caller then plays its own sound).
    /// </summary>
    public bool Feedback(bool success)
    {
#if UNITY_IOS && !UNITY_EDITOR
        NFC_Feedback(success ? 0 : 1);
        return true;
#else
        return false;
#endif
    }

    /// <summary>Manually stop the current session.</summary>
    public void StopScan(string reason = "")
    {
#if UNITY_IOS && !UNITY_EDITOR
        NFC_StopSession(reason);
#else
        if (_simulationRoutine != null)
        {
            StopCoroutine(_simulationRoutine);
            _simulationRoutine = null;
            OnNFCSessionEnded("cancel");
        }
#endif
    }

    // ----------------------------------------------------------------
    // Callbacks from native (called via UnitySendMessage)
    // ----------------------------------------------------------------

    // Called by native: NFC session is now active
    private void OnNFCSessionStarted(string _)
    {
        IsScanning = true;
        Debug.Log("[NFC] Session started");
        OnSessionStarted?.Invoke();
    }

    // Called by native: session ended normally
    // reason: "timeout", "cancel" or ""
    private void OnNFCSessionEnded(string reason)
    {
        bool wasContinuous = IsContinuous;
        IsScanning   = false;
        IsContinuous = false;
        Debug.Log($"[NFC] Session ended ({reason})");
        if (wasContinuous && reason == "timeout")
            OnSessionTimedOut?.Invoke();
        else
            OnSessionEnded?.Invoke();
    }

    // Called by native: tag detected, payload is a JSON string
    private void OnNFCTagDetected(string json)
    {
        if (!IsContinuous) IsScanning = false;
        Debug.Log($"[NFC] Carte détectée: {json}");
        try
        {
            NFCTagData data = NFCTagData.FromJson(json);
            OnTagDetected?.Invoke(data);
        }
        catch (Exception e)
        {
            Debug.LogError($"[NFC] Failed to parse tag JSON: {e.Message}\nJSON: {json}");
            OnError?.Invoke($"Parse error: {e.Message}");
        }
    }

    // Called by native: write succeeded, message = value written as string
    private void OnNFCWriteSuccess(string message)
    {
        IsScanning = false;
        if (int.TryParse(message, out int value))
        {
            Debug.Log($"[NFC] Write success: {value}");
            OnWriteSuccess?.Invoke(value);
        }
        OnSessionEnded?.Invoke();
    }

    // Called by native: error occurred
    private void OnNFCError(string message)
    {
        IsScanning   = false;
        IsContinuous = false;
        Debug.LogError($"[NFC] Error: {message}");
        OnError?.Invoke(message);
    }

    // ----------------------------------------------------------------
    // Simulation (editor and non-iOS builds)
    // ----------------------------------------------------------------
#if !(UNITY_IOS && !UNITY_EDITOR)
    private void SimulateTagDetection()
    {
        string fakeJson = "{" +
            "\"type\":\"MiFare_Ultralight_NTAG\"," +
            "\"uid\":\"04:AB:CD:EF:12:34:56\"," +
            "\"memory_pages_0_3\":\"04:AB:CD:00:EF:12:34:80:01:00:00:00:00:00:00:00\"" +
        "}";
        OnNFCTagDetected(fakeJson);
    }

    private Coroutine _simulationRoutine;

    // Simulates a shuffled deck read card by card every 0.6-1.5 s,
    // with now and then a card played twice (to test the duplicate handling)
    private System.Collections.IEnumerator SimulateContinuousReads()
    {
        var deck = new List<int>();
        for (int i = 0; i < 32; i++) deck.Insert(UnityEngine.Random.Range(0, deck.Count + 1), i);
        int next = 0;
        while (true)
        {
            yield return new WaitForSeconds(UnityEngine.Random.Range(0.6f, 1.5f));
            int value = (next > 0 && UnityEngine.Random.value < 0.1f)
                ? deck[UnityEngine.Random.Range(0, next)]
                : deck[next++ % 32];
            string json = "{" +
                "\"type\":\"MiFare_Ultralight_NTAG\"," +
                $"\"uid\":\"SIM:{value:X2}\"," +
                $"\"stored_value\":\"{value}\"" +
            "}";
            OnNFCTagDetected(json);
        }
    }
#endif
}

// ----------------------------------------------------------------
// Data model
// ----------------------------------------------------------------

/// <summary>Parsed NFC tag information returned by the native plugin.</summary>
[Serializable]
public class NFCTagData
{
    public string TagType           { get; private set; }
    public string UID               { get; private set; }
    public string HistoricalBytes   { get; private set; }
    public string Aid               { get; private set; }
    public string SystemCode        { get; private set; }
    public string BlockSize         { get; private set; }
    public string BlockCount        { get; private set; }
    public string MemoryBlocks      { get; private set; }  // ISO 15693
    public string MemoryPages       { get; private set; }  // MiFare Ultralight pages 4-7
    public string MemoryBinary      { get; private set; }  // ISO 7816 READ BINARY
    public string MemoryNote        { get; private set; }
    public string StatusWord        { get; private set; }
    public string RawJson           { get; private set; }
    public int    StoredValue       { get; private set; } = -1; // decoded int, -1 = absent

    public static NFCTagData FromJson(string json)
    {
        var tag = new NFCTagData { RawJson = json };
        var dict = SimpleJsonParser.Parse(json);

        tag.TagType         = dict.GetValueOrDefault("type",             "");
        tag.UID             = dict.GetValueOrDefault("uid",              "");
        tag.HistoricalBytes = dict.GetValueOrDefault("historicalBytes",  "");
        tag.Aid             = dict.GetValueOrDefault("aid",              "");
        tag.SystemCode      = dict.GetValueOrDefault("systemCode",       "");
        tag.BlockSize       = dict.GetValueOrDefault("blockSize",        "");
        tag.BlockCount      = dict.GetValueOrDefault("blockCount",       "");
        tag.MemoryBlocks    = dict.GetValueOrDefault("memory_blocks",    "");
        tag.MemoryPages     = dict.GetValueOrDefault("memory_pages_4_7","");
        tag.MemoryBinary    = dict.GetValueOrDefault("memory_block_0",   "");
        tag.MemoryNote      = dict.GetValueOrDefault("memory_note",      "");
        tag.StatusWord      = dict.GetValueOrDefault("sw",               "");
        if (dict.TryGetValue("stored_value", out string sv) && int.TryParse(sv, out int parsed))
            tag.StoredValue = parsed;

        return tag;
    }

    public override string ToString()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Type    : {TagType}");
        sb.AppendLine($"UID     : {UID}");
        if (!string.IsNullOrEmpty(Aid))             sb.AppendLine($"AID     : {Aid}");
        if (!string.IsNullOrEmpty(SystemCode))      sb.AppendLine($"SysCode : {SystemCode}");
        if (!string.IsNullOrEmpty(BlockSize))       sb.AppendLine($"Block   : {BlockSize} bytes x {BlockCount}");
        if (!string.IsNullOrEmpty(HistoricalBytes)) sb.AppendLine($"Hist.   : {HistoricalBytes}");
        if (!string.IsNullOrEmpty(MemoryBinary))    sb.AppendLine($"Mem[0]  : {MemoryBinary}  (SW:{StatusWord})");
        if (!string.IsNullOrEmpty(MemoryPages))     sb.AppendLine($"Pages0-3: {MemoryPages}");
        if (!string.IsNullOrEmpty(MemoryBlocks))    sb.AppendLine($"Blocks  : {MemoryBlocks}");
        if (!string.IsNullOrEmpty(MemoryNote))      sb.AppendLine($"Note    : {MemoryNote}");
        return sb.ToString().TrimEnd();
    }
}

// ----------------------------------------------------------------
// Minimal JSON parser (avoids external dependencies)
// ----------------------------------------------------------------
internal static class SimpleJsonParser
{
    public static Dictionary<string, string> Parse(string json)
    {
        var result = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(json)) return result;

        // Strip outer braces
        json = json.Trim();
        if (json.StartsWith("{")) json = json.Substring(1);
        if (json.EndsWith("}"))   json = json.Substring(0, json.Length - 1);

        int i = 0;
        while (i < json.Length)
        {
            // Skip whitespace and commas
            while (i < json.Length && (json[i] == ',' || json[i] == ' ' || json[i] == '\n' || json[i] == '\r')) i++;
            if (i >= json.Length) break;

            // Read key
            if (json[i] != '"') break;
            string key = ReadQuotedString(json, ref i);

            // Skip colon
            while (i < json.Length && json[i] != ':') i++;
            i++; // skip ':'
            while (i < json.Length && json[i] == ' ') i++;

            // Read value
            if (i >= json.Length) break;
            string value;
            if (json[i] == '"')
            {
                value = ReadQuotedString(json, ref i);
            }
            else
            {
                int start = i;
                while (i < json.Length && json[i] != ',' && json[i] != '}') i++;
                value = json.Substring(start, i - start).Trim();
            }
            result[key] = value;
        }
        return result;
    }

    private static string ReadQuotedString(string json, ref int i)
    {
        i++; // skip opening quote
        var sb = new System.Text.StringBuilder();
        while (i < json.Length)
        {
            char c = json[i++];
            if (c == '"') break;
            if (c == '\\' && i < json.Length)
            {
                char esc = json[i++];
                switch (esc)
                {
                    case '"':  sb.Append('"');  break;
                    case '\\': sb.Append('\\'); break;
                    case 'n':  sb.Append('\n'); break;
                    case 't':  sb.Append('\t'); break;
                    default:   sb.Append(esc);  break;
                }
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
