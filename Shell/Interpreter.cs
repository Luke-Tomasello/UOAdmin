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

/* UOAdmin\Shell\Interpreter.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version (step 1). The console: prompt L:All> / R:All> (profile : target; phase 1 always
 *      targets All), and the commands local, remote, status, forget, help, quit. Text starting with
 *      [ is a staff command for the shards; anything else that isn't a UOAdmin command is refused,
 *      so a typo never ends up as speech in the world. login/logout arrive with the network layer.
 *      Step 2: login does the login server leg (server list + each shard's relay, nothing stays
 *      connected). The password is asked once and cached only after the server accepts it; a
 *      wrong password stops the login and is forgotten, never retried.
 *      Step 3: login <shard> enters one shard with the configured logins in order (the next one is
 *      tried when one can't get in); the character stays in the world until logout. login alone
 *      shows the server list (every shard arrives in step 4). status lists the sessions; profiles
 *      can't be switched while logged in; quit logs out. Server System Messages are shown as
 *      [Shard] text (the prompt is redrawn properly in step 5).
 *      Step 4: login alone logs in to every shard in server list order, one at a time (each is in
 *      the world or has failed before the next starts), skipping shards already in game, then says
 *      how many made it. An account a game server refuses is skipped on every other shard for the
 *      rest of the run. Cancelling a password prompt stops the run.
 *      Shard messages are held while a password prompt is open and shown after it (a burst of
 *      welcome messages had scrolled the prompt away, and a command was typed into it).
 *      A character not found on its account fails the shard at once (fail fast, Adam): the message
 *      lists the account's characters there; the fallback login is not tried for a config mistake.
 *      A game server refusing a login no longer forgets the cached password: it just disconnects,
 *      which also happens when a shard is starting or stopping (a good cached password was lost
 *      that way). The account is still not retried this run. Only the login server's "bad password"
 *      answer forgets it.
 *      Step 5: [commands are said by the character on every shard in game (at most 128 characters,
 *      the server's limit), then "Sent to N shards." The command line is read by LineEditor, so shard
 *      messages print above the prompt and what you've typed is drawn again below them. status shows
 *      where cliloc text comes from.
 *      The profile's onLogin commands are said on each shard as soon as the character is in the world,
 *      before the next shard starts (Adam: log in hidden, "[self set hidden true": quiet, unlike [hide,
 *      which puffs smoke even when already hidden). status lists them.
 *      A shard's Notice (UOAdmin's own word, e.g. a target cursor it cancelled) is shown as
 *      [Shard] UOAdmin: text.
 *      cls clears the screen.
 *      select focuses the console on one or more shards: an alias from uoadmin.json (UP), the server
 *      list name, or a unique start of it; several separated by spaces (select UP AI) or commas
 *      (select Angel Island, Siege); select all goes back. The prompt names the shard
 *      (L:Angel Island>), or L:Multi> for several. [commands, login and logout act on the focus.
 *      Every shard's messages still show; the focused shards' are yellow (Adam: pick them out of a
 *      screen of spam), and a single focused shard's need no tag. Switching profiles goes back to All.
 *      Direct connect: login direct [shard], or automatically when the login server can't be reached
 *      (not when it answers and refuses), goes straight to the game servers: the shards in uoadmin.json
 *      "direct" at their Ports.json ports, any non-zero key (a game server only checks key == seed,
 *      then the account). How a shard is reached is now passed to LoginAll/EnterShard, so the rest of
 *      the login (passwords, fallback, onLogin, focus) is the same either way.
 *      Colors frame the output (Adam): green = in game (each shard, the all-in summary, status),
 *      red = trouble (disconnected, a failed login or relay, not sent, login server down or refusing,
 *      status failed); red and green win over the focus yellow. A logout you asked for stays plain.
 *      mute "text" hides shard messages that match (Adam: the world save spam while UOAdmin sits
 *      watching); mute / mute list shows them, mute remove <n> drops one. Kept between runs (MuteList).
 *      Only server text is muted, never UOAdmin's own red lines; status counts what was hidden.
 *      quit says each shard it logs out of (all of them, whatever the focus) before exiting.
 *  11/11/2026, Adam
 *      Server alerts: a System Message starting "Exception:" (the shard's Herald, sent to staff with ServerAlerts
 *      set; onLogin sets it) is shown in red and is never muted.
 *      A sound for what you'd want to hear from across the room (Adam: waiting out a maintenance restart):
 *      a low tone when a shard disconnects, a high double tone for an exception; one per 5 seconds per kind,
 *      so a shutdown of every shard is one ding. bell on|off.
 *      Bridge B1: each line typed at the prompt goes to the transcript with its prompt ("L:All> [where").
 *      Bridge B2-B3: the Claude bridge starts with the console (Shell\Bridge.cs). claude off|read|write sets
 *      what Claude may do: read at every start (the banner says so), back to read on a profile switch, "*" in
 *      the prompt while write. Only typed at the keyboard: a bridge line "claude ..." is refused. A bridge line
 *      runs through Execute like a typed one (its magenta echo is its transcript line). BridgeStatus answers
 *      the bridge's status.
 *      "@claude ..." (alias "@mikey ..."): a note for Claude. Nothing is sent to a shard; the line is in the
 *      transcript (as typed), where Claude reads it, at once if Claude is watching the transcript.
 *  11/13/2026, Adam
 *      Sleep (Adam: the development machine slept and every shard dropped UOAdmin at once): as the machine goes
 *      to sleep UOAdmin logs out of every shard it's in (PowerWatch), and says so; when it wakes, it waits up
 *      to 2 minutes for the login server (or the first direct shard) to answer, then logs back in to the same
 *      shards, the same way (direct or not), with the onLogin commands, at the prompt like a typed login. The
 *      machine is never kept awake (Adam: the game servers stay up; a development machine needn't).
 *      A startup banner, as MidiToAims': the build date (stamped by UOAdmin.csproj), the copyright (Tomasello
 *      Software LLC, GNU GPL) and what to try first (login, [where, select, help, quit), at most 79 characters
 *      a line.
 *  11/16/2026, Adam (version)
 *      A version number, Major.Minor.Revision (1.1.16): Major.Minor and its history in UOAdmin.csproj, the revision
 *      the SVN revision its source last changed (Directory.Build.targets). The banner shows it with the build date;
 *      the version command prints it.
 *  11/17/2026, Adam (ping)
 *      A shard still starting (port open, main loop not yet running) dropped the login like a wrong password, and
 *      login tried the next account, whose password prompt then waited at the keyboard (Adam: "why is UOA prompting
 *      for lucanis?"). Now login pings each shard first (StatusPing: the UOGateway status request, answered only
 *      by a running shard): a shard that takes the connection but doesn't answer is waited for, up to 2 minutes,
 *      and no login is tried until it answers; nothing listening fails at once, as before. ping [wait] shows
 *      whether each shard in focus is ready (the login server and the "direct" shards); ping wait repeats until
 *      every one answers, up to 5 minutes. A bridge line never opens a password prompt: a login without a cached
 *      password is skipped and said, so the bridge can't stall behind the keyboard.
 *      ping's client count leaves out the ping's own connection (the shard counts it: "1 client" with nobody on).
 *  11/20/2026, Adam (agent bridge)
 *      Use agent naming in the console and retain the existing bridge protocol.
 *  11/21/2026, Adam (agent bridge wording)
 *      The refusal names no one: only the operator changes agent access, at the keyboard (it said "only Adam").
 *  11/22/2026, Adam (login as)
 *      login [direct] [shard] as <account> [character]: an explicit login, for the shard named or every shard in focus
 *      (Adam: log in Lord British on Test Center to test [Nuke AssumeAdam). No character: the account's first one. An
 *      account or character with spaces goes in quotes (as "adam ant" "Adam Ant"); unquoted, the first word is the
 *      account and the rest the character. Still one character per shard: a shard already in game as someone else is
 *      logged out first, then entered as the one named (the same one: already in). Only that login is tried, never the
 *      configured ones; passwords work as for any login (asked once and cached; never asked for a bridge line). A plain
 *      login (logout, then login) goes back to uoadmin.json, and so does logging back in after sleep. status marks a
 *      shard entered this way ("login as"), and the bridge status names the account.
 *  11/22/2026, Adam (logout <shard>)
 *      logout <shard> logs out of that shard alone, whatever the focus; the shard is named as for login (alias, name,
 *      or its start). It ignored the name: "logout tc" logged out of every shard in focus. A name that isn't a shard
 *      logs out of nothing.
 *  11/26/2026, Adam (command core)
 *      The command logic moves out to Core\UoaCommandService.cs so one implementation serves every front door (this
 *      console, the CLI bridge, and later an in-process MCP server). The console keeps all of its behavior and does
 *      the talking; it now delegates to the service: shard-name resolution, ping targets, the login-as swap test,
 *      the status snapshot (status and the bridge status render from it), select (parsing, resolution, focus-set:
 *      the console renders the SelectResult), and the orchestration state itself -- the sessions (one per shard)
 *      and the focus, with the queries over them (InGame, InFocus, Target). No change to what the console shows
 *      or does.
 *  11/26/2026, Adam (command core, shared service)
 *      The service is created in Program and handed in (one instance), and the active profile (local/remote)
 *      moves into it alongside the sessions and focus, so the coming in-process MCP server acts on the same
 *      session the console does. local/remote now switch it through the service; status reads it. No behavior
 *      change.
 *  11/26/2026, Adam (MCP visibility)
 *      The console subscribes to the service's Activity event (OnServiceActivity): an MCP tool call, and a client
 *      connecting, show as a cyan "(mcp) ..." line above the prompt and in the transcript -- so the operator sees
 *      what an agent does through the MCP front door, the way bridge agent lines show in magenta. The MCP server
 *      acts on this same session; it is no longer a silent side-door.
 *      Use a shared session snapshot for bridge status and service probes for the console ping.
 *      Run MCP login through the same command service and console queue. Repaint the prompt after MCP focus changes.
 *      Queue optional raw MCP commands using the local write gate and the shard targets shown in the console.
 *  12/08/2026, Luke (generic / public release)
 *      Profiles are no longer fixed to local/remote: the console builds a command for each profile in
 *      uoadmin.json (its name switches to it), plus a generic "profile <name>"; the prompt letter is the
 *      profile's (its "letter", else its first letter). status shows the login server port and ports
 *      source (a Ports.json file, or inline in uoadmin.json), and logout/sleep read the active profile's
 *      direct ports.
 *      Agent write (MCP send/login) is no longer restricted to the "local" profile: it works on whatever
 *      profile the operator has granted write on, remote included, so an admin can drive their own live
 *      servers through an agent. The guard is the keyboard (write is set only at the console, never through
 *      the bridge; it is echoed; it drops to read on a profile switch), not which profile is active.
 *      A typed line (or an MCP send) is a server command, sent to the shards, when it starts with the
 *      configured command prefix (AdminConfig.CommandPrefix, "[" by default); otherwise it's a local
 *      console command. Was hardcoded to "[".
 *  12/09/2026, Luke (admin event tags)
 *      A System Message that starts with a bracketed category ("[Exception] ...", "[Connection] ...",
 *      "[Command] ...") is colored, dinged and hidden from the "events" table (AdminConfig.EventStyles):
 *      exception is red and dings, connection yellow, command cyan by default, and an admin may recolor
 *      them or add their own. Generalizes the old "Exception:"-prefix rule into that table; a recognized
 *      tag is stripped from the line and isn't touched by the mute list (it's a deliberate event), a
 *      category with "mute": true is hidden, and an unknown [Tag] is shown verbatim. Which categories a
 *      server sends is a subscription in onLogin ("[AdminEvents Connection Command Exception" on Angel
 *      Island), replayed on every login and reconnect.
 *  12/10/2026, Luke (agent chat + event watch)
 *      The two-way agent channel's console side. An @agent note from the keyboard is still kept in the
 *      transcript, but it is now also queued for the agent (UoaCommandService.EnqueueAgentMessage), so
 *      uoa_agent_poll can drain it -- the dead drop becomes the operator's inbox. A bridge-origin @agent
 *      line is refused, not queued, so a client can't forge an operator order. OnSystemMessage tees every shown shard event into the event
 *      feed (EnqueueEvent) so uoa_events_poll can watch it; muted lines are not fed. AgentSay paints the
 *      agent's reply (uoa_agent_say) as one magenta line above the prompt, the way the bridge's agent lines
 *      read -- chat only, never a command.
 *  12/10/2026, Luke (demo mode)
 *      -DemoMode (a launch switch, set in Program): status replaces only the account name with **** in the
 *      Logins list ("**** / Character") and the in-game line, so a live demo doesn't put real account names on
 *      screen. The character name is left as a clue that the account is there and shown outside demo mode.
 *      It also quiets login noise: the connecting/onLogin progress ("entering as ..." -- which leaks the account
 *      and relay IP -- and "on login: ...") is dropped, keeping only "in game as <character>." and errors; and
 *      status omits the per-shard "last:" line. Display-only, like mute; nothing about credentials or login
 *      behavior changes. The switch is not shipped (it lives in the local launch profile, not the release), so
 *      end users still see their own full output.
 *      "mute demo ..." manages a second, demo-only mute list (mute.demo.json), applied in OnSystemMessage only
 *      under -DemoMode: for shard-sent text an audience shouldn't see, e.g. the login MOTD's "N users online"
 *      count when a remote shard is quiet. Server text stays owner-supplied (no hardcoded strings).
 */

