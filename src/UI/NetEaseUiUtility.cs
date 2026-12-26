using System.Collections.Generic;
using Bulbul;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NetEasePlaylistImport
{
    internal static class NetEaseUiUtility
    {
        public const int UiLayer = 5;

        public static TMP_FontAsset ResolveFont()
        {
            FontSupplier[] suppliers = Resources.FindObjectsOfTypeAll<FontSupplier>();
            for (int i = 0; i < suppliers.Length; i++)
            {
                FontSupplier supplier = suppliers[i];
                if (supplier == null || supplier.gameObject == null || !supplier.gameObject.scene.IsValid())
                {
                    continue;
                }

                TMP_FontAsset font = supplier.GetFontAsset(GameLanguageType.ChineseSimplified);
                if (font != null)
                {
                    return font;
                }
            }

            return TMP_Settings.defaultFontAsset;
        }

        public static RectTransform CreateRect(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.layer = UiLayer;
            RectTransform rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        public static void Stretch(RectTransform rect, float left = 0f, float bottom = 0f, float right = 0f, float top = 0f)
        {
            if (rect == null)
            {
                return;
            }

            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        public static void Place(RectTransform rect, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size)
        {
            if (rect == null)
            {
                return;
            }

            rect.anchorMin = anchor;
            rect.anchorMax = anchor;
            rect.pivot = pivot;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        public static Image AddImage(RectTransform rect, Sprite sprite, Color color, bool raycastTarget)
        {
            Image image = rect.gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.color = color;
            image.raycastTarget = raycastTarget;
            if (sprite != null && sprite.border.sqrMagnitude > 0f)
            {
                image.type = Image.Type.Sliced;
            }

            return image;
        }

        public static TextMeshProUGUI AddText(
            RectTransform rect,
            string text,
            TMP_FontAsset font,
            float fontSize,
            Color color,
            TextAlignmentOptions alignment,
            FontStyles style = FontStyles.Normal)
        {
            TextMeshProUGUI label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            label.font = font;
            label.fontSize = fontSize;
            label.fontStyle = style;
            label.color = color;
            label.alignment = alignment;
            label.text = text ?? "";
            label.richText = false;
            label.raycastTarget = false;
            label.enableWordWrapping = true;
            label.overflowMode = TextOverflowModes.Overflow;
            return label;
        }

        public static Button AddButton(
            RectTransform rect,
            Image targetImage,
            ColorBlock colors,
            UnityEngine.Events.UnityAction onClick)
        {
            Button button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = targetImage;
            button.transition = Selectable.Transition.ColorTint;
            button.colors = colors;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            if (onClick != null)
            {
                button.onClick.AddListener(onClick);
            }

            return button;
        }

        public static ColorBlock CreateColors(Color normal, Color highlighted, Color pressed, Color disabled)
        {
            ColorBlock colors = ColorBlock.defaultColorBlock;
            colors.normalColor = normal;
            colors.highlightedColor = highlighted;
            colors.pressedColor = pressed;
            colors.selectedColor = normal;
            colors.disabledColor = disabled;
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.08f;
            return colors;
        }

        public static Sprite CreateRoundedSprite(int size, float radius, int border, List<UnityEngine.Object> owned)
        {
            Texture2D texture = CreateShapeTexture(size, radius);
            Sprite sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(border, border, border, border));
            sprite.name = "NetEaseRoundedSprite";
            if (owned != null)
            {
                owned.Add(texture);
                owned.Add(sprite);
            }

            return sprite;
        }

        public static Sprite CreateCircleSprite(int size, List<UnityEngine.Object> owned)
        {
            Texture2D texture = CreateShapeTexture(size, size * 0.5f);
            Sprite sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect);
            sprite.name = "NetEaseCircleSprite";
            if (owned != null)
            {
                owned.Add(texture);
                owned.Add(sprite);
            }

            return sprite;
        }

        public static void DestroyOwned(List<UnityEngine.Object> owned)
        {
            if (owned == null)
            {
                return;
            }

            for (int i = owned.Count - 1; i >= 0; i--)
            {
                UnityEngine.Object item = owned[i];
                if (item != null)
                {
                    UnityEngine.Object.Destroy(item);
                }
            }

            owned.Clear();
        }

        private static Texture2D CreateShapeTexture(int size, float radius)
        {
            int safeSize = Mathf.Clamp(size, 8, 128);
            float half = safeSize * 0.5f;
            float clampedRadius = Mathf.Clamp(radius, 0f, half);
            Color32[] pixels = new Color32[safeSize * safeSize];
            for (int y = 0; y < safeSize; y++)
            {
                for (int x = 0; x < safeSize; x++)
                {
                    float px = x + 0.5f - half;
                    float py = y + 0.5f - half;
                    float distance = RoundedBoxDistance(px, py, half, half, clampedRadius);
                    float alpha = Mathf.Clamp01(0.5f - distance);
                    pixels[y * safeSize + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            Texture2D texture = new Texture2D(safeSize, safeSize, TextureFormat.RGBA32, false);
            texture.name = "NetEaseUiShape";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        private static float RoundedBoxDistance(float px, float py, float halfWidth, float halfHeight, float radius)
        {
            float qx = Mathf.Abs(px) - (halfWidth - radius);
            float qy = Mathf.Abs(py) - (halfHeight - radius);
            float outsideX = Mathf.Max(qx, 0f);
            float outsideY = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(outsideX * outsideX + outsideY * outsideY) + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
        }
    }
}
