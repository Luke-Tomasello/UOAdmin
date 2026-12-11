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

/* UOAdmin\Core\UoaCommandService.cs
 * ChangeLog:
 *  12/10/2026, Luke (agent chat + event watch)
 *      Two bounded, cursor-drained rings on the shared service: an agent inbox (operator @agent lines in)
 *      and an event feed (the shard event lines the console receives in). EnqueueAgentMessage / EnqueueEvent
 *      fill them (from Interpreter's @agent handler and OnSystemMessage); DrainAgentMessages / DrainEvents
 *      back the MCP poll tools (Mcp\UoaTools.cs) so an agent's poll loop never sees a line twice. Records
 *      AgentMessage/AgentInbox and ShardEvent/EventFeed are those tools' JSON payloads. Bounded (200)
 *      sliding windows: once full, a new line evicts the oldest -- normal, so nothing is logged on eviction
 *      (logging under m_StateLock would also invert the lock order against the console's OutputLock). Each
 *      poll returns FirstSeq, the oldest sequence still retained, so a watcher below it knows it missed
 *      evicted lines even with a filter active.
 *  12/10/2026, Luke (events url discovery)
 *      StatusSnapshot gains EventsUrl, and BuildStatus fills it (ws://127.0.0.1:<port>/events) when the
 *      stream is enabled, else null -- so uoa_status advertises the push endpoint and an agent need not be
 *      told the URL out of band.
 *  12/10/2026, Luke (events websocket)
 *      Push support for the WebSocket event stream (Mcp\EventsSocket.cs). EventAppended/AgentAppended are
 *      bare wake signals raised after each enqueue (outside m_StateLock); the socket reads the ring by
 *      cursor, so they only say "re-read" and ordering is always the ring's. StreamId is a per-process,
 *      per-profile-switch identity so an old cursor can't carry to a new profile (SwitchProfile clears both
 *      rings and re-mints it). EventRange/AgentHeadSeq are cheap head reads for the ready frame and the
 *      inbox nudge.
 *  12/08/2026, Luke (generic / public release)
 *      The login server port and the direct shards are the active profile's (ResolvedLoginPort,
 *      DirectPorts), not a shared Ports.json: ping and the status snapshot read them per profile, and
 *      UOAdmin starts on the profile named "local" if there is one, else the first in the file.
 *  11/26/2026, Adam (command core, MCP visibility)
 *      An Activity event: a front door calls Note(text) to announce what it did, and the console shows it. So an
 *      MCP tool call (and a client connecting) is visible to the operator, the way a bridge agent line is -- the
 *      MCP server acts on this same shared session, and Adam should see it happen, not just its after-effect.
 *      Guard the profile, focus, and session collection with one lock.
 *      Share shard probes with the console and expose a bounded, cancellable readiness wait.
 *      Share the existing console login flow with the MCP tool and return per-shard results.
 *      Snapshot the focus and connected staff command targets together.
 *  11/26/2026, Adam (command core, slice 5 prep)
 *      The active profile (local/remote) moves here too, finishing the session state: the console and the
 *      in-process MCP server now share the profile, the sessions and the focus. BuildStatus() reads it, so it
 *      no longer takes a profile argument. local/remote switch it through SetProfile.
 *  11/26/2026, Adam (command core, slice 4)
 *      Verbs start returning structured results instead of only printing. UoaErrorCode is the stable error
 *      enum from the interface design note; SelectFocus() does select's parsing/resolution/focus-set and
 *      returns a SelectResult the console renders (same text) and the MCP server will return as data.
 *  11/26/2026, Adam (command core, slice 3)
 *      Move the mutable orchestration state here: the session store (by shard name) and the focus (null = all
 *      shards), with the queries that read them (Target, InGame, InFocus, IsFocused). Interpreter delegates;
 *      it still decides how to paint everything. BuildStatus now reads this state (profile stays a parameter).
 *  11/26/2026, Adam (command core, slice 2)
 *      The status read model: SessionInfo + StatusSnapshot records and BuildStatus(), one snapshot the console
 *      (status) and the bridge (BridgeStatus) both render from. IsExplicit moved in.
 *  11/26/2026, Adam (command core, slice 1)
 *      First version. The command core behind UOAdmin's front doors (the interactive console today; a CLI
 *      bridge and an in-process localhost MCP server later), so one implementation serves them all. Slice 1
 *      lifts the pure, side-effect-free resolution helpers out of Interpreter (Resolve, PingTargets, Swaps):
 *      no console behavior changes. Mutable state (sessions, focus, profile) and structured command results
 *      move here in later slices.
 */

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using UOAdmin.Config;
using UOAdmin.Net;

