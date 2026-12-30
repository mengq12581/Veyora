using System;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Veyora.Station6418.Wpf.Runtime
{
    internal sealed class WorkerCommandEnvelope
    {
        public string Kind { get; set; }
        public string ProjectPath { get; set; }
        public StationCycleRequest Request { get; set; }

        public string Encode() => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(this)));

        public static WorkerCommandEnvelope Decode(string line)
            => JsonConvert.DeserializeObject<WorkerCommandEnvelope>(Encoding.UTF8.GetString(Convert.FromBase64String(line)));
    }

    internal static class WorkerMessageEnvelope
    {
        public static void Send(string kind, object payload)
        {
            var message = JObject.FromObject(payload);
            message.AddFirst(new JProperty("Kind", kind));
            Console.WriteLine("VY|" + message.ToString(Formatting.None));
        }

        public static JObject Decode(string line)
        {
            if (!line.StartsWith("VY|", StringComparison.Ordinal))
                return null;
            try
            {
                return JObject.Parse(line.Substring(3));
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
