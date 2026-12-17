using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;

namespace BravoHDModernCPL.Services
{
    public static class Loc
    {
        private static Dictionary<string, string> _strings = new Dictionary<string, string>(StringComparer.Ordinal);

        // Use Chinese for zh* system UI cultures; default to English for en* and all other languages
        public static bool IsZh
        {
            get
            {
                return string.Equals(
                    CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
                    "zh",
                    StringComparison.OrdinalIgnoreCase);
            }
        }

        public static void Initialize(Application app, string zhResourceRelativeUri)
        {
            if (app == null) return;

            if (IsZh && !string.IsNullOrEmpty(zhResourceRelativeUri))
            {
                var zhDict = new ResourceDictionary
                {
                    Source = new Uri(zhResourceRelativeUri, UriKind.Relative)
                };
                app.Resources.MergedDictionaries.Add(zhDict);
            }

            // Snapshot string resources into an immutable dictionary for O(1) thread-safe lookups
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ResourceDictionary dict in app.Resources.MergedDictionaries)
            {
                foreach (DictionaryEntry entry in dict)
                {
                    string key = entry.Key as string;
                    string val = entry.Value as string;
                    if (key != null && val != null)
                        map[key] = val;
                }
            }
            _strings = map;
        }

        public static string Get(string key, string fallback = "")
        {
            string val;
            if (key != null && _strings.TryGetValue(key, out val))
                return val;
            return fallback;
        }

        public static string Format(string key, params object[] args)
        {
            string fmt = Get(key, key);
            try { return string.Format(fmt, args); }
            catch { return fmt; }
        }
    }
}
