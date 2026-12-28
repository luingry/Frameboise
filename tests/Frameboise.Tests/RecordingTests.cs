using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Frameboise.Capture;
using Frameboise.Core;
using Frameboise.Recording;
using static Frameboise.Tests.Program;

namespace Frameboise.Tests
{
    internal static class RecordingTests
    {
        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["Recording: command line and quoting"] = Arguments,
            ["Recording: engine messages"] = Messages,
            ["Recording: every warning of the engine has a text"] = Warnings,
            ["Games: borderless and exclusive full screen both count"] = Games,
            ["Recording: controls never cover the area"] = Pill,
            ["Recording: a frame from the engine"] = Shot,
            ["Engine: missing executable is reported"] = MissingEngine,
            ["Engine: records an MP4 from a test pattern"] = () => Record(CaptureKind.Video, ".mp4"),
            ["Engine: records a GIF from a test pattern"] = () => Record(CaptureKind.Gif, ".gif"),
            ["Engine: pause, resume and discard leave nothing behind"] = Discard,
            ["Recording: the log tells how one went, also when it cannot start"] = Traces,
        };

        private static MonitorInfo Monitor(int number, PixelRect bounds) =>
            new MonitorInfo(@"\\.\DISPLAY" + number, bounds, new PixelRect(bounds.Left, bounds.Top, bounds.Width, bounds.Height - 48), 1, number == 1);

        private static readonly MonitorInfo Main = Monitor(1, new PixelRect(0, 0, 2560, 1440)), Second = Monitor(2, new PixelRect(-1920, 100, 1920, 1080));

        private static void Arguments()
        {
            var settings = new FrameboiseSettings { Microphone = true, Hevc = true };
            var request = new RecordRequest { Kind = CaptureKind.Video, Monitor = Second, Area = new PixelRect(-1900, 150, 640, 360), Path = @"C:\My Videos\a ""b"".mp4" };
            string line = request.Arguments(settings);
            string[] words = Split(line);
            string Value(string name) => words[Array.IndexOf(words, name) + 1];
            Equal("record", words[0], "verb");
            Equal(request.Path, Value("--out"), "path survives quoting");
            Equal(@"\\.\DISPLAY2", Value("--monitor"), "monitor");
            Equal("20,50,640,360", Value("--rect"), "relative to the monitor");
            Equal("both", Value("--audio"), "audio");
            Equal("hevc", Value("--codec"), "codec");
            Check(!words.Contains("--max-width"), "MP4 is never scaled");
            request.Kind = CaptureKind.Gif;
            words = Split(request.Arguments(settings));
            Equal("none", Value("--audio"), "a GIF is silent");
            Equal("h264", Value("--codec"), "and has no codec choice");
            Equal("960", Value("--max-width"), "limit");
            foreach (string word in new[] { "", "a b", @"C:\dir\", @"C:\my dir\", "say \"hi\"", @"back\\slash ""q"" \" })
            {
                Equal(word, Split("x " + RecordRequest.Quote(word))[1], "quoting " + word);
            }
        }

        private static string[] Split(string line)
        {
            IntPtr words = CommandLineToArgvW("engine.exe " + line, out int count);
            try
            {
                return Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(words, i * IntPtr.Size))).ToArray();
            }
            finally
            {
                LocalFree(words);
            }
        }

        private static void Messages()
        {
            EngineEvent progress = EngineEvent.Parse("{\"event\":\"progress\",\"ms\":1500,\"bytes\":2048,\"frames\":90,\"dropped\":1}");
            Check(progress.Name == "progress" && progress.Milliseconds == 1500 && progress.Bytes == 2048 && progress.Dropped == 1, "progress");
            Equal("C:\\é \"x\".mp4", EngineEvent.Parse("{\"event\":\"stopped\",\"path\":\"C:\\\\é \\\"x\\\".mp4\"}").Path, "escapes");
            Check(EngineEvent.Parse("not json") == null && EngineEvent.Parse(string.Empty) == null && EngineEvent.Parse("{\"event\":") == null, "noise is ignored");
            foreach (string code in new[] { "software_encoder", "audio_unavailable", "hdr", "hevc_unavailable" })
            {
                Check(Strings.Has("Warning." + code), "Warning." + code);
            }
            foreach (string code in new[] { "Error.engine_missing", "Error.disk_full", "Error.write_failed", "Error.folder", "Error.monitor_lost", "Error.Record", "Error.Cut", "Error.Capture" })
            {
                Check(Strings.Has(code), code);
            }
        }

        private static void Games()
        {
            Check(FullscreenState.IsFullScreen(2) && FullscreenState.IsFullScreen(3), "full screen");
            Check(!FullscreenState.IsFullScreen(1) && !FullscreenState.IsFullScreen(4) && !FullscreenState.IsFullScreen(5), "away, presentation, normal use");
        }

