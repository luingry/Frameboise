using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Frameboise.Core
{
    public enum GameMode
    {
        /// <summary>The usual area picker, also over full-screen games.</summary>
        ChooseArea = 0,

        /// <summary>In a full-screen Direct3D game, take the whole monitor at once, with no window over the game.</summary>
        WholeScreen = 1,
    }

    public enum RecordingQuality
    {
        Balanced = 0,
        High = 1,
    }

    [DataContract]
    public sealed class FrameboiseSettings
    {
        public const int MaxRecentColors = 8;

        public static readonly int[] VideoRates = { 30, 60 };

        /// <summary>The rates a GIF, whose delays are whole hundredths of a second, plays exactly.</summary>
        public static readonly int[] GifRates = { 10, 20, 25 };

        public FrameboiseSettings()
        {
            ApplyDefaults();
        }

        [DataMember] public Shortcut Screenshot { get; set; }

        [DataMember] public Shortcut Scroll { get; set; }

        [DataMember] public Shortcut Video { get; set; }

        [DataMember] public Shortcut Gif { get; set; }

        /// <summary>One per <see cref="ToolKind"/>, by its number. They only work in the editor. Replace, never mutate.</summary>
        [DataMember] public Shortcut[] ToolShortcuts { get; set; }

        /// <summary>Ask UI Automation for the elements under the pointer.</summary>
        [DataMember] public bool RecognizeElements { get; set; }

        [DataMember] public GameMode Games { get; set; }

        /// <summary>Copying or saving finishes the screenshot.</summary>
        [DataMember] public bool CloseAfterCopy { get; set; }

        /// <summary>Where screenshots, videos and GIFs go; null is Videos\Frameboise.</summary>
        [DataMember] public string SaveFolder { get; set; }

        /// <summary>
        /// On, files go to <see cref="SaveFolder"/> without asking: a recording when it ends, a screenshot when Save
        /// is used. Off, each one asks where.
        /// </summary>
        [DataMember] public bool AutoSave { get; set; }

        /// <summary>Last folder chosen in the save dialog; null is <see cref="SaveFolder"/>.</summary>
        [DataMember] public string ImageFolder { get; set; }

        [DataMember] public int VideoRate { get; set; }

        [DataMember] public RecordingQuality Quality { get; set; }

        [DataMember] public bool Hevc { get; set; }

        [DataMember] public bool ShowPointer { get; set; }

        [DataMember] public bool SystemSound { get; set; }

        [DataMember] public bool Microphone { get; set; }

        [DataMember] public bool Countdown { get; set; }

        [DataMember] public int GifRate { get; set; }

        /// <summary>Record GIFs at the area's own size instead of at most 960 px wide.</summary>
        [DataMember] public bool GifOriginalSize { get; set; }

        [DataMember] public bool GifDithering { get; set; }

        /// <summary>One style per <see cref="ToolKind"/>, by its number. Replace, never mutate.</summary>
        [DataMember] public ToolStyle[] Tools { get; set; }

        /// <summary>Most recent first, #AARRGGBB. Replace, never mutate.</summary>
        [DataMember] public string[] RecentColors { get; set; }

        public string EffectiveSaveFolder => string.IsNullOrEmpty(SaveFolder) ? DefaultSaveFolder : SaveFolder;

        public string EffectiveImageFolder => string.IsNullOrEmpty(ImageFolder) ? EffectiveSaveFolder : ImageFolder;

        public static string DefaultSaveFolder
        {
            get
            {
                string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                if (string.IsNullOrEmpty(videos))
                {
                    videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
                }
                return Path.Combine(videos, "Frameboise");
            }
        }

        public ToolStyle StyleOf(ToolKind tool) => Tools[(int)tool];

        public Shortcut ShortcutOf(CaptureKind kind) => kind == CaptureKind.Video ? Video : kind == CaptureKind.Gif ? Gif : kind == CaptureKind.Scroll ? Scroll : Screenshot;

        public void SetShortcut(CaptureKind kind, Shortcut shortcut)
        {
            switch (kind)
            {
                case CaptureKind.Video:
                    Video = shortcut;
                    break;
                case CaptureKind.Gif:
                    Gif = shortcut;
                    break;
                case CaptureKind.Scroll:
                    Scroll = shortcut;
                    break;
                default:
                    Screenshot = shortcut;
                    break;
            }
        }

        public Shortcut ShortcutOf(ToolKind tool) => ToolShortcuts[(int)tool];

        public void SetShortcut(ToolKind tool, Shortcut shortcut) =>
            ToolShortcuts = ToolShortcuts.Select((s, i) => i == (int)tool ? shortcut : s).ToArray();

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context) => ApplyDefaults();

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context) => Normalize();

        private void ApplyDefaults()
        {
            Screenshot = Shortcut.DefaultScreenshot;
            Scroll = Shortcut.DefaultScroll;
            Video = Shortcut.DefaultVideo;
            Gif = Shortcut.DefaultGif;
            ToolShortcuts = DefaultToolShortcuts();
            RecognizeElements = true;
            CloseAfterCopy = true;
            AutoSave = true;
            Games = GameMode.ChooseArea;
            VideoRate = 60;
            Quality = RecordingQuality.Balanced;
            ShowPointer = true;
            SystemSound = true;
            GifRate = 20;
            Tools = DefaultTools();
            RecentColors = Array.Empty<string>();
        }

        private static ToolStyle[] DefaultTools() =>
            Enum.GetValues(typeof(ToolKind)).Cast<ToolKind>().OrderBy(t => (int)t).Select(ToolStyle.DefaultFor).ToArray();

        internal static Shortcut[] DefaultToolShortcuts() =>
            Enum.GetValues(typeof(ToolKind)).Cast<ToolKind>().OrderBy(t => (int)t).Select(Shortcut.DefaultFor).ToArray();

        public void Normalize()
        {
            Screenshot = Usable(Screenshot, Shortcut.DefaultScreenshot);
            Scroll = Usable(Scroll, Shortcut.DefaultScroll);
            Video = Usable(Video, Shortcut.DefaultVideo);
            Gif = Usable(Gif, Shortcut.DefaultGif);
            ToolShortcuts = UsableForTools(ToolShortcuts ?? Array.Empty<Shortcut>());
            Games = Enum.IsDefined(typeof(GameMode), Games) ? Games : GameMode.ChooseArea;
            Quality = Enum.IsDefined(typeof(RecordingQuality), Quality) ? Quality : RecordingQuality.Balanced;
            VideoRate = VideoRates.Contains(VideoRate) ? VideoRate : 60;
            GifRate = GifRates.Contains(GifRate) ? GifRate : 20;
            ToolStyle[] defaults = DefaultTools();
            ToolStyle[] stored = Tools ?? Array.Empty<ToolStyle>();
            Tools = defaults.Select((d, i) => i < stored.Length && stored[i] != null ? stored[i].Normalized((ToolKind)i) : d).ToArray();
            RecentColors = (RecentColors ?? Array.Empty<string>()).Where(c => ToolStyle.TryParse(c, out _)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxRecentColors).ToArray();
        }

        /// <summary>An empty shortcut is a choice (turned off); an invalid one is damage and falls back.</summary>
        private static Shortcut Usable(Shortcut shortcut, Shortcut fallback) =>
            shortcut == null || (!shortcut.IsEmpty && !shortcut.IsValid) ? fallback : shortcut;

        /// <summary>The same for the tools. Of two with one shortcut, the first keeps it.</summary>
        private static Shortcut[] UsableForTools(Shortcut[] stored)
        {
            Shortcut[] usable = DefaultToolShortcuts();
            for (int i = 0; i < usable.Length; i++)
            {
                if (i < stored.Length && stored[i] != null && (stored[i].IsEmpty || stored[i].IsValidInEditor))
                {
                    usable[i] = stored[i];
                }
                if (usable.Take(i).Any(s => !s.IsEmpty && s.SameAs(usable[i])))
                {
                    usable[i] = Shortcut.None;
                }
            }
            return usable;
        }

        public FrameboiseSettings Clone()
        {
            var copy = (FrameboiseSettings)MemberwiseClone();
            copy.Screenshot = Screenshot?.Clone();
            copy.Scroll = Scroll?.Clone();
            copy.Video = Video?.Clone();
            copy.Gif = Gif?.Clone();
            return copy;
        }
    }

    /// <summary>What a shortcut captures.</summary>
    public enum CaptureKind
    {
        Screenshot = 0,
        Video = 1,
        Gif = 2,

        /// <summary>A screenshot of everything an area scrolls through.</summary>
        Scroll = 3,
    }

    public static class CaptureKinds
    {
        /// <summary>In the order they are shown.</summary>
        public static readonly CaptureKind[] All = { CaptureKind.Screenshot, CaptureKind.Scroll, CaptureKind.Video, CaptureKind.Gif };

        public static bool IsRecording(this CaptureKind kind) => kind == CaptureKind.Video || kind == CaptureKind.Gif;
    }

    /// <summary>
    /// settings.json in the module data folder. Writes are atomic (temp file + replace) and keep the previous
    /// file as settings.json.bak, which is used if the main file is ever unreadable. A file that is only held or
    /// refused for now is never replaced: changes wait until it was read.
    /// </summary>
    public sealed class SettingsStore
    {
        private const int ReadAttempts = 6;
        private const int ReadPauseMs = 50;
        private readonly string _path;
        private readonly object _gate = new object();
        private readonly object _saveGate = new object();
        private FrameboiseSettings _current = new FrameboiseSettings();
        private FrameboiseSettings _saved;
        private List<Action<FrameboiseSettings>> _waiting; // changes made while the file cannot be read; null once it was

        /// <param name="dataDirectory">Null keeps the settings in memory only (snapshots and tests).</param>
        public SettingsStore(string dataDirectory)
        {
            _path = dataDirectory == null ? null : Path.Combine(dataDirectory, "settings.json");
        }

        /// <summary>Raised on the thread that called <see cref="Update"/>.</summary>
        public event Action<FrameboiseSettings> Changed;

        /// <summary>Snapshot; never mutate it, use <see cref="Update"/>.</summary>
        public FrameboiseSettings Current
        {
            get
            {
                lock (_gate)
                {
                    return _current;
                }
            }
        }

        public void Load()
        {
            FrameboiseSettings loaded = Read(out bool held);
            for (int attempt = 1; held && attempt < ReadAttempts; attempt++)
            {
                System.Threading.Thread.Sleep(ReadPauseMs); // an antivirus or a backup lets go in a moment
                loaded = Read(out held);
            }
            lock (_saveGate)
            {
                lock (_gate)
                {
                    _current = loaded;
                    _waiting = held ? new List<Action<FrameboiseSettings>>() : null;
                }
                _saved = loaded; // nothing to write until something changes
            }
        }

        public void Update(Action<FrameboiseSettings> change)
        {
            FrameboiseSettings next;
            lock (_gate)
            {
                _waiting?.Add(change);
                if (!TryCatchUp())
                {
                    FrameboiseSettings changed = _current.Clone();
                    change(changed);
                    changed.Normalize();
                    _current = changed;
                }
                next = _current;
            }
            // Disk work off the caller's (UI) thread; writes are serialized and the newest snapshot wins.
            System.Threading.Tasks.Task.Run(() => Save(next));
            Changed?.Invoke(next);
        }

        /// <summary>Synchronous save, for tests and shutdown.</summary>
        public void Flush()
        {
            lock (_gate)
            {
                if (_waiting?.Count > 0)
                {
                    TryCatchUp();
                }
            }
            Save(Current);
        }

        /// <summary>The file could not be read before: when it can be now, the changes made since go on top of it.</summary>
        private bool TryCatchUp()
        {
            if (_waiting == null)
            {
                return false;
            }
            FrameboiseSettings read = Read(out bool held);
            if (held)
            {
                return false;
            }
            _waiting.ForEach(change => change(read));
            read.Normalize();
            _current = read;
            _waiting = null;
            return true;
        }

        private void Save(FrameboiseSettings settings)
        {
            if (_path == null)
            {
                return;
            }
            lock (_saveGate)
            {
                if (!ReferenceEquals(settings, Current) || ReferenceEquals(settings, _saved))
                {
                    return; // a newer snapshot is queued behind us, or this one is already on disk
                }
                lock (_gate)
                {
                    if (_waiting != null)
                    {
                        Diagnostics.Log?.Warn("Settings not saved: the file there could not be read yet");
                        return;
                    }
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    string temp = _path + ".tmp";
                    File.WriteAllText(temp, Serialize(settings), new UTF8Encoding(false));
                    Export.FileMover.Place(temp, _path, _path + ".bak");
                    _saved = settings;
                }
                catch (Exception ex)
                {
                    Diagnostics.Log?.Error("Could not save settings", ex);
                }
            }
        }

        public static string Serialize(FrameboiseSettings settings)
        {
            var serializer = new DataContractJsonSerializer(typeof(FrameboiseSettings));
            using (var stream = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, ownsStream: false, indent: true))
                {
                    serializer.WriteObject(writer, settings);
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        public static FrameboiseSettings Deserialize(string json)
        {
            var serializer = new DataContractJsonSerializer(typeof(FrameboiseSettings));
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                return (FrameboiseSettings)serializer.ReadObject(stream);
            }
        }

        /// <summary>The file, else its backup, else the defaults.</summary>
        /// <param name="held">One of them is there but cannot be read now, so this may not be what the user has.</param>
        private FrameboiseSettings Read(out bool held)
        {
            held = false;
            FrameboiseSettings read = _path == null ? null : TryRead(_path, ref held) ?? TryRead(_path + ".bak", ref held);
            read = read ?? new FrameboiseSettings();
            read.Normalize();
            return read;
        }

        private static FrameboiseSettings TryRead(string path, ref bool held)
        {
            try
            {
                return Deserialize(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Diagnostics.Log?.Warn("Could not read " + Path.GetFileName(path) + " for now: " + ex.Message);
                held = true;
                return null;
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Warn("Ignoring unreadable " + Path.GetFileName(path) + ": " + ex.Message);
                return null;
            }
        }
    }
}
