using System;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.IO;
using System.Text;

namespace Frameboise.Recording
{
    /// <summary>One JSON line from the engine. Fields that an event does not have stay at their defaults.</summary>
    [DataContract]
    public sealed class EngineEvent
    {
        [DataMember(Name = "event")] public string Name { get; set; }

        [DataMember(Name = "encoder")] public string Encoder { get; set; }

        [DataMember(Name = "hardware")] public bool Hardware { get; set; }

        [DataMember(Name = "ms")] public long Milliseconds { get; set; }

        [DataMember(Name = "bytes")] public long Bytes { get; set; }

        [DataMember(Name = "frames")] public long Frames { get; set; }

        [DataMember(Name = "dropped")] public long Dropped { get; set; }

        [DataMember(Name = "path")] public string Path { get; set; }

        [DataMember(Name = "width")] public int Width { get; set; }

        [DataMember(Name = "height")] public int Height { get; set; }

        [DataMember(Name = "code")] public string Code { get; set; }

        [DataMember(Name = "message")] public string Message { get; set; }

        [DataMember(Name = "text")] public string Text { get; set; }

        [DataMember(Name = "h264_hw")] public bool H264Hardware { get; set; }

        [DataMember(Name = "hevc_hw")] public bool HevcHardware { get; set; }

        /// <summary>Null for a line that is not an event.</summary>
        public static EngineEvent Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] != '{')
            {
                return null;
            }
            try
            {
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(line)))
                {
                    var parsed = (EngineEvent)new DataContractJsonSerializer(typeof(EngineEvent)).ReadObject(stream);
                    return string.IsNullOrEmpty(parsed.Name) ? null : parsed;
                }
            }
            catch (Exception ex) when (ex is SerializationException || ex is FormatException || ex is System.Xml.XmlException)
            {
                return null;
            }
        }
    }
}