        private static void Warnings()
        {
            // Only of interest to the log: the recording is the same.
            var silent = new[] { "capture_fallback" };
            string source = string.Concat(Directory.GetFiles(Path.Combine(Repository, "engine", "src"), "*.rs").Select(File.ReadAllText));
            List<string> codes = Regex.Matches(source, @"warn\(\s*""([a-z_]+)""").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().Except(silent).ToList();
            Check(codes.Count >= 4, "codes found");
            foreach (string code in codes)
            {
                Check(Strings.Has("Warning." + code), code);
            }
        }

        private static void Pill()
        {
            const int W = 300, H = 48, Gap = 12;
            var both = new[] { Main, Second };
            PixelRect?[] places =
            {
                Place(new PixelRect(500, 300, 800, 400), Main, both),
                Place(new PixelRect(500, 900, 800, 500), Main, both),
                Place(new PixelRect(0, 700, 60, 60), Main, both),
                Place(new PixelRect(2500, 700, 60, 60), Main, both),
            };
            foreach (PixelRect? place in places)
            {
                Check(place.HasValue && Main.Work.Contains(place.Value), "on the same monitor: " + place);
            }
            Check(places[0].Value.Top == 712 && places[1].Value.Bottom == 888, "below, else above");
            Check(Second.Work.Contains(Place(Main.Bounds, Main, both).Value), "whole monitor: on the other one");
            Check(Place(Main.Bounds, Main, new[] { Main }) == null, "whole and only monitor: no pill");
            Check(Place(new PixelRect(0, 20, 2560, 1400), Main, new[] { Main }) == null, "visible in captures: no pill inside");

            PixelRect? Place(PixelRect area, MonitorInfo monitor, MonitorInfo[] monitors)
            {
                PixelRect? at = PillPlacement.Find(area, monitor, monitors, W, H, Gap, invisible: false);
                Check(at == null || at.Value.Intersect(area).IsEmpty, "covers the area: " + at);
                return at;
            }
        }

