using System;
using System.Collections.Generic;
using System.Linq;
using Frameboise.Native;

namespace Frameboise.Core
{
    /// <summary>A function whose shortcut the user chooses: a capture, anywhere in Windows, or a tool, in the editor.</summary>
    public sealed class ShortcutSlot
    {
        /// <summary>In the order they are shown.</summary>
        public static readonly IReadOnlyList<ShortcutSlot> All = CaptureKinds.All.Select(k => new ShortcutSlot(k, null))
            .Concat(Enum.GetValues(typeof(ToolKind)).Cast<ToolKind>().Select(t => new ShortcutSlot(null, t))).ToList();

        private ShortcutSlot(CaptureKind? capture, ToolKind? tool)
        {
            Capture = capture;
            Tool = tool;
        }

        public CaptureKind? Capture { get; }

        public ToolKind? Tool { get; }

        public string Name => Strings.Get(Capture.HasValue ? "Capture." + Capture : "Tool." + Tool);

        public Shortcut Default => In(new FrameboiseSettings());

        public Shortcut In(FrameboiseSettings settings) => Capture.HasValue ? settings.ShortcutOf(Capture.Value) : settings.ShortcutOf(Tool.Value);

        public bool Accepts(Shortcut shortcut) => Capture.HasValue ? shortcut.IsValid : shortcut.IsValidInEditor;

        /// <summary>The names of everything else in Frameboise that uses this shortcut, and would lose it.</summary>
        public IReadOnlyList<string> Rivals(FrameboiseSettings settings, Shortcut shortcut)
        {
            if (shortcut.IsEmpty)
            {
                return Array.Empty<string>();
            }
            List<string> names = All.Where(s => s != this && s.In(settings).SameAs(shortcut)).Select(s => s.Name).ToList();
            string command = EditorCommands.NameOf(shortcut);
            if (command != null)
            {
                names.Add(command);
            }
            return names;
        }

        /// <summary>Gives it this shortcut, and takes it from any other that had it.</summary>
        public void Assign(FrameboiseSettings settings, Shortcut shortcut)
        {
            foreach (ShortcutSlot other in All)
            {
                if (other != this && !shortcut.IsEmpty && other.In(settings).SameAs(shortcut))
                {
                    other.Set(settings, Shortcut.None);
                }
            }
            Set(settings, shortcut.Clone());
        }

        private void Set(FrameboiseSettings settings, Shortcut shortcut)
        {
            if (Capture.HasValue)
            {
                settings.SetShortcut(Capture.Value, shortcut);
            }
            else
            {
                settings.SetShortcut(Tool.Value, shortcut);
            }
        }
    }

    /// <summary>
    /// The editor's fixed keys, by name. They have no slot, but a tool or a capture may be given one of them: it then
    /// answers first, and the command is left with its button.
    /// </summary>
    public static class EditorCommands
    {
        /// <summary>What this combination does in the editor, or null.</summary>
        public static string NameOf(Shortcut shortcut)
        {
            string command = shortcut.Win ? null
                : shortcut.Alt ? !shortcut.Ctrl && !shortcut.Shift && shortcut.Key == 0x73 ? "Close" : null
                : shortcut.Ctrl ? WithCtrl(shortcut.Key, shortcut.Shift)
                : Alone(shortcut.Key, shortcut.Shift);
            return command == null ? null : Strings.Get("Command." + command);
        }

        private static string WithCtrl(int key, bool shift)
        {
            switch (key)
            {
                case 'C': return shift ? "CopyText" : "Copy";
                case 'S': return shift ? "SaveAs" : "Save";
                case 'Z': return shift ? "Redo" : "Undo";
                case 0xBB:
                case 0x6B: return "ZoomIn";
                case 0xBD:
                case 0x6D: return "ZoomOut";
            }
            if (shift)
            {
                return null;
            }
            switch (key)
            {
                case 'Y': return "Redo";
                case 'D': return "Duplicate";
                case '0':
                case '1':
                case 0x60:
                case 0x61: return "ActualSize";
            }
            // Where these characters are depends on the keyboard layout.
            char character = NativeMethods.CharacterOf(key);
            return character == '[' || character == ']' ? "Order" : null;
        }

        private static string Alone(int key, bool shift)
        {
            if (key >= 0x25 && key <= 0x28)
            {
                return "Nudge";
            }
            return shift ? null : key == 0x20 ? "Pan" : key == 0x0D ? "Confirm" : null;
        }
    }
}
