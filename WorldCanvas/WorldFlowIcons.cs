using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace PiDev.WorldFlow
{
    public enum ContentType
    {
        Icon,
        Text,
        IconAndText
    }

    public enum IconTheme
    {
        Skin,
        Light,
        Dark,
        Color
    }

    public static class WorldFlowIcons
    {
        private const string Root = "Packages/com.pidev.worldflow/Editor/UI/Icons/";
        private const string RasterizedSvgRoot = "Packages/com.pidev.worldflow/Editor/UI/SVGs/";

        private static readonly Dictionary<string, Texture> TextureCache = new Dictionary<string, Texture>();

        public static GUIContent Get(string iconName, string label, string tooltip, ContentType contentType)
        {
            if (contentType == ContentType.Text)
                return new GUIContent(label, null, tooltip);

            Texture icon = GetIcon(iconName);
            if (contentType == ContentType.Icon)
                return icon != null ? new GUIContent(icon, tooltip) : new GUIContent(label, null, tooltip);

            if (icon == null) return new GUIContent(label, null, tooltip);
            return new GUIContent(label, icon, tooltip);
        }

        public static GUIContent GetRasterizedSvg(string iconName, string label, string tooltip,
            ContentType contentType, int? size = null, IconTheme theme = IconTheme.Skin)
        {
            if (contentType == ContentType.Text)
                return new GUIContent(label, null, tooltip);

            Texture icon = GetRasterizedSvgIcon(iconName, size, theme);
            if (contentType == ContentType.Icon)
                return icon != null ? new GUIContent(icon, tooltip) : new GUIContent(label, null, tooltip);

            if (icon == null) return new GUIContent(label, null, tooltip);
            return new GUIContent(label, icon, tooltip);
        }

        private static Texture GetIcon(string iconName)
        {
            if (string.IsNullOrEmpty(iconName)) return null;
            string assetPath = Root + iconName + ".png";
            return LoadTexture(assetPath, assetPath);
        }

        private static Texture GetRasterizedSvgIcon(string iconName, int? size, IconTheme theme)
        {
            if (string.IsNullOrEmpty(iconName) || (size.HasValue && size.Value <= 0)) return null;

#if UNITY_EDITOR
            if (theme == IconTheme.Skin)
                theme = EditorGUIUtility.isProSkin ? IconTheme.Light : IconTheme.Dark;
#else
            if (theme == IconTheme.Skin) theme = IconTheme.Color;
#endif

            string suffix = theme == IconTheme.Light ? "-light" : theme == IconTheme.Dark ? "-dark" : string.Empty;
            string sizePart = size.HasValue ? "-" + size.Value : string.Empty;
            string assetPath = RasterizedSvgRoot + iconName + sizePart + suffix + ".png";
            Texture texture = LoadTexture(assetPath, assetPath);
            if (texture != null || theme == IconTheme.Color) return texture;

            string colorAssetPath = RasterizedSvgRoot + iconName + sizePart + ".png";
            return LoadTexture(colorAssetPath, colorAssetPath);
        }

        private static Texture LoadTexture(string cacheKey, string assetPath)
        {
            if (TextureCache.TryGetValue(cacheKey, out Texture cachedTexture))
            {
                if (cachedTexture != null) return cachedTexture;
                TextureCache.Remove(cacheKey);
            }

            Texture texture = null;
#if UNITY_EDITOR
            texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
#endif
            if (texture != null) TextureCache[cacheKey] = texture;
            return texture;
        }
    }
}
