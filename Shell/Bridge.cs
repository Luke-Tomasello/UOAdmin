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

/* UOAdmin\Shell\Bridge.cs
 * ChangeLog:
 *  11/11/2026, Adam
 *      First version (bridge steps B2-B3). The Claude bridge: a Windows named pipe, UOAdmin.<user>, that only
 *      this Windows user can open (PipeOptions.CurrentUserOnly); nothing listens on the network. One request,
 *      one answer:
 *        status                    the prompt, Claude's access, the sessions
 *        read [n]                  the last n transcript lines (40)
 *        send <wait> <line>        run the line as if typed at the prompt, then answer with what followed:
 *                                  collected until 2 s pass with nothing new, or <wait> seconds
 *      What Claude may do is Adam's to set, at the keyboard only: claude off|read|write (read at every start).
 *      A sent line goes through the prompt, never around it (LineEditor.Inject): it runs on the console's own
 *      thread, in order with Adam's lines, and waits while Adam is halfway through typing one (30 s, then
 *      "busy"). It shows in magenta as "(claude) L:All> ...".
 *      The pipe never holds UOAdmin up: it waits on a background thread, and every exchange has a timeout.
 *      The client is the same exe: UOAdmin --send [--wait n] <line> | --read [n] | --status.
 *  11/20/2026, Adam (agent bridge)
 *      Use agent naming in the console and retain the existing bridge protocol.
 *  11/21/2026, Adam (agent bridge wording)
 *      The refusal names no one: only the operator changes agent access, at the keyboard (it said "only Adam").
 *  11/21/2026, Adam (send until)
 *      UOAdmin --send [--wait n] [--until text [--count n]] <line>: with --until, what follows the line is collected
 *      until <count> lines (1) contain the text (any case; the line's own echo never counts), however long the
 *      silences; --wait is still the limit, and a timeout says so ("timed out ... waiting for ..."). Without it, as
 *      before: until 2 s of quiet. A harness that prints "running" and reports seconds later was cut off at the
 *      quiet; an all-shard [save is waited for with --until "World save complete" --count 8. Request: sendu <wait>
 *      <count> <until, base64> <line> (send is unchanged).
 *  11/26/2026, Adam (raw MCP send)
 *      Share the existing console reply collection with the MCP send tool.
 */

using System.IO.Pipes;
using System.Text;

namespace UOAdmin.Shell
{
    public enum AgentAccess { Off, Read, Write }

    public sealed class BridgeServer
    {
        public static string PipeName => "UOAdmin." + Environment.UserName;

        public const int DefaultWait = 15;
        public const int MaxWait = 600;
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(30);

        private readonly Interpreter m_Interpreter;
        private readonly LineEditor m_Editor;

        public BridgeServer(Interpreter interpreter, LineEditor editor)
        {
            m_Interpreter = interpreter;
            m_Editor = editor;
        }

        public void Start() => _ = Task.Run(LoopAsync);

        private async Task LoopAsync()
        {
            while (true)
            {
                NamedPipeServerStream server;
                try
                {
                    server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                }
                catch (IOException)
                {
                    Console.WriteLine("Agent bridge unavailable: another UOAdmin has it.");
                    return;
                }

                using (server)
                {
                    try
                    {
                        await server.WaitForConnectionAsync();
                        await HandleAsync(server);
                    }
                    catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is ObjectDisposedException)
                    {
                        // the client went away, or took too long: drop it and wait for the next
                    }
                }
            }
        }

        private async Task HandleAsync(NamedPipeServerStream pipe)
        {
            string? request;
            using (CancellationTokenSource timeout = new(RequestTimeout))
            {
                StreamReader reader = new(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                request = await reader.ReadLineAsync(timeout.Token);
            }

            string answer = await AnswerAsync(request?.Trim() ?? "");
            StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, leaveOpen: true);
            await writer.WriteAsync(answer);
            await writer.FlushAsync();
            pipe.WaitForPipeDrain();
        }

