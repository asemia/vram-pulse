using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VramPulse
{
    /// <summary>清單的一列。用索引子當資料來源，XAML 以 {Binding [Title]} 取值。</summary>
    public class Row : INotifyPropertyChanged
    {
        public string Key;
        readonly Dictionary<string, object> v = new Dictionary<string, object>();
        public event PropertyChangedEventHandler PropertyChanged;

        public object this[string k]
        {
            get { object o; return v.TryGetValue(k, out o) ? o : null; }
            set { v[k] = value; }
        }

        public void Update(Row other)
        {
            bool changed = false;
            foreach (var kv in other.v)
            {
                object old;
                if (!v.TryGetValue(kv.Key, out old) || !Equals(old, kv.Value)) { v[kv.Key] = kv.Value; changed = true; }
            }
            if (changed && PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Item[]"));
        }
    }

    public class MainWindow : Window
    {
        static readonly Brush Accent = B("#2EE6A6"), Amber = B("#FFB547"), Red = B("#FF5D6C"), Blue = B("#5B9DFF"),
                              Grey = B("#4A5468"), Muted = B("#7C879B"), RowBg = B("#171D2B"), Clear = Brushes.Transparent;
        static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "dwm.exe", "csrss.exe", "explorer.exe", "winlogon.exe", "System.exe", "svchost.exe", "lsass.exe", "services.exe", "wininit.exe"
        };

        readonly Settings cfg;
        readonly GpuMonitor mon;
        readonly FrameworkElement root;
        readonly ObservableCollection<Row> svcRows = new ObservableCollection<Row>();
        readonly ObservableCollection<Row> procRows = new ObservableCollection<Row>();
        readonly ObservableCollection<Row> evtRows = new ObservableCollection<Row>();
        readonly List<EventItem> marks = new List<EventItem>();
        readonly Dictionary<string, ulong> peaks = new Dictionary<string, ulong>();
        readonly Tray tray;
        readonly string shotPath, shotMode;
        int gpuIndex;
        bool reallyClose, alerted, hintShown;
        int pending;

        TextBlock txtUsed, txtTotal, txtPct, txtFree, txtPeak, txtUtil, txtTemp, txtPower, txtFan, txtProcSum, txtErr;
        ProgressBar barVram;
        Button btnGpu, btnTop, btnChartWin;
        HistoryChart chart;
        FrameworkElement overlay, errBox;

        static Brush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        T F<T>(string name) where T : class { return root.FindName(name) as T; }

        public MainWindow(Settings cfg, string shotPath, string shotMode)
        {
            this.cfg = cfg;
            this.shotPath = shotPath;
            this.shotMode = shotMode;

            Title = "VRAM Pulse";
            Width = 1060; Height = 860; MinWidth = 860; MinHeight = 640;
            Background = B("#0B0E14");
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = cfg.TopMost;
            try
            {
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location))
                    Icon = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            catch { }

            using (Stream s = typeof(MainWindow).Assembly.GetManifestResourceStream("MainWindow.xaml"))
                root = (FrameworkElement)XamlReader.Load(s);
            Content = root;

            txtUsed = F<TextBlock>("TxtUsed"); txtTotal = F<TextBlock>("TxtTotal"); txtPct = F<TextBlock>("TxtPct");
            txtFree = F<TextBlock>("TxtFree"); txtPeak = F<TextBlock>("TxtPeak"); txtUtil = F<TextBlock>("TxtUtil");
            txtTemp = F<TextBlock>("TxtTemp"); txtPower = F<TextBlock>("TxtPower"); txtFan = F<TextBlock>("TxtFan");
            txtProcSum = F<TextBlock>("TxtProcSum"); txtErr = F<TextBlock>("TxtErr");
            barVram = F<ProgressBar>("BarVram");
            btnGpu = F<Button>("BtnGpu"); btnTop = F<Button>("BtnTop"); btnChartWin = F<Button>("BtnChartWin");
            chart = F<HistoryChart>("Chart");
            overlay = F<FrameworkElement>("Overlay"); errBox = F<FrameworkElement>("ErrBox");
            F<ItemsControl>("ListSvc").ItemsSource = svcRows;
            F<ItemsControl>("ListProc").ItemsSource = procRows;
            F<ItemsControl>("ListEvt").ItemsSource = evtRows;

            root.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnClick));
            RefreshStaticButtons();

            tray = new Tray();
            tray.ShowRequested += ShowFromTray;
            tray.FreeAllRequested += delegate { FreeAll(); };
            tray.ExitRequested += ExitApp;

            SourceInitialized += delegate { DarkTitleBar(); };
            Closing += OnClosing;

            mon = new GpuMonitor(cfg);
            mon.Updated += delegate(Snapshot s)
            {
                if (Interlocked.Exchange(ref pending, 1) == 1) return;   // 畫面還沒消化完上一筆就略過
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { pending = 0; Render(s); }));
            };
            mon.Event += delegate(EventItem e) { Dispatcher.BeginInvoke(new Action(delegate { AddEvent(e); })); };
            mon.Start();

            AddEvent("info", "開始監控");

            if (shotPath != null)
            {
                var t = new DispatcherTimer();
                // 測試用：shotMode 是 "settings" 就先打開設定；是 "cmd:指令;指令" 就在第 3 秒模擬按下那些按鈕。
                bool hasCmd = shotMode != null && shotMode.StartsWith("cmd:");
                int wait = 4;
                if (hasCmd)
                {
                    string[] w = shotMode.Substring(4).Split('@');
                    if (w.Length > 1) int.TryParse(w[1], out wait);
                    var c = new DispatcherTimer();
                    c.Interval = TimeSpan.FromSeconds(3);
                    c.Tick += delegate { c.Stop(); foreach (string one in w[0].Split(';')) Execute(one, btnGpu); };
                    c.Start();
                    wait += 3;
                }
                t.Interval = TimeSpan.FromSeconds(wait);
                t.Tick += delegate { t.Stop(); if (shotMode == "settings") OpenSettings(); Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(SaveScreenshot)); };
                t.Start();
            }
        }

        // ───────── 畫面更新 ─────────

        void Render(Snapshot s)
        {
            if (s.Error != null) { txtErr.Text = s.Error; errBox.Visibility = Visibility.Visible; }
            else errBox.Visibility = Visibility.Collapsed;

            if (s.Gpus.Count == 0)
            {
                btnGpu.Content = "找不到顯示卡";
                txtUsed.Text = "—"; txtTotal.Text = ""; txtPct.Text = "";
                tray.Update(-1, "VRAM Pulse：找不到顯示卡", cfg.AlertPercent);
                return;
            }
            if (gpuIndex >= s.Gpus.Count) gpuIndex = 0;
            GpuInfo g = s.Gpus[gpuIndex];
            double pct = g.Percent;

            btnGpu.Content = g.Name + (s.Gpus.Count > 1 ? "　（" + (gpuIndex + 1) + "/" + s.Gpus.Count + "，按一下切換）" : "");
            txtUsed.Text = Fmt.Gb(g.Used);
            txtTotal.Text = "/ " + Fmt.Gb(g.Total) + " GB";
            txtPct.Text = pct.ToString("0") + "%";
            Brush level = pct >= cfg.AlertPercent ? Red : (pct >= 70 ? Amber : Accent);
            txtPct.Foreground = level;
            barVram.Foreground = level;
            barVram.Value = pct;
            ulong free = g.Total > g.Used ? g.Total - g.Used : 0;
            txtFree.Text = "可用 " + Fmt.Bytes(free) + (g.SharedUsed > 0 ? "　·　共用記憶體（借用系統記憶體）" + Fmt.Bytes(g.SharedUsed) : "");

            ulong peak;
            if (!peaks.TryGetValue(g.Key, out peak) || g.Used > peak) { peak = g.Used; peaks[g.Key] = peak; }
            txtPeak.Text = "本次最高 " + Fmt.Bytes(peak);

            txtUtil.Text = g.Util >= 0 ? g.Util + "%" : "—";
            txtTemp.Text = g.Temp >= 0 ? g.Temp + " °C" : "—";
            txtTemp.Foreground = g.Temp >= 85 ? Red : (g.Temp >= 75 ? Amber : (Brush)B("#E6EAF2"));
            txtPower.Text = g.PowerW >= 0 ? g.PowerW.ToString("0") + " W" + (g.PowerLimitW > 0 ? " / " + g.PowerLimitW.ToString("0") : "") : "—";
            txtFan.Text = g.Fan >= 0 ? g.Fan + "%" : "—";

            chart.SetData(mon.GetHistory(g.Key), marks.ToArray(), cfg.ChartMinutes, cfg.AlertPercent, cfg.AlertEnabled);

            // AI 服務與模型
            var rows = new List<Row>();
            foreach (ServiceInfo sv in s.Services)
            {
                var r = new Row();
                r.Key = "svc:" + sv.Name;
                r["Title"] = sv.Name; r["Weight"] = FontWeights.SemiBold;
                r["Sub"] = sv.Detail; r["SubVis"] = Visibility.Visible;
                r["Dot"] = sv.Running ? Accent : Grey;
                r["Bg"] = RowBg; r["Indent"] = new Thickness(0, 0, 0, 6);
                r["Right"] = sv.Right ?? "";
                r["Btn"] = sv.CmdText ?? ""; r["Cmd"] = sv.Cmd ?? "";
                r["BtnVis"] = sv.Running && sv.Cmd != null ? Visibility.Visible : Visibility.Collapsed;
                r["Bar"] = 0.0; r["BarVis"] = Visibility.Collapsed;
                rows.Add(r);
                foreach (ModelInfo m in sv.Models)
                {
                    var mr = new Row();
                    mr.Key = "model:" + sv.Name + ":" + m.Name;
                    mr["Title"] = m.Name; mr["Weight"] = FontWeights.Normal;
                    mr["Sub"] = m.Detail; mr["SubVis"] = string.IsNullOrEmpty(m.Detail) ? Visibility.Collapsed : Visibility.Visible;
                    mr["Dot"] = Amber;
                    mr["Bg"] = RowBg; mr["Indent"] = new Thickness(18, 0, 0, 6);
                    mr["Right"] = m.Vram > 0 ? Fmt.Bytes(m.Vram) : "";
                    mr["Btn"] = "卸載"; mr["Cmd"] = m.Cmd; mr["BtnVis"] = Visibility.Visible;
                    mr["Bar"] = g.Total > 0 ? m.Vram * 100.0 / g.Total : 0.0;
                    mr["BarVis"] = m.Vram > 0 ? Visibility.Visible : Visibility.Collapsed;
                    rows.Add(mr);
                }
            }
            Sync(svcRows, rows);

            // 程序
            rows = new List<Row>();
            ulong sum = 0;
            List<ProcInfo> procs;
            if (!s.Procs.TryGetValue(g.Key, out procs)) procs = new List<ProcInfo>();
            int self = Process.GetCurrentProcess().Id;
            // 這個程序就是某個 AI 服務本身（它在聽那個服務的連接埠）→ 直接標上服務名稱。
            foreach (ProcInfo p in procs)
                foreach (ServiceInfo sv in s.Services)
                    if (sv.Running && sv.Pid == p.Pid && sv.Pid != 0) { p.Label = sv.Name; p.IsAi = true; }
            // AI 相關的程序排最上面，其餘照占用量由大到小。
            var ordered = new List<ProcInfo>();
            foreach (ProcInfo p in procs) if (p.IsAi) ordered.Add(p);
            foreach (ProcInfo p in procs) if (!p.IsAi) ordered.Add(p);
            procs = ordered;
            foreach (ProcInfo p in procs)
            {
                sum += p.Dedicated;
                if (rows.Count >= 40) continue;
                var r = new Row();
                r.Key = "proc:" + p.Pid;
                r["Title"] = p.Name + (p.Label != "" ? "　" + p.Label : ""); r["Weight"] = p.IsAi ? FontWeights.SemiBold : FontWeights.Normal;
                r["Sub"] = "PID " + p.Pid + (p.Shared > 16 * 1048576UL ? "　·　共用 " + Fmt.Bytes(p.Shared) : "");
                r["SubVis"] = Visibility.Visible;
                r["Dot"] = p.IsAi ? Amber : Blue;
                r["Bg"] = Clear; r["Indent"] = new Thickness(0);
                r["Right"] = Fmt.Bytes(p.Dedicated);
                r["Btn"] = "結束"; r["Cmd"] = "kill|" + p.Pid + "|" + p.Name;
                r["BtnVis"] = (Protected.Contains(p.Name) || p.Pid == self || p.Pid <= 4) ? Visibility.Hidden : Visibility.Visible;
                r["Bar"] = g.Total > 0 ? Math.Min(100.0, p.Dedicated * 100.0 / g.Total) : 0.0;
                r["BarVis"] = Visibility.Visible;
                rows.Add(r);
            }
            Sync(procRows, rows);
            txtProcSum.Text = procs.Count + " 個程序";

            tray.Update((int)Math.Round(pct), "VRAM " + Fmt.Gb(g.Used) + " / " + Fmt.Gb(g.Total) + " GB（" + pct.ToString("0") + "%）", cfg.AlertPercent);

            if (cfg.AlertEnabled)
            {
                if (!alerted && pct >= cfg.AlertPercent)
                {
                    alerted = true;
                    string top = procs.Count > 0 ? "，占用最多的是 " + procs[0].Name + "（" + Fmt.Bytes(procs[0].Dedicated) + "）" : "";
                    AddEvent("warn", "VRAM 使用率達 " + pct.ToString("0") + "%，超過警示門檻 " + cfg.AlertPercent + "%" + top);
                    tray.Balloon("VRAM 快用完了", "目前 " + pct.ToString("0") + "%（" + Fmt.Gb(g.Used) + " / " + Fmt.Gb(g.Total) + " GB）" + top, true);
                }
                else if (alerted && pct < cfg.AlertPercent - 5) alerted = false;
            }
        }

        static void Sync(ObservableCollection<Row> col, List<Row> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                Row r = rows[i];
                if (i < col.Count && col[i].Key == r.Key) { col[i].Update(r); continue; }
                int found = -1;
                for (int j = i + 1; j < col.Count; j++) if (col[j].Key == r.Key) { found = j; break; }
                if (found >= 0) { col.Move(found, i); col[i].Update(r); }
                else col.Insert(i, r);
            }
            while (col.Count > rows.Count) col.RemoveAt(col.Count - 1);
        }

        void AddEvent(string kind, string text)
        {
            var e = new EventItem();
            e.T = DateTime.Now; e.Kind = kind; e.Text = text;
            AddEvent(e);
        }

        void AddEvent(EventItem e)
        {
            var r = new Row();
            r["Time"] = e.T.ToString("HH:mm:ss");
            r["Text"] = e.Text;
            string icon = "•"; Brush color = Muted;
            if (e.Kind == "load") { icon = "▲"; color = Amber; }
            else if (e.Kind == "free") { icon = "▼"; color = Blue; }
            else if (e.Kind == "warn") { icon = "!"; color = Red; }
            else if (e.Kind == "error") { icon = "×"; color = Red; }
            else if (e.Kind == "ok") { icon = "✓"; color = Accent; }
            r["Icon"] = icon; r["Color"] = color;
            evtRows.Insert(0, r);
            while (evtRows.Count > 300) evtRows.RemoveAt(evtRows.Count - 1);
            if (e.Kind == "load" || e.Kind == "free")
            {
                marks.Add(e);
                while (marks.Count > 200) marks.RemoveAt(0);
            }
        }

        void RefreshStaticButtons()
        {
            btnTop.Content = cfg.TopMost ? "置頂：開" : "置頂：關";
            btnTop.Foreground = cfg.TopMost ? Accent : (Brush)B("#E6EAF2");
            btnChartWin.Content = "最近 " + cfg.ChartMinutes + " 分鐘";
        }

        // ───────── 按鈕 ─────────

        void OnClick(object sender, RoutedEventArgs e)
        {
            var b = e.OriginalSource as Button;
            if (b == null) return;
            Execute(b.Tag as string, b);
        }

        void Execute(string cmd, Button b)
        {
            if (string.IsNullOrEmpty(cmd)) return;
            string[] a = cmd.Split('|');
            switch (a[0])
            {
                case "gpu.next": gpuIndex++; RenderLatest(); break;
                case "top": cfg.TopMost = !cfg.TopMost; Topmost = cfg.TopMost; cfg.Save(); RefreshStaticButtons(); break;
                case "chart.window":
                    cfg.ChartMinutes = cfg.ChartMinutes == 1 ? 5 : (cfg.ChartMinutes == 5 ? 15 : 1);
                    cfg.Save(); RefreshStaticButtons(); RenderLatest(); break;
                case "events.clear": evtRows.Clear(); break;
                case "settings": OpenSettings(); break;
                case "settings.cancel": overlay.Visibility = Visibility.Collapsed; break;
                case "settings.save": SaveSettings(); break;
                case "freeall": FreeAll(); break;
                case "ollama.unload":
                    { string m = a[1]; RunAction("卸載 Ollama 模型 " + m, delegate { return Providers.OllamaUnload(cfg.OllamaUrl, m); }); }
                    break;
                case "ollama.loadmenu": ShowOllamaMenu(b); break;
                case "ollama.load":
                    { string m = a[1]; RunAction("載入 Ollama 模型 " + m, delegate { return Providers.OllamaLoad(cfg.OllamaUrl, m); }); }
                    break;
                case "comfy.free": RunAction("釋放 ComfyUI 模型", delegate { return Providers.ComfyFree(cfg.ComfyUrl); }); break;
                case "lms.unload":
                    { string m = a[1]; RunAction("卸載 LM Studio 模型 " + m, delegate { return Providers.LmsUnload(m); }); }
                    break;
                case "kill": Kill(int.Parse(a[1]), a.Length > 2 ? a[2] : "程序", false); break;
                case "kill.noconfirm": Kill(int.Parse(a[1]), a.Length > 2 ? a[2] : "程序", true); break;   // 只給自動測試用
            }
        }

        void RenderLatest()
        {
            Snapshot s = mon.Latest;
            if (s != null) Render(s);
        }

        ulong UsedNow()
        {
            Snapshot s = mon.Latest;
            if (s == null || s.Gpus.Count == 0) return 0;
            return s.Gpus[Math.Min(gpuIndex, s.Gpus.Count - 1)].Used;
        }

        /// <summary>在背景執行一個動作，完成後把結果和前後的 VRAM 變化寫進事件紀錄。</summary>
        void RunAction(string title, Func<string> work)
        {
            AddEvent("info", title + "…");
            ulong before = UsedNow();
            var t = new Thread(delegate()
            {
                string result; string kind = "ok";
                try
                {
                    result = work();
                    mon.PokeProviders();
                    Thread.Sleep(Math.Max(2500, cfg.IntervalMs * 2));
                    ulong after = UsedNow();
                    long diff = (long)before - (long)after;
                    result += "。VRAM " + Fmt.Bytes(before) + " → " + Fmt.Bytes(after) +
                              (diff > 32 * 1048576L ? "（釋放 " + Fmt.Bytes((ulong)diff) + "）" : (diff < -32 * 1048576L ? "（增加 " + Fmt.Bytes((ulong)(-diff)) + "）" : "（幾乎沒變）"));
                }
                catch (Exception ex)
                {
                    kind = "error";
                    result = title + " 失敗：" + ex.Message;
                }
                mon.PokeProviders();
                Dispatcher.BeginInvoke(new Action(delegate { AddEvent(kind, result); }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void FreeAll()
        {
            Snapshot s = mon.Latest;
            if (s == null) return;
            var jobs = new List<Func<string>>();
            foreach (ServiceInfo sv in s.Services)
            {
                if (!sv.Running) continue;
                if (sv.Name == "Ollama")
                    foreach (ModelInfo m in sv.Models) { string name = m.Name; jobs.Add(delegate { return Providers.OllamaUnload(cfg.OllamaUrl, name); }); }
                else if (sv.Name == "ComfyUI") jobs.Add(delegate { return Providers.ComfyFree(cfg.ComfyUrl); });
                else if (sv.Name == "LM Studio" && sv.Models.Count > 0) jobs.Add(delegate { return Providers.LmsUnload(null); });
            }
            if (jobs.Count == 0)
            {
                AddEvent("info", "沒有可以釋放的模型：Ollama、ComfyUI、LM Studio 都沒有載入模型或沒有在執行。其他程式請在右邊的程序清單按「結束」。");
                return;
            }
            RunAction("一鍵釋放模型", delegate
            {
                var done = new List<string>();
                foreach (Func<string> j in jobs)
                {
                    try { done.Add(j()); }
                    catch (Exception ex) { done.Add("有一項失敗（" + ex.Message + "）"); }
                }
                return string.Join("；", done.ToArray());
            });
        }

        void ShowOllamaMenu(Button anchor)
        {
            var t = new Thread(delegate()
            {
                List<KeyValuePair<string, ulong>> models = null; string err = null;
                try { models = Providers.OllamaInstalled(cfg.OllamaUrl); }
                catch (Exception ex) { err = ex.Message; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (err != null) { AddEvent("error", "讀不到 Ollama 的模型清單：" + err); return; }
                    var menu = new ContextMenu();
                    if (models.Count == 0)
                    {
                        var none = new MenuItem(); none.Header = "還沒有下載任何模型（先用 ollama pull 下載）"; none.IsEnabled = false;
                        menu.Items.Add(none);
                    }
                    foreach (var kv in models)
                    {
                        string name = kv.Key;
                        var mi = new MenuItem();
                        mi.Header = name.Replace("_", "__") + "　（" + Fmt.Bytes(kv.Value) + "）";
                        mi.Click += delegate { Execute("ollama.load|" + name, anchor); };
                        menu.Items.Add(mi);
                    }
                    menu.PlacementTarget = anchor;
                    menu.Placement = PlacementMode.Bottom;
                    menu.IsOpen = true;
                }));
            });
            t.IsBackground = true;
            t.Start();
        }

        void Kill(int pid, string name, bool skipConfirm)
        {
            MessageBoxResult r = skipConfirm ? MessageBoxResult.Yes : MessageBox.Show(this,
                "確定要結束 " + name + "（PID " + pid + "）嗎？\n\n這個程式會被強制關閉，還沒存檔的內容會不見。",
                "VRAM Pulse", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) return;
            RunAction("結束 " + name, delegate
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
                return "已結束 " + name + "（PID " + pid + "）";
            });
        }

        // ───────── 設定 ─────────

        void OpenSettings()
        {
            F<TextBox>("TbInterval").Text = (cfg.IntervalMs / 1000.0).ToString("0.##", CultureInfo.InvariantCulture);
            F<TextBox>("TbAlert").Text = cfg.AlertPercent.ToString();
            F<TextBox>("TbEvt").Text = cfg.EventThresholdMb.ToString();
            F<CheckBox>("CbAlert").IsChecked = cfg.AlertEnabled;
            F<CheckBox>("CbTray").IsChecked = cfg.CloseToTray;
            F<CheckBox>("CbAuto").IsChecked = Settings.AutoStart;
            F<TextBox>("TbOllama").Text = cfg.OllamaUrl;
            F<TextBox>("TbComfy").Text = cfg.ComfyUrl;
            F<TextBox>("TbLms").Text = cfg.LmStudioUrl;
            overlay.Visibility = Visibility.Visible;
        }

        void SaveSettings()
        {
            double sec; int n;
            if (double.TryParse(F<TextBox>("TbInterval").Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out sec)) cfg.IntervalMs = (int)(sec * 1000);
            if (int.TryParse(F<TextBox>("TbAlert").Text.Trim(), out n)) cfg.AlertPercent = n;
            if (int.TryParse(F<TextBox>("TbEvt").Text.Trim(), out n)) cfg.EventThresholdMb = n;
            cfg.AlertEnabled = F<CheckBox>("CbAlert").IsChecked == true;
            cfg.CloseToTray = F<CheckBox>("CbTray").IsChecked == true;
            cfg.OllamaUrl = F<TextBox>("TbOllama").Text;
            cfg.ComfyUrl = F<TextBox>("TbComfy").Text;
            cfg.LmStudioUrl = F<TextBox>("TbLms").Text;
            cfg.Normalize();
            cfg.Save();
            bool auto = F<CheckBox>("CbAuto").IsChecked == true;
            if (auto != Settings.AutoStart) Settings.AutoStart = auto;
            overlay.Visibility = Visibility.Collapsed;
            mon.PokeProviders();
            RenderLatest();
        }

        // ───────── 視窗與系統匣 ─────────

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void DarkTitleBar()
        {
            try
            {
                int on = 1;
                IntPtr h = new WindowInteropHelper(this).Handle;
                if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
            }
            catch { }
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        void OnClosing(object sender, CancelEventArgs e)
        {
            if (reallyClose || !cfg.CloseToTray || shotPath != null) { Cleanup(); Application.Current.Shutdown(); return; }
            e.Cancel = true;
            Hide();
            if (!hintShown)
            {
                hintShown = true;
                tray.Balloon("VRAM Pulse 還在背景監控", "按兩下系統匣圖示可以再打開；要完全關閉請在圖示上按右鍵選「結束」。", false);
            }
        }

        void ExitApp()
        {
            reallyClose = true;
            Cleanup();
            Application.Current.Shutdown();
        }

        bool cleaned;
        void Cleanup()
        {
            if (cleaned) return;
            cleaned = true;
            mon.Stop();
            tray.Dispose();
        }

        void SaveScreenshot()
        {
            try
            {
                const double scale = 1.25;
                var rtb = new RenderTargetBitmap((int)(root.ActualWidth * scale), (int)(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                rtb.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (FileStream fs = File.Create(shotPath)) enc.Save(fs);
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(shotPath + ".error.txt", ex.ToString()); } catch { }
            }
            ExitApp();
        }
    }
}
