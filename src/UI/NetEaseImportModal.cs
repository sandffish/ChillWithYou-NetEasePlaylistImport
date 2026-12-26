using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using Bulbul;
using Cysharp.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace NetEasePlaylistImport
{
    internal sealed class NetEaseImportModalHost : MonoBehaviour
    {
        private void Update()
        {
            if (!NetEaseImportModal.IsHostActive(this))
            {
                return;
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                NetEaseImportModal.Close();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                NetEaseImportModal.BeginImportFromKeyboard();
            }
        }

        private void OnDestroy()
        {
            NetEaseImportModal.HandleHostDestroyed(this);
        }
    }

    internal static class NetEaseImportModal
    {
        private static readonly Color PanelColor = new Color32(0x20, 0x22, 0x27, 0xFF);
        private static readonly Color InputColor = new Color32(0x2B, 0x2E, 0x35, 0xFF);
        private static readonly Color NeutralButtonColor = new Color32(0x34, 0x38, 0x42, 0xFF);
        private static readonly Color RedColor = new Color32(0xD3, 0x3A, 0x31, 0xFF);
        private static readonly Color PrimaryTextColor = new Color32(0xF4, 0xF5, 0xF7, 0xFF);
        private static readonly Color SecondaryTextColor = new Color32(0xB3, 0xB9, 0xC3, 0xFF);
        private static readonly Color MutedTextColor = new Color32(0x7F, 0x86, 0x92, 0xFF);
        private static readonly Color StatusTextColor = new Color32(0xCA, 0xD0, 0xD8, 0xFF);
        private static readonly Color InfoTextColor = new Color32(0xB8, 0xC8, 0xDF, 0xFF);
        private static readonly Color WarningTextColor = new Color32(0xF0, 0xC7, 0x6A, 0xFF);
        private static readonly Color ErrorTextColor = new Color32(0xFF, 0x8D, 0x85, 0xFF);

        private static readonly List<UnityEngine.Object> OwnedResources = new List<UnityEngine.Object>();

        private static GameObject _canvasObject;
        private static Canvas _canvas;
        private static NetEaseImportModalHost _host;
        private static GameObject _eventSystemObject;
        private static TMP_InputField _inputField;
        private static TMP_Text _statusText;
        private static Button _pasteButton;
        private static Button _importButton;
        private static Button _clearButton;
        private static TMP_Text _clearLabel;
        private static Button _closeButton;
        private static TMP_Text _importButtonLabel;
        private static TMP_Text _closeButtonLabel;
        private static CancellationTokenSource _importCts;
        private static int _sessionId;
        private static bool _isOpen;
        private static bool _isImporting;

        public static bool IsHostActive(NetEaseImportModalHost host)
        {
            return _isOpen && ReferenceEquals(_host, host) && _canvasObject != null;
        }

        public static void Open()
        {
            if (_isOpen && _canvasObject != null)
            {
                FocusInput();
                return;
            }

            if (_canvasObject != null || _host != null)
            {
                CloseInternal();
            }

            try
            {
                Build();
                _sessionId++;
                _isOpen = true;
                _isImporting = false;
                FocusInput();
                FocusInputNextFrame(_sessionId).Forget();
            }
            catch (Exception ex)
            {
                if (NetEasePlaylistPlugin.Log != null)
                {
                    NetEasePlaylistPlugin.Log.LogWarning("Failed to open NetEase import modal: " + ex.GetType().Name);
                }

                CloseInternal();
            }
        }

        public static void Close()
        {
            if (_isOpen || _canvasObject != null || _host != null)
            {
                CloseInternal();
            }
        }

        public static void CloseIfOpen()
        {
            Close();
        }

        public static void Cleanup()
        {
            CloseInternal();
        }

        public static void BeginImportFromKeyboard()
        {
            if (!_isOpen || _isImporting)
            {
                return;
            }

            BeginImport();
        }

        public static void HandleHostDestroyed(NetEaseImportModalHost host)
        {
            if (!ReferenceEquals(_host, host))
            {
                return;
            }

            CancelCurrentImport();
            _sessionId++;
            _isOpen = false;
            _isImporting = false;
            _host = null;
            _canvasObject = null;
            _canvas = null;
            _inputField = null;
            _statusText = null;
            _pasteButton = null;
            _importButton = null;
            _clearButton = null;
            _clearLabel = null;
            _closeButton = null;
            _importButtonLabel = null;
            _closeButtonLabel = null;
            NetEaseUiUtility.DestroyOwned(OwnedResources);
            DestroyOwnedEventSystem();
        }

        private static void CloseInternal()
        {
            _sessionId++;
            _isOpen = false;
            _isImporting = false;
            CancelCurrentImport();

            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }

            if (_canvasObject != null)
            {
                _canvasObject.SetActive(false);
                UnityEngine.Object.Destroy(_canvasObject);
            }

            _canvasObject = null;
            _canvas = null;
            _host = null;
            _inputField = null;
            _statusText = null;
            _pasteButton = null;
            _importButton = null;
            _clearButton = null;
            _clearLabel = null;
            _closeButton = null;
            _importButtonLabel = null;
            _closeButtonLabel = null;
            NetEaseUiUtility.DestroyOwned(OwnedResources);
            DestroyOwnedEventSystem();
        }

        private static void CancelCurrentImport()
        {
            CancellationTokenSource cts = _importCts;
            _importCts = null;
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            catch (Exception)
            {
            }
        }

        private static void DestroyOwnedEventSystem()
        {
            if (_eventSystemObject == null)
            {
                return;
            }

            _eventSystemObject.SetActive(false);
            UnityEngine.Object.Destroy(_eventSystemObject);
            _eventSystemObject = null;
        }

        private static void EnsureEventSystem()
        {
            if (EventSystem.current != null)
            {
                return;
            }

            _eventSystemObject = new GameObject("NetEaseImportEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
        }

        private static async UniTaskVoid FocusInputNextFrame(int session)
        {
            await UniTask.Yield(PlayerLoopTiming.PostLateUpdate);
            if (session == _sessionId && _isOpen && _canvasObject != null)
            {
                FocusInput();
            }
        }

        private static void FocusInput()
        {
            if (_inputField == null || !_inputField.gameObject.activeInHierarchy)
            {
                return;
            }

            EnsureEventSystem();
            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
                EventSystem.current.SetSelectedGameObject(_inputField.gameObject);
            }

            _inputField.ActivateInputField();
            _inputField.Select();
        }

        private static void Build()
        {
            TMP_FontAsset font = NetEaseUiUtility.ResolveFont();
            Sprite panelSprite = NetEaseUiUtility.CreateRoundedSprite(64, 26f, 30, OwnedResources);
            Sprite controlSprite = NetEaseUiUtility.CreateRoundedSprite(64, 13f, 16, OwnedResources);
            EnsureEventSystem();

            _canvasObject = new GameObject(
                "NetEasePlaylistImportCanvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(CanvasScaler),
                typeof(GraphicRaycaster));
            _canvasObject.layer = NetEaseUiUtility.UiLayer;
            _host = _canvasObject.AddComponent<NetEaseImportModalHost>();
            _canvas = _canvasObject.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 30000;

            CanvasScaler scaler = _canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            RectTransform backdropRect = NetEaseUiUtility.CreateRect("Backdrop", _canvasObject.transform);
            NetEaseUiUtility.Stretch(backdropRect);
            NetEaseUiUtility.AddImage(backdropRect, null, new Color(0f, 0f, 0f, 0.58f), true);

            RectTransform panel = NetEaseUiUtility.CreateRect("Panel", backdropRect);
            NetEaseUiUtility.Place(panel, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(860f, 440f));
            NetEaseUiUtility.AddImage(panel, panelSprite, PanelColor, true);

            RectTransform accent = NetEaseUiUtility.CreateRect("Accent", panel);
            NetEaseUiUtility.Place(accent, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -32f), new Vector2(6f, 36f));
            NetEaseUiUtility.AddImage(accent, null, RedColor, false);

            RectTransform titleRect = NetEaseUiUtility.CreateRect("Title", panel);
            NetEaseUiUtility.Place(titleRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(58f, -25f), new Vector2(700f, 46f));
            TextMeshProUGUI title = NetEaseUiUtility.AddText(
                titleRect,
                "导入网易云歌单",
                font,
                30f,
                PrimaryTextColor,
                TextAlignmentOptions.Left,
                FontStyles.Bold);
            title.enableWordWrapping = false;

            RectTransform subtitleRect = NetEaseUiUtility.CreateRect("Subtitle", panel);
            NetEaseUiUtility.Place(subtitleRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -82f), new Vector2(780f, 25f));
            TextMeshProUGUI subtitle = NetEaseUiUtility.AddText(
                subtitleRect,
                "仅导入公开歌单信息，不收集账号密码。",
                font,
                16f,
                SecondaryTextColor,
                TextAlignmentOptions.Left);
            subtitle.enableWordWrapping = false;

            RectTransform separator = NetEaseUiUtility.CreateRect("Separator", panel);
            NetEaseUiUtility.Place(separator, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -116f), new Vector2(780f, 1f));
            NetEaseUiUtility.AddImage(separator, null, new Color(1f, 1f, 1f, 0.08f), false);

            RectTransform labelRect = NetEaseUiUtility.CreateRect("InputLabel", panel);
            NetEaseUiUtility.Place(labelRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -128f), new Vector2(300f, 24f));
            TextMeshProUGUI inputLabel = NetEaseUiUtility.AddText(
                labelRect,
                "歌单链接",
                font,
                16f,
                SecondaryTextColor,
                TextAlignmentOptions.Left);
            inputLabel.enableWordWrapping = false;

            BuildInputField(panel, font, controlSprite);
            BuildPasteButton(panel, font, controlSprite);
            BuildStatusText(panel, font);
            BuildFooter(panel, font, controlSprite);
        }

        private static void BuildInputField(RectTransform panel, TMP_FontAsset font, Sprite controlSprite)
        {
            RectTransform inputRect = NetEaseUiUtility.CreateRect("PlaylistUrlInput", panel);
            NetEaseUiUtility.Place(inputRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -158f), new Vector2(656f, 56f));
            inputRect.gameObject.SetActive(false);

            Image background = NetEaseUiUtility.AddImage(inputRect, controlSprite, InputColor, true);
            TMP_InputField input = inputRect.gameObject.AddComponent<TMP_InputField>();

            RectTransform textArea = NetEaseUiUtility.CreateRect("Text Area", inputRect);
            NetEaseUiUtility.Stretch(textArea, 16f, 8f, 16f, 8f);
            textArea.gameObject.AddComponent<RectMask2D>();

            RectTransform placeholderRect = NetEaseUiUtility.CreateRect("Placeholder", textArea);
            NetEaseUiUtility.Stretch(placeholderRect);
            TextMeshProUGUI placeholder = NetEaseUiUtility.AddText(
                placeholderRect,
                "粘贴网易云歌单链接或短链接",
                font,
                17f,
                MutedTextColor,
                TextAlignmentOptions.Left);
            placeholder.enableWordWrapping = false;

            RectTransform textRect = NetEaseUiUtility.CreateRect("Text", textArea);
            NetEaseUiUtility.Stretch(textRect);
            TextMeshProUGUI text = NetEaseUiUtility.AddText(
                textRect,
                "",
                font,
                17f,
                PrimaryTextColor,
                TextAlignmentOptions.Left);
            text.enableWordWrapping = false;

            input.textViewport = textArea;
            input.textComponent = text;
            input.placeholder = placeholder;
            input.targetGraphic = background;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.richText = false;
            input.characterLimit = 1024;
            input.restoreOriginalTextOnEscape = false;
            input.resetOnDeActivation = false;
            input.caretBlinkRate = 1.1f;
            input.customCaretColor = true;
            input.caretColor = PrimaryTextColor;
            input.selectionColor = new Color(0.83f, 0.23f, 0.19f, 0.62f);
            input.fontAsset = font;
            input.onSubmit.AddListener(HandleInputSubmitted);

            inputRect.gameObject.SetActive(true);
            _inputField = input;
        }

        private static void BuildFooter(RectTransform panel, TMP_FontAsset font, Sprite controlSprite)
        {
            RectTransform clearRect = NetEaseUiUtility.CreateRect("ClearNetEaseButton", panel);
            NetEaseUiUtility.Place(clearRect, Vector2.zero, Vector2.zero, new Vector2(40f, 26f), new Vector2(210f, 44f));
            Image clearImage = NetEaseUiUtility.AddImage(clearRect, controlSprite, NeutralButtonColor, true);
            _clearButton = NetEaseUiUtility.AddButton(clearRect, clearImage,
                NetEaseUiUtility.CreateColors(Color.white, new Color(1.3f, 1f, 1f),
                    new Color(0.85f, 0.8f, 0.8f), new Color(0.6f, 0.6f, 0.6f, 0.5f)), ClearImports);
            _clearButton.navigation = new Navigation { mode = Navigation.Mode.None };
            var label = NetEaseUiUtility.CreateRect("Label", clearRect);
            NetEaseUiUtility.Stretch(label);
            _clearLabel = NetEaseUiUtility.AddText(label, "", font, 16f, ErrorTextColor, TextAlignmentOptions.Center);
            RefreshClearButton();
            RectTransform closeRect = NetEaseUiUtility.CreateRect("CloseButton", panel);
            NetEaseUiUtility.Place(closeRect, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-222f, 26f), new Vector2(124f, 44f));
            Image closeImage = NetEaseUiUtility.AddImage(closeRect, controlSprite, NeutralButtonColor, true);
            _closeButton = NetEaseUiUtility.AddButton(
                closeRect,
                closeImage,
                NetEaseUiUtility.CreateColors(
                    Color.white,
                    new Color(1.12f, 1.12f, 1.12f, 1f),
                    new Color(0.82f, 0.82f, 0.82f, 1f),
                    new Color(0.6f, 0.6f, 0.6f, 0.5f)),
                Close);
            RectTransform closeLabelRect = NetEaseUiUtility.CreateRect("Label", closeRect);
            NetEaseUiUtility.Stretch(closeLabelRect);
            _closeButtonLabel = NetEaseUiUtility.AddText(
                closeLabelRect,
                "关闭",
                font,
                17f,
                PrimaryTextColor,
                TextAlignmentOptions.Center,
                FontStyles.Bold);
            _closeButtonLabel.enableWordWrapping = false;

            RectTransform importRect = NetEaseUiUtility.CreateRect("ImportButton", panel);
            NetEaseUiUtility.Place(importRect, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-40f, 26f), new Vector2(170f, 44f));
            Image importImage = NetEaseUiUtility.AddImage(importRect, controlSprite, RedColor, true);
            _importButton = NetEaseUiUtility.AddButton(
                importRect,
                importImage,
                NetEaseUiUtility.CreateColors(
                    Color.white,
                    new Color(1.12f, 1.08f, 1.08f, 1f),
                    new Color(0.82f, 0.82f, 0.82f, 1f),
                    new Color(0.62f, 0.62f, 0.62f, 0.55f)),
                OnImportClicked);
            RectTransform importLabelRect = NetEaseUiUtility.CreateRect("Label", importRect);
            NetEaseUiUtility.Stretch(importLabelRect);
            _importButtonLabel = NetEaseUiUtility.AddText(
                importLabelRect,
                "导入歌单",
                font,
                17f,
                Color.white,
                TextAlignmentOptions.Center,
                FontStyles.Bold);
            _importButtonLabel.enableWordWrapping = false;
        }

        private static void BuildPasteButton(RectTransform panel, TMP_FontAsset font, Sprite controlSprite)
        {
            RectTransform pasteRect = NetEaseUiUtility.CreateRect("PasteButton", panel);
            NetEaseUiUtility.Place(pasteRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(708f, -158f), new Vector2(112f, 56f));
            Image pasteImage = NetEaseUiUtility.AddImage(pasteRect, controlSprite, NeutralButtonColor, true);
            _pasteButton = NetEaseUiUtility.AddButton(
                pasteRect,
                pasteImage,
                NetEaseUiUtility.CreateColors(
                    Color.white,
                    new Color(1.12f, 1.12f, 1.12f, 1f),
                    new Color(0.82f, 0.82f, 0.82f, 1f),
                    new Color(0.6f, 0.6f, 0.6f, 0.5f)),
                PasteFromClipboard);
            RectTransform labelRect = NetEaseUiUtility.CreateRect("Label", pasteRect);
            NetEaseUiUtility.Stretch(labelRect);
            TextMeshProUGUI label = NetEaseUiUtility.AddText(
                labelRect,
                "粘贴",
                font,
                17f,
                PrimaryTextColor,
                TextAlignmentOptions.Center,
                FontStyles.Bold);
            label.enableWordWrapping = false;
        }

        private static void BuildStatusText(RectTransform panel, TMP_FontAsset font)
        {
            RectTransform statusRect = NetEaseUiUtility.CreateRect("StatusText", panel);
            NetEaseUiUtility.Place(statusRect, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -230f), new Vector2(780f, 132f));
            _statusText = NetEaseUiUtility.AddText(
                statusRect,
                "粘贴歌单链接后点击“导入歌单”，或按 Enter 开始导入。",
                font,
                15f,
                StatusTextColor,
                TextAlignmentOptions.TopLeft);
            _statusText.enableWordWrapping = true;
            _statusText.lineSpacing = 5f;
        }

        private static void RefreshClearButton()
        {
            if (_clearButton == null || _clearLabel == null) return;
            int count = RemoteTrackStore.Count;
            _clearButton.interactable = !_isImporting && count > 0;
            _clearLabel.text = "清空网易云（" + count + " 首）";
            _clearLabel.color = _clearButton.interactable ? ErrorTextColor : MutedTextColor;
        }

        private static void ClearImports()
        {
            if (!_isOpen || _isImporting || RemoteTrackStore.Count == 0) return;
            _clearButton.interactable = false;
            try
            {
                int count = MusicServiceBridge.ClearImportedMusic();
                SetStatus("已清空 " + count + " 首网易云歌曲。可直接粘贴新歌单链接继续导入。", InfoTextColor);
            }
            catch (Exception ex)
            {
                NetEasePlaylistPlugin.Log.LogError("Clear imports failed: " + ex);
                SetStatus(RemoteTrackStore.Count > 0
                    ? "清空失败，原歌单已保留。请检查存档是否可写，稍后重试。"
                    : "已清空导入记录，但游戏列表未完全刷新。请重启游戏。", ErrorTextColor);
            }
            finally
            {
                RefreshClearButton();
                FocusInput();
            }
        }

        private static void OnImportClicked()
        {
            BeginImport();
        }

        private static void HandleInputSubmitted(string value)
        {
            BeginImport();
        }

        private static void PasteFromClipboard()
        {
            if (!_isOpen || _isImporting || _inputField == null)
            {
                return;
            }

            string clipboard;
            try
            {
                clipboard = GUIUtility.systemCopyBuffer ?? "";
            }
            catch (Exception)
            {
                SetStatus("无法读取剪贴板，请手动粘贴歌单链接。", WarningTextColor);
                FocusInput();
                return;
            }

            clipboard = clipboard.Replace("\r", " ").Replace("\n", " ").Trim();
            if (clipboard.Length == 0)
            {
                SetStatus("剪贴板为空，请先复制网易云歌单链接。", WarningTextColor);
                FocusInput();
                return;
            }

            if (clipboard.Length > 1024)
            {
                clipboard = clipboard.Substring(0, 1024);
            }

            _inputField.text = clipboard;
            _inputField.caretPosition = _inputField.text.Length;
            SetStatus("已粘贴剪贴板内容，点击“导入歌单”继续。", StatusTextColor);
            FocusInput();
        }

        private static void BeginImport()
        {
            if (!_isOpen || _isImporting)
            {
                return;
            }

            string input = _inputField != null && _inputField.text != null ? _inputField.text.Trim() : "";
            if (input.Length == 0)
            {
                SetStatus("请先粘贴网易云歌单链接。", WarningTextColor);
                FocusInput();
                return;
            }

            if (input.Length < 8 || input.Length > 1024)
            {
                SetStatus("链接格式不正确，请粘贴完整的网易云歌单链接。", ErrorTextColor);
                FocusInput();
                return;
            }

            CancelCurrentImport();
            CancellationTokenSource cts = new CancellationTokenSource();
            _importCts = cts;
            int session = _sessionId;
            SetImportingUi(true);
            SetStatus("正在解析歌单链接…", StatusTextColor);
            RunImportAsync(input, session, cts).Forget();
        }

        private static void SetImportingUi(bool importing)
        {
            _isImporting = importing;
            RefreshClearButton();
            if (_inputField != null)
            {
                _inputField.interactable = !importing;
            }

            if (_pasteButton != null)
            {
                _pasteButton.interactable = !importing;
            }

            if (_importButton != null)
            {
                _importButton.interactable = !importing;
            }

            if (_importButtonLabel != null)
            {
                _importButtonLabel.text = importing ? "导入中…" : "导入歌单";
            }
        }

        private static async UniTaskVoid RunImportAsync(string input, int session, CancellationTokenSource cts)
        {
            const string CookieHint = "受保护/VIP 歌曲需登录：请在 BepInEx\\config\\chill.neteaseplaylist.cfg 的 [Network] Cookie 手动填写 MUSIC_U=... 或完整 Cookie，保存后重启。Mod 不收集账号密码。";
            const string FilterHint = "当前筛选可能隐藏了新歌曲，请切换到“全部”或勾选“本地”。";
            const string ServiceHint = "歌曲数据已保存，请重新打开音乐界面或重启游戏后加载。";

            string finalMessage = "";
            Color finalColor = StatusTextColor;
            try
            {
                CancellationToken ct = cts.Token;
                int timeoutSeconds = NetEasePlaylistPlugin.RequestTimeoutSeconds;

                SetStatusForSession(session, "正在解析歌单链接…", StatusTextColor);
                PlaylistReference reference = await NetEaseLinkParser.ResolveAsync(input, timeoutSeconds, ct);
                ct.ThrowIfCancellationRequested();
                SetStatusForSession(session, "正在读取歌单信息…", StatusTextColor);
                PlaylistDetails playlist = await NetEaseApi.FetchPlaylistAsync(reference.PlaylistId, timeoutSeconds, ct);
                ct.ThrowIfCancellationRequested();

                List<PlaylistTrackInfo> tracks = new List<PlaylistTrackInfo>();
                HashSet<long> seenIds = new HashSet<long>();
                if (playlist != null && playlist.Tracks != null)
                {
                    for (int i = 0; i < playlist.Tracks.Count; i++)
                    {
                        PlaylistTrackInfo track = playlist.Tracks[i];
                        if (track != null && track.SongId > 0 && seenIds.Add(track.SongId))
                        {
                            tracks.Add(track);
                        }
                    }
                }

                if (tracks.Count == 0)
                {
                    finalMessage = "该歌单没有可导入的歌曲。";
                    finalColor = WarningTextColor;
                    return;
                }

                List<long> songIds = new List<long>(tracks.Count);
                for (int i = 0; i < tracks.Count; i++)
                {
                    songIds.Add(tracks[i].SongId);
                }

                string playlistName = playlist.Name != null ? playlist.Name.Trim() : "";
                if (playlistName.Length == 0)
                {
                    playlistName = "网易云歌单 " + reference.PlaylistId.ToString(CultureInfo.InvariantCulture);
                }

                string playlistIdText = (playlist.PlaylistId > 0 ? playlist.PlaylistId : reference.PlaylistId)
                    .ToString(CultureInfo.InvariantCulture);

                SetStatusForSession(session, "正在获取播放地址 0/" + tracks.Count.ToString(CultureInfo.InvariantCulture) + "…", StatusTextColor);
                Dictionary<long, PlayUrlInfo> urls = await NetEaseApi.FetchPlayUrlsAsync(
                    songIds,
                    timeoutSeconds,
                    (done, total) =>
                    {
                        SetStatusForSession(
                            session,
                            "正在获取播放地址 " + done.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture) + "…",
                            StatusTextColor);
                    },
                    ct);
                ct.ThrowIfCancellationRequested();

                Dictionary<long, RemoteTrackRecord> oldById = new Dictionary<long, RemoteTrackRecord>();
                List<RemoteTrackRecord> oldSnapshot = RemoteTrackStore.Snapshot();
                for (int i = 0; i < oldSnapshot.Count; i++)
                {
                    RemoteTrackRecord oldRecord = oldSnapshot[i];
                    if (oldRecord != null && oldRecord.SongId > 0)
                    {
                        oldById[oldRecord.SongId] = oldRecord;
                    }
                }

                int fullCount = 0;
                int trialCount = 0;
                int skippedTrialCount = 0;
                int unavailableCount = 0;
                int addedCount = 0;
                int updatedCount = 0;
                List<RemoteTrackRecord> records = new List<RemoteTrackRecord>();

                for (int i = 0; i < tracks.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    PlaylistTrackInfo track = tracks[i];
                    PlayUrlInfo info;
                    if (urls == null
                        || !urls.TryGetValue(track.SongId, out info)
                        || info == null
                        || info.Code != 200
                        || string.IsNullOrEmpty(info.Url))
                    {
                        unavailableCount++;
                        continue;
                    }

                    if (info.IsTrial && !NetEasePlaylistPlugin.IncludeTrial)
                    {
                        skippedTrialCount++;
                        continue;
                    }

                    RemoteTrackRecord record = new RemoteTrackRecord
                    {
                        SongId = track.SongId,
                        Uuid = RemoteTracks.BuildUuid(track.SongId),
                        Title = string.IsNullOrWhiteSpace(track.Title)
                            ? "网易云歌曲 " + track.SongId.ToString(CultureInfo.InvariantCulture)
                            : track.Title.Trim(),
                        Artist = track.Artist != null ? track.Artist.Trim() : "",
                        PlaylistId = playlistIdText,
                        PlaylistName = playlistName,
                        IsTrial = info.IsTrial
                    };

                    if (info.IsTrial)
                    {
                        trialCount++;
                    }
                    else
                    {
                        fullCount++;
                    }

                    RemoteTrackRecord oldRecord;
                    if (oldById.TryGetValue(track.SongId, out oldRecord) && oldRecord != null)
                    {
                        if (oldRecord.IsTrial != record.IsTrial)
                        {
                            RemoteAudioService.InvalidateCachedClip(track.SongId);
                        }

                        updatedCount++;
                    }
                    else
                    {
                        addedCount++;
                    }

                    RemoteAudioService.InvalidateUrl(track.SongId);
                    RemoteAudioService.CacheUrl(track.SongId, info);
                    RemoteTrackStore.Upsert(record);
                    records.Add(record);
                }

                RemoteTrackStore.Save();

                MusicService service = MusicServiceBridge.CurrentService;
                ImportApplyResult apply = service != null
                    ? MusicServiceBridge.ImportRemoteRecords(records)
                    : null;

                StringBuilder builder = new StringBuilder();
                builder.Append("已导入：完整 ");
                builder.Append(fullCount.ToString(CultureInfo.InvariantCulture));
                builder.Append(" 首、试听 ");
                builder.Append(trialCount.ToString(CultureInfo.InvariantCulture));
                builder.Append(" 首；跳过试听 ");
                builder.Append(skippedTrialCount.ToString(CultureInfo.InvariantCulture));
                builder.Append(" 首、不可用 ");
                builder.Append(unavailableCount.ToString(CultureInfo.InvariantCulture));
                builder.Append(" 首；新增 ");
                builder.Append(addedCount.ToString(CultureInfo.InvariantCulture));
                builder.Append(" 首、更新 ");
                builder.Append(updatedCount.ToString(CultureInfo.InvariantCulture));
                builder.Append(" 首。");

                bool needCookieHint = !NetEasePlaylistPlugin.HasCookie
                    && (trialCount > 0 || unavailableCount > 0 || fullCount == 0);
                if (needCookieHint)
                {
                    builder.Append('\n');
                    builder.Append(CookieHint);
                }

                if (service == null || apply == null)
                {
                    builder.Append('\n');
                    builder.Append(ServiceHint);
                }
                else if (apply.Added > 0 && apply.VisibleAdded == 0)
                {
                    builder.Append('\n');
                    builder.Append(FilterHint);
                }

                finalMessage = builder.ToString();
                if (fullCount == 0 && trialCount == 0)
                {
                    finalColor = ErrorTextColor;
                }
                else if (needCookieHint || (apply != null && apply.Added > 0 && apply.VisibleAdded == 0) || service == null)
                {
                    finalColor = WarningTextColor;
                }
                else
                {
                    finalColor = StatusTextColor;
                }
            }
            catch (OperationCanceledException)
            {
                finalMessage = "已取消导入。";
                finalColor = StatusTextColor;
            }
            catch (NetEaseApiException ex)
            {
                if (NetEasePlaylistPlugin.Log != null)
                {
                    NetEasePlaylistPlugin.Log.LogWarning("NetEase playlist import failed: " + ex.GetType().Name);
                }

                finalMessage = string.IsNullOrEmpty(ex.Message) ? "导入失败，请稍后重试。" : ex.Message;
                finalColor = ErrorTextColor;
            }
            catch (Exception ex)
            {
                if (NetEasePlaylistPlugin.Log != null)
                {
                    NetEasePlaylistPlugin.Log.LogWarning("NetEase playlist import failed: " + ex.GetType().Name);
                }

                finalMessage = "导入失败，请检查链接与网络后重试。";
                finalColor = ErrorTextColor;
            }
            finally
            {
                if (ReferenceEquals(_importCts, cts))
                {
                    _importCts = null;
                }

                try
                {
                    cts.Dispose();
                }
                catch (Exception)
                {
                }

                if (session == _sessionId && _isOpen)
                {
                    SetImportingUi(false);
                    if (!string.IsNullOrEmpty(finalMessage))
                    {
                        SetStatus(finalMessage, finalColor);
                    }
                }
            }
        }

        private static void SetStatusForSession(int session, string message, Color color)
        {
            if (session != _sessionId || !_isOpen)
            {
                return;
            }

            SetStatus(message, color);
        }

        private static void SetStatus(string message, Color color)
        {
            if (_statusText == null)
            {
                return;
            }

            _statusText.color = color;
            _statusText.text = message ?? "";
        }
    }
}

