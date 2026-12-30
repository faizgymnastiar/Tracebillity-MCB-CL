using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

public static class ArgoxPplb
{
    private const double DotsPerMm = 300.0 / 25.4;

    /// <summary>Batas terang (0-255) di bawahnya piksel template dicetak hitam. Lebih rendah = huruf putih di blok hitam lebih tebal.</summary>
    public static int DarkThreshold = 100;

    public static string FormatCaption(string idOrPayload)
    {
        if (string.IsNullOrEmpty(idOrPayload)) return string.Empty;
        string trimmed = idOrPayload.Trim().ToUpperInvariant();
        Match box = Regex.Match(trimmed, @"^(?:INNER|OUTER)[:\-][1-9][0-9]?P[:\-](\d{2}[A-HJ-M]\d{2}|\d{6}[:\-]B\d{2,3})[:\-](\d{4,})$");
        if (box.Success)
            return box.Groups[1].Value.Replace(':', '-') + " \u2022 " + box.Groups[2].Value;
        Match unit = Regex.Match(trimmed, @"^(?:INT|NG)[:\-](\d{6})[:\-](B\d{2,3})[:\-](\d{4,})$");
        if (unit.Success)
            return unit.Groups[1].Value + "-" + unit.Groups[2].Value + " \u2022 " + unit.Groups[3].Value;
        return idOrPayload;
    }

    public static byte[] Build(string[] ids, string[][] matrices, double mediaWidth,
        double labelWidth, double labelHeight, double horizontalGap, double verticalGap,
        double leftMargin, int columns)
    {
        return BuildInt(ids, null, matrices, mediaWidth, labelWidth, labelHeight,
            horizontalGap, verticalGap, leftMargin, columns, 0, ids != null ? ids.Length : 0);
    }

    public static byte[] Build(string[] ids, string[] captions, string[][] matrices, double mediaWidth,
        double labelWidth, double labelHeight, double horizontalGap, double verticalGap,
        double leftMargin, int columns)
    {
        return BuildInt(ids, captions, matrices, mediaWidth, labelWidth, labelHeight,
            horizontalGap, verticalGap, leftMargin, columns, 0, ids != null ? ids.Length : 0);
    }

    public static void SendIntBatched(string printer, string docPrefix, string[] ids, string[] captions,
        string[][] matrices, double mediaWidth, double labelWidth, double labelHeight,
        double horizontalGap, double verticalGap, double leftMargin, int columns,
        int rowsPerChunk, Action<int, int> onProgress)
    {
        if (ids == null || matrices == null || ids.Length == 0 || ids.Length != matrices.Length)
            throw new ArgumentException("Daftar label USB tidak lengkap.");
        if (rowsPerChunk < 1) rowsPerChunk = 25;

        int itemsPerChunk = rowsPerChunk * Math.Max(1, columns);
        int total = ids.Length;
        int chunkIndex = 0;
        for (int start = 0; start < total; start += itemsPerChunk)
        {
            int count = Math.Min(itemsPerChunk, total - start);
            chunkIndex++;
            byte[] data = BuildInt(ids, captions, matrices, mediaWidth, labelWidth, labelHeight,
                horizontalGap, verticalGap, leftMargin, columns, start, count);
            Send(printer, docPrefix + " #" + chunkIndex, data);
            if (onProgress != null) onProgress(start + count, total);
        }
    }

