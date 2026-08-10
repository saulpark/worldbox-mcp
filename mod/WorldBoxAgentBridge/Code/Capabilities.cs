using System.Collections.Generic;
using System.Text;

namespace WorldBoxAgentBridge
{
    public static class Capabilities
    {
        private static readonly Dictionary<string, bool> _loaded = new Dictionary<string, bool>
        {
            { "state", false },
            { "event.spawn_actor", false },
            { "event.plague", false },
            { "event.disaster", false },
            { "rules.time_scale", false },
            { "rules.growth_rate", false },
        };

        public static void MarkLoaded(string name, bool loaded)
        {
            _loaded[name] = loaded;
        }

        public static string ToJson()
        {
            var sb = new StringBuilder("{\"capabilities\":[");
            bool first = true;
            foreach (var kv in _loaded)
            {
                if (!first) sb.Append(",");
                first = false;
                sb.Append("{\"name\":\"").Append(kv.Key).Append("\",\"loaded\":").Append(kv.Value ? "true" : "false").Append("}");
            }
            sb.Append("]}");
            return sb.ToString();
        }
    }
}
