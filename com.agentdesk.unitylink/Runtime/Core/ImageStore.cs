using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace AgentDesk
{
    /// <summary>
    /// Keeps chat images as files under &lt;DataFolder&gt;/images so conversations stay small JSON files.
    /// Images found inside the Unity project are referenced by absolute path instead of copied.
    /// </summary>
    public static class ImageStore
    {
        /// <summary>Longest side we send to a model. Bigger pictures are scaled down (costs fewer tokens, avoids API limits).</summary>
        public const int MaxUploadSide = 2048;
        /// <summary>Raw size above which a picture is re-encoded even if its dimensions are fine.</summary>
        public const int MaxUploadBytes = 4 * 1024 * 1024;

        static readonly Dictionary<string, string> MimeByExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
        };

        public static string Folder => Path.Combine(AppSettings.DataFolder, "images");

        public static bool IsSupportedFile(string path) =>
            !string.IsNullOrEmpty(path) && MimeByExt.ContainsKey(Path.GetExtension(path) ?? "");

        /// <summary>PNG and JPEG can be previewed by Unity (Texture2D.LoadImage); GIF/WebP are sent but not drawn.</summary>
        public static bool CanPreview(ChatImage img) => img != null && (img.MimeType == "image/png" || img.MimeType == "image/jpeg");

        public static string MimeFromPath(string path) =>
            MimeByExt.TryGetValue(Path.GetExtension(path) ?? "", out var m) ? m : "application/octet-stream";

        static string ExtFromMime(string mime)
        {
            switch ((mime ?? "").ToLowerInvariant())
            {
                case "image/jpeg": case "image/jpg": return ".jpg";
                case "image/gif": return ".gif";
                case "image/webp": return ".webp";
                default: return ".png";
            }
        }

        /// <summary>Absolute path of the image's file.</summary>
        public static string ResolvePath(ChatImage img)
        {
            if (img == null || string.IsNullOrEmpty(img.File)) return null;
            return Path.IsPathRooted(img.File) ? img.File : Path.Combine(Folder, img.File);
        }

        public static bool Exists(ChatImage img)
        {
            var p = ResolvePath(img);
            return p != null && File.Exists(p);
        }

        public static byte[] ReadBytes(ChatImage img)
        {
            var p = ResolvePath(img);
            if (p == null || !File.Exists(p)) return null;
            using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }

        public static string ReadBase64(ChatImage img)
        {
            var bytes = ReadBytes(img);
            return bytes == null ? null : Convert.ToBase64String(bytes);
        }

        public static string DataUrl(ChatImage img)
        {
            var b64 = ReadBase64(img);
            return b64 == null ? null : $"data:{img.MimeType};base64,{b64}";
        }

        /// <summary>Saves bytes into the images folder.</summary>
        public static ChatImage Save(byte[] bytes, string mime, string source, string name, bool sendToModel = true)
        {
            Directory.CreateDirectory(Folder);
            var img = new ChatImage { MimeType = NormalizeMime(mime), Source = source, Name = name, SendToModel = sendToModel };
            img.File = img.Id + ExtFromMime(img.MimeType);
            File.WriteAllBytes(Path.Combine(Folder, img.File), bytes);
            ReadSize(img, bytes);
            return img;
        }

        public static ChatImage SaveBase64(string base64, string mime, string source, string name, bool sendToModel = true)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            var comma = base64.StartsWith("data:", StringComparison.Ordinal) ? base64.IndexOf(',') : -1;
            if (comma >= 0)
            {
                var header = base64.Substring(5, comma - 5); // image/png;base64
                if (string.IsNullOrEmpty(mime)) mime = header.Split(';')[0];
                base64 = base64.Substring(comma + 1);
            }
            try { return Save(Convert.FromBase64String(base64.Trim()), mime, source, name, sendToModel); }
            catch (FormatException) { return null; }
        }

        /// <summary>
        /// A picture the user attached: copied into the images folder, scaled down if it is very large.
        /// Must run on the Unity main thread (uses Texture2D).
        /// </summary>
        public static ChatImage ImportUserImage(byte[] bytes, string mime, string name)
        {
            mime = NormalizeMime(mime);
            if (mime == "image/png" || mime == "image/jpeg")
                (bytes, mime) = ShrinkIfNeeded(bytes, mime);
            return Save(bytes, mime, "user", name);
        }

        public static ChatImage ImportUserFile(string path)
        {
            var bytes = File.ReadAllBytes(path);
            return ImportUserImage(bytes, MimeFromPath(path), Path.GetFileName(path));
        }

        /// <summary>References a file that already exists (e.g. a PNG the model saved into the Unity project). Not copied.</summary>
        public static ChatImage Reference(string absolutePath, string source, bool sendToModel)
        {
            var img = new ChatImage
            {
                File = Path.GetFullPath(absolutePath),
                MimeType = MimeFromPath(absolutePath),
                Source = source,
                Name = Path.GetFileName(absolutePath),
                SendToModel = sendToModel
            };
            return img;
        }

        /// <summary>Decodes, scales to MaxUploadSide and re-encodes when the picture is too big. Main thread only.</summary>
        public static (byte[] bytes, string mime) ShrinkIfNeeded(byte[] bytes, string mime)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                if (!tex.LoadImage(bytes, false)) return (bytes, mime);
                int w = tex.width, h = tex.height;
                bool tooLarge = Math.Max(w, h) > MaxUploadSide;
                if (!tooLarge && bytes.Length <= MaxUploadBytes) return (bytes, mime);

                float scale = tooLarge ? (float)MaxUploadSide / Math.Max(w, h) : 1f;
                int nw = Math.Max(1, Mathf.RoundToInt(w * scale)), nh = Math.Max(1, Mathf.RoundToInt(h * scale));
                var scaled = Resize(tex, nw, nh);
                try
                {
                    var png = scaled.EncodeToPNG();
                    if (png.Length <= MaxUploadBytes) return (png, "image/png");
                    return (scaled.EncodeToJPG(88), "image/jpeg");
                }
                finally
                {
                    if (scaled != tex) UnityEngine.Object.Destroy(scaled);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] Could not resize image: " + e.Message);
                return (bytes, mime);
            }
            finally
            {
                UnityEngine.Object.Destroy(tex);
            }
        }

        static Texture2D Resize(Texture2D src, int w, int h)
        {
            if (src.width == w && src.height == h) return src;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                var dst = new Texture2D(w, h, TextureFormat.RGBA32, false);
                dst.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                dst.Apply();
                return dst;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        static void ReadSize(ChatImage img, byte[] bytes)
        {
            // PNG: width/height are big-endian ints at offsets 16 and 20.
            if (bytes != null && bytes.Length > 24 && bytes[0] == 0x89 && bytes[1] == 0x50)
            {
                img.Width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
                img.Height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            }
        }

        static string NormalizeMime(string mime)
        {
            mime = (mime ?? "image/png").Trim().ToLowerInvariant();
            return mime == "image/jpg" ? "image/jpeg" : mime;
        }

        /// <summary>Deletes stored images no conversation refers to any more (called after a chat is deleted).</summary>
        public static void DeleteUnreferenced(IEnumerable<Conversation> conversations)
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                var used = new HashSet<string>(conversations
                    .SelectMany(c => c.Messages)
                    .Where(m => m.Images != null)
                    .SelectMany(m => m.Images)
                    .Where(i => i.File != null && !Path.IsPathRooted(i.File))
                    .Select(i => i.File), StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.GetFiles(Folder))
                    if (!used.Contains(Path.GetFileName(f)))
                        File.Delete(f);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] Image cleanup failed: " + e.Message);
            }
        }
    }
}
