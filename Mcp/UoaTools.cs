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

/* UOAdmin\Mcp\UoaTools.cs
 * ChangeLog:
 *  12/10/2026, Luke (events url discovery)
 *      uoa_status now describes eventsUrl: the event stream's WebSocket address when it is enabled, so a
 *      connected agent discovers the push endpoint from the MCP surface instead of being told the URL out
 *      of band (the WebSocket is not itself an MCP tool). BuildStatus fills it.
 *  12/10/2026, Luke (agent chat + event watch)
 *      The two-way agent channel's tools, over the rings on UoaCommandService. UoaChatTools (read/safe,
 *      always on with MCP): uoa_agent_poll drains the operator's @agent lines, uoa_events_poll drains the
 *      shard event feed an agent watches to enforce a standing order -- both cursor-based (afterSeq/LastSeq)
 *      so a poll loop never sees a line twice, each Note()ing its drain count. UoaSayTools: uoa_agent_say
 *      prints one line as the agent talking back (Interpreter.AgentSay, magenta) -- chat, not a command, so
 *      no write gate; registered only when mcp.allowChat (McpHost), mirroring uoa_send behind allowSend.
 *      Also: uoa_send gains an optional shard target -- route a staff command to one shard for this command
 *      only, resolved and verified in game at dispatch (on the console thread, so focus can't move under it),
 *      leaving the operator's focus untouched. So an agent can watch against ALL and jail on the one shard
 *      the event names without disturbing the console.
 *  11/27/2026, Adam (MCP visibility)
 *      uoa_send announces the attempted line at entry (svc.Note), so every raw send -- accepted, denied, or
 *      malformed -- opens with a "(mcp) uoa_send <line>" console line. Before, the early-return paths (bad args,
 *      access denied, nothing in focus) showed only a refusal or nothing, so the operator could not see what an
 *      agent tried to run. Verbose by default; selective muting can come later.
 *  11/26/2026, Adam (MCP visibility)
 *      Add a bounded, cancellable readiness probe for a named shard.
 *      Announce the new focus after selecting it. Add local login using operator-enabled write access and cached credentials.
 *      Expose an optional raw send tool with the local write gate and the bridge output collection policy.
 *      Each tool calls svc.Note(...) so the console shows the call ("(mcp) uoa_select sp"): the operator sees
 *      what an agent did, not just the result returned to it.
 *  11/26/2026, Adam (MCP)
 *      First version. The MCP tools: thin wrappers over the one shared UoaCommandService (injected from DI),
 *      so an AI agent calls the same command core the console does and sees the same session. The return
 *      values are the service's own records (StatusSnapshot, SelectResult), serialized to JSON by the SDK --
 *      the structured contract, not scraped console text. Read/safe verbs only for now: uoa_status and
 *      uoa_select. The raw passthrough (uoa_send) and the async verbs (login, await-up) come later, the
 *      raw one gated.
 */

using System.ComponentModel;
using ModelContextProtocol.Server;
using UOAdmin.Core;
using UOAdmin.Shell;

namespace UOAdmin.Mcp
{
    [McpServerToolType]
    public sealed class UoaTools
    {
        [McpServerTool(Name = "uoa_status")]
        [Description("Where UOAdmin stands: the active profile and its host, the login server port, the focus " +
            "(the shards the console is narrowed to; null = all), and every shard session -- which are in game " +
            "and as whom. When the event stream is enabled, eventsUrl is its WebSocket address (subscribe to it " +
            "for push instead of polling uoa_events_poll); otherwise eventsUrl is null. Read-only.")]
        public static StatusSnapshot Status(UoaCommandService svc)
        {
            svc.Note("uoa_status");
            return svc.BuildStatus();
        }

        [McpServerTool(Name = "uoa_select")]
        [Description("Focus UOAdmin on one or more shards, or all of them. This is the shared console focus: it " +
            "narrows what status, logout and staff commands act on. Returns the focus after the change.")]
        public static SelectResult Select(
            UoaCommandService svc,
            [Description("The shard(s) to focus: an alias (UP), a server-list name (Angel Island), or a unique " +
                "start of one (ang); several separated by spaces (UP AI) or commas; or \"all\" for every shard.")]
            string shards)
        {
            SelectResult result = svc.SelectFocus(shards);
            svc.Note("uoa_select " + shards);
            return result;
        }

        [McpServerTool(Name = "uoa_await_up")]
        [Description("Wait briefly for a shard to answer its login-readiness status probe. Uses the active profile, " +
            "independent of the console focus. Read-only.")]
        public static Task<AwaitUpResult> AwaitUp(
            UoaCommandService svc,
            [Description("A configured shard name or alias, such as TC or Administrative.")] string shard,
            CancellationToken cancellationToken,
            [Description("Maximum number of seconds to wait, from 1 to 20. Defaults to 10.")] int timeoutSeconds = 10)
        {
            svc.Note($"uoa_await_up {shard} ({timeoutSeconds}s)");
            return svc.AwaitUpAsync(shard, timeoutSeconds, cancellationToken);
        }

