using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

internal static class MakeIcon
{
    private static void Main()
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        List<byte[]> frames = new List<byte[]>();
        foreach (int s in sizes) frames.Add(Frame(s));

        using (FileStream fs = File.Create("app.ico"))
        using (BinaryWriter bw = new BinaryWriter(fs))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)sizes.Length);

            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
                byte[] d = frames[i];
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)d.Length);
                bw.Write((uint)offset);
                offset += d.Length;
            }
            foreach (byte[] d in frames) bw.Write(d);
        }
        Console.WriteLine("app.ico written");
    }

    private static byte[] Frame(int s)
    {
        using (Bitmap bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);

                float m = Math.Max(0.5f, s * 0.02f);
                RectangleF rect = new RectangleF(m, m, s - 2 * m, s - 2 * m);
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddEllipse(rect);
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        rect,
                        Color.FromArgb(255, 44, 44, 54),
                        Color.FromArgb(255, 12, 12, 16),
                        62f))
                        g.FillPath(bg, path);
                }

                float ringInset = Math.Max(0.8f, s * 0.055f);
                using (Pen pen = new Pen(Color.FromArgb(255, 216, 180, 90), Math.Max(1f, s * 0.045f)))
                    g.DrawEllipse(pen, ringInset, ringInset, s - 2 * ringInset, s - 2 * ringInset);

                float fontSize = Math.Max(7f, s * 0.52f);
                using (Font font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(255, 246, 216, 122)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("¥", font, brush, new RectangleF(0, 0, s, s), sf);
                }
            }

            return ToDib(bmp);
        }
    }

    private static byte[] ToDib(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        int maskStride = ((w + 31) / 32) * 4;
        int size = 40 + w * h * 4 + maskStride * h;
        byte[] data = new byte[size];

        using (MemoryStream ms = new MemoryStream(data))
        using (BinaryWriter bw = new BinaryWriter(ms))
        {
            bw.Write(40);
            bw.Write(w);
            bw.Write(h * 2);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write(0);
            bw.Write(w * h * 4);
            bw.Write(0);
            bw.Write(0);
            bw.Write(0);
            bw.Write(0);

            for (int y = h - 1; y >= 0; y--)
            {
                for (int x = 0; x < w; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    bw.Write(c.B);
                    bw.Write(c.G);
                    bw.Write(c.R);
                    bw.Write(c.A);
                }
            }
            bw.Write(new byte[maskStride * h]);
        }
        return data;
    }
}
