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
            Debug.Log("[WorldBoxAgentBridge] listening on 127.0.0.1:8765");
        }

        private void Update()
        {
            CommandQueue.DrainOnMainThread(Dispatch);
        }

        private void Dispatch(BridgeCommand command)
        {
            command.StatusCode = 501;
            command.ResultJson = "{\"ok\":false,\"reason\":\"not implemented yet\"}";
        }

        private void OnDestroy()
        {
            _server?.Stop();
        }
    }
}
