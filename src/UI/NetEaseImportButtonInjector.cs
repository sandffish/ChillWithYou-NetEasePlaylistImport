using System;
using System.Collections.Generic;
using System.Reflection;
using Bulbul;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NetEasePlaylistImport
{
    internal static class NetEaseImportButtonInjector
    {
        private const string ButtonName = "NetEaseCloudImportButton";
        private const float ButtonSize = 30f;
        private const float IconSize = 26f;
        private const float FileButtonX = -92f;
        private const float FolderButtonX = -58f;
        private const float NetEaseButtonX = -24f;

        private static readonly FieldInfo FileImportButtonField = typeof(MusicPlayListTabUI).GetField(
            "_fileImportButton",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo FolderImportButtonField = typeof(MusicPlayListTabUI).GetField(
            "_folderImportButton",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly List<LayoutBackup> LayoutBackups = new List<LayoutBackup>();
        private static readonly List<UnityEngine.Object> OwnedResources = new List<UnityEngine.Object>();
        private static GameObject _buttonObject;
        private static Transform _hostContainer;
        private static string _lastFailureSignature;

        private sealed class LayoutBackup
        {
            public RectTransform Rect;
            public Vector2 AnchorMin;
            public Vector2 AnchorMax;
            public Vector2 Pivot;
            public Vector2 AnchoredPosition;
            public Vector2 SizeDelta;
        }

        private sealed class ImportButtonGroup
        {
            public Transform Container;
            public readonly List<RectTransform> Buttons = new List<RectTransform>();
        }

        public static bool EnsureInjected(bool logFailure = false)
        {
            try
            {
                bool hasExistingInjection = _buttonObject != null
                    && _hostContainer != null
                    && _buttonObject.transform.parent == _hostContainer;
                if (hasExistingInjection && _hostContainer.gameObject.activeInHierarchy)
                {
                    if (_buttonObject.transform.GetSiblingIndex() != _hostContainer.childCount - 1)
                    {
                        _buttonObject.transform.SetAsLastSibling();
                    }

                    return true;
                }

                RectTransform fileButton;
                RectTransform folderButton;
                Transform container;
                string diagnostic;
                if (!ResolveImportButtons(out fileButton, out folderButton, out container, out diagnostic) || container == null)
                {
                    if (hasExistingInjection)
                    {
                        return true;
                    }

                    if (logFailure)
                    {
                        ReportUnavailable(diagnostic);
                    }

                    return false;
                }

                if (hasExistingInjection && container == _hostContainer)
                {
                    return true;
                }

                if (_buttonObject != null
                    || _hostContainer != null
                    || LayoutBackups.Count > 0
                    || OwnedResources.Count > 0)
                {
                    Cleanup();
                }

                Transform stale = container.Find(ButtonName);
                if (stale != null)
                {
                    stale.gameObject.SetActive(false);
                    stale.SetParent(null, false);
                    UnityEngine.Object.Destroy(stale.gameObject);
                }

                BackupButtonLayout(fileButton);
                BackupButtonLayout(folderButton);
                ApplyOriginalButtonLayouts(fileButton, folderButton);
                CreateButton(container);
                _hostContainer = container;
                _lastFailureSignature = null;

                if (NetEasePlaylistPlugin.Log != null)
                {
                    NetEasePlaylistPlugin.Log.LogInfo(
                        "[UI] NetEase Cloud import button injected into '" + GetHierarchyPath(container)
                        + "' (file=" + DescribeRect(fileButton)
                        + ", folder=" + DescribeRect(folderButton)
                        + ", hostActive=" + container.gameObject.activeInHierarchy
                        + ", " + diagnostic + ").");
                }

                return true;
            }
            catch (Exception ex)
            {
                if (NetEasePlaylistPlugin.Log != null)
                {
                    NetEasePlaylistPlugin.Log.LogWarning(
                        "[UI] Failed to inject NetEase Cloud import button: " + ex.GetType().Name + ": " + ex.Message);
                }

                return false;
            }
        }

        public static void Cleanup()
        {
            if (_buttonObject != null)
            {
                Button button = _buttonObject.GetComponent<Button>();
                if (button != null)
                {
                    button.onClick.RemoveListener(NetEaseImportModal.Open);
                }

                _buttonObject.SetActive(false);
                UnityEngine.Object.Destroy(_buttonObject);
            }

            _buttonObject = null;
            _hostContainer = null;
            _lastFailureSignature = null;

            for (int i = 0; i < LayoutBackups.Count; i++)
            {
                LayoutBackup backup = LayoutBackups[i];
                RectTransform rect = backup != null ? backup.Rect : null;
                if (rect == null)
                {
                    continue;
                }

                rect.anchorMin = backup.AnchorMin;
                rect.anchorMax = backup.AnchorMax;
                rect.pivot = backup.Pivot;
                rect.anchoredPosition = backup.AnchoredPosition;
                rect.sizeDelta = backup.SizeDelta;
            }

            LayoutBackups.Clear();
            NetEaseUiUtility.DestroyOwned(OwnedResources);
        }

        private static bool ResolveImportButtons(
            out RectTransform fileButton,
            out RectTransform folderButton,
            out Transform container,
            out string diagnostic)
        {
            fileButton = null;
            folderButton = null;
            container = null;

            MusicPlayListTabUI[] tabs = FindAllSceneComponents<MusicPlayListTabUI>();
            MusicImportButton[] importButtons = FindAllSceneComponents<MusicImportButton>();
            int validTabCount = 0;
            int activeTabCount = 0;
            int validButtonCount = 0;
            int activeButtonCount = 0;
            List<ImportButtonGroup> groups = new List<ImportButtonGroup>();

            for (int i = 0; i < tabs.Length; i++)
            {
                MusicPlayListTabUI tab = tabs[i];
                if (!IsUsableSceneComponent(tab))
                {
                    continue;
                }

                validTabCount++;
                if (tab.gameObject.activeInHierarchy)
                {
                    activeTabCount++;
                }
            }

            for (int i = 0; i < importButtons.Length; i++)
            {
                MusicImportButton importButton = importButtons[i];
                if (!IsUsableSceneComponent(importButton))
                {
                    continue;
                }

                validButtonCount++;
                if (importButton.gameObject.activeInHierarchy)
                {
                    activeButtonCount++;
                }

                RectTransform rect = importButton.transform as RectTransform;
                Transform parent = rect != null ? rect.parent : null;
                if (rect == null || parent == null || parent.gameObject == null)
                {
                    continue;
                }

                ImportButtonGroup group = FindGroup(groups, parent);
                if (group == null)
                {
                    group = new ImportButtonGroup { Container = parent };
                    groups.Add(group);
                }

                if (!group.Buttons.Contains(rect))
                {
                    group.Buttons.Add(rect);
                }
            }

            RectTransform activeFileButton;
            RectTransform activeFolderButton;
            Transform activeContainer;
            if (TryResolveFromActiveTabs(tabs, out activeFileButton, out activeFolderButton, out activeContainer))
            {
                fileButton = activeFileButton;
                folderButton = activeFolderButton;
                container = activeContainer;
                diagnostic = string.Format(
                    "tabs={0}/active{1}, importButtons={2}/active{3}, activeTabContainer=True",
                    validTabCount,
                    activeTabCount,
                    validButtonCount,
                    activeButtonCount);
                return true;
            }

            ImportButtonGroup bestGroup = null;
            int bestScore = int.MinValue;
            for (int i = 0; i < groups.Count; i++)
            {
                int score = ScoreGroup(groups[i]);
                if (bestGroup == null || score > bestScore)
                {
                    bestGroup = groups[i];
                    bestScore = score;
                }
            }

            if (bestGroup != null)
            {
                container = bestGroup.Container;
                IdentifyButtons(bestGroup, tabs, out fileButton, out folderButton);
            }

            if (container == null)
            {
                ResolveFromTabFields(tabs, out fileButton, out folderButton, out container);
            }

            if (container == null)
            {
                TryResolveByName(true, out fileButton, out folderButton, out container);
            }

            if (container == null)
            {
                TryResolveByName(false, out fileButton, out folderButton, out container);
            }

            int activeGroupCount = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].Container != null && groups[i].Container.gameObject.activeInHierarchy)
                {
                    activeGroupCount++;
                }
            }

            diagnostic = string.Format(
                "tabs={0}/active{1}, importButtons={2}/active{3}, groups={4}/active{5}",
                validTabCount,
                activeTabCount,
                validButtonCount,
                activeButtonCount,
                groups.Count,
                activeGroupCount);
            return container != null;
        }

        private static T[] FindAllSceneComponents<T>() where T : Component
        {
            List<T> result = new List<T>();
            T[] resourceObjects = Resources.FindObjectsOfTypeAll<T>();
            for (int i = 0; i < resourceObjects.Length; i++)
            {
                T component = resourceObjects[i];
                if (IsUsableSceneComponent(component) && !result.Contains(component))
                {
                    result.Add(component);
                }
            }

            T[] sceneObjects = UnityEngine.Object.FindObjectsOfType<T>(true);
            for (int i = 0; i < sceneObjects.Length; i++)
            {
                T component = sceneObjects[i];
                if (IsUsableSceneComponent(component) && !result.Contains(component))
                {
                    result.Add(component);
                }
            }

            return result.ToArray();
        }

        private static void TryResolveByName(
            bool requireActive,
            out RectTransform fileButton,
            out RectTransform folderButton,
            out Transform container)
        {
            fileButton = null;
            folderButton = null;
            container = null;

            Transform[] transforms = Resources.FindObjectsOfTypeAll<Transform>();
            for (int pass = 0; pass < 2 && container == null; pass++)
            {
                Transform[] current = transforms;
                if (pass == 1)
                {
                    current = UnityEngine.Object.FindObjectsOfType<Transform>(true);
                }

                for (int i = 0; i < current.Length; i++)
                {
                    Transform candidate = current[i];
                    if (candidate == null
                        || candidate.gameObject == null
                        || !candidate.gameObject.scene.IsValid()
                        || candidate.name != "LocalMusicImport"
                        || (requireActive && !candidate.gameObject.activeInHierarchy))
                    {
                        continue;
                    }

                    container = candidate;
                    fileButton = FindNamedDescendant(candidate, "FileImportButton");
                    folderButton = FindNamedDescendant(candidate, "FolderImportButton");
                    return;
                }

                if (pass == 1)
                {
                    transforms = new Transform[0];
                }
            }
        }

        private static RectTransform FindNamedDescendant(Transform root, string name)
        {
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child == null)
                {
                    continue;
                }

                if (child.name == name)
                {
                    return child as RectTransform;
                }

                RectTransform nested = FindNamedDescendant(child, name);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static bool TryResolveFromActiveTabs(
            MusicPlayListTabUI[] tabs,
            out RectTransform fileButton,
            out RectTransform folderButton,
            out Transform container)
        {
            fileButton = null;
            folderButton = null;
            container = null;

            for (int i = 0; i < tabs.Length; i++)
            {
                MusicPlayListTabUI tab = tabs[i];
                if (!IsUsableSceneComponent(tab) || !tab.gameObject.activeInHierarchy)
                {
                    continue;
                }

                RectTransform fileRect = GetButtonRect(tab, FileImportButtonField);
                RectTransform folderRect = GetButtonRect(tab, FolderImportButtonField);
                Transform candidate = fileRect != null && fileRect.parent != null
                    ? fileRect.parent
                    : (folderRect != null ? folderRect.parent : null);
                if (candidate == null || !candidate.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (fileRect != null && fileRect.parent != candidate)
                {
                    fileRect = null;
                }

                if (folderRect != null && folderRect.parent != candidate)
                {
                    folderRect = null;
                }

                if (fileRect == null && folderRect == null)
                {
                    continue;
                }

                fileButton = fileRect;
                folderButton = folderRect;
                container = candidate;
                return true;
            }

            return false;
        }

        private static void ResolveFromTabFields(
            MusicPlayListTabUI[] tabs,
            out RectTransform fileButton,
            out RectTransform folderButton,
            out Transform container)
        {
            fileButton = null;
            folderButton = null;
            container = null;

            for (int pass = 0; pass < 2; pass++)
            {
                bool requireActive = pass == 0;
                for (int i = 0; i < tabs.Length; i++)
                {
                    MusicPlayListTabUI tab = tabs[i];
                    if (!IsUsableSceneComponent(tab))
                    {
                        continue;
                    }

                    if (requireActive && !tab.gameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    RectTransform fileRect = GetButtonRect(tab, FileImportButtonField);
                    RectTransform folderRect = GetButtonRect(tab, FolderImportButtonField);
                    Transform candidate = fileRect != null && fileRect.parent != null
                        ? fileRect.parent
                        : (folderRect != null ? folderRect.parent : null);
                    if (candidate == null || (requireActive && !candidate.gameObject.activeInHierarchy))
                    {
                        continue;
                    }

                    if (fileRect != null && fileRect.parent != candidate)
                    {
                        fileRect = null;
                    }

                    if (folderRect != null && folderRect.parent != candidate)
                    {
                        folderRect = null;
                    }

                    if (fileRect == null && folderRect == null)
                    {
                        continue;
                    }

                    container = candidate;
                    fileButton = fileRect;
                    folderButton = folderRect;
                    return;
                }
            }
        }

        private static void IdentifyButtons(
            ImportButtonGroup group,
            MusicPlayListTabUI[] tabs,
            out RectTransform fileButton,
            out RectTransform folderButton)
        {
            fileButton = null;
            folderButton = null;

            for (int i = 0; i < group.Buttons.Count; i++)
            {
                RectTransform rect = group.Buttons[i];
                string buttonName = rect.name;
                if (fileButton == null && buttonName.IndexOf("File", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    fileButton = rect;
                }
                else if (folderButton == null && buttonName.IndexOf("Folder", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    folderButton = rect;
                }
            }

            if (fileButton == null || folderButton == null)
            {
                for (int i = 0; i < tabs.Length && (fileButton == null || folderButton == null); i++)
                {
                    MusicPlayListTabUI tab = tabs[i];
                    if (!IsUsableSceneComponent(tab))
                    {
                        continue;
                    }

                    if (fileButton == null)
                    {
                        RectTransform fileRect = GetButtonRect(tab, FileImportButtonField);
                        if (fileRect != null && fileRect.parent == group.Container)
                        {
                            fileButton = fileRect;
                        }
                    }

                    if (folderButton == null)
                    {
                        RectTransform folderRect = GetButtonRect(tab, FolderImportButtonField);
                        if (folderRect != null && folderRect.parent == group.Container)
                        {
                            folderButton = folderRect;
                        }
                    }
                }
            }

            List<RectTransform> remaining = new List<RectTransform>();
            for (int i = 0; i < group.Buttons.Count; i++)
            {
                RectTransform rect = group.Buttons[i];
                if (rect != fileButton && rect != folderButton)
                {
                    remaining.Add(rect);
                }
            }

            if (remaining.Count == 0)
            {
                return;
            }

            if (fileButton == null && folderButton == null)
            {
                RectTransform left = remaining[0];
                RectTransform right = remaining[0];
                for (int i = 1; i < remaining.Count; i++)
                {
                    if (remaining[i].anchoredPosition.x < left.anchoredPosition.x)
                    {
                        left = remaining[i];
                    }

                    if (remaining[i].anchoredPosition.x > right.anchoredPosition.x)
                    {
                        right = remaining[i];
                    }
                }

                fileButton = left;
                if (remaining.Count > 1 && right != left)
                {
                    folderButton = right;
                }
            }
            else if (fileButton == null)
            {
                fileButton = remaining[0];
            }
            else if (folderButton == null)
            {
                folderButton = remaining[0];
            }
        }

        private static int ScoreGroup(ImportButtonGroup group)
        {
            int score = group.Buttons.Count * 10;
            bool hasFile = false;
            bool hasFolder = false;

            for (int i = 0; i < group.Buttons.Count; i++)
            {
                string buttonName = group.Buttons[i].name;
                if (buttonName.IndexOf("File", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hasFile = true;
                }

                if (buttonName.IndexOf("Folder", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hasFolder = true;
                }
            }

            if (hasFile)
            {
                score += 100;
            }

            if (hasFolder)
            {
                score += 100;
            }

            if (hasFile && hasFolder)
            {
                score += 200;
            }

            if (group.Container.name.IndexOf("LocalMusicImport", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 60;
            }

            if (group.Container.parent != null && group.Container.parent.name == "Contents")
            {
                score += 30;
            }

            if (group.Container.gameObject.activeInHierarchy)
            {
                score += 10000;
            }

            return score;
        }

        private static ImportButtonGroup FindGroup(List<ImportButtonGroup> groups, Transform container)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].Container == container)
                {
                    return groups[i];
                }
            }

            return null;
        }

        private static bool IsUsableSceneComponent(Component component)
        {
            return component != null
                && component.gameObject != null
                && component.gameObject.scene.IsValid();
        }

        private static void ReportUnavailable(string diagnostic)
        {
            if (diagnostic == _lastFailureSignature)
            {
                return;
            }

            _lastFailureSignature = diagnostic;
            if (NetEasePlaylistPlugin.Log != null)
            {
                NetEasePlaylistPlugin.Log.LogInfo(
                    "[UI] Waiting for playlist import controls (" + diagnostic + ").");
            }
        }

        private static RectTransform GetButtonRect(MusicPlayListTabUI host, FieldInfo field)
        {
            if (host == null || field == null)
            {
                return null;
            }

            MusicImportButton button = field.GetValue(host) as MusicImportButton;
            return button != null ? button.transform as RectTransform : null;
        }

        private static string DescribeRect(RectTransform rect)
        {
            return rect != null ? rect.name : "missing";
        }

        private static string GetHierarchyPath(Transform transform)
        {
            List<string> parts = new List<string>();
            Transform current = transform;
            while (current != null)
            {
                parts.Add(current.name);
                current = current.parent;
            }

            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        private static void BackupButtonLayout(RectTransform buttonRect)
        {
            if (buttonRect == null)
            {
                return;
            }

            BackupRect(buttonRect);
            BackupNamedIcons(buttonRect);
        }

        private static void BackupNamedIcons(Transform parent)
        {
            if (parent == null)
            {
                return;
            }

            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child == null)
                {
                    continue;
                }

                if (child.name == "IconImage" || child.name == "IconActiveImage")
                {
                    BackupRect(child as RectTransform);
                }

                BackupNamedIcons(child);
            }
        }

        private static void BackupRect(RectTransform rect)
        {
            if (rect == null)
            {
                return;
            }

            for (int i = 0; i < LayoutBackups.Count; i++)
            {
                if (LayoutBackups[i].Rect == rect)
                {
                    return;
                }
            }

            LayoutBackups.Add(new LayoutBackup
            {
                Rect = rect,
                AnchorMin = rect.anchorMin,
                AnchorMax = rect.anchorMax,
                Pivot = rect.pivot,
                AnchoredPosition = rect.anchoredPosition,
                SizeDelta = rect.sizeDelta
            });
        }

        private static void ApplyOriginalButtonLayouts(RectTransform fileButton, RectTransform folderButton)
        {
            if (fileButton != null && folderButton != null)
            {
                ApplySmallButtonLayout(fileButton, new Vector2(FileButtonX, 0f));
                ApplySmallIconLayouts(fileButton);
                ApplySmallButtonLayout(folderButton, new Vector2(FolderButtonX, 0f));
                ApplySmallIconLayouts(folderButton);
                return;
            }

            if (fileButton != null)
            {
                ApplySmallButtonLayout(fileButton, new Vector2(FolderButtonX, 0f));
                ApplySmallIconLayouts(fileButton);
            }

            if (folderButton != null)
            {
                ApplySmallButtonLayout(folderButton, new Vector2(FolderButtonX, 0f));
                ApplySmallIconLayouts(folderButton);
            }
        }

        private static void ApplySmallButtonLayout(RectTransform buttonRect, Vector2 position)
        {
            buttonRect.anchorMin = new Vector2(1f, 0.5f);
            buttonRect.anchorMax = new Vector2(1f, 0.5f);
            buttonRect.pivot = new Vector2(0.5f, 0.5f);
            buttonRect.anchoredPosition = position;
            buttonRect.sizeDelta = new Vector2(ButtonSize, ButtonSize);
        }

        private static void ApplySmallIconLayouts(Transform parent)
        {
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child == null)
                {
                    continue;
                }

                if (child.name == "IconImage" || child.name == "IconActiveImage")
                {
                    RectTransform rect = child as RectTransform;
                    if (rect != null && rect.anchorMin == rect.anchorMax)
                    {
                        rect.pivot = new Vector2(0.5f, 0.5f);
                        rect.anchoredPosition = Vector2.zero;
                        rect.sizeDelta = new Vector2(IconSize, IconSize);
                    }
                }

                ApplySmallIconLayouts(child);
            }
        }

        private static void CreateButton(Transform container)
        {
            RectTransform root = NetEaseUiUtility.CreateRect(ButtonName, container);
            NetEaseUiUtility.Place(
                root,
                new Vector2(1f, 0.5f),
                new Vector2(0.5f, 0.5f),
                new Vector2(NetEaseButtonX, 0f),
                new Vector2(ButtonSize, ButtonSize));
            root.SetAsLastSibling();

            Sprite circle = NetEaseUiUtility.CreateCircleSprite(64, OwnedResources);
            Image background = NetEaseUiUtility.AddImage(
                root,
                circle,
                new Color32(0xD3, 0x3A, 0x31, 0xFF),
                true);
            Button button = NetEaseUiUtility.AddButton(
                root,
                background,
                NetEaseUiUtility.CreateColors(
                    Color.white,
                    new Color(1f, 0.91f, 0.90f, 1f),
                    new Color(0.82f, 0.82f, 0.82f, 1f),
                    new Color(0.6f, 0.6f, 0.6f, 0.5f)),
                NetEaseImportModal.Open);
            button.interactable = true;

            RectTransform glyphRect = NetEaseUiUtility.CreateRect("CloudGlyph", root);
            NetEaseUiUtility.Stretch(glyphRect);
            TextMeshProUGUI glyph = NetEaseUiUtility.AddText(
                glyphRect,
                "云",
                NetEaseUiUtility.ResolveFont(),
                16f,
                Color.white,
                TextAlignmentOptions.Center,
                FontStyles.Bold);
            glyph.enableWordWrapping = false;

            _buttonObject = root.gameObject;
        }
    }
}
