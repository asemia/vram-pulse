using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

/// <summary>畫出 VRAM Pulse 的圖示（深色圓角方塊＋綠色脈波線），輸出多尺寸 .ico。用法：MakeIcon.exe 輸出路徑</summary>
static class MakeIcon
{
    static int Main(string[] args)
    {
        string path = args.Length > 0 ? args[0] : "app.ico";
        int[] sizes = { 16, 24, 32, 48, 64, 256 };
        var pngs = new List<byte[]>();
        foreach (int s in sizes) pngs.Add(Draw(s));

        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(pngs[i].Length);
                w.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (byte[] p in pngs) w.Write(p);
        }
        return 0;
    }

    static byte[] Draw(int s)
    {
        using (var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float r = s * 0.22f;
                using (GraphicsPath box = Rounded(0.5f, 0.5f, s - 1f, s - 1f, r))
                using (var bg = new LinearGradientBrush(new PointF(0, 0), new PointF(0, s), Color.FromArgb(24, 58, 49), Color.FromArgb(11, 20, 22)))
                    g.FillPath(bg, box);
                float[] xs = { 0.12f, 0.31f, 0.41f, 0.53f, 0.63f, 0.70f, 0.88f };
                float[] ys = { 0.56f, 0.56f, 0.26f, 0.80f, 0.42f, 0.56f, 0.56f };
                var pts = new PointF[xs.Length];
                for (int i = 0; i < xs.Length; i++) pts[i] = new PointF(xs[i] * s, ys[i] * s);
                using (var pen = new Pen(Color.FromArgb(46, 230, 166), Math.Max(1.4f, s * 0.085f)))
                {
                    pen.LineJoin = LineJoin.Round;
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLines(pen, pts);
                }
            }
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }
    }

    static GraphicsPath Rounded(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
