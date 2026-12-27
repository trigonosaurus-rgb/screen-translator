using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace ScreenTranslator
{
    /// <summary>Слово и его место на снимке экрана.</summary>
    class Word
    {
        public string Text;
        public RectangleF Box;
        public bool IsRussian;
    }

    /// <summary>Распознавание текста встроенным в Windows движком. Работает локально, картинка никуда не уходит.</summary>
    static class ScreenOcr
    {
        const double MaxPixels = 16e6;

        /// <summary>
        /// Возвращает строки слов; координаты — в пикселях снимка <paramref name="scene"/>.
        /// Английский движок читает русские буквы как похожие латинские («русский» → «pyccKHi»), и такая каша сбивает
        /// переводчика. Поэтому то же самое читает русский движок, и по двум версиям видно, какие слова уже на русском.
        /// </summary>
        public static async Task<List<List<Word>>> ReadAsync(Bitmap scene, Rectangle region, AppSettings settings)
        {
            OcrEngine engine = OcrEngine.TryCreateFromLanguage(new Language(settings.OcrLanguage))
                ?? OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null)
                throw new UserError("В Windows нет пакета распознавания для языка " + settings.OcrLanguage + ".");
            bool skipRussian = settings.TargetLanguage == "Russian" && engine.RecognizerLanguage.LanguageTag != "ru";
            OcrEngine russian = skipRussian ? OcrEngine.TryCreateFromLanguage(new Language("ru")) : null;

            // Экранный текст мелкий, а движок точнее на крупном: увеличиваем, насколько позволяют лимиты.
            double scale = 2;
            scale = Math.Min(scale, Math.Sqrt(MaxPixels / ((double)region.Width * region.Height)));
            scale = Math.Min(scale, (double)OcrEngine.MaxImageDimension / (Math.Max(region.Width, region.Height) + 2 * Pad));
            scale = Math.Max(scale, 0.25);

            using (SoftwareBitmap input = Prepare(scene, region, scale))
            {
                Task<OcrResult> main = Wait(engine.RecognizeAsync(input));
                Task<OcrResult> second = russian == null ? null : Wait(russian.RecognizeAsync(input));
                List<List<Word>> lines = ToLines(await main.ConfigureAwait(false), region, scale);
                if (second != null) RussianText.Mark(lines, ToLines(await second.ConfigureAwait(false), region, scale));
                return lines;
            }
        }

        static List<List<Word>> ToLines(OcrResult result, Rectangle region, double scale)
        {
            var lines = new List<List<Word>>();
            foreach (OcrLine line in result.Lines)
            {
                var words = new List<Word>();
                foreach (OcrWord w in line.Words)
                {
                    words.Add(new Word
                    {
                        Text = w.Text,
                        Box = new RectangleF(
                            (float)(region.X + (w.BoundingRect.X - Pad) / scale),
                            (float)(region.Y + (w.BoundingRect.Y - Pad) / scale),
                            (float)(w.BoundingRect.Width / scale),
                            (float)(w.BoundingRect.Height / scale))
                    });
                }
                if (words.Count > 0) lines.Add(words);
            }
            return lines;
        }

        /// <summary>Превращает операцию Windows Runtime в обычный Task (готовый AsTask требует установленного Windows SDK).</summary>
        static Task<T> Wait<T>(IAsyncOperation<T> operation)
        {
            var done = new TaskCompletionSource<T>();
            operation.Completed = (op, state) =>
            {
                if (state == AsyncStatus.Completed) done.SetResult(op.GetResults());
                else done.SetException(op.ErrorCode ?? new OperationCanceledException());
            };
            return done.Task;
        }

        // Поля вокруг картинки: без них движок теряет текст у самого края и не принимает совсем маленькие области.
        const int Pad = 24;

        static SoftwareBitmap Prepare(Bitmap scene, Rectangle region, double scale)
        {
            int w = Math.Max(1, (int)Math.Round(region.Width * scale));
            int h = Math.Max(1, (int)Math.Round(region.Height * scale));
            using (var big = new Bitmap(w + 2 * Pad, h + 2 * Pad, PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(big))
                using (var attrs = new ImageAttributes())
                {
                    g.Clear(scene.GetPixel(region.X, region.Y));
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(scene, new Rectangle(Pad, Pad, w, h), region.X, region.Y, region.Width, region.Height, GraphicsUnit.Pixel, attrs);
                }
                BitmapData data = big.LockBits(new Rectangle(0, 0, big.Width, big.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    var bytes = new byte[data.Stride * big.Height];
                    Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                    using (var writer = new DataWriter())
                    {
                        writer.WriteBytes(bytes);
                        return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8, big.Width, big.Height, BitmapAlphaMode.Ignore);
                    }
                }
                finally
                {
                    big.UnlockBits(data);
                }
            }
        }
    }

    /// <summary>Ошибка, текст которой можно показать пользователю как есть.</summary>
    class UserError : Exception
    {
        public bool OpenSettings;
        /// <summary>Может пройти само: имеет смысл спросить ещё раз или другую модель.</summary>
        public bool Temporary;
        public UserError(string message) : base(message) { }
    }
}
