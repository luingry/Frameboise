using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Frameboise.Native;

namespace Frameboise.Export
{
    /// <summary>
    /// Puts images and files on the clipboard without the UI thread: PNG for the applications that prefer it, a
    /// 24-bit DIB for all the others (Windows derives the older bitmap formats from it).
    /// </summary>
    internal static class ClipboardWriter
    {
        private const int Attempts = 20;
        private const int RetryDelayMs = 25;

        /// <param name="owner">A window of the module that stays alive; the clipboard belongs to it.</param>
        public static Task SetImageAsync(IntPtr owner, BitmapSource image) => Task.Run(() =>
        {
            byte[] bgr = PngEncoder.Bgr(image);
            int width = image.PixelWidth, height = image.PixelHeight;
            byte[] png = null, dib = null;
            Parallel.Invoke(
                () => png = PngEncoder.Encode(bgr, width, height, small: false),
                () => dib = Dib(bgr, width, height));
            Set(owner, new Dictionary<uint, byte[]>
            {
                [NativeMethods.RegisterClipboardFormat("PNG")] = png,
                [NativeMethods.CF_DIBV5] = dib,
            });
        });

        public static Task SetTextAsync(IntPtr owner, string text) => Task.Run(() =>
            Set(owner, new Dictionary<uint, byte[]> { [NativeMethods.CF_UNICODETEXT] = Encoding.Unicode.GetBytes(text + "\0") }));

        /// <summary>The file itself, as if copied in Explorer.</summary>
        public static Task SetFileAsync(IntPtr owner, string path) => Task.Run(() =>
        {
            // DROPFILES: offset of the list, a point, a flag, wide characters; then the paths, twice terminated.
            byte[] list = Encoding.Unicode.GetBytes(path + "\0\0");
            var data = new byte[20 + list.Length];
            data[0] = 20;
            data[16] = 1;
            Buffer.BlockCopy(list, 0, data, 20, list.Length);
            Set(owner, new Dictionary<uint, byte[]> { [NativeMethods.CF_HDROP] = data });
        });

        private static void Set(IntPtr owner, Dictionary<uint, byte[]> formats)
        {
            for (int attempt = 1; !NativeMethods.OpenClipboard(owner); attempt++)
            {
                if (attempt == Attempts)
                {
                    throw new Win32Exception(); // another application is holding it
                }
                Thread.Sleep(RetryDelayMs);
            }
            try
            {
                if (!NativeMethods.EmptyClipboard())
                {
                    throw new Win32Exception();
                }
                foreach (KeyValuePair<uint, byte[]> format in formats)
                {
                    Put(format.Key, format.Value);
                }
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }

        private static void Put(uint format, byte[] data)
        {
            IntPtr memory = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (UIntPtr)(uint)data.Length);
            if (memory == IntPtr.Zero)
            {
                throw new OutOfMemoryException();
            }
            Marshal.Copy(data, 0, NativeMethods.GlobalLock(memory), data.Length);
            NativeMethods.GlobalUnlock(memory);
            if (NativeMethods.SetClipboardData(format, memory) == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                NativeMethods.GlobalFree(memory); // still ours when Windows did not take it
                throw new Win32Exception(error);
            }
        }

        /// <summary>BITMAPV5HEADER plus bottom-up BGR rows. 24 bits, so no application mistakes a byte for alpha.</summary>
        internal static byte[] Dib(byte[] bgr, int width, int height)
        {
            const int Header = 124;
            int stride = (width * 3 + 3) & ~3;
            var dib = new byte[Header + stride * height];
            Write(dib, 0, Header);
            Write(dib, 4, width);
            Write(dib, 8, height);
            dib[12] = 1;  // planes
            dib[14] = 24; // bits
            Write(dib, 20, stride * height);
            Write(dib, 56, 0x73524742); // 'sRGB'
            Write(dib, 108, 4);         // LCS_GM_IMAGES
            Parallel.For(0, height, y =>
            {
                int i = y * width * 4, o = Header + (height - 1 - y) * stride;
                for (int x = 0; x < width; x++, i += 4, o += 3)
                {
                    dib[o] = bgr[i];
                    dib[o + 1] = bgr[i + 1];
                    dib[o + 2] = bgr[i + 2];
                }
            });
            return dib;
        }

        private static void Write(byte[] target, int at, int value)
        {
            target[at] = (byte)value;
            target[at + 1] = (byte)(value >> 8);
            target[at + 2] = (byte)(value >> 16);
            target[at + 3] = (byte)(value >> 24);
        }
    }
}
