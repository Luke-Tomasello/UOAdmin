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

/* UOAdmin\Mcp\EventsSocket.cs
 * ChangeLog:
 *  12/10/2026, Luke (events websocket)
 *      First version. The loopback WebSocket event stream (ws://127.0.0.1:<mcp.Port>/events), opt-in via
 *      uoadmin.json mcp.events, mounted by McpHost. A push wake for the agent's two feeds so it reacts
 *      without polling (Claude Code's self-timer floors at ~60s; this is sub-second). The ring stays the
 *      source of truth: UoaCommandService.EventAppended/AgentAppended are bare wake signals and the per-
 *      connection writer reads the ring by cursor, so replay and live delivery share one ordering and no
 *      append is missed between replay and registration. Enveloped text frames: ready / event / inbox / gap.
 *      The shard feed defaults to category=Command (GM actions), so routine lines don't wake the watch; the
 *      inbox is a lightweight nudge (the client fetches the order with uoa_agent_poll). Read-only out --
 *      it carries events out and accepts nothing in; enforcement stays on write-gated uoa_send. Loopback +
 *      Origin validation gate it (reject any browser-page origin). A lagging client gets a gap frame then is
 *      closed on a send deadline -- no limping. A receive loop detects client close (.NET 8 keepalive has no
 *      missed-pong timeout); outstanding sends cancel on shutdown.
 */

using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using UOAdmin.Core;

namespace UOAdmin.Mcp
{
    // The loopback WebSocket event stream. One writer per connection; the ring is the source of truth and
    // EventAppended/AgentAppended are only "re-read" signals. Read-only out.
    public sealed class EventsSocket
    {
        private readonly UoaCommandService m_Svc;
        private readonly int m_MaxClients;
        private int m_Clients;

        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly TimeSpan SendDeadline = TimeSpan.FromSeconds(10);

        public EventsSocket(UoaCommandService svc, int maxClients)
        {
            m_Svc = svc;
            m_MaxClients = maxClients;
        }

        public async Task HandleAsync(HttpContext ctx)
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            // Origin validation: a non-browser client (Monitor) sends no Origin. Reject any page origin so a
            // local browser tab can't tap the staff feed.
            if (!string.IsNullOrEmpty(ctx.Request.Headers["Origin"].ToString()))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (Interlocked.Increment(ref m_Clients) > m_MaxClients)
            {
                Interlocked.Decrement(ref m_Clients);
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            try
            {
                using WebSocket socket = await ctx.WebSockets.AcceptWebSocketAsync();
                await RunAsync(ctx, socket);
            }
            finally
            {
                Interlocked.Decrement(ref m_Clients);
            }
        }

        private async Task RunAsync(HttpContext ctx, WebSocket socket)
        {
            IQueryCollection q = ctx.Request.Query;
            string? shard = Clean(q["shard"].ToString());
            string? category = q.ContainsKey("category") ? Clean(q["category"].ToString()) : "Command";   // default: GM actions only
            string? contains = Clean(q["contains"].ToString());
            long afterSeq = long.TryParse(q["afterSeq"].ToString(), out long parsed) ? parsed : -1;
            string? streamIdParam = Clean(q["streamId"].ToString());

            Guid streamId = m_Svc.StreamId;
            (long firstSeq, long lastSeq) = m_Svc.EventRange;

            // fresh watch starts at head; a reconnect resumes from its cursor only within the same stream
            long eventCursor = afterSeq >= 0 && streamIdParam == streamId.ToString() ? afterSeq : lastSeq;
            long agentCursor = m_Svc.AgentHeadSeq;

            // register the wake BEFORE the first replay, so no append is missed between replay and registration
            SemaphoreSlim wake = new(0, 1);
            void OnWake()
            {
                try { wake.Release(); }
                catch (SemaphoreFullException) { }
            }
            m_Svc.EventAppended += OnWake;
            m_Svc.AgentAppended += OnWake;

            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            // a receive loop detects client close/abort -- .NET 8 keepalive has no missed-pong timeout, so we
            // don't lean on it. Only receives here; the writer below is the sole sender (never a concurrent send).
            _ = Task.Run(async () =>
            {
                byte[] buffer = new byte[256];
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        WebSocketReceiveResult r = await socket.ReceiveAsync(buffer, cts.Token);
                        if (r.MessageType == WebSocketMessageType.Close)
                            break;
                    }
                }
                catch { }
                finally { cts.Cancel(); }
            });

            try
            {
                await SendAsync(socket, new { type = "ready", streamId, profile = m_Svc.Profile.Name, firstSeq, lastSeq }, cts.Token);
                while (!cts.IsCancellationRequested)
                {
                    EventFeed feed = m_Svc.DrainEvents(eventCursor, shard, contains, category);
                    if (eventCursor < feed.FirstSeq - 1)
                    {
                        // the ring evicted events past our cursor: warn (if we still can) and close -- don't limp
                        await SendAsync(socket, new { type = "gap", firstSeq = feed.FirstSeq }, cts.Token);
                        break;
                    }
                    foreach (ShardEvent ev in feed.Events)
                        await SendAsync(socket, new { type = "event", @event = ev }, cts.Token);
                    eventCursor = feed.LastSeq;

                    long agentHead = m_Svc.AgentHeadSeq;
                    if (agentHead > agentCursor)
                    {
                        await SendAsync(socket, new { type = "inbox", lastSeq = agentHead }, cts.Token);
                        agentCursor = agentHead;
                    }

                    await wake.WaitAsync(cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            finally
            {
                m_Svc.EventAppended -= OnWake;
                m_Svc.AgentAppended -= OnWake;
                cts.Cancel();
                if (socket.State == WebSocketState.Open)
                {
                    try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None); }
                    catch { }
                }
            }
        }

        // one writer, so never a concurrent send; a stuck socket hits the deadline and the finally closes it
        private static async Task SendAsync(WebSocket socket, object frame, CancellationToken ct)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(frame, Json);
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(SendDeadline);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, deadline.Token);
        }

        private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
