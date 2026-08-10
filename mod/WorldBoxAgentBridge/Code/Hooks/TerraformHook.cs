using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace WorldBoxAgentBridge.Hooks
{
    public static class TerraformHook
    {
        private static readonly HashSet<string> ValidTileTypes = new HashSet<string>
        {
            "tile_deep_ocean", "tile_close_ocean", "tile_shallow_waters", "tile_sand",
            "tile_soil", "tile_high_soil", "tile_hills", "tile_mountains", "tile_summit"
        };

        private static bool IsValidTileType(string tileType)
        {
            return ValidTileTypes.Contains(tileType);
        }

        public static void Handle(BridgeCommand command)
        {
            if (World.world == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"no world loaded yet\"}";
                return;
            }

            int x, y;
            string action, tileType;
            try
            {
                var body = JObject.Parse(command.Body);
                if (body["x"] == null || body["y"] == null)
                {
                    command.StatusCode = 400;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"x and y are required\"}";
                    return;
                }
                x = body.Value<int>("x");
                y = body.Value<int>("y");
                action = body.Value<string>("action");
                tileType = body.Value<string>("tileType");
            }
            catch (Exception)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"malformed JSON body\"}";
                return;
            }

            var tile = World.world.GetTile(x, y);
            if (tile == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"coordinates out of bounds\"}";
                return;
            }

            switch (action)
            {
                case "set_tile_type":
                    if (string.IsNullOrEmpty(tileType))
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"tileType is required for set_tile_type\"}";
                        return;
                    }
                    if (!IsValidTileType(tileType))
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"unknown tile type\"}";
                        return;
                    }
                    AssetManager.powers.drawTiles(tile, tileType);
                    break;
                case "raise":
                    AssetManager.powers.drawShovelPlus(tile, "shovel_plus");
                    break;
                case "lower":
                    AssetManager.powers.drawShovelMinus(tile, "shovel_minus");
                    break;
                default:
                    command.StatusCode = 400;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"unknown terraform action\"}";
                    return;
            }

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
