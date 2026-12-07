using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HarfBuzzSharp;
using SkiaSharp;

namespace Offbeat.FontBaker
{
    /// <summary>
    /// Bakes a TrueType font into the AngelCode BMFont binary format (v3) that osu-framework's GlyphStore reads:
    /// <c>{name}.bin</c> plus <c>{name}_{page}.png</c> pages of white glyphs with coverage in alpha, at 100 px,
    /// matching the settings the framework's own fonts were generated with.
    /// </summary>
    /// <remarks>Usage: <c>dotnet run --project tools/Offbeat.FontBaker -- &lt;font.ttf&gt; &lt;output dir&gt; &lt;name&gt;</c></remarks>
    public static class Program
    {
        private const int font_size = 100;
        private const int page_size = 1024;
        private const int spacing = 4;

        private static readonly int[] characters = Enumerable.Range(32, 95) // ASCII
            .Concat(Enumerable.Range(160, 96)) // Latin-1
            .Concat(new[]
            {
                0x2013, 0x2014, 0x2018, 0x2019, 0x201A, 0x201C, 0x201D, 0x201E, 0x2022, 0x2026, 0x2030, 0x2039, 0x203A,
                0x20AC, 0x2122, 0x2190, 0x2191, 0x2192, 0x2193, 0x2212, 0x2248, 0x2260, 0x2264, 0x2265, 0x221E, 0x00B5,
            })
            .Distinct()
            .ToArray();

        public static int Main(string[] args)
        {
            if (args.Length != 3)
            {
                Console.Error.WriteLine("usage: Offbeat.FontBaker <font.ttf> <output dir> <name>");
                return 1;
            }

            string ttf = args[0], outputDir = args[1], name = args[2];
            Directory.CreateDirectory(outputDir);

            using var typeface = SKTypeface.FromFile(ttf) ?? throw new InvalidOperationException($"Can't load {ttf}");
            using var font = new SKFont(typeface, font_size) { Edging = SKFontEdging.Antialias, Hinting = SKFontHinting.Normal, Subpixel = false };

            var metrics = font.Metrics;
            int baseline = (int)Math.Ceiling(-metrics.Ascent);
            int lineHeight = (int)Math.Ceiling(-metrics.Ascent + metrics.Descent + metrics.Leading);

            var glyphs = new List<Glyph>();
            var pages = new List<byte[]>(); // alpha coverage per page
            int x = spacing, y = spacing, rowHeight = 0;
            byte[] page = new byte[page_size * page_size];
            pages.Add(page);

            foreach (int c in characters)
            {
                ushort glyphId = font.GetGlyph(c);
                if (glyphId == 0 && c != 32)
                    continue; // not in this font

                float advance = font.GetGlyphWidths(new[] { glyphId }, out _)[0];

                // The cell must hold everything the rasteriser draws: take the outline's own bounds (the metrics' bounds
                // are hinted and can be a fraction of a pixel smaller, clipping antialiased edges).
                using var outline = font.GetGlyphPath(glyphId);
                var bounds = outline?.TightBounds ?? SKRect.Empty;

                int left = (int)Math.Floor(bounds.Left), top = (int)Math.Floor(bounds.Top);
                // osu-framework can't create a texture for an empty glyph (e.g. space): give blank glyphs a 1×1
                // transparent cell instead. The advance, not the cell, decides spacing.
                int width = Math.Max(1, (int)Math.Ceiling(bounds.Right) - left);
                int height = Math.Max(1, (int)Math.Ceiling(bounds.Bottom) - top);

                if (x + width + spacing > page_size)
                {
                    x = spacing;
                    y += rowHeight + spacing;
                    rowHeight = 0;
                }

                if (y + height + spacing > page_size)
                {
                    page = new byte[page_size * page_size];
                    pages.Add(page);
                    x = y = spacing;
                    rowHeight = 0;
                }

                if (!bounds.IsEmpty)
                    rasterise(font, glyphId, left, top, width, height, page, x, y);

                glyphs.Add(new Glyph(c, glyphId, x, y, width, height, left, baseline + top, (int)Math.Round(advance), pages.Count - 1));
                x += width + spacing;
                rowHeight = Math.Max(rowHeight, height);
            }

            var kerning = kerningPairs(ttf, glyphs);

            for (int i = 0; i < pages.Count; i++)
                writePng(pages[i], Path.Combine(outputDir, $"{name}_{i}.png"));

            File.WriteAllBytes(Path.Combine(outputDir, $"{name}.bin"), bmfont(name, lineHeight, baseline, pages.Count, glyphs, kerning));

            Console.WriteLine($"{name}: {glyphs.Count} glyphs, {kerning.Count} kerning pairs, {pages.Count} page(s), line height {lineHeight}, base {baseline}");
            return 0;
        }

        private static void rasterise(SKFont font, ushort glyphId, int left, int top, int width, int height, byte[] page, int px, int py)
        {
            var info = new SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                using var path = font.GetGlyphPath(glyphId);
                using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
                canvas.Translate(-left, -top);
                canvas.DrawPath(path, paint);
            }

            var pixels = bitmap.GetPixelSpan();
            for (int row = 0; row < height; row++)
                pixels.Slice(row * bitmap.RowBytes, width).CopyTo(page.AsSpan((py + row) * page_size + px, width));
        }

