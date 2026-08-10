namespace WorldBoxAgentBridge.Hooks
{
    public static class SpawnActorHook
    {
        public static void Handle(BridgeCommand command, string target, string race)
        {
            if (string.IsNullOrEmpty(race))
            {
                command.StatusCode = 400;
                command.ResultJson = "{\"ok\":false,\"reason\":\"race is required for spawn_actor\"}";
                return;
            }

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
            var actor = World.world.units.createNewUnit(race, tile, pAdultAge: true);
            actor.joinKingdom(kingdom);

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