using System.Net;
using System.Text;
using System.Net.Sockets;
using UOAdmin.Config;
using UOAdmin.Core;
using UOAdmin.Net;

namespace UOAdmin.Shell
{
    public sealed record SendResult(bool Dispatched, IReadOnlyList<string> Targets, IReadOnlyList<string> Lines,
        bool? MatchedUntil, UoaErrorCode Code, string? Detail);

    public sealed class Interpreter
    {
        private readonly AdminConfig m_Config;
        private readonly CredentialStore m_Credentials;
        private readonly bool m_Demo;   // -DemoMode: scrub account/character names from status (display only)
        private readonly UoaCommandService m_Svc;
        private bool m_Running = true;

        // the active profile, the focus (select) and the sessions (one per shard name) now live in m_Svc;
        // this file delegates.
        private static readonly object OutputLock = new();
        private readonly LineEditor m_Editor = new(OutputLock);

        private delegate void Handler(string args);
        private readonly Dictionary<string, (Handler Run, string Usage, string Help)> m_Commands;

        // the service is created once (in Program) and shared: the console and, later, the in-process MCP server
        // act on the same sessions and focus
        public Interpreter(UoaCommandService svc, AdminConfig config, CredentialStore credentials, bool demoMode = false)
        {
            m_Config = config;
            m_Credentials = credentials;
            m_Svc = svc;
            m_Demo = demoMode;
            m_Svc.Activity += OnServiceActivity;     // show what the MCP front door does, as the bridge shows agent lines

            m_Commands = new(StringComparer.OrdinalIgnoreCase)
            {
                ["profile"] = (ProfileCmd, "profile [name]", "switch profile (a profile's own name works too)"),
                ["select"] = (Select, "select <shard...>|all", "focus on shards (alias, name or its start; select UP AI) or all of them"),
                ["login"] = (Login, "login [direct] [shard] [as <account> [character]]", "log in to every shard in focus, one at a time (or the one named); direct skips the login server; as: that account (and character) instead of uoadmin.json's"),
                ["logout"] = (Logout, "logout [shard]", "disconnect from every shard in focus (or the one named)"),
                ["ping"] = (Ping, "ping [wait]", "is each shard in focus ready for a login? wait: until all answer (up to 5 minutes)"),
                ["status"] = (_ => Status(), "status", "profile, logins, cached passwords, shards"),
                ["forget"] = (Forget, "forget [account]", "delete cached passwords (all of this profile's, or one account's)"),
                ["mute"] = (Mute, "mute [demo] [\"text\"|list|remove <n>]", "hide shard messages that match (* = anything); kept between runs (demo: only under -DemoMode)"),
                ["bell"] = (Bell, "bell [on|off]", "a sound when a shard disconnects (low) or an alerting event arrives (high)"),
                ["agent"] = (Agent, "agent [off|read|write]", "control agent access to the bridge (alias: claude)"),
                ["cls"] = (_ => ClearScreen(), "cls", "clear the screen"),
                ["version"] = (_ => Console.WriteLine($"UOAdmin {Version} (built {BuildDate})"), "version", "which UOAdmin this is"),
                ["help"] = (_ => Help(), "help", "this list"),
                ["quit"] = (_ => Quit(), "quit", "log out and leave UOAdmin"),
            };

            // each profile's own name switches to it (local, remote, or whatever they're called), unless the
            // name is already a command
            foreach (string name in m_Config.Profiles.Keys)
            {
                string profile = name;
                if (!m_Commands.ContainsKey(profile))
                    m_Commands[profile] = (_ => Use(profile), profile, $"use the {profile} shards");
            }
        }

