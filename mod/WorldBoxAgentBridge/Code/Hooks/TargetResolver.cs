namespace WorldBoxAgentBridge.Hooks
{
    public static class TargetResolver
    {
        public static bool TryResolveTarget(BridgeCommand command, string target, out Kingdom kingdom, out WorldTile tile)
        {
            kingdom = null;
            tile = null;

            if (World.world == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"no world loaded yet\"}";
                return false;
            }

            if (!long.TryParse(target, out var kingdomId))
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"target must be a kingdom id from /state\"}";
                return false;
            }

            kingdom = World.world.kingdoms.get(kingdomId);
            if (kingdom == null || kingdom.capital == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"kingdom not found or has no capital\"}";
                return false;
            }

            tile = kingdom.capital.getTile();
            return true;
        }
    }
}
