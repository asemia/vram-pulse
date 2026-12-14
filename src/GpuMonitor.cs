using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace VramPulse
{
    public class GpuInfo
    {
        public string Key;        // LUID 字串，對應效能計數器
        public string Name;
        public bool IsNvidia;
        public ulong Total, Used, SharedUsed;
        public int Util = -1, Temp = -1, Fan = -1;
        public double PowerW = -1, PowerLimitW = -1;
        public double Percent { get { return Total > 0 ? Used * 100.0 / Total : 0; } }
    }

    public class ProcInfo
    {
        public int Pid;
        public string Name;
        public string Label = "";
        public bool IsAi;
        public ulong Dedicated, Shared;
    }

    public class Sample
    {
        public DateTime T;
        public float Vram;   // 百分比
        public float Util;   // 百分比，-1 表示沒有資料
    }

    public class EventItem
    {
        public DateTime T;
        public string Kind;  // load / free / warn / info / error
        public string Text;
    }

    public class Snapshot
    {
        public DateTime Time;
        public string Error;
        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public Dictionary<string, List<ProcInfo>> Procs = new Dictionary<string, List<ProcInfo>>(StringComparer.OrdinalIgnoreCase);
        public List<ServiceInfo> Services = new List<ServiceInfo>();
    }

    /// <summary>
    /// 背景取樣：顯示卡整體數值來自 NVML（NVIDIA）或 DXGI＋效能計數器（其他廠牌），
    /// 每個程序的 VRAM 來自 Windows 的「GPU Process Memory」效能計數器（跟工作管理員同一個來源）。
    /// </summary>
    public class GpuMonitor
    {
        public event Action<Snapshot> Updated;
        public event Action<EventItem> Event;
        public volatile Snapshot Latest;

        const int HistoryMinutes = 15;
        static readonly Regex RxAdapter = new Regex(@"luid_(0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys", RegexOptions.Compiled);
        static readonly Regex RxProc = new Regex(@"pid_(\d+)_luid_(0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys", RegexOptions.Compiled);

        readonly Settings cfg;
        readonly object gate = new object();
        readonly List<AdapterDesc> adapters;
        readonly Nvml nvml;
        readonly Dictionary<string, NvmlDevice> nvmlByLuid = new Dictionary<string, NvmlDevice>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<Sample>> history = new Dictionary<string, List<Sample>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, ProcInfo> procCache = new Dictionary<int, ProcInfo>();
        readonly Dictionary<string, Baseline> baselines = new Dictionary<string, Baseline>();
        readonly AutoResetEvent poke = new AutoResetEvent(false);
        List<ServiceInfo> services = new List<ServiceInfo>();
        Thread sampler, provider;
        volatile bool stop;
        bool firstSample = true;
        bool mapped;

        class Baseline { public ulong Value; public string Name; }

        public GpuMonitor(Settings cfg)
        {
            this.cfg = cfg;
            adapters = Dxgi.Enumerate();
            nvml = new Nvml();
        }

        /// <summary>
        /// 把 NVML 的裝置對到 DXGI 的顯示卡：先比名稱，比不到就照順序；真的有在用記憶體的顯示卡優先。
        /// 遠端桌面、虛擬顯示器有時會讓 Windows 多回報一張同名但沒在用的 NVIDIA 顯示卡，
        /// 對不到 NVML 裝置的那張就不顯示。
        /// </summary>
        void MapNvml(Dictionary<string, ulong[]> adUsage)
        {
            mapped = true;
            if (!nvml.Ok) return;
            var nv = new List<AdapterDesc>();
            foreach (AdapterDesc a in adapters) if (a.VendorId == 0x10DE) nv.Add(a);
            var order = new List<AdapterDesc>();
            foreach (AdapterDesc a in nv) { ulong[] u; if (adUsage.TryGetValue(a.Luid, out u) && u[0] > 0) order.Add(a); }
            foreach (AdapterDesc a in nv) if (!order.Contains(a)) order.Add(a);
            foreach (AdapterDesc a in order)
            {
                NvmlDevice pick = null;
                foreach (NvmlDevice d in nvml.Devices)
                    if (!d.Taken && string.Equals(d.Name, a.Name, StringComparison.OrdinalIgnoreCase)) { pick = d; break; }
                if (pick == null)
                    foreach (NvmlDevice d in nvml.Devices) if (!d.Taken) { pick = d; break; }
                if (pick != null) { pick.Taken = true; nvmlByLuid[a.Luid] = pick; }
                else adapters.Remove(a);
            }
        }

        public void Start()
        {
            sampler = new Thread(SamplerLoop);
            sampler.IsBackground = true;
            sampler.Name = "sampler";
            sampler.Start();
            provider = new Thread(ProviderLoop);
            provider.IsBackground = true;
            provider.Name = "providers";
            provider.Start();
        }

        public void Stop()
        {
            stop = true;
            poke.Set();
        }

        /// <summary>動作做完後叫一下，馬上重新查一次 AI 服務。</summary>
        public void PokeProviders() { poke.Set(); }

        public Sample[] GetHistory(string key)
        {
            lock (gate)
            {
                List<Sample> h;
                if (key != null && history.TryGetValue(key, out h)) return h.ToArray();
                return new Sample[0];
            }
        }

        void SamplerLoop()
        {
            while (!stop)
            {
                var sw = Stopwatch.StartNew();
                Snapshot s;
                try { s = SampleOnce(); }
                catch (Exception ex) { s = new Snapshot(); s.Time = DateTime.Now; s.Error = ex.Message; }
                Latest = s;
                Action<Snapshot> h = Updated;
                if (h != null) { try { h(s); } catch { } }
                int wait = cfg.IntervalMs - (int)sw.ElapsedMilliseconds;
                Thread.Sleep(wait < 100 ? 100 : wait);
            }
            nvml.Shutdown();
        }

        void ProviderLoop()
        {
            while (!stop)
            {
                try
                {
                    List<ServiceInfo> list = Providers.Poll(cfg);
                    lock (gate) services = list;
                }
                catch { }
                poke.WaitOne(2000);
            }
        }

        public void PollProvidersNow()
        {
            List<ServiceInfo> list = Providers.Poll(cfg);
            lock (gate) services = list;
        }

        public Snapshot SampleOnce()
        {
            var s = new Snapshot();
            s.Time = DateTime.Now;

            var adUsage = new Dictionary<string, ulong[]>(StringComparer.OrdinalIgnoreCase);
            var procs = new Dictionary<string, Dictionary<int, ProcInfo>>(StringComparer.OrdinalIgnoreCase);
            try { ReadCounters(adUsage, procs); }
            catch (Exception ex) { s.Error = "無法讀取 Windows 的 GPU 效能計數器，程序清單暫時無法顯示（" + ex.Message + "）"; }

            if (!mapped) MapNvml(adUsage);
            nvml.Refresh();

            foreach (AdapterDesc a in adapters)
            {
                var g = new GpuInfo();
                g.Key = a.Luid;
                g.Name = a.Name;
                g.Total = a.DedicatedTotal;
                ulong[] u;
                if (adUsage.TryGetValue(a.Luid, out u)) { g.Used = u[0]; g.SharedUsed = u[1]; }
                NvmlDevice d;
                if (nvmlByLuid.TryGetValue(a.Luid, out d))
                {
                    g.IsNvidia = true;
                    if (d.Total > 0) { g.Total = d.Total; g.Used = d.Used; }
                    g.Util = d.Util; g.Temp = d.Temp; g.Fan = d.Fan; g.PowerW = d.PowerW; g.PowerLimitW = d.PowerLimitW;
                }
                s.Gpus.Add(g);
            }
            if (s.Gpus.Count == 0 && nvml.Ok)
            {
                // DXGI 列不出來時退回只用 NVML；程序清單把所有顯示卡的合在一起。
                int i = 0;
                foreach (NvmlDevice d in nvml.Devices)
                {
                    var g = new GpuInfo();
                    g.Key = "nvml" + (i++);
                    g.Name = d.Name; g.IsNvidia = true; g.Total = d.Total; g.Used = d.Used;
                    g.Util = d.Util; g.Temp = d.Temp; g.Fan = d.Fan; g.PowerW = d.PowerW; g.PowerLimitW = d.PowerLimitW;
                    s.Gpus.Add(g);
                    var merged = new Dictionary<int, ProcInfo>();
                    foreach (var kv in procs)
                        foreach (var p in kv.Value)
                        {
                            ProcInfo ex;
                            if (merged.TryGetValue(p.Key, out ex)) { ex.Dedicated += p.Value.Dedicated; ex.Shared += p.Value.Shared; }
                            else merged[p.Key] = p.Value;
                        }
                    procs[g.Key] = merged;
                }
            }
            // 專用記憶體最大的排最前面（獨立顯卡優先於內顯）。
            s.Gpus.Sort(delegate(GpuInfo x, GpuInfo y) { return y.Total.CompareTo(x.Total); });

            var alive = new HashSet<int>();
            foreach (GpuInfo g in s.Gpus)
            {
                var list = new List<ProcInfo>();
                Dictionary<int, ProcInfo> map;
                if (procs.TryGetValue(g.Key, out map))
                {
                    foreach (ProcInfo p in map.Values)
                    {
                        if (p.Dedicated < 1048576UL) continue;
                        Describe(p);
                        alive.Add(p.Pid);
                        list.Add(p);
                    }
                }
                list.Sort(delegate(ProcInfo x, ProcInfo y) { return y.Dedicated.CompareTo(x.Dedicated); });
                s.Procs[g.Key] = list;
            }
            // 清掉已經結束的程序的快取。
            if (procCache.Count > alive.Count + 64)
            {
                var dead = new List<int>();
                foreach (int pid in procCache.Keys) if (!alive.Contains(pid)) dead.Add(pid);
                foreach (int pid in dead) procCache.Remove(pid);
            }

            DetectEvents(s);

            lock (gate)
            {
                DateTime cut = s.Time.AddMinutes(-HistoryMinutes);
                foreach (GpuInfo g in s.Gpus)
                {
                    List<Sample> h;
                    if (!history.TryGetValue(g.Key, out h)) { h = new List<Sample>(); history[g.Key] = h; }
                    var smp = new Sample();
                    smp.T = s.Time; smp.Vram = (float)g.Percent; smp.Util = g.Util;
                    h.Add(smp);
                    int drop = 0;
                    while (drop < h.Count && h[drop].T < cut) drop++;
                    if (drop > 0) h.RemoveRange(0, drop);
                }
                s.Services = services;
            }
            return s;
        }

        static void ReadCounters(Dictionary<string, ulong[]> adUsage, Dictionary<string, Dictionary<int, ProcInfo>> procs)
        {
            var catA = new PerformanceCounterCategory("GPU Adapter Memory");
            InstanceDataCollectionCollection a = catA.ReadCategory();
            for (int c = 0; c < 2; c++)
            {
                InstanceDataCollection col = a[c == 0 ? "Dedicated Usage" : "Shared Usage"];
                if (col == null) continue;
                foreach (InstanceData d in col.Values)
                {
                    Match m = RxAdapter.Match(d.InstanceName);
                    if (!m.Success) continue;
                    ulong[] u;
                    if (!adUsage.TryGetValue(m.Groups[1].Value, out u)) { u = new ulong[2]; adUsage[m.Groups[1].Value] = u; }
                    u[c] += (ulong)Math.Max(0L, d.RawValue);
                }
            }

            var catP = new PerformanceCounterCategory("GPU Process Memory");
            InstanceDataCollectionCollection p = catP.ReadCategory();
            for (int c = 0; c < 2; c++)
            {
                InstanceDataCollection col = p[c == 0 ? "Dedicated Usage" : "Shared Usage"];
                if (col == null) continue;
                foreach (InstanceData d in col.Values)
                {
                    Match m = RxProc.Match(d.InstanceName);
                    if (!m.Success) continue;
                    int pid = int.Parse(m.Groups[1].Value);
                    string luid = m.Groups[2].Value;
                    Dictionary<int, ProcInfo> map;
                    if (!procs.TryGetValue(luid, out map)) { map = new Dictionary<int, ProcInfo>(); procs[luid] = map; }
                    ProcInfo pi;
                    if (!map.TryGetValue(pid, out pi)) { pi = new ProcInfo(); pi.Pid = pid; map[pid] = pi; }
                    ulong v = (ulong)Math.Max(0L, d.RawValue);
                    if (c == 0) pi.Dedicated += v; else pi.Shared += v;
                }
            }
        }

        /// <summary>補上程序名稱，並判斷是不是 AI 相關程式（結果會快取）。</summary>
        void Describe(ProcInfo p)
        {
            ProcInfo c;
            if (procCache.TryGetValue(p.Pid, out c)) { p.Name = c.Name; p.Label = c.Label; p.IsAi = c.IsAi; return; }

            string name = null;
            try { using (Process pr = Process.GetProcessById(p.Pid)) name = pr.ProcessName; }
            catch { }
            if (name == null) { p.Name = "PID " + p.Pid; return; }   // 可能剛結束，不快取

            p.Name = name + ".exe";
            string n = name.ToLowerInvariant();
            if (n.Contains("ollama")) Mark(p, "Ollama");
            else if (n.Contains("lm studio") || n == "lms" || n.Contains("lmstudio")) Mark(p, "LM Studio");
            else if (n.StartsWith("llama") || n.Contains("llama-")) Mark(p, "llama.cpp");
            else if (n.Contains("koboldcpp")) Mark(p, "KoboldCpp");
            else if (n.Contains("comfyui")) Mark(p, "ComfyUI");
            else if (n.Contains("whisper")) Mark(p, "Whisper");
            else if (n.Contains("gpt4all") || n == "jan" || n.Contains("anythingllm") || n.Contains("msty") || n.Contains("invoke") || n.Contains("stable-diffusion") || n.Contains("tabby") || n.Contains("vllm"))
                Mark(p, "AI 應用");
            else if (n == "python" || n == "pythonw" || n.StartsWith("python3") || n == "py")
            {
                // 只看參數，不看 python.exe 自己的路徑（虛擬環境常放在 ComfyUI 之類的資料夾裡，會誤判）。
                string cmd = (CommandLine(p.Pid) ?? "").ToLowerInvariant().TrimStart();
                int cut = cmd.StartsWith("\"") ? cmd.IndexOf('"', 1) : cmd.IndexOf(' ');
                cmd = cut >= 0 ? cmd.Substring(cut + 1) : "";
                string label = "Python";
                if (cmd.Contains("comfyui")) label = "ComfyUI";
                else if (cmd.Contains("stable-diffusion") || cmd.Contains("webui") || cmd.Contains("forge")) label = "Stable Diffusion WebUI";
                else if (cmd.Contains("fooocus")) label = "Fooocus";
                else if (cmd.Contains("invokeai")) label = "InvokeAI";
                else if (cmd.Contains("whisper") || cmd.Contains("fw_transcribe")) label = "Whisper";
                else if (cmd.Contains("text-generation") || cmd.Contains("oobabooga")) label = "Text Generation WebUI";
                else if (cmd.Contains("vllm")) label = "vLLM";
                else if (cmd.Contains("ipykernel") || cmd.Contains("jupyter")) label = "Jupyter";
                else if (cmd.Contains("kohya") || cmd.Contains("train")) label = "Python 訓練";
                Mark(p, label);   // 會吃到顯示記憶體的 Python 幾乎都是在跑模型
            }

            var keep = new ProcInfo();
            keep.Name = p.Name; keep.Label = p.Label; keep.IsAi = p.IsAi;
            procCache[p.Pid] = keep;
        }

        static void Mark(ProcInfo p, string label) { p.Label = label; p.IsAi = true; }

        static string CommandLine(int pid)
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                    foreach (ManagementObject o in s.Get())
                        return o["CommandLine"] as string;
            }
            catch { }
            return null;
        }

        /// <summary>比對每個程序前後的 VRAM，變化超過門檻就記一筆「載入／釋放」事件。</summary>
        void DetectEvents(Snapshot s)
        {
            ulong thr = (ulong)cfg.EventThresholdMb * 1048576UL;
            var seen = new HashSet<string>();
            foreach (GpuInfo g in s.Gpus)
            {
                foreach (ProcInfo p in s.Procs[g.Key])
                {
                    string key = g.Key + ":" + p.Pid;
                    seen.Add(key);
                    string who = p.Name + (p.Label != "" ? "（" + p.Label + "）" : "");
                    Baseline b;
                    if (!baselines.TryGetValue(key, out b))
                    {
                        b = new Baseline();
                        b.Value = p.Dedicated; b.Name = who;
                        baselines[key] = b;
                        if (!firstSample && p.Dedicated >= thr)
                            Fire("load", who + " 開始占用 " + Fmt.Bytes(p.Dedicated));
                        continue;
                    }
                    b.Name = who;
                    long diff = (long)p.Dedicated - (long)b.Value;
                    if ((ulong)Math.Abs(diff) >= thr)
                    {
                        if (diff > 0) Fire("load", who + " 載入 " + Fmt.Signed(diff) + "，目前 " + Fmt.Bytes(p.Dedicated));
                        else Fire("free", who + " 釋放 " + Fmt.Bytes((ulong)(-diff)) + "，目前 " + Fmt.Bytes(p.Dedicated));
                        b.Value = p.Dedicated;
                    }
                }
            }
            var gone = new List<string>();
            foreach (var kv in baselines) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (string k in gone)
            {
                Baseline b = baselines[k];
                if (b.Value >= thr) Fire("free", b.Name + " 已結束，釋放 " + Fmt.Bytes(b.Value));
                baselines.Remove(k);
            }
            firstSample = false;
        }

        void Fire(string kind, string text)
        {
            var e = new EventItem();
            e.T = DateTime.Now; e.Kind = kind; e.Text = text;
            Action<EventItem> h = Event;
            if (h != null) { try { h(e); } catch { } }
        }
    }
}
