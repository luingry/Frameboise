using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frameboise.Core;
using Frameboise.Detection;
using Frameboise.Overlay;
using static Frameboise.Tests.Program;

namespace Frameboise.Tests
{
    internal static class CoreTests
    {
        public static readonly Dictionary<string, Action> All = new Dictionary<string, Action>
        {
            ["Texts: same keys and placeholders in both languages"] = TablesMatch,
            ["Texts: every key used by the sources exists, and none is left over"] = KeysExist,
            ["Texts: language follows the host's setting"] = HostLanguage,
            ["Shortcuts: validity, defaults and keycaps"] = Shortcuts,
            ["Shortcuts: a conflict is named, and replacing takes it from the other"] = Conflicts,
            ["Settings: round trip, normalization and .bak"] = SettingsStoreWorks,
            ["Settings: without a folder nothing is written"] = SettingsInMemory,
            ["Settings: a file that cannot be read for now is never replaced"] = SettingsHeld,
            ["Settings: nothing is written when nothing changed"] = SettingsUntouched,
            ["Programs start by their full path, and dialogs keep the current folder"] = FullPaths,
            ["Log: details stay in the module's file, which does not grow without end"] = Log,
            ["Tool styles: wheel steps, limits and colors"] = ToolStyles,
            ["Format: time and sizes in both languages"] = Formats,
            ["Picker: click, drag, square, move, wheel"] = Selection,
            ["Picker: recordings stay on one monitor"] = OneMonitor,
            ["Detection: areas nest and end with the monitor"] = Nesting,
            ["Detection: finds a panel and a picture in a screenshot"] = Visual,
        };

        private sealed class HostLog : SwissTechKnife.Sdk.IModuleLog
        {
            public readonly List<string> Lines = new List<string>();

            public void Info(string message) => Lines.Add("info " + message);

            public void Warn(string message) => Lines.Add("warn " + message);

            public void Error(string message, Exception exception = null) => Lines.Add("error " + message);
        }

        private static void Log()
        {
            var host = new HostLog();
            string folder = Path.Combine(Root, "log", "logs");
            var log = new LogFile(host, folder);
            Check(!Directory.Exists(folder), "nothing on the disk before the first line");
            log.Info("one");
            log.Detail(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "two"));
            log.Warn("three");
            log.Error("four", new InvalidOperationException("why"));
            log.Flush(5000);
            string[] lines = File.ReadAllLines(log.Path);
            Check(lines.Length == 5 && lines[0].EndsWith("INFO  one") && lines[1].EndsWith(@" %USERPROFILE%\two") && lines[2].EndsWith("WARN  three") && lines[3].EndsWith("ERROR four") && lines[4].Contains("why"), string.Join("|", lines));
            Equal("info one|warn three|error four", string.Join("|", host.Lines), "the host's log, without the details");

            var small = new LogFile(null, Path.Combine(Root, "log", "small"), 1000);
            for (int i = 0; i < 100; i++)
            {
                small.Detail("line " + i + new string('.', 80));
                small.Flush(5000);
            }
            string previous = Path.ChangeExtension(small.Path, ".old.log");
            Equal(2, Directory.GetFiles(Path.GetDirectoryName(small.Path)).Length, "this file and the previous one");
            Check(new FileInfo(small.Path).Length < 1200 && new FileInfo(previous).Length < 1200, "neither passes the limit by more than a line");
            Check(File.ReadAllText(small.Path).Contains("line 99."), "the newest line is there");

            var many = new LogFile(null, Path.Combine(Root, "log", "many"));
            System.Threading.Tasks.Parallel.For(0, 500, i => many.Detail("line " + i));
            many.Flush(5000);
            Equal(500, File.ReadAllLines(many.Path).Length, "none is lost when several threads write");

            var none = new LogFile(host, null);
            none.Info("five");
            none.Detail("six");
            Check(none.Path == null && host.Lines.Last() == "info five", "without a folder, only the host's");
        }

