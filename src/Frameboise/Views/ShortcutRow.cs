using System;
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
    /// <summary>One configurable shortcut: click the keycaps, press the new combination.</summary>
    internal sealed class ShortcutRow : StackPanel
    {
        private readonly CaptureController _controller;
        private readonly CaptureKind _kind;
        private readonly TextBlock _hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        private readonly Keycaps _keys = new Keycaps { CapBrushKey = "Brush.Surface4" };
        private readonly TextBlock _prompt = new TextBlock { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 4, 8, 4) };
        private readonly Button _button = new Button { Padding = new Thickness(6, 4, 6, 4) };
        private readonly Button _reset = new Button { HorizontalAlignment = HorizontalAlignment.Right };
        private readonly Button _windows = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        private bool _recording;

        public ShortcutRow(CaptureController controller, CaptureKind kind)
        {
            _controller = controller;
            _kind = kind;
            Margin = new Thickness(0, 12, 0, 0);
            _hint.SetResourceReference(StyleProperty, "Text.Caption");
            _prompt.SetResourceReference(StyleProperty, "Text.BodyStrong");
            _button.SetResourceReference(StyleProperty, "Button.Ghost");
            _reset.SetResourceReference(StyleProperty, "Button.Ghost");
            _windows.SetResourceReference(StyleProperty, "Button.Secondary");

            var title = new TextBlock { Text = Strings.Get("Capture." + kind) };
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
            row.Children.Add(texts);
            Grid.SetColumn(_button, 1);
            row.Children.Add(_button);
            Children.Add(row);
            Children.Add(_windows);
            Children.Add(_reset);

            _reset.Content = Strings.Format("Shortcut.Reset", Default);
            _reset.Click += (s, e) => Save(Default);
            _windows.Content = Strings.Get("Shortcut.Windows.Open");
            _windows.Click += (s, e) => Launcher.Open("ms-settings:easeofaccess-keyboard");
            _button.Click += (s, e) => SetRecording(!_recording);
            _button.PreviewKeyDown += OnKeyDown;
            _button.PreviewKeyUp += OnKeyUp;
            _button.LostKeyboardFocus += (s, e) => SetRecording(false);
            Unloaded += (s, e) => SetRecording(false);
            Refresh();
        }

        private Shortcut Default => new FrameboiseSettings().ShortcutOf(_kind);

        public void Refresh()
        {
            if (_recording)
            {
                return;
            }
            Shortcut shortcut = _controller.Settings.Current.ShortcutOf(_kind);
            _keys.Shortcut = shortcut;
            _keys.Visibility = shortcut.IsEmpty ? Visibility.Hidden : Visibility.Visible;
            _prompt.Text = shortcut.IsEmpty ? Strings.Get("Shortcut.None") : string.Empty;
            _prompt.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
            _reset.Visibility = shortcut.SameAs(Default) ? Visibility.Collapsed : Visibility.Visible;
            _windows.Visibility = shortcut.IsPlainPrintScreen ? Visibility.Visible : Visibility.Collapsed;
            HotkeyState state = _controller.StateOf(_kind);
            if (shortcut.IsPlainPrintScreen)
            {
                Say("Shortcut.Windows", warning: true);
            }
            else if (state == HotkeyState.Taken || state == HotkeyState.Failed)
            {
                Say("Shortcut.Taken", warning: true);
            }
            else
            {
                Say("Shortcut.Hint." + _kind, warning: false);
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
                Prompt(null);
                Say("Shortcut.Press", warning: false);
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
                return;
            }
            e.Handled = true;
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
            if (!held.IsValid)
            {
                Prompt(null);
                Say("Shortcut.Invalid", warning: true);
                return;
            }
            FrameboiseSettings settings = _controller.Settings.Current;
            foreach (CaptureKind other in CaptureKinds.All)
            {
                if (other != _kind && settings.ShortcutOf(other).SameAs(held))
                {
                    Prompt(null);
                    _hint.Text = Strings.Format("Shortcut.Used", Strings.Get("Capture." + other));
                    _hint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Warning");
                    return;
                }
            }
            Save(held);
        }

        private void Save(Shortcut shortcut)
        {
            _controller.Settings.Update(s => s.SetShortcut(_kind, shortcut.Clone()));
            if (_recording)
            {
                SetRecording(false);
            }
            else
            {
                Refresh();
            }
        }

        private void Say(string key, bool warning)
        {
            _hint.Text = Strings.Get(key);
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
