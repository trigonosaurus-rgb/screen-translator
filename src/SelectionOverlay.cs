using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace ScreenTranslator
{
    static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(64, 156, 255);
    }

    /// <summary>Окно без рамки, которое живёт в физических пикселях и не масштабируется при переходе между мониторами.</summary>
    class PixelWindow : Form
    {
        public PixelWindow()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Opaque, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: не показывать в Alt+Tab
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DisableTransitions(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_DPICHANGED)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        /// <summary>Ставит окно ровно на эти пиксели рабочего стола.</summary>
        protected void PlaceAt(Rectangle r)
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, r.X, r.Y, r.Width, r.Height, Native.SWP_NOACTIVATE);
        }
    }

    /// <summary>Затемнённый снимок всех экранов, на котором мышкой выделяют область (как в «Ножницах»).</summary>
    class SelectionOverlay : PixelWindow
    {
        readonly Rectangle screen;
        readonly Bitmap shot;
        readonly Bitmap dimmed;
        Point start;
        Rectangle selection;
        bool dragging;

        /// <summary>Выделенная область в координатах снимка; пустая, если пользователь передумал.</summary>
        public event Action<Rectangle> Finished;

        public SelectionOverlay(Bitmap shot, Rectangle screen)
        {
            this.shot = shot;
            this.screen = screen;
            Bounds = screen;
            Cursor = Cursors.Cross;
            Text = "Выделите область для перевода";

            dimmed = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(dimmed))
            using (var shade = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
            {
                var all = new Rectangle(Point.Empty, shot.Size);
                g.DrawImage(shot, all, all, GraphicsUnit.Pixel);
                g.FillRectangle(shade, all);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            PlaceAt(screen);
            Native.SetForegroundWindow(Handle);
            Activate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle clip = e.ClipRectangle;
            e.Graphics.DrawImage(dimmed, clip, clip, GraphicsUnit.Pixel);
            if (selection.Width < 1 || selection.Height < 1) return;
            e.Graphics.DrawImage(shot, selection, selection, GraphicsUnit.Pixel);
            using (var pen = new Pen(Theme.Accent))
                e.Graphics.DrawRectangle(pen, selection.X - 1, selection.Y - 1, selection.Width + 1, selection.Height + 1);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                start = e.Location;
            }
            else
            {
                Finish(Rectangle.Empty);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            Rectangle old = selection;
            selection = Rectangle.FromLTRB(
                Math.Min(start.X, e.X), Math.Min(start.Y, e.Y),
                Math.Max(start.X, e.X), Math.Max(start.Y, e.Y));
            selection.Intersect(new Rectangle(Point.Empty, shot.Size));
            Rectangle dirty = old.IsEmpty ? selection : Rectangle.Union(old, selection);
            dirty.Inflate(3, 3);
            Invalidate(dirty);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left) return;
            dragging = false;
            Finish(selection.Width >= 8 && selection.Height >= 8 ? selection : Rectangle.Empty);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Finish(Rectangle.Empty);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Finish(Rectangle.Empty); // Alt+Tab, меню «Пуск» и т. п.
        }

        void Finish(Rectangle region)
        {
            Action<Rectangle> handler = Finished;
            Finished = null;
            if (handler == null) return;
            handler(region);
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) dimmed.Dispose();
            base.Dispose(disposing);
        }
    }
}
