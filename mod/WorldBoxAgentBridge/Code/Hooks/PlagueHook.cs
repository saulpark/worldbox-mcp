namespace WorldBoxAgentBridge.Hooks
{
    public static class PlagueHook
    {
        public static void Handle(BridgeCommand command, string target)
        {
            if (!TargetResolver.TryResolveTarget(command, target, out _, out var tile)) return;

            World.world.drop_manager.spawn(tile, "plague");

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
