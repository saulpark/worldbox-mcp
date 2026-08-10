namespace WorldBoxAgentBridge.Hooks
{
    public static class PlagueHook
    {
        public static void Handle(BridgeCommand command, string target)
        {
            if (!long.TryParse(target, out var kingdomId))
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"target must be a kingdom id from /state\"}";
                return;
            }

            var kingdom = World.world.kingdoms.get(kingdomId);
            if (kingdom == null || kingdom.capital == null)
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"kingdom not found or has no capital\"}";
                return;
            }

            var tile = kingdom.capital.getTile();
            World.world.drop_manager.spawn(tile, "plague");

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
