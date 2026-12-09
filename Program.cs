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

            AdminConfig config;
            try
            {
                config = AdminConfig.Load(args.Length > 0 ? args[0] : null);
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
            Interpreter interpreter = new(svc, config, new CredentialStore());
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