        // profile [name]: switch profile, or (no name) show the current one and the choices
        private void ProfileCmd(string args)
        {
            if (args.Length == 0)
            {
                Console.WriteLine($"Profile: {m_Svc.Profile.Name}. Profiles: {string.Join(", ", m_Config.Profiles.Keys)}.");
                return;
            }
            string? match = m_Config.Profiles.Keys.FirstOrDefault(p => p.Equals(args, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                Console.WriteLine($"No profile '{args}'. Profiles: {string.Join(", ", m_Config.Profiles.Keys)}.");
                return;
            }
            Use(match);
        }

        // "*" while Claude may send commands through the bridge
        private string Prompt => $"{m_Svc.Profile.Letter}:{m_Svc.Target}{(Access == AgentAccess.Write ? "*" : "")}> ";

        // what Claude may do through the bridge: Adam's to set, at the keyboard only; read at every start
        public AgentAccess Access { get; private set; } = AgentAccess.Read;

        public static bool IsAccessCommand(string line)
        {
            string word = line.TrimStart('\uFEFF').Trim().Split(' ')[0];
            return word.Equals("agent", StringComparison.OrdinalIgnoreCase) || word.Equals("claude", StringComparison.OrdinalIgnoreCase);
        }

        // Agent notes are kept in the transcript.
        public static bool IsAgentNote(string line)
        {
            string word = line.TrimStart('\uFEFF').Trim().Split(' ')[0];
            return word.ToLowerInvariant() is "@agent" or "@claude" or "@mikey" or "@cody";
        }

        private static string Describe(AgentAccess access) => access switch
        {
            AgentAccess.Off => "off (the bridge answers nothing)",
            AgentAccess.Read => "read-only (agents can read the output; agent write lets them send commands)",
            _ => "read and write (agents can send commands, shown in magenta; agent read takes that back)",
        };

        // claude [off|read|write]: typed by Adam (a bridge line never reaches here: see Execute)
        private void Agent(string args)
        {
            AgentAccess? level = args.ToLowerInvariant() switch
            {
                "off" => AgentAccess.Off,
                "read" => AgentAccess.Read,
                "write" => AgentAccess.Write,
                "" => null,
                _ => (AgentAccess?)(AgentAccess)(-1),
            };
            if (level == (AgentAccess)(-1))
            {
                Console.WriteLine("agent off, agent read, agent write, or agent alone to see which.");
                return;
            }
            if (level != null)
                Access = level.Value;
            Console.WriteLine($"Agent access: {Describe(Access)}.");
        }

        // the bridge's status: what Claude sees when it asks where things stand
        public string BridgeStatus()
        {
            StringBuilder sb = new();
            sb.AppendLine($"Prompt: {Prompt.TrimEnd()}");
            sb.AppendLine($"Agent access: {Access}");
            StatusSnapshot status = m_Svc.BuildStatus();
            sb.AppendLine($"Profile: {status.ProfileName} ({status.Host})");
            sb.AppendLine($"Focus: {(status.Focus == null ? "all shards" : string.Join(", ", status.Focus))}");
            foreach (SessionInfo s in status.Sessions)
                sb.AppendLine($"  {s.Shard}: {s.State}{(s.State == SessionState.InGame ? " as " + s.CharacterName + " (" + s.Account + (s.Explicit ? ", login as" : "") + ")" : s.Reason != null ? " (" + s.Reason + ")" : "")}");
            return sb.ToString();
        }

        // a single focused shard's lines need no tag; every other shard's do (Multi: which one said it)
        private string Tag(ShardSession s) => m_Svc.Focus is { Count: 1 } focus && focus[0].Equals(s.Shard, StringComparison.OrdinalIgnoreCase) ? "" : $"[{s.Shard}] ";

        // with a focus, the focused shards' lines are yellow, to stand out from the rest
        private bool Highlight(ShardSession s) => m_Svc.Focus is { } focus && focus.Contains(s.Shard, StringComparer.OrdinalIgnoreCase);

        // UOAdmin's version, 1.1.16 (-dev: built with uncommitted edits); see UOAdmin.csproj
        private static string Version =>
            typeof(Interpreter).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "unknown";

        // the date this exe was built (UOAdmin.csproj stamps it: AssemblyMetadata "BuildDate"), for the banner
        private static string BuildDate =>
            typeof(Interpreter).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildDate")?.Value ?? "unknown";

        // the startup banner, as MidiToAims': at most 79 characters a line, so it fits an 80-column console
        private static void Banner()
        {
            string border = new string('*', 79);
            Console.WriteLine(border);
            Console.WriteLine($"* UOAdmin {Version} (built {BuildDate})");
            Console.WriteLine("* A staff console for Ultima Online shards: one prompt, every shard");
            Console.WriteLine("* Copyright (C) 2026 Tomasello Software LLC.");
            Console.WriteLine("* Free software under the GNU GPL; no warranty.");
            Console.WriteLine("*");
            Console.WriteLine("* Try:  login                log in to every shard");
            Console.WriteLine("*       [where               a staff command, said on every shard");
            Console.WriteLine("*       select <shard>       work with one shard (select all: every one)");
            Console.WriteLine("*       help                 every command");
            Console.WriteLine("*       quit                 log out and leave");
            Console.WriteLine(border);
        }

        public int Run()
        {
            Banner();
            WarnPlaceholders();

            Console.WriteLine($"Agent access: {Describe(Access)}.");
            new BridgeServer(this, m_Editor).Start();
            if (!PowerWatch.Start(OnSleep, OnWake))
                Show("Windows won't tell UOAdmin when the machine sleeps: a sleep will drop every shard.", Bad);

            while (m_Running)
            {
                string? line = m_Editor.ReadLine(() => Prompt);
                if (m_Editor.LastAction is Action action)
                {
                    m_FromBridge = false;
                    action();       // UOAdmin's own work, posted to the console thread (logging back in after sleep)
                    continue;
                }
                bool fromBridge = m_Editor.LastFromBridge;
                // a bridge line is already in the transcript: its magenta "(agent) ..." echo
                if (line != null && !fromBridge && line.Trim().Length > 0)
                    Transcript.Input(m_Editor.LastPrompt + line.TrimStart('\uFEFF'));
                if (line != null && fromBridge)
                {
                    Execute(line, fromBridge: true);
                    continue;
                }
                if (line == null)
                {
                    Quit();     // end of input
                    break;
                }
                Execute(line);
            }

            return 0;
        }

        public void Execute(string line, bool fromBridge = false)
        {
            // Claude's access is Adam's to change, at the keyboard: never through the bridge
            if (fromBridge && IsAccessCommand(line))
            {
                Show("Refused: only the operator changes agent access, at the keyboard.", Bad);
                return;
            }

            // what this line may do depends on who sent it (a password prompt waits for the keyboard)
            m_FromBridge = fromBridge;

            // piped input (e.g. from PowerShell) can start with a byte order mark
            line = line.TrimStart('\uFEFF').Trim();

            if (line.Length == 0)
                return;

            // a note for Claude: nothing is sent; the line is in the transcript, where Claude reads it (at once,
            // if Claude is watching the transcript)
            if (IsAgentNote(line))
            {
                // the operator's channel to the agent: keyboard only. A bridge client never queues an order
                // (it would forge an operator instruction the poller can't tell apart) -- it replies with
                // uoa_agent_say instead.
                if (fromBridge)
                {
                    Show("(mcp) @agent notes are the operator's; reply with uoa_agent_say.", Bad);
                    return;
                }
                int gap = line.IndexOf(' ');
                string tag = gap < 0 ? line : line[..gap];
                string body = gap < 0 ? "" : line[(gap + 1)..].Trim();
                m_Svc.EnqueueAgentMessage(tag, body);
                Show("Agent note saved in the transcript (queued for the agent).", ConsoleColor.DarkMagenta);
                return;
            }

            if (line.StartsWith(m_Config.CommandPrefix, StringComparison.Ordinal))
            {
                SendCommand(line);
                return;
            }

            int space = line.IndexOf(' ');
            string verb = space < 0 ? line : line[..space];
            string args = space < 0 ? "" : line[(space + 1)..].Trim();

            if (verb.Equals("exit", StringComparison.OrdinalIgnoreCase) || verb == "?")
                verb = verb == "?" ? "help" : "quit";

            if (verb.Equals("claude", StringComparison.OrdinalIgnoreCase))
                verb = "agent";

            if (m_Commands.TryGetValue(verb, out var command))
                command.Run(args);
            else
                Console.WriteLine($"Unknown command '{verb}'. Type help. Staff commands start with [.");
        }

        private void Use(string name)
        {
            if (m_Svc.InGame.Any())
            {
                Console.WriteLine(m_Svc.Focus == null
                    ? "Log out first (logout); profiles can't be switched while logged in."
                    : $"Still in game on {string.Join(", ", m_Svc.InGame.Select(s => s.Shard))}: select all, then logout, to switch profiles.");
                return;
            }
            m_Svc.SwitchProfile(m_Config.GetProfile(name));
            if (Access == AgentAccess.Write)
            {
                // write given for one profile never carries over to the other (local work, then remote)
                Access = AgentAccess.Read;
                Console.WriteLine("Agent access is back to read-only (agent write to allow commands here).");
            }
            Console.WriteLine($"Using {name}: {m_Svc.Profile.Host}.");
            WarnPlaceholders();
        }

        private void Status()
        {
            Console.WriteLine($"Profile:   {m_Svc.Profile.Name} ({m_Svc.Profile.Host}), login server port {m_Svc.Profile.ResolvedLoginPort}");
            Console.WriteLine($"Config:    {m_Config.FilePath}");
            Console.WriteLine($"Ports:     {(m_Config.HasPortsFile ? m_Config.PortsPath : "inline in uoadmin.json")}");
            Console.WriteLine($"Passwords: {m_Credentials.FilePath}");
            Console.WriteLine($"Cliloc:    {Cliloc.FilePath ?? "Cliloc.enu not found; cliloc messages show as numbers"}");

            Console.WriteLine($"On login:  {(m_Svc.Profile.OnLogin.Count == 0 ? "nothing" : string.Join("; ", m_Svc.Profile.OnLogin))}");
            Console.WriteLine($"Focus:     {(m_Svc.Focus is { } focus ? string.Join(", ", focus) : "all shards")}");
            Console.WriteLine($"Muted:     {m_Mute.Patterns.Count} pattern{(m_Mute.Patterns.Count == 1 ? "" : "s")}, {m_MutedCount} message{(m_MutedCount == 1 ? "" : "s")} hidden this run ({m_Mute.FilePath})");

            foreach (var (shard, list) in m_Svc.Profile.Logins)
            {
                Console.WriteLine($"Logins ({shard}):");
                for (int i = 0; i < list.Count; ++i)
                {
                    LoginEntry entry = list[i];
                    string cached = entry.IsPlaceholder ? "fill in uoadmin.json"
                        : m_Credentials.Has(m_Svc.Profile.Name, entry.Account) ? "password cached" : "password not cached";
                    Console.WriteLine($"  {i + 1}. {(m_Demo ? $"**** / {entry.Character}" : entry.ToString())}  ({cached})");
                }
            }

            if (m_Svc.SessionCount == 0)
            {
                Console.WriteLine("Shards:    not logged in.");
                return;
            }

            Console.WriteLine("Shards:");
            int width = m_Svc.SessionNames.Max(k => k.Length);
            foreach (SessionInfo session in m_Svc.BuildStatus().Sessions)
            {
                string line = session.State switch
                {
                    SessionState.InGame => $"in game as {session.CharacterName} ({(m_Demo ? "****" : session.Account)}{(session.Explicit ? ", login as" : "")}) since {session.Since:HH:mm:ss}",
                    SessionState.Failed => $"failed: {session.Reason}",
                    SessionState.Down => session.Reason != null ? $"down: {session.Reason}" : "logged out",
                    _ => session.State.ToString(),
                };
                Show($"  {session.Shard.PadRight(width)}  {line}", session.State switch { SessionState.InGame => Good, SessionState.Failed => Bad, _ => null });
                if (session.State == SessionState.InGame && session.LastMessage != null && !m_Demo)
                    Console.WriteLine($"  {"".PadRight(width)}  last: {session.LastMessage}");
            }
        }

        private void Forget(string account)
        {
            if (account.Length == 0)
            {
                int count = m_Credentials.ForgetProfile(m_Svc.Profile.Name);
                Console.WriteLine(count == 0 ? $"No cached passwords for {m_Svc.Profile.Name}."
                    : $"Forgot {count} cached password{(count == 1 ? "" : "s")} for {m_Svc.Profile.Name}.");
            }
            else
            {
                Console.WriteLine(m_Credentials.Forget(m_Svc.Profile.Name, account)
                    ? $"Forgot the cached password for {account} ({m_Svc.Profile.Name})."
                    : $"No cached password for {account} ({m_Svc.Profile.Name}).");
            }
        }

        private static void ClearScreen()
        {
            if (Console.IsOutputRedirected)
                return;
            lock (OutputLock)
                Console.Clear();
        }

        private void Help()
        {
            int width = m_Commands.Values.Max(c => c.Usage.Length) + 2;
            foreach (var command in m_Commands.Values)
                Console.WriteLine($"  {command.Usage.PadRight(width)}{command.Help}");
            Console.WriteLine($"  {$"{m_Config.CommandPrefix}command".PadRight(width)}a server command, sent to every shard you're logged in to");
            Console.WriteLine($"The prompt is profile:focus. Profiles: {string.Join(", ", m_Config.Profiles.Values.Select(p => $"{p.Letter} = {p.Name}"))}; All = every shard, Multi = several selected.");
            if (m_Config.Aliases.Count > 0)
                Console.WriteLine($"Aliases: {string.Join(", ", m_Config.Aliases.Select(a => $"{a.Key} = {a.Value}"))}");
        }

        // focus the console on one or more shards (select UP AI, select Angel Island, Siege), or all.
        // The service does the work; this renders its result.
        private void Select(string args)
        {
            SelectResult r = m_Svc.SelectFocus(args);
            switch (r.Outcome)
            {
                case SelectOutcome.Shown:
                    Console.WriteLine($"Focused on {(r.Focus == null ? "all shards" : string.Join(", ", r.Focus))}. select <shard> [shard...] or select all.");
                    break;
                case SelectOutcome.Error:
                    Console.WriteLine(r.Message);
                    break;
                case SelectOutcome.Set when !r.NamesKnown:
                    Console.WriteLine("Shard names aren't known until the first login; login will check them.");
                    break;
                case SelectOutcome.Set when r.NotInGame.Count > 0:
                    Console.WriteLine($"Not in game on {string.Join(", ", r.NotInGame)}; login enters {(r.NotInGame.Count == 1 ? "it" : "them")}.");
                    break;
                // SetAll, and Set with everything in game: nothing to say (as before)
            }
        }

        // login [direct] [shard] [as <account> [character]]: via the login server; "direct" (or a login server that
        // can't be reached) goes straight to the game servers' ports from Ports.json; "as" names the login to use
        private void Login(string args) => Login(args, null);

        // "as lucanis", "as lucanis lord british", "as "adam ant" "Adam Ant"": the account, then the character ("" = the
        // account's first). Quotes keep spaces; unquoted, the first word is the account and the rest the character.
        private static LoginEntry? ParseAs(string text)
        {
            List<string> words = new();
            System.Text.RegularExpressions.MatchCollection parts = System.Text.RegularExpressions.Regex.Matches(text, "\"([^\"]*)\"|(\\S+)");
            foreach (System.Text.RegularExpressions.Match m in parts)
                words.Add(m.Groups[1].Success ? m.Groups[1].Value.Trim() : m.Groups[2].Value);
            if (words.Count == 0 || words[0].Length == 0)
                return null;
            return new LoginEntry { Account = words[0], Character = string.Join(" ", words.Skip(1)).Trim() };
        }

        // 'only': just these shards, whatever the focus (logging back in after sleep)
        private void Login(string args, IReadOnlyCollection<string>? only)
        {
            // as <account> [character]: that login alone, instead of uoadmin.json's
            LoginEntry? chosen = null;
            System.Text.RegularExpressions.Match asWord = System.Text.RegularExpressions.Regex.Match(args, @"(^|\s)as(\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (asWord.Success)
            {
                chosen = ParseAs(args[(asWord.Index + asWord.Length)..]);
                args = args[..asWord.Index].Trim();
                if (chosen == null)
                {
                    Console.WriteLine("login [direct] [shard] as <account> [character]  (quotes for spaces: as \"adam ant\" \"Adam Ant\")");
                    return;
                }
            }

            bool direct = false;
            string shard = args;
            if (args.Equals("direct", StringComparison.OrdinalIgnoreCase) || args.StartsWith("direct ", StringComparison.OrdinalIgnoreCase))
            {
                direct = true;
                shard = args[6..].Trim();
            }

            RunLogin(new LoginRequest(shard, direct, chosen, only), m_FromBridge ? null : AskPassword);
        }

        private LoginResult RunLogin(LoginRequest request, Func<string, string?>? prompt, CancellationToken token = default) =>
            m_Svc.RunLogin(request, m_Credentials, ObserveSession, WriteLoginOutput, prompt, token);

        private void ObserveSession(ShardSession session)
        {
            session.SystemMessage += OnSystemMessage;
            session.Dropped += OnDropped;
            session.Notice += OnNotice;
        }

        private void WriteLoginOutput(string text, LoginOutput kind)
        {
            // -DemoMode: the connecting/onLogin progress ("entering as ...", "on login: ...") is noise for a
            // live demo, and the "entering as" line leaks the account and relay IP. Keep only the clean result
            // ("in game as <character>.", Success) and any errors.
            if (m_Demo && (kind == LoginOutput.Line || kind == LoginOutput.Information))
                return;
            if (kind == LoginOutput.Line)
                Console.WriteLine(text);
            else
                Show(text, kind == LoginOutput.Success ? Good : kind == LoginOutput.Error ? Bad : null);
        }

        // Use the same console thread as keyboard and bridge commands so login cannot overlap logout,
        // profile switches, or credential prompts. The HTTP request awaits the result off that thread.
        internal Task<LoginResult> QueueMcpLoginAsync(LoginRequest request, CancellationToken cancellationToken)
        {
            TaskCompletionSource<LoginResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            m_Editor.Post(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }
                if (!HasAgentWrite)
                {
                    const string message = "MCP login requires keyboard-enabled agent write access.";
                    Show($"(mcp) {message}", Bad);
                    completion.TrySetResult(new LoginResult(Array.Empty<LoginShardResult>(), UoaErrorCode.AccessDenied, message));
                    return;
                }
                try
                {
                    completion.TrySetResult(RunLogin(request, prompt: null, cancellationToken));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                }
                catch (Exception ex)
                {
                    Show($"(mcp) Login failed: {ex.Message}", Bad);
                    completion.TrySetResult(new LoginResult(Array.Empty<LoginShardResult>(), UoaErrorCode.LoginFailed, ex.Message));
                }
            });
            return completion.Task.WaitAsync(cancellationToken);
        }

