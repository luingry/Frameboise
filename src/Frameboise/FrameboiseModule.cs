using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Frameboise.Core;
using Frameboise.Recording;
using Frameboise.Views;
using SwissTechKnife.Sdk;
using SdkUi = SwissTechKnife.Sdk.Ui;

namespace Frameboise
{
    /// <summary>
    /// SwissTechKnife entry point. Starts with the host (<c>"activation": "startup"</c>) so the shortcuts work with
    /// the host window closed; the page, the settings and the editor are created only when used.
    /// </summary>
    public sealed class FrameboiseModule : IBackgroundModule, IModuleSettings, IModuleTrayMenu
    {
        private const int LogTimeoutMs = 500;
        private LogFile _log;
        private SettingsStore _settings;
        private CaptureController _controller;

        internal CaptureController Controller => _controller;

        public void Initialize(IModuleContext context)
        {
            // Frameboise.exe has this same log already.
            _log = context.Log as LogFile ?? new LogFile(context.Log, context.DataDirectory == null ? null : Path.Combine(context.DataDirectory, "logs"));
            Diagnostics.Log = _log;
            _log.Detail("Frameboise " + context.ModuleVersion + " in SwissTechKnife " + context.HostVersion);
            Strings.UseHostLanguage(context.DataDirectory);
            _settings = new SettingsStore(context.DataDirectory);
            _settings.Load(); // a few KB, and the shortcuts depend on it
            _controller = new CaptureController(context, _settings);
        }

        public void Start() => _controller.Start();

        public void Stop() => _controller.Stop();

        public FrameworkElement CreateView() => new HomeView(_controller);

        public FrameworkElement CreateSettingsView() => new SettingsView(_controller);

        public IEnumerable<Control> CreateTrayMenuItems()
        {
            bool recording = _controller.IsRecording;
            yield return Item("Tray.Screenshot", 0xE722, () => _controller.CaptureFromMenu(CaptureKind.Screenshot));
            yield return Item("Tray.Scroll", 0xE74B, () => _controller.CaptureFromMenu(CaptureKind.Scroll));
            if (recording)
            {
                yield return Item("Tray.Stop", 0xE71A, () => _controller.Capture(CaptureKind.Video));
            }
            else
            {
                yield return Item("Tray.Video", 0xE714, () => _controller.CaptureFromMenu(CaptureKind.Video));
                yield return Item("Tray.Gif", 0xE8B2, () => _controller.CaptureFromMenu(CaptureKind.Gif));
            }
            yield return new Separator();
            yield return Item("Tray.Folder", 0xE838, () => RecentRecordings.OpenFolder(_settings.Current.EffectiveSaveFolder));
        }

        public void Dispose()
        {
            _controller?.Dispose();
            _controller = null;
            _settings?.Flush();
            _log?.Flush(LogTimeoutMs);
        }

        private static MenuItem Item(string key, int glyph, System.Action action)
        {
            var item = new MenuItem { Header = Strings.Get(key) };
            SdkUi.SetIcon(item, char.ConvertFromUtf32(glyph));
            item.Click += (s, e) => action();
            return item;
        }
    }
}
