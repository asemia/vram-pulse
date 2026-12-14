using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace VramPulse
{
    public class ModelInfo
    {
        public string Name;
        public string Detail;
        public ulong Vram;
        public string Cmd;       // 按下「卸載」時要執行的指令字串
    }

    public class ServiceInfo
    {
        public string Name;
        public bool Running;
        public int Pid;          // 提供這個服務的程序（0＝不知道）
        public string Detail;
        public string Right = "";
        public string Cmd;       // 標題列上的按鈕
        public string CmdText;
        public List<ModelInfo> Models = new List<ModelInfo>();
    }

    /// <summary>本機 AI 服務：Ollama、ComfyUI、LM Studio。查詢已載入的模型，並提供載入／卸載。</summary>
    public static class Providers
    {
        public static List<ServiceInfo> Poll(Settings cfg)
        {
            var list = new List<ServiceInfo>();
            list.Add(Safe("Ollama", cfg.OllamaUrl, PollOllama));
            list.Add(Safe("ComfyUI", cfg.ComfyUrl, PollComfy));
            list.Add(Safe("LM Studio", cfg.LmStudioUrl, PollLmStudio));
            return list;
        }

        static ServiceInfo Safe(string name, string url, Func<string, ServiceInfo> poll)
        {
            var off = new ServiceInfo();
            off.Name = name;
            int port = 0;
            try { port = new Uri(url).Port; } catch { }
            off.Detail = "未偵測到（連接埠 " + port + "）";
            if (!Net.PortOpen(url)) return off;
            try
            {
                ServiceInfo s = poll(url);
                s.Name = name;
                s.Running = true;
                s.Pid = Net.ListenerPid(url);
                return s;
            }
            catch
            {
                return off;
            }
        }

        // ───────── Ollama ─────────

        static ServiceInfo PollOllama(string url)
        {
            var s = new ServiceInfo();
            object root = J.Parse(Net.Http("GET", url + "/api/ps", null, 1500));
            ulong sum = 0;
            foreach (object m in J.Arr(root, "models"))
            {
                var mi = new ModelInfo();
                mi.Name = J.Str(m, "name");
                double size = J.Num(m, "size");
                double vram = J.Num(m, "size_vram");
                mi.Vram = (ulong)vram;
                sum += mi.Vram;
                var parts = new List<string>();
                if (size > 0)
                {
                    int gpuPct = (int)Math.Round(vram * 100.0 / size);
                    if (gpuPct >= 100) parts.Add("全部在 GPU");
                    else if (gpuPct <= 0) parts.Add("全部在 CPU（記憶體 " + Fmt.Bytes((ulong)size) + "）");
                    else parts.Add(gpuPct + "% 在 GPU，其餘在 CPU");
                }
                object det = J.Get(m, "details");
                string ps = J.Str(det, "parameter_size");
                string q = J.Str(det, "quantization_level");
                if (ps != "") parts.Add(ps);
                if (q != "") parts.Add(q);
                string exp = Expires(J.Str(m, "expires_at"));
                if (exp != "") parts.Add(exp);
                mi.Detail = string.Join(" · ", parts.ToArray());
                mi.Cmd = "ollama.unload|" + mi.Name;
                s.Models.Add(mi);
            }
            s.Detail = s.Models.Count > 0 ? "已載入 " + s.Models.Count + " 個模型" : "執行中，目前沒有載入模型";
            s.Right = sum > 0 ? Fmt.Bytes(sum) : "";
            s.Cmd = "ollama.loadmenu";
            s.CmdText = "載入…";
            return s;
        }

        static string Expires(string iso)
        {
            if (iso == "") return "";
            // Ollama 的時間可能帶 9 位小數，.NET 最多吃 7 位，先裁掉。
            iso = Regex.Replace(iso, @"(\.\d{1,7})\d*", "$1");
            DateTimeOffset t;
            if (!DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return "";
            TimeSpan left = t - DateTimeOffset.Now;
            if (left.TotalDays > 365) return "常駐不卸載";
            if (left.TotalSeconds <= 0) return "即將卸載";
            if (left.TotalMinutes >= 60) return ((int)left.TotalHours) + " 小時 " + left.Minutes + " 分後自動卸載";
            if (left.TotalMinutes >= 1) return ((int)left.TotalMinutes) + " 分 " + left.Seconds + " 秒後自動卸載";
            return left.Seconds + " 秒後自動卸載";
        }

        /// <summary>已安裝的 Ollama 模型（名稱、檔案大小）。</summary>
        public static List<KeyValuePair<string, ulong>> OllamaInstalled(string url)
        {
            var list = new List<KeyValuePair<string, ulong>>();
            object root = J.Parse(Net.Http("GET", url + "/api/tags", null, 3000));
            foreach (object m in J.Arr(root, "models"))
                list.Add(new KeyValuePair<string, ulong>(J.Str(m, "name"), (ulong)J.Num(m, "size")));
            list.Sort(delegate(KeyValuePair<string, ulong> a, KeyValuePair<string, ulong> b) { return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase); });
            return list;
        }

        public static string OllamaUnload(string url, string model)
        {
            Net.Http("POST", url + "/api/generate", "{\"model\":" + J.Quote(model) + ",\"keep_alive\":0}", 20000);
            return "已要求 Ollama 卸載 " + model;
        }

        public static string OllamaLoad(string url, string model)
        {
            // 不帶 prompt 的 generate 只會把模型載入記憶體；保留時間用 Ollama 自己的預設值。
            Net.Http("POST", url + "/api/generate", "{\"model\":" + J.Quote(model) + "}", 300000);
            return "Ollama 已載入 " + model;
        }

        // ───────── ComfyUI ─────────

        static ServiceInfo PollComfy(string url)
        {
            var s = new ServiceInfo();
            object root = J.Parse(Net.Http("GET", url + "/system_stats", null, 1500));
            string ver = J.Str(J.Get(root, "system"), "comfyui_version");
            ulong torch = 0;
            foreach (object d in J.Arr(root, "devices"))
                torch += (ulong)J.Num(d, "torch_vram_total");
            bool loaded = torch > 64UL * 1048576UL;
            s.Detail = (ver != "" ? "v" + ver + " · " : "") + (loaded ? "PyTorch 已保留顯示記憶體" : "執行中，目前沒有載入模型");
            s.Right = loaded ? Fmt.Bytes(torch) : "";
            s.Cmd = "comfy.free";
            s.CmdText = "釋放模型";
            return s;
        }

        public static string ComfyFree(string url)
        {
            Net.Http("POST", url + "/free", "{\"unload_models\":true,\"free_memory\":true}", 20000);
            return "已要求 ComfyUI 卸載模型並釋放記憶體";
        }

        // ───────── LM Studio ─────────

        static ServiceInfo PollLmStudio(string url)
        {
            var s = new ServiceInfo();
            object root = J.Parse(Net.Http("GET", url + "/api/v0/models", null, 1500));
            if (J.Get(root, "data") == null) throw new Exception("不是 LM Studio");
            foreach (object m in J.Arr(root, "data"))
            {
                if (J.Str(m, "state") != "loaded") continue;
                var mi = new ModelInfo();
                mi.Name = J.Str(m, "id");
                var parts = new List<string>();
                string type = J.Str(m, "type");
                string q = J.Str(m, "quantization");
                double ctx = J.Num(m, "loaded_context_length");
                if (type != "") parts.Add(type);
                if (q != "") parts.Add(q);
                if (ctx > 0) parts.Add("上下文 " + ctx.ToString("0"));
                mi.Detail = string.Join(" · ", parts.ToArray());
                mi.Cmd = "lms.unload|" + mi.Name;
                s.Models.Add(mi);
            }
            s.Detail = s.Models.Count > 0 ? "已載入 " + s.Models.Count + " 個模型" : "執行中，目前沒有載入模型";
            return s;
        }

        static string FindLms()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] candidates = {
                Path.Combine(home, @".lmstudio\bin\lms.exe"),
                Path.Combine(home, @".cache\lm-studio\bin\lms.exe")
            };
            foreach (string c in candidates) if (File.Exists(c)) return c;
            return "lms";
        }

        /// <summary>model 為 null 時卸載全部。LM Studio 的卸載要靠它附的 lms 指令。</summary>
        public static string LmsUnload(string model)
        {
            var psi = new ProcessStartInfo(FindLms(), model == null ? "unload --all" : "unload \"" + model.Replace("\"", "") + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            Process p;
            try { p = Process.Start(psi); }
            catch { throw new Exception("找不到 LM Studio 的 lms 指令，請在 LM Studio 裡手動卸載"); }
            using (p)
            {
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } throw new Exception("lms 指令逾時"); }
                if (p.ExitCode != 0) throw new Exception("lms 回報錯誤：" + p.StandardError.ReadToEnd().Trim());
            }
            return model == null ? "已要求 LM Studio 卸載全部模型" : "已要求 LM Studio 卸載 " + model;
        }
    }
}
