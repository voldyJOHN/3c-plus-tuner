// A virtual Xbox 360 controller, made through the ViGEmBus driver.
// This talks to the virtual bus only. It never talks to the real controller.
// The message layout follows the public headers of ViGEmClient (MIT licence, Nefarius Software Solutions).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PadTuner
{
    public struct PadReport
    {
        public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY;
        public bool Equals(PadReport o) { return Buttons == o.Buttons && LT == o.LT && RT == o.RT && LX == o.LX && LY == o.LY && RX == o.RX && RY == o.RY; }
    }

    // Works out what the virtual controller should show.
    public class PadBuilder
    {
        bool lt, rt;
        readonly Dictionary<string, double> since = new Dictionary<string, double>();
        public void Reset() { lt = rt = false; since.Clear(); }
        static short Short(double v) { v = Num.Clamp(v, -1, 1); return (short)Math.Round(v < 0 ? v * 32768 : v * 32767); }

        public PadReport Build(PadState s, Profile p, double now = 0)
        {
            var r = new PadReport();
            if (!s.Connected) { Reset(); return r; }
            var l = Shape.Stick(s.LX, s.LY, p.Left); var q = Shape.Stick(s.RX, s.RY, p.Right);
            if (p.SwapSticks) { var t = l; l = q; q = t; }
            r.LX = Short(l.X); r.LY = Short(l.Y); r.RX = Short(q.X); r.RY = Short(q.Y);
            double tl = Shape.Trigger(s.LT, p.LeftTrigger), tr = Shape.Trigger(s.RT, p.RightTrigger);
            lt = lt ? tl > 0.4 : tl > 0.5; rt = rt ? tr > 0.4 : tr > 0.5;
            if (p.PadButtons.Count == 0 && p.Turbo.Count == 0)
            {
                r.Buttons = (ushort)(s.Buttons & 0xF7FF);
                r.LT = (byte)Math.Round(tl * 255); r.RT = (byte)Math.Round(tr * 255);
                return r;
            }
            double outL = 0, outR = 0;
            foreach (var n in Inputs.All)
            {
                // The extra buttons do nothing in a game until you choose something for them.
                string to; if (!p.PadButtons.TryGetValue(n, out to)) to = Inputs.Bit(n) == 0 && n != "LT" && n != "RT" ? "Off" : n;
                if (to == "Off") continue;
                double analog = n == "LT" ? tl : n == "RT" ? tr : Inputs.Down(s.Buttons, n) ? 1 : 0;
                bool down = n == "LT" ? lt : n == "RT" ? rt : analog > 0;
                if (p.Turbo.Contains(n))
                {
                    double from;
                    if (!down) since.Remove(n);
                    else
                    {
                        if (!since.TryGetValue(n, out from)) since[n] = from = now;
                        if ((now - from) * p.TurboRate % 1 >= 0.5) { analog = 0; down = false; }
                    }
                }
                if (to == "LT") outL = Math.Max(outL, analog);
                else if (to == "RT") outR = Math.Max(outR, analog);
                else if (down) r.Buttons |= Inputs.Bit(to);
            }
            r.LT = (byte)Math.Round(outL * 255); r.RT = (byte)Math.Round(outR * 255);
            return r;
        }
    }

    internal interface IGamePad : IDisposable
    {
        int FindSlot();
        bool Submit(PadReport report);
    }

    internal sealed class VirtualPad : IGamePad
    {
        const uint W = 2, RW = 3;
        static uint Code(uint fn, uint access) { return (0x2Au << 16) | (access << 14) | ((0x801u + fn) << 2); }

        [StructLayout(LayoutKind.Sequential)]
        struct Overlapped { public IntPtr Internal, InternalHigh; public uint Offset, OffsetHigh; public IntPtr Event; }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out uint len, ref Guid g, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] buf, uint len, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string n, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inb, int inl, IntPtr outb, int outl, IntPtr got, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ov, out uint got, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);

        readonly SafeFileHandle bus;
        readonly uint serial;
        readonly ManualResetEvent stop;
        readonly Thread rumbleThread;
        readonly Action<double, double> onRumble;
        bool disposed;

        static List<string> Paths()
        {
            var g = new Guid("96E42B22-F5E9-42F8-B043-ED0F932F014F"); uint n; var found = new List<string>();
            if (CM_Get_Device_Interface_List_SizeW(out n, ref g, null, 0) != 0 || n < 2) return found;
            var b = new char[n];
            if (CM_Get_Device_Interface_ListW(ref g, null, b, n, 0) != 0) return found;
            foreach (var s in new string(b).Split('\0')) if (s.Length > 0) found.Add(s);
            return found;
        }

        // Returns 0 or a Windows error code. The buffers stay alive until the driver has finished with them.
        int Call(uint code, byte[] data, bool reply, int timeoutMs, WaitHandle cancel)
        {
            int ovSize = Marshal.SizeOf(typeof(Overlapped));
            IntPtr buf = Marshal.AllocHGlobal(data.Length), ov = Marshal.AllocHGlobal(ovSize);
            using (var ev = new ManualResetEvent(false))
            {
                try
                {
                    Marshal.Copy(data, 0, buf, data.Length);
                    Marshal.StructureToPtr(new Overlapped { Event = ev.SafeWaitHandle.DangerousGetHandle() }, ov, false);
                    if (!DeviceIoControl(bus, code, buf, data.Length, reply ? buf : IntPtr.Zero, reply ? data.Length : 0, IntPtr.Zero, ov))
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e != 997) return e;
                    }
                    bool done = cancel == null ? ev.WaitOne(timeoutMs) : WaitHandle.WaitAny(new WaitHandle[] { ev, cancel }, timeoutMs) == 0;
                    if (!done) CancelIoEx(bus, ov);
                    uint got;
                    int result = GetOverlappedResult(bus, ov, out got, true) ? 0 : Marshal.GetLastWin32Error();
                    if (result == 0 && reply && got < 10) return 13;
                    if (result == 0 && reply) Marshal.Copy(buf, data, 0, data.Length);
                    return result;
                }
                finally { Marshal.FreeHGlobal(buf); Marshal.FreeHGlobal(ov); }
            }
        }

        static byte[] Msg(int size, uint second)
        {
            var b = new byte[size];
            BitConverter.GetBytes(size).CopyTo(b, 0); BitConverter.GetBytes(second).CopyTo(b, 4);
            return b;
        }

        public VirtualPad(Action<double, double> rumble, Func<bool> cancelled)
        {
            onRumble = rumble;
            var paths = Paths();
            if (paths.Count == 0) throw new InvalidOperationException("ViGEmBus missing. Install the driver, then retry Game mode.");
            bus = CreateFileW(paths[0], 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (bus.IsInvalid) { var error = new Win32Exception(); bus.Dispose(); throw error; }
            stop = new ManualResetEvent(false);
            try
            {
                int e = Call(Code(2, W), Msg(8, 1), false, 2000, null);
                if (e != 0) throw new InvalidOperationException("This version of ViGEmBus does not match.");
                for (uint n = 1; n <= 16 && serial == 0; n++)
                {
                    if (cancelled()) throw new OperationCanceledException();
                    var m = Msg(16, n);   // type 0 is a wired Xbox 360 controller
                    BitConverter.GetBytes((ushort)0x045E).CopyTo(m, 12); BitConverter.GetBytes((ushort)0x028E).CopyTo(m, 14);
                    e = Call(Code(0, W), m, false, 3000, null);
                    if (e == 0) serial = n;
                    else if (e == 995) throw new TimeoutException("Virtual controller startup timed out.");
                }
                if (cancelled()) throw new OperationCanceledException();
                if (serial == 0) throw new Win32Exception(e);
                e = Call(Code(3, W), Msg(8, serial), false, 5000, null);
                if (e != 0) throw new Win32Exception(e);
                if (cancelled()) throw new OperationCanceledException();
                rumbleThread = new Thread(RumbleLoop) { IsBackground = true };
                rumbleThread.Start();
            }
            catch
            {
                try { Unplug(); }
                finally { bus.Dispose(); stop.Dispose(); }
                throw;
            }
        }

        // Finds which XInput slot this virtual controller is in, or -1. The driver's own answer is not
        // reliable, so send two tiny stick values, well inside any dead zone, and see where they appear.
        public int FindSlot()
        {
            int found = 15;
            foreach (short mark in new short[] { 1234, 777 })
            {
                if (!Submit(new PadReport { LX = mark })) return -1;
                Thread.Sleep(20);
                for (int i = 0; i < 4; i++)
                {
                    var s = XInput.Read(i);
                    if (!s.Connected || Math.Abs(s.LX - Num.Axis(mark)) > 1e-6) found &= ~(1 << i);
                }
            }
            if (!Submit(new PadReport())) return -1;
            for (int i = 0; i < 4; i++) if (found == 1 << i) return i;
            return -1;
        }

        public bool Submit(PadReport r)
        {
            var m = Msg(20, serial);
            BitConverter.GetBytes(r.Buttons).CopyTo(m, 8); m[10] = r.LT; m[11] = r.RT;
            BitConverter.GetBytes(r.LX).CopyTo(m, 12); BitConverter.GetBytes(r.LY).CopyTo(m, 14);
            BitConverter.GetBytes(r.RX).CopyTo(m, 16); BitConverter.GetBytes(r.RY).CopyTo(m, 18);
            return Call(Code(0x201, W), m, false, 500, null) == 0;
        }

        // Waits for games to ask for vibration.
        void RumbleLoop()
        {
            while (!stop.WaitOne(0))
            {
                var m = Msg(12, serial);
                int e = Call(Code(0x200, RW), m, true, Timeout.Infinite, stop);
                if (stop.WaitOne(0)) return;
                if (e == 0) onRumble(m[8] / 255.0, m[9] / 255.0);
                else if (stop.WaitOne(100)) return;
            }
        }

        void Unplug() { if (serial != 0) Call(Code(1, W), Msg(8, serial), false, 2000, null); }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true; stop.Set();
            // Neutralize before waiting on a pending vibration notification.
            try { Submit(new PadReport()); Unplug(); rumbleThread.Join(); }
            finally { bus.Dispose(); stop.Dispose(); }
        }
    }
}
