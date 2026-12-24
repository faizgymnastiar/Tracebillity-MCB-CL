using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

public static class ArgoxPplb
{
    private const double DotsPerMm = 300.0 / 25.4;

    /// <summary>Batas terang (0-255) di bawahnya piksel template dicetak hitam. Lebih rendah = huruf putih di blok hitam lebih tebal.</summary>
    public static int DarkThreshold = 100;

    public static byte[] Build(string[] ids, string[][] matrices, double mediaWidth,
        double labelWidth, double labelHeight, double horizontalGap, double verticalGap,
        double leftMargin, int columns)
    {
        if (ids.Length == 0 || ids.Length != matrices.Length)
            throw new ArgumentException("Daftar label USB tidak lengkap.");

        using (var stream = new MemoryStream())
        {
            Write(stream, "\nq" + Dots(mediaWidth) + "\nQ" + Dots(labelHeight) + "," + Dots(verticalGap) + "\nZT\n");
            for (int index = 0; index < ids.Length; index++)
            {
                int column = index % columns;
                if (column == 0) Write(stream, "N\n");
                if (!Regex.IsMatch(ids[index], @"\A(INT|NG)-(?:\d{6}-B\d{2,3}-)?[0-9]{4,}\z"))
                    throw new ArgumentException("ID label tidak valid.");

                string[] matrix = matrices[index];
                double qrWidth = Math.Min(labelHeight * 0.88, labelWidth * 0.45);
                int cell = matrix.Length > 0 ? (int)(Dots(qrWidth) / matrix.Length) : 0;
                if (cell < 2) throw new ArgumentException("Matriks QR terlalu besar untuk stiker.");
                int side = matrix.Length * cell;
                int rowBytes = (side + 7) / 8;
                byte[] raster = new byte[rowBytes * side];
                for (int y = 0; y < side; y++)
                {
                    string row = matrix[y / cell];
                    if (row.Length != matrix.Length) throw new ArgumentException("Matriks QR harus persegi.");
                    for (int x = 0; x < rowBytes * 8; x++)
                    {
                        if (x >= side || row[x / cell] == '0')
                            raster[y * rowBytes + x / 8] |= (byte)(128 >> (x % 8));
                    }
                }

                double labelLeft = leftMargin + column * (labelWidth + horizontalGap);
                int xQr = Dots(labelLeft) + (Dots(qrWidth) - side) / 2;
                int yQr = (Dots(labelHeight) - side) / 2;
                Write(stream, "GW" + xQr + "," + yQr + "," + rowBytes + "," + side + ",");
                stream.Write(raster, 0, raster.Length);
                int textX = Dots(labelLeft + qrWidth + 0.3);
                int textY = (Dots(labelHeight) - 16) / 2;
                Write(stream, "\nA" + textX + "," + textY + ",0,1,1,1,N,\"" + ids[index] + "\"\n");
                if (column == columns - 1 || index == ids.Length - 1) Write(stream, "P1\n");
            }
            return stream.ToArray();
        }
    }

    /// <summary>
    /// Stiker box INNER/OUTER di kertas polos: seluruh gambar template (JPG) dicetak, lalu QR
    /// ditempel di kotak kosong template. designWidth x designHeight = ukuran desain (mm);
    /// rotate = desain diputar 90 derajat searah jarum jam agar pas di stiker berdiri; columns
    /// = jumlah stiker berdampingan per baris gulungan (sisa slot di baris terakhir dibiarkan kosong).
    /// </summary>
    public static byte[] BuildTemplate(string imagePath, string[] ids, string[][] matrices,
        double designWidth, double designHeight, double qrLeft, double qrTop, double qrSize,
        bool rotate, int columns, double columnGap, double leftMargin, double verticalGap)
    {
        if (ids.Length == 0 || ids.Length != matrices.Length)
            throw new ArgumentException("Daftar label USB tidak lengkap.");
        foreach (var id in ids)
            if (!Regex.IsMatch(id, @"\A(INNER|OUTER)-(?:[1-9][0-9]?P-\d{6}-B\d{2,3}-)?[0-9]{4,}\z"))
                throw new ArgumentException("ID label box tidak valid.");

        bool[,] design = LoadTemplate(imagePath, Dots(designWidth), Dots(designHeight));
        int rowCount = (ids.Length + columns - 1) / columns;
        using (var stream = new MemoryStream())
        {
            for (int row = 0; row < rowCount; row++)
            {
                int take = Math.Min(columns, ids.Length - row * columns);
                var rowMatrices = new string[take][];
                Array.Copy(matrices, row * columns, rowMatrices, 0, take);
                bool[,] canvas = ComposeRow(design, rowMatrices, qrLeft, qrTop, qrSize,
                    rotate, columns, columnGap, leftMargin);
                int height = canvas.GetLength(0), width = canvas.GetLength(1);
                if (row == 0)
                    Write(stream, "\nq" + width + "\nQ" + height + "," + Dots(verticalGap) + "\nZT\n");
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
            return stream.ToArray();
        }
    }

    /// <summary>Satu baris gulungan: tiap label = desain + QR (opsional diputar), disusun per kolom.</summary>
    public static bool[,] ComposeRow(bool[,] design, string[][] rowMatrices, double qrLeft, double qrTop,
        double qrSize, bool rotate, int columns, double columnGap, double leftMargin)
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

    /// <summary>
    /// Skala JPG ke ukuran stiker (titik printer) dan ubah ke hitam-putih. Tanda merah pada
    /// template (kotak posisi QR) dianggap putih agar tidak ikut tercetak.
    /// </summary>
    public static bool[,] LoadTemplate(string imagePath, int width, int height)
    {
        var dark = new bool[height, width];
        using (var source = new System.Drawing.Bitmap(imagePath))
        using (var scaled = new System.Drawing.Bitmap(width, height))
        {
            using (var g = System.Drawing.Graphics.FromImage(scaled))
            {
                g.Clear(System.Drawing.Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(source, 0, 0, width, height);
            }
            var lum = new int[height, width];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var c = scaled.GetPixel(x, y);
                    bool reddish = c.R > 150 && c.R - Math.Max(c.G, c.B) > 60;
                    lum[y, x] = reddish ? 255 : (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
                    dark[y, x] = lum[y, x] < 150;
                }

            // Piksel abu-abu (tepi huruf) yang dikelilingi blok hitam = tepi huruf PUTIH di atas hitam:
            // jadikan putih supaya teks header tabel tidak menipis. Tepi huruf hitam di atas putih tetap hitam.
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

    /// <summary>Kanvas hitam-putih â†’ Bitmap, untuk jalur cetak lewat driver Windows.</summary>
    public static System.Drawing.Bitmap ToBitmap(bool[,] dark)
    {
        int height = dark.GetLength(0), width = dark.GetLength(1);
        var bitmap = new System.Drawing.Bitmap(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bitmap.SetPixel(x, y, dark[y, x] ? System.Drawing.Color.Black : System.Drawing.Color.White);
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
