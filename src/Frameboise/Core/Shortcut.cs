using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Windows.Input;
using InputKey = System.Windows.Input.Key;

namespace Frameboise.Core
{
    /// <summary>Modifiers plus one key, in the shape <c>RegisterHotKey</c> takes: a global shortcut, or one of the editor.</summary>
    [DataContract]
    public sealed class Shortcut
    {
        public const int PrintScreen = 0x2C;
        private const int Escape = 0x1B;

        [DataMember(Order = 0)] public bool Ctrl { get; set; }

        [DataMember(Order = 1)] public bool Alt { get; set; }

        [DataMember(Order = 2)] public bool Shift { get; set; }

        [DataMember(Order = 3)] public bool Win { get; set; }

        /// <summary>Virtual-key code of the non-modifier key; 0 means no shortcut.</summary>
        [DataMember(Order = 4)] public int Key { get; set; }

        public static Shortcut DefaultScreenshot => new Shortcut { Ctrl = true, Key = PrintScreen };

        public static Shortcut DefaultScroll => new Shortcut { Ctrl = true, Alt = true, Key = PrintScreen };

        public static Shortcut DefaultVideo => new Shortcut { Shift = true, Key = PrintScreen };

        public static Shortcut DefaultGif => new Shortcut { Ctrl = true, Shift = true, Key = PrintScreen };

        public static Shortcut None => new Shortcut();

        public static Shortcut DefaultFor(ToolKind tool) => new Shortcut { Key = "VPREASTBCL"[(int)tool] };

        /// <summary>What is being pressed.</summary>
        public static Shortcut Of(InputKey key, ModifierKeys held) => new Shortcut
        {
            Ctrl = (held & ModifierKeys.Control) != 0,
            Alt = (held & ModifierKeys.Alt) != 0,
            Shift = (held & ModifierKeys.Shift) != 0,
            Win = (held & ModifierKeys.Windows) != 0,
            Key = KeyInterop.VirtualKeyFromKey(key),
        };

        public bool IsEmpty => Key == 0;

        public bool HasModifier => Ctrl || Alt || Shift || Win;

        /// <summary>Print Screen and the function keys may stand alone; any other key would be lost for typing.</summary>
        public bool IsValid => !IsEmpty && !IsModifierKey(Key) && (HasModifier || Key == PrintScreen || (Key >= 0x70 && Key <= 0x87));

        /// <summary>
        /// In the editor nothing is being typed, so any key may stand alone. Not PrtSc and the Win combinations, which
        /// Windows keeps for itself, nor Esc, which must always be a way out.
        /// </summary>
        public bool IsValidInEditor => !IsEmpty && !IsModifierKey(Key) && !Win && Key != PrintScreen && Key != Escape;

        /// <summary>Windows 11 opens the Snipping Tool with this one unless the user turns that off.</summary>
        public bool IsPlainPrintScreen => Key == PrintScreen && !HasModifier;

        /// <summary>The fsModifiers value of <c>RegisterHotKey</c>.</summary>
        public uint Modifiers => (Alt ? 1u : 0) | (Ctrl ? 2u : 0) | (Shift ? 4u : 0) | (Win ? 8u : 0);

        public Shortcut Clone() => (Shortcut)MemberwiseClone();

        public bool SameAs(Shortcut other) =>
            other != null && Ctrl == other.Ctrl && Alt == other.Alt && Shift == other.Shift && Win == other.Win && Key == other.Key;

        /// <summary>Keycap labels in display order, e.g. ["Ctrl", "PrtSc"].</summary>
        public IReadOnlyList<string> Keycaps
        {
            get
            {
                var caps = new List<string>(5);
                if (IsEmpty)
                {
                    return caps;
                }
                if (Ctrl)
                {
                    caps.Add("Ctrl");
                }
                if (Alt)
                {
                    caps.Add("Alt");
                }
                if (Shift)
                {
                    caps.Add("Shift");
                }
                if (Win)
                {
                    caps.Add("Win");
                }
                caps.Add(KeyName(Key));
                return caps;
            }
        }

        public override string ToString() => string.Join(" + ", Keycaps);

        public static bool IsModifierKey(int vk) =>
            vk == 0x10 || vk == 0x11 || vk == 0x12 || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C;

        public static string KeyName(int vk)
        {
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A))
            {
                return ((char)vk).ToString();
            }
            if (vk >= 0x70 && vk <= 0x87)
            {
                return "F" + (vk - 0x6F);
            }
            switch (vk)
            {
                case PrintScreen: return "PrtSc";
                case 0x20: return Strings.Get("Key.Space");
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x08: return "Backspace";
                case 0xC0: return "`";
                case 0xBA: return ";";
                case 0xBB: return "=";
                case 0xBC: return ",";
                case 0xBD: return "-";
                case 0xBE: return ".";
                case 0xBF: return "/";
                case 0xDB: return "[";
                case 0xDC: return "\\";
                case 0xDD: return "]";
                case 0xDE: return "'";
            }
            InputKey key = KeyInterop.KeyFromVirtualKey(vk);
            return key == InputKey.None ? "0x" + vk.ToString("X2") : key.ToString();
        }
    }
}
