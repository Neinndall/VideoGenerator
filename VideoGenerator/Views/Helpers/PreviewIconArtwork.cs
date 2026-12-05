using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System;
using System.IO;
using System.Numerics;

namespace VideoGenerator.Views.Helpers
{
    /// <summary>
    /// Preview-only artwork for the HUD Designer. Renders a crisp dark obsidian-navy
    /// emblem with a cyan dialogue icon using ImageSharp so it requires no UI thread.
    /// </summary>
    internal static class PreviewIconArtwork
    {
        public static string EnsureCreated(string path)
        {
            if (File.Exists(path)) return path;

            const int size = 360;
            using var image = new Image<Rgba32>(size, size);

            image.Mutate(ctx =>
            {
                // Deep obsidian-navy gradient tile inset by 6px so outer corners remain transparent
                var bgBrush = new LinearGradientBrush(
                    new PointF(0, 0),
                    new PointF(size, size),
                    GradientRepetitionMode.None,
                    new ColorStop(0f, Color.ParseHex("#17283D")),
                    new ColorStop(1f, Color.ParseHex("#0C1422")));

                var tileRect = new RectangularPolygon(6f, 6f, size - 12f, size - 12f);
                ctx.Fill(bgBrush, tileRect);
                ctx.Draw(Color.ParseHex("#34506A"), 3f, tileRect);

                // Subtle inner circular medallion
                var circle = new EllipsePolygon(size / 2f, size / 2f, 108f);
                ctx.Fill(Color.ParseHex("#20354C"), circle);
                ctx.Draw(Color.ParseHex("#38BDF8"), 3f, circle);

                // Crisp cyan dialogue bubble glyph
                var bubbleRect = new RectangularPolygon(122f, 126f, 116f, 84f);
                ctx.Draw(Color.ParseHex("#B8E8FF"), 8f, bubbleRect);

                // Three horizontal text bars inside the bubble
                ctx.DrawLine(Color.ParseHex("#B8E8FF"), 7f, new PointF(144f, 152f), new PointF(216f, 152f));
                ctx.DrawLine(Color.ParseHex("#B8E8FF"), 7f, new PointF(144f, 172f), new PointF(204f, 172f));
                ctx.DrawLine(Color.ParseHex("#B8E8FF"), 7f, new PointF(144f, 192f), new PointF(186f, 192f));

                // Speech bubble tail
                var tail = new Polygon(new LinearLineSegment(
                    new PointF(148f, 210f),
                    new PointF(148f, 238f),
                    new PointF(180f, 210f)));
                ctx.Fill(Color.ParseHex("#B8E8FF"), tail);
            });

            string directory = System.IO.Path.GetDirectoryName(path)
                ?? throw new ArgumentException("A full preview asset path is required.", nameof(path));
            Directory.CreateDirectory(directory);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                image.SaveAsPng(temporary);
                File.Move(temporary, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Created concurrently by another caller.
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            return path;
        }
    }
}
