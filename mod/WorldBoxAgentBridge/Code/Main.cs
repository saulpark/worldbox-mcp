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
            Capabilities.MarkLoaded("event.spawn_actor", true);
            Capabilities.MarkLoaded("event.plague", true);
            Capabilities.MarkLoaded("event.disaster", true);
            Capabilities.MarkLoaded("rules.time_scale", true);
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
                case "event":
                {
                    Newtonsoft.Json.Linq.JObject body;
                    try
                    {
                        body = Newtonsoft.Json.Linq.JObject.Parse(command.Body);
                    }
                    catch (Newtonsoft.Json.JsonException)
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"malformed JSON body\"}";
                        break;
                    }
                    var type = body.Value<string>("type");
                    var target = body.Value<string>("target");
                    var race = body.Value<string>("race");
                    switch (type)
                    {
                        case "spawn_actor":
                            Hooks.SpawnActorHook.Handle(command, target, race);
                            break;
                        case "plague":
                            Hooks.PlagueHook.Handle(command, target);
                            break;
                        case "disaster":
                            Hooks.DisasterHook.Handle(command, target);
                            break;
                        default:
                            command.StatusCode = 501;
                            command.ResultJson = "{\"ok\":false,\"reason\":\"event type not implemented yet\"}";
                            break;
                    }
                    break;
                }
                case "rules":
                {
                    Newtonsoft.Json.Linq.JObject body;
                    try
                    {
                        body = Newtonsoft.Json.Linq.JObject.Parse(command.Body);
                    }
                    catch (Newtonsoft.Json.JsonException)
                    {
                        command.StatusCode = 400;
                        command.ResultJson = "{\"ok\":false,\"reason\":\"malformed JSON body\"}";
                        break;
                    }
                    var param = body.Value<string>("param");
                    var value = body.Value<double>("value");
                    Hooks.RulesHook.Handle(command, param, value);
                    break;
                }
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
