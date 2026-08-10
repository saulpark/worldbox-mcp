namespace WorldBoxAgentBridge.Hooks
{
    public static class RulesHook
    {
        public static void Handle(BridgeCommand command, string param, double value)
        {
            switch (param)
            {
                case "time_scale":
                    if (Config.time_scale_asset == null)
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"no world loaded yet\"}";
                        return;
                    }
                    Config.time_scale_asset.multiplier = (float)value;
                    break;
                case "growth_rate":
                    command.StatusCode = 501;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"growth_rate not implemented in this version\"}";
                    return;
                default:
                    command.StatusCode = 400;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"unknown rule param\"}";
                    return;
            }

            command.StatusCode = 200;
            command.ResultJson = "{\"ok\":true}";
        }
    }
}
