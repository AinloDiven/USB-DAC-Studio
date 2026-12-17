using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace BravoHDModernCPL.Services
{
    public enum BravoAsioState
    {
        Unload = 0,
        Loaded = 1,
        Initialized = 2,
        Prepared = 3,
        Running = 4
    }

    public class InstalledAsioDriver
    {
        public string Name { get; set; }
        public string Clsid { get; set; }
        public string DllPath { get; set; }
        public bool Exists { get; set; }
        public bool SupportsBravoSharedMemory { get; set; }
    }

    public class BravoAsioSnapshot
    {
        public bool IsAsioDriverRegistered { get; set; }
        public bool LiveSharedMemoryOpen { get; set; }
        public BravoAsioState State { get; set; }
        public string DeviceName { get; set; }
        public int? PreferredBufferMs { get; set; }
        public int? PreferredBits { get; set; }
        public int ActiveBufferSamples { get; set; }
        public int ActiveSampleRate { get; set; }
        public int ActiveBits { get; set; }
        public uint SupportedBufferMask { get; set; }
        public uint SupportedBitsMask { get; set; }
        public bool IsDsdMode { get; set; }
        public string FormatBadge { get; set; }

        public BravoAsioSnapshot()
        {
            DeviceName = string.Empty;
            FormatBadge = string.Empty;
        }

        public double ActiveLatencyMs
        {
            get
            {
                return (ActiveSampleRate > 0 && ActiveBufferSamples > 0)
                    ? (ActiveBufferSamples * 1000.0 / ActiveSampleRate)
                    : 0.0;
            }
        }

        public string StateDisplayName
        {
            get
            {
                switch (State)
                {
                    case BravoAsioState.Loaded: return "LOADED";
                    case BravoAsioState.Initialized: return "INITIALIZED";
                    case BravoAsioState.Prepared: return "PREPARED";
                    case BravoAsioState.Running: return "RUNNING";
                    default: return "UNLOAD";
                }
            }
        }
    }

    /// <summary>
    /// Reads real live ASIO state from installed ASIO drivers and Savitech BRAVO-HD shared memory.
    /// Never fabricates fake shared memory or fake telemetry when no driver/device is active.
    /// </summary>
    public sealed class BravoAsioService
    {
        private const string SharedMemName = "BRAVO-HD_20130107";
        private const uint MagicValue = 0x20130107;
        private const string AsioRegSubKey = @"Software\ASIO\BRAVO-HD";

        private static readonly int[] BufferTableMs = { 3, 5, 7, 10, 15, 20, 30, 50, 100 };

        private const uint FILE_MAP_ALL_ACCESS = 0x000F001F;
        private const uint FILE_MAP_READ = 0x0004;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr OpenFileMappingA(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(
            IntPtr hFileMappingObject, uint dwDesiredAccess,
            uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private bool _cachedAsioRegistered;
        private int? _cachedRegPrefBufferMs;
        private int? _cachedRegPrefBits;

        public BravoAsioService()
        {
            RefreshRegistrationCache();
        }

        /// <summary>
        /// Reads ASIO registration and saved registry preferences once on startup/refresh,
        /// so periodic polling performs zero disk I/O and zero registry queries.
        /// </summary>
        public void RefreshRegistrationCache()
        {
            _cachedAsioRegistered = false;
            var drivers = EnumerateRegisteredAsioDrivers();
            foreach (var d in drivers)
            {
                if (d.SupportsBravoSharedMemory && d.Exists)
                {
                    _cachedAsioRegistered = true;
                    break;
                }
            }

            _cachedRegPrefBufferMs = null;
            _cachedRegPrefBits = null;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AsioRegSubKey))
                {
                    if (key != null)
                    {
                        object bVal = key.GetValue("BufferSize");
                        if (bVal is int && (int)bVal > 0) _cachedRegPrefBufferMs = SnapToBufferMs((int)bVal);
                        object bitsVal = key.GetValue("BitsPerSample");
                        if (bitsVal is int && ((int)bitsVal == 16 || (int)bitsVal == 24 || (int)bitsVal == 32))
                            _cachedRegPrefBits = (int)bitsVal;
                    }
                }
            }
            catch { }
        }

        public static List<InstalledAsioDriver> EnumerateRegisteredAsioDrivers()
        {
            var list = new List<InstalledAsioDriver>();
            try
            {
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\ASIO"))
                {
                    if (root == null) return list;
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        using (var k = root.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            string clsid = (k.GetValue("CLSID") as string) ?? string.Empty;
                            string dll = (k.GetValue("Driver") as string) ?? ResolveComInprocPath(clsid);
                            bool exists = !string.IsNullOrEmpty(dll) && File.Exists(dll);
                            bool isBravo = sub.IndexOf("BRAVO", StringComparison.OrdinalIgnoreCase) >= 0
                                           || (dll ?? "").IndexOf("BravoHD", StringComparison.OrdinalIgnoreCase) >= 0;
                            list.Add(new InstalledAsioDriver
                            {
                                Name = sub,
                                Clsid = clsid,
                                DllPath = dll ?? string.Empty,
                                Exists = exists,
                                SupportsBravoSharedMemory = isBravo
                            });
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static string ResolveComInprocPath(string clsid)
        {
            if (string.IsNullOrEmpty(clsid)) return string.Empty;
            try
            {
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Registry64).OpenSubKey(@"CLSID\" + clsid + @"\InprocServer32"))
                {
                    if (k != null) return (k.GetValue(null) as string) ?? string.Empty;
                }
            }
            catch { }
            return string.Empty;
        }

        public BravoAsioSnapshot ReadLiveSnapshot()
        {
            var snap = new BravoAsioSnapshot
            {
                IsAsioDriverRegistered = _cachedAsioRegistered,
                PreferredBufferMs = _cachedRegPrefBufferMs,
                PreferredBits = _cachedRegPrefBits
            };

            // Strictly open EXISTING shared memory in RAM (zero disk I/O, zero registry access)
            IntPtr hMap = OpenFileMappingA(FILE_MAP_READ, false, SharedMemName);
            if (hMap == IntPtr.Zero)
                return snap;

            IntPtr pView = IntPtr.Zero;
            try
            {
                pView = MapViewOfFile(hMap, FILE_MAP_READ, 0, 0, (UIntPtr)0x160);
                if (pView == IntPtr.Zero) return snap;

                uint magic = unchecked((uint)Marshal.ReadInt32(pView, 0x00));
                if (magic != MagicValue) return snap;

                snap.LiveSharedMemoryOpen = true;
                int rawState = Marshal.ReadInt32(pView, 0x04);
                snap.State = (rawState >= 0 && rawState <= 4) ? (BravoAsioState)rawState : BravoAsioState.Unload;

                int prefBufTenths = Marshal.ReadInt32(pView, 0x24);
                if (prefBufTenths > 0) snap.PreferredBufferMs = SnapToBufferMs(prefBufTenths);

                int prefBits = Marshal.ReadInt32(pView, 0x28);
                if (prefBits == 16 || prefBits == 24 || prefBits == 32) snap.PreferredBits = prefBits;

                snap.ActiveBufferSamples = Marshal.ReadInt32(pView, 0x2C);
                snap.ActiveSampleRate = Marshal.ReadInt32(pView, 0x30);
                snap.ActiveBits = Marshal.ReadInt32(pView, 0x34);
                snap.SupportedBufferMask = unchecked((uint)Marshal.ReadInt32(pView, 0x38));
                snap.SupportedBitsMask = unchecked((uint)Marshal.ReadInt32(pView, 0x3C));

                if (snap.State >= BravoAsioState.Initialized)
                {
                    byte[] nameBuf = new byte[128];
                    Marshal.Copy(IntPtr.Add(pView, 0x40), nameBuf, 0, nameBuf.Length);
                    int zeroIdx = Array.IndexOf(nameBuf, (byte)0);
                    snap.DeviceName = Encoding.ASCII.GetString(nameBuf, 0, zeroIdx >= 0 ? zeroIdx : nameBuf.Length).Trim();
                }

                int isDsd = Marshal.ReadInt32(pView, 0x140);
                int isDsd128 = Marshal.ReadInt32(pView, 0x144);
                int isDsd256 = Marshal.ReadInt32(pView, 0x148);
                int isDsd512 = Marshal.ReadInt32(pView, 0x14C);

                snap.IsDsdMode = (isDsd == 1);
                if (snap.State == BravoAsioState.Running)
                {
                    if (snap.IsDsdMode)
                    {
                        if (isDsd512 == 1) snap.FormatBadge = "DSD512";
                        else if (isDsd256 == 1) snap.FormatBadge = "DSD256";
                        else if (isDsd128 == 1) snap.FormatBadge = "DSD128";
                        else snap.FormatBadge = "DSD64";
                    }
                    else
                    {
                        snap.FormatBadge = "PCM";
                    }
                }
            }
            finally
            {
                if (pView != IntPtr.Zero) UnmapViewOfFile(pView);
                CloseHandle(hMap);
            }

            return snap;
        }

        public void SetPreferredBits(int bits)
        {
            if (bits != 16 && bits != 24 && bits != 32) return;
            _cachedRegPrefBits = bits;
            WriteLiveSharedMemoryInt32(0x28, bits);
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(AsioRegSubKey))
                {
                    if (key != null) key.SetValue("BitsPerSample", bits, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        public void SetPreferredBufferMs(int ms)
        {
            int tenths = ms * 10;
            _cachedRegPrefBufferMs = ms;
            WriteLiveSharedMemoryInt32(0x24, tenths);
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(AsioRegSubKey))
                {
                    if (key != null) key.SetValue("BufferSize", tenths, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private static void WriteLiveSharedMemoryInt32(int offset, int value)
        {
            IntPtr hMap = OpenFileMappingA(FILE_MAP_ALL_ACCESS, false, SharedMemName);
            if (hMap == IntPtr.Zero) return;
            IntPtr pView = IntPtr.Zero;
            try
            {
                pView = MapViewOfFile(hMap, FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)0x160);
                if (pView != IntPtr.Zero && unchecked((uint)Marshal.ReadInt32(pView, 0x00)) == MagicValue)
                {
                    Marshal.WriteInt32(pView, offset, value);
                }
            }
            finally
            {
                if (pView != IntPtr.Zero) UnmapViewOfFile(pView);
                CloseHandle(hMap);
            }
        }

        private static int SnapToBufferMs(int tenthsValue)
        {
            foreach (int ms in BufferTableMs)
            {
                if (tenthsValue <= ms * 10) return ms;
            }
            return 100;
        }
    }
}
