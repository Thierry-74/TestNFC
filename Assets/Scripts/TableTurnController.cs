using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Simulation d'un tour de table (prototype Coinche) :
/// « À Nord de jouer » → scan → bip → carte affichée → joueur suivant.
/// Une seule session NFC reste ouverte pendant toute la donne (lecture continue),
/// pour enchaîner les cartes le plus vite possible. Ordre : Nord, Ouest, Sud, Est.
/// </summary>
public class TableTurnController : MonoBehaviour
{
    private static readonly string[] Players = { "Nord", "Ouest", "Sud", "Est" };
    private const int CardsPerDeal = 32;

    // ---- État de la donne ----
    private bool  _running;
    private int   _currentPlayer;
    private int   _playedCount;
    private float _turnStartTime;
    private float _dealStartTime;
    private readonly List<float>   _turnTimes   = new List<float>();
    private readonly string[]      _trickCards  = new string[4];
    private readonly float[]       _trickTimes  = new float[4];

    // ---- UI ----
    private GameObject      _root;
    private TextMeshProUGUI _turnLabel;
    private TextMeshProUGUI _cardLabel;
    private TextMeshProUGUI _infoLabel;
    private TextMeshProUGUI _trickLabel;
    private TextMeshProUGUI _statsLabel;
    private Button          _restartButton;

    // ---- Son ----
    private AudioSource _audio;
    private AudioClip   _okClip;
    private AudioClip   _errorClip;

    // ----------------------------------------------------------------
    void Awake()
    {
        _audio    = gameObject.AddComponent<AudioSource>();
        _audio.playOnAwake = false;
        _okClip    = MakeBeep("BipOk",     1760f, 0.07f);
        _errorClip = MakeBeep("BipErreur",  220f, 0.25f);
        BuildUI();
        _root.SetActive(false);
    }

    void OnDestroy() => Unbind();

    // ----------------------------------------------------------------
    // Démarrage / arrêt
    // ----------------------------------------------------------------
    public void Begin()
    {
        _root.SetActive(true);
        NewDeal();
    }

    private void NewDeal()
    {
        _turnTimes.Clear();
        _playedCount   = 0;
        _currentPlayer = 0;
        ClearTrick();
        _cardLabel.text  = "";
        _infoLabel.text  = "";
        _statsLabel.text = "";
        _restartButton.gameObject.SetActive(false);

        Bind();
        _running       = true;
        _dealStartTime = Time.realtimeSinceStartup;
        _turnStartTime = _dealStartTime;
        ShowTurn();
        NFCManager.Instance.StartContinuousScan(TurnMessage());
    }

    private void EndDeal(string reason)
    {
        if (!_running) return;
        _running = false;
        Unbind();
        if (NFCManager.Instance.IsScanning)
            NFCManager.Instance.StopScan(reason);
        _turnLabel.text = reason;
        _turnLabel.color = Color.white;
        _statsLabel.text = FormatStats(final: true);
        _restartButton.gameObject.SetActive(true);
    }

    private void Close()
    {
        EndDeal("Partie arrêtée");
        _root.SetActive(false);
    }

    private void Bind()
    {
        var nfc = NFCManager.Instance;
        nfc.OnTagDetected     += HandleTag;
        nfc.OnSessionTimedOut += HandleTimeout;
        nfc.OnSessionEnded    += HandleSessionEnded;
        nfc.OnError           += HandleError;
    }

    private void Unbind()
    {
        var nfc = NFCManager.Instance;
        if (nfc == null) return;
        nfc.OnTagDetected     -= HandleTag;
        nfc.OnSessionTimedOut -= HandleTimeout;
        nfc.OnSessionEnded    -= HandleSessionEnded;
        nfc.OnError           -= HandleError;
    }

