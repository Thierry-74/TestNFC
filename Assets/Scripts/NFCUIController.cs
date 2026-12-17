using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using TMPro;

/// <summary>
/// NFC test UI — wire up via Inspector or let this script create the UI at runtime.
/// To use: attach to any GameObject in the scene.
/// </summary>
public class NFCUIController : MonoBehaviour
{
    [Header("UI References (auto-created if null)")]
    [SerializeField] private Button         scanButton;
    [SerializeField] private Button         stopButton;
    [SerializeField] private Button         writeButton;
    [SerializeField] private Button         playButton;
    [SerializeField] private TMP_InputField valueInput;
    [SerializeField] private TMP_Text       statusLabel;
    [SerializeField] private TMP_Text       resultText;
    [SerializeField] private TMP_Text       uidLabel;
    [SerializeField] private ScrollRect     scrollRect;

    // Runtime UI root (only used when auto-created)
    private GameObject _uiRoot;

    // Simulation de tour de table (bouton JOUER)
    private TableTurnController _table;

    // ----------------------------------------------------------------
    void Start()
    {
        if (scanButton == null) BuildUI();
        BindNFCEvents();
        UpdateStatus("Prêt", Color.white);
        resultText.text = "";
        uidLabel.text = "";
        stopButton.interactable = false;

#if UNITY_EDITOR
        statusLabel.text += "\n<color=#FFAA00>[Editeur: simulation activée]</color>";
#elif UNITY_IOS
        if (!NFCManager.Instance.IsAvailable)
            UpdateStatus("NFC non disponible sur cet appareil", Color.red);
#endif
    }

    void OnDestroy()
    {
        if (NFCManager.Instance == null) return;
        NFCManager.Instance.OnTagDetected    -= HandleTagDetected;
        NFCManager.Instance.OnError          -= HandleError;
        NFCManager.Instance.OnSessionStarted -= HandleSessionStarted;
        NFCManager.Instance.OnSessionEnded   -= HandleSessionEnded;
        NFCManager.Instance.OnWriteSuccess   -= HandleWriteSuccess;
    }

    // ----------------------------------------------------------------
    // Button handlers
    // ----------------------------------------------------------------
    private void OnScanClicked()
    {
        resultText.text = "";
        uidLabel.text   = "";
        NFCManager.Instance.StartScan("Approchez votre carte");
    }

    private void OnPlayClicked()
    {
        if (_table == null)
            _table = new GameObject("TableTurnController").AddComponent<TableTurnController>();
        _table.Begin();
    }

    private void OnStopClicked()
    {
        NFCManager.Instance.StopScan("Annulé par l'utilisateur");
    }

    private void OnWriteClicked()
    {
        string input = valueInput != null ? valueInput.text.Trim() : "0";
        if (!int.TryParse(input, out int value) || value < 0 || value > 31)
        {
            UpdateStatus("Valeur invalide (0-31)", Color.red);
            return;
        }
        resultText.text = "";
        uidLabel.text   = "";
        NFCManager.Instance.StartWrite(value);
    }

    // ----------------------------------------------------------------
    // NFCManager event handlers
    // ----------------------------------------------------------------
    private void BindNFCEvents()
    {
        NFCManager.Instance.OnTagDetected    += HandleTagDetected;
        NFCManager.Instance.OnError          += HandleError;
        NFCManager.Instance.OnSessionStarted += HandleSessionStarted;
        NFCManager.Instance.OnSessionEnded   += HandleSessionEnded;
        NFCManager.Instance.OnWriteSuccess   += HandleWriteSuccess;
    }

    private void HandleSessionStarted()
    {
        scanButton.interactable  = false;
        writeButton.interactable = false;
        playButton.interactable  = false;
        stopButton.interactable  = true;
        UpdateStatus("Session en cours...", Color.yellow);
    }

    private void HandleSessionEnded()
    {
        scanButton.interactable  = true;
        writeButton.interactable = true;
        playButton.interactable  = true;
        stopButton.interactable  = false;
        if (string.IsNullOrEmpty(resultText.text))
            UpdateStatus("Session terminée", Color.grey);
    }

    private void HandleTagDetected(NFCTagData tag)
    {
        if (NFCManager.Instance.IsContinuous) return; // lecture gérée par le tour de table
        scanButton.interactable = true;
        stopButton.interactable = false;

        UpdateStatus("Carte détectée !", Color.green);
        uidLabel.text = $"<b>UID:</b> {tag.UID}";
        resultText.text = FormatTagResult(tag);

        // Scroll to top
        Canvas.ForceUpdateCanvases();
        if (scrollRect) scrollRect.normalizedPosition = new Vector2(0, 1);
    }