        // Agents may send/login on whatever profile the operator has granted write on -- including remote
        // (driving your own live servers through an agent is the point of UOAdmin). The guard is the keyboard:
        // write is set only at the console (a bridge "agent write" is refused), it is echoed, and it drops back
        // to read on every profile switch, so write on remote is always a fresh, deliberate grant while on remote.
        private bool HasAgentWrite => Access == AgentAccess.Write;

        private sealed record SendDispatch(IReadOnlyList<string> Targets, UoaErrorCode Code, string? Detail);

        internal async Task<SendResult> QueueMcpSendAsync(string line, int waitSeconds, string? until, int count,
            string? shard, CancellationToken cancellationToken)
        {
            line = line?.TrimStart('\uFEFF').Trim() ?? "";
            if (line.Length == 0 || line.Any(c => c is '\r' or '\n' or '\0') ||
                waitSeconds is < 1 or > BridgeServer.MaxWait || count < 1)
            {
                return new SendResult(false, Array.Empty<string>(), Array.Empty<string>(), null, UoaErrorCode.BadArgs,
                    $"Give one console line, a wait from 1 to {BridgeServer.MaxWait} seconds, and a positive count.");
            }
            if (IsAccessCommand(line))
                return new SendResult(false, Array.Empty<string>(), Array.Empty<string>(), null, UoaErrorCode.AccessDenied,
                    "Only the operator changes agent access at the keyboard.");

            bool staffCommand = line.StartsWith(m_Config.CommandPrefix, StringComparison.Ordinal);
            if (staffCommand && line.Length > ShardSession.MaxSpeech)
                return new SendResult(false, Array.Empty<string>(), Array.Empty<string>(), null, UoaErrorCode.BadArgs,
                    $"The server takes at most {ShardSession.MaxSpeech} characters.");

            // an optional per-command shard target: route a staff command to that one shard for this call only,
            // leaving the operator's focus untouched (resolved + verified at dispatch, below). It only makes
            // sense for a staff command -- a local console line has no shard.
            shard = string.IsNullOrWhiteSpace(shard) ? null : shard.Trim();
            if (shard != null && !staffCommand)
                return new SendResult(false, Array.Empty<string>(), Array.Empty<string>(), null, UoaErrorCode.BadArgs,
                    "A shard target applies only to a staff command (one starting with the command prefix).");

            if (string.IsNullOrEmpty(until))
                until = null;
            TaskCompletionSource<SendDispatch> dispatch = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ConsoleReplyCapture output = new(
                () => dispatch.Task.IsCompletedSuccessfully && dispatch.Task.Result.Code == UoaErrorCode.None, until);

            m_Editor.Post(() =>
            {
                if (dispatch.Task.IsCompleted)
                    return;
                if (cancellationToken.IsCancellationRequested)
                {
                    dispatch.TrySetCanceled(cancellationToken);
                    return;
                }
                if (m_Config.Mcp is not { Enabled: true, AllowSend: true } || !HasAgentWrite)
                {
                    const string message = "Raw MCP sending requires mcp.allowSend and keyboard-enabled agent write.";
                    if (dispatch.TrySetResult(new SendDispatch(Array.Empty<string>(), UoaErrorCode.AccessDenied, message)))
                        Show($"(mcp) {message}", Bad);
                    return;
                }

                (IReadOnlyList<string>? Focus, IReadOnlyList<ShardSession> Sessions) targets;
                if (shard != null)
                {
                    // route to the one named shard for this command, focus untouched. Resolved here on the
                    // console thread, so focus (and the sessions) can't move under us between select and send
                    // -- that dispatch race is why this exists. Profile is covered implicitly: the name is
                    // resolved against the active profile's sessions, so a wrong-profile target just won't match.
                    List<string> known = new() { "Administrative" };
                    known.AddRange(m_Svc.Profile.DirectPorts.Select(d => d.Shard));
                    known.AddRange(m_Svc.SessionNames);
                    string? name = m_Svc.Resolve(shard, known.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), out string? error);
                    if (name == null)
                    {
                        if (dispatch.TrySetResult(new SendDispatch(Array.Empty<string>(), UoaErrorCode.UnknownShard, error)))
                            Show($"(mcp) uoa_send: {error}", Bad);
                        return;
                    }
                    if (!m_Svc.TryGetSession(name, out ShardSession? one) || one.State != SessionState.InGame)
                    {
                        string message = $"{name} is not in game.";
                        if (dispatch.TrySetResult(new SendDispatch(Array.Empty<string>(), UoaErrorCode.NotLoggedIn, message)))
                            Show($"(mcp) uoa_send: {message}", Bad);
                        return;
                    }
                    targets = (new[] { name }, new[] { one });
                }
                else
                {
                    targets = m_Svc.SnapshotStaffTargets();
                    if (staffCommand && targets.Sessions.Count == 0)
                    {
                        dispatch.TrySetResult(new SendDispatch(Array.Empty<string>(), UoaErrorCode.NotLoggedIn,
                            "No shard in focus is in game."));
                        return;
                    }
                }

                string[] destinations = staffCommand ? targets.Sessions.Select(session => session.Shard).ToArray() : new[] { "UOAdmin" };
                if (!dispatch.TrySetResult(new SendDispatch(destinations, UoaErrorCode.None, null)))
                    return;

                string target = !staffCommand
                    ? "UOAdmin, local focus " + (targets.Focus == null ? "All" : string.Join(", ", targets.Focus))
                    : shard != null ? destinations[0] + " (targeted, focus unchanged)"
                    : string.Join(", ", destinations);
                Show($"(mcp) uoa_send [{target}] {line}", ConsoleColor.Cyan);
                try
                {
                    if (staffCommand)
                        SendCommand(line, targets);
                    else
                        Execute(line, fromBridge: true);
                }
                catch (Exception ex)
                {
                    Show($"(mcp) Command failed: {ex.Message}", Bad);
                }
            });

