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

/* UOAdmin\Shell\Transcript.cs
 * ChangeLog:
 *  11/11/2026, Adam
 *      First version (bridge step B1). Everything UOAdmin prints, and every line given to it, also goes to
 *      Logs\transcript-<date>.log beside UOAdmin.exe, one timestamped line each, so what happened can be read
 *      later (by Adam, or by Claude through the bridge). Installed as the console's output: whole lines
 *      (WriteLine) are recorded; pieces (Write: the prompt, typed characters, redraws, the password prompt's
 *      stars) are not, so a password never reaches the file. Lines typed at the prompt are recorded by
 *      Interpreter with the prompt in front. A file that can't be written is simply not written: the
 *      transcript never stops UOAdmin.
 *      B2: the last 1000 lines are kept in memory (Recent, the bridge's read) and each new line is announced
 *      (LineRecorded, how the bridge collects the answer to a line it sent).
 *  11/26/2026, Adam (raw MCP send)
 *      Share console reply capture between the bridge and the MCP raw send tool.
 */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace UOAdmin.Shell
{
    public sealed class Transcript : TextWriter
    {
        private readonly TextWriter m_Console;
        private readonly object m_FileLock = new();
        private StreamWriter? m_File;
        private string m_FileDate = "";
        private bool m_Broken;

        public static Transcript? Current { get; private set; }

        // each line as it's recorded, timestamped (the bridge collects a sent line's answer this way)
        public static event Action<string>? LineRecorded;

        // the last lines, for the bridge's read (kept even if the file can't be written)
        private const int RecentMax = 1000;
        private readonly Queue<string> m_Recent = new();

        public static IReadOnlyList<string> Recent(int count)
        {
            Transcript? t = Current;
            if (t == null)
                return Array.Empty<string>();
            lock (t.m_FileLock)
                return t.m_Recent.Skip(Math.Max(0, t.m_Recent.Count - count)).ToList();
        }

        public static string Folder => Path.Combine(AppContext.BaseDirectory, "Logs");

        private Transcript(TextWriter console)
        {
            m_Console = console;
        }

        // the console's output goes through the transcript from here on
        public static void Install()
        {
            if (Current != null)
                return;
            Current = new Transcript(Console.Out);
            Console.SetOut(Current);
        }

        // a line given to UOAdmin (typed, or later from the bridge), as it appeared: "L:All> [where"
        public static void Input(string line) => Current?.Record(line);

        public override Encoding Encoding => m_Console.Encoding;

        public override void Write(char value) => m_Console.Write(value);
        public override void Write(string? value) => m_Console.Write(value);
        public override void Write(char[] buffer, int index, int count) => m_Console.Write(buffer, index, count);

        public override void WriteLine()
        {
            m_Console.WriteLine();
        }

        public override void WriteLine(string? value)
        {
            m_Console.WriteLine(value);
            if (!string.IsNullOrEmpty(value))
                Record(value);
        }

        public override void Flush() => m_Console.Flush();

        private void Record(string line)
        {
            DateTime now = DateTime.Now;
            List<string> stamped = line.Split('\n').Select(part => $"{now:HH:mm:ss} {part.TrimEnd('\r')}").ToList();

            lock (m_FileLock)
            {
                foreach (string s in stamped)
                {
                    m_Recent.Enqueue(s);
                    if (m_Recent.Count > RecentMax)
                        m_Recent.Dequeue();
                }

                if (!m_Broken)
                {
                    try
                    {
                        string date = now.ToString("yyyy-MM-dd");
                        if (m_File == null || date != m_FileDate)
                        {
                            m_File?.Dispose();
                            Directory.CreateDirectory(Folder);
                            m_File = new StreamWriter(Path.Combine(Folder, $"transcript-{date}.log"), append: true, Encoding.UTF8)
                            {
                                AutoFlush = true    // readable at once, by Adam or the bridge
                            };
                            m_FileDate = date;
                        }
                        foreach (string s in stamped)
                            m_File.WriteLine(s);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        m_Broken = true;    // say it once, on the console only, and carry on without a file
                        m_Console.WriteLine($"Transcript stopped: {ex.Message}");
                    }
                }
            }

            Action<string>? handler = LineRecorded;
            if (handler != null)
                foreach (string s in stamped)
                    handler(s);
        }
    }

    internal sealed class ConsoleReplyCapture : IDisposable
    {
        private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);
        private readonly Func<bool> m_Started;
        private readonly string? m_Until;
        private readonly ConcurrentQueue<string> m_Lines = new();
        private long m_LastLine;
        private int m_Matches;

        public ConsoleReplyCapture(Func<bool> started, string? until)
        {
            m_Started = started;
            m_Until = until;
            Transcript.LineRecorded += OnLine;
        }

        private void OnLine(string line)
        {
            if (!m_Started())
                return;
            m_Lines.Enqueue(line);
            Interlocked.Exchange(ref m_LastLine, Stopwatch.GetTimestamp());
            bool echo = line.Length > 9 && (line.AsSpan(9).StartsWith("(agent) ") || line.AsSpan(9).StartsWith("(mcp) uoa_send "));
            if (m_Until != null && !echo && line.Contains(m_Until, StringComparison.OrdinalIgnoreCase))
                Interlocked.Increment(ref m_Matches);
        }

        public async Task<(string[] Lines, int Matches)> ReadAsync(TimeSpan wait, int count, CancellationToken cancellationToken = default)
        {
            long start = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref m_LastLine, start);
            while (Stopwatch.GetElapsedTime(start) < wait && (m_Until == null
                ? Stopwatch.GetElapsedTime(Interlocked.Read(ref m_LastLine)) < Quiet
                : Volatile.Read(ref m_Matches) < count))
            {
                await Task.Delay(200, cancellationToken);
            }

            int matches = Volatile.Read(ref m_Matches);
            return (m_Lines.ToArray(), matches);
        }

        public void Dispose() => Transcript.LineRecorded -= OnLine;
    }

}
