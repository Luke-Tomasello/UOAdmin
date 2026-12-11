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

/* UOAdmin\Config\AdminConfig.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version. uoadmin.json: the Ports.json path and two profiles (local, remote), each with a
 *      host and, per shard, an ordered list of account + character (the second is the fallback when
 *      the first can't get in). "default" covers shards not named. Passwords never live here
 *      (see CredentialStore).
 *      onLogin: per profile, staff commands said on each shard as soon as the character is in the world
 *      (e.g. "[self set hidden true"). Each must start with [ and fit the server's 128 characters.
 *      aliases: short names for select (UP -> Upheaval), shared by both profiles; no spaces or commas.
 *      direct: for direct connect, each shard's server list name -> its Ports.json key (the names
 *      differ: "UO Seasons" is SeasonsPort), checked against Ports.json at load.
 *  11/26/2026, Adam (MCP)
 *      mcp: the optional in-process MCP server (Mcp\McpHost.cs). "enabled" (default off) turns it on;
 *      "port" is its loopback port (default 8760), checked at load. Absent means off.
 *      "allowSend" defaults to true. Set it to false to hide raw command sending from MCP.
 *  12/08/2026, Luke (generic / public release)
 *      Closing the gap between the usage page and the code so a non-Angel-Island owner can use UOAdmin:
 *      "ports" (the shards' Ports.json) is now OPTIONAL. Each profile may give its own "loginPort"
 *      (default: the ports file's login port if there is one, else 2593) and its own "direct" map whose
 *      value is a port NUMBER ("Britannia": 2594) or, when a ports file is present, a key in it
 *      ("UO Seasons": "SeasonsPort"). The old top-level "direct" (key form) still works and is used by
 *      any profile without its own. So the login port and the direct ports are now per profile, not one
 *      shared Ports.json.
 *      "client": the client version UOAdmin reports to the game server (0xBD), default 6.0.1.10.
 *      "cliloc": the path to the client's Cliloc.enu (see Core\Cliloc.cs for the search order).
 *      Any number of profiles, named as you like (not only local/remote): each needs a host and a
 *      "default" login list. UOAdmin starts on "local" if there is one, else the first profile. An
 *      optional per-profile "letter" sets the prompt letter (else the name's first letter).
 *      "commandPrefix": the mark that makes a line a server command (sent to the shard) instead of a
 *      local console command, "[" by default (the RunUO/ServUO prefix). onLogin commands and typed
 *      lines are tested against it; set it if your server's prefix differs.
 *  12/09/2026, Luke (admin event tags)
 *      "events": the category table for server event tags. A server can start a System Message with a
 *      bracketed category ("[Exception] ...", "[Connection] ...", "[Command] ...") and UOAdmin colors it,
 *      optionally dings, optionally hides it. Each category is a color name ("red") or an object
 *      ({ "color": "red", "bell": true, "mute": false }). Baked defaults (exception red + dings, connection
 *      yellow, command cyan) are overridden or extended here; an admin adds their own ("foo": "magenta")
 *      for a server that tags "[foo] ...". Built into EventStyles at load (Config\EventStyles.cs); an
 *      unknown tag is shown verbatim. Which categories a server sends is its business (on Angel Island a
 *      per-session subscription, "[AdminEvents Connection Command Exception" in onLogin).
 *  12/10/2026, Luke (agent chat + event watch)
 *      Two more mcp options for the two-way agent channel (Mcp\UoaTools.cs). "allowChat" (default true)
 *      registers uoa_agent_say, the tool that lets the agent speak back into the console; set it false to
 *      keep a silent, read-only observer (status and the poll tools still work). "agentName" (default
 *      "agent") is the voice prefix those lines carry ("@agent: ...").
 *  12/10/2026, Luke (events websocket)
 *      "events" (default off): opt-in for the loopback WebSocket event stream (Mcp\EventsSocket.cs) on the
 *      MCP port's /events path. A push wake for the agent's feeds so it reacts without polling. Loopback +
 *      Origin validation gate it; read-only out.
 */