namespace UOAdmin.Core
{
    // ---- structured read model (what the CLI --json mode and the MCP server will serialize) ----

    // one shard's session, as status reports it
    public sealed record SessionInfo(
        string Shard,
        SessionState State,
        string? CharacterName,
        string? Account,
        bool Explicit,
        string? Reason,
        DateTime? Since,
        string? LastMessage);

    // a point-in-time view: the active profile, the focus (null = all shards), and every shard session
    public sealed record StatusSnapshot(
        string ProfileName,
        string Host,
        int LoginServerPort,
        IReadOnlyList<string>? Focus,
        IReadOnlyList<SessionInfo> Sessions,
        string? EventsUrl = null);

    // the stable error codes (the interface design note's error enum): consumers branch on the code, not the text
    public enum UoaErrorCode
    {
        None, UnknownShard, NotSelected, NotLoggedIn, ShardDown, Timeout, BadArgs, BridgeUnavailable,
        AccessDenied, MissingCredentials, LoginFailed
    }

    // what select did: Shown (no args: report the focus), SetAll (select all), Set (focus changed), Error (unchanged)
    public enum SelectOutcome { Shown, SetAll, Set, Error }

    // the result of select: the focus after it (null = all shards), whether shard names are known yet (false before
    // the first login), the focused shards not currently in game (advisory), and any error
    public sealed record SelectResult(
        SelectOutcome Outcome,
        IReadOnlyList<string>? Focus,
        bool NamesKnown,
        IReadOnlyList<string> NotInGame,
        UoaErrorCode Code,
        string? Message);

    public sealed record ShardReadiness(string Shard, int Port, PingResult Result, string Detail);

    public sealed record AwaitUpResult(string Shard, int? Port, bool Up, PingResult? State, long WaitedMs,
        UoaErrorCode Code, string? Detail);

    // ---- the two-way agent channel: operator chat in, shard events in (both drained by the MCP poll tools) ----

    // one operator line typed to the agent (@agent/@mikey/...): the tag it came from and the text after it
    public sealed record AgentMessage(long Seq, DateTime Ts, string From, string Text);

    // what uoa_agent_poll returns: the messages after the caller's cursor, the oldest sequence still retained
    // (so a watcher whose cursor is below it knows it missed messages the ring evicted), and the new head cursor
    public sealed record AgentInbox(long FirstSeq, long LastSeq, IReadOnlyList<AgentMessage> Messages);

    // one shard event UOAdmin received and painted: the shard, the event category tag if any, the line text
    public sealed record ShardEvent(long Seq, DateTime Ts, string Shard, string? Category, string Text);

    // what uoa_events_poll returns: the events after the caller's cursor, the oldest sequence still retained
    // (loss detection, even with a filter active), and the new head cursor
    public sealed record EventFeed(long FirstSeq, long LastSeq, IReadOnlyList<ShardEvent> Events);

    // Verb logic independent of how it is presented. Slice 1: config-only resolution helpers.
    // Slice 2: the status read model (one snapshot builder shared by the console, the bridge, and later MCP).
    public sealed partial class UoaCommandService
    {
        private readonly AdminConfig m_Config;
        private readonly object m_StateLock = new();
        private static readonly TimeSpan ReadinessInterval = TimeSpan.FromSeconds(1);

