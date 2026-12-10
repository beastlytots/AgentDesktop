using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace AgentDesk.UI
{
    /// <summary>
    /// Windows-only helpers Unity doesn't provide in a player build: the standard Open File dialog and
    /// reading images or copied files from the clipboard. On other platforms every call reports "unsupported".
    /// </summary>
    public static class NativeWindows
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        public static bool Supported => true;
#else
        public static bool Supported => false;
#endif

        // ------------------------------------------------------------------ Open File dialog

        /// <summary>Shows the Windows Open dialog (blocks until closed). Returns the chosen files, or an empty list.</summary>
        public static List<string> OpenImageFiles(string title)
        {
            var files = new List<string>();
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            const int bufferChars = 64 * 1024;
            var buffer = Marshal.AllocHGlobal(bufferChars * 2);
            try
            {
                for (int i = 0; i < bufferChars * 2; i += 8) Marshal.WriteInt64(buffer, i, 0);
                var ofn = new OpenFileName
                {
                    lStructSize = Marshal.SizeOf(typeof(OpenFileName)),
                    hwndOwner = GetActiveWindow(),
                    lpstrFilter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.webp)\0*.png;*.jpg;*.jpeg;*.gif;*.webp\0All files (*.*)\0*.*\0\0",
                    nFilterIndex = 1,
                    lpstrFile = buffer,
                    nMaxFile = bufferChars,
                    lpstrTitle = title,
                    Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_ALLOWMULTISELECT | OFN_NOCHANGEDIR
                };
                if (!GetOpenFileNameW(ref ofn)) return files;

                // One file: "C:\dir\file.png\0\0". Several: "C:\dir\0a.png\0b.png\0\0".
                var parts = new List<string>();
                int offset = 0;
                while (true)
                {
                    var s = Marshal.PtrToStringUni(IntPtr.Add(buffer, offset * 2));
                    if (string.IsNullOrEmpty(s)) break;
                    parts.Add(s);
                    offset += s.Length + 1;
                }
                if (parts.Count == 1) files.Add(parts[0]);
                else for (int i = 1; i < parts.Count; i++) files.Add(Path.Combine(parts[0], parts[i]));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] File dialog failed: " + e.Message);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
#endif
            return files;
        }

        // ------------------------------------------------------------------ clipboard

        /// <summary>True when the clipboard holds a picture or copied files (so Ctrl+V should attach, not paste text).</summary>
        public static bool ClipboardHasImageOrFiles()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            try
            {
                return IsClipboardFormatAvailable(PngFormat) || IsClipboardFormatAvailable(CF_DIB) || IsClipboardFormatAvailable(CF_HDROP);
            }
            catch (Exception) { return false; }
#else
            return false;
#endif
        }

        /// <summary>
        /// Reads the clipboard: a picture (returned as PNG bytes) and/or a list of copied file paths.
        /// Must run on the main thread (builds a Texture2D for screenshots in DIB format).
        /// </summary>
        public static bool TryReadClipboard(out byte[] png, out List<string> files)
        {
            png = null;
            files = new List<string>();
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (!OpenClipboard(IntPtr.Zero)) return false;
            try
            {
                if (IsClipboardFormatAvailable(CF_HDROP))
                {
                    var hDrop = GetClipboardData(CF_HDROP);
                    if (hDrop != IntPtr.Zero)
                    {
                        uint count = DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
                        for (uint i = 0; i < count; i++)
                        {
                            var sb = new StringBuilder(1024);
                            if (DragQueryFileW(hDrop, i, sb, sb.Capacity) > 0) files.Add(sb.ToString());
                        }
                    }
                }

                if (IsClipboardFormatAvailable(PngFormat))
                    png = ReadGlobal(GetClipboardData(PngFormat));

                if (png == null && IsClipboardFormatAvailable(CF_DIB))
                {
                    var dib = ReadGlobal(GetClipboardData(CF_DIB));
                    if (dib != null) png = DibToPng(dib);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AgentDesk] Clipboard read failed: " + e.Message);
            }
            finally
            {
                CloseClipboard();
            }
#endif
            return png != null || files.Count > 0;
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        static byte[] ReadGlobal(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return null;
            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                long size = (long)GlobalSize(handle).ToUInt64();
                if (size <= 0 || size > 512L * 1024 * 1024) return null;
                var bytes = new byte[size];
                Marshal.Copy(ptr, bytes, 0, (int)size);
                return bytes;
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }

        /// <summary>Converts a packed DIB (what Print Screen / Snipping Tool put on the clipboard) to PNG. 24/32-bit only.</summary>
        static byte[] DibToPng(byte[] dib)
        {
            if (dib.Length < 40) return null;
            int headerSize = BitConverter.ToInt32(dib, 0);
            int width = BitConverter.ToInt32(dib, 4);
            int height = BitConverter.ToInt32(dib, 8);
            int bpp = BitConverter.ToInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            int colorsUsed = BitConverter.ToInt32(dib, 32);
            if (width <= 0 || height == 0 || (bpp != 24 && bpp != 32)) return null;
            if (compression != 0 && compression != 3) return null; // BI_RGB / BI_BITFIELDS only

            bool topDown = height < 0;
            height = Math.Abs(height);
            int offset = headerSize + (compression == 3 && headerSize == 40 ? 12 : 0) + colorsUsed * 4;
            int stride = ((width * bpp + 31) / 32) * 4;
            if (offset + (long)stride * height > dib.Length) return null;

            var pixels = new Color32[width * height];
            int bytesPerPixel = bpp / 8;
            bool anyAlpha = false;
            for (int y = 0; y < height; y++)
            {
                // Texture rows go bottom-up, same as a normal (bottom-up) DIB.
                int srcRow = topDown ? height - 1 - y : y;
                int rowStart = offset + srcRow * stride;
                for (int x = 0; x < width; x++)
                {
                    int p = rowStart + x * bytesPerPixel;
                    byte a = bpp == 32 ? dib[p + 3] : (byte)255;
                    if (a != 0) anyAlpha = true;
                    pixels[y * width + x] = new Color32(dib[p + 2], dib[p + 1], dib[p], a);
                }
            }
            if (bpp == 32 && !anyAlpha)
                for (int i = 0; i < pixels.Length; i++) pixels[i].a = 255; // alpha channel unused

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(false);
                return tex.EncodeToPNG();
            }
            finally
            {
                UnityEngine.Object.Destroy(tex);
            }
        }

        const uint CF_DIB = 8;
        const uint CF_HDROP = 15;
        static uint _pngFormat;
        static uint PngFormat => _pngFormat != 0 ? _pngFormat : (_pngFormat = RegisterClipboardFormatW("PNG"));

        const int OFN_ALLOWMULTISELECT = 0x00000200;
        const int OFN_PATHMUSTEXIST = 0x00000800;
        const int OFN_FILEMUSTEXIST = 0x00001000;
        const int OFN_NOCHANGEDIR = 0x00000008;
        const int OFN_EXPLORER = 0x00080000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public string lpstrFilter;
            public IntPtr lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetOpenFileNameW(ref OpenFileName ofn);

        [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll", SetLastError = true)] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint RegisterClipboardFormatW(string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalUnlock(IntPtr hMem);
        [DllImport("kernel32.dll", SetLastError = true)] static extern UIntPtr GlobalSize(IntPtr hMem);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder lpszFile, int cch);
#endif
    }
}
