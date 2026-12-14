using System;
using System.IO;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace VramPulse
{
    /// <summary>使用者設定，存在 %APPDATA%\VRAMPulse\settings.json。</summary>
    public class Settings
    {
        public int IntervalMs = 1000;
        public bool AlertEnabled = true;
        public int AlertPercent = 90;
        public bool TopMost = false;
        public bool CloseToTray = true;
        public int ChartMinutes = 5;
        public int EventThresholdMb = 300;
        public string OllamaUrl = "http://127.0.0.1:11434";
        public string ComfyUrl = "http://127.0.0.1:8188";
        public string LmStudioUrl = "http://127.0.0.1:1234";

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "VRAMPulse";

        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VRAMPulse"); }
        }

        static string FilePath { get { return Path.Combine(Dir, "settings.json"); } }

        public static Settings Load()
        {
            Settings s = null;
            try
            {
                if (File.Exists(FilePath))
                    s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath));
            }
            catch { }
            if (s == null) s = new Settings();
            s.Normalize();
            return s;
        }

        public void Normalize()
        {
            if (IntervalMs < 250) IntervalMs = 250;
            if (IntervalMs > 10000) IntervalMs = 10000;
            if (AlertPercent < 10) AlertPercent = 10;
            if (AlertPercent > 100) AlertPercent = 100;
            if (ChartMinutes != 1 && ChartMinutes != 5 && ChartMinutes != 15) ChartMinutes = 5;
            if (EventThresholdMb < 50) EventThresholdMb = 50;
            if (string.IsNullOrWhiteSpace(OllamaUrl)) OllamaUrl = "http://127.0.0.1:11434";
            if (string.IsNullOrWhiteSpace(ComfyUrl)) ComfyUrl = "http://127.0.0.1:8188";
            if (string.IsNullOrWhiteSpace(LmStudioUrl)) LmStudioUrl = "http://127.0.0.1:1234";
            OllamaUrl = OllamaUrl.Trim().TrimEnd('/');
            ComfyUrl = ComfyUrl.Trim().TrimEnd('/');
            LmStudioUrl = LmStudioUrl.Trim().TrimEnd('/');
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this));
            }
            catch { }
        }

        public static bool AutoStart
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k != null && k.GetValue(RunName) != null;
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (value)
                            k.SetValue(RunName, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --tray");
                        else
                            k.DeleteValue(RunName, false);
                    }
                }
                catch { }
            }
        }
    }
}
