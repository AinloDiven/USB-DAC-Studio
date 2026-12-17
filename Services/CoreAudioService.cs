using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace BravoHDModernCPL.Services
{
    public class AudioDeviceInfo
    {
        public string Id { get; set; }
        public string FriendlyName { get; set; }
        public string InterfaceName { get; set; }
        public Guid ContainerId { get; set; }
        public ConnectedManagedDac HardwareInfo { get; set; }

        public int CurrentSampleRate { get; set; }
        public int CurrentBits { get; set; }
        public int CurrentChannels { get; set; }
        public float VolumeScalar { get; set; }
        public float VolumeDb { get; set; }
        public bool IsMuted { get; set; }

        public List<int> SupportedRates { get; set; }
        public List<int> SupportedBits { get; set; }
        public Dictionary<string, int> AcceptedContainerBits { get; set; }

        public AudioDeviceInfo()
        {
            SupportedRates = new List<int>();
            SupportedBits = new List<int>();
            AcceptedContainerBits = new Dictionary<string, int>();
        }

        public override string ToString()
        {
            return FriendlyName ?? Id;
        }
    }

    public sealed class CoreAudioService : IDisposable
    {
        private string _cachedVolDeviceId;
        private IAudioEndpointVolume _cachedVolEndpoint;
        private IAudioMeterInformation _cachedMeterEndpoint;
        // Probe full Hi-Res PCM spectrum up to 768kHz; UI displays ONLY what the live hardware reports supported
        public static readonly int[] ProbeSampleRates = { 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000, 705600, 768000 };
        public static readonly int[] ProbeBitDepths = { 16, 24, 32 };

        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid CLSID_PolicyConfigClient = new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly Guid IID_IAudioMeterInformation = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        private static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new Guid("00000001-0000-0010-8000-00AA00389B71");
        private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00AA00389B71");

        private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
            pid = 14
        };
        private static readonly PROPERTYKEY PKEY_DeviceInterface_FriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid("026E516E-B814-414B-83CD-856D6FEF4822"),
            pid = 2
        };
        private static readonly PROPERTYKEY PKEY_Device_ContainerId = new PROPERTYKEY
        {
            fmtid = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"),
            pid = 2
        };
        private static readonly PROPERTYKEY PKEY_AudioEngine_DeviceFormat = new PROPERTYKEY
        {
            fmtid = new Guid("F19F064D-082C-4E27-BC73-6882A1BB8E4C"),
            pid = 0
        };

        /// <summary>
        /// Enumerates ONLY active render endpoints that physically belong to a connected DAC
        /// matched by the INF drivers in drivers\. Returns empty list when no managed DAC is connected.
        /// </summary>
        public List<AudioDeviceInfo> EnumerateManagedRenderDevices(List<ConnectedManagedDac> connectedDacs)
        {
            var result = new List<AudioDeviceInfo>();
            if (connectedDacs == null || connectedDacs.Count == 0)
                return result;

            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator));
                if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, 0x00000001, out collection) != 0 || collection == null)
                    return result;

                uint count;
                collection.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev;
                    if (collection.Item(i, out dev) != 0 || dev == null) continue;
                    try
                    {
                        var info = TryReadManagedEndpoint(dev, connectedDacs);
                        if (info != null) result.Add(info);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(dev);
                    }
                }
            }
            catch { }
            finally
            {
                if (collection != null) Marshal.ReleaseComObject(collection);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }

            return result;
        }

        private AudioDeviceInfo TryReadManagedEndpoint(IMMDevice dev, List<ConnectedManagedDac> connectedDacs)
        {
            string id;
            dev.GetId(out id);

            string friendlyName = id;
            string ifaceName = string.Empty;
            Guid containerId = Guid.Empty;
            ConnectedManagedDac matchedDac = null;

            IPropertyStore store;
            if (dev.OpenPropertyStore(0, out store) != 0 || store == null)
                return null;

            try
            {
                friendlyName = ReadStringProp(store, PKEY_Device_FriendlyName) ?? id;
                ifaceName = ReadStringProp(store, PKEY_DeviceInterface_FriendlyName) ?? string.Empty;
                containerId = ReadGuidProp(store, PKEY_Device_ContainerId);

                // 1. Primary exact match: USB Hardware ContainerId
                if (containerId != Guid.Empty)
                {
                    matchedDac = connectedDacs.FirstOrDefault(d => d.ContainerId != Guid.Empty && d.ContainerId == containerId);
                }
                // 2. Fallback exact match: Interface FriendlyName matches PnP Name
                if (matchedDac == null && !string.IsNullOrEmpty(ifaceName))
                {
                    matchedDac = connectedDacs.FirstOrDefault(d =>
                        string.Equals(d.FriendlyName, ifaceName, StringComparison.OrdinalIgnoreCase));
                }

                if (matchedDac == null)
                    return null;

                var info = new AudioDeviceInfo
                {
                    Id = id,
                    FriendlyName = friendlyName,
                    InterfaceName = ifaceName,
                    ContainerId = containerId,
                    HardwareInfo = matchedDac
                };

                ReadCurrentDeviceFormat(store, info);

                // Live endpoint volume
                Guid volGuid = IID_IAudioEndpointVolume;
                object volObj;
                if (dev.Activate(ref volGuid, 23, IntPtr.Zero, out volObj) == 0 && volObj is IAudioEndpointVolume)
                {
                    var vol = (IAudioEndpointVolume)volObj;
                    try
                    {
                        float scalar, db;
                        bool muted;
                        vol.GetMasterVolumeLevelScalar(out scalar);
                        vol.GetMasterVolumeLevel(out db);
                        vol.GetMute(out muted);
                        info.VolumeScalar = scalar;
                        info.VolumeDb = db;
                        info.IsMuted = muted;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(vol);
                    }
                }

                // Live hardware format capability probe
                ProbeSupportedFormats(dev, info);
                return info;
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        private void ProbeSupportedFormats(IMMDevice dev, AudioDeviceInfo info)
        {
            Guid clientGuid = IID_IAudioClient;
            object clientObj;
            if (dev.Activate(ref clientGuid, 23, IntPtr.Zero, out clientObj) != 0 || !(clientObj is IAudioClient))
                return;

            var rateSet = new HashSet<int>();
            var bitSet = new HashSet<int>();
            var client = (IAudioClient)clientObj;
            try
            {
                foreach (int validBits in ProbeBitDepths)
                {
                    int[] containerCandidates = validBits == 24 ? new[] { 24, 32 } : new[] { validBits };
                    foreach (int rate in ProbeSampleRates)
                    {
                        foreach (int containerBits in containerCandidates)
                        {
                            if (IsExclusivePcmSupported(client, rate, containerBits, validBits))
                            {
                                rateSet.Add(rate);
                                bitSet.Add(validBits);
                                info.AcceptedContainerBits[rate + "_" + validBits] = containerBits;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                Marshal.ReleaseComObject(client);
            }

            info.SupportedRates = rateSet.OrderBy(r => r).ToList();
            info.SupportedBits = bitSet.OrderBy(b => b).ToList();
        }

        private static bool IsExclusivePcmSupported(IAudioClient client, int sampleRate, int containerBits, int validBits)
        {
            var fmt = BuildWaveFormatExtensible(sampleRate, containerBits, validBits, 2, KSDATAFORMAT_SUBTYPE_PCM);
            IntPtr pFmt = Marshal.AllocCoTaskMem(Marshal.SizeOf(fmt));
            IntPtr closest = IntPtr.Zero;
            try
            {
                Marshal.StructureToPtr(fmt, pFmt, false);
                int hr = client.IsFormatSupported(1, pFmt, out closest);
                return hr == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (closest != IntPtr.Zero) Marshal.FreeCoTaskMem(closest);
                Marshal.FreeCoTaskMem(pFmt);
            }
        }

        public bool SetDeviceFormat(string deviceId, int sampleRate, int validBits, int preferredContainerBits, out string error)
        {
            error = null;
            IPolicyConfig policy = null;
            IntPtr pEp = IntPtr.Zero;
            IntPtr pMix = IntPtr.Zero;
            try
            {
                policy = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_PolicyConfigClient));
                int containerBits = preferredContainerBits > 0 ? preferredContainerBits : validBits;

                var epFmt = BuildWaveFormatExtensible(sampleRate, containerBits, validBits, 2, KSDATAFORMAT_SUBTYPE_PCM);
                var mixFmt = BuildWaveFormatExtensible(sampleRate, 32, 32, 2, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);

                pEp = Marshal.AllocCoTaskMem(Marshal.SizeOf(epFmt));
                pMix = Marshal.AllocCoTaskMem(Marshal.SizeOf(mixFmt));
                Marshal.StructureToPtr(epFmt, pEp, false);
                Marshal.StructureToPtr(mixFmt, pMix, false);

                int hr = policy.SetDeviceFormat(deviceId, pEp, pMix);
                if (hr != 0)
                {
                    error = string.Format("格式切换失败 (0x{0:X8})，设备可能正处于独占播放状态。", hr);
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (pEp != IntPtr.Zero) Marshal.FreeCoTaskMem(pEp);
                if (pMix != IntPtr.Zero) Marshal.FreeCoTaskMem(pMix);
                if (policy != null) Marshal.ReleaseComObject(policy);
            }
        }

        public bool SetVolume(string deviceId, float scalar)
        {
            scalar = Math.Max(0f, Math.Min(1f, scalar));
            return WithEndpointVolume(deviceId, vol =>
            {
                Guid ctx = Guid.Empty;
                vol.SetMasterVolumeLevelScalar(scalar, ref ctx);
            });
        }

        public bool SetMute(string deviceId, bool mute)
        {
            return WithEndpointVolume(deviceId, vol =>
            {
                Guid ctx = Guid.Empty;
                vol.SetMute(mute, ref ctx);
            });
        }

        public bool GetVolume(string deviceId, out float scalar, out float db, out bool muted)
        {
            scalar = 0; db = 0; muted = false;
            float s = 0, d = 0; bool m = false;
            bool ok = WithEndpointVolume(deviceId, vol =>
            {
                vol.GetMasterVolumeLevelScalar(out s);
                vol.GetMasterVolumeLevel(out d);
                vol.GetMute(out m);
            });
            scalar = s; db = d; muted = m;
            return ok;
        }

        public void InvalidateVolumeCache()
        {
            _cachedVolDeviceId = null;
            if (_cachedVolEndpoint != null)
            {
                try { Marshal.ReleaseComObject(_cachedVolEndpoint); } catch { }
                _cachedVolEndpoint = null;
            }
            if (_cachedMeterEndpoint != null)
            {
                try { Marshal.ReleaseComObject(_cachedMeterEndpoint); } catch { }
                _cachedMeterEndpoint = null;
            }
        }

        public bool IsEndpointPlayingAudio(string deviceId)
        {
            if (!EnsureEndpointCache(deviceId) || _cachedMeterEndpoint == null)
                return false;
            try
            {
                float peak;
                if (_cachedMeterEndpoint.GetPeakValue(out peak) == 0)
                    return peak > 0.0001f;
            }
            catch
            {
                InvalidateVolumeCache();
            }
            return false;
        }

        public void Dispose()
        {
            InvalidateVolumeCache();
        }

        private bool EnsureEndpointCache(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;
            if (_cachedVolEndpoint != null && string.Equals(_cachedVolDeviceId, deviceId, StringComparison.Ordinal))
                return true;

            InvalidateVolumeCache();
            IMMDeviceEnumerator enumerator = null;
            IMMDevice dev = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator));
                if (enumerator.GetDevice(deviceId, out dev) != 0 || dev == null) return false;

                Guid volGuid = IID_IAudioEndpointVolume;
                object volObj;
                if (dev.Activate(ref volGuid, 23, IntPtr.Zero, out volObj) == 0 && volObj is IAudioEndpointVolume)
                    _cachedVolEndpoint = (IAudioEndpointVolume)volObj;

                Guid meterGuid = IID_IAudioMeterInformation;
                object meterObj;
                if (dev.Activate(ref meterGuid, 23, IntPtr.Zero, out meterObj) == 0 && meterObj is IAudioMeterInformation)
                    _cachedMeterEndpoint = (IAudioMeterInformation)meterObj;

                if (_cachedVolEndpoint == null && _cachedMeterEndpoint == null)
                    return false;

                _cachedVolDeviceId = deviceId;
                return true;
            }
            catch
            {
                InvalidateVolumeCache();
                return false;
            }
            finally
            {
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        private bool WithEndpointVolume(string deviceId, Action<IAudioEndpointVolume> action)
        {
            if (!EnsureEndpointCache(deviceId) || _cachedVolEndpoint == null) return false;
            try
            {
                action(_cachedVolEndpoint);
                return true;
            }
            catch
            {
                InvalidateVolumeCache();
                return false;
            }
        }

        private static WAVEFORMATEXTENSIBLE BuildWaveFormatExtensible(int sampleRate, int containerBits, int validBits, int channels, Guid subFormat)
        {
            ushort cb = (ushort)containerBits;
            ushort blockAlign = (ushort)(channels * (cb / 8));
            uint avgBytes = (uint)(sampleRate * blockAlign);

            return new WAVEFORMATEXTENSIBLE
            {
                wFormatTag = 0xFFFE,
                nChannels = (ushort)channels,
                nSamplesPerSec = (uint)sampleRate,
                nAvgBytesPerSec = avgBytes,
                nBlockAlign = blockAlign,
                wBitsPerSample = cb,
                cbSize = 22,
                wValidBitsPerSample = (ushort)validBits,
                dwChannelMask = 3,
                SubFormat = subFormat
            };
        }

        private static string ReadStringProp(IPropertyStore store, PROPERTYKEY key)
        {
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                if (store.GetValue(ref key, out pv) == 0 && pv.vt == 31 && pv.p != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pv.p);
            }
            catch { }
            finally { PropVariantClear(ref pv); }
            return null;
        }

        private static Guid ReadGuidProp(IPropertyStore store, PROPERTYKEY key)
        {
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                if (store.GetValue(ref key, out pv) == 0)
                {
                    if (pv.vt == 72 /* VT_CLSID */ && pv.p != IntPtr.Zero)
                    {
                        byte[] bytes = new byte[16];
                        Marshal.Copy(pv.p, bytes, 0, 16);
                        return new Guid(bytes);
                    }
                    if (pv.vt == 31 && pv.p != IntPtr.Zero)
                    {
                        Guid g;
                        if (Guid.TryParse(Marshal.PtrToStringUni(pv.p), out g)) return g;
                    }
                }
            }
            catch { }
            finally { PropVariantClear(ref pv); }
            return Guid.Empty;
        }

        private static void ReadCurrentDeviceFormat(IPropertyStore store, AudioDeviceInfo info)
        {
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                var key = PKEY_AudioEngine_DeviceFormat;
                if (store.GetValue(ref key, out pv) == 0 && pv.vt == 65 && pv.blobSize >= 18 && pv.blobData != IntPtr.Zero)
                {
                    ushort channels = (ushort)Marshal.ReadInt16(pv.blobData, 2);
                    int sampleRate = Marshal.ReadInt32(pv.blobData, 4);
                    ushort bits = (ushort)Marshal.ReadInt16(pv.blobData, 14);
                    ushort formatTag = (ushort)Marshal.ReadInt16(pv.blobData, 0);
                    if (formatTag == 0xFFFE && pv.blobSize >= 20)
                    {
                        ushort validBits = (ushort)Marshal.ReadInt16(pv.blobData, 18);
                        if (validBits > 0) bits = validBits;
                    }
                    info.CurrentChannels = channels;
                    info.CurrentSampleRate = sampleRate;
                    info.CurrentBits = bits;
                }
            }
            catch { }
            finally { PropVariantClear(ref pv); }
        }

        #region COM Interop Definitions

        private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr p;
            [FieldOffset(8)] public uint blobSize;
            [FieldOffset(16)] public IntPtr blobData;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEXTENSIBLE
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
            public ushort wValidBitsPerSample;
            public uint dwChannelMask;
            public Guid SubFormat;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
            int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice ppEndpoint);
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            int GetCount(out uint pcDevices);
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            int GetState(out uint pdwState);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint cProps);
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            int Commit();
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            int GetBufferSize(out uint pNumBufferFrames);
            int GetStreamLatency(out long phnsLatency);
            int GetCurrentPadding(out uint pNumPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
        }

        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
            int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
            int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
            [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr pMixFormat);
            int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out long pmftDefaultPeriod, out long pmftMinimumPeriod);
            int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref long pmftPeriod);
            int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
            int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
            int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref PROPERTYKEY key, ref PROPVARIANT pv);
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
        }

        #endregion
    }
}
