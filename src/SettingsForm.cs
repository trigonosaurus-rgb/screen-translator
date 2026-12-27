using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ScreenTranslator
{
    class SettingsForm : Form
    {
        const string KeyPage = "https://aistudio.google.com/apikey";

        readonly AppSettings settings;
        readonly TextBox keyBox = new TextBox { UseSystemPasswordChar = true, Width = 340 };
        readonly ComboBox modelBox = new ComboBox { Width = 340 };
        readonly HotkeyBox hotkeyBox = new HotkeyBox { Width = 340 };
        readonly CheckBox autostartBox = new CheckBox { Text = "Запускать вместе с Windows", AutoSize = true };
        readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(3, 10, 3, 10) };
        readonly Button testButton = new Button { Text = "Проверить перевод", AutoSize = true };

        /// <summary>Включает новое сочетание клавиш и сохраняет настройки; false — сочетание занято другой программой.</summary>
        public Func<AppSettings, bool> ApplySettings;

        public HotkeyBox HotkeyInput
        {
            get { return hotkeyBox; }
        }

        public SettingsForm(AppSettings current)
        {
            settings = current.Clone();
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9f);
            Text = "Переводчик экрана — настройки";
            Icon = Program.LoadIcon(SystemInformation.IconSize);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(14);

            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
            AddRow(grid, "Ключ Gemini API", keyBox);
            var link = new LinkLabel { Text = "Получить бесплатный ключ в Google AI Studio", AutoSize = true };
            link.LinkClicked += delegate { Process.Start(KeyPage); };
            AddRow(grid, "", link);
            AddRow(grid, "Модель", modelBox);
            AddRow(grid, "Сочетание клавиш", hotkeyBox);
            AddRow(grid, "", autostartBox);
            grid.Controls.Add(status);
            grid.SetColumnSpan(status, 2);

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var cancelButton = new Button { Text = "Отмена", AutoSize = true };
            var saveButton = new Button { Text = "Сохранить", AutoSize = true };
            cancelButton.Click += delegate { Close(); };
            saveButton.Click += delegate { Save(); };
            testButton.Click += delegate { Test(); };
            buttons.Controls.AddRange(new Control[] { cancelButton, saveButton, testButton });
            grid.Controls.Add(buttons);
            grid.SetColumnSpan(buttons, 2);
            Controls.Add(grid);
            AcceptButton = saveButton;
            CancelButton = cancelButton;

            keyBox.Text = settings.GetApiKey();
            modelBox.Items.Add("Точнее: " + AppSettings.BestModel);
            modelBox.Items.Add("Быстрее: " + AppSettings.FastModel);
            string known = modelBox.Items.Cast<string>().FirstOrDefault(x => x.EndsWith(" " + settings.Model));
            modelBox.Text = known ?? settings.Model;
            hotkeyBox.Set(settings.HotkeyModifiers, settings.HotkeyKey);
            autostartBox.Checked = Autostart.IsEnabled;
            Say("На бесплатном уровне Google может использовать переведённые тексты для улучшения своих продуктов. Не переводите так пароли и личные документы.", SystemColors.GrayText);
            ResumeLayout(true);
        }

        static void AddRow(TableLayoutPanel grid, string caption, Control control)
        {
            control.Margin = new Padding(3, 4, 3, 4);
            grid.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 4, 12, 4) });
            grid.Controls.Add(control);
        }

        void Say(string text, Color color)
        {
            status.ForeColor = color;
            status.Text = text;
        }

        void ReadFields()
        {
            settings.SetApiKey(keyBox.Text.Trim());
            // Можно выбрать из списка («Точнее: имя») или вписать имя любой модели.
            string model = modelBox.Text.Trim().Split(' ').Last();
            settings.Model = model.Length == 0 ? AppSettings.BestModel : model;
            settings.HotkeyModifiers = hotkeyBox.Modifiers;
            settings.HotkeyKey = hotkeyBox.Key;
        }

        async void Test()
        {
            ReadFields();
            testButton.Enabled = false;
            Say("Проверяю…", SystemColors.ControlText);
            try
            {
                var sample = new TextBlock { Text = "It works! You're all set." };
                Stopwatch clock = Stopwatch.StartNew();
                AppSettings copy = settings.Clone();
                string model = await Task.Run(() => GeminiTranslator.TranslateAsync(new[] { sample }, copy, null, CancellationToken.None));
                if (IsDisposed) return;
                Say("Готово за " + (clock.ElapsedMilliseconds / 1000.0).ToString("0.0") + " с: «" + sample.Text + "» → «" + sample.Translation + "»"
                    + (model == copy.Model ? "" : "\nОсновная модель не ответила вовремя, перевела запасная: " + model), Color.Green);
            }
            catch (Exception e)
            {
                if (IsDisposed) return;
                Say(e.Message.Replace(" Нажмите здесь, чтобы открыть настройки.", ""), Color.Firebrick);
            }
            testButton.Enabled = true;
        }

        void Save()
        {
            ReadFields();
            try
            {
                if (!ApplySettings(settings))
                {
                    Say("Сочетание " + AppSettings.DescribeHotkey(settings.HotkeyModifiers, settings.HotkeyKey) + " занято другой программой. Выберите другое.", Color.Firebrick);
                    return;
                }
                if (Autostart.IsEnabled != autostartBox.Checked) Autostart.Set(autostartBox.Checked);
            }
            catch (Exception e)
            {
                Say("Не удалось сохранить: " + e.Message, Color.Firebrick);
                return;
            }
            Close();
        }
    }

    /// <summary>Поле, которое запоминает нажатое сочетание клавиш.</summary>
    class HotkeyBox : TextBox
    {
        public int Modifiers { get; private set; }
        public int Key { get; private set; }

        public HotkeyBox()
        {
            ReadOnly = true;
            BackColor = SystemColors.Window;
            ShortcutsEnabled = false;
        }

        public void Set(int modifiers, int key)
        {
            Modifiers = modifiers;
            Key = key;
            Text = AppSettings.DescribeHotkey(modifiers, key);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Tab || key == Keys.Escape || key == Keys.Enter) return base.ProcessCmdKey(ref msg, keyData);

            int mods = 0;
            if ((keyData & Keys.Control) != 0) mods |= Native.MOD_CONTROL;
            if ((keyData & Keys.Shift) != 0) mods |= Native.MOD_SHIFT;
            if ((keyData & Keys.Alt) != 0) mods |= Native.MOD_ALT;
            if (Native.GetAsyncKeyState((int)Keys.LWin) < 0 || Native.GetAsyncKeyState((int)Keys.RWin) < 0) mods |= Native.MOD_WIN;

            bool modifierOnly = key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin;
            bool functionKey = key >= Keys.F1 && key <= Keys.F24;
            // Обычную букву без Ctrl/Alt/Win назначать нельзя: она перестала бы печататься.
            if (!modifierOnly && (functionKey || (mods & ~Native.MOD_SHIFT) != 0)) Set(mods, (int)key);
            return true;
        }
    }
}
