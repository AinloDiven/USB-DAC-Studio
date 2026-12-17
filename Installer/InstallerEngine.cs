using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using BravoHDModernCPL.Services;

namespace UsbDacStudioSetup
{
    public class InstallOptions
    {
        public string InstallDir { get; set; }
        public bool CreateDesktopShortcut { get; set; }
        public bool AutoStart { get; set; }
    }

    public class InstallResult
    {
        public bool Success { get; set; }
        public bool RebootRequiredByOs { get; set; }
        public bool DriverInstalled { get; set; }
        public string ErrorMessage { get; set; }
        public string InstalledExePath { get; set; }
    }

    public static class InstallerEngine
    {
        public const string AppDisplayName = "USB DAC Studio";
        public const string AppVersion = "1.0.2";
        public const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\USBDACStudio";
        private const string PayloadResourceName = "UsbDacStudioSetup.payload.zip";

        public static bool HasBundledDrivers()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream stream = asm.GetManifestResourceStream(PayloadResourceName))
                {
                    if (stream == null) return false;
                    using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                    {
                        foreach (var entry in archive.Entries)
                        {
                            if (entry.FullName.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        public static string GetExistingInstallDir()
        {
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(UninstallRegPath))
                {
                    if (key != null)
                    {
                        string loc = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc)) return loc.TrimEnd('\\');
                    }
                }
            }
            catch { }
            string selfDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (File.Exists(Path.Combine(selfDir, "BravoHDACPLUI.exe")))
                return selfDir;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppDisplayName);
        }

        public static InstallResult RunInstall(InstallOptions opts, Action<int, string> reportProgress)
        {
            var res = new InstallResult();
            try
            {
                string dir = NormalizeAndValidateInstallDir(opts.InstallDir);
                res.InstalledExePath = Path.Combine(dir, "BravoHDACPLUI.exe");

                reportProgress(10, Loc.Get("I_StepStopApp"));
                StopRunningAppProcesses();

                reportProgress(25, Loc.Get("I_StepExtract"));
                Directory.CreateDirectory(dir);
                ExtractEmbeddedPayload(dir);

                // Copy self as Uninstall.exe for Windows Settings -> Installed Apps
                string selfPath = Process.GetCurrentProcess().MainModule.FileName;
                string uninstallExe = Path.Combine(dir, "Uninstall.exe");
                if (!string.Equals(selfPath, uninstallExe, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(selfPath, uninstallExe, true);
                }

                reportProgress(48, Loc.Get("I_StepInstallDrivers"));
                string driversDir = Path.Combine(dir, "drivers");
                if (Directory.Exists(driversDir) && Directory.GetFiles(driversDir, "*.inf", SearchOption.AllDirectories).Length > 0)
                {
                    int code = RunProcess("pnputil.exe", string.Format("/add-driver \"{0}\\*.inf\" /subdirs /install", driversDir));
                    res.DriverInstalled = true;
                    if (code == 3010) res.RebootRequiredByOs = true;
                    RunProcess("pnputil.exe", "/scan-devices");
                }

                reportProgress(78, Loc.Get("I_StepRegisterAsio"));
                RegisterAsioComponents(dir);

                reportProgress(92, Loc.Get("I_StepShortcuts"));
                CreateShortcutsAndRegistry(dir, uninstallExe, opts);

                reportProgress(100, Loc.Get("I_StepDone"));
                res.Success = true;
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.ErrorMessage = ex.Message;
            }
            return res;
        }

        public static InstallResult RunUninstall(string installDir, bool removeDrivers, Action<int, string> reportProgress)
        {
            var res = new InstallResult();
            try
            {
                reportProgress(15, Loc.Get("I_StepUninstStop"));
                StopRunningAppProcesses();

                reportProgress(35, Loc.Get("I_StepUninstAsio"));
                UnregisterAsioAndRegistry(installDir);

                if (removeDrivers)
                {
                    reportProgress(60, Loc.Get("I_StepUninstDrivers"));
                    int removed = RemoveBundledDrivers(installDir);
                    res.DriverInstalled = removed > 0;
                    RunProcess("pnputil.exe", "/scan-devices");
                }

                reportProgress(85, Loc.Get("I_StepUninstFiles"));
                RemoveShortcuts();
                ScheduleSelfCleanup(installDir);

                reportProgress(100, Loc.Get("I_StepUninstDone"));
                res.Success = true;
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.ErrorMessage = ex.Message;
            }
            return res;
        }

        public static void TriggerSystemReboot()
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = "/r /t 0",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }

        private static void StopRunningAppProcesses()
        {
            foreach (var p in Process.GetProcessesByName("BravoHDACPLUI"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }
        }

        private static void ExtractEmbeddedPayload(string targetDir)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream stream = asm.GetManifestResourceStream(PayloadResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException(Loc.Get("I_ErrMissingPayload"));

                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    string targetPrefix = Path.GetFullPath(targetDir).TrimEnd('\\') + "\\";
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName.Replace('/', '\\')));
                        if (!destPath.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        string destFolder = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrEmpty(destFolder)) Directory.CreateDirectory(destFolder);
                        entry.ExtractToFile(destPath, true);
                    }
                }
            }
        }

        private static string NormalizeAndValidateInstallDir(string rawDir)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
                throw new InvalidOperationException(Loc.Get("I_ErrEmptyDir"));

            string full = Path.GetFullPath(rawDir.Trim()).TrimEnd('\\');
            if (!IsSafeTargetDirectory(full))
                throw new InvalidOperationException(Loc.Get("I_ErrUnsafeDir"));

            return full;
        }

        private static bool IsSafeTargetDirectory(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return false;
            string norm = Path.GetFullPath(fullPath).TrimEnd('\\');
            string root = (Path.GetPathRoot(norm) ?? string.Empty).TrimEnd('\\');
            if (string.Equals(norm, root, StringComparison.OrdinalIgnoreCase)) return false;

            string winDir = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? string.Empty).TrimEnd('\\');
            if (!string.IsNullOrEmpty(winDir) &&
                (string.Equals(norm, winDir, StringComparison.OrdinalIgnoreCase) ||
                 norm.StartsWith(winDir + "\\", StringComparison.OrdinalIgnoreCase)))
                return false;

            Environment.SpecialFolder[] forbidden = {
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.CommonProgramFiles,
                Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.CommonDesktopDirectory,
                Environment.SpecialFolder.MyDocuments
            };
            foreach (var sf in forbidden)
            {
                string fp = (Environment.GetFolderPath(sf) ?? string.Empty).TrimEnd('\\');
                if (!string.IsNullOrEmpty(fp) && string.Equals(norm, fp, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            string userProfile = (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ?? string.Empty).TrimEnd('\\');
            if (!string.IsNullOrEmpty(userProfile))
            {
                string[] profileDirs = { "Desktop", "Documents", "Downloads" };
                foreach (string sub in profileDirs)
                {
                    if (string.Equals(norm, Path.Combine(userProfile, sub), StringComparison.OrdinalIgnoreCase))
                        return false;
                }
            }
            return true;
        }

        private static int RemoveBundledDrivers(string installDir)
        {
            var bundledInfNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string driversDir = Path.Combine(installDir ?? string.Empty, "drivers");
            if (Directory.Exists(driversDir))
            {
                foreach (string f in Directory.GetFiles(driversDir, "*.inf", SearchOption.AllDirectories))
                {
                    bundledInfNames.Add(Path.GetFileName(f));
                }
            }
            if (bundledInfNames.Count == 0) return 0;

            int count = 0;
            foreach (var oemInf in FindPublishedInfsMatching(bundledInfNames))
            {
                RunProcess("pnputil.exe", "/delete-driver " + oemInf + " /uninstall /force");
                count++;
            }
            return count;
        }

        private static List<string> FindPublishedInfsMatching(HashSet<string> originalInfNames)
        {
            var result = new List<string>();
            try
            {
                string output = RunProcessCapture("pnputil.exe", "/enum-drivers");
                var blocks = Regex.Split(output, @"\r?\n\s*\r?\n");
                foreach (var block in blocks)
                {
                    bool matched = false;
                    foreach (string name in originalInfNames)
                    {
                        if (block.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (!matched) continue;

                    Match m = Regex.Match(block, @"\b(oem\d+\.inf)\b", RegexOptions.IgnoreCase);
                    if (m.Success) result.Add(m.Groups[1].Value);
                }
            }
            catch { }
            return result;
        }

        private static void RegisterAsioComponents(string installDir)
        {
            string dll64 = Path.Combine(installDir, "asio", "x64", "BravoHDASIOW.dll");
            string dll86 = Path.Combine(installDir, "asio", "x86", "BravoHDASIOW.dll");

            if (File.Exists(dll64))
            {
                RunProcess("regsvr32.exe", "/s \"" + dll64 + "\"");
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).CreateSubKey(@"SOFTWARE\ASIO\BRAVO-HD"))
                {
                    if (key != null)
                    {
                        key.SetValue("CLSID", "{1AE7CCC5-BE2E-4D8A-8FC5-2B65664A08CF}", RegistryValueKind.String);
                        key.SetValue("Driver", dll64, RegistryValueKind.String);
                    }
                }
            }

            if (File.Exists(dll86))
            {
                string regsvr86 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "regsvr32.exe");
                if (File.Exists(regsvr86)) RunProcess(regsvr86, "/s \"" + dll86 + "\"");
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).CreateSubKey(@"SOFTWARE\ASIO\BRAVO-HD"))
                {
                    if (key != null)
                    {
                        key.SetValue("CLSID", "{75D781D6-22BD-48A6-A7C3-0A6E64F3364F}", RegistryValueKind.String);
                        key.SetValue("Driver", dll86, RegistryValueKind.String);
                    }
                }
            }

            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\ASIO\BRAVO-HD"))
            {
                if (key != null) key.SetValue("ASIOCPL", installDir + "\\", RegistryValueKind.String);
            }

            // Clean old BravoHDACPL autostart if present
            try
            {
                using (var k64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                    if (k64 != null) k64.DeleteValue("BravoHDACPL", false);
                using (var k32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                    if (k32 != null) k32.DeleteValue("BravoHDACPL", false);
            }
            catch { }
        }

        private static void UnregisterAsioAndRegistry(string installDir)
        {
            string dll64 = Path.Combine(installDir, "asio", "x64", "BravoHDASIOW.dll");
            string dll86 = Path.Combine(installDir, "asio", "x86", "BravoHDASIOW.dll");

            if (File.Exists(dll64)) RunProcess("regsvr32.exe", "/u /s \"" + dll64 + "\"");
            string regsvr86 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "regsvr32.exe");
            if (File.Exists(dll86) && File.Exists(regsvr86)) RunProcess(regsvr86, "/u /s \"" + dll86 + "\"");

            try
            {
                RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).DeleteSubKeyTree(@"SOFTWARE\ASIO\BRAVO-HD", false);
                RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).DeleteSubKeyTree(@"SOFTWARE\ASIO\BRAVO-HD", false);
                RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).DeleteSubKeyTree(UninstallRegPath, false);
                using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    if (run != null) run.DeleteValue("USBDACStudio", false);
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\USBDACStudio", false);
            }
            catch { }
        }

        private static void CreateShortcutsAndRegistry(string installDir, string uninstallExe, InstallOptions opts)
        {
            string mainExe = Path.Combine(installDir, "BravoHDACPLUI.exe");

            // Start Menu shortcut
            string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppDisplayName);
            Directory.CreateDirectory(startMenuDir);
            CreateShortcut(Path.Combine(startMenuDir, AppDisplayName + ".lnk"), mainExe, installDir, Loc.Get("I_ShortcutDesc"));

            // Optional Desktop shortcut
            if (opts.CreateDesktopShortcut)
            {
                string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppDisplayName + ".lnk");
                CreateShortcut(desktopLnk, mainExe, installDir, Loc.Get("I_ShortcutDesc"));
            }

            // AutoStart
            using (var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (run != null)
                {
                    if (opts.AutoStart) run.SetValue("USBDACStudio", "\"" + mainExe + "\" --minimized", RegistryValueKind.String);
                    else run.DeleteValue("USBDACStudio", false);
                }
            }

            // Windows Installed Apps (Programs & Features) entry
            using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).CreateSubKey(UninstallRegPath))
            {
                if (key != null)
                {
                    key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
                    key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                    key.SetValue("Publisher", "USB DAC Studio", RegistryValueKind.String);
                    key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                    key.SetValue("DisplayIcon", mainExe, RegistryValueKind.String);
                    key.SetValue("UninstallString", "\"" + uninstallExe + "\" --uninstall", RegistryValueKind.String);
                    key.SetValue("EstimatedSize", 600, RegistryValueKind.DWord);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
        }

        private static void RemoveShortcuts()
        {
            try
            {
                string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppDisplayName);
                if (Directory.Exists(startMenuDir)) Directory.Delete(startMenuDir, true);
                string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppDisplayName + ".lnk");
                if (File.Exists(desktopLnk)) File.Delete(desktopLnk);
            }
            catch { }
        }

        private static void ScheduleSelfCleanup(string installDir)
        {
            if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir)) return;
            string full = Path.GetFullPath(installDir).TrimEnd('\\');
            // Safety guard: never run rmdir on drive roots, system directories, or folders lacking our binary
            if (!IsSafeTargetDirectory(full) || !File.Exists(Path.Combine(full, "BravoHDACPLUI.exe")))
                return;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = string.Format("/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{0}\"", full),
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch { }
        }

        private static void CreateShortcut(string lnkPath, string targetExe, string workingDir, string description)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetExe });
                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDir });
                scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch { }
        }

        private static int RunProcess(string fileName, string args)
        {
            using (var p = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            }))
            {
                if (p == null) return -1;
                p.WaitForExit(30000);
                return p.ExitCode;
            }
        }

        private static string RunProcessCapture(string fileName, string args)
        {
            using (var p = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.Default
            }))
            {
                if (p == null) return string.Empty;
                string txt = p.StandardOutput.ReadToEnd();
                p.WaitForExit(15000);
                return txt;
            }
        }
    }
}
