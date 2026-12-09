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
            "and as whom. Read-only.")]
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
        [Description("Run one raw line through the local UOAdmin console. Requires agent write. Staff commands " +
            "use the shard focus at dispatch. Returns the console output captured after the line runs.")]
        public static Task<SendResult> Send(
            UoaCommandService svc,
            Interpreter interpreter,
            [Description("One UOAdmin console line, such as [stats.")] string line,
            CancellationToken cancellationToken,
            [Description("Maximum seconds to collect output after dispatch (1-600).")] int waitSeconds = BridgeServer.DefaultWait,
            [Description("Optional case-insensitive text to wait for in console output.")] string? until = null,
            [Description("How many lines must contain until. Defaults to 1.")] int count = 1)
        {
            // announce the attempt up front, on every path -- so the operator sees what was tried even when it is
            // refused or malformed (the accepted path also echoes the resolved target at dispatch). Verbose by design.
            svc.Note("uoa_send " + line);
            return interpreter.QueueMcpSendAsync(line, waitSeconds, until, count, cancellationToken);
        }
    }

}
