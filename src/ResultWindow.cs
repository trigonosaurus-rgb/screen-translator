using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace ScreenTranslator
{
    /// <summary>
    /// Окошко ровно на месте выделенной области: сначала показывает её же с бегущей полоской,
    /// затем тот же кусок экрана с русским текстом. Esc или щелчок закрывают его.
    /// </summary>
    class ResultWindow : PixelWindow
    {
        const TextFormatFlags MessageFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

        readonly Bitmap shot;            // снимок всех экранов, освобождается после отрисовки перевода
        readonly Rectangle region;       // выделение в координатах снимка
        readonly Rectangle place;        // оно же на рабочем столе
        readonly Point origin;           // левый верхний угол снимка на рабочем столе
        readonly AppSettings settings;
        readonly IntPtr previousWindow;
        readonly CancellationTokenSource cancel = new CancellationTokenSource();
        readonly Timer animation = new Timer { Interval = 33 };
        readonly Font messageFont;
        readonly Bitmap crop;

        PaintedResult result;
        List<TextBlock> blocks;
        string message;
        bool messageOpensSettings;
        bool showOriginal;
        bool closing;
        bool done;
        int tick;

        public event Action SettingsRequested;

        /// <summary>Окно остаётся на экране, пока его не закроют явно.</summary>
        public bool Pinned { get; private set; }

        public ResultWindow(Bitmap shot, Rectangle region, Point origin, AppSettings settings, IntPtr previousWindow)
        {
            this.shot = shot;
            this.region = region;
            this.origin = origin;
            this.settings = settings;
            this.previousWindow = previousWindow;
            place = region;
            place.Offset(origin);

            Text = "Перевод области";
            Bounds = place;
            crop = shot.Clone(region, PixelFormat.Format32bppRgb);
            messageFont = new Font("Segoe UI", Math.Max(14f, Screen.FromRectangle(place).Bounds.Height / 68f), GraphicsUnit.Pixel);
            ContextMenuStrip = BuildMenu();
            animation.Tick += delegate
            {
                tick++;
                Invalidate(new Rectangle(0, 0, Width, 4));
            };
        }

        ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip();
            ToolStripItem copy = menu.Items.Add("Копировать перевод (Ctrl+C)", null, delegate { Copy(b => b.Translation); });
            ToolStripItem copySource = menu.Items.Add("Копировать оригинал", null, delegate { Copy(b => b.Text); });
            var pin = new ToolStripMenuItem("Не закрывать при щелчке в другом месте");
            pin.Click += delegate { Pinned = !Pinned; };
            menu.Items.Add(pin);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Закрыть (Esc)", null, delegate { CloseByUser(); });
            menu.Opening += delegate
            {
                copy.Enabled = copySource.Enabled = result != null;
                pin.Checked = Pinned;
            };
            return menu;
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            PlaceAt(place);
            Native.SetForegroundWindow(Handle);
            Activate();
            animation.Start();

            string error = null;
            try
            {
                var progress = new Progress<PaintedResult>(ShowResult);
                ShowResult(await Task.Run(() => TranslateAsync(progress)));
                done = true;
                animation.Stop();
                Invalidate();
            }
            catch (OperationCanceledException)
            {
                // Окно закрыли, не дождавшись перевода.
            }
            catch (UserError ex)
            {
                error = ex.Message;
                messageOpensSettings = ex.OpenSettings;
            }
            catch (Exception ex)
            {
                error = "Не получилось перевести: " + ex.Message;
            }
            finally
            {
                shot.Dispose();
            }
            if (error != null && !closing) ShowMessage(error);
        }

        async Task<PaintedResult> TranslateAsync(IProgress<PaintedResult> progress)
        {
            List<List<Word>> lines = await ScreenOcr.ReadAsync(shot, region, settings).ConfigureAwait(false);
            blocks = TextBlocks.Build(lines);
            if (blocks.Count == 0)
                throw new UserError(lines.Any(RussianText.IsRussianLine) ? "Здесь уже всё на русском." : "В этой области не нашлось текста.");

            Rectangle monitor = Screen.FromRectangle(place).Bounds;
            monitor.Offset(-origin.X, -origin.Y);
            var painter = new Painter(shot, region, Rectangle.Union(monitor, region), blocks);

            // Готовые абзацы показываем сразу, но не чаще пяти раз в секунду.
            Stopwatch sinceLast = Stopwatch.StartNew();
            await GeminiTranslator.TranslateAsync(blocks, settings, delegate
            {
                if (sinceLast.ElapsedMilliseconds < 200) return;
                progress.Report(painter.Paint());
                sinceLast.Restart();
            }, cancel.Token).ConfigureAwait(false);
            return painter.Paint();
        }

        void ShowResult(PaintedResult painted)
        {
            // Промежуточная картинка может прийти после готовой или после закрытия окна.
            if (closing || done || (result != null && painted.Count < result.Count))
            {
                painted.Dispose();
                return;
            }
            PaintedResult old = result;
            result = painted;
            Rectangle target = painted.Bounds;
            target.Offset(origin);
            PlaceAt(target);
            Refresh();
            if (old != null) old.Dispose();
        }

        void ShowMessage(string text)
        {
            animation.Stop();
            message = text;
            Rectangle desktop = Screen.FromRectangle(place).WorkingArea;
            int pad = messageFont.Height / 2;
            Size textSize = TextRenderer.MeasureText(text, messageFont, new Size(messageFont.Height * 20, int.MaxValue), MessageFlags);
            var box = new Rectangle(place.X, place.Y, textSize.Width + 2 * pad, textSize.Height + 2 * pad);
            box.X = Math.Max(desktop.Left, Math.Min(box.X, desktop.Right - box.Width));
            box.Y = Math.Max(desktop.Top, Math.Min(box.Y, desktop.Bottom - box.Height));
            PlaceAt(box);
            Refresh();
        }

        static void DrawExact(Graphics g, Bitmap image)
        {
            var all = new Rectangle(Point.Empty, image.Size);
            g.DrawImage(image, all, all, GraphicsUnit.Pixel);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (message != null)
            {
                g.Clear(Color.FromArgb(32, 33, 36));
                int pad = messageFont.Height / 2;
                TextRenderer.DrawText(g, message, messageFont, Rectangle.Inflate(ClientRectangle, -pad, -pad), Color.White, MessageFlags);
            }
            else
            {
                DrawExact(g, result == null ? crop : showOriginal ? result.Original : result.Translated);
            }
            if (message == null && !done)
            {
                int run = Math.Max(40, Width / 4);
                int x = tick * Math.Max(6, Width / 40) % (Width + run) - run;
                using (var brush = new SolidBrush(Theme.Accent)) g.FillRectangle(brush, x, 0, run, 4);
            }
            using (var pen = new Pen(Theme.Accent)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) CloseByUser();
            else if (e.KeyCode == Keys.Space) ShowOriginal(true);
            else if (e.Control && e.KeyCode == Keys.C) Copy(b => b.Translation);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) ShowOriginal(false);
        }

        void ShowOriginal(bool on)
        {
            if (showOriginal == on) return;
            showOriginal = on;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            bool openSettings = messageOpensSettings;
            CloseByUser();
            if (openSettings && SettingsRequested != null) SettingsRequested();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!Pinned && !ContextMenuStrip.Visible && !closing) Close();
        }

        void Copy(Func<TextBlock, string> text)
        {
            if (result == null) return;
            string all = string.Join(Environment.NewLine, blocks.Select(b => text(b) ?? b.Text));
            try
            {
                Clipboard.SetDataObject(all, true, 5, 50);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // Буфер обмена занят другой программой: пользователь нажмёт ещё раз.
            }
        }

        /// <summary>Закрыть и вернуть фокус туда, где пользователь работал.</summary>
        void CloseByUser()
        {
            if (closing) return;
            closing = true;
            Native.SetForegroundWindow(previousWindow);
            Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closing = true;
            cancel.Cancel();
            animation.Dispose();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                crop.Dispose();
                messageFont.Dispose();
                if (result != null) result.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
