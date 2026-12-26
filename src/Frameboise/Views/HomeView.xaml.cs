using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Frameboise.Core;
using Frameboise.Native;
using Frameboise.Recording;
using Frameboise.Ui;
using SwissTechKnife.Sdk;

namespace Frameboise.Views
{
    /// <summary>The module page: the four captures and the latest recordings.</summary>
    public partial class HomeView : IModuleViewLifecycle
    {
        private readonly CaptureController _controller;
        private readonly Dictionary<CaptureKind, ActionCard> _cards = new Dictionary<CaptureKind, ActionCard>();
        private bool _shown;

        public HomeView(CaptureController controller)
        {
            _controller = controller;
            Resources.MergedDictionaries.Add(Theme.Resources);
            InitializeComponent();
            foreach (CaptureKind kind in CaptureKinds.All)
            {
                CaptureKind chosen = kind;
                var card = new ActionCard(kind);
                card.Click += (s, e) => _controller.CaptureFromMenu(chosen);
                _cards[kind] = card;
                Actions.Children.Add(card);
            }
            FolderButton.Click += (s, e) => RecentRecordings.OpenFolder(_controller.Settings.Current.EffectiveSaveFolder);
            controller.StatusChanged += Refresh;
            controller.RecordingsChanged += () => Reload();
            controller.Settings.Changed += s => Reload();
            Refresh();
        }

        /// <summary>Also catches files that came or went outside the module, with nobody watching the folder.</summary>
        public void OnViewShown()
        {
            _shown = true;
            Dispatcher.BeginInvoke(new Action(Reload), DispatcherPriority.ContextIdle);
        }

        public void OnViewHidden() => _shown = false;

        internal async void Reload()
        {
            if (!_shown)
            {
                return;
            }
            string folder = _controller.Settings.Current.EffectiveSaveFolder;
            IReadOnlyList<RecentRecording> found = await RecentRecordings.LoadAsync(folder);
            Show(found, folder);
        }

        internal void Show(IReadOnlyList<RecentRecording> recordings, string folder)
        {
            Recent.ItemsSource = recordings;
            EmptyFolder.Text = Strings.Format("Home.Empty.Folder", folder);
            Empty.Visibility = recordings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Refresh()
        {
            FrameboiseSettings settings = _controller.Settings.Current;
            foreach (KeyValuePair<CaptureKind, ActionCard> card in _cards)
            {
                card.Value.Update(settings.ShortcutOf(card.Key), _controller.StateOf(card.Key), _controller.IsRecording);
            }
        }

        private void OnOpenRecent(object sender, RoutedEventArgs e) => Launcher.Open(((RecentRecording)((FrameworkElement)sender).DataContext).Path);

        /// <summary>A row of its own: icon, name and one line, shortcut.</summary>
        private sealed class ActionCard : Button
        {
            private readonly CaptureKind _kind;
            private readonly TextBlock _title = new TextBlock { Style = Theme.Get<Style>("Text.Subtitle"), TextWrapping = TextWrapping.Wrap };
            private readonly TextBlock _text = new TextBlock { Style = Theme.Get<Style>("Text.Caption"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            private readonly Keycaps _keys = new Keycaps { VerticalAlignment = VerticalAlignment.Center };
            private readonly IconView _icon = new IconView { Width = 22, Height = 22 };

            public ActionCard(CaptureKind kind)
            {
                _kind = kind;
                Style = Theme.Get<Style>("Fb.Action");
                Margin = new Thickness(0, 8, 0, 0);
                var badge = new Grid { Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Center };
                badge.Children.Add(new Border { CornerRadius = Theme.Get<CornerRadius>("Radius.Md"), Background = Theme.Brush("Brush.Accent.Soft") });
                _icon.Foreground = Theme.Brush("Brush.Accent");
                badge.Children.Add(_icon);
                var words = new StackPanel { Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(_title);
                words.Children.Add(_text);
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(words, 1);
                Grid.SetColumn(_keys, 2);
                row.Children.Add(badge);
                row.Children.Add(words);
                row.Children.Add(_keys);
                Content = row;
            }

            public void Update(Shortcut shortcut, HotkeyState state, bool recording)
            {
                bool stops = recording && _kind.IsRecording();
                _icon.Icon = stops ? "Icon.Stop" : "Icon." + _kind;
                _title.Text = Strings.Get(stops ? "Capture.Stop" : "Capture." + _kind);
                bool blocked = state == HotkeyState.Taken || state == HotkeyState.Failed;
                _text.Text = Strings.Get(blocked ? "Home.Taken" : "Home.Action." + _kind);
                _text.Foreground = Theme.Brush(blocked ? "Brush.Warning" : "Brush.Text.Secondary");
                _keys.Shortcut = shortcut;
                AutomationProperties.SetName(this, _title.Text);
            }
        }
    }
}