    // ----------------------------------------------------------------
    // Événements NFC
    // ----------------------------------------------------------------
    private void HandleTag(NFCTagData tag)
    {
        if (!_running) return;

        // Aucun contrôle de jeu : toute lecture compte et fait passer au joueur suivant
        string shortName, fullName, color;
        bool recognized = CardDeck.TryGet(tag.StoredValue, out var card);
        if (recognized)
        {
            shortName = card.ShortName; fullName = card.FullName; color = card.Color;
        }
        else
        {
            shortName = tag.StoredValue >= 0 ? $"#{tag.StoredValue}" : "?";
            fullName  = $"Valeur hors jeu — UID {tag.UID}";
            color     = "#FFAA00";
        }

        float now     = Time.realtimeSinceStartup;
        float elapsed = now - _turnStartTime;
        _turnStartTime = now;
        _turnTimes.Add(elapsed);

        // Bip aigu si carte reconnue, bip grave sinon (le tour avance quand même)
        if (!NFCManager.Instance.Feedback(recognized))
            _audio.PlayOneShot(recognized ? _okClip : _errorClip);

        int slot = _playedCount % 4;
        if (slot == 0) ClearTrick();
        _trickCards[slot] = $"<color={color}>{shortName}</color>";
        _trickTimes[slot] = elapsed;
        _playedCount++;

        _cardLabel.text = $"<size=50%>{Players[_currentPlayer]} joue</size>\n" +
                          $"<color={color}><b>{shortName}</b></color>\n" +
                          $"<size=40%>{fullName} — {elapsed:0.00} s</size>";
        _infoLabel.text = "";
        RefreshTrick();
        _statsLabel.text = FormatStats(final: false);

        if (_playedCount >= CardsPerDeal)
        {
            EndDeal("Donne terminée ✓");
            return;
        }

        _currentPlayer = (_currentPlayer + 1) % 4;
        ShowTurn();
        NFCManager.Instance.SetAlertMessage(TurnMessage());
    }

    // iOS ferme une session au bout d'environ 60 s : on la rouvre aussitôt.
    private void HandleTimeout()
    {
        if (!_running) return;
        _infoLabel.text = "<color=#FFAA00>Session NFC relancée (limite iOS de 60 s)</color>";
        NFCManager.Instance.StartContinuousScan(TurnMessage());
    }

    // « Annuler » sur la feuille iOS = fin de partie
    private void HandleSessionEnded() => EndDeal("Partie interrompue");

    private void HandleError(string message) => EndDeal($"Erreur : {message}");

    // ----------------------------------------------------------------
    // Affichage
    // ----------------------------------------------------------------
    private string TurnMessage() => $"À {Players[_currentPlayer]} de jouer";

    private void ShowTurn()
    {
        int trick = _playedCount / 4 + 1;
        _turnLabel.text  = $"<size=45%>Pli {trick}/8</size>\n{TurnMessage()}";
        _turnLabel.color = Color.yellow;
    }

    private void ClearTrick()
    {
        for (int i = 0; i < 4; i++) { _trickCards[i] = null; _trickTimes[i] = 0; }
        RefreshTrick();
    }

    private void RefreshTrick()
    {
        // Rotation simple : chaque pli commence par Nord
        var sb = new StringBuilder();
        for (int i = 0; i < 4; i++)
        {
            string player = Players[i];
            string c = _trickCards[i] ?? "<color=#555555>—</color>";
            string t = _trickCards[i] != null ? $"<color=#888888>{_trickTimes[i]:0.00} s</color>" : "";
            sb.AppendLine($"{player,-6}  {c}   {t}");
        }
        _trickLabel.text = sb.ToString();
    }

    private string FormatStats(bool final)
    {
        if (_turnTimes.Count == 0) return "";
        float sum = 0, min = float.MaxValue, max = 0;
        // Le 1er temps inclut l'ouverture de la session : exclu des stats s'il y en a d'autres
        int from = _turnTimes.Count > 1 ? 1 : 0;
        for (int i = from; i < _turnTimes.Count; i++)
        {
            float t = _turnTimes[i];
            sum += t; if (t < min) min = t; if (t > max) max = t;
        }
        int n = _turnTimes.Count - from;
        string s = $"{_turnTimes.Count} cartes — moyenne {sum / n:0.00} s " +
                   $"(min {min:0.00} / max {max:0.00})";
        if (final)
            s += $"\nDurée totale : {Time.realtimeSinceStartup - _dealStartTime:0.0} s";
        return s;
    }

