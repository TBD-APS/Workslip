using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using SkiaSharp;
using Workslip.Infrastructure.Storage;
using Xunit;

namespace Workslip.Tests.Images;

public sealed class JobThumbnailStorageTests
{
    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg, "image/jpeg")]
    [InlineData(SKEncodedImageFormat.Png, "image/png")]
    [InlineData(SKEncodedImageFormat.Webp, "image/webp")]
    public async Task GeneratesSmallJpegAndRejectsOversizedOrUnreadableImages(
        SKEncodedImageFormat format, string mime)
    {
        var thumbnailer = new BoundedJobImageThumbnailer();
        using var source = new MemoryStream(Picture(1600, 900, format));
        var bytes = await thumbnailer.CreateAsync(source, mime, default);
        Assert.NotNull(bytes);
        Assert.InRange(bytes.Length, 1, 128 * 1024);
        using var preview = SKBitmap.Decode(bytes);
        Assert.Equal(320, preview.Width);
        Assert.Equal(180, preview.Height);

        using var oversized = new MemoryStream(Picture(8193, 8, SKEncodedImageFormat.Png));
        Assert.Null(await thumbnailer.CreateAsync(oversized, "image/png", default));
        using var invalid = new MemoryStream([0xff, 0xd8, 0xff, 0x00]);
        Assert.Null(await thumbnailer.CreateAsync(invalid, "image/jpeg", default));
    }

    [Fact]
    public async Task LocalPairIsPrivateToTheJobAndTenantAndBothRepresentationsAreCleaned()
    {
        var root = Directory.CreateTempSubdirectory("workslip-gallery-");
        try
        {
            LocalImageStorage store = new(new ConfigurationBuilder().Build(), new TestEnvironment(root.FullName));
            var tenant = Guid.NewGuid();
            var otherTenant = Guid.NewGuid();
            var job = Guid.NewGuid();
            var image = Guid.NewGuid();
            var original = Picture(1600, 900, SKEncodedImageFormat.Png);
            using var content = new MemoryStream(original);
            var generated = await new BoundedJobImageThumbnailer().CreateAsync(content, "image/png", default);
            Assert.NotNull(generated);
            content.Position = 0;
            await store.UploadJobImageAsync(tenant, job, image, content, "image/png", generated, default);
            Assert.Single(await store.ListJobImagesAsync(tenant, job, default));
            Assert.Null(await store.GetJobImageAsync(otherTenant, job, image, default, thumbnail: true));
            Assert.Null(await store.GetJobImageAsync(tenant, Guid.NewGuid(), image, default, thumbnail: true));
            Assert.Equal(original, await ReadAsync(thumbnail: false));
            Assert.Equal(generated, await ReadAsync(thumbnail: true));

            var pair = Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories);
            var derived = Assert.Single(pair, path => path.EndsWith(".thumbnail", StringComparison.Ordinal));
            File.Delete(derived); // pre-feature record: original exists with no derivative
            Assert.Equal(original, await ReadAsync(thumbnail: true));
            await File.WriteAllBytesAsync(derived, generated);
            await store.DeleteJobImageAsync(tenant, job, image, default);
            Assert.Empty(Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories));
            Assert.Null(await store.GetJobImageAsync(tenant, job, image, default, thumbnail: true));

            content.Position = 0;
            await store.UploadJobImageAsync(tenant, job, image, content, "image/png", generated, default);
            await store.DeleteJobImagesAsync(tenant, job, default);
            Assert.Empty(Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories));

            async Task<byte[]> ReadAsync(bool thumbnail)
            {
                var result = await store.GetJobImageAsync(tenant, job, image, default, thumbnail);
                Assert.NotNull(result);
                await using var stream = result.Content;
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer);
                return buffer.ToArray();
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static byte[] Picture(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.CornflowerBlue);
        using var paint = new SKPaint { Color = SKColors.Salmon };
        canvas.DrawRect(0, 0, width / 2f, height / 2f, paint);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Workslip";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
