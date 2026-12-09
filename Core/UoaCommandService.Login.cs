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

/* UOAdmin\Core\UoaCommandService.Login.cs
 * ChangeLog:
 *  11/26/2026, Adam (shared login)
 *      New module checkin. Move the login workflow from Shell\Interpreter.cs and share it with MCP.
 *  12/08/2026, Luke (generic / public release)
 *      The login server port and the direct shards come from the active profile (ResolvedLoginPort,
 *      DirectPorts) now that they can be inline per profile, not only from a shared Ports.json; the
 *      session reports uoadmin.json's "client" version.
 */

using System.Net;
using System.Net.Sockets;
using UOAdmin.Config;
using UOAdmin.Net;

namespace UOAdmin.Core
{
    public sealed record LoginRequest(string Shard, bool Direct, LoginEntry? As = null, IReadOnlyCollection<string>? Only = null);
    public sealed record LoginShardResult(string Shard, bool LoggedIn, bool AlreadyInGame, string? Character,
        UoaErrorCode Code, string? Detail);
    public sealed record LoginResult(IReadOnlyList<LoginShardResult> Shards, UoaErrorCode Code, string? Detail);
    internal enum LoginOutput { Line, Information, Success, Error }

    public sealed partial class UoaCommandService
    {
        private static readonly TimeSpan StartingWait = TimeSpan.FromMinutes(2);
        private bool m_LastLoginWasDirect;

        internal bool LastLoginWasDirect
        {
            get { lock (m_StateLock) return m_LastLoginWasDirect; }
        }

        internal LoginResult RunLogin(LoginRequest request, CredentialStore credentials,
            Action<ShardSession> observe, Action<string, LoginOutput> output, Func<string, string?>? prompt,
            CancellationToken cancellationToken = default)
        {
            Profile profile;
            IReadOnlyList<string>? focus;
            lock (m_StateLock)
            {
                profile = m_Profile;
                focus = m_Focus;
            }
            return new LoginRun(this, profile, focus, credentials, observe, output, prompt, cancellationToken).Run(request);
        }