using System.Text.Json;
using System.Text.Json.Serialization;

namespace UOAdmin.Config
{
    public sealed class ConfigException : Exception
    {
        public ConfigException(string message) : base(message) { }
    }

    public sealed class LoginEntry
    {
        public string Account { get; set; } = "";
        public string Character { get; set; } = "";

        // still the "<...>" text shipped in uoadmin.json
        [JsonIgnore]
        public bool IsPlaceholder =>
            Account.Trim().Length == 0 || Character.Trim().Length == 0 ||
            Account.StartsWith('<') || Character.StartsWith('<');

        public override string ToString() => $"{Account} / {Character}";
    }

    public sealed class Profile
    {
        public const string DefaultLogins = "default";

        // the login server's port when neither this profile nor a ports file names one
        public const int DefaultLoginPort = 2593;

        [JsonIgnore]
        public string Name { get; internal set; } = "";

        public string Host { get; set; } = "";

        // the login server's port for this profile; null = inherit (the ports file, else 2593)
        public int? LoginPort { get; set; }

        // direct connect, this profile's own: shard server-list name -> a port number, or (with a ports
        // file) a key in it. A profile without its own uses the top-level "direct".
        public Dictionary<string, string> Direct { get; set; } = new();

        // optional prompt letter (else the profile name's first letter)
        [JsonPropertyName("letter")]
        public string? LetterOverride { get; set; }

        public Dictionary<string, List<LoginEntry>> Logins { get; set; } = new();

        // staff commands said on each shard right after the character enters the world
        public List<string> OnLogin { get; set; } = new();

        // the server takes at most this much speech
        public const int MaxCommand = 128;

        // resolved at load: the login server port, and the direct shards with their ports (file order)
        [JsonIgnore]
        public int ResolvedLoginPort { get; internal set; } = DefaultLoginPort;

        [JsonIgnore]
        public IReadOnlyList<(string Shard, int Port)> DirectPorts { get; internal set; } = Array.Empty<(string, int)>();

        // L, R, ... for the prompt: the "letter" override if given, else the name's first letter
        [JsonIgnore]
        public string Letter =>
            !string.IsNullOrWhiteSpace(LetterOverride) ? LetterOverride!.Trim().Substring(0, 1).ToUpperInvariant() :
            Name.Length > 0 ? Name.Substring(0, 1).ToUpperInvariant() : "?";

        // the ordered logins for a shard: its own list, else the default list
        public IReadOnlyList<LoginEntry> LoginsFor(string shard)
        {
            if (Logins.TryGetValue(shard, out List<LoginEntry>? list) && list.Count > 0)
                return list;
            if (Logins.TryGetValue(DefaultLogins, out List<LoginEntry>? fallback))
                return fallback;
            return Array.Empty<LoginEntry>();
        }

        // the login server leg uses the first account in the default list (the server list is per account)
        public LoginEntry? LoginServerAccount => LoginsFor(DefaultLogins).FirstOrDefault();

        // every distinct account this profile may use, in config order
        public IEnumerable<string> Accounts =>
            Logins.Values.SelectMany(l => l).Select(e => e.Account).Distinct(StringComparer.OrdinalIgnoreCase);

        public bool HasPlaceholders => Logins.Values.SelectMany(l => l).Any(e => e.IsPlaceholder);
    }

    // the in-process MCP server (uoadmin.json "mcp"): off unless enabled, and always loopback-only
    public sealed class McpOptions
    {
        public bool Enabled { get; set; }
        public int Port { get; set; } = 8760;
        public bool AllowSend { get; set; } = true;
        public bool AllowChat { get; set; } = true;
        public string AgentName { get; set; } = "agent";
        public bool Events { get; set; }
    }

    public sealed class AdminConfig
    {
        public const string FileName = "uoadmin.json";

        // the profile UOAdmin starts on when there is one named this; else the first profile in the file
        public const string StartProfileName = "local";

        // optional: the shards' own Ports.json. Without it, each profile gives its ports inline.
        public string Ports { get; set; } = "";

