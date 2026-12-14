using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace VramPulse
{
    /// <summary>即時趨勢圖：VRAM 使用率（面積＋線）、GPU 使用率（細線）、警示門檻、載入／釋放事件標記。</summary>
    public class HistoryChart : FrameworkElement
    {
        static readonly Brush GridBrush = Frozen("#1B2233");
        static readonly Brush LabelBrush = Frozen("#5E6A80");
        static readonly Brush VramBrush = Frozen("#2EE6A6");
        static readonly Brush UtilBrush = Frozen("#5B9DFF");
        static readonly Brush AlertBrush = Frozen("#FF5D6C");
        static readonly Brush LoadMark = Frozen("#FFB547");
        static readonly Brush FreeMark = Frozen("#5B9DFF");
        static readonly Typeface Face = new Typeface("Segoe UI");

        Sample[] data = new Sample[0];
        EventItem[] marks = new EventItem[0];
        int minutes = 5;
        int alert = 90;
        bool showAlert = true;

        static Brush Frozen(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public void SetData(Sample[] samples, EventItem[] events, int windowMinutes, int alertPercent, bool alertOn)
        {
            data = samples ?? new Sample[0];
            marks = events ?? new EventItem[0];
            minutes = windowMinutes;
            alert = alertPercent;
            showAlert = alertOn;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 40) return;
            const double padR = 38, padB = 16, padT = 4;
            double pw = w - padR, ph = h - padB - padT;
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            var gridPen = new Pen(GridBrush, 1); gridPen.Freeze();
            for (int i = 0; i <= 4; i++)
            {
                double y = Math.Round(padT + ph * i / 4.0) + 0.5;
                dc.DrawLine(gridPen, new Point(0, y), new Point(pw, y));
                Text(dc, (100 - i * 25) + "%", pw + 6, y - 7, dip, LabelBrush);
            }

            DateTime now = data.Length > 0 ? data[data.Length - 1].T : DateTime.Now;
            double span = minutes * 60.0;

            // 時間刻度
            int ticks = 5;
            for (int i = 0; i <= ticks; i++)
            {
                double sec = span * i / ticks;
                double x = pw - pw * i / ticks;
                string label = i == 0 ? "現在" : (sec >= 60 ? "−" + (sec / 60).ToString("0.#", CultureInfo.InvariantCulture) + " 分" : "−" + sec.ToString("0") + " 秒");
                FormattedText ft = Make(label, dip, LabelBrush);
                double tx = i == 0 ? pw - ft.Width : (i == ticks ? 0 : x - ft.Width / 2);
                dc.DrawText(ft, new Point(tx, h - padB + 2));
            }

            if (showAlert && alert < 100)
            {
                var ap = new Pen(AlertBrush, 1); ap.DashStyle = new DashStyle(new double[] { 4, 4 }, 0); ap.Freeze();
                double y = Math.Round(padT + ph * (1 - alert / 100.0)) + 0.5;
                dc.PushOpacity(0.55);
                dc.DrawLine(ap, new Point(0, y), new Point(pw, y));
                dc.Pop();
            }

            if (data.Length >= 2)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, pw, h - padB)));

                var area = new StreamGeometry();
                var line = new StreamGeometry();
                var util = new StreamGeometry();
                bool hasUtil = false;
                using (StreamGeometryContext ca = area.Open())
                using (StreamGeometryContext cl = line.Open())
                using (StreamGeometryContext cu = util.Open())
                {
                    bool first = true;
                    double lastX = 0;
                    for (int i = 0; i < data.Length; i++)
                    {
                        double age = (now - data[i].T).TotalSeconds;
                        if (age > span + 5) continue;
                        double x = pw - age / span * pw;
                        double y = padT + ph * (1 - Clamp(data[i].Vram) / 100.0);
                        double yu = padT + ph * (1 - Clamp(data[i].Util) / 100.0);
                        if (data[i].Util >= 0) hasUtil = true;
                        if (first)
                        {
                            ca.BeginFigure(new Point(x, padT + ph), true, true);
                            ca.LineTo(new Point(x, y), false, false);
                            cl.BeginFigure(new Point(x, y), false, false);
                            cu.BeginFigure(new Point(x, yu), false, false);
                            first = false;
                        }
                        else
                        {
                            ca.LineTo(new Point(x, y), false, false);
                            cl.LineTo(new Point(x, y), true, true);
                            cu.LineTo(new Point(x, yu), true, true);
                        }
                        lastX = x;
                    }
                    if (!first) ca.LineTo(new Point(lastX, padT + ph), false, false);
                }
                area.Freeze(); line.Freeze(); util.Freeze();

                var fill = new LinearGradientBrush(Color.FromArgb(90, 46, 230, 166), Color.FromArgb(6, 46, 230, 166), 90);
                fill.Freeze();
                dc.DrawGeometry(fill, null, area);
                if (hasUtil)
                {
                    var up = new Pen(UtilBrush, 1.2); up.LineJoin = PenLineJoin.Round; up.Freeze();
                    dc.PushOpacity(0.75);
                    dc.DrawGeometry(null, up, util);
                    dc.Pop();
                }
                var vp = new Pen(VramBrush, 2); vp.LineJoin = PenLineJoin.Round; vp.Freeze();
                dc.DrawGeometry(null, vp, line);

                // 事件標記：載入＝橘色朝上三角，釋放＝藍色朝下三角
                foreach (EventItem e in marks)
                {
                    if (e.Kind != "load" && e.Kind != "free") continue;
                    double age = (now - e.T).TotalSeconds;
                    if (age < 0 || age > span) continue;
                    double x = pw - age / span * pw;
                    bool load = e.Kind == "load";
                    Brush b = load ? LoadMark : FreeMark;
                    var mp = new Pen(b, 1); mp.DashStyle = new DashStyle(new double[] { 2, 3 }, 0); mp.Freeze();
                    dc.PushOpacity(0.6);
                    dc.DrawLine(mp, new Point(x, padT), new Point(x, padT + ph));
                    dc.Pop();
                    var tri = new StreamGeometry();
                    using (StreamGeometryContext c = tri.Open())
                    {
                        double ty = padT + 2;
                        if (load) { c.BeginFigure(new Point(x, ty), true, true); c.LineTo(new Point(x + 5, ty + 8), true, false); c.LineTo(new Point(x - 5, ty + 8), true, false); }
                        else { c.BeginFigure(new Point(x - 5, ty), true, true); c.LineTo(new Point(x + 5, ty), true, false); c.LineTo(new Point(x, ty + 8), true, false); }
                    }
                    tri.Freeze();
                    dc.DrawGeometry(b, null, tri);
                }
                dc.Pop();
            }
        }

        static double Clamp(float v) { return v < 0 ? 0 : (v > 100 ? 100 : v); }

        static FormattedText Make(string s, double dip, Brush b)
        {
            return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 10.5, b, dip);
        }

        static void Text(DrawingContext dc, string s, double x, double y, double dip, Brush b)
        {
            dc.DrawText(Make(s, dip, b), new Point(x, y));
        }
    }
}