            SendDispatch started;
            try
            {
                started = await dispatch.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            catch (TimeoutException)
            {
                dispatch.TrySetResult(new SendDispatch(Array.Empty<string>(), UoaErrorCode.Timeout, "The UOAdmin console was busy."));
                started = await dispatch.Task;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                dispatch.TrySetCanceled(cancellationToken);
                throw;
            }
            if (started.Code != UoaErrorCode.None)
                return new SendResult(false, started.Targets, Array.Empty<string>(), null, started.Code, started.Detail);

            var (lines, matches) = await output.ReadAsync(TimeSpan.FromSeconds(waitSeconds), count, cancellationToken);
            bool? matched = until == null ? null : matches >= count;
            return new SendResult(true, started.Targets, lines, matched, matched == false ? UoaErrorCode.Timeout : UoaErrorCode.None,
                matched == false ? $"Received {matches} of {count} matching output lines." : null);
        }

        // the line being run came through the bridge: nothing may wait for a keyboard password prompt
        private bool m_FromBridge;

        // ping [wait]: is each shard in focus ready for a login? (the status ping: see StatusPing) With wait, again
        // every 5 seconds until every one answers, up to 5 minutes: after a restart, ping wait, then login.
        private void Ping(string args)
        {
            bool wait = args.Equals("wait", StringComparison.OrdinalIgnoreCase);
            if (args.Length > 0 && !wait)
            {
                Console.WriteLine("ping, or ping wait.");
                return;
            }

            var (host, targets) = m_Svc.BuildPingPlan();
            if (targets.Count == 0)
            {
                Console.WriteLine($"No shard in focus has a port (\"direct\" in {m_Config.FilePath}).");
                return;
            }

            int width = targets.Max(t => t.Shard.Length);
            DateTime giveUp = DateTime.UtcNow + TimeSpan.FromMinutes(5);
            HashSet<string> shown = new(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                ShardReadiness[] results = Wait(Task.WhenAll(targets.Select(t => m_Svc.ProbeAsync(host, t.Shard, t.Port))));
                int ready = results.Count(r => r.Result == PingResult.Ready);
                bool last = !wait || ready == results.Length || DateTime.UtcNow >= giveUp;

                foreach (var (shard, port, result, text) in results)
                {
                    // waiting: each shard is shown once it's ready, the rest at the end
                    if (wait && !last && result != PingResult.Ready)
                        continue;
                    if (!shown.Add(shard))
                        continue;
                    string line = result switch
                    {
                        PingResult.Ready => $"ready ({Describe(text)})",
                        PingResult.NotReady => $"starting ({text})",
                        _ => $"down ({text})",
                    };
                    Show($"  {shard.PadRight(width)}  :{port}  {line}", result == PingResult.Ready ? Good : Bad);
                }

                if (last)
                {
                    Show($"{ready} of {results.Length} ready.", ready == results.Length ? Good : Bad);
                    return;
                }
                Thread.Sleep(TimeSpan.FromSeconds(5));
            }
        }

