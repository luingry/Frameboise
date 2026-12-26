using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Frameboise.Core;
using Frameboise.Recording;

namespace Frameboise.Export
{
    /// <summary>What became of a request to copy the text of a picture.</summary>
    internal sealed class TextCopy
    {
        private const int PreviewLength = 80;

        private TextCopy(string text, string message)
        {
            Text = text;
            Message = message;
        }

        /// <summary>Null when nothing was copied.</summary>
        public string Text { get; }

        /// <summary>For the user: how the text begins, or why there is none.</summary>
        public string Message { get; }

        public bool IsCopied => Text != null;

        /// <summary>Reads the text of an area and puts it on the clipboard. Never throws, and never holds the UI thread.</summary>
        public static async Task<TextCopy> RunAsync(Engine engine, IntPtr clipboardOwner, BitmapSource image, PixelRect area)
        {
            long start = Diagnostics.Now();
            EngineEvent answer;
            try
            {
                answer = await Task.Run(() => engine.ReadText(image, area));
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Reading the text failed", ex);
                return new TextCopy(null, Strings.Get("Text.Failed"));
            }
            Diagnostics.Trace("text read", start);
            if (answer?.Name != "text")
            {
                Diagnostics.Log?.Warn("Reading the text: " + answer?.Code + " " + answer?.Message);
                return new TextCopy(null, Strings.Get(answer?.Code == "no_language" ? "Text.NoLanguage" : "Text.Failed"));
            }
            if (string.IsNullOrWhiteSpace(answer.Text))
            {
                return new TextCopy(null, Strings.Get("Text.None"));
            }
            string text = answer.Text.Replace("\n", "\r\n");
            try
            {
                await ClipboardWriter.SetTextAsync(clipboardOwner, text);
            }
            catch (Exception ex)
            {
                Diagnostics.Log?.Error("Copying the text failed", ex);
                return new TextCopy(null, Strings.Get("Message.CopyFailed"));
            }
            return new TextCopy(text, Strings.Format("Text.Copied", Preview(text)));
        }

        internal static string Preview(string text)
        {
            string line = Regex.Replace(text, @"\s+", " ").Trim();
            return line.Length <= PreviewLength ? line : line.Substring(0, PreviewLength).TrimEnd() + "…";
        }
    }
}
