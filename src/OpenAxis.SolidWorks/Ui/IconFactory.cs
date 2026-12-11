using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

namespace OpenAxis.SolidWorks.Ui
{
    /// <summary>
    /// SOLIDWORKS command groups want icon <em>sprite strips</em> as PNG files on disk (one file
    /// per pixel size; each file is <c>size × (size·N)</c> holding the N button glyphs side by
    /// side), plus a single-glyph "main" icon per size. Rather than ship binary assets, we draw
    /// them at runtime with System.Drawing into <c>%APPDATA%\OpenAxis\icons</c>. Simple flat
    /// glyphs — enough for recognizable toolbar buttons.
    /// </summary>
    internal static class IconFactory
    {
        // SOLIDWORKS chooses the closest available size; these cover classic + high-DPI toolbars.
        public static readonly int[] Sizes = { 20, 32, 40, 64 };

        // One drawing delegate per button, in ImageListIndex order.
        private static readonly Action<Graphics, Rectangle, Color>[] Glyphs =
        {
            DrawPower,   // 0 - enable/disable
            DrawOrbit,   // 1 - mode toggle
            DrawLock,    // 2 - lock pivot
            DrawGear,    // 3 - settings
        };

        public static int Count => Glyphs.Length;

        private static string IconDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "OpenAxis", "icons");

        /// <summary>Generates the strip + main icon files and returns (iconList, mainIconList) path arrays.</summary>
        public static (string[] iconList, string[] mainIconList) Generate()
        {
            Directory.CreateDirectory(IconDir);
            var iconList = new string[Sizes.Length];
            var mainList = new string[Sizes.Length];

            for (int i = 0; i < Sizes.Length; i++)
            {
                int s = Sizes[i];
                iconList[i] = WriteStrip(s);
                mainList[i] = WriteMain(s);
            }
            return (iconList, mainList);
        }

        private static string WriteStrip(int s)
        {
            string path = Path.Combine(IconDir, $"toolbar{s}.png");
            using (var bmp = new Bitmap(s * Glyphs.Length, s))
            using (var g = NewGraphics(bmp))
            {
                for (int b = 0; b < Glyphs.Length; b++)
                {
                    var cell = new Rectangle(b * s, 0, s, s);
                    Glyphs[b](g, Inset(cell, s), AccentFor(b));
                }
                Save(bmp, path);
            }
            return path;
        }

        private static string WriteMain(int s)
        {
            string path = Path.Combine(IconDir, $"main{s}.png");
            using (var bmp = new Bitmap(s, s))
            using (var g = NewGraphics(bmp))
            {
                DrawOrbit(g, Inset(new Rectangle(0, 0, s, s), s), Color.FromArgb(0x2E, 0x8B, 0xEF));
                Save(bmp, path);
            }
            return path;
        }

        private static Color AccentFor(int button)
        {
            switch (button)
            {
                case 0: return Color.FromArgb(0x2E, 0xA0, 0x43); // power - green
                case 1: return Color.FromArgb(0x2E, 0x8B, 0xEF); // orbit - blue
                case 2: return Color.FromArgb(0xC0, 0x6A, 0x00); // lock  - amber
                default: return Color.FromArgb(0x55, 0x55, 0x55); // gear  - grey
            }
        }

        private static Graphics NewGraphics(Bitmap bmp)
        {
            var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            return g;
        }

        private static Rectangle Inset(Rectangle r, int s)
        {
            int pad = Math.Max(2, s / 8);
            return new Rectangle(r.X + pad, r.Y + pad, r.Width - 2 * pad, r.Height - 2 * pad);
        }

        private static void Save(Bitmap bmp, string path)
        {
            try { bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png); }
            catch (IOException) { /* file locked by a previous session; reuse existing */ }
        }

        private static float Pen(Rectangle r) => Math.Max(1.5f, r.Width / 10f);

        private static void DrawOrbit(Graphics g, Rectangle r, Color c)
        {
            using (var p = new Pen(c, Pen(r)))
            {
                g.DrawEllipse(p, r);
                // an orbiting tick + center dot
                var cen = new PointF(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                float rr = r.Width * 0.12f;
                using (var b = new SolidBrush(c))
                    g.FillEllipse(b, cen.X - rr, cen.Y - rr, rr * 2, rr * 2);
                var orbit = new RectangleF(r.X - r.Width * 0.05f, r.Y + r.Height * 0.25f, r.Width * 1.1f, r.Height * 0.5f);
                g.DrawArc(p, orbit, 200, 140);
            }
        }

        private static void DrawPower(Graphics g, Rectangle r, Color c)
        {
            using (var p = new Pen(c, Pen(r)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                var arc = new RectangleF(r.X, r.Y, r.Width, r.Height);
                g.DrawArc(p, arc, -60, 300);
                float mx = r.X + r.Width / 2f;
                g.DrawLine(p, mx, r.Y - r.Height * 0.05f, mx, r.Y + r.Height * 0.45f);
            }
        }

        private static void DrawLock(Graphics g, Rectangle r, Color c)
        {
            using (var p = new Pen(c, Pen(r)))
            using (var b = new SolidBrush(c))
            {
                float bodyH = r.Height * 0.55f;
                var body = new RectangleF(r.X + r.Width * 0.1f, r.Bottom - bodyH, r.Width * 0.8f, bodyH);
                g.FillRectangle(b, body);
                float shR = r.Width * 0.25f;
                var shackle = new RectangleF(r.X + r.Width * 0.25f, r.Y + r.Height * 0.05f, shR * 2, shR * 2);
                g.DrawArc(p, shackle, 180, 180);
                g.DrawLine(p, shackle.Left, shackle.Y + shR, shackle.Left, body.Top);
                g.DrawLine(p, shackle.Right, shackle.Y + shR, shackle.Right, body.Top);
            }
        }

        private static void DrawGear(Graphics g, Rectangle r, Color c)
        {
            using (var p = new Pen(c, Pen(r)))
            {
                var cen = new PointF(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                float outer = r.Width * 0.42f, inner = r.Width * 0.18f;
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(p,
                        cen.X + (float)Math.Cos(a) * inner, cen.Y + (float)Math.Sin(a) * inner,
                        cen.X + (float)Math.Cos(a) * outer, cen.Y + (float)Math.Sin(a) * outer);
                }
                g.DrawEllipse(p, cen.X - inner, cen.Y - inner, inner * 2, inner * 2);
            }
        }
    }
}