    private void HandleWriteSuccess(int value)
    {
        scanButton.interactable  = true;
        writeButton.interactable = true;
        playButton.interactable  = true;
        stopButton.interactable  = false;

        if (CardDeck.TryGet(value, out var card))
        {
            UpdateStatus("Écriture réussie !", Color.green);
            resultText.text = $"<b>Écrit sur la carte :</b>\n" +
                              $"<color={card.Color}><size=52><b>{card.Rank} {card.Symbol}</b></size>\n" +
                              $"<size=28>{card.Suit}</size></color>\n" +
                              $"<size=20><color=#888888>Index {value} — Page 4 NTAG213</color></size>";
        }
        else
        {
            UpdateStatus($"Index {value} écrit", Color.green);
            resultText.text = $"<b>Index {value}</b> écrit sur la carte";
        }
    }

    // Clamp the input field to 0-31 on edit end
    private void ClampValueInput(string input)
    {
        if (int.TryParse(input, out int v))
            valueInput.text = Mathf.Clamp(v, 0, 31).ToString();
    }

    private void HandleError(string message)
    {
        scanButton.interactable  = true;
        writeButton.interactable = true;
        playButton.interactable  = true;
        stopButton.interactable  = false;
        UpdateStatus($"Erreur: {message}", Color.red);
    }

