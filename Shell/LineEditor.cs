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

/* UOAdmin\Shell\LineEditor.cs
 * ChangeLog:
 *  11/10/2026, Adam
 *      First version (step 5). Reads the command line key by key, so a shard message can arrive while
 *      you type: WriteAbove erases the prompt and what you've typed, prints the message, then draws
 *      them again below it. Keys: letters, Backspace, Esc (clear the line), Up/Down (earlier lines),
 *      Enter. Piped input (tests) is read as plain lines.
 *      WriteAbove takes a color (the focused shards' lines are yellow).
 *  11/11/2026, Adam
 *      Bridge (B2): a line from the Claude bridge (Inject) is taken at the prompt as if typed, but only when
 *      nothing is half-typed; it's shown in magenta as "(claude) L:All> ...". The keyboard is polled
 *      (KeyAvailable) so a waiting bridge line is seen without a key press.
 *      Line editing (Adam): a cursor within the line. Left/Right (Ctrl: by word), Home/End, Backspace and
 *      Delete at the cursor, typing inserts; a line recalled with Up/Down can be edited. Every change redraws
 *      the line from the row the prompt starts on (kept right when the screen scrolls), so a line that wraps
 *      over several rows edits correctly, and shard messages still print above it with the cursor kept.
 *  11/13/2026, Adam
 *      Post: UOAdmin's own work for the console thread (logging back in after the machine wakes), taken at
 *      the prompt like a bridge line, when nothing is half-typed; ReadLine returns with LastAction set.
 *  11/20/2026, Adam (agent bridge)
 *      Use agent naming in the console and retain the existing bridge protocol.
 *  11/26/2026, Adam (MCP prompt)
 *      Refresh the active prompt without changing the current input or cursor position.
 */

using System.Text;

namespace UOAdmin.Shell
{
    public sealed class LineEditor
    {
        private readonly object m_Lock;
        private readonly StringBuilder m_Buffer = new();
        private readonly List<string> m_History = new();
        private string m_Prompt = "";
        private bool m_Active;

        // 'outputLock' is the console's output lock: everything that writes takes it
        public LineEditor(object outputLock)
        {
            m_Lock = outputLock;
        }

        // lines from the Claude bridge, waiting for the prompt
        private readonly System.Collections.Concurrent.ConcurrentQueue<InjectedLine> m_Injected = new();

        // the line just returned came from the bridge (not the keyboard)
        public bool LastFromBridge { get; private set; }

        // a bridge line: taken at the prompt when nothing is half-typed, as if typed there
        public void Inject(InjectedLine line) => m_Injected.Enqueue(line);

        // UOAdmin's own work for the console thread (logging back in after sleep): run at the prompt, like a
        // bridge line, when nothing is half-typed
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> m_Posted = new();
        public void Post(Action action) => m_Posted.Enqueue(action);

        // ReadLine returned for posted work, not a line: the caller runs it
        public Action? LastAction { get; private set; }

        // where the cursor is within the line (0 = right after the prompt)
        private int m_Cursor;

        // null at the end of input
        public string? ReadLine(Func<string> prompt)
        {
            LastFromBridge = false;
            LastAction = null;
            if (Console.IsInputRedirected)
            {
                lock (m_Lock)
                {
                    m_Prompt = prompt();
                    Console.Write(m_Prompt);
                }
                return Console.ReadLine();
            }

            lock (m_Lock)
            {
                m_Prompt = prompt();
                m_Buffer.Clear();
                m_Cursor = 0;
                m_Active = true;
                Console.Write(m_Prompt);
            }

            int recall = m_History.Count;
            while (true)
            {
                if (!Console.KeyAvailable)
                {
                    // nothing typed: a bridge line may run, but never over a half-typed one of Adam's
                    lock (m_Lock)
                    {
                        if (m_Buffer.Length == 0 && m_Posted.TryDequeue(out Action? action))
                        {
                            Erase();
                            m_Active = false;
                            LastAction = action;
                            return "";
                        }
                        if (m_Buffer.Length == 0 && TakeInjected() is InjectedLine injected)
                        {
                            injected.Taken = true;
                            Erase();
                            m_Active = false;
                            WriteLine("(agent) " + m_Prompt + injected.Text, ConsoleColor.Magenta);
                            injected.TakenEvent.Set();
                            LastFromBridge = true;
                            return injected.Text;
                        }
                    }
                    Thread.Sleep(40);
                    continue;
                }

                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                bool ctrl = (key.Modifiers & ConsoleModifiers.Control) != 0;
                lock (m_Lock)
                {
                    switch (key.Key)
                    {
                        case ConsoleKey.Enter:
                        {
                            int top = TopRow();
                            m_Cursor = m_Buffer.Length;
                            Place(top);         // past the whole line, so the next output starts below it
                            m_Active = false;
                            Console.WriteLine();
                            string line = m_Buffer.ToString();
                            if (line.Trim().Length > 0 && (m_History.Count == 0 || m_History[^1] != line))
                                m_History.Add(line);
                            return line;
                        }
                        case ConsoleKey.Backspace:
                            if (m_Cursor > 0)
                                Edit(() => { m_Buffer.Remove(m_Cursor - 1, 1); --m_Cursor; });
                            break;
                        case ConsoleKey.Delete:
                            if (m_Cursor < m_Buffer.Length)
                                Edit(() => m_Buffer.Remove(m_Cursor, 1));
                            break;
                        case ConsoleKey.LeftArrow:
                            Move(ctrl ? WordLeft() : Math.Max(0, m_Cursor - 1));
                            break;
                        case ConsoleKey.RightArrow:
                            Move(ctrl ? WordRight() : Math.Min(m_Buffer.Length, m_Cursor + 1));
                            break;
                        case ConsoleKey.Home:
                            Move(0);
                            break;
                        case ConsoleKey.End:
                            Move(m_Buffer.Length);
                            break;
                        case ConsoleKey.Escape:
                            SetLine("");
                            break;
                        case ConsoleKey.UpArrow:
                            if (recall > 0)
                                SetLine(m_History[--recall]);
                            break;
                        case ConsoleKey.DownArrow:
                            if (recall < m_History.Count)
                            {
                                ++recall;
                                SetLine(recall < m_History.Count ? m_History[recall] : "");
                            }
                            break;
                        default:
                            if (!char.IsControl(key.KeyChar))
                            {
                                char c = key.KeyChar;
                                Edit(() => { m_Buffer.Insert(m_Cursor, c); ++m_Cursor; });
                            }
                            break;
                    }
                }
            }
        }

