using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Watted.Core
{
    /// <summary>
    /// Pliki upuszczone na okno Watted. Zwykłe przeciąganie (OLE) Windows zatrzymuje między Eksploratorem a programem
    /// z uprawnieniami administratora; starsza wiadomość WM_DROPFILES przechodzi, gdy okno samo na nią pozwoli.
    /// </summary>
    public static class Drops
    {
        public const int Message = 0x0233;

        public static void Accept(IntPtr hwnd)
        {
            RevokeDragDrop(hwnd);       // WPF rejestruje OLE dla każdego okna, a ono ma pierwszeństwo
            foreach (uint m in new uint[] { Message, 0x004A /*COPYDATA*/, 0x0049 /*COPYGLOBALDATA*/ }) ChangeWindowMessageFilterEx(hwnd, m, 1 /*MSGFLT_ALLOW*/, IntPtr.Zero);
            DragAcceptFiles(hwnd, true);
        }

        public static List<string> Read(IntPtr drop)
        {
            var list = new List<string>();
            uint n = DragQueryFile(drop, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < n && i < 500; i++)
            {
                var b = new StringBuilder((int)DragQueryFile(drop, i, null, 0) + 1);
                if (DragQueryFile(drop, i, b, (uint)b.Capacity) > 0) list.Add(b.ToString());
            }
            DragFinish(drop);
            return list;
        }

        [DllImport("ole32.dll")] private static extern int RevokeDragDrop(IntPtr hwnd);
        [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? file, uint size);
        [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr drop);
        [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr info);
    }
}