        // the client version UOAdmin reports to the game server (0xBD)
        public string Client { get; set; } = Net.GamePacketLengths.ClientVersion;

        // optional: the path to the client's Cliloc.enu (Core\Cliloc.cs has the search order)
        public string? Cliloc { get; set; }

        // the prefix that marks a line as a server command (sent to the shard) rather than a local
        // console command. "[" by default (the RunUO/ServUO command prefix); set it to your server's.
        public string CommandPrefix { get; set; } = "[";

        public Dictionary<string, Profile> Profiles { get; set; } = new();

        // the in-process MCP server; absent or "enabled": false means off (and off is the default)
        public McpOptions? Mcp { get; set; }

        // short names for select: alias -> the shard's server list name (UP -> Upheaval)
        public Dictionary<string, string> Aliases { get; set; } = new();

        // optional: the look of server event tags. A category ([Exception], [Connection], ...) maps to a
        // color name ("red") or an object ({ "color": "red", "bell": true, "mute": false }). Overrides or
        // extends the baked defaults; built into EventStyles at load. See Config\EventStyles.cs.
        public Dictionary<string, JsonElement>? Events { get; set; }

        // the built category table (baked defaults + "events"); used to color/ding/hide an inbound [Tag]
        [JsonIgnore]
        public EventTable EventStyles { get; private set; } = EventTable.Defaults();

        // direct connect, shared default: the shard's server list name -> its Ports.json key, in login
        // order. A profile with its own "direct" uses that instead. Kept for configs written before
        // per-profile direct (the login port and direct ports used to live only in Ports.json).
        public Dictionary<string, string> Direct { get; set; } = new();

        [JsonIgnore]
        public string FilePath { get; private set; } = "";

        [JsonIgnore]
        public string PortsPath { get; private set; } = "";

        [JsonIgnore]
        public bool HasPortsFile { get; private set; }

        [JsonIgnore]
        public PortsTable PortTable { get; private set; } = PortsTable.Empty;

        public Profile GetProfile(string name) => Profiles[name];

        // the profile to start on: StartProfileName if present (so MCP's local-only gate still makes
        // sense), else the first profile in the file
        [JsonIgnore]
        public Profile StartProfile =>
            Profiles.TryGetValue(StartProfileName, out Profile? local) ? local : Profiles.Values.First();

        public static AdminConfig Load(string? path)
        {
            // UOAdmin.exe is built into the project folder, next to uoadmin.json (like the shards)
            string file = path != null ? Path.GetFullPath(path) : Path.Combine(AppContext.BaseDirectory, FileName);

            if (!File.Exists(file))
                throw new ConfigException($"Can't find {file}.");

            AdminConfig? config;
            try
            {
                JsonSerializerOptions options = new()
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                };
                config = JsonSerializer.Deserialize<AdminConfig>(File.ReadAllText(file), options);
            }
            catch (JsonException ex)
            {
                throw new ConfigException($"{file}: {ex.Message}");
            }

            if (config == null)
                throw new ConfigException($"{file} is empty.");

            config.FilePath = file;
            config.Validate();
            return config;
        }

