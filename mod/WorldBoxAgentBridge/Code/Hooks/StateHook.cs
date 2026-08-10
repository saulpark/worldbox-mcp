using System.Text;

namespace WorldBoxAgentBridge.Hooks
{
    public static class StateHook
    {
        public static void Handle(BridgeCommand command)
        {
            var sb = new StringBuilder();
            sb.Append("{\"kingdoms\":[");

            bool first = true;
            foreach (var kingdom in World.world.kingdoms.list)
            {
                if (!first) sb.Append(",");
                first = false;
                sb.Append("{\"id\":\"").Append(kingdom.getID()).Append("\",")
                  .Append("\"name\":\"").Append(EscapeJson(kingdom.data.name)).Append("\",")
                  .Append("\"race\":\"").Append(EscapeJson(kingdom.data.original_actor_asset)).Append("\",")
                  .Append("\"population\":").Append(kingdom.getPopulationTotal()).Append(",")
                  .Append("\"atWar\":").Append(kingdom.hasEnemies() ? "true" : "false")
                  .Append("}");
            }

            sb.Append("],\"tick\":").Append(World.world.map_stats.history_current_year)
              .Append(",\"activeDisasters\":[]}");

            command.StatusCode = 200;
            command.ResultJson = sb.ToString();
        }

        private static string EscapeJson(string value)
        {
            return (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