        // the status line, shorter: "up 3 h, 1 client, 551470 items" (clients: not counting the ping itself)
        private static string Describe(string status)
        {
            string? age = StatusPing.Field(status, "Age"), clients = StatusPing.Field(status, "Clients"), items = StatusPing.Field(status, "Items");
            List<string> parts = new();
            if (age != null)
                parts.Add($"up {age} h");
            // the shard counts the ping's own connection: take it off, so the number is who's actually on
            if (int.TryParse(clients, out int count))
            {
                count = Math.Max(0, count - 1);
                parts.Add($"{count} client{(count == 1 ? "" : "s")}");
            }
            if (items != null)
                parts.Add($"{items} items");
            return parts.Count > 0 ? string.Join(", ", parts) : status;
        }

        // a staff command, typed exactly as in game, said by the character on every shard in game
        private void SendCommand(string line) => SendCommand(line, m_Svc.SnapshotStaffTargets());

        private void SendCommand(string line, (IReadOnlyList<string>? Focus, IReadOnlyList<ShardSession> Sessions) targets)
        {
            var (focus, sessions) = targets;
            if (sessions.Count == 0)
            {
                Console.WriteLine(focus != null ? $"Not in game on {string.Join(", ", focus)}." : "Not logged in to any shard.");
                return;
            }
            if (line.Length > ShardSession.MaxSpeech)
            {
                Console.WriteLine($"Too long: the server takes at most {ShardSession.MaxSpeech} characters ({line.Length} typed).");
                return;
            }

            var results = Wait(Task.WhenAll(sessions.Select(async s => (Session: s, Error: await s.SayAsync(line)))));
            int sent = 0;
            foreach (var (session, error) in results)
            {
                if (error == null)
                    ++sent;
                else
                    Show(focus is { Count: 1 } ? $"not sent: {error}" : $"[{session.Shard}] not sent: {error}", Bad);
            }
            if (focus is not { Count: 1 })
                Show(sent == results.Length ? $"Sent to {sent} shard{(sent == 1 ? "" : "s")}." : $"Sent to {sent} of {results.Length} shards.");
        }

