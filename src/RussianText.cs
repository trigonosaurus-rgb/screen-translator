using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ScreenTranslator
{
    /// <summary>Находит на экране слова, которые уже написаны по-русски: их переводить не нужно.</summary>
    static class RussianText
    {
        // Как выглядят русские буквы, если прочитать их латиницей.
        const string Cyrillic = "авгдеёзиклмнопрстухьбч";
        const string Latin =    "abrgee3ukjmhonpctyxb64";

        // Эти буквы ни на что латинское не похожи: в английском слове движок их не увидит.
        static readonly char[] OnlyRussian = "йжщъыэюяцфл".ToCharArray();

        // Заглавная или цифра посреди слова, знаки внутри слова: настоящие английские слова так не выглядят.
        static readonly Regex Garbage = new Regex(@"\p{Ll}\p{Lu}|\p{L}\d|\d\p{L}|\p{L}[^\p{L}\d\s'’.-]\p{L}");

        public static void Mark(List<List<Word>> lines, List<List<Word>> russianLines)
        {
            List<Word> russian = russianLines.SelectMany(l => l).ToList();
            foreach (Word w in lines.SelectMany(l => l))
            {
                string reading = string.Concat(russian.Where(r => SamePlace(r, w)).OrderBy(r => r.Box.Left).Select(r => r.Text));
                w.IsRussian = IsRussian(reading, w.Text);
            }
        }

        /// <summary>Строка считается русской, если русские в ней хотя бы 60 % букв.</summary>
        public static bool IsRussianLine(List<Word> line)
        {
            int all = line.Sum(w => w.Text.Count(char.IsLetterOrDigit));
            int russian = line.Where(w => w.IsRussian).Sum(w => w.Text.Count(char.IsLetterOrDigit));
            return russian > 0 && russian >= 0.6 * all;
        }

        static bool SamePlace(Word a, Word b)
        {
            float x = (a.Box.Left + a.Box.Right) / 2, y = (a.Box.Top + a.Box.Bottom) / 2;
            return x >= b.Box.Left && x <= b.Box.Right && y >= b.Box.Top && y <= b.Box.Bottom;
        }

        static bool IsRussian(string russianReading, string englishReading)
        {
            string ru = Letters(russianReading), en = Letters(englishReading);
            if (!ru.Any(char.IsLetter) || ru.Any(c => char.IsLetter(c) && (c < 'а' || c > 'ё'))) return false;
            if (Garbage.IsMatch(englishReading) || ru.IndexOfAny(OnlyRussian) >= 0) return true;
            // Русский движок тоже ошибается: «can» для него «сап». Если обе версии — одни и те же очертания,
            // верим английской: лишний раз перевести безопаснее, чем пропустить английское слово.
            string shape = new string(ru.Select(ToLatin).ToArray());
            return Similarity(shape, en) < 0.5 && Similarity(shape.Replace('t', 'm'), en) < 0.5;
        }

        static string Letters(string s)
        {
            return new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        }

        static char ToLatin(char c)
        {
            int i = Cyrillic.IndexOf(c);
            return c == 'т' ? 't' : i < 0 ? '?' : Latin[i];
        }

        static double Similarity(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return 1.0 - (double)d[a.Length, b.Length] / Math.Max(1, Math.Max(a.Length, b.Length));
        }
    }
}