    // ----------------------------------------------------------------
    // Formatting
    // ----------------------------------------------------------------
    private string FormatTagResult(NFCTagData tag)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"<b>Type:</b> {tag.TagType}");
        sb.AppendLine($"<b>UID:</b> {tag.UID}");

        if (!string.IsNullOrEmpty(tag.Aid))
            sb.AppendLine($"<b>AID:</b> {tag.Aid}");
        if (!string.IsNullOrEmpty(tag.SystemCode))
            sb.AppendLine($"<b>System Code:</b> {tag.SystemCode}");
        if (!string.IsNullOrEmpty(tag.BlockSize))
            sb.AppendLine($"<b>Blocs:</b> {tag.BlockCount} x {tag.BlockSize} octets");
        if (!string.IsNullOrEmpty(tag.HistoricalBytes))
            sb.AppendLine($"<b>Historical:</b> {tag.HistoricalBytes}");

        // Memory section
        bool hasMemory = !string.IsNullOrEmpty(tag.MemoryBinary) ||
                         !string.IsNullOrEmpty(tag.MemoryPages)  ||
                         !string.IsNullOrEmpty(tag.MemoryBlocks);
        if (hasMemory)
        {
            sb.AppendLine("\n<b>── Mémoire ──</b>");
            if (!string.IsNullOrEmpty(tag.MemoryBinary))
                sb.AppendLine($"<b>Bloc 0 (READ BINARY):</b>\n{FormatHex(tag.MemoryBinary)}");
            if (!string.IsNullOrEmpty(tag.MemoryPages))
                sb.AppendLine($"<b>Pages 0-3 (NTAG/UL):</b>\n{FormatHex(tag.MemoryPages)}");
            if (!string.IsNullOrEmpty(tag.MemoryBlocks))
                sb.AppendLine($"<b>Blocs lus:</b>\n{FormatBlocks(tag.MemoryBlocks)}");
            if (!string.IsNullOrEmpty(tag.StatusWord))
                sb.AppendLine($"<b>SW:</b> {tag.StatusWord}");
        }

        if (tag.StoredValue >= 0)
        {
            sb.AppendLine($"\n<b>Index :</b> {tag.StoredValue}");
            if (CardDeck.TryGet(tag.StoredValue, out var card))
                sb.AppendLine($"<color={card.Color}><size=80><b>{card.Rank} {card.Symbol}</b></size>\n<size=80>{card.Suit}</size></color>");
            else
                sb.AppendLine($"<color=#FFAA00>Index hors tableau (0-31)</color>");
        }

        if (!string.IsNullOrEmpty(tag.MemoryNote))
            sb.AppendLine($"\n<color=#FFAA00>{tag.MemoryNote}</color>");

        return sb.ToString();
    }

    // Format raw hex bytes into groups of 4, 4 per line
    private string FormatHex(string hex)
    {
        string[] bytes = hex.Split(':');
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0 && i % 16 == 0) sb.AppendLine();
            else if (i > 0 && i % 4 == 0) sb.Append("  ");
            else if (i > 0) sb.Append(' ');
            sb.Append(bytes[i]);
        }
        return sb.ToString();
    }

    // Format "[0]XX:XX [1]XX:XX ..." into individual lines
    private string FormatBlocks(string blocks)
    {
        return blocks.Replace(" [", "\n[");
    }

    private void UpdateStatus(string msg, Color color)
    {
        if (statusLabel == null) return;
        statusLabel.text  = msg;
        statusLabel.color = color;
    }

    // ----------------------------------------------------------------
    // Procedural UI construction (used when references not set in Inspector)
    // ----------------------------------------------------------------
    private void BuildUI()
    {
        // EventSystem — required for all UI interaction (touch/click)
        if (FindFirstObjectByType<EventSystem>() == null)
        {
            var esGo = new GameObject("EventSystem");
            esGo.AddComponent<EventSystem>();
            // Use InputSystemUIInputModule if available, fallback to StandaloneInputModule
#if ENABLE_INPUT_SYSTEM
            esGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
            esGo.AddComponent<StandaloneInputModule>();
#endif
        }

        // Canvas
        var canvasGo = new GameObject("NFCCanvas");
        var canvas   = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvasGo.AddComponent<CanvasScaler>().uiScaleMode =
            CanvasScaler.ScaleMode.ScaleWithScreenSize;
        canvasGo.GetComponent<CanvasScaler>().referenceResolution = new Vector2(1080, 1920);
        canvasGo.AddComponent<GraphicRaycaster>();
        _uiRoot = canvasGo;

        // Background panel
        var bg = CreatePanel(canvasGo.transform, "Background",
            new Vector2(0, 0), new Vector2(1, 1), Color.black);

        // Title
        var title = CreateText(bg.transform, "Title", "\nTest cartes intelligentes",
            new Vector2(0.05f, 0.90f), new Vector2(0.95f, 0.98f), 48, FontStyles.Bold);
        title.color = Color.cyan;

        // Status
        statusLabel = CreateText(bg.transform, "Status", "Prêt",
            new Vector2(0.05f, 0.82f), new Vector2(0.95f, 0.89f), 30);

        // UID label
        uidLabel = CreateText(bg.transform, "UIDLabel", "",
            new Vector2(0.05f, 0.75f), new Vector2(0.95f, 0.82f), 28);
        uidLabel.color = Color.green;

        // Scroll area for results
        var scrollGo = new GameObject("Scroll");
        scrollGo.transform.SetParent(bg.transform, false);
        var scrollRt = scrollGo.AddComponent<RectTransform>();
        scrollRt.anchorMin = new Vector2(0.02f, 0.20f);
        scrollRt.anchorMax = new Vector2(0.98f, 0.74f);
        scrollRt.offsetMin = scrollRt.offsetMax = Vector2.zero;
        scrollRect = scrollGo.AddComponent<ScrollRect>();
        scrollRect.horizontal = false;
        scrollGo.AddComponent<Image>().color = new Color(0.1f, 0.1f, 0.1f, 0.8f);

        var viewport = new GameObject("Viewport");
        viewport.transform.SetParent(scrollGo.transform, false);
        var viewportRt = viewport.AddComponent<RectTransform>();
        viewportRt.anchorMin = Vector2.zero;
        viewportRt.anchorMax = Vector2.one;
        viewportRt.offsetMin = viewportRt.offsetMax = Vector2.zero;
        viewport.AddComponent<Mask>().showMaskGraphic = false;
        viewport.AddComponent<Image>();
        scrollRect.viewport = viewportRt;

        var content = new GameObject("Content");
        content.transform.SetParent(viewport.transform, false);
        var contentRt = content.AddComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0, 1);
        contentRt.anchorMax = new Vector2(1, 1);
        contentRt.pivot     = new Vector2(0, 1);
        contentRt.offsetMin = contentRt.offsetMax = Vector2.zero;
        scrollRect.content = contentRt;
        var csf = content.AddComponent<ContentSizeFitter>();
        csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        resultText = content.AddComponent<TextMeshProUGUI>();
        resultText.fontSize    = 22;
        resultText.color       = Color.white;
        resultText.richText    = true;
        resultText.margin      = new Vector4(10, 5, 10, 5);

        // Write section — input field + write button
        var inputBg = CreatePanel(bg.transform, "InputBg",
            new Vector2(0.05f, 0.19f), new Vector2(0.50f, 0.29f), new Color(0.15f, 0.15f, 0.15f));

        var inputGo = new GameObject("ValueInput");
        inputGo.transform.SetParent(bg.transform, false);
        var inputRt = inputGo.AddComponent<RectTransform>();
        inputRt.anchorMin = new Vector2(0.06f, 0.20f);
        inputRt.anchorMax = new Vector2(0.49f, 0.28f);
        inputRt.offsetMin = inputRt.offsetMax = Vector2.zero;
        inputGo.AddComponent<Image>().color = new Color(0.2f, 0.2f, 0.2f);
        valueInput = inputGo.AddComponent<TMP_InputField>();
        valueInput.contentType   = TMP_InputField.ContentType.IntegerNumber;
        valueInput.characterLimit = 2;
        valueInput.text = "0";
        valueInput.onEndEdit.AddListener(ClampValueInput);

        var placeholder = new GameObject("Placeholder");
        placeholder.transform.SetParent(inputGo.transform, false);
        var phRt = placeholder.AddComponent<RectTransform>();
        phRt.anchorMin = Vector2.zero; phRt.anchorMax = Vector2.one;
        phRt.offsetMin = new Vector2(8, 0); phRt.offsetMax = Vector2.zero;
        var phTmp = placeholder.AddComponent<TextMeshProUGUI>();
        phTmp.text = "0-54"; phTmp.fontSize = 26; phTmp.color = Color.grey;
        valueInput.placeholder = phTmp;

        var textArea = new GameObject("TextArea");
        textArea.transform.SetParent(inputGo.transform, false);
        var taRt = textArea.AddComponent<RectTransform>();
        taRt.anchorMin = Vector2.zero; taRt.anchorMax = Vector2.one;
        taRt.offsetMin = new Vector2(8, 0); taRt.offsetMax = Vector2.zero;
        textArea.AddComponent<RectMask2D>();
        var inputTmp = textArea.AddComponent<TextMeshProUGUI>();
        inputTmp.fontSize = 28; inputTmp.color = Color.white; inputTmp.alignment = TextAlignmentOptions.MidlineLeft;
        valueInput.textViewport = taRt;
        valueInput.textComponent = inputTmp;

        var labelGo = CreateText(bg.transform, "WriteLabel", "Index carte (0-31) :",
            new Vector2(0.05f, 0.29f), new Vector2(0.50f, 0.35f), 24);
        labelGo.color = Color.grey;

        writeButton = CreateButton(bg.transform, "WriteBtn", "Écrire sur carte",
            new Vector2(0.52f, 0.19f), new Vector2(0.95f, 0.29f), new Color(0.2f, 0.7f, 0.4f));
        writeButton.onClick.AddListener(OnWriteClicked);

        // Scan / Play / Stop buttons
        scanButton = CreateButton(bg.transform, "ScanBtn", "Scanner une carte",
            new Vector2(0.05f, 0.06f), new Vector2(0.38f, 0.17f), new Color(0.2f, 0.6f, 1f));
        scanButton.onClick.AddListener(OnScanClicked);

        playButton = CreateButton(bg.transform, "PlayBtn", "JOUER",
            new Vector2(0.40f, 0.06f), new Vector2(0.66f, 0.17f), new Color(0.95f, 0.6f, 0.1f));
        playButton.onClick.AddListener(OnPlayClicked);

        stopButton = CreateButton(bg.transform, "StopBtn", "Arrêter",
            new Vector2(0.68f, 0.06f), new Vector2(0.95f, 0.17f), new Color(0.8f, 0.2f, 0.2f));
        stopButton.onClick.AddListener(OnStopClicked);
    }

    // ---- UI helpers ----

    private Image CreatePanel(Transform parent, string name,
        Vector2 anchorMin, Vector2 anchorMax, Color color)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt  = go.AddComponent<RectTransform>();
        rt.anchorMin  = anchorMin;
        rt.anchorMax  = anchorMax;
        rt.offsetMin  = rt.offsetMax = Vector2.zero;
        var img = go.AddComponent<Image>();
        img.color = color;
        return img;
    }

    private TextMeshProUGUI CreateText(Transform parent, string name, string text,
        Vector2 anchorMin, Vector2 anchorMax, float fontSize,
        FontStyles style = FontStyles.Normal)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        var tmp = go.AddComponent<TextMeshProUGUI>();
        tmp.text       = text;
        tmp.fontSize   = fontSize;
        tmp.color      = Color.white;
        tmp.fontStyle  = style;
        tmp.richText   = true;
        return tmp;
    }

    private Button CreateButton(Transform parent, string name, string label,
        Vector2 anchorMin, Vector2 anchorMax, Color bgColor)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        var img = go.AddComponent<Image>();
        img.color = bgColor;
        var btn = go.AddComponent<Button>();
        var colors = btn.colors;
        colors.highlightedColor = bgColor * 1.3f;
        colors.pressedColor     = bgColor * 0.7f;
        btn.colors = colors;

        var textGo = new GameObject("Label");
        textGo.transform.SetParent(go.transform, false);
        var textRt = textGo.AddComponent<RectTransform>();
        textRt.anchorMin = Vector2.zero;
        textRt.anchorMax = Vector2.one;
        textRt.offsetMin = textRt.offsetMax = Vector2.zero;
        var tmp = textGo.AddComponent<TextMeshProUGUI>();
        tmp.text      = label;
        tmp.fontSize  = 26;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color     = Color.white;

        return btn;
    }
}