        // logout [shard]: every shard in focus, or the one named, whatever the focus
        private void Logout(string args)
        {
            if (args.Length > 0)
            {
                // the shards there are, logged in to or not: a shard you aren't in is "not in game", not unknown
                List<string> known = new() { "Administrative" };
                known.AddRange(m_Svc.Profile.DirectPorts.Select(d => d.Shard));
                known.AddRange(m_Svc.SessionNames);
                string? name = m_Svc.Resolve(args, known.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), out string? error);
                if (name == null)
                    Console.WriteLine(error);
                else if (m_Svc.TryGetSession(name, out ShardSession? one) && one.State == SessionState.InGame)
                {
                    one.Close();
                    Console.WriteLine($"{one.Shard}: logged out.");
                }
                else
                    Console.WriteLine($"Not in game on {name}.");
                return;
            }

            List<ShardSession> sessions = m_Svc.InFocus.ToList();
            if (sessions.Count == 0)
            {
                Console.WriteLine(m_Svc.Focus is { } focus ? $"Not in game on {string.Join(", ", focus)}." : "Not logged in to any shard.");
                return;
            }
            foreach (ShardSession session in sessions)
            {
                session.Close();
                Console.WriteLine($"{session.Shard}: logged out.");
            }
        }

        private void Quit()
        {
            // every shard, whatever the focus; said one by one, so you see it happen before UOAdmin exits
            foreach (ShardSession session in m_Svc.InGame.ToList())
            {
                session.Close();
                Show($"{session.Shard}: logged out.");
            }
            Show("UOAdmin closed.");
            m_Running = false;
        }

        // ---- sleep ----
        // A sleeping machine freezes UOAdmin, and every shard drops it. Instead: log out cleanly as the machine
        // goes to sleep, and back in to the same shards when it wakes and the network is back. The machine is
        // never kept awake (Adam: the game servers stay up; a development machine needn't).
        private readonly object m_SleepLock = new();
        private List<string>? m_Slept;          // the shards UOAdmin was in when the machine went to sleep
        private string? m_SleptProfile;
        private bool m_SleptDirect;
        private int m_Waking;                   // a wake is being handled (Windows can say "woke" twice)
        private static readonly TimeSpan NetworkWait = TimeSpan.FromMinutes(2);

        // Windows' power thread, as the machine goes to sleep: be quick
        private void OnSleep()
        {
            int count;
            lock (m_SleepLock)
            {
                List<ShardSession> sessions = m_Svc.InGame.ToList();
                if (sessions.Count == 0)
                    return;     // nothing to log out (a second sleep before the wake's login keeps the first list)
                m_Slept = sessions.Select(s => s.Shard).ToList();
                m_SleptProfile = m_Svc.Profile.Name;
                m_SleptDirect = m_Svc.LastLoginWasDirect;
                foreach (ShardSession session in sessions)
                    session.Close();
                count = sessions.Count;
            }
            Show($"The machine is going to sleep: logged out of {count} shard{(count == 1 ? "" : "s")}; " +
                "UOAdmin logs back in when it wakes.");
        }

        // Windows' power thread, as the machine wakes: wait for the network off it, then log in on the console thread
        private void OnWake()
        {
            string host;
            int port;
            lock (m_SleepLock)
            {
                if (m_Slept == null || Interlocked.Exchange(ref m_Waking, 1) == 1)
                    return;
                host = m_Svc.Profile.Host;
                port = m_SleptDirect && m_Svc.Profile.DirectPorts.Count > 0 ? m_Svc.Profile.DirectPorts[0].Port : m_Svc.Profile.ResolvedLoginPort;
            }
            Show($"The machine woke: waiting for {host} to answer...");
            _ = Task.Run(async () =>
            {
                bool reached = await WaitForNetwork(host, port);
                m_Editor.Post(() => LogBackIn(reached, host));
            });
        }

