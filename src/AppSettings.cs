using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ScreenTranslator
{
    /// <summary>
    /// Настройки. Лежат в settings.json рядом с exe.
    /// Ключ API зашифрован средствами Windows (DPAPI): прочитать его может только этот пользователь на этом компьютере.
    /// </summary>
    class AppSettings
    {
        public const string BestModel = "gemini-helium";
        public const string FastModel = "gemini-3.1-flash-lite";
        const int CurrentVersion = 2;
        public const string DefaultEndpoint = "https://generativelanguage.googleapis.com";

        // Эти поля попадают в settings.json как есть.
        public int Version { get; set; }
        public string EncryptedKey { get; set; }
        public string Model { get; set; }
        public string Endpoint { get; set; }
        public string TargetLanguage { get; set; }
        public string OcrLanguage { get; set; }
        public int HotkeyModifiers { get; set; }
        public int HotkeyKey { get; set; }

        public AppSettings()
        {
            EncryptedKey = "";
            Model = BestModel;
            Endpoint = DefaultEndpoint;
            TargetLanguage = "Russian";
            OcrLanguage = "en-US";
            HotkeyModifiers = Native.MOD_WIN | Native.MOD_SHIFT;
            HotkeyKey = (int)Keys.Z;
        }

        static string FilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"); }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = new JavaScriptSerializer().Deserialize<AppSettings>(File.ReadAllText(FilePath, Encoding.UTF8));
                    if (loaded != null)
                    {
                        // В первой версии по умолчанию стояла gemini-3.5-flash-lite: она чаще перегружена и хуже переводит.
                        if (loaded.Version < 2 && loaded.Model == "gemini-3.5-flash-lite") loaded.Model = BestModel;
                        return loaded;
                    }
                }
            }
            catch (Exception)
            {
                // Файл испорчен: начинаем с настроек по умолчанию, окно настроек предложит ввести ключ.
            }
            return new AppSettings();
        }

        public void Save()
        {
            Version = CurrentVersion;
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
        }

        /// <summary>Кто выручает, если основная модель перегружена или молчит.</summary>
        public string BackupModel
        {
            get { return Model == FastModel ? BestModel : FastModel; }
        }

        public string GetApiKey()
        {
            if (string.IsNullOrEmpty(EncryptedKey)) return "";
            try
            {
                byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(EncryptedKey), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch (Exception)
            {
                return ""; // Файл перенесли с другого компьютера: ключ придётся ввести заново.
            }
        }

        public void SetApiKey(string key)
        {
            EncryptedKey = string.IsNullOrEmpty(key)
                ? ""
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        }

        public AppSettings Clone()
        {
            return (AppSettings)MemberwiseClone();
        }

        public static string DescribeHotkey(int modifiers, int key)
        {
            var parts = new List<string>();
            if ((modifiers & Native.MOD_WIN) != 0) parts.Add("Win");
            if ((modifiers & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((modifiers & Native.MOD_ALT) != 0) parts.Add("Alt");
            if ((modifiers & Native.MOD_SHIFT) != 0) parts.Add("Shift");
            if (key != 0)
            {
                string name = ((Keys)key).ToString();
                if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1])) name = name.Substring(1);
                parts.Add(name);
            }
            return string.Join(" + ", parts);
        }
    }

    /// <summary>Запуск вместе с Windows: запись в стандартном разделе реестра текущего пользователя.</summary>
    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "ScreenTranslator";

        static string Command
        {
            get { return "\"" + Application.ExecutablePath + "\""; }
        }

        public static bool IsEnabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && string.Equals(key.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command);
                else key.DeleteValue(ValueName, false);
            }
        }
    }
}
