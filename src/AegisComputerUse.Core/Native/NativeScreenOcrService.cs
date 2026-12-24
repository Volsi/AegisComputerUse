using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace AegisComputerUse.Core.Native;

/// <summary>
/// Offline, zero-latency (~90-140ms), zero-quota Windows 10/11 native WinRT OCR sensor.
/// Extracts visible text lines, codes, buttons, and labels directly from captured screenshot pixels
/// with exact normalized [0..1000] (x, y) center coordinates so text/hybrid models (e.g. Nemotron on OpenRouter)
/// always see 100% of on-screen pixels even when upstream image_url microservices are unavailable.
/// </summary>
public static class NativeScreenOcrService
{
    public static async Task<string?> ExtractPixelOcrMapFromBase64Async(
        string? base64Image,
        CancellationToken ct = default,
        Win32Interop.RECT? captureBounds = null)
    {
        if (string.IsNullOrWhiteSpace(base64Image))
            return null;

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64Image);
        }
        catch
        {
            return null;
        }

        return await ExtractPixelOcrMapAsync(bytes, ct, captureBounds).ConfigureAwait(false);
    }

    public static async Task<string?> ExtractPixelOcrMapAsync(
        byte[]? imageBytes,
        CancellationToken ct = default,
        Win32Interop.RECT? captureBounds = null)
    {
        if (imageBytes is null || imageBytes.Length < 64)
            return null;

        try
        {
            // Determine if Aegis itself is currently foreground and unoccluded on screen so we don't OCR Aegis's own chat UI
            (int LeftN, int TopN, int RightN, int BottomN)? ownMaskNorm = TryComputeForegroundAegisMaskNorm(captureBounds);
            using var memStream = new InMemoryRandomAccessStream();
            await memStream.WriteAsync(imageBytes.AsBuffer()).AsTask(ct).ConfigureAwait(false);
            memStream.Seek(0);

            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(memStream).AsTask(ct).ConfigureAwait(false);
            using SoftwareBitmap softBmp = await decoder
                .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask(ct)
                .ConfigureAwait(false);

            int pw = Math.Max(1, softBmp.PixelWidth);
            int ph = Math.Max(1, softBmp.PixelHeight);
            if (pw < 16 || ph < 16)
                return null;

            var engines = new List<OcrEngine>(2);
            OcrEngine? profileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (profileEngine is not null)
            {
                engines.Add(profileEngine);
            }

            // Ensure English/Latin recognition is also included when primary profile language is Cyrillic
            if (profileEngine is null || !profileEngine.RecognizerLanguage.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var enLang = new Language("en-US");
                    if (OcrEngine.IsLanguageSupported(enLang))
                    {
                        OcrEngine? enEngine = OcrEngine.TryCreateFromLanguage(enLang);
                        if (enEngine is not null) engines.Add(enEngine);
                    }
                }
                catch { }
            }

            if (engines.Count == 0)
                return null;

            var entries = new List<(int Y, int X, string Text)>(80);
            var seenSpatialText = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (OcrEngine engine in engines)
            {
                ct.ThrowIfCancellationRequested();
                OcrResult result = await engine.RecognizeAsync(softBmp).AsTask(ct).ConfigureAwait(false);
                if (result?.Lines is null) continue;

                foreach (OcrLine line in result.Lines)
                {
                    string text = (line.Text ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(text) || line.Words.Count == 0)
                        continue;

                    double minLeft = double.MaxValue;
                    double minTop = double.MaxValue;
                    double maxRight = double.MinValue;
                    double maxBottom = double.MinValue;

                    foreach (OcrWord word in line.Words)
                    {
                        var r = word.BoundingRect;
                        if (r.Left < minLeft) minLeft = r.Left;
                        if (r.Top < minTop) minTop = r.Top;
                        if (r.Right > maxRight) maxRight = r.Right;
                        if (r.Bottom > maxBottom) maxBottom = r.Bottom;
                    }

                    int nx = Math.Clamp((int)Math.Round(((minLeft + maxRight) * 0.5) / pw * 1000.0), 0, 1000);
                    int ny = Math.Clamp((int)Math.Round(((minTop + maxBottom) * 0.5) / ph * 1000.0), 0, 1000);

                    if (ownMaskNorm is var (ml, mt, mr, mb) && nx >= ml && nx <= mr && ny >= mt && ny <= mb)
                        continue;

                    if (text.Length > 100) text = text[..97] + "...";

                    // Bucket by spatial grid + normalized text so Russian and English passes merge cleanly without duplicate lines
                    string spatialBucket = $"{nx / 25}:{ny / 20}:{NormalizeAlphaNum(text)}";
                    if (seenSpatialText.Add(spatialBucket))
                    {
                        entries.Add((ny, nx, text));
                    }
                }
            }

            if (entries.Count == 0)
                return null;

            var sb = new StringBuilder(1536);
            sb.AppendLine("[Live Screenshot Pixel OCR — exact normalized coordinates 0..1000]");
            foreach (var (ny, nx, txt) in entries.OrderBy(e => e.Y).ThenBy(e => e.X).Take(75))
            {
                sb.AppendLine($"  • \"{txt}\" at ({nx},{ny})");
            }

            return sb.ToString().TrimEnd();
        }
        catch
        {
            return null;
        }
    }

    private static (int LeftN, int TopN, int RightN, int BottomN)? TryComputeForegroundAegisMaskNorm(Win32Interop.RECT? captureBounds)
    {
        try
        {
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg == IntPtr.Zero || !Win32Interop.IsCurrentProcessOrHelperWindow(fg) || Win32Interop.IsIconic(fg))
                return null;

            if (!Win32Interop.GetWindowRect(fg, out var wr))
                return null;

            int vx = Win32Interop.GetSystemMetrics(Win32Interop.SM_XVIRTUALSCREEN);
            int vy = Win32Interop.GetSystemMetrics(Win32Interop.SM_YVIRTUALSCREEN);
            int vw = Math.Max(1, Win32Interop.GetSystemMetrics(Win32Interop.SM_CXVIRTUALSCREEN));
            int vh = Math.Max(1, Win32Interop.GetSystemMetrics(Win32Interop.SM_CYVIRTUALSCREEN));

            if (captureBounds is Win32Interop.RECT tb && (tb.Right - tb.Left) > 10 && (tb.Bottom - tb.Top) > 10)
            {
                vx = tb.Left;
                vy = tb.Top;
                vw = tb.Right - tb.Left;
                vh = tb.Bottom - tb.Top;
            }

            int ln = Math.Clamp((int)Math.Round((double)(wr.Left - vx) / vw * 1000.0), 0, 1000);
            int tn = Math.Clamp((int)Math.Round((double)(wr.Top - vy) / vh * 1000.0), 0, 1000);
            int rn = Math.Clamp((int)Math.Round((double)(wr.Right - vx) / vw * 1000.0), 0, 1000);
            int bn = Math.Clamp((int)Math.Round((double)(wr.Bottom - vy) / vh * 1000.0), 0, 1000);

            // If Aegis occupies >= 92% of the entire screen (maximized), don't mask 100% of OCR (let auto-focus / focus_window handle it)
            if ((rn - ln) >= 920 && (bn - tn) >= 900)
                return null;

            return (ln, tn, rn, bn);
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeAlphaNum(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
