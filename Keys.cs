using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Mouse9
{
    public static class KeyNames
    {
        static readonly Dictionary<int, string> Names = new Dictionary<int, string>
        {
            [0x08] = "Backspace", [0x09] = "Tab", [0x0D] = "Enter", [0x13] = "Pause", [0x14] = "Caps Lock", [0x1B] = "Esc", [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down", [0x23] = "End", [0x24] = "Home",
            [0x25] = "Left", [0x26] = "Up", [0x27] = "Right", [0x28] = "Down", [0x2C] = "Print Screen", [0x2D] = "Insert", [0x2E] = "Delete", [0x5B] = "Win", [0x5C] = "Right Win", [0x5D] = "Menu",
            [0x6A] = "Num *", [0x6B] = "Num +", [0x6D] = "Num -", [0x6E] = "Num .", [0x6F] = "Num /", [0x90] = "Num Lock", [0x91] = "Scroll Lock",
            [0x10] = "Shift", [0x11] = "Ctrl", [0x12] = "Alt", [0xA0] = "Shift", [0xA1] = "Right Shift", [0xA2] = "Ctrl", [0xA3] = "Right Ctrl", [0xA4] = "Alt", [0xA5] = "Alt Gr",
            [0xA6] = "Browser back", [0xA7] = "Browser forward", [0xA8] = "Browser refresh", [0xAA] = "Browser search", [0xAC] = "Browser home", [0xAD] = "Mute", [0xAE] = "Volume down", [0xAF] = "Volume up",
            [0xB0] = "Next track", [0xB1] = "Previous track", [0xB2] = "Stop media", [0xB3] = "Play / pause", [0xB4] = "Mail", [0xB7] = "Calculator"
        };
        public static string Of(int vk)
        {
            if (Names.TryGetValue(vk, out var n)) return n;
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            uint c = Native.MapVirtualKey((uint)vk, 2) & 0xFFFF;
            return c > 32 ? char.ToUpper((char)c).ToString() : "Key " + vk;
        }
        public static string Chord(IEnumerable<int> keys) => string.Join(" + ", keys.Select(Of));

        public static readonly (string group, string name, int[] keys)[] Presets =
        {
            ("Media", "Play / pause", new[] { 0xB3 }), ("Media", "Next track", new[] { 0xB0 }), ("Media", "Previous track", new[] { 0xB1 }), ("Media", "Volume up", new[] { 0xAF }), ("Media", "Volume down", new[] { 0xAE }), ("Media", "Mute", new[] { 0xAD }),
            ("Editing", "Copy", new[] { 0xA2, 0x43 }), ("Editing", "Cut", new[] { 0xA2, 0x58 }), ("Editing", "Paste", new[] { 0xA2, 0x56 }), ("Editing", "Undo", new[] { 0xA2, 0x5A }), ("Editing", "Redo", new[] { 0xA2, 0x59 }), ("Editing", "Select all", new[] { 0xA2, 0x41 }), ("Editing", "Save", new[] { 0xA2, 0x53 }), ("Editing", "Find", new[] { 0xA2, 0x46 }),
            ("Windows", "Close window", new[] { 0xA4, 0x73 }), ("Windows", "Show desktop", new[] { 0x5B, 0x44 }), ("Windows", "Task view", new[] { 0x5B, 0x09 }), ("Windows", "Screenshot area", new[] { 0x5B, 0xA0, 0x53 }), ("Windows", "Next desktop", new[] { 0x5B, 0xA2, 0x27 }), ("Windows", "Previous desktop", new[] { 0x5B, 0xA2, 0x25 }), ("Windows", "File Explorer", new[] { 0x5B, 0x45 }), ("Windows", "Clipboard history", new[] { 0x5B, 0x56 }), ("Windows", "Task Manager", new[] { 0xA2, 0xA0, 0x1B }), ("Windows", "Calculator", new[] { 0xB7 }),
            ("Browser", "Back", new[] { 0xA6 }), ("Browser", "Forward", new[] { 0xA7 }), ("Browser", "Refresh", new[] { 0xA8 }), ("Browser", "New tab", new[] { 0xA2, 0x54 }), ("Browser", "Close tab", new[] { 0xA2, 0x57 }), ("Browser", "Reopen closed tab", new[] { 0xA2, 0xA0, 0x54 }), ("Browser", "Next tab", new[] { 0xA2, 0x09 }), ("Browser", "Previous tab", new[] { 0xA2, 0xA0, 0x09 })
        };
    }

    /// <summary>Captures real key presses, including Win and Alt+Tab, and keeps them from reaching Windows while recording.</summary>
    sealed class KeyRecorder : IDisposable
    {
        IntPtr hook; readonly Native.HookProc proc; readonly HashSet<int> down = new HashSet<int>();
        public event Action<int, bool> Key;   // virtual key, pressed
        public int HeldCount => down.Count;
        public KeyRecorder() { proc = On; hook = Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle(null), 0); }
        IntPtr On(int code, IntPtr w, IntPtr l)
        {
            if (code != 0) return Native.CallNextHookEx(hook, code, w, l);
            var k = Marshal.PtrToStructure<Native.KBDLL>(l); bool press = ((int)w & 1) == 0; // 0x100/0x104 down, 0x101/0x105 up
            if (k.extra == Native.Tag) return Native.CallNextHookEx(hook, code, w, l);
            if ((k.scan & 0x200) != 0) return new IntPtr(1); // the phantom Ctrl Windows adds to Alt Gr
            if (press ? down.Add(k.vk) : down.Remove(k.vk)) Key?.Invoke(k.vk, press);
            else if (!press) return Native.CallNextHookEx(hook, code, w, l); // released a key held since before recording
            return new IntPtr(1);
        }
        public void Dispose() { if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
    }
}
