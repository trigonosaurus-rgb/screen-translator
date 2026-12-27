using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ScreenTranslator
{
    /// <summary>Готовый перевод: две картинки одного места экрана, до и после.</summary>
    class PaintedResult : IDisposable
    {
        public Rectangle Bounds;      // место на снимке экрана
        public int Count;             // сколько фрагментов уже переведено
        public Bitmap Original;
        public Bitmap Translated;

        public void Dispose()
        {
            if (Original != null) Original.Dispose();
            if (Translated != null) Translated.Dispose();
        }
    }

    /// <summary>
    /// Рисует перевод поверх оригинала: закрашивает каждый абзац цветом его фона
    /// и пишет перевод тем же цветом и кеглем. Если русский текст длиннее, он занимает
    /// пустое место рядом (только однотонный фон), и лишь затем уменьшается шрифт.
    /// </summary>
    class Painter
    {
        const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        const string FontName = "Segoe UI";
        const float LineHeight = 1.33f;   // высота строки Segoe UI в долях кегля
        const float Ascent = 1.079f;      // от верха строки до базовой линии

        readonly Bitmap scene;
        readonly Rectangle region;
        readonly Rectangle area;          // область + запас вокруг неё, в пределах одного монитора
        readonly int[] pixels;
        readonly List<Rectangle> occupied = new List<Rectangle>();

        readonly IList<TextBlock> blocks;

        public Painter(Bitmap scene, Rectangle region, Rectangle monitor, IList<TextBlock> blocks)
        {
            this.blocks = blocks;
            this.scene = scene;
            this.region = region;
            Rectangle wide = region;
            wide.Inflate(400, 200);
            area = Rectangle.Intersect(Rectangle.Intersect(wide, monitor), new Rectangle(Point.Empty, scene.Size));

            BitmapData data = scene.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                pixels = new int[area.Width * area.Height];
                for (int y = 0; y < area.Height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * area.Width, area.Width);
            }
            finally
            {
                scene.UnlockBits(data);
            }
        }

        class Placement
        {
            public Rectangle Erase;
            public Color Back, Fore;
            public float Size, Pitch;
            public bool Bold;
            public List<string> Lines;
            public List<Point> Origins = new List<Point>();
            public Rectangle TextArea;
        }

        /// <summary>Рисует всё, что переведено к этому моменту. Остальное остаётся на языке оригинала.</summary>
        public PaintedResult Paint()
        {
            List<TextBlock> changed = blocks
                .Where(b => !string.IsNullOrEmpty(b.Translation) && b.Translation != b.Text).ToList();
            occupied.Clear();
            foreach (TextBlock b in blocks) occupied.Add(Rectangle.Round(b.Bounds));

            var placements = new List<Placement>();
            using (var canvas = new Bitmap(1, 1))
            using (Graphics measure = Graphics.FromImage(canvas))
                foreach (TextBlock b in changed)
                {
                    Placement p = Place(measure, b);
                    placements.Add(p);
                    occupied.Add(p.TextArea);
                }

            Rectangle bounds = region;
            foreach (Placement p in placements) bounds = Rectangle.Union(bounds, Rectangle.Union(p.Erase, Rectangle.Inflate(p.TextArea, 6, 3)));
            bounds.Intersect(area);

            var result = new PaintedResult { Bounds = bounds, Count = blocks.Count(b => b.Translation != null) };
            result.Original = scene.Clone(bounds, PixelFormat.Format32bppRgb);
            result.Translated = scene.Clone(bounds, PixelFormat.Format32bppRgb);
            foreach (Placement p in placements) Erase(result.Translated, p, bounds);
            DrawTexts(result.Translated, placements, bounds);
            return result;
        }

        /// <summary>
        /// Сглаживание ClearType верно работает только прямо поверх готовой картинки,
        /// а Bitmap отдаёт Windows пустую копию. Поэтому рисуем через экранный буфер.
        /// </summary>
        static void DrawTexts(Bitmap target, List<Placement> placements, Rectangle bounds)
        {
            var all = new Rectangle(Point.Empty, target.Size);
            using (Graphics g = Graphics.FromImage(target))
            using (var context = new BufferedGraphicsContext { MaximumBuffer = new Size(all.Width + 1, all.Height + 1) })
            using (BufferedGraphics buffer = context.Allocate(g, all))
            {
                buffer.Graphics.DrawImage(target, all, all, GraphicsUnit.Pixel);
                foreach (Placement p in placements)
                    using (Font font = MakeFont(p.Size, p.Bold))
                        for (int i = 0; i < p.Lines.Count; i++)
                            TextRenderer.DrawText(buffer.Graphics, p.Lines[i], font,
                                new Point(p.Origins[i].X - bounds.X, p.Origins[i].Y - bounds.Y), p.Fore, Flags);
                buffer.Render(g);
            }
        }

        /// <summary>
        /// Убирает исходный текст. На ровном фоне это заливка одним цветом; на градиенте каждый столбец
        /// плавно переходит от пикселя над текстом к пикселю под ним.
        /// </summary>
        void Erase(Bitmap target, Placement p, Rectangle bounds)
        {
            Rectangle r = p.Erase;
            if (!IsSmoothGradient(r, p.Back))
            {
                using (Graphics g = Graphics.FromImage(target))
                using (var brush = new SolidBrush(p.Back))
                    g.FillRectangle(brush, Shift(r, bounds));
                return;
            }
            for (int x = r.Left; x < r.Right; x++)
            {
                Color top = PixelAt(x, r.Top), bottom = PixelAt(x, r.Bottom - 1);
                for (int y = r.Top; y < r.Bottom; y++)
                {
                    float t = (float)(y - r.Top) / Math.Max(1, r.Height - 1);
                    target.SetPixel(x - bounds.X, y - bounds.Y, Color.FromArgb(
                        (int)(top.R + (bottom.R - top.R) * t),
                        (int)(top.G + (bottom.G - top.G) * t),
                        (int)(top.B + (bottom.B - top.B) * t)));
                }
            }
        }

        bool IsSmoothGradient(Rectangle r, Color back)
        {
            int different = 0, jumps = 0;
            foreach (int y in new[] { r.Top, r.Bottom - 1 })
                for (int x = r.Left + 1; x < r.Right; x++)
                {
                    if (Distance(PixelAt(x, y), back) > 2) different++;
                    if (Distance(PixelAt(x, y), PixelAt(x - 1, y)) > 12) jumps++;
                }
            return different > r.Width / 5 && jumps <= r.Width / 50;
        }

        static Rectangle Shift(Rectangle r, Rectangle origin)
        {
            r.Offset(-origin.X, -origin.Y);
            return r;
        }

        static Font MakeFont(float size, bool bold)
        {
            return new Font(FontName, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        static float BaselineOf(TextBlock block, int line)
        {
            return TextBlocks.Baseline(block.Lines[line]);
        }

        Placement Place(Graphics g, TextBlock block)
        {
            Rectangle box = Rectangle.Round(block.Bounds);
            List<float> sizes = block.Lines.Select(TextBlocks.FontSize).OrderBy(x => x).ToList();
            float size = Math.Max(8f, sizes[sizes.Count / 2]);
            int n = block.Lines.Count;

            var p = new Placement();
            p.Erase = Rectangle.Intersect(Rectangle.Inflate(box, 3, Math.Max(2, (int)(size * 0.14f))), area);
            p.Back = PickBack(p.Erase);
            p.Fore = PickFore(block, p.Back);
            p.Bold = LooksBold(block, size, p.Back, p.Fore);

            float firstBase = BaselineOf(block, 0);
            float pitch = size * LineHeight;
            if (n > 1) pitch = Math.Max(size * 1.15f, (BaselineOf(block, n - 1) - firstBase) / (n - 1));

            // Сколько вокруг пустого однотонного места.
            bool leftStop, rightStop, downStop;
            int freeLeft = FreeSpace(box, -1, 0, p.Back, 400, out leftStop);
            int freeRight = FreeSpace(box, 1, 0, p.Back, 400, out rightStop);
            int freeDown = FreeSpace(box, 0, 1, p.Back, (int)(pitch * 3), out downStop);

            // Подпись по центру кнопки или вкладки: слева и справа поровну места до рамки.
            bool centered = n == 1
                ? leftStop && rightStop && freeLeft > 3 && Math.Abs(freeLeft - freeRight) <= Math.Max(4, 0.2f * (freeLeft + freeRight))
                : IsCentered(block, size);

            int gap = (int)(size * 0.4f);
            int side = Math.Max(0, (centered ? Math.Min(freeLeft, freeRight) : freeRight) - gap);
            int extraWidth = centered ? side * 2 : side;
            if (n > 1) extraWidth = Math.Min(extraWidth, (int)(box.Width * 0.2f));
            int maxWidth = box.Width + extraWidth;
            int maxHeight = box.Height + Math.Max(0, freeDown - gap);

            float smallest = Math.Min(size, Math.Max(9f, size * 0.65f));
            float s = size;
            while (true)
            {
                p.Size = s;
                p.Pitch = pitch * s / size;
                p.Lines = Wrap(g, block.Translation, s, p.Bold, maxWidth);
                if ((p.Lines.Count - 1) * p.Pitch + s <= maxHeight + 0.1f * s) break;
                if (s <= smallest)
                {
                    int room = Math.Max(1, (int)((maxHeight - s) / p.Pitch) + 1);
                    if (p.Lines.Count > room)
                    {
                        p.Lines = p.Lines.Take(room).ToList();
                        p.Lines[room - 1] = p.Lines[room - 1].TrimEnd('.', ',', ' ') + "…";
                    }
                    break;
                }
                s = Math.Max(smallest, s - 0.5f);
            }

            // Уменьшенную одиночную подпись держим посередине высоты оригинала, абзац начинаем с первой строки.
            bool single = n == 1 && p.Lines.Count == 1;
            float baseline = firstBase - (size - s) * (single ? 0.35f : 0.72f);

            using (Font font = MakeFont(s, p.Bold))
            {
                for (int i = 0; i < p.Lines.Count; i++)
                {
                    int width = Measure(g, p.Lines[i], font);
                    int x = centered ? box.Left + (box.Width - width) / 2 : box.Left;
                    int y = (int)Math.Floor(baseline + i * p.Pitch - Ascent * s - 0.5f);
                    p.Origins.Add(new Point(x, y));
                    var r = new Rectangle(x, (int)(y + (Ascent - 0.8f) * s), width, (int)(s * 1.05f));
                    p.TextArea = i == 0 ? r : Rectangle.Union(p.TextArea, r);
                }
            }
            return p;
        }

        static bool IsCentered(TextBlock block, float size)
        {
            float minL = float.MaxValue, maxL = float.MinValue, minC = float.MaxValue, maxC = float.MinValue;
            for (int i = 0; i < block.Lines.Count; i++)
            {
                RectangleF r = block.LineBox(i);
                float c = (r.Left + r.Right) / 2;
                minL = Math.Min(minL, r.Left); maxL = Math.Max(maxL, r.Left);
                minC = Math.Min(minC, c); maxC = Math.Max(maxC, c);
            }
            return maxL - minL > 0.8f * size && maxC - minC < 0.6f * size;
        }

        static int Measure(Graphics g, string text, Font font)
        {
            return TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), Flags).Width;
        }

        static List<string> Wrap(Graphics g, string text, float size, bool bold, int maxWidth)
        {
            var lines = new List<string>();
            using (Font font = MakeFont(size, bold))
            {
                foreach (string paragraph in text.Replace("\r", "").Split('\n'))
                {
                    string line = "";
                    foreach (string word in paragraph.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string candidate = line.Length == 0 ? word : line + " " + word;
                        if (Measure(g, candidate, font) <= maxWidth)
                        {
                            line = candidate;
                            continue;
                        }
                        if (line.Length > 0) lines.Add(line);
                        line = word;
                        // Слово длиннее строки (ссылка, путь): режем по буквам.
                        while (line.Length > 1 && Measure(g, line, font) > maxWidth)
                        {
                            int cut = line.Length - 1;
                            while (cut > 1 && Measure(g, line.Substring(0, cut), font) > maxWidth) cut--;
                            lines.Add(line.Substring(0, cut));
                            line = line.Substring(cut);
                        }
                    }
                    if (line.Length > 0) lines.Add(line);
                }
            }
            if (lines.Count == 0) lines.Add("");
            return lines;
        }

        // ---- Анализ картинки ----

        Color PixelAt(int x, int y)
        {
            return Color.FromArgb(pixels[(y - area.Y) * area.Width + (x - area.X)] | unchecked((int)0xFF000000));
        }

        static int Distance(Color a, Color b)
        {
            return Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
        }

        static double Luma(Color c)
        {
            return 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
        }

        /// <summary>Фон — самый частый цвет по краю блока, где букв почти нет.</summary>
        Color PickBack(Rectangle r)
        {
            var edge = new List<Color>();
            for (int x = r.Left; x < r.Right; x++) { edge.Add(PixelAt(x, r.Top)); edge.Add(PixelAt(x, r.Bottom - 1)); }
            for (int y = r.Top; y < r.Bottom; y++) { edge.Add(PixelAt(r.Left, y)); edge.Add(PixelAt(r.Right - 1, y)); }
            // Близкие оттенки (градиент, шум) считаем одним цветом, иначе победит случайный.
            return edge.GroupBy(c => (c.R >> 4) << 8 | (c.G >> 4) << 4 | c.B >> 4)
                .OrderByDescending(g => g.Count()).First()
                .GroupBy(c => c.ToArgb()).OrderByDescending(g => g.Count()).First().First();
        }

        /// <summary>Цвет текста определяем для каждого слова и берём преобладающий: одна ссылка не перекрасит весь абзац.</summary>
        Color PickFore(TextBlock block, Color back)
        {
            return block.Lines.SelectMany(l => l)
                .Select(w => new { w.Box.Width, Color = WordColor(Rectangle.Intersect(Rectangle.Round(w.Box), area), back) })
                .GroupBy(w => (w.Color.R >> 5) << 6 | (w.Color.G >> 5) << 3 | w.Color.B >> 5)
                .OrderByDescending(g => g.Sum(w => w.Width)).First()
                .OrderByDescending(w => w.Width).First().Color;
        }

        Color WordColor(Rectangle r, Color back)
        {
            var counts = new Dictionary<int, int>();
            for (int y = r.Top; y < r.Bottom; y++)
                for (int x = r.Left; x < r.Right; x++)
                {
                    int key = PixelAt(x, y).ToArgb();
                    int count;
                    counts.TryGetValue(key, out count);
                    counts[key] = count + 1;
                }

            int max = 0;
            foreach (int key in counts.Keys) max = Math.Max(max, Distance(Color.FromArgb(key), back));
            if (max < 40) return Luma(back) > 128 ? Color.Black : Color.White;

            // Среди далёких от фона цветов берём самый частый: у сглаженных краёв оттенки случайные,
            // а сердцевина букв одного цвета.
            Color fore = counts.Select(c => new { Color = Color.FromArgb(c.Key), Count = c.Value })
                .Where(c => Distance(c.Color, back) >= max * 0.6)
                .GroupBy(c => (c.Color.R >> 4) << 8 | (c.Color.G >> 4) << 4 | c.Color.B >> 4)
                .OrderByDescending(g => g.Sum(c => c.Count * Math.Pow(Distance(c.Color, back), 2))).First()
                .OrderByDescending(c => c.Count).First().Color;
            return DropFringe(counts, back, fore, max);
        }

        /// <summary>
        /// ClearType окрашивает края букв в синий и рыжий. В среднем они дают серый, поэтому,
        /// если весь текст в сумме бесцветный, а выбранный оттенок цветной, берём серый той же яркости.
        /// </summary>
        static Color DropFringe(Dictionary<int, int> counts, Color back, Color fore, int max)
        {
            double red = 0, green = 0, blue = 0;
            foreach (KeyValuePair<int, int> item in counts)
            {
                Color c = Color.FromArgb(item.Key);
                if (Distance(c, back) < max * 0.2) continue;
                red += (double)(c.R - back.R) * item.Value;
                green += (double)(c.G - back.G) * item.Value;
                blue += (double)(c.B - back.B) * item.Value;
            }
            double strongest = Math.Max(Math.Abs(red), Math.Max(Math.Abs(green), Math.Abs(blue)));
            double spread = Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
            int tint = Math.Max(fore.R, Math.Max(fore.G, fore.B)) - Math.Min(fore.R, Math.Min(fore.G, fore.B));
            bool grayBack = Math.Max(back.R, Math.Max(back.G, back.B)) - Math.Min(back.R, Math.Min(back.G, back.B)) < 16;
            if (!grayBack || tint < 24 || spread > strongest * 0.12) return fore;
            int gray = Luma(back) > 128 ? Math.Min(fore.R, Math.Min(fore.G, fore.B)) : Math.Max(fore.R, Math.Max(fore.G, fore.B));
            return Color.FromArgb(gray, gray, gray);
        }

        /// <summary>Сколько пикселей от края блока в заданную сторону занято только фоном. stopped — упёрлись в рамку, картинку или соседний текст.</summary>
        int FreeSpace(Rectangle box, int dx, int dy, Color back, int limit, out bool stopped)
        {
            stopped = false;
            const int skip = 3; // сглаженные края букв выходят за рамку распознавания
            for (int d = 1; d <= limit; d++)
            {
                int x = dx < 0 ? box.Left - d : box.Right - 1 + d;
                int y = box.Bottom - 1 + d;
                if (dx != 0 ? x < area.Left || x >= area.Right : y >= area.Bottom) return d - 1;

                Rectangle strip = dx != 0 ? new Rectangle(x, box.Top, 1, box.Height) : new Rectangle(box.Left, y, box.Width, 1);
                strip.Intersect(area);
                foreach (Rectangle o in occupied)
                    if (o != box && o.IntersectsWith(strip)) { stopped = true; return d - 1; }

                if (d <= skip) continue;
                for (int yy = strip.Top; yy < strip.Bottom; yy++)
                    for (int xx = strip.Left; xx < strip.Right; xx++)
                        if (Distance(PixelAt(xx, yy), back) > 10)
                        {
                            stopped = true;
                            return d - 1;
                        }
            }
            return limit;
        }

        /// <summary>Рисует исходную строку обычным и жирным шрифтом и смотрит, к какому варианту ближе количество краски на экране.</summary>
        bool LooksBold(TextBlock block, float size, Color back, Color fore)
        {
            int contrast = Distance(back, fore);
            if (contrast < 40) return false;

            Rectangle line = Rectangle.Intersect(Rectangle.Inflate(Rectangle.Round(block.LineBox(0)), 2, 2), area);
            double ink = 0;
            for (int y = line.Top; y < line.Bottom; y++)
                for (int x = line.Left; x < line.Right; x++)
                    ink += Math.Min(1.0, (double)Distance(PixelAt(x, y), back) / contrast);

            string text = string.Join(" ", block.Lines[0].Select(w => w.Text));
            double regular = Ink(text, size, false), bold = Ink(text, size, true);
            return ink > regular + 0.6 * (bold - regular);
        }

        static double Ink(string text, float size, bool bold)
        {
            using (Font font = MakeFont(size, bold))
            {
                Size s = TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), Flags);
                using (var bmp = new Bitmap(Math.Max(1, s.Width), Math.Max(1, s.Height), PixelFormat.Format32bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);
                        TextRenderer.DrawText(g, text, font, Point.Empty, Color.Black, Color.White, Flags);
                    }
                    BitmapData data = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    var copy = new int[bmp.Width * bmp.Height];
                    Marshal.Copy(data.Scan0, copy, 0, copy.Length);
                    bmp.UnlockBits(data);
                    double ink = 0;
                    foreach (int v in copy) ink += Distance(Color.FromArgb(v), Color.White) / 255.0;
                    return ink;
                }
            }
        }
    }
}
