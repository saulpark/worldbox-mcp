using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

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
            var payload = new
            {
                capabilities = _loaded.Select(kv => new { name = kv.Key, loaded = kv.Value })
            };
            return JsonConvert.SerializeObject(payload);
        }
    }
}