        private sealed class LoginRun(UoaCommandService service, Profile profile, IReadOnlyList<string>? originalFocus,
            CredentialStore credentials, Action<ShardSession> observe, Action<string, LoginOutput> output,
            Func<string, string?>? prompt, CancellationToken cancellationToken)
        {
            private readonly Dictionary<string, (string Password, bool Typed)> m_Passwords = new(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> m_Refused = new(StringComparer.OrdinalIgnoreCase);
            private bool m_Cancelled;

            private void Line(string text) => output(text, LoginOutput.Line);
            private void Error(string text) => output(text, LoginOutput.Error);
            private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

            internal LoginResult Run(LoginRequest request)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LoginEntry? lsEntry = profile.LoginServerAccount;
                if (lsEntry == null || lsEntry.IsPlaceholder)
                    return Reject(UoaErrorCode.BadArgs, $"Fill in the {profile.Name} logins in {service.m_Config.FilePath} first.");
                if (!TryGetPassword(lsEntry.Account, out string lsPassword))
                    return MissingPassword(lsEntry.Account);

                string host = profile.Host;
                int port = profile.ResolvedLoginPort;
                bool direct = request.Direct;
                IReadOnlyList<ServerEntry> servers = Array.Empty<ServerEntry>();
                Func<string, Relay> reach = _ => throw new InvalidOperationException();
                if (!direct)
                {
                    Line($"Login server {host}:{port} as {lsEntry.Account}...");
                    try
                    {
                        servers = Wait(LoginServerClient.GetServersAsync(host, port, lsEntry.Account, lsPassword));
                        Accepted(lsEntry.Account);
                        // The relay key is for one attempt. Ask the login server for a fresh relay each time.
                        reach = name => Wait(LoginServerClient.GetRelayAsync(host, port, lsEntry.Account, lsPassword, name));
                    }
                    catch (UnreachableException ex)
                    {
                        Error($"{ex.Message} Going direct to the game servers.");
                        direct = true;
                    }
                    catch (Exception ex) when (ex is LoginRejectedException || ex is ProtocolException)
                    {
                        Error(ex.Message);
                        if (ex is LoginRejectedException { BadPassword: true } && credentials.Forget(profile.Name, lsEntry.Account))
                            Line($"The cached password for {lsEntry.Account} was forgotten; it won't be tried again.");
                        return new LoginResult(Array.Empty<LoginShardResult>(), UoaErrorCode.LoginFailed, ex.Message);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (direct && !TryDirect(host, out servers, out reach, out string? directError))
                    return Reject(UoaErrorCode.ShardDown, directError!);

                lock (service.m_StateLock)
                    service.m_LastLoginWasDirect = direct;

                List<string> names = servers.Select(server => server.Name).ToList();
                if (request.Shard.Length != 0)
                {
                    string? resolved = service.Resolve(request.Shard, names, out string? error);
                    ServerEntry? target = resolved == null ? null : servers.FirstOrDefault(server => server.Name == resolved);
                    if (target == null)
                        return Reject(UoaErrorCode.UnknownShard, error ?? $"No shard '{request.Shard}' is in the server list.");
                    LoginShardResult result = Enter(target.Name, reach, request.As, single: true);
                    return new LoginResult(new[] { result }, result.Code, result.Detail);
                }

                if (request.Only != null)
                {
                    var returning = servers.Where(server => request.Only.Contains(server.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                    if (returning.Count == 0)
                        return Reject(UoaErrorCode.UnknownShard, $"None of {string.Join(", ", request.Only)} is in the server list now.", LoginOutput.Error);
                    return EnterAll(returning, reach, request.As);
                }
                if (originalFocus == null)
                    return EnterAll(servers, reach, request.As);

                List<string> focus = new();
                string? lastResolutionError = null;
                foreach (string entry in originalFocus)
                {
                    string? resolved = service.Resolve(entry, names, out string? error);
                    if (resolved == null)
                    {
                        lastResolutionError = error;
                        Line(error!);
                    }
                    else if (!focus.Contains(resolved, StringComparer.OrdinalIgnoreCase))
                        focus.Add(resolved);
                }
                List<ServerEntry> selected = servers.Where(server => focus.Contains(server.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                if (selected.Count == 0)
                    return new LoginResult(Array.Empty<LoginShardResult>(), UoaErrorCode.UnknownShard,
                        lastResolutionError ?? "No shards in focus are in the server list.");
                lock (service.m_StateLock)
                {
                    if (ReferenceEquals(service.m_Focus, originalFocus))
                        service.m_Focus = focus.AsReadOnly();
                }
                return EnterAll(selected, reach, request.As);
            }

            private LoginResult EnterAll(IReadOnlyList<ServerEntry> servers, Func<string, Relay> reach, LoginEntry? chosen)
            {
                Line($"Logging in to {servers.Count} shards, one at a time.");
                List<LoginShardResult> results = new();
                foreach (ServerEntry server in servers)
                {
                    results.Add(Enter(server.Name, reach, chosen, single: false));
                    if (m_Cancelled)
                    {
                        Error("Login stopped.");
                        break;
                    }
                }
                int inGame = servers.Count(server => service.TryGetSession(server.Name, out ShardSession? session) &&
                    session.State == SessionState.InGame);
                bool complete = inGame == servers.Count;
                output($"In game on {inGame} of {servers.Count} shards." +
                    (complete ? "" : " status shows why the others failed."), complete ? LoginOutput.Success : LoginOutput.Error);
                return new LoginResult(results, UoaErrorCode.None, null);
            }

            private LoginShardResult Enter(string shard, Func<string, Relay> reach, LoginEntry? chosen, bool single)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (service.TryGetSession(shard, out ShardSession? previous) && previous.State == SessionState.InGame)
                {
                    if (!Swaps(previous, chosen))
                    {
                        Line(single ? $"Already in {shard} as {previous.CharacterName}." :
                            $"{shard}: already in game as {previous.CharacterName}.");
                        return new LoginShardResult(shard, true, true, previous.CharacterName, UoaErrorCode.None, null);
                    }
                    previous.Close();
                    Line($"{shard}: logged out {previous.CharacterName} ({previous.Login?.Account}) for {chosen!.Account}.");
                }

                ShardSession session = new(shard, service.m_Config.Client);
                observe(session);
                service.PutSession(session);
                try
                {
                    return EnterNew(session, reach, chosen);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (session.State != SessionState.InGame)
                        session.MarkFailed("login cancelled");
                    throw;
                }
            }

            private LoginShardResult EnterNew(ShardSession session, Func<string, Relay> reach, LoginEntry? chosen)
            {
                string shard = session.Shard;
                Relay? first;
                try
                {
                    first = reach(shard);
                }
                catch (Exception ex) when (ex is LoginRejectedException or ProtocolException)
                {
                    Error($"{shard}: {ex.Message}");
                    return Failed(session, ex is UnreachableException ? UoaErrorCode.ShardDown : UoaErrorCode.LoginFailed, ex.Message);
                }

                var (code, detail, waited) = WaitReady(shard, first.Address.ToString(), first.Port);
                if (detail != null)
                {
                    Error($"{shard}: {detail}; no login tried.");
                    return Failed(session, code, detail);
                }
                if (waited)
                    first = null;   // get a fresh relay after waiting for the shard to start

                IReadOnlyList<LoginEntry> logins = chosen != null ? new[] { chosen } : profile.LoginsFor(shard);
                bool skippedPassword = false;
                foreach (LoginEntry login in logins)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (chosen == null && login.IsPlaceholder)
                        continue;
                    if (m_Refused.Contains(login.Account))
                    {
                        Line($"{shard}: skipping {login.Account} (refused earlier in this login).");
                        continue;
                    }
                    if (!TryGetPassword(login.Account, out string password))
                    {
                        if (prompt != null)
                        {
                            m_Cancelled = true;
                            return Failed(session, UoaErrorCode.MissingCredentials, $"no password for {login.Account}");
                        }
                        Error($"{shard}: no cached password for {login.Account}; skipped (type login at the keyboard to enter it).");
                        skippedPassword = true;
                        continue;
                    }

                    Relay relay;
                    try
                    {
                        relay = first ?? reach(shard);
                        first = null;
                    }
                    catch (Exception ex) when (ex is LoginRejectedException or ProtocolException)
                    {
                        Error($"{shard}: {ex.Message}");
                        return Failed(session, ex is UnreachableException ? UoaErrorCode.ShardDown : UoaErrorCode.LoginFailed, ex.Message);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    Line($"{shard}: entering as {(login.Character.Length > 0 ? login.Character : "its first character")} ({login.Account}) at {relay.Address}:{relay.Port}...");
                    if (Wait(session.EnterAsync(relay, login, password)))
                    {
                        Accepted(login.Account);
                        output($"{shard}: in game as {session.CharacterName}.", LoginOutput.Success);
                        foreach (string command in profile.OnLogin)
                        {
                            string? error = Wait(session.SayAsync(command));
                            output(error == null ? $"{shard}: on login: {command}" :
                                $"{shard}: on login: {command} not sent: {error}", LoginOutput.Information);
                        }
                        return new LoginShardResult(shard, true, false, session.CharacterName, UoaErrorCode.None, null);
                    }

                    Error($"{shard}: {session.Reason}");
                    if (session.Fail == FailKind.LoginRefused)
                    {
                        // A game refusal can mean a shard restarted. Keep the cached password and skip
                        // the account for the rest of this run to avoid repeated login throttling.
                        m_Refused.Add(login.Account);
                        if (credentials.Has(profile.Name, login.Account))
                            Line($"{shard}: the cached password for {login.Account} was kept; if it's wrong, forget {login.Account}.");
                    }
                    if (session.Fail is FailKind.Unreachable or FailKind.NoSuchCharacter)
                        return SessionFailure(session);
                }

                if (session.State != SessionState.Failed)
                    return skippedPassword ? Failed(session, UoaErrorCode.MissingCredentials, "no cached password for an available login") :
                        Failed(session, UoaErrorCode.LoginFailed, chosen != null ? $"no login as {chosen.Account}" : "no usable login in uoadmin.json");
                Error($"{shard}: no login could get in.");
                return SessionFailure(session);
            }

            private (UoaErrorCode Code, string? Detail, bool Waited) WaitReady(string shard, string host, int port)
            {
                bool waited = false;
                DateTime giveUp = DateTime.UtcNow + StartingWait;
                while (true)
                {
                    var (result, text) = Wait(StatusPing.PingAsync(host, port, cancellationToken));
                    if (result == PingResult.Ready)
                    {
                        if (waited)
                            output($"{shard}: ready.", LoginOutput.Information);
                        return (UoaErrorCode.None, null, waited);
                    }
                    if (result == PingResult.Down)
                        return (UoaErrorCode.ShardDown, $"down ({text})", waited);
                    if (DateTime.UtcNow >= giveUp)
                        return (UoaErrorCode.Timeout,
                            $"still starting after {StartingWait.TotalMinutes:0} minutes (it takes connections but doesn't answer)", waited);
                    if (!waited)
                        output($"{shard}: still starting; waiting for it (up to {StartingWait.TotalMinutes:0} minutes)...", LoginOutput.Information);
                    waited = true;
                    Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).GetAwaiter().GetResult();
                }
            }

            private bool TryDirect(string host, out IReadOnlyList<ServerEntry> servers, out Func<string, Relay> reach, out string? error)
            {
                servers = Array.Empty<ServerEntry>();
                reach = _ => throw new InvalidOperationException();
                error = null;
                if (profile.DirectPorts.Count == 0)
                {
                    error = $"No \"direct\" shards for profile '{profile.Name}' in {service.m_Config.FilePath}.";
                    return false;
                }
                IPAddress address;
                try
                {
                    address = IPAddress.TryParse(host, out IPAddress? parsed) ? parsed :
                        Dns.GetHostAddresses(host).First(candidate => candidate.AddressFamily == AddressFamily.InterNetwork);
                }
                catch (Exception ex) when (ex is SocketException || ex is InvalidOperationException)
                {
                    error = $"Can't find {host}: {ex.Message}";
                    return false;
                }

                Line($"Direct to {host} ({address}), login server bypassed.");
                Dictionary<string, int> ports = new(StringComparer.OrdinalIgnoreCase);
                List<ServerEntry> list = new();
                foreach (var (name, port) in profile.DirectPorts)
                {
                    ports[name] = port;
                    list.Add(new ServerEntry(list.Count, name, 0, 0));
                }
                servers = list;
                reach = name => new Relay(name, address, ports[name], Random.Shared.Next(1, int.MaxValue));
                return true;
            }

            private bool TryGetPassword(string account, out string password)
            {
                if (m_Passwords.TryGetValue(account, out var known))
                {
                    password = known.Password;
                    return true;
                }
                if (credentials.TryGet(profile.Name, account, out password))
                {
                    m_Passwords[account] = (password, false);
                    return true;
                }
                if (prompt == null)
                    return false;
                string? entered = prompt(account);
                if (string.IsNullOrEmpty(entered))
                {
                    Line("Cancelled.");
                    return false;
                }
                password = entered;
                m_Passwords[account] = (password, true);
                return true;
            }

            private void Accepted(string account)
            {
                if (m_Passwords.TryGetValue(account, out var known) && known.Typed)
                {
                    credentials.Set(profile.Name, account, known.Password);
                    m_Passwords[account] = (known.Password, false);
                }
            }

            private LoginResult MissingPassword(string account)
            {
                string message = $"No cached password for {account}: type login at the keyboard to enter it.";
                return prompt == null ? Reject(UoaErrorCode.MissingCredentials, message, LoginOutput.Error) :
                    new LoginResult(Array.Empty<LoginShardResult>(), UoaErrorCode.MissingCredentials, $"No password for {account}.");
            }

            private LoginResult Reject(UoaErrorCode code, string detail, LoginOutput kind = LoginOutput.Line)
            {
                output(detail, kind);
                return new LoginResult(Array.Empty<LoginShardResult>(), code, detail);
            }

            private static LoginShardResult Failed(ShardSession session, UoaErrorCode code, string detail)
            {
                session.MarkFailed(detail);
                return new LoginShardResult(session.Shard, false, false, null, code, detail);
            }

            private static LoginShardResult SessionFailure(ShardSession session)
            {
                UoaErrorCode code = session.Fail switch
                {
                    FailKind.Unreachable => UoaErrorCode.ShardDown,
                    FailKind.Timeout => UoaErrorCode.Timeout,
                    _ => UoaErrorCode.LoginFailed,
                };
                return new LoginShardResult(session.Shard, false, false, null, code, session.Reason);
            }
        }
    }
}
