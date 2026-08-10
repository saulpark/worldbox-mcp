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

            if (!TargetResolver.TryResolveTarget(command, target, out var kingdom, out var tile)) return;

            var actor = World.world.units.createNewUnit(race, tile, pAdultAge: true);
            actor.joinKingdom(kingdom);

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
