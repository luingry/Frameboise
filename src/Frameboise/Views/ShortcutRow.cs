using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Frameboise.Core;
using Frameboise.Native;
using Frameboise.Recording;
using Frameboise.Ui;

namespace Frameboise.Views
{
    /// <summary>
    /// One configurable shortcut: click the keycaps, press the new combination. One that Frameboise already uses is only
    /// taken after asking.
    /// </summary>
    internal sealed class ShortcutRow : StackPanel
    {
        private readonly CaptureController _controller;
        private readonly ShortcutSlot _slot;
        private readonly TextBlock _hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        private readonly Keycaps _keys = new Keycaps { CapBrushKey = "Brush.Surface4" };
        private readonly TextBlock _prompt = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 4, 8, 4) };
        private readonly Button _button = new Button { Padding = new Thickness(6, 4, 6, 4) };
        private readonly Button _reset = new Button { HorizontalAlignment = HorizontalAlignment.Right };
        private readonly Button _windows = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        private readonly StackPanel _question = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        private bool _recording;
        private Key _pressed;
        private Shortcut _asked; // in use by something else: take it from there?

        public ShortcutRow(CaptureController controller, ShortcutSlot slot)
        {
            _controller = controller;
            _slot = slot;
            Margin = new Thickness(0, 12, 0, 0);
            _hint.SetResourceReference(StyleProperty, "Text.Caption");
            _prompt.SetResourceReference(StyleProperty, "Text.BodyStrong");
            _button.SetResourceReference(StyleProperty, "Button.Ghost");
            _reset.SetResourceReference(StyleProperty, "Button.Ghost");
            _windows.SetResourceReference(StyleProperty, "Button.Secondary");

            var title = new TextBlock { Text = slot.Name };
            title.SetResourceReference(StyleProperty, "Text.BodyStrong");
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            texts.Children.Add(title);
            texts.Children.Add(_hint);
            var face = new Grid();
            face.Children.Add(_keys);
            face.Children.Add(_prompt);
            _button.Content = face;
            _button.VerticalAlignment = VerticalAlignment.Center;
            _button.ToolTip = Strings.Get("Shortcut.Change");
            AutomationProperties.SetName(_button, title.Text + ": " + Strings.Get("Shortcut.Change"));
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (slot.Tool.HasValue)
            {
                var icon = new IconView { Icon = "Icon." + slot.Tool, HorizontalAlignment = HorizontalAlignment.Left };
                icon.SetResourceReference(IconView.ForegroundProperty, "Brush.Text.Secondary");
                row.Children.Add(icon);
                texts.Margin = new Thickness(32, 0, 16, 0);
            }
            row.Children.Add(texts);
            Grid.SetColumn(_button, 1);
            row.Children.Add(_button);
            Children.Add(row);
            var cancel = new Button { Content = Strings.Get("Shortcut.Cancel"), Margin = new Thickness(0, 0, 8, 0) };
            var replace = new Button { Content = Strings.Get("Shortcut.Replace") };
            cancel.SetResourceReference(StyleProperty, "Button.Ghost");
            replace.SetResourceReference(StyleProperty, "Button.Secondary");
            cancel.Click += (s, e) => Dismiss();
            replace.Click += (s, e) => Save(_asked);
            _question.Children.Add(cancel);
            _question.Children.Add(replace);
            Children.Add(_question);
            Children.Add(_windows);
            Children.Add(_reset);

            _reset.Content = Strings.Format("Shortcut.Reset", slot.Default);
            _reset.Click += (s, e) => Offer(slot.Default);
            _windows.Content = Strings.Get("Shortcut.Windows.Open");
            _windows.Click += (s, e) => Launcher.Open("ms-settings:easeofaccess-keyboard");
            _button.Click += (s, e) => SetRecording(!_recording);
            _button.PreviewKeyDown += OnKeyDown;
            _button.PreviewKeyUp += OnKeyUp;
            _button.LostKeyboardFocus += (s, e) => SetRecording(false);
            Unloaded += (s, e) =>
            {
                SetRecording(false);
                Dismiss();
            };
            Refresh();
        }

        internal ShortcutSlot Slot => _slot;

        public void Refresh()
        {
            if (_recording)
            {
                return;
            }
            FrameboiseSettings settings = _controller.Settings.Current;
            IReadOnlyList<string> rivals = _asked == null ? Array.Empty<string>() : _slot.Rivals(settings, _asked);
            if (rivals.Count == 0)
            {
                _asked = null; // it was freed meanwhile
            }
            Shortcut shortcut = _asked ?? _slot.In(settings);
            _keys.Shortcut = shortcut;
            _keys.Visibility = shortcut.IsEmpty ? Visibility.Hidden : Visibility.Visible;
            _prompt.Text = shortcut.IsEmpty ? Strings.Get("Shortcut.None") : string.Empty;
            _prompt.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
            _reset.Visibility = _asked != null || shortcut.SameAs(_slot.Default) ? Visibility.Collapsed : Visibility.Visible;
            Ask(_asked != null);
            _windows.Visibility = _asked == null && shortcut.IsPlainPrintScreen ? Visibility.Visible : Visibility.Collapsed;
            HotkeyState state = _slot.Capture.HasValue ? _controller.StateOf(_slot.Capture.Value) : HotkeyState.Ready;
            if (_asked != null)
            {
                Say(Strings.Format("Shortcut.Used", string.Join(", ", rivals)), warning: true);
            }
            else if (shortcut.IsPlainPrintScreen)
            {
                Say(Strings.Get("Shortcut.Windows"), warning: true);
            }
            else if (state == HotkeyState.Taken || state == HotkeyState.Failed)
            {
                Say(Strings.Get("Shortcut.Taken"), warning: true);
            }
            else
            {
                Say(_slot.Capture.HasValue ? Strings.Get("Shortcut.Hint." + _slot.Capture) : null, warning: false);
            }
        }

        private void SetRecording(bool on)
        {
            if (_recording == on)
            {
                return;
            }
            _recording = on;
            _controller.SuspendShortcuts(on);
            if (on)
            {
                _asked = null;
                Ask(false);
                Prompt(null);
                Say(Strings.Get("Shortcut.Press"), warning: false);
                Keyboard.Focus(_button);
            }
            else
            {
                Refresh();
            }
        }

        /// <summary>The modifiers held so far, or the request to press something.</summary>
        private void Prompt(Shortcut held)
        {
            bool any = held != null && held.HasModifier;
            _keys.Visibility = Visibility.Hidden;
            _prompt.Text = any ? string.Join(" + ", new[] { held.Ctrl ? "Ctrl" : null, held.Alt ? "Alt" : null, held.Shift ? "Shift" : null, held.Win ? "Win" : null }.Where(k => k != null)) + " +" : Strings.Get("Shortcut.Prompt");
            _prompt.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Accent");
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!_recording)
            {
                e.Handled = e.IsRepeat && e.Key == _pressed; // still held after it was taken: it must not click the button
                return;
            }
            e.Handled = true;
            _pressed = e.Key;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            Shortcut now = Held();
            if (!now.HasModifier && key == Key.Escape)
            {
                SetRecording(false);
                return;
            }
            if (!now.HasModifier && (key == Key.Back || key == Key.Delete))
            {
                Save(Shortcut.None);
                return;
            }
            Take(now, KeyInterop.VirtualKeyFromKey(key));
        }

        /// <summary>Esc answers the question, instead of closing the dialog around it.</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _asked != null)
            {
                e.Handled = true;
                Dismiss();
            }
            base.OnKeyDown(e);
        }

        private void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (!_recording)
            {
                return;
            }
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            // Windows reports Print Screen only when it goes up.
            Take(Held(), key == Key.Snapshot ? Shortcut.PrintScreen : 0);
        }

        private void Take(Shortcut held, int key)
        {
            if (key == 0 || Shortcut.IsModifierKey(key))
            {
                Prompt(held);
                return;
            }
            held.Key = key;
            if (!_slot.Accepts(held))
            {
                Prompt(null);
                Say(Strings.Get(_slot.Tool.HasValue ? "Shortcut.Invalid.Tool" : "Shortcut.Invalid"), warning: true);
                return;
            }
            Offer(held);
        }

        /// <summary>Takes the shortcut if it is free; otherwise says what would lose it, and asks.</summary>
        internal void Offer(Shortcut shortcut)
        {
            if (_slot.Rivals(_controller.Settings.Current, shortcut).Count == 0)
            {
                Save(shortcut);
                return;
            }
            _asked = shortcut;
            Done();
        }

        private void Dismiss()
        {
            if (_asked != null)
            {
                _asked = null;
                Refresh();
            }
        }

        private void Ask(bool ask)
        {
            if (ask == (_question.Visibility == Visibility.Visible))
            {
                return;
            }
            if (_question.IsKeyboardFocusWithin)
            {
                _button.Focus(); // the answer is about to disappear
            }
            _question.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
            if (ask)
            {
                Theme.Enter(_question);
            }
        }

        private void Save(Shortcut shortcut)
        {
            _asked = null;
            _controller.Settings.Update(s => _slot.Assign(s, shortcut));
            Done();
        }

        private void Done()
        {
            if (_recording)
            {
                SetRecording(false);
            }
            else
            {
                Refresh();
            }
        }

        private void Say(string text, bool warning)
        {
            _hint.Text = text;
            _hint.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            _hint.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Brush.Warning" : "Brush.Text.Tertiary");
        }

        private static Shortcut Held()
        {
            ModifierKeys held = Keyboard.Modifiers;
            return new Shortcut
            {
                Ctrl = (held & ModifierKeys.Control) != 0,
                Alt = (held & ModifierKeys.Alt) != 0,
                Shift = (held & ModifierKeys.Shift) != 0,
                Win = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin),
            };
        }
    }
}
