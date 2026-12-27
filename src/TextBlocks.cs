using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenTranslator
{
    /// <summary>Абзац, подпись или кнопка: то, что переводится и рисуется как одно целое.</summary>
    class TextBlock
    {
        public List<List<Word>> Lines = new List<List<Word>>();
        public string Text;
        public string Translation;

        public RectangleF LineBox(int i)
        {
            return TextBlocks.Union(Lines[i]);
        }

        public RectangleF Bounds
        {
            get
            {
                RectangleF r = LineBox(0);
                for (int i = 1; i < Lines.Count; i++) r = RectangleF.Union(r, LineBox(i));
                return r;
            }
        }
    }

    /// <summary>
    /// Собирает строки распознавания в абзацы. Без этого переводчик получал бы обрывки фраз,
    /// а пункты меню, наоборот, слипались бы в одно предложение.
    /// </summary>
    static class TextBlocks
    {
        static readonly Regex Shortcut = new Regex(@"^(Ctrl|Alt|Shift|Win)\s*\+", RegexOptions.IgnoreCase);

        public static RectangleF Union(List<Word> words)
        {
            RectangleF r = words[0].Box;
            for (int i = 1; i < words.Count; i++) r = RectangleF.Union(r, words[i].Box);
            return r;
        }

        /// <summary>
        /// Размер шрифта по высоте букв: «nose» ниже, чем «Type», хотя шрифт один,
        /// поэтому учитываем, есть ли в строке высокие буквы и буквы с хвостиком.
        /// </summary>
        public static float FontSize(List<Word> line)
        {
            // Минус пиксель: рамка распознавания захватывает сглаженный край букв.
            return Math.Max(1f, Union(line).Height - 1) / (AboveBaseline(line) + (HasDescender(line) ? 0.21f : 0f));
        }

        public static float AboveBaseline(List<Word> line)
        {
            return line.Any(w => w.Text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhklti/()[]|!?%&".IndexOf(c) >= 0)) ? 0.72f : 0.52f;
        }

        static bool HasDescender(List<Word> line)
        {
            return line.Any(w => w.Text.Any(c => "gjpqy,;()[]|/Q".IndexOf(c) >= 0));
        }

        public static List<TextBlock> Build(List<List<Word>> ocrLines)
        {
            // Маркер списка («•», «1.») не переводим и не закрашиваем: он остаётся на экране, а строка начинает новый пункт.
            var items = new HashSet<List<Word>>();
            foreach (List<Word> line in ocrLines)
            {
                line.Sort((a, b) => a.Box.Left.CompareTo(b.Box.Left));
                if (!StartsWithBullet(line)) continue;
                line.RemoveAt(0);
                items.Add(line);
            }

            List<List<Word>> lines = ocrLines.SelectMany(l => SplitByGaps(l, items))
                .Where(l => !RussianText.IsRussianLine(l))
                .OrderBy(l => Union(l).Top).ToList();

            // 1. Столбики: строки одна под другой, одного размера, с общим краем или центром.
            var stacks = new List<List<List<Word>>>();
            foreach (List<Word> line in lines)
            {
                List<List<Word>> best = null;
                float bestGap = float.MaxValue;
                foreach (List<List<Word>> stack in stacks)
                {
                    float gap;
                    if (Continues(stack, line, out gap) && gap < bestGap)
                    {
                        best = stack;
                        bestGap = gap;
                    }
                }
                if (best == null || items.Contains(line))
                {
                    stacks.Add(new List<List<Word>> { line });
                    continue;
                }
                // Строка стоит к последней заметно ближе, чем та к предыдущей: последняя была началом
                // нового абзаца (например, столбик начался с заголовка).
                int n = best.Count;
                if (n > 1 && bestGap < Baseline(best[n - 1]) - Baseline(best[n - 2]) - 0.25f * FontSize(line))
                {
                    List<Word> head = best[n - 1];
                    best.RemoveAt(n - 1);
                    best = new List<List<Word>> { head };
                    stacks.Add(best);
                }
                best.Add(line);
            }

            // 2. Столбик — это либо абзац, либо список отдельных пунктов.
            var blocks = new List<TextBlock>();
            foreach (List<List<Word>> stack in stacks) blocks.AddRange(SplitStack(stack));

            foreach (TextBlock b in blocks) b.Text = JoinLines(b.Lines);
            return blocks.Where(b => b.Text.Count(char.IsLetter) >= 2 && !Shortcut.IsMatch(b.Text))
                .OrderBy(b => b.Bounds.Top).ThenBy(b => b.Bounds.Left).ToList();
        }

        /// <summary>Движок иногда склеивает соседние колонки в одну строку: режем по широким пробелам.</summary>
        static IEnumerable<List<Word>> SplitByGaps(List<Word> line, HashSet<List<Word>> items)
        {
            float size = FontSize(line);
            var part = new List<Word>();
            bool item = items.Contains(line);
            foreach (Word w in line)
            {
                if (part.Count > 0 && w.Box.Left - part[part.Count - 1].Box.Right > 0.85f * size)
                {
                    if (item) items.Add(part);
                    item = false;
                    yield return part;
                    part = new List<Word>();
                }
                part.Add(w);
            }
            if (item) items.Add(part);
            if (part.Count > 0) yield return part;
        }

        static bool Continues(List<List<Word>> stack, List<Word> line, out float gap)
        {
            List<Word> last = stack[stack.Count - 1];
            RectangleF a = Union(last), b = Union(line);
            float sizeA = FontSize(last), sizeB = FontSize(line), size = Math.Max(sizeA, sizeB);

            float pitch = Baseline(line) - Baseline(last);
            gap = pitch;
            if (Math.Abs(sizeA - sizeB) > 0.22f * size) return false;
            if (pitch < 0.8f * size || pitch > 1.8f * size) return false;

            // Межстрочный шаг внутри абзаца постоянный: заметно больший отступ начинает новый абзац.
            if (stack.Count > 1)
            {
                float usual = Baseline(last) - Baseline(stack[stack.Count - 2]);
                if (pitch - usual > 0.25f * size) return false;
            }

            bool sameLeft = Math.Abs(a.Left - b.Left) < 0.8f * size;
            bool sameCenter = Math.Abs((a.Left + a.Right) - (b.Left + b.Right)) / 2 < 0.6f * size;
            bool overlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 0;
            return overlap && (sameLeft || sameCenter);
        }

        /// <summary>Линия, на которой стоят буквы: низ рамки без хвостиков у «g», «p», «y».</summary>
        public static float Baseline(List<Word> line)
        {
            return Union(line).Bottom - 0.5f - (HasDescender(line) ? 0.21f * FontSize(line) : 0);
        }

        static IEnumerable<TextBlock> SplitStack(List<List<Word>> stack)
        {
            float right = stack.Max(l => Union(l).Width);
            int n = stack.Count;

            // Строка «полная», если первое слово следующей строки в неё уже не влезло бы.
            // В абзаце полные почти все строки, кроме последней; в меню и списках — почти ни одной.
            var full = new bool[n];
            int fullCount = 0;
            for (int i = 0; i < n - 1; i++)
            {
                float size = FontSize(stack[i]);
                float next = stack[i + 1][0].Box.Width;
                full[i] = Union(stack[i]).Width + 0.25f * size + next > right - 0.6f * size;
                if (full[i]) fullCount++;
            }
            bool isList = n > 2 && fullCount * 2 < n - 1 || n > 1 && stack.All(LooksLikeLabel);

            var block = new TextBlock();
            for (int i = 0; i < n; i++)
            {
                block.Lines.Add(stack[i]);
                if (i == n - 1) break;
                bool flows = StartsLower(stack[i + 1]) && !isList;
                if (isList || !(full[i] || flows) || StartsWithTag(stack[i + 1]))
                {
                    yield return block;
                    block = new TextBlock();
                }
            }
            yield return block;
        }

        /// <summary>Короткая строка с большой буквы без точки в конце: похоже на пункт меню, а не на часть фразы.</summary>
        static bool LooksLikeLabel(List<Word> line)
        {
            string end = line[line.Count - 1].Text;
            return line.Count <= 3 && !StartsLower(line) && ".,;:!?".IndexOf(end[end.Length - 1]) < 0;
        }

        static bool StartsLower(List<Word> line)
        {
            return char.IsLower(line[0].Text[0]);
        }

        /// <summary>«error:», «hint:», «Note:» — строка журнала или отдельная пометка.</summary>
        static bool StartsWithTag(List<Word> line)
        {
            return line.Count > 1 && line[0].Text.Length > 2 && line[0].Text.EndsWith(":");
        }

        static bool StartsWithBullet(List<Word> line)
        {
            string t = line[0].Text;
            if (line.Count < 2) return false;
            if (t.Length == 1 && "•·-–—*▪◦●○".IndexOf(t[0]) >= 0) return true;
            return t.Length <= 3 && t.Length >= 2 && char.IsDigit(t[0]) && (t.EndsWith(".") || t.EndsWith(")"));
        }

        static string JoinLines(List<List<Word>> lines)
        {
            var sb = new StringBuilder();
            foreach (List<Word> line in lines)
            {
                string text = string.Join(" ", line.Select(w => w.Text));
                bool hyphen = sb.Length > 1 && sb[sb.Length - 1] == '-' && char.IsLetter(sb[sb.Length - 2]) && char.IsLower(text[0]);
                // Дефис оставляем: перенос это или составное слово («well-known»), по контексту решит модель.
                if (sb.Length > 0 && !hyphen) sb.Append(' ');
                sb.Append(text);
            }
            return sb.ToString();
        }
    }
}
