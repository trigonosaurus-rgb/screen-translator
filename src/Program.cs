using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("Переводчик экрана")]
[assembly: AssemblyProduct("Переводчик экрана")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace ScreenTranslator
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length >= 3 && args[0] == "--image") return TranslateFile(args);

            int showSettings = Native.RegisterWindowMessage("ScreenTranslator.ShowSettings");
            bool first;
            using (new Mutex(true, "ScreenTranslator.SingleInstance", out first))
            {
                if (!first)
                {
                    // Уже запущен: просим работающую копию открыть настройки.
                    Native.PostMessage(Native.HWND_BROADCAST, showSettings, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var tray = new TrayApp(showSettings)) Application.Run(tray);
                return 0;
            }
        }

        public static Icon LoadIcon(Size size)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                return new Icon(s, size);
        }

        /// <summary>
        /// Режим для проверки без экрана: --image вход.png выход.png [x y ширина высота].
        /// Рядом с результатом пишет .txt с найденными абзацами и переводом.
        /// </summary>
        static int TranslateFile(string[] args)
        {
            List<TextBlock> blocks = null;
            string error = "", timing = "";
            try
            {
                using (var file = new Bitmap(args[1]))
                using (var scene = file.Clone(new Rectangle(Point.Empty, file.Size), PixelFormat.Format32bppRgb))
                {
                    scene.SetResolution(96, 96);
                    var all = new Rectangle(Point.Empty, scene.Size);
                    Rectangle region = args.Length >= 7
                        ? Rectangle.Intersect(all, new Rectangle(int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5]), int.Parse(args[6])))
                        : all;
                    AppSettings settings = AppSettings.Load();
                    Stopwatch clock = Stopwatch.StartNew();
                    Task.Run(async () =>
                    {
                        blocks = TextBlocks.Build(await ScreenOcr.ReadAsync(scene, region, settings));
                        timing = "распознавание " + clock.ElapsedMilliseconds + " мс";
                        clock.Restart();
                        if (blocks.Count == 0) return;
                        string first = null;
                        string model = await GeminiTranslator.TranslateAsync(blocks, settings,
                            () => first = first ?? clock.ElapsedMilliseconds + " мс", CancellationToken.None);
                        timing += ", первый абзац " + first + ", весь перевод " + clock.ElapsedMilliseconds + " мс, модель " + model;
                    }).GetAwaiter().GetResult();
                    using (PaintedResult r = new Painter(scene, region, all, blocks).Paint())
                    using (Graphics g = Graphics.FromImage(scene))
                    {
                        g.DrawImage(r.Translated, r.Bounds, new Rectangle(Point.Empty, r.Bounds.Size), GraphicsUnit.Pixel);
                        scene.Save(args[2], ImageFormat.Png);
                    }
                }
            }
            catch (Exception e)
            {
                error = "ОШИБКА: " + (e is UserError ? e.Message : e.ToString()) + Environment.NewLine;
            }
            string text = blocks == null ? "" : string.Join(Environment.NewLine,
                blocks.Select(b => Rectangle.Round(b.Bounds) + " [" + b.Lines.Count + "] " + b.Text + " => " + b.Translation));
            File.WriteAllText(Path.ChangeExtension(args[2], ".txt"), error + timing + Environment.NewLine + text, new UTF8Encoding(false));
            return error.Length == 0 ? 0 : 1;
        }
    }

    /// <summary>Значок в трее, глобальное сочетание клавиш и запуск перевода.</summary>
    class TrayApp : ApplicationContext
    {
        const int HotkeyId = 1;

        readonly NotifyIcon icon;
        readonly MessageWindow window;
        readonly List<ResultWindow> results = new List<ResultWindow>();
        readonly ToolStripItem translateItem;
        AppSettings settings = AppSettings.Load();
        SelectionOverlay overlay;
        SettingsForm settingsForm;

        public TrayApp(int showSettingsMessage)
        {
            window = new MessageWindow(showSettingsMessage);
            window.HotkeyPressed += StartSelection;
            window.SettingsRequested += OpenSettings;

            var menu = new ContextMenuStrip();
            translateItem = menu.Items.Add("", null, delegate { StartSelection(); });
            menu.Items.Add("Настройки…", null, delegate { OpenSettings(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate { ExitThread(); });
            icon = new NotifyIcon
            {
                Icon = Program.LoadIcon(SystemInformation.SmallIconSize),
                ContextMenuStrip = menu,
                Visible = true
            };
            icon.DoubleClick += delegate { OpenSettings(); };

            bool hotkeyOk = Register(settings);
            UpdateTexts();
            if (!hotkeyOk)
                icon.ShowBalloonTip(8000, "Переводчик экрана", "Сочетание " + Hotkey + " занято другой программой. Выберите другое в настройках.", ToolTipIcon.Warning);
            if (settings.GetApiKey().Length == 0 || !hotkeyOk) OpenSettings();
        }

        string Hotkey
        {
            get { return AppSettings.DescribeHotkey(settings.HotkeyModifiers, settings.HotkeyKey); }
        }

        void UpdateTexts()
        {
            icon.Text = "Переводчик экрана (" + Hotkey + ")";
            translateItem.Text = "Перевести область (" + Hotkey + ")";
        }

        bool Register(AppSettings s)
        {
            Native.UnregisterHotKey(window.Handle, HotkeyId);
            return Native.RegisterHotKey(window.Handle, HotkeyId, s.HotkeyModifiers | Native.MOD_NOREPEAT, s.HotkeyKey);
        }

        void StartSelection()
        {
            if (overlay != null) return;
            IntPtr previous = Native.GetForegroundWindow();
            foreach (ResultWindow r in results.ToArray())
                if (!r.Pinned) r.Close();
            Native.DwmFlush(); // ждём, пока старый перевод исчезнет с экрана, чтобы он не попал на снимок

            AppSettings current = settings;
            Rectangle screen = SystemInformation.VirtualScreen;
            var shot = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppRgb);
            try
            {
                using (Graphics g = Graphics.FromImage(shot)) g.CopyFromScreen(screen.Location, Point.Empty, screen.Size);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                shot.Dispose(); // экран заблокирован или показывает запрос прав администратора
                return;
            }
            GeminiTranslator.WarmUp(current);

            overlay = new SelectionOverlay(shot, screen);
            overlay.Finished += region =>
            {
                if (region.IsEmpty)
                {
                    shot.Dispose();
                    return;
                }
                var result = new ResultWindow(shot, region, screen.Location, current, previous);
                results.Add(result);
                result.SettingsRequested += OpenSettings;
                result.FormClosed += delegate
                {
                    results.Remove(result);
                    GC.Collect(); // снимки экрана — десятки мегабайт, возвращаем их сразу
                };
                result.Show();
            };
            overlay.FormClosed += delegate { overlay = null; };
            overlay.Show();
        }

        void OpenSettings()
        {
            if (settingsForm != null)
            {
                settingsForm.Activate();
                return;
            }
            settingsForm = new SettingsForm(settings);
            // Пока выбирают новое сочетание, старое отключаем, иначе оно сработает прямо в поле ввода.
            settingsForm.HotkeyInput.Enter += delegate { Native.UnregisterHotKey(window.Handle, HotkeyId); };
            settingsForm.HotkeyInput.Leave += delegate { Register(settings); };
            settingsForm.ApplySettings = updated =>
            {
                if (!Register(updated))
                {
                    Register(settings);
                    return false;
                }
                updated.Save();
                settings = updated;
                UpdateTexts();
                return true;
            };
            settingsForm.FormClosed += delegate
            {
                settingsForm = null;
                Register(settings);
            };
            settingsForm.Show();
            settingsForm.Activate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Native.UnregisterHotKey(window.Handle, HotkeyId);
                icon.Visible = false;
                icon.Dispose();
                window.DestroyHandle();
            }
            base.Dispose(disposing);
        }

        /// <summary>Невидимое окно: Windows присылает сюда нажатия сочетания клавиш.</summary>
        class MessageWindow : NativeWindow
        {
            readonly int showSettingsMessage;
            public event Action HotkeyPressed;
            public event Action SettingsRequested;

            public MessageWindow(int showSettingsMessage)
            {
                this.showSettingsMessage = showSettingsMessage;
                CreateHandle(new CreateParams());
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_HOTKEY) HotkeyPressed();
                else if (m.Msg == showSettingsMessage) SettingsRequested();
                base.WndProc(ref m);
            }
        }
    }
}
