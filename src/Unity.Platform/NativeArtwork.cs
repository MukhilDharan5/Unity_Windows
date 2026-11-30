using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Unity.Core;
using Windows.Storage.Streams;

namespace Unity.Platform;

internal static class NativeArtwork
{
    public static async Task<JsonObject?> LoadAsync(IRandomAccessStreamReference thumbnail)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var source = await thumbnail.OpenReadAsync().AsTask(timeout.Token).ConfigureAwait(false);
        if (source.Size is 0 or > 8 * 1024 * 1024) return null;
        using var stream = source.AsStreamForRead();
        using var buffer = new MemoryStream();
        var block = new byte[81920]; int count;
        while ((count = await stream.ReadAsync(block, timeout.Token).ConfigureAwait(false)) > 0)
        {
            Wire.Require(buffer.Length + count <= 8 * 1024 * 1024, "Native thumbnail exceeds byte limit");
            buffer.Write(block, 0, count);
        }
        return Encode(buffer.ToArray(), 1024, MediaArtwork.MaxBytes);
    }
    public static JsonObject Encode(byte[] bytes, int edge, int budget)
    {
        using var source = new MemoryStream(bytes);
        using var image = Image.FromStream(source, false, true);
        Wire.Require(image.Width is > 0 and <= 8192 && image.Height is > 0 and <= 8192 && (long)image.Width * image.Height <= 16_777_216, "Native cover dimensions exceed limit");
        var encoder = ImageCodecInfo.GetImageEncoders().Single(x => x.FormatID == ImageFormat.Jpeg.Guid);
        for (var target = edge; target >= 64; target /= 2)
        {
            var scale = Math.Min(1, (double)target / Math.Max(image.Width, image.Height));
            var w = Math.Max(1, (int)Math.Round(image.Width * scale)); var h = Math.Max(1, (int)Math.Round(image.Height * scale));
            using var bitmap = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Black); graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(image, 0, 0, w, h);
            }
            foreach (var quality in new long[] { 92, 85, 80 })
            {
                using var options = new EncoderParameters(1);
                options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                using var jpeg = new MemoryStream(); bitmap.Save(jpeg, encoder, options);
                if (jpeg.Length > budget) continue;
                var encoded = jpeg.ToArray();
                return Wire.Object(("mime", "image/jpeg"), ("width", w), ("height", h), ("data", Convert.ToBase64String(encoded)),
                    ("id", Convert.ToHexStringLower(SHA256.HashData(encoded))));
            }
        }
        throw new InvalidDataException("Native cover exceeds budget");
    }
}
