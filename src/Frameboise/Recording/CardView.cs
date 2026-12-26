using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Ui;

namespace Frameboise.Recording
{
    /// <summary>What to do with a finished recording. Leaves by itself after a while, never under the pointer.</summary>
    internal sealed class CardView : Border
    {
        private readonly Border _picture;
        private readonly TextBlock _name;
        private readonly TextBlock _details;
        private readonly string _info;
        private readonly Button _main;
        private readonly List<UIElement> _whenSaved = new List<UIElement>();
        private readonly List<UIElement> _whenNot = new List<UIElement>();
        private readonly DispatcherTimer _timer;
        private bool _saved;
        private bool _confirming;

        /// <param name="saved">The file is where it belongs; otherwise the card asks for a place, and waits for it.</param>
        public CardView(string path, string details, string note, bool saved = true)
        {
            _info = details;
            Resources.MergedDictionaries.Add(Theme.Resources);
            Width = Theme.Number("Record.CardWidth");
            Background = Theme.Brush("Brush.Surface2");
            Padding = new Thickness(12);
            var stack = new StackPanel();
            var stage = new Grid { Height = Theme.Number("Record.ThumbHeight") };
            stage.Children.Add(new Border { Background = Theme.Brush("Brush.Surface3"), CornerRadius = Theme.Get<CornerRadius>("Radius.Md") });
            stage.Children.Add(new IconView { Icon = path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? "Icon.Gif" : "Icon.Video", Width = 32, Height = 32, Foreground = Theme.Brush("Brush.Text.Tertiary") });
            _picture = new Border { CornerRadius = Theme.Get<CornerRadius>("Radius.Md"), Opacity = 0, Cursor = System.Windows.Input.Cursors.Hand };
            _picture.MouseLeftButtonUp += (s, e) => OpenRequested?.Invoke();
            stage.Children.Add(_picture);
            stack.Children.Add(stage);
            _name = new TextBlock { Text = Path.GetFileName(path), Style = Theme.Get<Style>("Text.BodyStrong"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 12, 4, 0) };
            stack.Children.Add(_name);
            _details = new TextBlock { Text = details, Style = Theme.Get<Style>("Text.Caption"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 2, 4, 0) };
            stack.Children.Add(_details);
            if (note != null)
            {
                stack.Children.Add(new TextBlock { Text = note, Style = Theme.Get<Style>("Text.Caption"), Foreground = Theme.Brush("Brush.Warning"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6, 4, 0) });
            }

            var actions = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            _main = new Button { Style = Theme.Get<Style>("Button.Primary") };
            _main.Click += (s, e) => (_saved ? OpenRequested : SaveRequested)?.Invoke();
            left.Children.Add(_main);
            Button open = Icon("Icon.Open", "Card.Open", () => OpenRequested?.Invoke(), 8);
            Button folder = Icon("Icon.Folder", "Card.Folder", () => FolderRequested?.Invoke(), 8);
            Button copy = Icon("Icon.Copy", "Card.Copy", () => CopyRequested?.Invoke(), 0);
            Button saveAs = Icon("Icon.Save", "Card.SaveAs", () => SaveRequested?.Invoke(), 0);
            Button delete = Icon("Icon.Trash", "Card.Delete", () => Confirm("Card.Delete.Confirm"), 0);
            foreach (Button button in new[] { open, folder, copy, saveAs, delete })
            {
                left.Children.Add(button);
            }
            _whenNot.Add(open);
            _whenSaved.AddRange(new[] { folder, saveAs, delete });
            actions.Children.Add(left);
            Button close = Icon("Icon.Close", "Window.Close", OnClose, 0);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            actions.Children.Add(close);
            delete.MouseLeave += (s, e) => Unconfirm();
            close.MouseLeave += (s, e) => Unconfirm();
            stack.Children.Add(actions);
            Child = stack;
            SetSaved(saved);

            _timer = new DispatcherTimer { Interval = Theme.Get<Duration>("Motion.Card").TimeSpan };
            _timer.Tick += (s, e) =>
            {
                _timer.Stop();
                Dismissed?.Invoke();
            };
            MouseEnter += (s, e) => _timer.Stop();
            MouseLeave += (s, e) => Begin();
            Unloaded += (s, e) => _timer.Stop();
        }

        public bool IsSaved => _saved;

        public event Action OpenRequested;

        /// <summary>Show the file in its folder.</summary>
        public event Action FolderRequested;

        public event Action CopyRequested;

        public event Action SaveRequested;

        public event Action DeleteRequested;

        public event Action Dismissed;

        /// <summary>Counts down to leaving; a recording that was not saved waits.</summary>
        public void Begin()
        {
            if (_saved)
            {
                _timer.Start();
            }
        }

        public void SetSaved(bool saved)
        {
            _saved = saved;
            _confirming = false;
            _main.Content = Strings.Get(saved ? "Card.Open" : "Card.Save");
            _whenSaved.ForEach(b => b.Visibility = saved ? Visibility.Visible : Visibility.Collapsed);
            _whenNot.ForEach(b => b.Visibility = saved ? Visibility.Collapsed : Visibility.Visible);
            Idle();
        }

        public void SetPicture(BitmapSource image)
        {
            if (image != null)
            {
                _picture.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                Theme.Fade(_picture, 1);
            }
        }

        public void SetMessage(string text)
        {
            _details.Text = text;
            _details.Foreground = Theme.Brush(_confirming ? "Brush.Danger" : "Brush.Text.Secondary");
        }

        public void SetName(string path) => _name.Text = Path.GetFileName(path);

        private void Idle() => SetMessage(_saved ? _info : Strings.Get("Card.Unsaved"));

        private void OnClose()
        {
            if (_saved)
            {
                Dismissed?.Invoke();
            }
            else
            {
                Confirm("Card.Discard.Confirm");
            }
        }

        /// <summary>The first click asks, the second one deletes.</summary>
        private void Confirm(string question)
        {
            if (_confirming)
            {
                DeleteRequested?.Invoke();
                return;
            }
            _confirming = true;
            SetMessage(Strings.Get(question));
        }

        private void Unconfirm()
        {
            if (_confirming)
            {
                _confirming = false;
                Idle();
            }
        }

        private static Button Icon(string icon, string name, Action action, double gap)
        {
            var button = new Button { Style = Theme.Get<Style>("Fb.IconButton"), Content = new IconView { Icon = icon }, ToolTip = Strings.Get(name), Margin = new Thickness(gap, 0, 0, 0) };
            AutomationProperties.SetName(button, Strings.Get(name));
            button.Click += (s, e) => action();
            return button;
        }
    }
}
