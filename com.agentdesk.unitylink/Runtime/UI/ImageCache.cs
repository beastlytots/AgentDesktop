using System.Collections.Generic;
using UnityEngine;

namespace AgentDesk.UI
{
    /// <summary>Loads chat images into textures once and frees them when the chat is cleared.</summary>
    public class ImageCache
    {
        readonly Dictionary<string, Texture2D> _textures = new Dictionary<string, Texture2D>();

        /// <summary>The picture as a texture, or null when it can't be previewed (missing, GIF/WebP, corrupt).</summary>
        public Texture2D Get(ChatImage img)
        {
            if (!ImageStore.CanPreview(img)) return null;
            var path = ImageStore.ResolvePath(img);
            if (path == null) return null;
            if (_textures.TryGetValue(path, out var cached) && cached != null) return cached;

            var bytes = ImageStore.ReadBytes(img);
            if (bytes == null) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = img.Name ?? "chat image" };
            if (!tex.LoadImage(bytes, true)) // markNonReadable: frees the CPU copy
            {
                Object.Destroy(tex);
                return null;
            }
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            if (img.Width == 0) { img.Width = tex.width; img.Height = tex.height; }
            _textures[path] = tex;
            return tex;
        }

        public void Clear()
        {
            foreach (var t in _textures.Values)
                if (t != null) Object.Destroy(t);
            _textures.Clear();
        }
    }
}