    private static byte[] BuildInt(string[] ids, string[] captions, string[][] matrices, double mediaWidth,
        double labelWidth, double labelHeight, double horizontalGap, double verticalGap,
        double leftMargin, int columns, int startIndex, int count)
    {
        if (ids == null || matrices == null || count <= 0 || startIndex + count > ids.Length || ids.Length != matrices.Length)
            throw new ArgumentException("Daftar label USB tidak lengkap.");
        if (columns < 1) throw new ArgumentException("Jumlah kolom tidak valid.");

        int widthDots = Dots(mediaWidth);
        int heightDots = Dots(labelHeight);
        int labelWDots = Dots(labelWidth);
        int gapDots = Dots(horizontalGap);
        int leftDots = Dots(leftMargin);

        using (var stream = new MemoryStream())
        {
            Write(stream, "\nq" + widthDots + "\nQ" + heightDots + "," + Dots(verticalGap) + "\nZT\n");
            for (int offset = 0; offset < count; offset += columns)
            {
                int take = Math.Min(columns, count - offset);
                bool[,] canvas = new bool[heightDots, widthDots];
                for (int col = 0; col < take; col++)
                {
                    int idx = startIndex + offset + col;
                    if (!Regex.IsMatch(ids[idx], @"\A(INT|NG)-(?:\d{6}-B\d{2,3}-)?[0-9]{4,}\z"))
                        throw new ArgumentException("ID label tidak valid: " + ids[idx]);

                    string[] matrix = matrices[idx];
                    int cellLeft = leftDots + col * (labelWDots + gapDots);
                    int qrBoxSize = Math.Min(Dots(labelHeight * 0.65), Dots(labelWidth * 0.80));
                    int cell = matrix.Length > 0 ? qrBoxSize / matrix.Length : 0;
                    if (cell < 2) throw new ArgumentException("Matriks QR terlalu besar untuk stiker 20x10mm.");
                    int side = matrix.Length * cell;
                    int qrX = cellLeft + Math.Max(0, (labelWDots - side) / 2);
                    int qrY = Math.Max(2, Dots(0.4));
                    StampQrExact(canvas, matrix, qrX, qrY, cell);

                    string caption = (captions != null && idx < captions.Length && !string.IsNullOrEmpty(captions[idx]))
                        ? captions[idx]
                        : FormatCaption(ids[idx]);
                    int capTop = qrY + side + Dots(0.25);
                    int capHeight = Math.Max(14, heightDots - capTop - 2);
                    int capWidth = Math.Max(24, labelWDots - 6);
                    StampCaption(canvas, caption, cellLeft + labelWDots / 2, capTop, capWidth, capHeight, 5.2f);
                }

                WriteRasterRow(stream, canvas);
            }
            return stream.ToArray();
        }
    }

    public static byte[] BuildTemplate(string imagePath, string[] ids, string[][] matrices,
        double designWidth, double designHeight, double qrLeft, double qrTop, double qrSize,
        bool rotate, int columns, double columnGap, double leftMargin, double verticalGap, double scale = 1.0)
    {
        return BuildTemplate(imagePath, ids, null, matrices, designWidth, designHeight,
            qrLeft, qrTop, qrSize, rotate, columns, columnGap, leftMargin, verticalGap,
            0, ids != null ? ids.Length : 0, scale);
    }

    public static byte[] BuildTemplate(string imagePath, string[] ids, string[] captions, string[][] matrices,
        double designWidth, double designHeight, double qrLeft, double qrTop, double qrSize,
        bool rotate, int columns, double columnGap, double leftMargin, double verticalGap, double scale = 1.0)
    {
        return BuildTemplate(imagePath, ids, captions, matrices, designWidth, designHeight,
            qrLeft, qrTop, qrSize, rotate, columns, columnGap, leftMargin, verticalGap,
            0, ids != null ? ids.Length : 0, scale);
    }

    public static void SendTemplateBatched(string printer, string docPrefix, string imagePath,
        string[] ids, string[] captions, string[][] matrices,
        double designWidth, double designHeight, double qrLeft, double qrTop, double qrSize,
        bool rotate, int columns, double columnGap, double leftMargin, double verticalGap,
        int rowsPerChunk, Action<int, int> onProgress, double scale = 1.0)
    {
        if (ids == null || matrices == null || ids.Length == 0 || ids.Length != matrices.Length)
            throw new ArgumentException("Daftar label USB tidak lengkap.");
        foreach (string id in ids)
        {
            if (!Regex.IsMatch(id, @"\A(INNER|OUTER)-(?:[1-9][0-9]?P-(?:\d{2}[A-HJ-M]\d{2}|\d{6}-B\d{2,3})-)?[0-9]{4,}\z"))
                throw new ArgumentException("ID label box tidak valid: " + id);
        }

        if (rowsPerChunk < 1) rowsPerChunk = 25;
        bool[,] design = LoadTemplate(imagePath, Dots(designWidth), Dots(designHeight), scale);
        qrLeft = ScaledQrLeft(qrLeft, qrSize, designWidth, scale);
        qrTop = ScaledQrTop(qrTop, designHeight, scale);
        int itemsPerChunk = rowsPerChunk * Math.Max(1, columns);
        int total = ids.Length;
        int chunkIndex = 0;

        for (int start = 0; start < total; start += itemsPerChunk)
        {
            int count = Math.Min(itemsPerChunk, total - start);
            chunkIndex++;
            byte[] data = BuildTemplateFromDesign(design, captions, matrices,
                qrLeft, qrTop, qrSize, rotate, columns, columnGap, leftMargin, verticalGap, start, count);
            Send(printer, docPrefix + " #" + chunkIndex, data);
            if (onProgress != null) onProgress(start + count, total);
        }
    }

