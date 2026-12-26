using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Frameboise.Native
{
    /// <summary>What Explorer does for us: thumbnails and the Recycle Bin. Blocking; call from a worker.</summary>
    internal static class Shell
    {
        private const uint FoDelete = 3;
        private const ushort Undoable = 0x40, NoConfirmation = 0x10, Silent = 0x4, NoErrorUi = 0x400;

        /// <summary>Moves a file to the Recycle Bin. False when Windows refused.</summary>
        public static bool Recycle(string path)
        {
            var operation = new SHFILEOPSTRUCT { wFunc = FoDelete, pFrom = path + "\0\0", fFlags = Undoable | NoConfirmation | Silent | NoErrorUi };
            return SHFileOperation(ref operation) == 0 && !operation.fAnyOperationsAborted;
        }

        /// <summary>The picture Explorer shows for a file, frozen, or null when it has none.</summary>
        public static BitmapSource Thumbnail(string path, int width, int height)
        {
            IntPtr bitmap = IntPtr.Zero;
            IShellItemImageFactory factory = null;
            try
            {
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory) != 0
                    || factory.GetImage(new SIZE { Width = width, Height = height }, 0x8 /* thumbnail only */, out bitmap) != 0)
                {
                    return null;
                }
                BitmapSource image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException)
            {
                return null;
            }
            finally
            {
                if (bitmap != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(bitmap);
                }
                if (factory != null)
                {
                    Marshal.ReleaseComObject(factory);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int Width;
            public int Height;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr bitmap);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory item);
    }
}
