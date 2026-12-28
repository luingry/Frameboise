using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Frameboise.Tests
{
    /// <summary>
    /// This same program under the engine's name, in a folder of its own: an engine that misbehaves on request, with
    /// <c>--source stuck</c>, <c>slow</c>, or nothing to die after a while. It never outlives a test by much.
    /// </summary>
    internal static class EngineStandIn
    {
        public const string Name = "frameboise-engine.exe";
        private const int LifeMs = 60000;

        /// <summary>A folder with the stand-in, for <c>new Engine(folder)</c>.</summary>
        public static string Install(string name)
        {
            string folder = Path.Combine(Program.Root, name);
            Directory.CreateDirectory(folder);
            File.Copy(typeof(EngineStandIn).Assembly.Location, Path.Combine(folder, Name));
            return folder;
        }

        public static int Run(string[] args)
        {
            if (args[0] != "record")
            {
                Thread.Sleep(LifeMs); // no answer
                return 1;
            }
            string Value(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
            string path = Value("--out"), how = Value("--source");
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete))
            {
                foreach (string box in new[] { "ftyp", "moov", "moof", "mdat" })
                {
                    Write(file, box);
                }
                Say("{\"event\":\"started\",\"width\":320,\"height\":240}");
                Say("{\"event\":\"progress\",\"ms\":4000,\"frames\":240}");
                if (how == null)
                {
                    Thread.Sleep(300);
                    return 3;
                }
                Console.In.ReadLine();
                if (how == "stuck")
                {
                    Thread.Sleep(LifeMs);
                    return 1;
                }
                for (int i = 0; i < 10; i++)
                {
                    Thread.Sleep(500);
                    Write(file, "mdat");
                }
            }
            Say("{\"event\":\"stopped\",\"ms\":4000}");
            return 0;
        }

        private static void Say(string line)
        {
            Console.Out.WriteLine(line);
            Console.Out.Flush();
        }

        private static void Write(Stream file, string box)
        {
            file.Write(new byte[] { 0, 0, 0, 16 }, 0, 4);
            file.Write(Encoding.ASCII.GetBytes(box), 0, 4);
            file.Write(new byte[8], 0, 8);
            file.Flush();
        }
    }
}
