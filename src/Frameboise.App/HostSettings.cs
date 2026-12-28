using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using Frameboise.Core;
using Frameboise.Export;

namespace Frameboise.App
{
    [DataContract]
    internal sealed class WindowPlacement
    {
        [DataMember(Name = "left")] public double Left { get; set; }

        [DataMember(Name = "top")] public double Top { get; set; }

        [DataMember(Name = "width")] public double Width { get; set; }

        [DataMember(Name = "height")] public double Height { get; set; }

        [DataMember(Name = "maximized")] public bool Maximized { get; set; }
    }

    [DataContract]
    internal sealed class HostOptions
    {
        public HostOptions() => KeepRunning = true;

        /// <summary>The name the module looks for in its host's settings. Null until chosen: the language of Windows.</summary>
        [DataMember(Name = "language")] public string Language { get; set; }

        [DataMember(Name = "keepRunning")] public bool KeepRunning { get; set; }

        /// <summary>Closing the window for the first time says that the app is still there.</summary>
        [DataMember(Name = "hintShown")] public bool HintShown { get; set; }

        /// <summary>Replace, never mutate.</summary>
        [DataMember(Name = "window")] public WindowPlacement Window { get; set; }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context) => KeepRunning = true;

        public HostOptions Clone() => (HostOptions)MemberwiseClone();
    }

    /// <summary>
    /// The app's own settings.json; the module keeps its own. Written off the UI thread, atomically, with the previous
    /// file as .bak, which is used if the main one is ever unreadable. UI thread, except for the writing.
    /// </summary>
    internal sealed class HostSettings
    {
        private readonly string _path;
        private Task _writing = Task.CompletedTask;

        public HostSettings(string folder) => _path = Path.Combine(folder, "settings.json");

        /// <summary>Never mutate it, use <see cref="Update"/>.</summary>
        public HostOptions Current { get; private set; } = new HostOptions();

        public void Load() => Current = TryRead(_path) ?? TryRead(_path + ".bak") ?? new HostOptions();

        public void Update(Action<HostOptions> change)
        {
            HostOptions next = Current.Clone();
            change(next);
            Current = next;
            _writing = _writing.ContinueWith(t => Write(next), TaskScheduler.Default); // one after the other: the newest ends up on the disk
        }

        /// <summary>Waits for what is being written.</summary>
        public void Flush() => _writing.Wait();

        private void Write(HostOptions options)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                string temp = _path + ".tmp";
                using (FileStream stream = File.Create(temp))
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, new UTF8Encoding(false), ownsStream: false, indent: true))
                {
                    new DataContractJsonSerializer(typeof(HostOptions)).WriteObject(writer, options);
                }
                FileMover.Place(temp, _path, _path + ".bak");
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Could not save the app's settings", ex);
            }
        }

        private static HostOptions TryRead(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                using (FileStream stream = File.OpenRead(path))
                {
                    return (HostOptions)new DataContractJsonSerializer(typeof(HostOptions)).ReadObject(stream);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException)
            {
                Diagnostics.Log?.Warn("Ignoring unreadable " + Path.GetFileName(path) + ": " + ex.Message);
                return null;
            }
        }
    }
}
