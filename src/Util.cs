using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Web.Script.Serialization;

namespace VramPulse
{
    public static class Fmt
    {
        public static string Bytes(ulong b)
        {
            double mb = b / 1048576.0;
            if (mb >= 1000) return (mb / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            return mb.ToString("0", CultureInfo.InvariantCulture) + " MB";
        }

        public static string Gb(ulong b)
        {
            return (b / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static string Signed(long b)
        {
            return (b >= 0 ? "+" : "−") + Bytes((ulong)Math.Abs(b));
        }
    }

    /// <summary>JSON 小工具（用 .NET Framework 內建的 JavaScriptSerializer）。</summary>
    public static class J
    {
        public static object Parse(string s)
        {
            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            return ser.DeserializeObject(s);
        }

        public static object Get(object o, string k)
        {
            var d = o as Dictionary<string, object>;
            object v;
            if (d != null && d.TryGetValue(k, out v)) return v;
            return null;
        }

        public static string Str(object o, string k)
        {
            object v = Get(o, k);
            return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static double Num(object o, string k)
        {
            object v = Get(o, k);
            if (v == null) return 0;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        public static List<object> Arr(object o, string k)
        {
            var list = new List<object>();
            object v = Get(o, k);
            if (v == null || v is string) return list;
            var e = v as IEnumerable;
            if (e == null) return list;
            foreach (object x in e) list.Add(x);
            return list;
        }

        public static string Quote(string s)
        {
            return new JavaScriptSerializer().Serialize(s);
        }
    }

    public static class Net
    {
        /// <summary>本機是否有程式在聽這個網址的連接埠（瞬間完成，不必等連線逾時）。</summary>
        public static bool PortOpen(string url)
        {
            try
            {
                int port = new Uri(url).Port;
                foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                    if (ep.Port == port) return true;
            }
            catch { }
            return false;
        }

        [System.Runtime.InteropServices.DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

        /// <summary>哪個程序在聽這個網址的連接埠（找不到回傳 0）。用來把「ComfyUI 服務」對到程序清單裡的那個 python.exe。</summary>
        public static int ListenerPid(string url)
        {
            IntPtr buf = IntPtr.Zero;
            try
            {
                int port = new Uri(url).Port;
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);   // AF_INET、TCP_TABLE_OWNER_PID_LISTENER
                buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(size + 1024);
                size += 1024;
                if (GetExtendedTcpTable(buf, ref size, false, 2, 3, 0) != 0) return 0;
                int n = System.Runtime.InteropServices.Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    int row = 4 + i * 24;
                    int rawPort = System.Runtime.InteropServices.Marshal.ReadInt32(buf, row + 8);
                    int p = ((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF);
                    if (p == port) return System.Runtime.InteropServices.Marshal.ReadInt32(buf, row + 20);
                }
            }
            catch { }
            finally { if (buf != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
            return 0;
        }

        public static string Http(string method, string url, string body, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(body);
                req.ContentType = "application/json";
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }
    }
}