        private void Validate()
        {
            // names are matched without regard to case
            Profiles = new Dictionary<string, Profile>(Profiles, StringComparer.OrdinalIgnoreCase);
            Aliases = new Dictionary<string, string>(Aliases, StringComparer.OrdinalIgnoreCase);
            Direct = new Dictionary<string, string>(Direct, StringComparer.OrdinalIgnoreCase);

            foreach (var (alias, shard) in Aliases)
            {
                if (alias.Contains(' ') || alias.Contains(',') || alias.Equals("all", StringComparison.OrdinalIgnoreCase))
                    throw new ConfigException($"{FilePath}: alias \"{alias}\" can't contain spaces or commas, or be \"all\".");
                if (shard.Trim().Length == 0)
                    throw new ConfigException($"{FilePath}: alias \"{alias}\" names no shard.");
            }

            if (Client.Trim().Length == 0)
                throw new ConfigException($"{FilePath}: \"client\" is empty (e.g. \"6.0.1.10\").");

            if (Profiles.Count == 0)
                throw new ConfigException($"{FilePath}: no profiles. Define at least one (usually \"local\").");

            // the ports file is optional; load it only when named, and let a profile's inline ports stand in
            if (Ports.Trim().Length != 0)
            {
                PortsPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(FilePath)!, Ports));
                PortTable = PortsTable.Load(PortsPath);
                HasPortsFile = true;
            }

            if (Mcp is { Enabled: true } && (Mcp.Port < 1 || Mcp.Port > 65535))
                throw new ConfigException($"{FilePath}: mcp \"port\" {Mcp.Port} isn't a valid port (1-65535).");

            CommandPrefix = (CommandPrefix ?? "").Trim();
            if (CommandPrefix.Length is 0 or > 4)
                throw new ConfigException($"{FilePath}: \"commandPrefix\" must be 1-4 characters (the mark for a server command, \"[\" by default).");

            EventStyles = EventTable.Build(Events, FilePath);

            foreach (var (name, profile) in Profiles)
            {
                profile.Name = name;
                if (profile.Host.Trim().Length == 0)
                    throw new ConfigException($"{FilePath}: profile '{name}' has no host.");

                profile.Logins = new Dictionary<string, List<LoginEntry>>(profile.Logins, StringComparer.OrdinalIgnoreCase);
                if (profile.LoginsFor(Profile.DefaultLogins).Count == 0)
                    throw new ConfigException($"{FilePath}: profile '{name}' needs a \"{Profile.DefaultLogins}\" login list.");

                // only staff commands: anything else would be said aloud in the world
                profile.OnLogin = profile.OnLogin.Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
                foreach (string command in profile.OnLogin)
                {
                    if (!command.StartsWith(CommandPrefix, StringComparison.Ordinal))
                        throw new ConfigException($"{FilePath}: profile '{name}' onLogin \"{command}\" isn't a server command (they start with \"{CommandPrefix}\").");
                    if (command.Length > Profile.MaxCommand)
                        throw new ConfigException($"{FilePath}: profile '{name}' onLogin \"{command}\" is longer than {Profile.MaxCommand} characters.");
                }

                // the login server port: this profile's own, else the ports file's, else the default
                int loginPort = profile.LoginPort ?? (HasPortsFile ? PortTable.LoginServerPort : Profile.DefaultLoginPort);
                if (loginPort is < 1 or > 65535)
                    throw new ConfigException($"{FilePath}: profile '{name}' loginPort {loginPort} isn't a valid port (1-65535).");
                profile.ResolvedLoginPort = loginPort;

                // direct connect: this profile's own map, else the shared top-level one
                Dictionary<string, string> direct = profile.Direct.Count > 0
                    ? new Dictionary<string, string>(profile.Direct, StringComparer.OrdinalIgnoreCase)
                    : Direct;
                List<(string, int)> directPorts = new();
                foreach (var (shard, value) in direct)
                    directPorts.Add((shard, ResolveDirectPort(name, shard, value)));
                profile.DirectPorts = directPorts;
            }
        }

        // a "direct" value is a port number, or (with a ports file) a key in it
        private int ResolveDirectPort(string profile, string shard, string value)
        {
            string text = value.Trim();
            if (int.TryParse(text, out int port))
            {
                if (port is < 1 or > 65535)
                    throw new ConfigException($"{FilePath}: direct \"{shard}\" in profile '{profile}': {port} isn't a valid port (1-65535).");
                return port;
            }
            if (HasPortsFile && PortTable.TryGetPort(text, out port))
                return port;
            throw new ConfigException(HasPortsFile
                ? $"{FilePath}: direct \"{shard}\" in profile '{profile}': \"{text}\" is neither a port number nor a key in {PortsPath}."
                : $"{FilePath}: direct \"{shard}\" in profile '{profile}': \"{text}\" is not a port number (there is no \"ports\" file to look up a key).");
        }
    }
}
