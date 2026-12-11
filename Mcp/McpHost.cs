/***************************************************************************
 *
 *   UOAdmin                 : November 10, 2026
 *   copyright               : (C) 2026 Tomasello Software LLC.
 *   email                   : luke@tomasello.com
 *
 ***************************************************************************/

/***************************************************************************
 *
 *   This program is free software; you can redistribute it and/or modify
 *   it under the terms of the GNU General Public License as published by
 *   the Free Software Foundation; either version 2 of the License, or
 *   (at your option) any later version.
 *
 ***************************************************************************/

/* UOAdmin\Mcp\McpHost.cs
 * ChangeLog:
 *  12/10/2026, Luke (events websocket)
 *      Mount the loopback WebSocket event stream (Mcp\EventsSocket.cs) when uoadmin.json mcp.events is on:
 *      UseWebSockets plus terminal middleware for /events before MapMcp, so it short-circuits that one path
 *      and the rest falls through to the MCP endpoint. Same loopback Kestrel, same port; capped concurrent
 *      connections. Off by default.
 *  12/10/2026, Luke (agent chat + event watch)
 *      Register the two-way agent channel's tools (Mcp\UoaTools.cs). UoaChatTools (uoa_agent_poll /
 *      uoa_events_poll) is read/safe, registered whenever MCP is on. UoaSayTools (uoa_agent_say) is the
 *      agent's voice; registered only when mcp.allowChat (default true), the way UoaSendTools is gated by
 *      mcp.allowSend.
 *  11/26/2026, Adam (MCP visibility)
 *      Route typed MCP login requests through the console command queue.
 *      Register the raw send tool by default when MCP is enabled. Honor mcp.allowSend = false.
 *      A client attaching is announced: ConfigureSessionOptions (per session, on the initialize handshake) calls
 *      svc.Note("client connected"), so the console shows "(mcp) client connected" -- Adam knows an agent is on,
 *      not just when it acts. Debounced (ConnectQuiet): some clients open a fresh session per request, so we
 *      announce only after a quiet gap, not before every call -- the tool lines carry the ongoing activity.
 *  11/26/2026, Adam (MCP)
 *      First version. The optional in-process MCP server: a Kestrel host bound to loopback only (127.0.0.1),
 *      started alongside the console REPL and sharing the one UoaCommandService, so an AI agent and the
 *      keyboard act on the same session. Off unless uoadmin.json "mcp.enabled" is true; the port is
 *      "mcp.port" (default 8760). Web logging is cleared so the host never prints over the console. The
 *      transport is HTTP because stdio is the console's; it is deliberately loopback-bound, so there is no
 *      remote surface (no auth or TLS to maintain) -- UOAdmin already speaks securely to the game servers and
 *      we add none. See UOAdmin.Interface.DesignNotes.md.
 */

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using UOAdmin.Config;
using UOAdmin.Core;
using UOAdmin.Shell;

namespace UOAdmin.Mcp
{
    public sealed class McpHost
    {
        private readonly WebApplication m_App;
        public int Port { get; }

        // don't re-announce "client connected" within this gap: clients that open a fresh session per request
        // would otherwise print it before every call (the tool lines carry the ongoing activity)
        private static readonly TimeSpan ConnectQuiet = TimeSpan.FromSeconds(30);

        // cap on concurrent /events WebSocket connections: loopback, single operator -- a guard, not scaling
        private const int MaxEventClients = 16;

        private McpHost(WebApplication app, int port)
        {
            m_App = app;
            Port = port;
        }

        // Start the server if uoadmin.json turns it on; otherwise null (nothing listening). Non-blocking:
        // the host runs on its own threads and the console REPL keeps the main thread.
        public static McpHost? StartIfEnabled(AdminConfig config, UoaCommandService svc, Interpreter interpreter)
        {
            if (config.Mcp is not { Enabled: true } mcp)
                return null;

            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();                           // the console REPL owns the console
            builder.WebHost.ConfigureKestrel(k => k.ListenLocalhost(mcp.Port));   // 127.0.0.1 and ::1 only

            builder.Services.AddSingleton(interpreter);
            builder.Services.AddSingleton(svc);                         // the one shared command core

            // "client connected", once per session on initialize -- but some clients open a fresh session per
            // request, so debounce: announce only after a quiet gap, not before every call (the tool lines already
            // show the ongoing activity).
            DateTime lastConnect = DateTime.MinValue;
            object connectGate = new();
            var server = builder.Services
                .AddMcpServer()
                .WithHttpTransport(o =>
                {
                    o.ConfigureSessionOptions = (context, options, ct) =>
                    {
                        bool announce;
                        lock (connectGate)
                        {
                            DateTime now = DateTime.UtcNow;
                            announce = now - lastConnect > ConnectQuiet;
                            lastConnect = now;
                        }
                        if (announce)
                            svc.Note("client connected");
                        return Task.CompletedTask;
                    };
                })
                .WithTools<UoaTools>()
                .WithTools<UoaChatTools>();              // the read/safe poll tools (agent inbox + event feed): always on
            if (mcp.AllowSend)
                server.WithTools<UoaSendTools>();        // the raw escape hatch
            if (mcp.AllowChat)
                server.WithTools<UoaSayTools>();         // the agent's voice back into the console

            WebApplication app = builder.Build();
            // the loopback WebSocket event stream (opt-in): a push wake for the agent's feeds, so it reacts
            // without polling. Terminal middleware for /events before MapMcp, so it short-circuits that path
            // and everything else falls through to the MCP endpoint.
            if (mcp.Events)
            {
                app.UseWebSockets();
                EventsSocket events = new(svc, MaxEventClients);
                app.Use(async (context, next) =>
                {
                    if (context.Request.Path == "/events")
                        await events.HandleAsync(context);
                    else
                        await next(context);
                });
            }
            app.MapMcp();
            app.Start();                                                // throws here if the port is taken
            return new McpHost(app, mcp.Port);
        }

        public void Stop() => m_App.StopAsync().GetAwaiter().GetResult();
    }
}
