using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using WF = System.Windows.Forms;

namespace VramPulse
{
    /// <summary>系統匣圖示：直接把 VRAM 百分比畫在圖示上，顏色跟著使用率變。</summary>
    public class Tray : IDisposable
    {
        public event Action ShowRequested;
        public event Action FreeAllRequested;
        public event Action ExitRequested;

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

        readonly WF.NotifyIcon icon;
        IntPtr lastHandle = IntPtr.Zero;
        int lastPct = -2;
        int lastAlert = -1;

        public Tray()
        {
            icon = new WF.NotifyIcon();
            icon.Text = "VRAM Pulse";
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("顯示主視窗", null, delegate { Raise(ShowRequested); });
            menu.Items.Add("一鍵釋放模型", null, delegate { Raise(FreeAllRequested); });
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("結束", null, delegate { Raise(ExitRequested); });
            icon.ContextMenuStrip = menu;
            icon.DoubleClick += delegate { Raise(ShowRequested); };
            icon.BalloonTipClicked += delegate { Raise(ShowRequested); };
            Update(-1, "VRAM Pulse", 90);
            icon.Visible = true;
        }

        static void Raise(Action a) { if (a != null) a(); }

        public void Update(int pct, string tip, int alertPercent)
        {
            try
            {
                if (tip.Length > 63) tip = tip.Substring(0, 63);
                icon.Text = tip;
                if (pct == lastPct && alertPercent == lastAlert) return;
                lastPct = pct; lastAlert = alertPercent;

                int size = WF.SystemInformation.SmallIconSize.Width >= 24 ? 32 : 16;
                using (var bmp = new Bitmap(size, size))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = size >= 32 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.SingleBitPerPixelGridFit;
                        Color c = pct < 0 ? Color.FromArgb(124, 135, 155)
                                 : pct >= alertPercent ? Color.FromArgb(255, 93, 108)
                                 : pct >= 70 ? Color.FromArgb(255, 181, 71)
                                 : Color.FromArgb(46, 230, 166);
                        using (var bg = new SolidBrush(Color.FromArgb(18, 23, 35)))
                            g.FillRectangle(bg, 0, 0, size, size);
                        using (var bar = new SolidBrush(c))
                        {
                            int h = Math.Max(1, size / 8);
                            int w = pct < 0 ? 0 : (int)Math.Round(size * Math.Min(100, pct) / 100.0);
                            g.FillRectangle(bar, 0, size - h, w, h);
                            string text = pct < 0 ? "--" : (pct >= 100 ? "00" : pct.ToString());
                            using (var f = new Font("Segoe UI", size * 0.56f, FontStyle.Bold, GraphicsUnit.Pixel))
                            {
                                var fmt = new StringFormat();
                                fmt.Alignment = StringAlignment.Center;
                                fmt.LineAlignment = StringAlignment.Center;
                                g.DrawString(text, f, bar, new RectangleF(-2, -size * 0.08f, size + 4, size), fmt);
                            }
                        }
                    }
                    IntPtr h2 = bmp.GetHicon();
                    icon.Icon = Icon.FromHandle(h2);
                    if (lastHandle != IntPtr.Zero) DestroyIcon(lastHandle);
                    lastHandle = h2;
                }
            }
            catch { }
        }

        public void Balloon(string title, string text, bool warning)
        {
            try { icon.ShowBalloonTip(6000, title, text, warning ? WF.ToolTipIcon.Warning : WF.ToolTipIcon.Info); }
            catch { }
        }

        public void Dispose()
        {
            try
            {
                icon.Visible = false;
                icon.Dispose();
                if (lastHandle != IntPtr.Zero) DestroyIcon(lastHandle);
            }
            catch { }
        }
    }
}
