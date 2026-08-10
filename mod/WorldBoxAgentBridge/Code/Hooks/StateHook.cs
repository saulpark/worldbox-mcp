using System.Collections.Generic;
using Newtonsoft.Json;

namespace WorldBoxAgentBridge.Hooks
{
    public static class StateHook
    {
        public static void Handle(BridgeCommand command)
        {
            if (World.world == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"no world loaded yet\"}";
                return;
            }

            var kingdoms = new List<object>();
            foreach (var kingdom in World.world.kingdoms.list)
            {
                kingdoms.Add(new
                {
                    id = kingdom.getID().ToString(),
                    name = kingdom.data.name ?? "",
                    race = kingdom.data.original_actor_asset ?? "",
                    population = kingdom.getPopulationTotal(),
                    atWar = kingdom.hasEnemies()
                });
            }

            var payload = new
            {
                kingdoms,
                tick = World.world.map_stats.history_current_year,
                activeDisasters = new object[0],
                mapWidth = World.world.tiles_map.GetLength(0),
                mapHeight = World.world.tiles_map.GetLength(1)
            };

            command.StatusCode = 200;
            command.ResultJson = JsonConvert.SerializeObject(payload);
        }
    }
}
