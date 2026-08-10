using System;
using System.Collections.Concurrent;
using System.Threading;
using Newtonsoft.Json;

namespace WorldBoxAgentBridge
{
    public class BridgeCommand
    {
        public string Kind;
        public string Body;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        public string ResultJson;
        public int StatusCode = 200;
    }

    public static class CommandQueue
    {
        private static readonly ConcurrentQueue<BridgeCommand> _queue = new ConcurrentQueue<BridgeCommand>();

        public static void Enqueue(BridgeCommand command)
        {
            _queue.Enqueue(command);
        }

        // Must only be called from Unity's main thread (i.e. from inside Update()).
        public static void DrainOnMainThread(Action<BridgeCommand> execute)
        {
            while (_queue.TryDequeue(out var command))
            {
                try
                {
                    execute(command);
                }
                catch (Exception ex)
                {
                    command.StatusCode = 500;
                    command.ResultJson = JsonConvert.SerializeObject(new { ok = false, reason = ex.Message });
                }
                finally
                {
                    command.Done.Set();
                }
            }
        }
    }
}
