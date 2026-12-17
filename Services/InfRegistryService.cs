using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

namespace BravoHDModernCPL.Services
{
    public class ManagedInfPack
    {
        public string FolderName { get; set; }
        public string InfPath { get; set; }
        public string DriverVersion { get; set; }
        public HashSet<string> VidPids { get; set; }
        public HashSet<string> ServiceNames { get; set; }

        public ManagedInfPack()
        {
            VidPids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ServiceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public class ConnectedManagedDac
    {
        public string PnpDeviceId { get; set; }
        public string FriendlyName { get; set; }
        public string VidPid { get; set; }
        public string ServiceName { get; set; }
        public string DriverProvider { get; set; }
        public string DriverVersion { get; set; }
        public string MatchedInfPack { get; set; }
        public Guid ContainerId { get; set; }
    }

    public sealed class InfRegistryService
    {
        private static readonly Regex VidPidRegex = new Regex(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AddServiceRegex = new Regex(@"^\s*AddService\s*=\s*([^,\s;]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex DriverVerRegex = new Regex(@"^\s*DriverVer\s*=\s*(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public List<ManagedInfPack> LoadedPacks { get; private set; }
        public HashSet<string> AllManagedVidPids { get; private set; }
        public HashSet<string> AllManagedServices { get; private set; }

        public InfRegistryService(string appBaseDir)
        {
            LoadedPacks = new List<ManagedInfPack>();
            AllManagedVidPids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AllManagedServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Reload(appBaseDir);
        }

        public void Reload(string appBaseDir)
        {
            LoadedPacks.Clear();
            AllManagedVidPids.Clear();
            AllManagedServices.Clear();

            string driversRoot = Path.Combine(appBaseDir, "drivers");
            if (!Directory.Exists(driversRoot)) return;

            foreach (string infFile in Directory.GetFiles(driversRoot, "*.inf", SearchOption.AllDirectories))
            {
                try
                {
                    var pack = ParseInf(driversRoot, infFile);
                    if (pack.VidPids.Count > 0 || pack.ServiceNames.Count > 0)
                    {
                        LoadedPacks.Add(pack);
                        foreach (string vp in pack.VidPids) AllManagedVidPids.Add(vp);
                        foreach (string svc in pack.ServiceNames) AllManagedServices.Add(svc);
                    }
                }
                catch { }
            }
        }

        private static ManagedInfPack ParseInf(string driversRoot, string infPath)
        {
            string relDir = Path.GetDirectoryName(infPath) ?? driversRoot;
            string folderName = new DirectoryInfo(relDir).Name;
            var pack = new ManagedInfPack
            {
                FolderName = folderName,
                InfPath = infPath
            };

            string[] lines = File.ReadAllLines(infPath);
            foreach (string rawLine in lines)
            {
                string line = rawLine;
                int semi = line.IndexOf(';');
                if (semi >= 0) line = line.Substring(0, semi);
                if (string.IsNullOrWhiteSpace(line)) continue;

                foreach (Match m in VidPidRegex.Matches(line))
                {
                    string vp = "VID_" + m.Groups[1].Value.ToUpperInvariant() + "&PID_" + m.Groups[2].Value.ToUpperInvariant();
                    pack.VidPids.Add(vp);
                }

                Match svcMatch = AddServiceRegex.Match(line);
                if (svcMatch.Success)
                {
                    string svc = svcMatch.Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(svc) && !svc.StartsWith("%"))
                        pack.ServiceNames.Add(svc);
                }

                Match verMatch = DriverVerRegex.Match(line);
                if (verMatch.Success && string.IsNullOrEmpty(pack.DriverVersion))
                {
                    pack.DriverVersion = verMatch.Groups[1].Value.Trim();
                }
            }

            return pack;
        }

        public List<ConnectedManagedDac> DetectConnectedDacs()
        {
            var results = new List<ConnectedManagedDac>();

            try
            {
                // Query ONLY currently present MEDIA devices from WMI PnP
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT DeviceID, Name, Service, Status, Present FROM Win32_PnPEntity WHERE PNPClass='MEDIA' AND Present=True"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string devId = obj["DeviceID"] as string;
                        if (string.IsNullOrEmpty(devId)) continue;

                        string svc = (obj["Service"] as string) ?? string.Empty;
                        Match vpMatch = VidPidRegex.Match(devId);
                        string vp = vpMatch.Success
                            ? ("VID_" + vpMatch.Groups[1].Value.ToUpperInvariant() + "&PID_" + vpMatch.Groups[2].Value.ToUpperInvariant())
                            : string.Empty;

                        bool hasManagedPacks = AllManagedVidPids.Count > 0 || AllManagedServices.Count > 0;
                        bool matchedByVidPid = !string.IsNullOrEmpty(vp) && AllManagedVidPids.Contains(vp);
                        bool matchedByService = !string.IsNullOrEmpty(svc) && AllManagedServices.Contains(svc);
                        bool fallbackUsbAudio = !hasManagedPacks &&
                                                devId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) &&
                                                !string.IsNullOrEmpty(vp);

                        if (!matchedByVidPid && !matchedByService && !fallbackUsbAudio)
                            continue;

                        var matchedPack = LoadedPacks.FirstOrDefault(p =>
                            (!string.IsNullOrEmpty(vp) && p.VidPids.Contains(vp)) ||
                            (!string.IsNullOrEmpty(svc) && p.ServiceNames.Contains(svc)));

                        var dac = new ConnectedManagedDac
                        {
                            PnpDeviceId = devId,
                            FriendlyName = (obj["Name"] as string) ?? devId,
                            VidPid = vp,
                            ServiceName = svc,
                            MatchedInfPack = matchedPack != null ? matchedPack.FolderName : string.Empty
                        };

                        FillDeviceRegistryMetadata(dac);
                        results.Add(dac);
                    }
                }
            }
            catch { }

            return results;
        }

        private static void FillDeviceRegistryMetadata(ConnectedManagedDac dac)
        {
            try
            {
                using (var devKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + dac.PnpDeviceId))
                {
                    if (devKey == null) return;

                    string cid = devKey.GetValue("ContainerID") as string;
                    Guid g;
                    if (!string.IsNullOrEmpty(cid) && Guid.TryParse(cid, out g))
                        dac.ContainerId = g;

                    string driverClassSubKey = devKey.GetValue("Driver") as string;
                    if (!string.IsNullOrEmpty(driverClassSubKey))
                    {
                        using (var drvKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverClassSubKey))
                        {
                            if (drvKey != null)
                            {
                                dac.DriverProvider = drvKey.GetValue("ProviderName") as string;
                                dac.DriverVersion = drvKey.GetValue("DriverVersion") as string;
                            }
                        }
                    }
                }
            }
            catch { }
        }
    }
}
