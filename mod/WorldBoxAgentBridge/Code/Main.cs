using NCMS;
using UnityEngine;

namespace WorldBoxAgentBridge
{
    [ModEntry]
    public class Main : MonoBehaviour
    {
        private HttpServer _server;

        private void Awake()
        {
            _server = new HttpServer();
            _server.Start(8765);
            Capabilities.MarkLoaded("state", true);
            Debug.Log("[WorldBoxAgentBridge] listening on 127.0.0.1:8765");
        }

        private void Update()
        {
            CommandQueue.DrainOnMainThread(Dispatch);
        }

        private void Dispatch(BridgeCommand command)
        {
            switch (command.Kind)
            {
                case "capabilities":
                    command.StatusCode = 200;
                    command.ResultJson = Capabilities.ToJson();
                    break;
                case "state":
                    Hooks.StateHook.Handle(command);
                    break;
                default:
                    command.StatusCode = 501;
                    command.ResultJson = "{\"ok\":false,\"reason\":\"not implemented yet\"}";
                    break;
            }
        }

        private void OnDestroy()
        {
            _server?.Stop();
        }
    }
}