        public string LastPrompt
        {
            get { lock (m_Lock) return m_Prompt; }
        }

        public void RefreshPrompt(string prompt)
        {
            lock (m_Lock)
            {
                if (m_Active && m_Prompt != prompt)
                    Edit(() => m_Prompt = prompt);
            }
        }

        private InjectedLine? TakeInjected()
        {
            while (m_Injected.TryDequeue(out InjectedLine? line))
            {
                if (!line.Cancelled)
                    return line;    // a cancelled one timed out waiting ("busy"): its sender has gone
            }
            return null;
        }

        // a line of output, in 'color' if given; while a line is being typed it goes above the prompt
        public void WriteAbove(string text, ConsoleColor? color = null)
        {
            lock (m_Lock)
            {
                if (m_Active)
                    Erase();
                WriteLine(text, color);
                if (m_Active)
                    Render(Console.CursorTop, 0);   // the prompt and the line again, cursor where it was
            }
        }

        private static void WriteLine(string text, ConsoleColor? color)
        {
            if (color == null || Console.IsOutputRedirected)
            {
                Console.WriteLine(text);
                return;
            }
            ConsoleColor before = Console.ForegroundColor;
            Console.ForegroundColor = color.Value;
            Console.WriteLine(text);
            Console.ForegroundColor = before;
        }

        // ---- editing (the caller holds the lock) ----

        private static int Width => Math.Max(1, Console.BufferWidth);

        // the row the prompt starts on: the console's cursor is always kept at prompt + m_Cursor
        private int TopRow() => Math.Max(0, Console.CursorTop - (m_Prompt.Length + m_Cursor) / Width);

        // change the text (and m_Cursor), then draw it again
        private void Edit(Action change)
        {
            int top = TopRow();
            int oldLength = m_Prompt.Length + m_Buffer.Length;
            change();
            Render(top, oldLength);
        }

        // the whole line becomes 'text', cursor at its end (Esc, history)
        private void SetLine(string text) => Edit(() => { m_Buffer.Clear().Append(text); m_Cursor = m_Buffer.Length; });

        // the cursor moves; the text doesn't change
        private void Move(int to)
        {
            int top = TopRow();
            m_Cursor = to;
            Place(top);
        }

        private int WordLeft()
        {
            int i = m_Cursor;
            while (i > 0 && m_Buffer[i - 1] == ' ')
                --i;
            while (i > 0 && m_Buffer[i - 1] != ' ')
                --i;
            return i;
        }

        private int WordRight()
        {
            int i = m_Cursor;
            while (i < m_Buffer.Length && m_Buffer[i] != ' ')
                ++i;
            while (i < m_Buffer.Length && m_Buffer[i] == ' ')
                ++i;
            return i;
        }

        // draw the prompt and the line from row 'top', blanking what was longer before, then put the cursor at
        // m_Cursor. Writing at the bottom of the screen scrolls it: where the write ended says by how much.
        private void Render(int top, int oldLength)
        {
            int width = Width;
            string text = m_Prompt + m_Buffer.ToString();
            int total = Math.Max(text.Length, oldLength);
            if (total % width == 0)
                ++total;            // never end exactly on a row's edge: consoles differ about where the cursor goes
            Console.SetCursorPosition(0, top);
            Console.Write(text.PadRight(total));
            int scrolled = top + total / width - Console.CursorTop;
            if (scrolled > 0)
                top -= scrolled;
            Place(top);
        }

        private void Place(int top)
        {
            int width = Width;
            int position = m_Prompt.Length + m_Cursor;
            int row = Math.Clamp(top + position / width, 0, Console.BufferHeight - 1);
            Console.SetCursorPosition(position % width, row);
        }

        // blank the prompt and the line, which may wrap over several rows, and put the cursor at their start
        private void Erase()
        {
            int top = TopRow();
            Console.SetCursorPosition(0, top);
            Console.Write(new string(' ', m_Prompt.Length + m_Buffer.Length));
            Console.SetCursorPosition(0, top);
        }
    }
}