        private static void Shot()
        {
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream);
            writer.Write(new[] { (byte)'F', (byte)'B', (byte)'S', (byte)'1' });
            writer.Write(2560u);
            writer.Write(1440u);
            writer.Write(2560u * 4);
            var pixels = new byte[2560 * 1440 * 4];
            pixels[0] = 10;
            pixels[1] = 20;
            pixels[2] = 30;
            writer.Write(pixels);
            stream.Position = 0;
            using (FrozenScreen screen = Engine.ReadShot(stream, Main))
            {
                Check(screen.Image.PixelWidth == 2560 && screen.Image.PixelHeight == 1440, "size");
                var first = new byte[4];
                screen.Image.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), first, 4, 0);
                Check(first[0] == 10 && first[1] == 20 && first[2] == 30, "color");
            }
            stream.SetLength(1000);
            stream.Position = 0;
            Check(Engine.ReadShot(stream, Main) == null, "half a frame is not a frame");
        }

        // ═══ With the real engine, recording its own test pattern: nothing on the screen is captured ═══

        private static Engine Installed()
        {
            var engine = new Engine(AppDomain.CurrentDomain.BaseDirectory);
            Check(File.Exists(engine.Executable), "frameboise-engine.exe is not next to the tests: run scripts/build.ps1");
            return engine;
        }

        private static void MissingEngine()
        {
            Outcome outcome = Play(new Engine(Path.Combine(Root, "nowhere")), "record", session => { });
            Check(outcome.Error?.Code == "engine_missing" && outcome.Stopped == null, "code: " + outcome.Error?.Code);
        }

        private static void Record(CaptureKind kind, string extension)
        {
            string path = Path.Combine(Root, "test pattern" + extension);
            var request = new RecordRequest { Kind = kind, Monitor = Main, Area = new PixelRect(100, 100, 480, 270), Path = path };
            var settings = new FrameboiseSettings { SystemSound = false, VideoRate = 30 };
            var seen = new List<long>();
            Outcome outcome = Play(Installed(), request.Arguments(settings) + " --source synthetic", session =>
            {
                session.Progress += e =>
                {
                    seen.Add(e.Milliseconds);
                    if (e.Milliseconds >= 1500)
                    {
                        session.Stop();
                    }
                };
            });
            if (kind == CaptureKind.Video && NoVideoHere(outcome))
            {
                return;
            }
            Check(outcome.Error == null, "error: " + outcome.Error?.Code + " " + outcome.Error?.Message);
            Check(outcome.Stopped != null && File.Exists(path), "the file exists");
            Check(outcome.Stopped.Milliseconds >= 1400 && outcome.Stopped.Milliseconds < 6000, "length: " + outcome.Stopped.Milliseconds);
            Check(seen.Count > 1 && seen.SequenceEqual(seen.OrderBy(x => x)), "progress goes forward");
            byte[] head = File.ReadAllBytes(path).Take(12).ToArray();
            string signature = System.Text.Encoding.ASCII.GetString(head);
            Check(kind == CaptureKind.Gif ? signature.StartsWith("GIF89a") : signature.Substring(4, 4) == "ftyp", "signature: " + signature);
            Equal(new FileInfo(path).Length, outcome.Stopped.Bytes, "reported size");
        }

        /// <summary>GitHub's runners have no graphics card, and nothing that converts video. Anywhere else that is a failure.</summary>
        private static bool NoVideoHere(Outcome outcome)
        {
            bool none = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" && outcome.Error?.Code == "encoder_failed" && outcome.Error.Message.StartsWith("opening the video processor");
            if (none)
            {
                Console.WriteLine("        no graphics card here: MP4 not tested");
            }
            return none;
        }

        /// <summary>What a recording that fails on someone else's PC leaves to be read.</summary>
        private static void Traces()
        {
            SwissTechKnife.Sdk.IModuleLog before = Diagnostics.Log;
            var log = new LogFile(null, Path.Combine(Root, "traces"));
            Diagnostics.Log = log;
            try
            {
                var request = new RecordRequest { Kind = CaptureKind.Gif, Monitor = Main, Area = new PixelRect(0, 0, 320, 240), Path = Path.Combine(Root, "traces.gif") };
                Play(Installed(), request.Arguments(new FrameboiseSettings { SystemSound = false }) + " --source synthetic", session => session.Progress += e => session.Stop());
                Play(new Engine(Path.Combine(Root, "nowhere")), "record", session => { });
                // The recording is over before its process is.
                System.Threading.SpinWait.SpinUntil(() => File.Exists(log.Path) && File.ReadAllText(log.Path).Contains("The engine ended"), 5000);
            }
            finally
            {
                log.Flush(5000);
                Diagnostics.Log = before;
            }
            string text = File.ReadAllText(log.Path);
            foreach (string part in new[] { "Starting the engine: record", "Engine: ", "Recording 320x240 with", "Asking the engine to stop", "Recorded ", "Exit code 0 ", "Could not start " })
            {
                Check(text.Contains(part), "missing: " + part + "\n" + text);
            }
        }

        private static void Discard()
        {
            if (!Discard(CaptureKind.Video, "gone.mp4"))
            {
                Discard(CaptureKind.Gif, "gone.gif");
            }
        }

        /// <summary>False where there is no video.</summary>
        private static bool Discard(CaptureKind kind, string name)
        {
            string folder = Path.Combine(Root, "discard");
            Directory.CreateDirectory(folder);
            var request = new RecordRequest { Kind = kind, Monitor = Main, Area = new PixelRect(0, 0, 320, 240), Path = Path.Combine(folder, name) };
            var changes = new List<bool>();
            Outcome outcome = Play(Installed(), request.Arguments(new FrameboiseSettings { SystemSound = false }) + " --source synthetic", session =>
            {
                session.Started += e => session.TogglePause();
                session.PausedChanged += paused =>
                {
                    changes.Add(paused);
                    if (paused)
                    {
                        session.TogglePause();
                    }
                    else
                    {
                        session.Discard();
                    }
                };
            });
            if (kind == CaptureKind.Video && NoVideoHere(outcome))
            {
                return false;
            }
            Check(changes.SequenceEqual(new[] { true, false }), "paused, then resumed");
            Check(outcome.Error == null && outcome.Stopped == null, "a discard is not an error: " + outcome.Error?.Code);
            Equal(0, Directory.GetFiles(folder).Length, "no file left");
            return true;
        }

        private sealed class Outcome
        {
            public EngineEvent Stopped;
            public EngineEvent Error;
        }

        private static Outcome Play(Engine engine, string arguments, Action<RecorderSession> prepare)
        {
            var frame = new DispatcherFrame();
            var outcome = new Outcome();
            int ended = 0;
            var session = new RecorderSession(engine, Dispatcher.CurrentDispatcher);
            prepare(session);
            session.Ended += (stopped, error) =>
            {
                ended++;
                outcome.Stopped = stopped;
                outcome.Error = error;
                frame.Continue = false;
            };
            var limit = new DispatcherTimer(TimeSpan.FromSeconds(25), DispatcherPriority.Normal, (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            session.Start(arguments);
            Dispatcher.PushFrame(frame);
            limit.Stop();
            if (ended == 0)
            {
                session.Discard();
            }
            Equal(1, ended, "times the end was reported");
            return outcome;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW(string line, out int count);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
