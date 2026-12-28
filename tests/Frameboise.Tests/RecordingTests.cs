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
            ["Recording: an engine that is stuck is ended, one that still writes is not"] = Stuck,
            ["Recording: an engine that dies leaves its file, and the message says so"] = Dies,
            ["Recording: a file with no picture in it is not offered"] = Unplayable,
            ["Engine: killed while recording, the MP4 and the GIF still play"] = Killed,
            ["Engine: a probe without an answer ends, also with the module"] = Probe,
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
                System.Threading.SpinWait.SpinUntil(() => ReadLog(log.Path).Contains("The engine ended"), 5000);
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

        /// <summary>While it is being written, without keeping the writer out.</summary>
        private static string ReadLog(string path)
        {
            System.Threading.Thread.Sleep(50);
            try
            {
                using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (IOException)
            {
                return string.Empty;
            }
        }

        private static void Stuck()
        {
            string folder = EngineStandIn.Install("stuck");
            Outcome Run(string how, string name, Action<RecorderSession> end) => Play(new Engine(folder), Arguments(Path.Combine(folder, name), how), session =>
            {
                session.CheckMs = 20;
                session.Progress += e => end(session);
            }, Path.Combine(folder, name));

            Outcome slow = Run("slow", "slow.mp4", s => s.Stop());
            Check(slow.Error == null && slow.Stopped != null, "left alone while it writes: " + slow.Error?.Message);
            Outcome stuck = Run("stuck", "stuck.mp4", s => s.Stop());
            Check(stuck.Error?.Code == "engine_lost" && stuck.Stopped?.Path == Path.Combine(folder, "stuck.mp4"), "ended, with its file: " + stuck.Error?.Code);
            Check(stuck.Stopped.Bytes == 64 && stuck.Stopped.Milliseconds == 4000 && stuck.Stopped.Width == 320, "what is known of it");
            Outcome discarded = Run("stuck", "gone.mp4", s => s.Discard());
            Check(discarded.Error == null && discarded.Stopped == null && !File.Exists(Path.Combine(folder, "gone.mp4")), "discarded all the same");
            Free(folder);
        }

        private static string Arguments(string path, string how) =>
            new RecordRequest { Kind = CaptureKind.Video, Monitor = Main, Area = new PixelRect(0, 0, 320, 240), Path = path }.Arguments(new FrameboiseSettings()) + " --source " + how;

        /// <summary>Nothing runs from there any more.</summary>
        private static void Free(string folder)
        {
            string file = Path.Combine(folder, EngineStandIn.Name);
            Check(System.Threading.SpinWait.SpinUntil(() =>
            {
                try
                {
                    File.Delete(file);
                    return true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    System.Threading.Thread.Sleep(50);
                    return false;
                }
            }, 5000), "the engine's file is still in use");
        }

        private static void Dies()
        {
            string folder = EngineStandIn.Install("dies");
            var recorder = new Recorder(new Engine(folder), new FrameboiseSettings { SaveFolder = folder }, CaptureKind.Video, Main, new PixelRect(0, 0, 320, 240), quiet: true);
            var frame = new DispatcherFrame();
            EngineEvent file = null;
            string note = null;
            recorder.Finished += (f, n) =>
            {
                file = f;
                note = n;
                frame.Continue = false;
            };
            var limit = new DispatcherTimer(TimeSpan.FromSeconds(25), DispatcherPriority.Normal, (s, e) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            System.Threading.SynchronizationContext before = System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                recorder.Start();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(before);
                limit.Stop();
            }
            Equal(Directory.GetFiles(folder, "*.mp4").Single(), file?.Path, "the file for the card");
            Equal(Strings.Get("Error.Cut"), note, "message");
        }

        private static void Unplayable()
        {
            string path = Path.Combine(Root, "header.mp4");
            byte[] Box(string name, int size) => new byte[] { 0, 0, 0, (byte)size }.Concat(System.Text.Encoding.ASCII.GetBytes(name)).Concat(new byte[size - 8]).ToArray();
            void Is(bool playable, string what, params byte[][] boxes)
            {
                File.WriteAllBytes(path, boxes.SelectMany(b => b).ToArray());
                Equal(playable ? new FileInfo(path).Length : 0, PartialFile.PlayableBytes(path), what);
            }
            Is(false, "empty");
            Is(false, "only the header", Box("ftyp", 24), Box("free", 16), Box("moov", 64));
            Is(false, "half a fragment", Box("ftyp", 24), Box("moov", 64), Box("moof", 32), Box("mdat", 90).Take(60).ToArray());
            Is(true, "one fragment", Box("ftyp", 24), Box("moov", 64), Box("moof", 32), Box("mdat", 90));
            Is(true, "complete", Box("ftyp", 24), new byte[] { 0, 0, 0, 1 }.Concat(Box("mdat", 40).Skip(4).Take(4)).Concat(new byte[] { 0, 0, 0, 0, 0, 0, 0, 40 }).Concat(new byte[24]).ToArray(), Box("moov", 64));
            Equal(0L, PartialFile.PlayableBytes(Path.Combine(Root, "missing.mp4")), "missing");
        }

        private static void Killed()
        {
            foreach (CaptureKind kind in new[] { CaptureKind.Gif, CaptureKind.Video })
            {
                string path = Path.Combine(Root, kind == CaptureKind.Gif ? "killed.gif" : "killed.mp4");
                var request = new RecordRequest { Kind = kind, Monitor = Main, Area = new PixelRect(0, 0, 320, 240), Path = path };
                Engine engine = Installed();
                Outcome outcome = Play(engine, request.Arguments(new FrameboiseSettings { SystemSound = false }) + " --source synthetic", session => session.Progress += e =>
                {
                    if (e.Milliseconds >= 4500)
                    {
                        // Only the one of this test: the installed module may be recording.
                        foreach (System.Diagnostics.Process process in System.Diagnostics.Process.GetProcessesByName("frameboise-engine").Where(p => IsFrom(p, engine.Executable)))
                        {
                            process.Kill();
                        }
                    }
                }, path);
                if (kind == CaptureKind.Video && NoVideoHere(outcome))
                {
                    return;
                }
                Check(outcome.Error?.Code == "engine_lost", "code: " + outcome.Error?.Code + " " + outcome.Error?.Message);
                Check(outcome.Stopped?.Path == path && outcome.Stopped.Bytes == new FileInfo(path).Length, "what is left of the " + kind);
                if (kind == CaptureKind.Gif)
                {
                    using (FileStream stream = File.OpenRead(path))
                    {
                        Check(System.Windows.Media.Imaging.BitmapDecoder.Create(stream, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.Count > 1, "images in the GIF");
                    }
                }
            }
        }

        private static bool IsFrom(System.Diagnostics.Process process, string executable)
        {
            try
            {
                return string.Equals(process.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                return false; // somebody else's, or gone
            }
        }

        private static void Probe()
        {
            string folder = EngineStandIn.Install("probe");
            var engine = new Engine(folder) { ProbeTimeoutMs = 500 };
            Check(engine.CapabilitiesAsync().Wait(10000) && engine.CapabilitiesAsync().Wait(10000), "gives up");
            engine.ProbeTimeoutMs = 30000;
            System.Threading.Tasks.Task<EngineEvent> last = engine.CapabilitiesAsync();
            Check(!last.Wait(1500), "asked again");
            engine.Dispose();
            Check(last.Wait(5000) && last.Result == null, "ends with the module");
            Free(folder);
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

        private static Outcome Play(Engine engine, string arguments, Action<RecorderSession> prepare, string path = null)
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
            session.Start(arguments, path);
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
