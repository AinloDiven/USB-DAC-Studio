using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BravoHDModernCPL.Services
{
    public enum TrayPlaybackState
    {
        Idle = 0,
        Playing = 1,
        HighResPlaying = 2
    }

    public static class TrayIconHelper
    {
        // Perceptually luminance-matched matte die colors (Rec.709 Y ~ 50-52)
        private static readonly Color DieIdleColor = Color.FromArgb(0x2D, 0x33, 0x3B);
        private static readonly Color DiePlayingColor = Color.FromArgb(0x1D, 0x3B, 0x2D);
        private static readonly Color DieHighResColor = Color.FromArgb(0x5E, 0x28, 0x2C);

        private static readonly Color PinColor = Color.FromArgb(0x8B, 0x94, 0x9E);
        private static readonly Color BodyColor = Color.FromArgb(0x22, 0x27, 0x2E);
        private static readonly Color DotColor = Color.FromArgb(0xFF, 0x6B, 0x2B);
        private static readonly Color WaveColor = Color.FromArgb(0xF0, 0xF6, 0xFC);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon CreateTrayIcon(TrayPlaybackState state)
        {
            Color dieColor = DieIdleColor;
            if (state == TrayPlaybackState.Playing) dieColor = DiePlayingColor;
            else if (state == TrayPlaybackState.HighResPlaying) dieColor = DieHighResColor;

            const int size = 32;
            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                float s = size / 256f;
                g.ScaleTransform(s, s);

                // 1. Flat matte IC pins
                using (var pinBrush = new SolidBrush(PinColor))
                {
                    float[] pos = { 80f, 120f, 160f };
                    foreach (float p in pos)
                    {
                        FillRoundRect(g, pinBrush, p, 20f, 16f, 24f, 4f);
                        FillRoundRect(g, pinBrush, p, 212f, 16f, 24f, 4f);
                        FillRoundRect(g, pinBrush, 20f, p, 24f, 16f, 4f);
                        FillRoundRect(g, pinBrush, 212f, p, 24f, 16f, 4f);
                    }
                }

                // 2. Outer charcoal chip body
                using (var bodyBrush = new SolidBrush(BodyColor))
                {
                    FillRoundRect(g, bodyBrush, 40f, 40f, 176f, 176f, 28f);
                }

                // 3. Inner die plate (only element that changes color with playback state)
                using (var dieBrush = new SolidBrush(dieColor))
                {
                    FillRoundRect(g, dieBrush, 62f, 62f, 132f, 132f, 16f);
                }

                // 4. Pin-1 industrial orange dot
                using (var dotBrush = new SolidBrush(DotColor))
                {
                    g.FillEllipse(dotBrush, 80f - 6.5f, 80f - 6.5f, 13f, 13f);
                }

                // 5. Crisp solid white analog sine wave
                using (var path = new GraphicsPath())
                {
                    path.AddBezier(78f, 128f, 91f, 84f, 115f, 84f, 128f, 128f);
                    path.AddBezier(128f, 128f, 141f, 172f, 165f, 172f, 178f, 128f);
                    using (var pen = new Pen(WaveColor, 17f))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        pen.LineJoin = LineJoin.Round;
                        g.DrawPath(pen, path);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private static void FillRoundRect(Graphics g, Brush brush, float x, float y, float w, float h, float r)
        {
            float d = r * 2f;
            using (var path = new GraphicsPath())
            {
                path.AddArc(x, y, d, d, 180, 90);
                path.AddArc(x + w - d, y, d, d, 270, 90);
                path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                path.AddArc(x, y + h - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(brush, path);
            }
        }
    }
}
