using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace Frameboise.Tests
{
    /// <summary>
    /// Dependency-free runner. Never shows a window, moves the pointer, registers a shortcut or touches the clipboard,
    /// real settings or the Run key. Arguments filter tests by name.
    /// </summary>
    internal static class Program
    {
        private static int _failed;
        private static int _passed;

        /// <summary>A folder of its own under %TEMP%, removed at the end.</summary>
        public static string Root { get; private set; }

        /// <summary>The repository, or null when the tests run somewhere else.</summary>
        public static string Repository { get; private set; }

        [STAThread]
        private static int Main(string[] args) => AppDomain.CurrentDomain.FriendlyName == EngineStandIn.Name ? EngineStandIn.Run(args) : RunTests(args);

        private static int RunTests(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; // pack URIs need one
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SwissTechKnife.Sdk;component/Theme/Theme.xaml") });
            Root = Path.Combine(Path.GetTempPath(), "frameboise-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Root);
            Repository = FindRepository();
            bool inside = args.Contains(WindowTests.Argument);
            if (inside)
            {
                WindowTests.RequireInvisibleDesktop();
            }
            try
            {
                IEnumerable<KeyValuePair<string, Action>> tests = inside ? WindowTests.Part(args) : CoreTests.All.Concat(AppTests.All).Concat(EditorTests.All).Concat(ExportTests.All).Concat(RecordingTests.All).Concat(ScrollTests.All).Concat(TextTests.All).Concat(WindowTests.All);
                foreach (KeyValuePair<string, Action> test in tests)
                {
                    if (inside || args.Length == 0 || args.Any(a => test.Key.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        Run(test.Key, test.Value);
                    }
                }
            }
            finally
            {
                try
                {
                    Directory.Delete(Root, true);
                }
                catch (IOException)
                {
                }
            }
            Console.WriteLine();
            Console.WriteLine($"{_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }

        public static void Check(bool condition, string what)
        {
            if (!condition)
            {
                throw new Exception(what);
            }
        }

        public static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new Exception($"{what}: expected {expected}, got {actual}");
            }
        }

        private static void Run(string name, Action test)
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                test();
                _passed++;
                Console.WriteLine($"  ok    {name} ({time.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                _failed++;
                Exception cause = (ex as AggregateException)?.GetBaseException() ?? ex;
                Console.WriteLine($"  FAIL  {name}: {cause.Message}{Environment.NewLine}{cause.StackTrace}");
            }
        }

        private static string FindRepository()
        {
            for (var at = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); at != null; at = at.Parent)
            {
                if (File.Exists(Path.Combine(at.FullName, "docs", "PLAN.md")) && Directory.Exists(Path.Combine(at.FullName, "src", "Frameboise")))
                {
                    return at.FullName;
                }
            }
            return null;
        }
    }
}