        private static void TablesMatch()
        {
            string[] missing = Strings.EnglishTable.Keys.Except(Strings.PortugueseTable.Keys).Concat(Strings.PortugueseTable.Keys.Except(Strings.EnglishTable.Keys)).ToArray();
            Check(missing.Length == 0, "Missing in one language: " + string.Join(", ", missing));
            foreach (string key in Strings.EnglishTable.Keys)
            {
                Check(!string.IsNullOrWhiteSpace(Strings.EnglishTable[key]) && !string.IsNullOrWhiteSpace(Strings.PortugueseTable[key]), key + " is empty");
                Equal(Holes(Strings.EnglishTable[key]), Holes(Strings.PortugueseTable[key]), key + " placeholders");
            }
        }

        private static string Holes(string text) => string.Join(",", Regex.Matches(text, @"\{\d\}").Cast<Match>().Select(m => m.Value).OrderBy(v => v));

        private static void KeysExist()
        {
            Check(Repository != null, "Run from the repository");
            string source = string.Join("\n", new[] { "Frameboise", "Frameboise.App" }.SelectMany(p => Directory.EnumerateFiles(Path.Combine(Repository, "src", p), "*.*", SearchOption.AllDirectories))
                .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && !f.EndsWith("Strings.cs")).Select(File.ReadAllText));
            var used = new HashSet<string>(Regex.Matches(source, @"(?:Strings\.(?:Get|Format|Has)\(""|\{fb:Loc )([A-Z][A-Za-z0-9_.]+)").Cast<Match>().Select(m => m.Groups[1].Value).Where(k => !k.EndsWith(".")));
            string[] unknown = used.Where(k => !Strings.Has(k)).ToArray();
            Check(used.Count > 60, "The scan found only " + used.Count + " keys");
            Check(unknown.Length == 0, "Unknown keys: " + string.Join(", ", unknown));

            // Keys put together at run time.
            foreach (string kind in Enum.GetNames(typeof(CaptureKind)))
            {
                foreach (string prefix in new[] { "Capture.", "Tray.", "Home.Action.", "Shortcut.Hint." })
                {
                    Check(Strings.Has(prefix + kind), prefix + kind);
                }
            }
            foreach (string end in new[] { nameof(Scrolling.ScrollEnd.Nothing), nameof(Scrolling.ScrollEnd.Full), nameof(Scrolling.ScrollEnd.Lost) })
            {
                Check(Strings.Has("Scroll.End." + end), "Scroll.End." + end);
            }
            foreach (string tool in Enum.GetNames(typeof(ToolKind)))
            {
                Check(Strings.Has("Tool." + tool), "Tool." + tool);
            }
            string slots = File.ReadAllText(Path.Combine(Repository, "src", "Frameboise", "Core", "ShortcutSlot.cs"));
            string[] commands = Regex.Matches(slots.Substring(slots.IndexOf("class EditorCommands", StringComparison.Ordinal)), @"""([A-Z][A-Za-z]+)""").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToArray();
            Check(commands.Length > 10 && commands.All(k => Strings.Has("Command." + k)), "Command names: " + string.Join(", ", commands.Where(k => !Strings.Has("Command." + k))));
            foreach (string line in Enum.GetNames(typeof(LineStyle)))
            {
                Check(Strings.Has("Line." + line), "Line." + line);
            }
            foreach (string arrow in Enum.GetNames(typeof(ArrowStyle)))
            {
                Check(Strings.Has("Arrow." + arrow), "Arrow." + arrow);
            }

