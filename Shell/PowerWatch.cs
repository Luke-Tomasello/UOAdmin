/***************************************************************************
 *
 *   UOAdmin                 : November 13, 2026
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

/* UOAdmin\Shell\PowerWatch.cs
 * ChangeLog:
 *  11/13/2026, Adam
 *      First version. Windows tells UOAdmin when the machine goes to sleep and when it wakes
 *      (PowerRegisterSuspendResumeNotification: a callback, no window needed). A development machine
 *      that sleeps froze UOAdmin, and every shard dropped it at once; now the Interpreter logs out
 *      cleanly on sleep and back in on wake. The machine is never kept awake (Adam: the game servers
 *      stay up, a development machine doesn't need to).
 */

using System.Runtime.InteropServices;

namespace UOAdmin.Shell
{
    public static class PowerWatch
    {
        private const uint DEVICE_NOTIFY_CALLBACK = 2;
        private const uint PBT_APMSUSPEND = 0x4;            // going to sleep
        private const uint PBT_APMRESUMESUSPEND = 0x7;      // woke, by someone at the keyboard
        private const uint PBT_APMRESUMEAUTOMATIC = 0x12;   // woke (always sent)

        private delegate uint DeviceNotifyCallback(IntPtr context, uint type, IntPtr setting);

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
        {
            public IntPtr Callback;
            public IntPtr Context;
        }

        [DllImport("powrprof.dll")]
        private static extern uint PowerRegisterSuspendResumeNotification(uint flags, IntPtr recipient, out IntPtr registration);

        // kept for the life of the process: Windows calls back through them
        private static DeviceNotifyCallback? s_Callback;
        private static IntPtr s_Parameters;
        private static IntPtr s_Registration;

        private static Action? s_Suspend, s_Resume;

        /// <summary>Calls 'suspend' as the machine goes to sleep and 'resume' when it wakes (each on a Windows
        /// thread: return quickly). False if Windows wouldn't register it.</summary>
        public static bool Start(Action suspend, Action resume)
        {
            if (s_Callback != null)
                return true;
            s_Suspend = suspend;
            s_Resume = resume;
            try
            {
                s_Callback = OnPower;
                s_Parameters = Marshal.AllocHGlobal(Marshal.SizeOf<DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS>());
                Marshal.StructureToPtr(new DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS
                {
                    Callback = Marshal.GetFunctionPointerForDelegate(s_Callback),
                    Context = IntPtr.Zero,
                }, s_Parameters, false);
                return PowerRegisterSuspendResumeNotification(DEVICE_NOTIFY_CALLBACK, s_Parameters, out s_Registration) == 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                return false;
            }
        }

        private static uint OnPower(IntPtr context, uint type, IntPtr setting)
        {
            try
            {
                if (type == PBT_APMSUSPEND)
                    s_Suspend?.Invoke();
                else if (type == PBT_APMRESUMEAUTOMATIC || type == PBT_APMRESUMESUSPEND)
                    s_Resume?.Invoke();     // both can arrive for one wake: the Interpreter takes the first
            }
            catch
            {
                // never let an exception escape into Windows' power thread
            }
            return 0;
        }
    }
}