        [McpServerTool(Name = "uoa_login")]
        [Description("Log in to a local shard using its configured cached credentials. Requires agent write. " +
            "Returns per-shard results. With no shard, uses the console focus.")]
        public static Task<LoginResult> Login(
            UoaCommandService svc,
            Interpreter interpreter,
            CancellationToken cancellationToken,
            [Description("Shard name or alias, such as TC. Omit to use the console focus.")] string? shard = null,
            [Description("Connect directly to the shard port. Defaults to login-server routing.")] bool direct = false)
        {
            string target = shard?.Trim() ?? "";
            svc.Note($"uoa_login {(target.Length == 0 ? "focus" : target)}");
            return interpreter.QueueMcpLoginAsync(new LoginRequest(target, direct), cancellationToken);
        }
    }

    [McpServerToolType]
    public sealed class UoaSendTools
    {
        [McpServerTool(Name = "uoa_send")]
        [Description("Run one raw line through the local UOAdmin console. Requires agent write. A staff command " +
            "goes to the shard focus at dispatch, unless you pass shard to target one shard for this command " +
            "only. Returns the console output captured after the line runs.")]
        public static Task<SendResult> Send(
            UoaCommandService svc,
            Interpreter interpreter,
            [Description("One UOAdmin console line, such as [stats.")] string line,
            CancellationToken cancellationToken,
            [Description("Maximum seconds to collect output after dispatch (1-600).")] int waitSeconds = BridgeServer.DefaultWait,
            [Description("Optional case-insensitive text to wait for in console output.")] string? until = null,
            [Description("How many lines must contain until. Defaults to 1.")] int count = 1,
            [Description("Optional: route this staff command to one shard (its server-list name or alias, e.g. " +
                "Music Conservatory) for this command only, without changing the console focus. Resolved and " +
                "verified in game at dispatch; refused if that shard is not in game. Omit to use the focus.")]
            string? shard = null)
        {
            // announce the attempt up front, on every path -- so the operator sees what was tried even when it is
            // refused or malformed (the accepted path also echoes the resolved target at dispatch). Verbose by design.
            svc.Note(shard is { Length: > 0 } ? $"uoa_send [{shard}] {line}" : "uoa_send " + line);
            return interpreter.QueueMcpSendAsync(line, waitSeconds, until, count, shard, cancellationToken);
        }
    }

    // the result of uoa_agent_say: whether the line was shown, and why not if it wasn't
    public sealed record AgentSayResult(bool Shown, UoaErrorCode Code, string? Detail);

    // the read/safe half of the two-way agent channel: drain the operator's messages and the shard event feed.
    // Always registered with MCP (no write gate -- reading what the operator typed, or what a shard broadcast,
    // never acts on anything). Both poll by cursor so the agent's loop never sees a line twice.
    [McpServerToolType]
    public sealed class UoaChatTools
    {
        [McpServerTool(Name = "uoa_agent_poll")]
        [Description("Drain the operator messages typed to the agent (@agent/@mikey/...) since the caller's " +
            "cursor, oldest first. Pass the LastSeq you get back as afterSeq next time so a line is never seen " +
            "twice. Read-only.")]
        public static AgentInbox AgentPoll(
            UoaCommandService svc,
            [Description("Return only messages after this sequence number. Omit (0) on the first call; then pass " +
                "back the LastSeq you received.")]
            long afterSeq = 0)
        {
            AgentInbox inbox = svc.DrainAgentMessages(afterSeq);
            svc.Note($"uoa_agent_poll ({inbox.Messages.Count} msg)");
            return inbox;
        }

        [McpServerTool(Name = "uoa_events_poll")]
        [Description("Drain the shard event lines UOAdmin has received (and painted) since the caller's cursor, " +
            "oldest first -- the feed an agent watches to enforce a standing order. Pass the LastSeq you get back " +
            "as afterSeq next time. Optionally narrow to one shard and/or a case-insensitive substring. Read-only.")]
        public static EventFeed EventsPoll(
            UoaCommandService svc,
            [Description("Return only events after this sequence number. Omit (0) on the first call; then pass " +
                "back the LastSeq you received.")]
            long afterSeq = 0,
            [Description("Optional: only events from this shard (its server-list name, e.g. Music Conservatory).")]
            string? shard = null,
            [Description("Optional: only events whose text contains this (case-insensitive).")]
            string? contains = null)
        {
            EventFeed feed = svc.DrainEvents(afterSeq, shard, contains);
            svc.Note($"uoa_events_poll ({feed.Events.Count} event)");
            return feed;
        }
    }

    // the agent's voice: speak one line back into the console. Chat, not a command -- it cannot touch a shard,
    // so it carries no write gate; it is registered only when uoadmin.json mcp.allowChat is true (see McpHost),
    // the same way uoa_send is registered only behind mcp.allowSend.
    [McpServerToolType]
    public sealed class UoaSayTools
    {
        [McpServerTool(Name = "uoa_agent_say")]
        [Description("Print one line into the UOAdmin console as the agent speaking back to the operator " +
            "(magenta, above the prompt). This is chat, not a command: it cannot touch a shard -- use uoa_send " +
            "for that. Kept to one line; long text is truncated.")]
        public static AgentSayResult Say(
            Interpreter interpreter,
            [Description("The line to say to the operator.")] string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new AgentSayResult(false, UoaErrorCode.BadArgs, "Nothing to say.");
            interpreter.AgentSay(text);
            return new AgentSayResult(true, UoaErrorCode.None, null);
        }
    }

}