        public UoaCommandService(AdminConfig config)
        {
            m_Config = config;
            m_Profile = config.StartProfile;    // "local" if there is one, else the first profile in the file
        }

        // ---- orchestration state (slice 3-5): the active profile, one session per shard name, and the focus ----
        private readonly Dictionary<string, ShardSession> m_Sessions = new(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<string>? m_Focus;      // null = every shard
        private Profile m_Profile;          // local or remote; the local/remote commands switch it

        // the active profile (local/remote); the console and the MCP server share it
        public Profile Profile
        {
            get { lock (m_StateLock) return m_Profile; }
        }

        public void SwitchProfile(Profile profile)
        {
            lock (m_StateLock)
            {
                m_Profile = profile;
                m_Sessions.Clear();
                m_Focus = null;
                // the old profile's events/orders don't belong to the new one; a new StreamId voids any
                // WebSocket cursor still held against the old stream
                m_Events.Clear();
                m_AgentInbox.Clear();
                StreamId = Guid.NewGuid();
            }
            // prod any WebSocket writer to re-evaluate: it finds its cursor below the (now empty) ring's head
            // and closes, so the client reconnects and learns the new StreamId
            EventAppended?.Invoke();
            AgentAppended?.Invoke();
        }

        // what a front door just did, announced so the operator sees it. The console subscribes and shows each
        // one (the MCP server acts on this shared session; Adam watches it, as he watches the bridge's agent lines).
        public event Action<string>? Activity;
        public void Note(string text) => Activity?.Invoke(text);

        // bare wake signals for the WebSocket event stream (Mcp/EventsSocket.cs): raised after a line is
        // enqueued, carrying no payload -- the socket reads the ring by cursor, so these only say "re-read".
        public event Action? EventAppended;
        public event Action? AgentAppended;

        // a new identity per process start and per profile switch, so a WebSocket client's cursor from an old
        // stream can't carry over to a different profile's shards (the rings clear on a switch)
        public Guid StreamId { get; private set; } = Guid.NewGuid();

        // ---- the two-way agent channel: a bounded ring each for operator chat and for shard events ----
        // Both are drained by cursor (Seq) through the MCP poll tools, so the agent's poll loop never sees a
        // line twice. Bounded sliding windows: once full, each new line evicts the oldest -- normal, not an
        // error, so nothing is logged on eviction (that would fire on every event once full, and would also
        // invert the lock order: enqueue holds m_StateLock, a console Note wants OutputLock, while a reply
        // holds OutputLock and wants m_StateLock). A watcher detects an evicted gap from FirstSeq instead.
        private const int RingCap = 200;
        private readonly LinkedList<AgentMessage> m_AgentInbox = new();
        private readonly LinkedList<ShardEvent> m_Events = new();
        private long m_AgentSeq;
        private long m_EventSeq;

        // an operator line to the agent, from the console's @agent handler. Thread: the console.
        public void EnqueueAgentMessage(string from, string text)
        {
            lock (m_StateLock)
            {
                m_AgentInbox.AddLast(new AgentMessage(++m_AgentSeq, DateTime.UtcNow, from, text));
                while (m_AgentInbox.Count > RingCap)
                    m_AgentInbox.RemoveFirst();
            }
            AgentAppended?.Invoke();   // raised after the lock (r49's lock-order lesson)
        }

        // a shard event the console received, from OnSystemMessage. Thread: a shard connection's read loop.
        public void EnqueueEvent(string shard, string? category, string text)
        {
            lock (m_StateLock)
            {
                m_Events.AddLast(new ShardEvent(++m_EventSeq, DateTime.UtcNow, shard, category, text));
                while (m_Events.Count > RingCap)
                    m_Events.RemoveFirst();
            }
            EventAppended?.Invoke();   // raised after the lock (r49's lock-order lesson)
        }

        // the agent messages after the caller's cursor (0 = all we still hold), oldest first, with FirstSeq =
        // the oldest sequence still retained (head + 1 when empty: nothing retained, so caught up to the head).
        public AgentInbox DrainAgentMessages(long afterSeq)
        {
            lock (m_StateLock)
            {
                long first = m_AgentInbox.First is { } oldest ? oldest.Value.Seq : m_AgentSeq + 1;
                return new AgentInbox(first, m_AgentSeq, m_AgentInbox.Where(m => m.Seq > afterSeq).ToList());
            }
        }

        // the shard events after the caller's cursor, oldest first, optionally narrowed to one shard and/or a
        // case-insensitive substring (so a focused watch doesn't drag the whole feed over the wire each tick).
        // LastSeq is the head either way -- the caller advances past events the filter dropped, by design; a
        // watcher compares its cursor to FirstSeq to tell a filtered-out event from one the ring evicted unseen.
        public EventFeed DrainEvents(long afterSeq, string? shard, string? contains, string? category = null)
        {
            lock (m_StateLock)
            {
                long first = m_Events.First is { } oldest ? oldest.Value.Seq : m_EventSeq + 1;
                IEnumerable<ShardEvent> q = m_Events.Where(e => e.Seq > afterSeq);
                if (!string.IsNullOrWhiteSpace(shard))
                    q = q.Where(e => e.Shard.Equals(shard, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(category))
                    q = q.Where(e => string.Equals(e.Category, category, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(contains))
                    q = q.Where(e => e.Text.Contains(contains, StringComparison.OrdinalIgnoreCase));
                return new EventFeed(first, m_EventSeq, q.ToList());
            }
        }

        // the oldest and newest event sequence still retained (when empty, FirstSeq = LastSeq + 1 = "nothing
        // held, caught up to head"). For the WebSocket's ready frame and fresh-vs-resume cursor choice.
        public (long FirstSeq, long LastSeq) EventRange
        {
            get { lock (m_StateLock) return (m_Events.First is { } oldest ? oldest.Value.Seq : m_EventSeq + 1, m_EventSeq); }
        }

        // the newest agent-message sequence (the inbox head), for a lightweight "you have mail" nudge
        public long AgentHeadSeq { get { lock (m_StateLock) return m_AgentSeq; } }

        // the focus the console is on (select), or null = every shard
        public IReadOnlyList<string>? Focus
        {
            get { lock (m_StateLock) return m_Focus; }
        }

        public void SetFocus(IEnumerable<string>? shards)
        {
            IReadOnlyList<string>? focus = shards?.ToList().AsReadOnly();
            lock (m_StateLock)
                m_Focus = focus;
        }

        // the prompt's focus word: All, the one shard, or Multi
        public string Target
        {
            get
            {
                IReadOnlyList<string>? focus = Focus;
                return focus == null ? "All" : focus.Count == 1 ? focus[0] : "Multi";
            }
        }

        // Snapshot collections while they are locked so callers can enumerate them after the lock is released.
        public IReadOnlyCollection<ShardSession> Sessions
        {
            get { lock (m_StateLock) return m_Sessions.Values.ToArray(); }
        }

        public IReadOnlyCollection<string> SessionNames
        {
            get { lock (m_StateLock) return m_Sessions.Keys.ToArray(); }
        }

        public int SessionCount
        {
            get { lock (m_StateLock) return m_Sessions.Count; }
        }

        public bool TryGetSession(string shard, [NotNullWhen(true)] out ShardSession? session)
        {
            lock (m_StateLock)
                return m_Sessions.TryGetValue(shard, out session);
        }

        public void PutSession(ShardSession session)
        {
            lock (m_StateLock)
                m_Sessions[session.Shard] = session;
        }

        public IEnumerable<ShardSession> InGame
        {
            get { lock (m_StateLock) return m_Sessions.Values.Where(s => s.State == SessionState.InGame).ToArray(); }
        }

        public IEnumerable<ShardSession> InFocus => SnapshotStaffTargets().Sessions;

        internal (IReadOnlyList<string>? Focus, IReadOnlyList<ShardSession> Sessions) SnapshotStaffTargets()
        {
            lock (m_StateLock)
                return (m_Focus, m_Sessions.Values.Where(s => s.State == SessionState.InGame &&
                    (m_Focus == null || m_Focus.Contains(s.Shard, StringComparer.OrdinalIgnoreCase))).ToArray());
        }

        // focus on one or more shards (select UP AI, select Angel Island, Siege), or all (select all). The console
        // renders the result (same text as before); the MCP server returns it as data.
        public SelectResult SelectFocus(string args)
        {
            lock (m_StateLock)
            {
                if (args.Length == 0)       // no args: just report where the focus is
                    return new SelectResult(SelectOutcome.Shown, m_Focus, m_Sessions.Count > 0, Array.Empty<string>(), UoaErrorCode.None, null);
                if (args.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    m_Focus = null;
                    return new SelectResult(SelectOutcome.SetAll, null, m_Sessions.Count > 0, Array.Empty<string>(), UoaErrorCode.None, null);
                }

                List<string> known = m_Sessions.Keys.ToList();

                // names have spaces (Angel Island): commas separate names; otherwise the whole text is tried as one
                // name first, then each word. (Before the first login nothing can be checked: words that are all
                // aliases are several shards, anything else is one name.)
                List<string> typed;
                string[] words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (args.Contains(','))
                    typed = args.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                else if (known.Count == 0)
                    typed = words.All(m_Config.Aliases.ContainsKey) ? words.ToList() : new() { args };
                else if (Resolve(args, known, out _) != null)
                    typed = new() { args };
                else
                    typed = words.ToList();

                List<string> focus = new();
                foreach (string t in typed)
                {
                    string? name = Resolve(t, known, out string? error);
                    if (name == null)       // nothing changes
                        return new SelectResult(SelectOutcome.Error, m_Focus, known.Count > 0, Array.Empty<string>(), UoaErrorCode.UnknownShard, error);
                    if (!focus.Contains(name, StringComparer.OrdinalIgnoreCase))
                        focus.Add(name);
                }

                m_Focus = focus.AsReadOnly();
                bool namesKnown = known.Count > 0;
                List<string> notInGame = namesKnown
                    ? focus.Where(f => !m_Sessions.TryGetValue(f, out ShardSession? session) || session.State != SessionState.InGame).ToList()
                    : new();
                return new SelectResult(SelectOutcome.Set, m_Focus, namesKnown, notInGame, UoaErrorCode.None, null);
            }
        }

        // A shard's name from what was typed: an alias from uoadmin.json (UP), the full name, or a unique
        // start of one (ang). 'known' = the server list's names; empty before the first login, when a
        // name that isn't an alias is taken as typed and login checks it.
        public string? Resolve(string typed, IReadOnlyCollection<string> known, out string? error)
        {
            error = null;
            string name = m_Config.Aliases.TryGetValue(typed, out string? full) ? full : typed;
            if (known.Count == 0)
                return name;

            string? exact = known.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;
            List<string> starts = known.Where(k => k.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (starts.Count == 1)
                return starts[0];

            error = starts.Count == 0
                ? $"No shard '{typed}'. Shards: {string.Join(", ", known)}."
                : $"'{typed}' could be {string.Join(" or ", starts)}.";
            return null;
        }

        // the shards ping knows: the login server (Administrative) and the "direct" shards, at their
        // Ports.json ports; the focus (null = all) narrows them
        public (string Host, IReadOnlyList<(string Shard, int Port)> Targets) BuildPingPlan()
        {
            lock (m_StateLock)
                return (m_Profile.Host, PingTargets(m_Profile, m_Focus));
        }

        private List<(string Shard, int Port)> PingTargets(Profile profile, IReadOnlyList<string>? focus)
        {
            List<(string Shard, int Port)> all = new() { ("Administrative", profile.ResolvedLoginPort) };
            all.AddRange(profile.DirectPorts);
            if (focus == null)
                return all;
            List<string> names = all.Select(t => t.Shard).ToList();
            HashSet<string> focused = new(StringComparer.OrdinalIgnoreCase);
            foreach (string f in focus)
                if (Resolve(f, names, out _) is string name)
                    focused.Add(name);
            return all.Where(t => focused.Contains(t.Shard)).ToList();
        }

        public async Task<ShardReadiness> ProbeAsync(string host, string shard, int port,
            CancellationToken cancellationToken = default)
        {
            var (result, detail) = await StatusPing.PingAsync(host, port, cancellationToken);
            return new ShardReadiness(shard, port, result, detail);
        }

        public async Task<AwaitUpResult> AwaitUpAsync(string shard, int timeoutSeconds, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(shard) || timeoutSeconds is < 1 or > 20)
                return new AwaitUpResult(shard, null, false, null, 0, UoaErrorCode.BadArgs,
                    "Give one shard name and a timeout from 1 to 20 seconds.");

            Profile profile = Profile;
            var targets = PingTargets(profile, null);
            string? name = Resolve(shard.Trim(), targets.Select(t => t.Shard).ToArray(), out string? error);
            if (name == null)
                return new AwaitUpResult(shard, null, false, null, 0, UoaErrorCode.UnknownShard, error);

            int port = targets.First(t => t.Shard.Equals(name, StringComparison.OrdinalIgnoreCase)).Port;
            string host = profile.Host;
            Stopwatch watch = Stopwatch.StartNew();
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            ShardReadiness? last = null;
            try
            {
                while (true)
                {
                    last = await ProbeAsync(host, name, port, deadline.Token);
                    if (last.Result == PingResult.Ready)
                        return new AwaitUpResult(name, port, true, last.Result, watch.ElapsedMilliseconds, UoaErrorCode.None, last.Detail);
                    await Task.Delay(ReadinessInterval, deadline.Token);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new AwaitUpResult(name, port, false, last?.Result, watch.ElapsedMilliseconds, UoaErrorCode.Timeout,
                    last?.Detail ?? "No status reply before the deadline.");
            }
        }

        // login as, on a shard already in game: true when it's someone else (log out, enter as the one named)
        public static bool Swaps(ShardSession existing, LoginEntry? chosen) =>
            chosen != null && !(existing.Login?.Account.Equals(chosen.Account, StringComparison.OrdinalIgnoreCase) == true
                && (chosen.Character.Length == 0 || chosen.Character.Equals(existing.CharacterName, StringComparison.OrdinalIgnoreCase)));

        // a point-in-time snapshot of the sessions, for status (the console and the bridge today, the MCP server next).
        // The caller passes the live state; the console still decides how to paint it.
        public StatusSnapshot BuildStatus()
        {
            lock (m_StateLock)
            {
                Profile profile = m_Profile;
                List<SessionInfo> list = new();
                foreach (ShardSession s in m_Sessions.Values)
                    list.Add(new SessionInfo(s.Shard, s.State, s.CharacterName, s.Login?.Account,
                        IsExplicit(profile, s), s.Reason, s.Since, s.LastMessage));
                // when the event stream is on, tell an agent where it is, so it can subscribe without being
                // told the URL out of band (the WebSocket is not an MCP tool, so nothing else advertises it)
                McpOptions? mcp = m_Config.Mcp;
                string? eventsUrl = mcp is { Enabled: true, Events: true }
                    ? $"ws://127.0.0.1:{mcp.Port}/events"
                    : null;
                return new StatusSnapshot(profile.Name, profile.Host, profile.ResolvedLoginPort, m_Focus, list, eventsUrl);
            }
        }

        // a session entered with "login as": its login isn't one of uoadmin.json's for that shard
        private static bool IsExplicit(Profile profile, ShardSession s) =>
            s.Login is LoginEntry login && !profile.LoginsFor(s.Shard).Any(e =>
                e.Account.Equals(login.Account, StringComparison.OrdinalIgnoreCase) && e.Character.Equals(login.Character, StringComparison.OrdinalIgnoreCase));
    }
}