    // ----------------------------------------------------------------
    // Bip généré par code (pas de fichier audio)
    // ----------------------------------------------------------------
    private static AudioClip MakeBeep(string name, float frequency, float duration)
    {
        const int rate = 44100;
        int samples = Mathf.CeilToInt(rate * duration);
        var data = new float[samples];
        int fade = rate / 200; // 5 ms de fondu pour éviter les clics
        for (int i = 0; i < samples; i++)
        {
            float env = Mathf.Min(1f, Mathf.Min(i, samples - 1 - i) / (float)fade);
            data[i] = Mathf.Sin(2f * Mathf.PI * frequency * i / rate) * 0.6f * env;
        }
        var clip = AudioClip.Create(name, samples, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    // ----------------------------------------------------------------
    // UI construite par code. La feuille NFC d'iOS couvre le bas de l'écran
    // pendant la partie : l'essentiel est donc placé dans la moitié haute.
    // ----------------------------------------------------------------
    private void BuildUI()
    {
        var canvasGo = new GameObject("TableCanvas");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode   = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10; // au-dessus de l'écran de test
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode         = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080, 1920);
        canvasGo.AddComponent<GraphicRaycaster>();
        _root = canvasGo;

        var bg = new GameObject("Background");
        bg.transform.SetParent(canvasGo.transform, false);
        Stretch(bg.AddComponent<RectTransform>(), Vector2.zero, Vector2.one);
        bg.AddComponent<Image>().color = new Color(0.02f, 0.18f, 0.08f); // tapis vert

        _turnLabel  = MakeText(bg.transform, "Turn",  new Vector2(0.03f, 0.84f), new Vector2(0.80f, 0.96f), 80, FontStyles.Bold);
        _cardLabel  = MakeText(bg.transform, "Card",  new Vector2(0.03f, 0.66f), new Vector2(0.97f, 0.84f), 110);
        _cardLabel.alignment = TextAlignmentOptions.Center;
        _infoLabel  = MakeText(bg.transform, "Info",  new Vector2(0.03f, 0.61f), new Vector2(0.97f, 0.66f), 38);
        _infoLabel.alignment = TextAlignmentOptions.Center;
        _trickLabel = MakeText(bg.transform, "Trick", new Vector2(0.10f, 0.46f), new Vector2(0.97f, 0.61f), 44);
        _statsLabel = MakeText(bg.transform, "Stats", new Vector2(0.03f, 0.20f), new Vector2(0.97f, 0.30f), 32);
        _statsLabel.color = new Color(0.8f, 0.8f, 0.8f);

        var stop = MakeButton(bg.transform, "Quitter", new Vector2(0.80f, 0.90f), new Vector2(0.97f, 0.96f),
                          new Color(0.8f, 0.2f, 0.2f));
        stop.onClick.AddListener(Close);

        _restartButton = MakeButton(bg.transform, "Nouvelle donne", new Vector2(0.20f, 0.06f), new Vector2(0.80f, 0.16f),
                                new Color(0.2f, 0.6f, 1f));
        _restartButton.onClick.AddListener(NewDeal);
    }

    private static void Stretch(RectTransform rt, Vector2 min, Vector2 max)
    {
        rt.anchorMin = min; rt.anchorMax = max;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
    }

    private static TextMeshProUGUI MakeText(Transform parent, string name, Vector2 min, Vector2 max,
                                        float size, FontStyles style = FontStyles.Normal)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        Stretch(go.AddComponent<RectTransform>(), min, max);
        var tmp = go.AddComponent<TextMeshProUGUI>();
        tmp.fontSize  = size;
        tmp.fontStyle = style;
        tmp.color     = Color.white;
        tmp.richText  = true;
        tmp.alignment = TextAlignmentOptions.MidlineLeft;
        return tmp;
    }

    private static Button MakeButton(Transform parent, string label, Vector2 min, Vector2 max, Color color)
    {
        var go = new GameObject(label);
        go.transform.SetParent(parent, false);
        Stretch(go.AddComponent<RectTransform>(), min, max);
        go.AddComponent<Image>().color = color;
        var btn = go.AddComponent<Button>();
        var t = MakeText(go.transform, "Label", Vector2.zero, Vector2.one, 34);
        t.text      = label;
        t.alignment = TextAlignmentOptions.Center;
        return btn;
    }
}
