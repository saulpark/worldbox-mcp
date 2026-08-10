namespace WorldBoxAgentBridge.Hooks
{
    public static class DisasterHook
    {
        public static void Handle(BridgeCommand command, string target)
        {
            if (!TargetResolver.TryResolveTarget(command, target, out _, out var tile)) return;

            Meteorite.spawnMeteoriteDisaster(tile);

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