        /// <summary>Pair adjustments from the font's own shaping (GPOS/kern), between every pair of ASCII letters and punctuation.</summary>
        private static List<(int First, int Second, int Amount)> kerningPairs(string ttf, List<Glyph> glyphs)
        {
            using var blob = Blob.FromFile(ttf);
            using var face = new Face(blob, 0);
            using var hb = new HarfBuzzSharp.Font(face);
            hb.SetScale(face.UnitsPerEm, face.UnitsPerEm);
            double scale = (double)font_size / face.UnitsPerEm;

            // Printable ASCII plus Latin-1 letters and the typographic punctuation baked above.
            var ascii = glyphs.Where(g => g.Char is (>= 33 and <= 126) or 0xA1 or 0xAB or 0xBB or 0xBF or (>= 192 and <= 255) or >= 0x2013).ToList();
            var pairs = new List<(int, int, int)>();
            using var buffer = new HarfBuzzSharp.Buffer();

            foreach (var a in ascii)
            {
                foreach (var b in ascii)
                {
                    buffer.ClearContents();
                    buffer.AddUtf32(new[] { a.Char, b.Char });
                    buffer.GuessSegmentProperties();
                    hb.Shape(buffer, new Feature(new Tag('k', 'e', 'r', 'n')));

                    // A ligature (e.g. "fi") shapes to one glyph: not a kerning pair.
                    if (buffer.Length != 2)
                        continue;

                    var positions = buffer.GlyphPositions;
                    int nominal = hb.GetHorizontalGlyphAdvance(a.GlyphId);
                    int amount = (int)Math.Round((positions[0].XAdvance - nominal) * scale);

                    if (amount != 0)
                        pairs.Add((a.Char, b.Char, amount));
                }
            }

            return pairs;
        }

        private static void writePng(byte[] alpha, string path)
        {
            // White glyphs, coverage in alpha (alphaChnl=0, RGB=one), unpremultiplied as BMFont writes them.
            var info = new SKImageInfo(page_size, page_size, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var bitmap = new SKBitmap(info);
            var pixels = bitmap.GetPixelSpan();

            for (int i = 0; i < alpha.Length; i++)
            {
                pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = 255;
                pixels[i * 4 + 3] = alpha[i];
            }

            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        private static byte[] bmfont(string name, int lineHeight, int baseline, int pageCount, List<Glyph> glyphs, List<(int First, int Second, int Amount)> kerning)
        {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream, Encoding.ASCII);

            w.Write("BMF"u8.ToArray());
            w.Write((byte)3);

            // Block 1: info
            byte[] fontName = Encoding.UTF8.GetBytes(name + "\0");
            w.Write((byte)1);
            w.Write(14 + fontName.Length);
            w.Write((short)font_size);
            w.Write((byte)0b1100_0000); // smooth, unicode (BMFont numbers bits from the most significant)
            w.Write((byte)0); // charset
            w.Write((ushort)100); // stretchH
            w.Write((byte)4); // aa
            w.Write(new byte[] { 0, 0, 0, 0 }); // padding up, right, down, left
            w.Write((byte)spacing);
            w.Write((byte)spacing);
            w.Write((byte)0); // outline
            w.Write(fontName);

            // Block 2: common
            w.Write((byte)2);
            w.Write(15);
            w.Write((ushort)lineHeight);
            w.Write((ushort)baseline);
            w.Write((ushort)page_size);
            w.Write((ushort)page_size);
            w.Write((ushort)pageCount);
            w.Write((byte)0); // not packed
            w.Write((byte)0); // alpha: glyph
            w.Write((byte)4); // red: one
            w.Write((byte)4); // green: one
            w.Write((byte)4); // blue: one

            // Block 3: pages (null-terminated names, all the same length)
            var pageNames = Enumerable.Range(0, pageCount).Select(i => Encoding.ASCII.GetBytes($"{name}_{i}.png\0")).ToList();
            w.Write((byte)3);
            w.Write(pageNames.Sum(p => p.Length));
            foreach (var p in pageNames)
                w.Write(p);

            // Block 4: chars
            w.Write((byte)4);
            w.Write(glyphs.Count * 20);
            foreach (var g in glyphs)
            {
                w.Write((uint)g.Char);
                w.Write((ushort)g.X);
                w.Write((ushort)g.Y);
                w.Write((ushort)g.Width);
                w.Write((ushort)g.Height);
                w.Write((short)g.XOffset);
                w.Write((short)g.YOffset);
                w.Write((short)g.XAdvance);
                w.Write((byte)g.Page);
                w.Write((byte)15); // all channels
            }

            // Block 5: kerning
            if (kerning.Count > 0)
            {
                w.Write((byte)5);
                w.Write(kerning.Count * 10);
                foreach (var (first, second, amount) in kerning)
                {
                    w.Write((uint)first);
                    w.Write((uint)second);
                    w.Write((short)amount);
                }
            }

            w.Flush();
            return stream.ToArray();
        }

        private sealed record Glyph(int Char, ushort GlyphId, int X, int Y, int Width, int Height, int XOffset, int YOffset, int XAdvance, int Page);
    }
}