    private static byte[] BuildTemplate(string imagePath, string[] ids, string[] captions, string[][] matrices,
        double designWidth, double designHeight, double qrLeft, double qrTop, double qrSize,
        bool rotate, int columns, double columnGap, double leftMargin, double verticalGap,
        int startIndex, int count, double scale)
    {
        if (ids == null || matrices == null || count <= 0 || startIndex + count > ids.Length || ids.Length != matrices.Length)
            throw new ArgumentException("Daftar label USB tidak lengkap.");
        for (int i = startIndex; i < startIndex + count; i++)
        {
            if (!Regex.IsMatch(ids[i], @"\A(INNER|OUTER)-(?:[1-9][0-9]?P-(?:\d{2}[A-HJ-M]\d{2}|\d{6}-B\d{2,3})-)?[0-9]{4,}\z"))
                throw new ArgumentException("ID label box tidak valid: " + ids[i]);
        }

        bool[,] design = LoadTemplate(imagePath, Dots(designWidth), Dots(designHeight), scale);
        qrLeft = ScaledQrLeft(qrLeft, qrSize, designWidth, scale);
        qrTop = ScaledQrTop(qrTop, designHeight, scale);
        return BuildTemplateFromDesign(design, captions, matrices,
            qrLeft, qrTop, qrSize, rotate, columns, columnGap, leftMargin, verticalGap, startIndex, count);
    }

    private static byte[] BuildTemplateFromDesign(bool[,] design, string[] captions, string[][] matrices,
        double qrLeft, double qrTop, double qrSize,
        bool rotate, int columns, double columnGap, double leftMargin, double verticalGap,
        int startIndex, int count)
    {
        using (var stream = new MemoryStream())
        {
            int rowCount = (count + columns - 1) / columns;
            for (int row = 0; row < rowCount; row++)
            {
                int offset = row * columns;
                int take = Math.Min(columns, count - offset);
                string[][] rowMatrices = new string[take][];
                string[] rowCaptions = new string[take];
                for (int i = 0; i < take; i++)
                {
                    int idx = startIndex + offset + i;
                    rowMatrices[i] = matrices[idx];
                    if (captions != null && idx < captions.Length && !string.IsNullOrEmpty(captions[idx]))
                        rowCaptions[i] = captions[idx];
                }

                bool[,] canvas = ComposeRow(design, rowMatrices, rowCaptions, qrLeft, qrTop, qrSize,
                    rotate, columns, columnGap, leftMargin);
                int height = canvas.GetLength(0), width = canvas.GetLength(1);
                if (row == 0)
                    Write(stream, "\nq" + width + "\nQ" + height + "," + Dots(verticalGap) + "\nZT\n");
                WriteRasterRow(stream, canvas);
            }
            return stream.ToArray();
        }
    }

    /// <summary>Satu baris gulungan: tiap label = desain + QR + caption (opsional diputar), disusun per kolom.</summary>
    public static bool[,] ComposeRow(bool[,] design, string[][] rowMatrices, double qrLeft, double qrTop,
        double qrSize, bool rotate, int columns, double columnGap, double leftMargin)
    {
        return ComposeRow(design, rowMatrices, null, qrLeft, qrTop, qrSize, rotate, columns, columnGap, leftMargin);
    }