        private async Task<string> AnswerAsync(string request)
        {
            AgentAccess access = m_Interpreter.Access;
            if (access == AgentAccess.Off)
                return "Agent access is off (use agent read or agent write at the keyboard).\n";

            int space = request.IndexOf(' ');
            string verb = (space < 0 ? request : request[..space]).ToLowerInvariant();
            string rest = space < 0 ? "" : request[(space + 1)..];

            switch (verb)
            {
                case "status":
                    return m_Interpreter.BridgeStatus();

                case "read":
                    int count = int.TryParse(rest, out int n) && n > 0 ? n : 40;
                    return string.Join("\n", Transcript.Recent(count)) + "\n";

                case "send":
                    if (access != AgentAccess.Write)
                        return "Refused: Agent access is read-only (use agent write at the keyboard).\n";
                    int wsp = rest.IndexOf(' ');
                    int wait = wsp > 0 && int.TryParse(rest[..wsp], out int w) ? Math.Clamp(w, 1, MaxWait) : DefaultWait;
                    string line = wsp > 0 ? rest[(wsp + 1)..].Trim() : "";
                    if (line.Length == 0)
                        return "Nothing to send.\n";
                    if (Interpreter.IsAccessCommand(line))
                        return "Refused: only the operator changes agent access, at the keyboard.\n";
                    return await SendAsync(line, TimeSpan.FromSeconds(wait), null, 0);

                case "sendu":
                    // sendu <wait> <count> <until, base64 UTF-8> <line>: collect until <count> lines contain <until>
                    if (access != AgentAccess.Write)
                        return "Refused: Agent access is read-only (use agent write at the keyboard).\n";
                    string[] parts = rest.Split(' ', 4);
                    if (parts.Length < 4 || !int.TryParse(parts[0], out int uw) || !int.TryParse(parts[1], out int uc))
                        return "Usage: sendu <wait> <count> <until (base64)> <line>\n";
                    string until;
                    try { until = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2])); }
                    catch (FormatException) { return "sendu: the until text isn't base64.\n"; }
                    string uline = parts[3].Trim();
                    if (uline.Length == 0 || until.Length == 0)
                        return "Nothing to send.\n";
                    if (Interpreter.IsAccessCommand(uline))
                        return "Refused: only the operator changes agent access, at the keyboard.\n";
                    return await SendAsync(uline, TimeSpan.FromSeconds(Math.Clamp(uw, 1, MaxWait)), until, Math.Max(1, uc));

                default:
                    return "Requests: status | read [n] | send <wait> <line> | sendu <wait> <count> <until (base64)> <line>\n";
            }
        }

        // the line goes to the prompt; what's printed from then on comes back, until things go quiet (or, with until,
        //  until <count> lines contain that text, however long the silences: --wait is still the limit)
        private async Task<string> SendAsync(string line, TimeSpan wait, string? until, int count)
        {
            InjectedLine injected = new(line);
            using ConsoleReplyCapture output = new(() => injected.Taken, until);
            m_Editor.Inject(injected);
            if (!await Task.Run(() => injected.TakenEvent.Wait(BusyTimeout)))
            {
                injected.Cancelled = true;
                return "Busy: a line is being typed at the UOAdmin prompt. Nothing was sent.\n";
            }

            var (lines, matched) = await output.ReadAsync(wait, count);
            string answer = string.Join("\n", lines) + "\n";
            if (until != null && matched < count)
                answer += string.Format("(timed out after {0:0} s waiting for '{1}': {2} of {3} lines)\n", wait.TotalSeconds, until, matched, count);
            return answer;
        }
    }

    // a line from the bridge, waiting for the prompt to take it
    public sealed class InjectedLine
    {
        public string Text { get; }
        public volatile bool Taken;
        public volatile bool Cancelled;
        public ManualResetEventSlim TakenEvent { get; } = new(false);

        public InjectedLine(string text)
        {
            Text = text;
        }
    }

    // UOAdmin --send [--wait n] [--until text [--count n]] <line> | --read [n] | --status: talk to the UOAdmin that's
    //  running, print, exit
    public static class BridgeClient
    {
        public static bool IsClientCommand(string[] args) =>
            args.Length > 0 && (args[0] == "--send" || args[0] == "--read" || args[0] == "--status");

        public static int Run(string[] args)
        {
            string request;
            int wait = BridgeServer.DefaultWait;
            switch (args[0])
            {
                case "--status":
                    request = "status";
                    break;
                case "--read":
                    request = "read " + (args.Length > 1 ? args[1] : "");
                    break;
                default:
                    // options before the line, in any order: --wait n, --until text, --count n
                    int i = 1, count = 1;
                    string? until = null;
                    while (i + 1 < args.Length && args[i].StartsWith("--"))
                    {
                        if (args[i] == "--wait" && int.TryParse(args[i + 1], out int w))
                            wait = Math.Clamp(w, 1, BridgeServer.MaxWait);
                        else if (args[i] == "--until")
                            until = args[i + 1];
                        else if (args[i] == "--count" && int.TryParse(args[i + 1], out int c))
                            count = Math.Max(1, c);
                        else
                            break;
                        i += 2;
                    }
                    string line = string.Join(" ", args.Skip(i));
                    request = string.IsNullOrEmpty(until)
                        ? $"send {wait} {line}"
                        : $"sendu {wait} {count} {Convert.ToBase64String(Encoding.UTF8.GetBytes(until))} {line}";
                    break;
            }

            try
            {
                using NamedPipeClientStream pipe = new(".", BridgeServer.PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                pipe.Connect(2000);
                StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                writer.WriteLine(request);

                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(wait + 45));
                StreamReader reader = new(pipe, Encoding.UTF8);
                string answer = reader.ReadToEndAsync(timeout.Token).GetAwaiter().GetResult();
                Console.OutputEncoding = Encoding.UTF8;
                Console.Write(answer);
                return 0;
            }
            catch (TimeoutException)
            {
                Console.Error.WriteLine("UOAdmin isn't running (or another client is talking to it).");
                return 2;
            }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException)
            {
                Console.Error.WriteLine($"Bridge error: {ex.Message}");
                return 3;
            }
        }
    }
}
