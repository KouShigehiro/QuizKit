$outDir = Join-Path $PSScriptRoot "..\src\TikuMaster.App\Assets"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outFile = Join-Path $outDir "app.ico"

$code = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

public static class TikuIconGen
{
    public static void Generate(string icoPath, string pngPath)
    {
        int[] sizes = { 256, 64, 48, 32, 16 };
        var images = new List<byte[]>();
        foreach (var s in sizes) images.Add(Render(s));

        using (var fs = File.Create(icoPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                bw.Write((byte)(sizes[i] % 256));
                bw.Write((byte)(sizes[i] % 256));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)images[i].Length);
                bw.Write((uint)offset);
                offset += images[i].Length;
            }
            foreach (var img in images) bw.Write(img);
        }
        File.WriteAllBytes(pngPath, images[0]);
    }

    private static byte[] Render(int size)
    {
        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            float pad = size * 0.04f;
            var rect = new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad);
            float radius = size * 0.235f;
            using (var path = new GraphicsPath())
            {
                float d = radius * 2;
                path.AddArc(rect.X, rect.Y, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();

                var c1 = Color.FromArgb(255, 79, 70, 229);
                var c2 = Color.FromArgb(255, 124, 58, 237);
                var c3 = Color.FromArgb(255, 168, 85, 247);
                using (var brush = new LinearGradientBrush(new PointF(0, 0), new PointF(size, size), c1, c3))
                {
                    var blend = new ColorBlend(3);
                    blend.Colors = new[] { c1, c2, c3 };
                    blend.Positions = new[] { 0f, 0.62f, 1f };
                    brush.InterpolationColors = blend;
                    g.FillPath(brush, path);
                }
            }

            using (var glow = new SolidBrush(Color.FromArgb(28, 255, 255, 255)))
                g.FillEllipse(glow, size * 0.50f, -size * 0.18f, size * 0.85f, size * 0.85f);

            string glyph = ((char)0x77E5).ToString();
            using (var family = new FontFamily("Microsoft YaHei"))
            using (var font = new Font(family, size * 0.54f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var shadow = new SolidBrush(Color.FromArgb(36, 20, 15, 80)))
            {
                float y = size * 0.035f;
                g.DrawString(glyph, font, shadow, new RectangleF(0, y + Math.Max(1f, size * 0.015f), size, size), sf);
                g.DrawString(glyph, font, Brushes.White, new RectangleF(0, y, size, size), sf);
            }

            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }
    }
}
'@

Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing
[TikuIconGen]::Generate($outFile, (Join-Path $outDir "app.png"))
Write-Output "Icon generated: $outFile ($((Get-Item $outFile).Length) bytes)"
