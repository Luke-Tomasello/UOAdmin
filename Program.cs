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

/* UOAdmin\Program.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version (step 1): load uoadmin.json and Ports.json, then run the console.
 *      Usage: UOAdmin [path\to\uoadmin.json]
 *      Without a path, uoadmin.json is the one next to UOAdmin.exe. Like the shards, the exe is built
 *      into the project folder, so there's only ever one to run.
 *  11/11/2026, Adam
 *      The transcript is installed before the console starts (Shell\Transcript.cs).
 *      UOAdmin --send [--wait n] <line> | --read [n] | --status: talk to the UOAdmin that's running, through
 *      the Claude bridge (Shell\Bridge.cs), print the answer, exit.
 *  11/26/2026, Adam (command core + MCP)
 *      The UoaCommandService (Core\UoaCommandService.cs) is created here and handed to the console, so the one
 *      shared instance also backs the optional in-process MCP server (Mcp\McpHost.cs), started here before the
 *      console when uoadmin.json turns it on and stopped when the console exits. Off by default, so UOAdmin
 *      runs exactly as before unless asked for the server.
 *      Share the console command queue with the MCP login tool.
 *  12/08/2026, Luke (generic / public release)
 *      Hand uoadmin.json's "cliloc" path to Cliloc before the console starts, so the client's Cliloc.enu
 *      is found by configuration and not only the Angel Island launcher's registry key.
 *  12/10/2026, Luke (demo mode)
 *      -DemoMode: a display-only switch (handed to the Interpreter) that scrubs account/character names from
 *      status for a live demo. Switches (leading '-') are skipped when picking the optional config-path
 *      argument, so "-DemoMode" and "path -DemoMode" both work. Set from the local launch profile, never shipped.
 */

using UOAdmin.Config;
using UOAdmin.Core;
using UOAdmin.Mcp;
using UOAdmin.Shell;

namespace UOAdmin
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            // UOAdmin --send/--read/--status: a client of the UOAdmin that's running (the Claude bridge)
            if (BridgeClient.IsClientCommand(args))
                return BridgeClient.Run(args);

            // -DemoMode: a display-only switch (scrubs account names from status). Switches start with '-';
            // the first non-switch argument, if any, is the config path.
            bool demoMode = false;
            string? configPath = null;
            foreach (string arg in args)
            {
                if (arg.StartsWith('-'))
                {
                    if (arg.Equals("-DemoMode", StringComparison.OrdinalIgnoreCase))
                        demoMode = true;
                }
                else if (configPath == null)
                {
                    configPath = arg;
                }
            }

            AdminConfig config;
            try
            {
                config = AdminConfig.Load(configPath);
            }
            catch (ConfigException ex)
            {
                // fail fast: nothing works without a good config
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            Cliloc.Configure(config.Cliloc);    // where to find the client's Cliloc.enu (else the usual places)

            Transcript.Install();   // Logs\transcript-<date>.log: what was printed, and what was typed

            // one command core, shared by the console and the optional in-process MCP server
            UoaCommandService svc = new(config);
            Interpreter interpreter = new(svc, config, new CredentialStore(), demoMode);
            McpHost? mcp = McpHost.StartIfEnabled(config, svc, interpreter);
            if (mcp != null)
                Console.WriteLine($"MCP server: http://127.0.0.1:{mcp.Port} (localhost only).");
            try
            {
                return interpreter.Run();
            }
            finally
            {
                mcp?.Stop();
            }
        }
    }
}
