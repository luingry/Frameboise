using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Windows.Input;
using InputKey = System.Windows.Input.Key;

namespace Frameboise.Core
{
    /// <summary>A global shortcut: modifiers plus one key, in the shape <c>RegisterHotKey</c> takes.</summary>
    [DataContract]
    public sealed class Shortcut
    {
        public const int PrintScreen = 0x2C;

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

        public bool IsEmpty => Key == 0;

        public bool HasModifier => Ctrl || Alt || Shift || Win;

        /// <summary>Print Screen and the function keys may stand alone; any other key would be lost for typing.</summary>
        public bool IsValid => !IsEmpty && !IsModifierKey(Key) && (HasModifier || Key == PrintScreen || (Key >= 0x70 && Key <= 0x87));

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
