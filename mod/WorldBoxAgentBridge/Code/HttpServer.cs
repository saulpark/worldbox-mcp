using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using UnityEngine;

namespace WorldBoxAgentBridge
{
    public class HttpServer
    {
        private readonly HttpListener _listener = new HttpListener();
        private Thread _thread;
        private volatile bool _running;

        public void Start(int port)
        {
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            _listener.Stop();
            _listener.Close();
        }

        private void Loop()
        {
            while (_running)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = _listener.GetContext();
                }
                catch (Exception)
                {
                    if (!_running) return;
                    continue;
                }

                try
                {
                    HandleRequest(ctx);
                }
                catch (Exception ex)
                {
                    // Without this, an exception here would silently kill the
                    // background listener thread and take the whole bridge down.
                    Debug.LogError("[WorldBoxAgentBridge] HandleRequest threw: " + ex);
                }
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath;

            string kind;
            string requiredMethod;
            switch (path)
            {
                case "/health": kind = "health"; requiredMethod = "GET"; break;
                case "/state": kind = "state"; requiredMethod = "GET"; break;
                case "/capabilities": kind = "capabilities"; requiredMethod = "GET"; break;
                case "/event": kind = "event"; requiredMethod = "POST"; break;
                case "/rules": kind = "rules"; requiredMethod = "POST"; break;
                case "/terraform": kind = "terraform"; requiredMethod = "POST"; break;
                default: kind = null; requiredMethod = null; break;
            }

            if (kind == null)
            {
                WriteJson(ctx, 404, "{\"ok\":false,\"reason\":\"unknown endpoint\"}");
                return;
            }

            if (ctx.Request.HttpMethod != requiredMethod)
            {
                WriteJson(ctx, 405, "{\"ok\":false,\"reason\":\"method not allowed\"}");
                return;
            }

            if (kind == "health")
            {
                WriteJson(ctx, 200, "{\"ok\":true}");
                return;
            }

            string body = "";
            if (requiredMethod == "POST")
            {
                using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                {
                    body = reader.ReadToEnd();
                }
            }

            var command = new BridgeCommand { Kind = kind, Body = body };
            CommandQueue.Enqueue(command);

            if (!command.Done.Wait(TimeSpan.FromSeconds(5)))
            {
                WriteJson(ctx, 504, "{\"ok\":false,\"reason\":\"timed out waiting for game main thread\"}");
                return;
            }

            try
            {
                WriteJson(ctx, command.StatusCode, command.ResultJson ?? "{\"ok\":true}");
            }
            finally
            {
                command.Done.Dispose();
            }
        }

        private void WriteJson(HttpListenerContext ctx, int status, string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }
    }
}
