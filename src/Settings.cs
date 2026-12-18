using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace QobuzLyrics
{
    // key=value settings in %APPDATA%\QobuzLyrics\settings.ini
    public class Settings
    {
        readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly string path;

        public static string AppDataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QobuzLyrics"); }
        }

        public static string CacheDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.Combine("QobuzLyrics", "cache")); }
        }

        public Settings()
        {
            path = Path.Combine(AppDataDir, "settings.ini");
            try
            {
                if (File.Exists(path))
                    foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
            }
            catch (Exception) { }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                List<string> lines = new List<string>();
                foreach (KeyValuePair<string, string> kv in values) lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        public double GetDouble(string key, double fallback)
        {
            string v;
            double d;
            if (values.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return fallback;
        }

        public void SetDouble(string key, double v) { values[key] = v.ToString("0.###", CultureInfo.InvariantCulture); }

        public int GetInt(string key, int fallback)
        {
            string v;
            int i;
            if (values.TryGetValue(key, out v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return i;
            return fallback;
        }

        public void SetInt(string key, int v) { values[key] = v.ToString(CultureInfo.InvariantCulture); }

        public bool GetBool(string key, bool fallback)
        {
            string v;
            if (values.TryGetValue(key, out v)) return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
            return fallback;
        }

        public void SetBool(string key, bool v) { values[key] = v ? "1" : "0"; }
    }
}
