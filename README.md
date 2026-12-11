# UOAdmin

A staff console for Ultima Online shards, compatible with any server that follows the UO packet
protocol. Useful for managing a single shard, its value increases with the number of shards you
administer. It logs a staff character into each shard, one at a time, sends staff commands exactly as
you would type them in-game (e.g. `[maintenance shutdown`), and displays System Messages tagged with
their originating shard's name, providing a single window into everything your shards are saying.

**How it works:** UOAdmin is a two-way text pipe. It sends the commands you type or configure — it
defines none of its own, so they're whatever your server understands — and it displays the standard
System Messages a shard sends your staff character: logins, saves, alerts, however your server chooses
to surface them. Because that's all it is — standard System Messages — it works with any shard UOAdmin
can log into; how you produce that text is your server's business.

The `[…` commands shown here and in the manual (`[stats`, `[AdminEvents Connection Command Exception`, …) are
examples from a RunUO-style server (Angel Island); yours may differ. The leading `[` is just the
default command prefix, configurable with `commandPrefix`.

UOAdmin is a console program: no map, no paperdoll, no target cursor. It needs no Ultima Online client
(if one is installed, it borrows its `Cliloc.enu` to show the messages servers send as numbers). The
full manual is `Docs/UOAdmin.wiki`.

## Download

