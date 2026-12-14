using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("VRAM Pulse")]
[assembly: AssemblyProduct("VRAM Pulse")]
[assembly: AssemblyDescription("即時監控 GPU 顯示記憶體與本機 AI 模型")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace VramPulse
{
    static class Program
    {
        /// <summary>
        /// 參數：
        ///   --tray                 啟動後直接縮在系統匣（開機自動啟動用）
        ///   --dump 檔案 [秒數]     不開視窗，取樣幾秒後把讀到的數值和期間的事件寫成文字檔（測試用）
        ///   --screenshot 檔案 [settings | cmd:指令@秒數]  開視窗幾秒後把畫面存成 PNG 再結束（測試用）
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            string shot = null, shotMode = null, dump = null;
            bool startInTray = false;
            int dumpSeconds = 1;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--tray") startInTray = true;
                else if (args[i] == "--dump" && i + 1 < args.Length)
                {
                    dump = args[++i];
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out dumpSeconds)) i++;
                }
                else if (args[i] == "--screenshot" && i + 1 < args.Length)
                {
                    shot = args[++i];
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) shotMode = args[++i];
                }
            }

            if (dump != null) return Dump(dump, dumpSeconds);

            bool created = true;
            Mutex mutex = null;
            EventWaitHandle showSignal = null;
            if (shot == null)
            {
                mutex = new Mutex(true, "VRAMPulse_SingleInstance", out created);
                if (!created)
                {
                    // 已經有一個在跑：叫它把視窗打開，自己結束。
                    try { EventWaitHandle.OpenExisting("VRAMPulse_Show").Set(); } catch { }
                    return 0;
                }
                showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "VRAMPulse_Show");
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                LogError(e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { LogError(e.ExceptionObject as Exception); };

            MainWindow win;
            try { win = new MainWindow(Settings.Load(), shot, shotMode); }
            catch (Exception ex)
            {
                LogError(ex);
                MessageBox.Show("VRAM Pulse 啟動失敗：\n" + ex.Message + "\n\n詳細內容已寫入 " + Path.Combine(Settings.Dir, "error.log"), "VRAM Pulse");
                return 1;
            }

            if (showSignal != null)
            {
                var t = new Thread(delegate()
                {
                    while (true)
                    {
                        showSignal.WaitOne();
                        win.Dispatcher.BeginInvoke(new Action(win.ShowFromTray));
                    }
                });
                t.IsBackground = true;
                t.Start();
            }

            if (!startInTray) win.Show();
            app.Run();
            GC.KeepAlive(mutex);
            return 0;
        }

        static void LogError(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                File.AppendAllText(Path.Combine(Settings.Dir, "error.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }

        static int Dump(string path, int dumpSeconds)
        {
            var sb = new StringBuilder();
            try
            {
                Settings cfg = Settings.Load();
                var mon = new GpuMonitor(cfg);
                mon.Event += delegate(EventItem e) { sb.AppendLine("EVENT " + e.Kind + " " + e.Text); };
                mon.PollProvidersNow();
                Snapshot s = mon.SampleOnce();
                for (int i = 0; i < dumpSeconds; i++)
                {
                    Thread.Sleep(1000);
                    mon.PollProvidersNow();
                    s = mon.SampleOnce();
                }
                sb.AppendLine("time=" + s.Time.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("error=" + (s.Error ?? ""));
                foreach (GpuInfo g in s.Gpus)
                {
                    sb.AppendLine("GPU " + g.Name + " key=" + g.Key + " nvidia=" + g.IsNvidia);
                    sb.AppendLine("  total_mib=" + (g.Total / 1048576) + " used_mib=" + (g.Used / 1048576) + " shared_mib=" + (g.SharedUsed / 1048576) + " pct=" + g.Percent.ToString("0.0"));
                    sb.AppendLine("  util=" + g.Util + " temp=" + g.Temp + " fan=" + g.Fan + " power=" + g.PowerW.ToString("0.0") + " limit=" + g.PowerLimitW.ToString("0.0"));
                    ulong sum = 0;
                    foreach (ProcInfo p in s.Procs[g.Key])
                    {
                        sum += p.Dedicated;
                        sb.AppendLine("  proc pid=" + p.Pid + " " + p.Name + " label=" + p.Label + " ai=" + p.IsAi + " dedicated_mib=" + (p.Dedicated / 1048576) + " shared_mib=" + (p.Shared / 1048576));
                    }
                    sb.AppendLine("  proc_sum_mib=" + (sum / 1048576));
                    sb.AppendLine("  history=" + mon.GetHistory(g.Key).Length);
                }
                foreach (ServiceInfo sv in s.Services)
                {
                    sb.AppendLine("SERVICE " + sv.Name + " running=" + sv.Running + " pid=" + sv.Pid + " detail=" + sv.Detail + " right=" + sv.Right + " cmd=" + sv.Cmd);
                    foreach (ModelInfo m in sv.Models)
                        sb.AppendLine("  model " + m.Name + " vram_mib=" + (m.Vram / 1048576) + " detail=" + m.Detail + " cmd=" + m.Cmd);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("EXCEPTION " + ex);
            }
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            return 0;
        }
    }
}