    public static bool[,] ComposeRow(bool[,] design, string[][] rowMatrices, string[] rowCaptions,
        double qrLeft, double qrTop, double qrSize, bool rotate, int columns, double columnGap, double leftMargin)
    {
        int designH = design.GetLength(0), designW = design.GetLength(1);
        if (Dots(qrLeft) < 0 || Dots(qrTop) < 0 || Dots(qrLeft + qrSize) > designW || Dots(qrTop + qrSize) > designH)
            throw new ArgumentException("Posisi QR berada di luar stiker.");
        if (columns < 1 || rowMatrices.Length > columns) throw new ArgumentException("Jumlah kolom tidak valid.");
        int stickerW = rotate ? designH : designW, stickerH = rotate ? designW : designH;
        int gap = Dots(columnGap), left = Dots(leftMargin);
        var canvas = new bool[stickerH, left + columns * stickerW + (columns - 1) * gap];
        for (int i = 0; i < rowMatrices.Length; i++)
        {
            var label = (bool[,])design.Clone();
            StampQr(label, rowMatrices[i], Dots(qrLeft), Dots(qrTop), Dots(qrSize));
            if (rowCaptions != null && i < rowCaptions.Length && !string.IsNullOrEmpty(rowCaptions[i]))
            {
                int centerX = Dots(qrLeft + qrSize / 2.0);
                int capTop = Dots(qrTop + qrSize + 0.2);
                int maxW = Dots(qrSize + 8.0);
                int capH = Math.Min(Dots(2.2), Math.Max(12, designH - capTop - 2));
                if (capH >= 12)
                    StampCaption(label, rowCaptions[i], centerX, capTop, maxW, capH, 5.4f);
            }
            int offsetX = left + i * (stickerW + gap);
            for (int y = 0; y < designH; y++)
                for (int x = 0; x < designW; x++)
                {
                    if (!label[y, x]) continue;
                    // Putar 90 derajat searah jarum jam: (x, y) -> (designH - 1 - y, x).
                    if (rotate) canvas[x, offsetX + designH - 1 - y] = true;
                    else canvas[y, offsetX + x] = true;
                }
        }
        return canvas;
    }

    public static byte[] BuildTestRow(string roll, string templateDir, double leftMarginMm, double verticalGapMm,
        double qrOffsetXMm, double qrOffsetYMm, double outerScale = 1.0)
    {
        string normalized = (roll ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized == "NG") normalized = "INT";

        string[] sampleMatrix = new string[]
        {
            "111111101010101111111",
            "100000100101001000001",
            "101110101100101011101",
            "101110100011001011101",
            "101110101010101011101",
            "100000100101001000001",
            "111111101010101111111",
            "000000001100100000000",
            "101101110011011011011",
            "010010001100100100100",
            "110110110101101101101",
            "001001001010010010010",
            "101011101101101011011",
            "000000001010010101010",
            "111111100110101010101",
            "100000101001011101010",
            "101110101101100010101",
            "101110100110011011011",
            "101110101010101010101",
            "100000100101010101010",
            "111111101101101101101"
        };

        if (normalized == "INT")
        {
            string[] ids = new string[] { "INT-261224-B01-0001", "INT-261224-B01-0002", "INT-261224-B01-0003", "INT-261224-B01-0004" };
            string[] captions = new string[] { "261224-B01 \u2022 0001", "261224-B01 \u2022 0002", "261224-B01 \u2022 0003", "261224-B01 \u2022 0004" };
            string[][] mats = new string[][] { sampleMatrix, sampleMatrix, sampleMatrix, sampleMatrix };
            return Build(ids, captions, mats, 95.0, 20.0, 10.0, 3.0, verticalGapMm, leftMarginMm, 4);
        }

        if (normalized == "INNER")
        {
            string img = Path.Combine(templateDir, "inner-3p.jpg");
            if (!File.Exists(img)) img = Path.Combine(templateDir, "inner-1p.jpg");
            string[] ids = new string[] { "INNER-3P-26M30-0001" };
            string[] captions = new string[] { "26M30 \u2022 0001" };
            string[][] mats = new string[][] { sampleMatrix };
            return BuildTemplate(img, ids, captions, mats, 75.0, 75.0,
                6.0 + qrOffsetXMm, 58.6 + qrOffsetYMm, 11.8, false, 1, 0.0, leftMarginMm, verticalGapMm);
        }

        if (normalized == "OUTER")
        {
            string img = Path.Combine(templateDir, "outer-3p.jpg");
            if (!File.Exists(img)) img = Path.Combine(templateDir, "outer-1p.jpg");
            string[] ids = new string[] { "OUTER-3P-26M30-0001", "OUTER-3P-26M30-0002" };
            string[] captions = new string[] { "26M30 \u2022 0001", "26M30 \u2022 0002" };
            string[][] mats = new string[][] { sampleMatrix, sampleMatrix };
            return BuildTemplate(img, ids, captions, mats, 130.0, 50.0,
                66.0 + qrOffsetXMm, 37.5 + qrOffsetYMm, 8.6, true, 2, 5.0, leftMarginMm, verticalGapMm, outerScale);
        }

        throw new ArgumentException("Jenis roll tes tidak dikenal: " + roll);
    }