A ready-to-run Windows build is on the [Releases page](https://github.com/Luke-Tomasello/UOAdmin/releases/latest):
`UOAdmin-win-x64.zip` is self-contained (no .NET install needed). Unzip it, copy `uoadmin.sample.json` to
`uoadmin.json`, fill it in, and run `UOAdmin.exe`. Or build from source (below).

## Running

```
UOAdmin [path\to\uoadmin.json]
```

Like the shards, `UOAdmin.exe` is built into this folder, next to `uoadmin.json`, so there's only
ever one to run. Without a path, UOAdmin uses the `uoadmin.json` next to it.

## The prompt

`L:All>` is *profile : focus*. `L` = local shards, `R` = remote (production). `All` = every shard;
after `select UP` the prompt is `L:Upheaval>` and `[commands`, `login` and `logout` act on
Upheaval alone; `select UP AI` makes it `L:Multi>`. The focused shards' messages are **yellow**, so
they stand out (a single focused shard's also lose the tag); other shards' messages still show,
tagged, so a countdown elsewhere isn't missed. Switching profiles goes back to All.

Colors: **green** = in game (each shard as it enters, "In game on 7 of 7", `status`); **red** =
trouble (a shard disconnected, a login that failed, a command not sent, the login server down);
**yellow** = the focused shards' messages. A `logout` you asked for stays plain.

Event tags: a server can start a System Message with a bracketed category — `[Exception] …`,
`[Connection] …`, `[Command] …` — and UOAdmin colors it (and optionally dings or hides it) from a small
table you own, the `events` section of `uoadmin.json`. By default `exception` is **red** and rings the
bell, `connection` is **yellow**, `command` is **cyan**; a tagged line is deliberate, so the mute list
never hides it. Add your own — `"events": { "foo": "magenta" }` — have your server tag a line `[foo] …`,
and it shows magenta. A tag that isn't in the table is shown as-is, so ordinary bracketed server text is
never eaten. Which categories a server sends you is its business, usually a subscription you put in
`onLogin`: on Angel Island, `[AdminEvents Connection Command Exception`. (Repeats of a merging category
like `exception` are collapsed on the server: one line, then "(repeated N more times in the last minute)".)

Muting: `mute` hides matching shard messages (the world save lines, say), so UOAdmin can sit
watching every shard and show only what matters. A pattern matches the whole message, case
ignored, `*` for anything. The list is kept in `%LOCALAPPDATA%\UOAdmin\mute.json`. Only server text
is muted, never UOAdmin's own red lines. `status` says how many messages were hidden, and each
shard's `last:` still shows its latest message, muted or not.

## Commands

| Command | Does |
|---|---|
| `local` / `remote` | switch profile |
| `select <shard...>` / `select all` | focus on one or more shards: an alias (`select UP`), the server list name, or a unique start (`select ang`); several with spaces (`select UP AI`) or commas (`select Angel Island, Siege`). `select all` goes back |
| `login [shard]` | log in to every shard in focus, in server list order, one at a time (each is in the world or has failed before the next starts); with a name, just that shard |
| `login [shard] as <account> [character]` | log in as that account instead of `uoadmin.json`'s, on the shard named or every shard in focus; no character = the account's first; quotes for spaces (`as "adam ant" "Adam Ant"`). Still one character per shard: one already in game as someone else is logged out first. `logout` then `login` goes back to `uoadmin.json`; `status` marks these shards `login as` |
| `login direct [shard]` | the same, straight to the game servers, skipping the login server (see Direct connect) |
| `logout [shard]` | disconnect from every shard in focus; with a name, just that shard |
| `ping [wait]` | is each shard in focus ready for a login? (the login server and the `direct` shards; see Ready or starting) `ping wait` asks again every 5 seconds until every one answers, up to 5 minutes |
| `status` | profile, logins, cached passwords, shards |
| `forget [account]` | delete cached passwords: all of this profile's, or one account's |
| `mute "text"` | hide shard messages that match, from now on and in later runs (`*` = anything: `mute "World save complete*"`) |
| `mute` (`mute list`) / `mute remove <n>` | the muted patterns, numbered / unmute one |
| `bell [on\|off]` | a sound when a shard disconnects (low tone) or reports an exception (high double tone); one per burst, so a shutdown of every shard is one ding |
| `agent [off\|read\|write]` (`claude` is the same) | what agents may do through the bridge (below); read at every start |
| `@agent <text>` | a line to whichever agent is connected: it shows in the transcript and, over MCP, is queued for the agent to read (`uoa_agent_poll`); nothing is sent to a shard. Keyboard only — the bridge can't forge one |
| `@claude <text>` or `@mikey <text>` / `@cody <text>` | the same note, meant for Claude / for Codex |
| `cls` | clear the screen |
| `version` | which UOAdmin this is (also in the banner) |
| `help` (`?`) | the command list |
| `quit` (`exit`) | leave UOAdmin |
| `[command` | a staff command, typed exactly as in game, said by your character on every shard you're logged in to (at most 128 characters) |

Anything else is refused, so a typo never ends up as speech in the world.

There's no screen to click on, so a command that asks for a target (`[props`, `[hide`) is cancelled
at once and each shard says `UOAdmin: target cursors aren't supported`. Most commands work without
a target through an implementor: `[self hide`, `[self get hidden`,
`[online kick where name == "Bob"`.
Editing the line: Left/Right move the cursor (Ctrl+Left/Right by word), Home/End jump to the start or
end, Backspace and Delete remove at the cursor, and typing inserts there. Up/Down bring back earlier
lines, which can then be edited; Esc clears the line.

Messages the server sends as cliloc numbers are shown as text from the client's `Cliloc.enu`. UOAdmin
looks where `cliloc` in `uoadmin.json` points, then beside `UOAdmin.exe`, then in the usual UO install
folders (`status` shows the file it found). Without it they show as `(cliloc number)`.

## Ready or starting

A shard opens its port as soon as its world is loaded, a minute or so before it's really running, and
a login in that minute is dropped just as a wrong password is. So `login` first pings each shard
with the status request every shard answers without a login (the UOGateway ping), and only a
running shard answers it. A shard that takes the connection but doesn't answer yet is starting:
`login` says so and waits for it, up to 2 minutes, before trying any account. A shard with nothing
listening fails at once, as before. `ping` shows the same thing for every shard in focus without
logging in; after restarting the shards, `ping wait`, then `login`.

## Sleep

UOAdmin doesn't keep the machine awake. When the machine goes to sleep, UOAdmin logs out of every
shard it's in and says so. When the machine wakes, UOAdmin waits up to 2 minutes for the login server
to answer (or the first direct shard, if you logged in direct), then logs back in to the same shards
with the onLogin commands. If the network doesn't come back in time, it says so: type `login` when it
does.

## Transcript

Everything UOAdmin prints, and every line typed at it, is also written to
`Logs\transcript-<date>.log` beside `UOAdmin.exe`, one timestamped line each. Passwords never
reach it (the masked prompt isn't recorded).

## The agent bridge

A running UOAdmin listens on a Windows named pipe that only your Windows login can open (nothing on
the network), so an agent can read what UOAdmin shows and, when you allow it, send lines to it:

```
UOAdmin --status                  the prompt, agent access, the sessions
UOAdmin --read [n]                the last n transcript lines (40)
UOAdmin --send [--wait n] <line>  run <line> as if typed at the prompt; prints what followed
                                  (until 2 s of quiet, or n seconds: 15)
UOAdmin --send [--wait n] --until "text" [--count n] <line>
                                  the same, but collects until n lines (1) contain the text, however
                                  long the silences (--wait is still the limit; a timeout says so)
```

For example, a harness that reports seconds after it starts, or a save on every shard:

```
UOAdmin --send --wait 60 --until "passed, " "[Nuke Run PublicBoxTests"
UOAdmin --send --wait 60 --until "World save complete" --count 8 "[save"
```

- **`agent off | read | write`**, typed by you at the keyboard, sets what agents may do: nothing,
  read the output, or send lines too. **Every start is `read`** (the banner says so), a profile
  switch drops back to `read`, and the prompt shows `*` (`L:All*>`) while agents may send.
  `claude` is a keyboard alias. Both access commands are refused through the bridge.
- An agent line runs **through the prompt**, as if typed: in order with yours, never over a
  line you're halfway through (it waits, then gives up as "busy"). It shows in **magenta** as
  `(agent) L:Upheaval> [where`; the shards' replies keep their own colors.
- The bridge never holds UOAdmin up: it waits in the background, and every exchange times out.
- An agent line never opens a password prompt (it would wait at your keyboard and hold every
  later line behind it): a login whose password isn't cached is skipped, and UOAdmin says so.
- Before sending a command, confirm the exact line and shard focus with the operator.

## The MCP server

Optional, and off unless `uoadmin.json` turns it on. UOAdmin can serve the
[Model Context Protocol](https://modelcontextprotocol.io), so an AI agent (such as Claude) drives it
through documented, typed tools instead of scraping the console. It runs inside UOAdmin on a
**localhost-only** address (`127.0.0.1`) — nothing off the machine can reach it, so there's no password
or certificate to manage — and it shares the one session the console uses: a tool call and the keyboard
act on the same shards and focus.

- Turn it on with `"mcp": { "enabled": true, "port": 8760 }` in `uoadmin.json` (`port` optional,
  default 8760). UOAdmin prints the address at startup.
- Point your agent at `http://127.0.0.1:<port>/` as a streamable-HTTP MCP server.
- Restart the client after adding the server. For Claude Code with the default port, register it with:

  ```sh
  claude mcp add --transport http uoadmin http://127.0.0.1:8760/
  ```

The tools return structured results:

- **`uoa_status`** reports the active profile, focus, and every shard session.
- **`uoa_select`** sets the shared console focus.
- **`uoa_await_up`** takes a configured `shard` name or alias, such as `TC`. The optional
  `timeoutSeconds` defaults to 10 and accepts 1 through 20. It reports whether the shard answered
  the readiness probe and how long it waited. It uses the active profile and preserves the current focus.
- **`uoa_login`** accepts an optional `shard` and `direct` flag. Omitting the shard uses the
  console focus. It uses configured cached credentials and returns per-shard login results.
  To allow login, type `agent write` at the UOAdmin keyboard (on whatever profile is active, remote included).
- **`uoa_send`** takes a raw console `line`, such as `[stats`, and returns the captured output.
  MCP offers this tool by default. Set `"allowSend": false` inside `mcp` and restart UOAdmin to hide it.
  It also requires keyboard-enabled `agent write`. UOAdmin echoes the line and exact staff
  command targets at dispatch. `waitSeconds` limits output collection, and `until` with `count`
  can wait for matching transcript lines. Other console output can appear in the same window.
  Optional `shard` (a server-list name or alias) routes one staff command to a single shard for that
  call only, resolved and verified in game at dispatch, **without changing the console focus** — so an
  agent watching every shard can act on just the one that needs it.

The next tools form a two-way channel between the operator and a connected agent, so the agent can be
told to watch for something and report or act on it. On by default; set `"allowChat": false` in `mcp`
to hide `uoa_agent_say`:

- **`uoa_agent_poll`** drains the operator lines typed to the agent (`@agent …`, keyboard only) since
  the caller's cursor, oldest first. Read-only.
- **`uoa_events_poll`** drains the shard event feed (the `[Connection] [Command] [Exception]` lines a
  server tags) since the caller's cursor, with optional `shard`, `category`, and `contains` filters.
  Read-only. This is the **pull** path; the WebSocket below is the **push** path onto the same feed.
- **`uoa_agent_say`** prints one line into the console as the agent speaking back (magenta, `@agent: …`).
  It is chat, not a command — it cannot touch a shard; use `uoa_send` for that.

### The event stream (WebSocket)

Opt-in with `"events": true` in the `mcp` object (default off). UOAdmin then serves a **localhost-only**
WebSocket at **`ws://127.0.0.1:<port>/events`** on the same port as the MCP server, so an agent is woken
the instant something happens instead of polling. It is **read-only out** — it carries events out and
accepts nothing in, so it adds no new way to touch a shard; enforcement still goes through write-gated
`uoa_send`. A page-origin request is refused, so a stray browser tab can't tap the feed. While the stream
is on, `uoa_status` reports its address as `eventsUrl`, so a connected agent discovers it without being
handed the URL.

Each text frame is one JSON object tagged by `type`:

- **`ready`** on connect — `streamId`, `profile`, and the retained sequence range. A fresh watch starts
  at the head; reconnect with `?afterSeq=N` (within the same `streamId`) to resume. A UOAdmin restart or
  profile switch mints a new `streamId`, so a stale cursor is ignored.
- **`event`** — one shard event (the same shape `uoa_events_poll` returns). The feed defaults to
  `category=Command` (GM actions); override with `?category=` (empty for all) or `?shard=` / `?contains=`.
- **`inbox`** — a lightweight nudge that an `@agent` line arrived; fetch the text with `uoa_agent_poll`.
- **`gap`** — the ring evicted past the client's cursor; the socket then closes so the client reconnects.

In Claude Code, for example, point the `Monitor` tool at the URL:
`Monitor({ ws: { url: "ws://127.0.0.1:8760/events?shard=Music%20Conservatory" } })`.

Enabling `mcp` in `uoadmin.json` serves these tools on localhost. Status, selection, and readiness
are available with the bridge in read mode.

### Watch and enforce — a worked example

The pieces above combine into a hands-off pattern: you tell the agent a rule in plain words, walk away,
and it enforces it on the live shard without you watching. For example, a new staffer is being trained
and shouldn't delete or add anything yet.

**Set up once:** enable the MCP server with the event stream (`"mcp": { "enabled": true, "events": true }`),
and give the agent an active connection — in Claude Code, that is a `Monitor` watch on the stream:
`Monitor({ ws: { url: "ws://127.0.0.1:8760/events" } })`. Then type `agent write` (or `claude write`) at
the keyboard so the agent is allowed to send — without it the agent can watch and report but not act
(the `*` in the prompt, `L:All*>`, shows write is on).

**Give the order.** At the console, type an `@agent` line that states the rule *and* the exact command to
run on a breach:

```
@agent Watch "Cheezy Bob". He is not to Delete or Add anything until trained. If he does either, jail him: [jail where PlayerMobile Name ==~ "Cheezy Bob"
```

The agent reads it (the `@agent` line nudges it over the stream; it fetches the text with
`uoa_agent_poll`) and says back what it will do (`uoa_agent_say`, shown magenta as `@agent: …`). Now walk
away.

**It enforces.** When Cheezy Bob deletes or adds something, the shard emits a `[Command]` event; the
stream wakes the agent at once; it runs your jail line with `uoa_send`, routed to *that* shard via the
`shard` argument so your `>All` focus is untouched, and confirms in the console:

```
@agent: Enforced: Cheezy Bob deleted a MusicBox on Music Conservatory, breaking your no-delete rule. Jailed for 12 hours.
```

Why this is safe to leave running: the `@agent` channel is **keyboard only** (the bridge cannot forge an
order), the stream is **read-only out** (it can wake the agent but not touch a shard), and the command
that runs is the one **you wrote** in your own order. The jail still goes through the ordinary
write-gated `uoa_send`, so revoking `agent write` stops all enforcement instantly.

## uoadmin.json

UOAdmin ships with `uoadmin.sample.json`; copy it to `uoadmin.json` and fill it in. Until the `<...>`
placeholders are replaced, UOAdmin reminds you at every start. The manual (`Docs/UOAdmin.wiki`) has the
full reference; in brief:

- `client` (optional): the client version UOAdmin reports to the game server. Default `6.0.1.10`.
- `cliloc` (optional): the path to the client's `Cliloc.enu` (see above for the search order).
- `commandPrefix` (optional): the prefix that marks a line as a server command (sent to the shards) rather than a local console command. Default `[`, the RunUO/ServUO command prefix; set it if your server's differs.
- `profiles`: one per set of shards, named as you like (any number). UOAdmin starts on `local` if there
  is one, else the first. Each has a `host`, an optional `loginPort` (default 2593), an optional
  `letter` (the prompt letter), an optional `onLogin`, an optional `direct` (for direct connect: each
  shard's server list name → its game port), and `logins`: per shard an ordered list of
  `account` + `character` (the second is the fallback). `default` covers every shard not named; a
  shard's name is its name in the server list. The login server itself is reached with the first
  account in `default`.
- `aliases` (optional): short names for `select` (`"UP": "Upheaval"`), shared by every profile.
- `mcp` (optional) configures the localhost MCP server. `enabled` defaults to false, `allowSend`
  and `allowChat` default to true, `events` (the WebSocket event stream) defaults to false, `agentName`
  (the voice prefix for `uoa_agent_say`) defaults to `agent`, and `port` defaults to 8760.
  See [The MCP server](#the-mcp-server).
- `ports` (optional): the path to a shards' `Ports.json`. With it, a profile's `loginPort` defaults to
  that file's login-server port and a `direct` value may be a key in it (e.g. `"SeasonsPort"`) instead
  of a number. Angel Island uses this; a standalone server needn't.

## Direct connect

If the login server is down, `login` says it can't reach it and goes straight to the game servers
at the profile's host, on their `Ports.json` ports. `login direct` does that on purpose. Everything
else works the same (passwords, fallback logins, `onLogin`, `select`), except that the login server
(`Administrative`) isn't among the shards. Shards you're already in stay connected when the login
server goes down; only new logins need it.
- `onLogin` (per profile, optional): staff commands said on each shard as soon as the character is
  in the world. Shipped as `[self set hidden true`, so you log in hidden. (`[self hide` would work
  too, but it puffs smoke and plays a sound even when you're already hidden.)

The file ships with `<...>` placeholders; UOAdmin reminds you until they're filled in.

## Passwords

Never in `uoadmin.json`. UOAdmin asks once per account and caches the password in
`%LOCALAPPDATA%\UOAdmin\credentials.dat`, encrypted with Windows DPAPI for your Windows login (no
other user or machine can read it). A password the login server rejects is forgotten at once. A
game server that refuses a login just disconnects, which looks the same as a shard starting or
stopping, so there the password is kept, but the account isn't tried again in that login run (so a
stale cache can't trip the server's failed-login throttle). `forget` clears a password by hand.
