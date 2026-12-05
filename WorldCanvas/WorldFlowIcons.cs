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

    public static class WorldFlowIcons
    {
        private const string Root = "Packages/com.pidev.worldflow/Editor/UI/Icons/";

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

        private static Texture GetIcon(string iconName)
        {
            if (string.IsNullOrEmpty(iconName)) return null;
            if (TextureCache.TryGetValue(iconName, out Texture cachedTexture))
            {
                if (cachedTexture != null) return cachedTexture;
                TextureCache.Remove(iconName);
            }

            Texture texture = null;
#if UNITY_EDITOR
            texture = AssetDatabase.LoadAssetAtPath<Texture2D>(Root + iconName + ".png");
#endif
            if (texture != null) TextureCache[iconName] = texture;
            return texture;
        }
    }
}
