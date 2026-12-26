using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Frameboise.Core;

namespace Frameboise.Native
{
    public enum HotkeyState
    {
        /// <summary>No shortcut chosen, or the module is stopped.</summary>
        Off,
        Ready,

        /// <summary>Another program owns the combination.</summary>
        Taken,
        Failed,
    }

    /// <summary>
    /// A message-only window that owns the global shortcuts (<c>RegisterHotKey</c>). Nothing runs at idle and no
    /// key is ever seen besides the registered ones. Also the owner of clipboard writes.
    /// </summary>
    internal sealed class HotkeyWindow : IDisposable
    {
        private readonly HwndSource _source;
        private const int EscapeId = 100;
        private const uint EscapeKey = 0x1B;
        private Action _escape;
        private readonly Dictionary<CaptureKind, HotkeyState> _states = new Dictionary<CaptureKind, HotkeyState>();

        public HotkeyWindow()
        {
            _source = new HwndSource(new HwndSourceParameters("Frameboise") { ParentWindow = NativeMethods.HWND_MESSAGE, WindowStyle = 0, Width = 0, Height = 0 });
            _source.AddHook(OnMessage);
        }

        public event Action<CaptureKind> Pressed;

        public IntPtr Handle => _source.Handle;

        public HotkeyState StateOf(CaptureKind kind) => _states.TryGetValue(kind, out HotkeyState state) ? state : HotkeyState.Off;

        /// <summary>Esc belongs to the module until it is called with null: the application being scrolled has the focus.</summary>
        public void TakeEscape(Action pressed)
        {
            if (_escape != null)
            {
                NativeMethods.UnregisterHotKey(Handle, EscapeId);
            }
            _escape = pressed;
            if (pressed != null && !NativeMethods.RegisterHotKey(Handle, EscapeId, NativeMethods.MOD_NOREPEAT, EscapeKey))
            {
                Diagnostics.Log?.Warn("Esc is not available (error " + Marshal.GetLastWin32Error() + ")");
            }
        }

        /// <summary>Replaces every registration.</summary>
        public void Register(FrameboiseSettings settings)
        {
            Unregister();
            foreach (CaptureKind kind in CaptureKinds.All)
            {
                Shortcut shortcut = settings.ShortcutOf(kind);
                if (shortcut.IsEmpty)
                {
                    continue;
                }
                if (NativeMethods.RegisterHotKey(Handle, (int)kind + 1, shortcut.Modifiers | NativeMethods.MOD_NOREPEAT, (uint)shortcut.Key))
                {
                    _states[kind] = HotkeyState.Ready;
                    continue;
                }
                int error = Marshal.GetLastWin32Error();
                _states[kind] = error == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED ? HotkeyState.Taken : HotkeyState.Failed;
                Diagnostics.Log?.Warn($"Shortcut {shortcut} for {kind} is not available (error {error})");
            }
        }

        public void Unregister()
        {
            foreach (KeyValuePair<CaptureKind, HotkeyState> entry in _states)
            {
                if (entry.Value == HotkeyState.Ready)
                {
                    NativeMethods.UnregisterHotKey(Handle, (int)entry.Key + 1);
                }
            }
            _states.Clear();
        }

        public void Dispose()
        {
            Unregister();
            TakeEscape(null);
            _source.RemoveHook(OnMessage);
            _source.Dispose();
        }

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == NativeMethods.WM_HOTKEY)
            {
                handled = true;
                if (wParam.ToInt32() == EscapeId)
                {
                    _escape?.Invoke();
                }
                else
                {
                    Pressed?.Invoke((CaptureKind)(wParam.ToInt32() - 1));
                }
            }
            return IntPtr.Zero;
        }
    }
}