            // A text nobody shows is noise for translators. Prefixes built at run time are exempt.
            string[] dynamic = { "Capture.", "Tray.", "Home.Action.", "Shortcut.Hint.", "Scroll.End.", "Tool.", "Command.", "Line.", "Arrow.", "Warning.", "Error." };
            string[] unused = Strings.EnglishTable.Keys.Where(k => !dynamic.Any(k.StartsWith) && source.IndexOf(k, StringComparison.Ordinal) < 0).ToArray();
            Check(unused.Length == 0, "Unused keys: " + string.Join(", ", unused));
        }

        private static void HostLanguage()
        {
            string data = Path.Combine(Root, "host", "data", "frameboise");
            Directory.CreateDirectory(data);
            string settings = Path.Combine(Root, "host", "settings.json");
            try
            {
                Strings.UseHostLanguage(data);
                Equal("en-US", Strings.Culture.Name, "no settings");
                File.WriteAllText(settings, "{\"theme\":\"dark\", \"language\" : \"pt-BR\"}");
                Strings.UseHostLanguage(data);
                Equal("pt-BR", Strings.Culture.Name, "Portuguese");
                Equal("Copiado", Strings.Get("Message.Copied"), "text");
                File.WriteAllText(settings, "{\"language\":null}");
                Strings.UseHostLanguage(data);
                Equal("Copied", Strings.Get("Message.Copied"), "null language");
            }
            finally
            {
                Strings.SetLanguage("en");
            }
        }

        private static void Shortcuts()
        {
            var settings = new FrameboiseSettings();
            Equal("Ctrl + PrtSc", settings.Screenshot.ToString(), "screenshot");
            Equal("Ctrl + Alt + PrtSc", settings.Scroll.ToString(), "scrolling");
            Equal("Ctrl + Alt + PrtSc", SettingsStore.Deserialize("{}").ShortcutOf(CaptureKind.Scroll).ToString(), "scrolling, for settings from before it");
            Equal("Shift + PrtSc", settings.Video.ToString(), "video");
            Equal("Ctrl + Shift + PrtSc", settings.Gif.ToString(), "GIF");
            Check(settings.Screenshot.IsValid && settings.Video.IsValid && settings.Gif.IsValid, "defaults are valid");
            Check(new Shortcut { Key = Shortcut.PrintScreen }.IsValid && new Shortcut { Key = Shortcut.PrintScreen }.IsPlainPrintScreen, "PrtSc alone");
            Check(new Shortcut { Key = 0x78 }.IsValid, "F9 alone");
            Check(!new Shortcut { Key = 0x41 }.IsValid, "A alone is not a shortcut");
            Check(!new Shortcut { Ctrl = true, Key = 0x11 }.IsValid, "Ctrl alone is not a shortcut");
            Check(!Shortcut.None.IsValid && Shortcut.None.IsEmpty, "none");
            Equal(6u, new Shortcut { Ctrl = true, Shift = true, Key = 0x41 }.Modifiers, "MOD_CONTROL | MOD_SHIFT");
        }

        private static void Conflicts()
        {
            ShortcutSlot Tool(ToolKind tool) => ShortcutSlot.All.Single(s => s.Tool == tool);
            ShortcutSlot Of(CaptureKind kind) => ShortcutSlot.All.Single(s => s.Capture == kind);
            var settings = new FrameboiseSettings();
            foreach (ShortcutSlot slot in ShortcutSlot.All)
            {
                Check(slot.Accepts(slot.Default) && slot.Rivals(settings, slot.Default).Count == 0, slot.Name + ": its default is free");
            }
            Equal("V P R E A S T B C L", string.Join(" ", settings.ToolShortcuts.Select(s => s.ToString())), "the keys tools always had");

            var b = new Shortcut { Key = 'B' };
            Equal("Blur", Tool(ToolKind.Pencil).Rivals(settings, b).Single(), "another tool");
            Tool(ToolKind.Pencil).Assign(settings, b);
            Check(settings.ShortcutOf(ToolKind.Pencil).SameAs(b) && settings.ShortcutOf(ToolKind.Blur).IsEmpty, "taken from it");
            Equal(0, Tool(ToolKind.Blur).Rivals(settings, new Shortcut { Key = 'P' }).Count, "and the old key is free");

            var f9 = new Shortcut { Key = 0x78 };
            Of(CaptureKind.Gif).Assign(settings, f9);
            Equal("Record GIF", Tool(ToolKind.Crop).Rivals(settings, f9).Single(), "a tool with the key of a capture");
            Tool(ToolKind.Crop).Assign(settings, f9);
            Check(settings.Gif.IsEmpty, "taken from the capture");
            Equal("Crop", Of(CaptureKind.Video).Rivals(settings, f9).Single(), "a capture with the key of a tool");
            Of(CaptureKind.Video).Assign(settings, Shortcut.None);
            Of(CaptureKind.Scroll).Assign(settings, Shortcut.None);
            Check(settings.ShortcutOf(ToolKind.Crop).SameAs(f9) && Of(CaptureKind.Video).Rivals(settings, Shortcut.None).Count == 0, "being off is not a conflict");

            Equal("Copy the image", Tool(ToolKind.Text).Rivals(settings, new Shortcut { Ctrl = true, Key = 'C' }).Single(), "a command of the editor");
            Equal("Save as", Of(CaptureKind.Screenshot).Rivals(settings, new Shortcut { Ctrl = true, Shift = true, Key = 'S' }).Single(), "also for a capture");
            Equal(0, Tool(ToolKind.Text).Rivals(settings, new Shortcut { Ctrl = true, Alt = true, Key = 'C' }).Count, "a free one");

            Check(!Tool(ToolKind.Text).Accepts(new Shortcut { Win = true, Key = 'T' }) && !Tool(ToolKind.Text).Accepts(new Shortcut { Key = Shortcut.PrintScreen }), "keys Windows keeps");
            Check(!Tool(ToolKind.Text).Accepts(new Shortcut { Key = 0x1B }) && !Of(CaptureKind.Gif).Accepts(b), "Esc for a tool, a letter for a capture");

            FrameboiseSettings read = SettingsStore.Deserialize(SettingsStore.Serialize(settings));
            Equal(string.Join("/", settings.ToolShortcuts.Select(s => s.ToString())), string.Join("/", read.ToolShortcuts.Select(s => s.ToString())), "round trip");
            Equal("V", SettingsStore.Deserialize("{}").ShortcutOf(ToolKind.Select).ToString(), "settings from before");
            read = SettingsStore.Deserialize("{\"ToolShortcuts\":[{\"Key\":80},null,{\"Key\":16}]}");
            Equal("P//R/E/A/S/T/B/C/L", string.Join("/", read.ToolShortcuts.Select(s => s.ToString())), "repaired, with no key twice");
            read = SettingsStore.Deserialize("{\"ToolShortcuts\":[{\"Key\":86},{\"Key\":76}]}");
            Check(read.ShortcutOf(ToolKind.Pencil).ToString() == "L" && read.ShortcutOf(ToolKind.Line).IsEmpty, "a new tool does not take a key already in use");
            Check(ToolKinds.All.OrderBy(t => t).SequenceEqual(Enum.GetValues(typeof(ToolKind)).Cast<ToolKind>()), "every tool is shown, once");
        }

        private static void SettingsStoreWorks()
        {
            string folder = Path.Combine(Root, "settings");
            Directory.CreateDirectory(folder);
            var store = new SettingsStore(folder);
            store.Load();
            Check(store.Current.RecognizeElements && store.Current.VideoRate == 60 && store.Current.SystemSound && !store.Current.Microphone, "defaults");
            store.Update(s =>
            {
                s.VideoRate = 30;
                s.Hevc = true;
                s.Tools[(int)ToolKind.Arrow] = s.StyleOf(ToolKind.Arrow).WithSize(17).WithArrow(ArrowStyle.Dotted);
                s.SetShortcut(CaptureKind.Gif, new Shortcut { Alt = true, Key = 0x47 });
            });
            store.Flush();
            store.Update(s => s.GifRate = 25);
            store.Flush();
            var again = new SettingsStore(folder);
            again.Load();
            Check(again.Current.VideoRate == 30 && again.Current.Hevc && again.Current.GifRate == 25, "values survive");
            Equal(17.0, again.Current.StyleOf(ToolKind.Arrow).Size, "arrow size");
            Equal(ArrowStyle.Dotted, again.Current.StyleOf(ToolKind.Arrow).Arrow, "arrow style");
            Equal("Alt + G", again.Current.Gif.ToString(), "shortcut");

            string file = Directory.GetFiles(folder, "*.json").Single();
            File.WriteAllText(file, "{ broken");
            var recovered = new SettingsStore(folder);
            recovered.Load();
            Check(recovered.Current.Hevc, "the backup answers for a broken file");

            FrameboiseSettings odd = SettingsStore.Deserialize("{\"VideoRate\":7,\"GifRate\":999,\"Tools\":[]}");
            odd.Normalize();
            Check(odd.AutoSave && odd.CloseAfterCopy, "what the file does not have gets the default");
            Check(FrameboiseSettings.VideoRates.Contains(odd.VideoRate) && FrameboiseSettings.GifRates.Contains(odd.GifRate), "rates are repaired");
            Equal(Enum.GetValues(typeof(ToolKind)).Length, odd.Tools.Length, "tools are completed");
            Check(odd.Screenshot != null && odd.Screenshot.IsValid, "shortcuts are completed");
        }

        private static void SettingsInMemory()
        {
            var store = new SettingsStore(null);
            store.Load();
            store.Update(s => s.VideoRate = 30);
            store.Flush();
            Equal(30, store.Current.VideoRate, "kept in memory");
        }

        private static void SettingsHeld()
        {
            string folder = Path.Combine(Root, "settings held");
            var before = new SettingsStore(folder);
            before.Update(s => s.GifRate = 25);
            before.Flush();
            string file = Path.Combine(folder, "settings.json"), content = File.ReadAllText(file);

            var untouched = new SettingsStore(folder);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                untouched.Load();
            }
            untouched.Flush();
            Equal(content, File.ReadAllText(file), "stays as it was");

            var changed = new SettingsStore(folder);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                changed.Load();
                changed.Update(s => s.VideoRate = 30);
                Equal(30, changed.Current.VideoRate, "a change works at once");
                changed.Flush();
            }
            Equal(content, File.ReadAllText(file), "nothing written while it was held");
            changed.Update(s => s.Hevc = true);
            changed.Flush();
            var again = new SettingsStore(folder);
            again.Load();
            Check(again.Current.GifRate == 25 && again.Current.VideoRate == 30 && again.Current.Hevc, "the changes go on top of what was there");

            // A broken file whose backup is held: the backup is still the user's.
            File.WriteAllText(file, "{ broken");
            string backup = file + ".bak", kept = File.ReadAllText(backup);
            var broken = new SettingsStore(folder);
            using (new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                broken.Load();
                broken.Update(s => s.Microphone = true);
                broken.Flush();
            }
            Equal(kept, File.ReadAllText(backup), "the backup stays");
            broken.Flush();
            Check(broken.Current.GifRate == 25 && broken.Current.Microphone, "and is used as soon as it can be read");
        }

        private static void SettingsUntouched()
        {
            string folder = Path.Combine(Root, "settings untouched");
            var store = new SettingsStore(folder);
            store.Load();
            store.Flush();
            Check(!Directory.Exists(folder), "no file of defaults");
            store.Update(s => s.VideoRate = 30);
            store.Flush();
            DateTime past = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string file = Path.Combine(folder, "settings.json");
            File.SetLastWriteTimeUtc(file, past);
            var again = new SettingsStore(folder);
            again.Load();
            again.Flush();
            Equal(past, File.GetLastWriteTimeUtc(file), "written at");
        }

        private static void FullPaths()
        {
            Check(Path.IsPathRooted(Frameboise.Recording.Launcher.Explorer) && File.Exists(Frameboise.Recording.Launcher.Explorer), Frameboise.Recording.Launcher.Explorer);
            int dialogs = 0;
            foreach (string file in Directory.GetFiles(Path.Combine(Repository, "src"), "*.cs", SearchOption.AllDirectories))
            {
                string source = File.ReadAllText(file);
                Check(!Regex.IsMatch(source, @"(Process\.Start|ProcessStartInfo)\(\s*"""), "a program by its name in " + file);
                foreach (Match dialog in Regex.Matches(source, @"new [\w.]*(Save|Open)FileDialog\b.*?\};", RegexOptions.Singleline))
                {
                    dialogs++;
                    Check(dialog.Value.Contains("RestoreDirectory = true"), "a dialog that changes the current folder in " + file);
                }
            }
            Equal(2, dialogs, "dialogs");
        }

        private static void ToolStyles()
        {
            foreach (ToolKind tool in Enum.GetValues(typeof(ToolKind)))
            {
                if (!ToolStyle.HasSize(tool))
                {
                    continue;
                }
                ToolStyle.Range(tool, out double min, out double max);
                Equal(min, ToolStyle.Step(tool, min, -1), tool + " stops at the smallest");
                Equal(max, ToolStyle.Step(tool, max, 1), tool + " stops at the largest");
                double size = min;
                int notches = 0;
                while (size < max)
                {
                    double next = ToolStyle.Step(tool, size, 1);
                    Check(next > size && next == Math.Round(next), tool + " grows by whole pixels");
                    size = next;
                    notches++;
                }
                Check(notches <= 80, tool + " takes " + notches + " notches from end to end");
            }
            Check(ToolStyle.TryParse("#f0a", out Color shorthand) && shorthand == Color.FromRgb(0xFF, 0x00, 0xAA), "#RGB");
            Check(ToolStyle.TryParse("12AB34", out Color plain) && plain == Color.FromRgb(0x12, 0xAB, 0x34), "without #");
            Check(ToolStyle.TryParse("#8012AB34", out Color half) && half.A == 0x80, "#AARRGGBB");
            Check(!ToolStyle.TryParse("#12", out _) && !ToolStyle.TryParse("red!", out _) && !ToolStyle.TryParse(null, out _), "nonsense");
        }

        private static void Formats()
        {
            Equal("0:07", Format.Time(7400), "seconds");
            Equal("1:23", Format.Time(83000), "minutes");
            Equal("1:02:03", Format.Time(3723000), "hours");
            try
            {
                Strings.SetLanguage("pt-BR");
                Equal("1,5 MB", Format.Bytes(1024 * 1536), "Portuguese decimals");
            }
            finally
            {
                Strings.SetLanguage("en");
            }
            Equal("1.5 MB", Format.Bytes(1024 * 1536), "English decimals");
        }

        // ═══ Picking ═══

        private static readonly PixelRect Left = new PixelRect(-1920, 0, 1920, 1080), Main = new PixelRect(0, 0, 2560, 1440);
        private static readonly PixelRect Button = new PixelRect(100, 100, 80, 30), Panel = new PixelRect(50, 50, 400, 300);

        private static void Selection()
        {
            var model = new SelectionModel(new[] { Main, Left }, oneMonitor: false);
            PixelRect[] here = { Button, Panel, Main };
            model.Move(120, 110, here);
            Equal(Button, model.Current, "smallest first");
            model.Wheel(60);
            Equal(Button, model.Current, "half a notch waits");
            model.Wheel(60);
            Equal(Panel, model.Current, "up grows");
            model.Move(125, 112, here);
            Equal(Panel, model.Current, "the chosen level stays");
            model.Wheel(-120);
            Equal(Button, model.Current, "down shrinks");

            model.Press();
            model.Move(123, 111, here);
            Check(!model.IsDragging, "a trembling click is a click");
            Equal(Button, model.Release(), "click takes the area");

            model.Move(200, 200, here);
            model.Press();
            model.Move(-100, 260, here);
            Equal(PixelRect.FromEdges(-100, 200, 200, 260), model.Current, "a drag crosses monitors");
            model.Square = true;
            model.Move(230, 210, here);
            Equal(new PixelRect(200, 200, 30, 30), model.Current, "square");
            model.Square = false;
            model.Move(300, 260, here);
            model.Moving = true;
            model.Move(310, 280, here);
            Equal(new PixelRect(210, 220, 100, 60), model.Current, "Space moves it");
            Equal(new PixelRect(210, 220, 100, 60), model.Release(), "released");

            model.Moving = false;
            model.Move(-5, 5, new[] { Left });
            Equal(Left, model.Monitor, "monitor under the pointer");
        }

        private static void OneMonitor()
        {
            var model = new SelectionModel(new[] { Main, Left }, oneMonitor: true);
            model.Move(500, 200, new[] { Main });
            model.Press();
            model.Move(-100, 260, new[] { Left });
            Equal(PixelRect.FromEdges(0, 200, 500, 260), model.Release(), "clamped to the monitor with most of it");
        }

        private static void Nesting()
        {
            IReadOnlyList<PixelRect> chain = DetectionService.Nest(new[] { Panel, Button, new PixelRect(110, 105, 4, 4), new PixelRect(600, 600, 100, 100), new PixelRect(101, 100, 80, 30), new PixelRect(-1920, 0, 9000, 9000) }, Main, 120, 110);
            Check(chain.SequenceEqual(new[] { Button, Panel, new PixelRect(-1920, 0, 9000, 9000), Main }), "small, foreign and repeated areas are dropped: " + string.Join(" | ", chain));
            Equal(Main, DetectionService.Nest(new PixelRect[0], Main, 5, 5).Single(), "nothing found: the monitor");
        }

        private static void Visual()
        {
            BitmapSource page = EditorTests.Paint(900, 600, dc =>
            {
                dc.DrawRectangle(Brushes.White, null, new System.Windows.Rect(0, 0, 900, 600));
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xE4, 0xE8, 0xF0)), null, new System.Windows.Rect(60, 80, 360, 240));
                dc.PushClip(new RectangleGeometry(new System.Windows.Rect(520, 200, 280, 210)));
                dc.DrawRectangle(new LinearGradientBrush(Colors.SteelBlue, Colors.SaddleBrown, 70), null, new System.Windows.Rect(520, 200, 280, 210));
                var random = new Random(3);
                for (int i = 0; i < 60; i++)
                {
                    var tint = Color.FromArgb(90, (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
                    dc.DrawEllipse(new SolidColorBrush(tint), null, new System.Windows.Point(520 + random.Next(280), 200 + random.Next(210)), random.Next(4, 60), random.Next(4, 60));
                }
                dc.Pop();
            });
            var time = System.Diagnostics.Stopwatch.StartNew();
            VisualProvider provider = VisualProvider.Build(page);
            Check(provider.Around(240, 200).Any(r => Near(r, new PixelRect(60, 80, 360, 240), 6)), "panel: " + string.Join(" | ", provider.Around(240, 200)));
            Check(provider.Around(660, 300).Any(r => Near(r, new PixelRect(520, 200, 280, 210), 8)), "picture: " + string.Join(" | ", provider.Around(660, 300)));
            Check(time.ElapsedMilliseconds < 1500, "too slow: " + time.ElapsedMilliseconds + " ms");
        }

        private static bool Near(PixelRect a, PixelRect b, int by) => Math.Abs(a.Left - b.Left) <= by && Math.Abs(a.Top - b.Top) <= by && Math.Abs(a.Right - b.Right) <= by && Math.Abs(a.Bottom - b.Bottom) <= by;
    }
}
