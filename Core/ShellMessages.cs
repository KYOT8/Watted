using System;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    /// <summary>
    /// Wiadomość "TaskbarCreated": Eksplorator uruchomił się od nowa. Watted działa jako administrator, a Windows nie przepuszcza
    /// do takich programów wiadomości od zwykłych - bez zgody na tę jedną okno nigdy by się o tym nie dowiedziało.
    /// </summary>
    internal static class ShellMessages
    {
        public static uint TaskbarCreated(IntPtr hwnd)
        {
            uint msg = RegisterWindowMessage("TaskbarCreated");
            if (msg != 0 && hwnd != IntPtr.Zero) ChangeWindowMessageFilterEx(hwnd, msg, 1 /*MSGFLT_ALLOW*/, IntPtr.Zero);
            return msg;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr info);
    }
}