        private static async Task<bool> WaitForNetwork(string host, int port)
        {
            DateTime giveUp = DateTime.UtcNow + NetworkWait;
            while (DateTime.UtcNow < giveUp)
            {
                try
                {
                    using TcpClient client = new();
                    using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
                    await client.ConnectAsync(host, port, cts.Token);
                    return true;
                }
                catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));     // the network isn't back yet (Wi-Fi, DNS)
                }
            }
            return false;
        }

        // the console thread, at the prompt
        private void LogBackIn(bool reached, string host)
        {
            List<string> shards;
            string? profile;
            bool direct;
            lock (m_SleepLock)
            {
                shards = m_Slept ?? new();
                profile = m_SleptProfile;
                direct = m_SleptDirect;
                m_Slept = null;
                Interlocked.Exchange(ref m_Waking, 0);
            }
            if (shards.Count == 0)
                return;
            if (!reached)
            {
                Show($"{host} didn't answer within {NetworkWait.TotalMinutes:0} minutes of waking: login when the network is back.", Bad);
                return;
            }
            if (!string.Equals(profile, m_Svc.Profile.Name, StringComparison.OrdinalIgnoreCase))
            {
                Show($"Not logging back in: the profile is {m_Svc.Profile.Name} now, not {profile}.");
                return;
            }
            Console.WriteLine($"Logging back in after sleep: {string.Join(", ", shards)}.");
            Login(direct ? "direct" : "", shards);
        }

        // every shard's messages are shown, focused or not (a countdown elsewhere still matters)
        private void OnSystemMessage(ShardSession session, string text)
        {
            // a server event tag ("[Exception] ...", "[Connection] ...", a server's own "[foo] ..."): the
            // "events" table says its color, whether it dings, whether it's hidden. A recognized tag is
            // stripped and deliberate, so the mute list (world-save spam) never touches it.
            if (TryEventTag(text, out string tag, out string body) && m_Config.EventStyles.TryGet(tag, out EventStyle style))
            {
                if (style.Mute)
                {
                    Interlocked.Increment(ref m_MutedCount);   // still the shard's "last:" in status
                    return;
                }
                if (style.Bell)
                    Ding(Sound.Exception);
                m_Svc.EnqueueEvent(session.Shard, tag, body);   // tee: the agent's event feed (uoa_events_poll)
                Show($"{Tag(session)}{body}", style.Color ?? Focused(session));
                return;
            }
            if (m_Mute.Matches(text) || (m_Demo && m_DemoMute.Matches(text)))
            {
                Interlocked.Increment(ref m_MutedCount);   // still the shard's "last:" in status
                return;
            }
            m_Svc.EnqueueEvent(session.Shard, null, text);   // tee: the agent's event feed (uoa_events_poll)
            Show($"{Tag(session)}{text}", Focused(session));
        }

        // a leading "[Tag] " marks a server event: Tag is one bracketed word, body is the rest. Anything
        // else (no bracket, a space inside the brackets, nothing after) isn't a tag, so the line is shown
        // as it came -- ordinary bracketed server text is never eaten.
        private static bool TryEventTag(string text, out string tag, out string body)
        {
            tag = "";
            body = "";
            if (text.Length < 3 || text[0] != '[')
                return false;
            int close = text.IndexOf(']');
            if (close < 2)
                return false;
            string name = text.Substring(1, close - 1);
            if (name.IndexOf(' ') >= 0)
                return false;
            tag = name;
            body = text[(close + 1)..].TrimStart();
            return true;
        }

        // server text not to print (world save spam); only server text, never UOAdmin's own red lines
        private readonly MuteList m_Mute = new();
        // the same, but only applied under -DemoMode: e.g. the login MOTD's "N users online" count, which
        // looks bad to an audience when a remote shard is quiet. Kept in its own mute.demo.json.
        private readonly MuteList m_DemoMute = new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UOAdmin", "mute.demo.json"));
        private int m_MutedCount;

        // mute [demo] "text" | mute [demo] [list] | mute [demo] remove <n>
        //  "mute demo ..." manages the demo-only list (applied under -DemoMode); "mute ..." the always-on list.
        private void Mute(string args)
        {
            MuteList list = m_Mute;
            bool demo = false;
            if (args.Equals("demo", StringComparison.OrdinalIgnoreCase) || args.StartsWith("demo ", StringComparison.OrdinalIgnoreCase))
            {
                list = m_DemoMute;
                demo = true;
                args = (args.Length > 4 ? args[5..] : "").Trim();
            }
            string prefix = demo ? "mute demo" : "mute";

            if (args.Length == 0 || args.Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                if (list.Patterns.Count == 0)
                    Console.WriteLine($"Nothing {(demo ? "demo-" : "")}muted. {prefix} \"text\" hides shard messages that match (* = anything)"
                        + (demo ? ", but only under -DemoMode." : "."));
                for (int i = 0; i < list.Patterns.Count; ++i)
                    Console.WriteLine($"{i + 1}. \"{list.Patterns[i]}\"");
                return;
            }

            if (args.Equals("remove", StringComparison.OrdinalIgnoreCase) || args.StartsWith("remove ", StringComparison.OrdinalIgnoreCase))
            {
                string number = args[6..].Trim();
                string? removed = int.TryParse(number, out int n) ? list.RemoveAt(n) : null;
                Console.WriteLine(removed != null ? $"Unmuted \"{removed}\"." : $"No mute number '{number}'; {prefix} lists them.");
                return;
            }

            string pattern = args.Trim();
            if (pattern.Length >= 2 && pattern[0] == '"' && pattern[^1] == '"')
                pattern = pattern[1..^1];
            if (pattern.Trim().Length == 0 || pattern.Trim() == "*")
            {
                Console.WriteLine("That would mute everything.");
                return;
            }
            Console.WriteLine(list.Add(pattern) ? $"{(demo ? "Demo-muted" : "Muted")} \"{pattern}\"." : $"\"{pattern}\" is already {(demo ? "demo-" : "")}muted.");
        }

        private void OnDropped(ShardSession session, string reason)
        {
            Show($"{Tag(session)}disconnected: {reason}", Bad);
            Ding(Sound.Disconnect);
        }

        // A sound for what you'd want to hear from across the room: a shard dropped (low), an alerting event (high).
        // One per burst: a maintenance shutdown drops every shard within seconds, and that's one ding, not seven.
        private enum Sound { Disconnect, Exception }
        private static readonly TimeSpan DingQuiet = TimeSpan.FromSeconds(5);
        private readonly Dictionary<Sound, DateTime> m_LastDing = new();
        private bool m_Bell = true;

        private void Ding(Sound sound)
        {
            if (!m_Bell || Console.IsOutputRedirected)
                return;
            lock (m_LastDing)
            {
                if (m_LastDing.TryGetValue(sound, out DateTime last) && DateTime.Now - last < DingQuiet)
                    return;
                m_LastDing[sound] = DateTime.Now;
            }
            // Console.Beep waits for the tone to end: play it off the thread that reads the shard
            _ = Task.Run(() =>
            {
                try
                {
                    if (sound == Sound.Disconnect)
                        Console.Beep(440, 400);
                    else
                    {
                        Console.Beep(1320, 150);
                        Console.Beep(1320, 150);
                    }
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException || ex is InvalidOperationException)
                {
                    Console.Write('\a');    // no tone generator: the terminal's own bell
                }
            });
        }

        // bell [on|off]
        private void Bell(string args)
        {
            if (args.Equals("on", StringComparison.OrdinalIgnoreCase))
                m_Bell = true;
            else if (args.Equals("off", StringComparison.OrdinalIgnoreCase))
                m_Bell = false;
            else if (args.Length > 0)
            {
                Console.WriteLine("bell on, bell off, or bell alone to see which.");
                return;
            }
            Console.WriteLine($"Bell {(m_Bell ? "on: a low tone when a shard disconnects, a high double tone for an alerting event" : "off")}.");
        }

        private void OnNotice(ShardSession session, string text) => Show($"{Tag(session)}UOAdmin: {text}", Focused(session));

        // Colors frame the output: green = in game, red = trouble (a drop, a failed login, not sent),
        // yellow = the focused shards' messages. A logout you asked for stays plain.
        private const ConsoleColor Good = ConsoleColor.Green;
        private const ConsoleColor Bad = ConsoleColor.Red;
        private ConsoleColor? Focused(ShardSession s) => Highlight(s) ? ConsoleColor.Yellow : null;

        // shard output; held while a password prompt is open, so the prompt can't scroll away
        private List<(string Line, ConsoleColor? Color)>? m_Held;

        private void Show(string line, ConsoleColor? color = null)
        {
            lock (OutputLock)
            {
                if (m_Held != null)
                    m_Held.Add((line, color));
                else
                    m_Editor.WriteAbove(line, color);
            }
        }

        // the MCP server acts on the same session; its calls (and a client connecting) show here, above the prompt
        // in cyan, the way the bridge's "(agent)" lines do. Show writes through the console, so the transcript
        // already records it (as for a bridge echo) -- no separate Transcript.Input. Called on the MCP server's thread.
        private void OnServiceActivity(string text)
        {
            lock (OutputLock)
            {
                m_Editor.RefreshPrompt(Prompt);
                Show("(mcp) " + text, ConsoleColor.Cyan);
            }
        }

        // the agent speaking back into the console (uoa_agent_say): one magenta line above the prompt, the way
        // the bridge's agent lines read. Chat only -- it never runs a command (that stays uoa_send). Show writes
        // through the console, so the transcript records it, as for a bridge echo. Called on the MCP server's thread.
        internal void AgentSay(string text)
        {
            string name = m_Config.Mcp?.AgentName is { Length: > 0 } configured ? configured : "agent";
            text = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (text.Length == 0)
                return;
            const int Max = 2000;
            if (text.Length > Max)
                text = text[..Max] + "...";
            lock (OutputLock)
            {
                m_Editor.RefreshPrompt(Prompt);
                Show($"@{name}: {text}", ConsoleColor.Magenta);
            }
        }

        private string? AskPassword(string account)
        {
            lock (OutputLock)
                m_Held = new();
            try
            {
                return PasswordPrompt.Read($"Password for {account} ({m_Svc.Profile.Name}): ");
            }
            finally
            {
                lock (OutputLock)
                {
                    foreach (var (line, color) in m_Held!)
                        m_Editor.WriteAbove(line, color);
                    m_Held = null;
                }
            }
        }

        private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

        private void WarnPlaceholders()
        {
            if (m_Svc.Profile.HasPlaceholders)
                Console.WriteLine($"Note: the {m_Svc.Profile.Name} logins in {m_Config.FilePath} still have placeholders.");
        }
    }
}
