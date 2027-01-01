using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PadTuner
{
    // Over Bluetooth the 3C+ is an ordinary game controller that also reports L4, R4, PL and PR.
    // This only listens to the input Windows already receives. It never opens or writes to the controller.
    // The report layout follows SDL's 8BitDo driver (zlib licence, Sam Lantinga and contributors).
    public static class BluetoothPad
    {
        [StructLayout(LayoutKind.Sequential)] struct Device { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
        [StructLayout(LayoutKind.Sequential)] struct Head { public uint Type, Size; public IntPtr Device, W; }
        [StructLayout(LayoutKind.Sequential)] struct Info { public uint Size, Type, Vendor, Product, Version; public ushort Page, Usage; public uint Pad1, Pad2; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(Device[] d, uint n, uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint command, byte[] data, ref uint size, uint head);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfoW(IntPtr h, uint command, ref Info info, ref uint size);

        static IntPtr device; static byte[] buffer = new byte[256];
        static Dispatcher loop;

        public static void Start()
        {
            var t = new Thread(() =>
            {
                loop = Dispatcher.CurrentDispatcher;
                using (var window = new HwndSource(new HwndSourceParameters("3C+ Tuner input") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }))
                {
                    window.AddHook(Hook);
                    // Keep listening behind a game (0x100) and hear about connecting and disconnecting (0x2000).
                    var wanted = new[] { new Device { Page = 1, Usage = 5, Flags = 0x2100, Window = window.Handle }, new Device { Page = 1, Usage = 4, Flags = 0x2100, Window = window.Handle } };
                    RegisterRawInputDevices(wanted, 2, (uint)Marshal.SizeOf(typeof(Device)));
                    Dispatcher.Run();
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        public static void Stop() { var l = loop; if (l != null) l.BeginInvokeShutdown(DispatcherPriority.Send); PadSources.Bluetooth = new PadState(); }

        static bool Ours(IntPtr h)
        {
            var i = new Info { Size = (uint)Marshal.SizeOf(typeof(Info)) }; uint size = i.Size;
            uint got = GetRawInputDeviceInfoW(h, 0x2000000b, ref i, ref size);
            return got != 0 && got != uint.MaxValue && i.Type == 2 && i.Vendor == 0x2DC8 && i.Product == 0x2067;
        }

        static IntPtr Hook(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (message == 0xFE)
            {
                if (w.ToInt64() == 1) { if (device == IntPtr.Zero && Ours(l)) device = l; }
                else if (l == device) { device = IntPtr.Zero; PadSources.Bluetooth = new PadState(); }
            }
            else if (message == 0xFF) Read(l);
            return IntPtr.Zero;   // Windows still has to clean up the message, so it is never marked as handled
        }

        static void Read(IntPtr input)
        {
            uint head = (uint)Marshal.SizeOf(typeof(Head)), size = 0;
            GetRawInputData(input, 0x10000003, null, ref size, head);
            if (size < head + 8 || size > 65536) return;
            if (size > buffer.Length) buffer = new byte[size];
            if (GetRawInputData(input, 0x10000003, buffer, ref size, head) != size || BitConverter.ToUInt32(buffer, 0) != 2) return;
            var from = IntPtr.Size == 8 ? new IntPtr(BitConverter.ToInt64(buffer, 8)) : new IntPtr(BitConverter.ToInt32(buffer, 8));
            if (from != device) { if (device != IntPtr.Zero || !Ours(from)) return; device = from; }
            int each = BitConverter.ToInt32(buffer, (int)head), count = BitConverter.ToInt32(buffer, (int)head + 4);
            if (each < 1 || count < 1 || (long)each * count > size - head - 8) return;
            // Several reports can arrive together. Handle every one, so a quick press is not lost.
            for (int i = 0; i < count; i++)
            {
                var s = BluetoothReport.Read(buffer, (int)head + 8 + i * each, each);
                if (s != null) PadSources.Bluetooth = s;
            }
        }
    }
}