    private static void WriteRasterRow(MemoryStream stream, bool[,] canvas)
    {
        int height = canvas.GetLength(0), width = canvas.GetLength(1);
        int rowBytes = (width + 7) / 8;
        byte[] raster = new byte[rowBytes * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < rowBytes * 8; x++)
                if (x >= width || !canvas[y, x])
                    raster[y * rowBytes + x / 8] |= (byte)(128 >> (x % 8));
        Write(stream, "N\nGW0,0," + rowBytes + "," + height + ",");
        stream.Write(raster, 0, raster.Length);
        Write(stream, "\nP1\n");
    }

    /// <summary>Posisi QR saat desain dikecilkan di tengah stiker. Ukuran QR tidak ikut mengecil agar tetap mudah di-scan.</summary>
    public static double ScaledQrLeft(double qrLeft, double qrSize, double designWidth, double scale)
    {
        return designWidth * (1 - scale) / 2 + (qrLeft + qrSize / 2) * scale - qrSize / 2;
    }

    public static double ScaledQrTop(double qrTop, double designHeight, double scale)
    {
        return designHeight * (1 - scale) / 2 + qrTop * scale;
    }

    /// <summary>
    /// Skala JPG ke ukuran stiker (titik printer) dan ubah ke hitam-putih. Tanda merah pada
    /// template (kotak posisi QR) dianggap putih agar tidak ikut tercetak.
    /// </summary>
    public static bool[,] LoadTemplate(string imagePath, int width, int height, double scale = 1.0)
    {
        if (scale < 0.8 || scale > 1.0) throw new ArgumentException("Skala desain harus 80 sampai 100 persen.");
        int drawW = (int)Math.Round(width * scale), drawH = (int)Math.Round(height * scale);
        var dark = new bool[height, width];
        using (var source = new Bitmap(imagePath))
        using (var scaled = new Bitmap(width, height))
        {
            using (var g = Graphics.FromImage(scaled))
            {
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(source, (width - drawW) / 2, (height - drawH) / 2, drawW, drawH);
            }
            var lum = new int[height, width];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    Color c = scaled.GetPixel(x, y);
                    bool reddish = c.R > 150 && c.R - Math.Max(c.G, c.B) > 60;
                    lum[y, x] = reddish ? 255 : (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
                    dark[y, x] = lum[y, x] < 150;
                }

            var sum = new int[height + 1, width + 1];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    sum[y + 1, x + 1] = (dark[y, x] ? 1 : 0) + sum[y, x + 1] + sum[y + 1, x] - sum[y, x];
            const int r = 4;
            var result = (bool[,])dark.Clone();
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (!dark[y, x] || lum[y, x] < DarkThreshold) continue;
                    int y0 = Math.Max(0, y - r), y1 = Math.Min(height, y + r + 1);
                    int x0 = Math.Max(0, x - r), x1 = Math.Min(width, x + r + 1);
                    int count = sum[y1, x1] - sum[y0, x1] - sum[y1, x0] + sum[y0, x0];
                    if (count * 10 > (y1 - y0) * (x1 - x0) * 7) result[y, x] = false;
                }
            dark = result;
        }
        return dark;
    }

    /// <summary>Gambar QR (dengan latar putih) ke kanvas hitam-putih pada posisi titik printer.</summary>
    public static void StampQr(bool[,] dark, string[] matrix, int left, int top, int size)
    {
        int cell = matrix.Length > 0 ? size / matrix.Length : 0;
        if (cell < 2) throw new ArgumentException("Matriks QR terlalu besar untuk kotak QR.");
        int side = matrix.Length * cell;
        int offset = (size - side) / 2;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int my = (y - offset) / cell, mx = (x - offset) / cell;
                bool inside = y >= offset && x >= offset && my < matrix.Length && mx < matrix.Length;
                if (inside && matrix[my].Length != matrix.Length)
                    throw new ArgumentException("Matriks QR harus persegi.");
                dark[top + y, left + x] = inside && matrix[my][mx] == '1';
            }
    }

    private static void StampQrExact(bool[,] dark, string[] matrix, int left, int top, int cell)
    {
        int side = matrix.Length * cell;
        int maxH = dark.GetLength(0), maxW = dark.GetLength(1);
        for (int y = 0; y < side; y++)
        {
            int py = top + y;
            if (py < 0 || py >= maxH) continue;
            string row = matrix[y / cell];
            if (row.Length != matrix.Length) throw new ArgumentException("Matriks QR harus persegi.");
            for (int x = 0; x < side; x++)
            {
                int px = left + x;
                if (px >= 0 && px < maxW)
                    dark[py, px] = row[x / cell] == '1';
            }
        }
    }

    private static void StampCaption(bool[,] dark, string text, int centerX, int topY, int maxWidth, int boxHeight, float fontPt)
    {
        if (string.IsNullOrEmpty(text) || maxWidth < 16 || boxHeight < 10) return;
        int canvasH = dark.GetLength(0), canvasW = dark.GetLength(1);
        int leftX = centerX - maxWidth / 2;
        if (leftX < 0) leftX = 0;
        if (leftX + maxWidth > canvasW) maxWidth = canvasW - leftX;
        if (topY < 0) topY = 0;
        if (topY + boxHeight > canvasH) boxHeight = canvasH - topY;
        if (maxWidth < 8 || boxHeight < 8) return;

        using (var bmp = new Bitmap(maxWidth, boxHeight, PixelFormat.Format24bppRgb))
        {
            bmp.SetResolution(300f, 300f);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                using (var fmt = new StringFormat())
                {
                    fmt.Alignment = StringAlignment.Center;
                    fmt.LineAlignment = StringAlignment.Center;
                    fmt.FormatFlags = StringFormatFlags.NoWrap;
                    float size = fontPt;
                    Font font = new Font("Consolas", size, FontStyle.Bold, GraphicsUnit.Point);
                    try
                    {
                        SizeF measured = g.MeasureString(text, font);
                        if (measured.Width > maxWidth - 4 && measured.Width > 1f)
                        {
                            float scaledSize = Math.Max(3.6f, size * (maxWidth - 4) / measured.Width);
                            font.Dispose();
                            font = new Font("Consolas", scaledSize, FontStyle.Bold, GraphicsUnit.Point);
                        }
                        g.DrawString(text, font, Brushes.Black, new RectangleF(0, 0, maxWidth, boxHeight), fmt);
                    }
                    finally
                    {
                        font.Dispose();
                    }
                }
            }

            BitmapData data = bmp.LockBits(new Rectangle(0, 0, maxWidth, boxHeight), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                byte[] buf = new byte[stride * boxHeight];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < boxHeight; y++)
                {
                    int rowOffset = y * stride;
                    int py = topY + y;
                    for (int x = 0; x < maxWidth; x++)
                    {
                        int p = rowOffset + x * 3;
                        int lum = (buf[p + 2] * 299 + buf[p + 1] * 587 + buf[p] * 114) / 1000;
                        dark[py, leftX + x] = lum < 170;
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
    }

    /// <summary>Kanvas hitam-putih -> Bitmap, untuk jalur cetak lewat driver Windows.</summary>
    public static Bitmap ToBitmap(bool[,] dark)
    {
        int height = dark.GetLength(0), width = dark.GetLength(1);
        var bitmap = new Bitmap(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bitmap.SetPixel(x, y, dark[y, x] ? Color.Black : Color.White);
        bitmap.SetResolution((float)(DotsPerMm * 25.4), (float)(DotsPerMm * 25.4));
        return bitmap;
    }

    private static int Dots(double mm) { return (int)Math.Round(mm * DotsPerMm); }

    private static void Write(Stream stream, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        public string Name;
        public string OutputFile;
        public string Type;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string printer, out IntPtr handle, IntPtr defaults);

    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDocPrinter(IntPtr handle, int level, ref DocInfo info);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr handle, byte[] buffer, int size, out int written);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool AbortPrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr handle);

    public static void Send(string printer, string name, byte[] data)
    {
        IntPtr handle;
        if (!OpenPrinter(printer, out handle, IntPtr.Zero)) throw new Win32Exception();
        bool started = false;
        try
        {
            var info = new DocInfo { Name = name, Type = "RAW" };
            if (StartDocPrinter(handle, 1, ref info) == 0) throw new Win32Exception();
            started = true;
            int written;
            if (!WritePrinter(handle, data, data.Length, out written)) throw new Win32Exception();
            if (written != data.Length) throw new IOException("Spooler hanya menerima sebagian job.");
            if (!EndDocPrinter(handle)) throw new Win32Exception();
            started = false;
        }
        finally
        {
            if (started) AbortPrinter(handle);
            ClosePrinter(handle);
        }
    }
}
