using System;
using Microsoft.Win32;

namespace BravoHDModernCPL.Services
{
    public static class AppSettingsService
    {
        private const string SettingsRegPath = @"Software\USBDACStudio";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "USBDACStudio";

        public static bool GetCloseToTray()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(SettingsRegPath))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("CloseToTray");
                        if (val is int) return ((int)val) != 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static void SetCloseToTray(bool value)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(SettingsRegPath))
                {
                    if (key != null) key.SetValue("CloseToTray", value ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        /// <summary>Returns null to follow system theme, true for forced dark, false for forced light.</summary>
        public static bool? GetThemeOverride()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(SettingsRegPath))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("DarkTheme");
                        if (val is int) return ((int)val) != 0;
                    }
                }
            }
            catch { }
            return null;
        }

        public static void SetThemeOverride(bool isDark)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(SettingsRegPath))
                {
                    if (key != null) key.SetValue("DarkTheme", isDark ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                    return key != null && key.GetValue(AutoStartValueName) != null;
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enable, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null) return;
                    if (enable)
                        key.SetValue(AutoStartValueName, "\"" + exePath + "\" --minimized", RegistryValueKind.String);
                    else
                        key.DeleteValue(AutoStartValueName, false);
                }
            }
            catch { }
        }
    }
}
