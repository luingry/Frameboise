using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Frameboise.App
{
    /// <summary>
    /// The icon in the notification area and the invisible window it reports to. A second launch and the installer reach
    /// the running app through that window too, by its title.
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const int WmClose = 0x0010;
        private const int WmContextMenu = 0x007B;
        private const int WmApp = 0x8000;
        private const int CallbackMessage = WmApp + 1;
        private const int OpenMessage = WmApp + 2;
        private const int NinSelect = 0x0400;
        private const int NinKeySelect = 0x0401;
        private const int NimAdd = 0, NimDelete = 2, NimSetVersion = 4;
        private const int NifMessage = 1, NifIcon = 2, NifTip = 4, NifShowTip = 0x80;
        private const int Version4 = 4;
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsExToolWindow = 0x80;
        private const int ImageIcon = 1;
        private const int SmallIconWidth = 49, SmallIconHeight = 50;
        private const int ApplicationIcon = 32512; // the number the compiler gives <ApplicationIcon>
        private const int AnyProcess = -1;

        private readonly HwndSource _window;
        private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        private readonly IntPtr _icon;

        public TrayIcon(string windowTitle)
        {
            _window = new HwndSource(new HwndSourceParameters(windowTitle) { WindowStyle = WsPopup, ExtendedWindowStyle = WsExToolWindow, Width = 0, Height = 0 });
            _window.AddHook(OnMessage);
            _icon = LoadImage(GetModuleHandle(null), new IntPtr(ApplicationIcon), ImageIcon, GetSystemMetrics(SmallIconWidth), GetSystemMetrics(SmallIconHeight), 0);
            Add();
        }

        /// <summary>The icon was clicked, or the app was launched again.</summary>
        public event Action Opened;

        public event Action MenuRequested;

        /// <summary>The installer or the uninstaller needs the app closed.</summary>
        public event Action CloseRequested;

        /// <summary>Asks the app that is already running to come forward.</summary>
        public static void OpenRunning(string windowTitle)
        {
            IntPtr window = FindWindow(null, windowTitle);
            if (window != IntPtr.Zero)
            {
                AllowSetForegroundWindow(AnyProcess);
                PostMessage(window, OpenMessage, IntPtr.Zero, IntPtr.Zero);
            }
        }

        public void Dispose()
        {
            NOTIFYICONDATA data = Data();
            Shell_NotifyIcon(NimDelete, ref data);
            DestroyIcon(_icon);
            _window.Dispose();
        }

        private void Add()
        {
            NOTIFYICONDATA data = Data();
            Shell_NotifyIcon(NimAdd, ref data); // fails while there is no taskbar, which announces itself later
            data.uVersion = Version4;
            Shell_NotifyIcon(NimSetVersion, ref data);
        }

        private NOTIFYICONDATA Data() => new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATA)),
            hWnd = _window.Handle,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip | NifShowTip,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon,
            szTip = "Frameboise",
        };

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == _taskbarCreated)
            {
                Add(); // Explorer started again and forgot it
            }
            else if (message == OpenMessage)
            {
                Opened?.Invoke();
            }
            else if (message == WmClose)
            {
                CloseRequested?.Invoke();
            }
            else if (message == CallbackMessage)
            {
                long what = lParam.ToInt64() & 0xFFFF;
                if (what == NinSelect || what == NinKeySelect)
                {
                    Opened?.Invoke();
                }
                else if (what == WmContextMenu)
                {
                    MenuRequested?.Invoke();
                }
            }
            else
            {
                return IntPtr.Zero;
            }
            handled = true;
            return IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public int dwState;
            public int dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public int uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
        private static extern int RegisterWindowMessage(string name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
        private static extern IntPtr FindWindow(string className, string title);

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(int process);

        [DllImport("user32.dll", EntryPoint = "LoadImageW")]
        private static extern IntPtr LoadImage(IntPtr module, IntPtr name, int type, int width, int height, int flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
        private static extern IntPtr GetModuleHandle(string name);
    }
}
