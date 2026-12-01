using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Workslip.Application.Images;

namespace Workslip.Infrastructure.Storage;

public sealed class AzureBlobImageStorage : IImageStorage
{
    private const string DefaultContainerName = "uploads";
    private readonly BlobContainerClient _container;
    private readonly ILogger<AzureBlobImageStorage> _logger;

    public AzureBlobImageStorage(
        IConfiguration configuration,
        TokenCredential credential,
        ILogger<AzureBlobImageStorage> logger)
    {
        _logger = logger;
        var accountName = configuration["Azure:DocumentFileStorage:StorageAccountName"];
        if (string.IsNullOrWhiteSpace(accountName))
        {
            throw new InvalidOperationException("Azure:DocumentFileStorage:StorageAccountName is required for image storage.");
        }

        var containerName = configuration["Azure:DocumentFileStorage:ContainerName"];
        if (string.IsNullOrWhiteSpace(containerName))
        {
            containerName = DefaultContainerName;
        }

        _container = new BlobContainerClient(
            new Uri($"https://{accountName}.blob.core.windows.net/{containerName}"),
            credential);
    }

    private static bool IsContainerNotFound(RequestFailedException exception) =>
        exception.Status == 404
        && string.Equals(exception.ErrorCode, "ContainerNotFound", StringComparison.Ordinal);

    private InvalidOperationException ContainerMissing(RequestFailedException exception) =>
        new(
            $"Blob container '{_container.Name}' does not exist. Verify Azure:DocumentFileStorage:ContainerName and that the infrastructure reconcile has provisioned the container.",
            exception);

    public async Task<IReadOnlyList<ImageInfoResponse>> ListJobImagesAsync(
        Guid organizationId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var prefix = JobImagePrefix(organizationId, jobId);
        var images = new List<ImageInfoResponse>();

        try
        {
            await foreach (var blob in _container.GetBlobsAsync(
                               BlobTraits.None,
                               BlobStates.None,
                               prefix,
                               cancellationToken))
            {
                var idText = blob.Name[prefix.Length..];
                if (!Guid.TryParseExact(idText, "N", out var imageId))
                {
                    continue;
                }

                var contentType = blob.Properties.ContentType;
                var contentLength = blob.Properties.ContentLength;
                if (string.IsNullOrWhiteSpace(contentType) || contentLength is null)
                {
                    continue;
                }

                images.Add(new ImageInfoResponse(
                    imageId,
                    contentType,
                    contentLength.Value,
                    blob.Properties.CreatedOn ?? blob.Properties.LastModified ?? DateTimeOffset.MinValue));
            }
        }
        catch (RequestFailedException exception) when (IsContainerNotFound(exception))
        {
            throw ContainerMissing(exception);
        }

        return images
            .OrderBy(image => image.CreatedAt)
            .ToArray();
    }

    public async Task<ImageInfoResponse> UploadJobImageAsync(
        Guid organizationId,
        Guid jobId,
        Guid imageId,
        Stream content,
        string contentType,
        byte[] thumbnail,
        CancellationToken cancellationToken)
    {
        var name = JobImageName(organizationId, jobId, imageId);
        var originalBlob = _container.GetBlobClient(name);
        var thumbnailBlob = _container.GetBlobClient(name + ".thumbnail");
        try
        {
            await using var derivative = new MemoryStream(thumbnail, writable: false);
            await thumbnailBlob.UploadAsync(derivative, ImageUploadOptions("image/jpeg"), cancellationToken);
            var uploaded = await originalBlob.UploadAsync(content, ImageUploadOptions(contentType), cancellationToken);
            return new ImageInfoResponse(imageId, contentType, content.Length, uploaded.Value.LastModified);
        }
        catch
        {
            // The original is the commit marker. If its upload outcome is unknown, keep
            // a committed pair and otherwise compensate the derivative independently of the request.
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (!(await originalBlob.ExistsAsync(cleanup.Token)).Value)
                {
                    await thumbnailBlob.DeleteIfExistsAsync(cancellationToken: cleanup.Token);
                }
            }
            catch (Exception cleanupError)
            {
                _logger.LogWarning("Could not reconcile a failed job thumbnail upload ({ExceptionType}).",
                    cleanupError.GetType().Name);
            }

            throw;
        }
    }

    public async Task<ImageFileResponse?> GetJobImageAsync(
        Guid organizationId,
        Guid jobId,
        Guid imageId,
        CancellationToken cancellationToken,
        bool thumbnail = false)
    {
        var name = JobImageName(organizationId, jobId, imageId);
        if (!thumbnail)
        {
            return await GetFileAsync(name, cancellationToken);
        }

        var derivative = await GetFileAsync(name + ".thumbnail", cancellationToken);
        if (derivative is null)
        {
            // Existing images never get decoded on read.
            return await GetFileAsync(name, cancellationToken);
        }

        try
        {
            if ((await _container.GetBlobClient(name).ExistsAsync(cancellationToken)).Value)
            {
                return derivative;
            }

            await derivative.Content.DisposeAsync();
            return null;
        }
        catch
        {
            await derivative.Content.DisposeAsync();
            throw;
        }
    }

    public async Task DeleteJobImageAsync(
        Guid organizationId,
        Guid jobId,
        Guid imageId,
        CancellationToken cancellationToken)
    {
        var name = JobImageName(organizationId, jobId, imageId);
        await _container.DeleteBlobIfExistsAsync(name + ".thumbnail", cancellationToken: cancellationToken);
        await _container.DeleteBlobIfExistsAsync(name, cancellationToken: cancellationToken);
    }

    public async Task DeleteJobImagesAsync(
        Guid organizationId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var prefix = JobImagePrefix(organizationId, jobId);
        try
        {
            await foreach (var blob in _container.GetBlobsAsync(
                               BlobTraits.None,
                               BlobStates.None,
                               prefix,
                               cancellationToken))
            {
                await _container.DeleteBlobIfExistsAsync(blob.Name, cancellationToken: cancellationToken);
            }
        }
        catch (RequestFailedException exception) when (IsContainerNotFound(exception))
        {
            throw ContainerMissing(exception);
        }
    }

    public async Task UploadProfileImageAsync(
        Guid organizationId,
        Guid userId,
        Stream content,
        string contentType,
        CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(ProfileImageName(organizationId, userId));
        await blob.UploadAsync(
            content,
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = contentType }
            },
            cancellationToken);
    }

    public Task<ImageFileResponse?> GetProfileImageAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken) =>
        GetFileAsync(ProfileImageName(organizationId, userId), cancellationToken);

    public async Task DeleteProfileImageAsync(
        Guid organizationId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        await _container.DeleteBlobIfExistsAsync(
            ProfileImageName(organizationId, userId),
            cancellationToken: cancellationToken);
    }

    private async Task<ImageFileResponse?> GetFileAsync(
        string blobName,
        CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(blobName);

        try
        {
            var download = await blob.DownloadStreamingAsync(cancellationToken: cancellationToken);
            var details = download.Value.Details;
            return new ImageFileResponse(
                download.Value.Content,
                details.ContentType ?? "application/octet-stream",
                details.ContentLength);
        }
        catch (RequestFailedException exception) when (IsContainerNotFound(exception))
        {
            throw ContainerMissing(exception);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    private static BlobUploadOptions ImageUploadOptions(string contentType) =>
        new() { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } };

    private static string JobImagePrefix(Guid organizationId, Guid jobId) =>
        $"organizations/{organizationId:N}/jobs/{jobId:N}/images/";

    private static string JobImageName(Guid organizationId, Guid jobId, Guid imageId) =>
        $"{JobImagePrefix(organizationId, jobId)}{imageId:N}";

    private static string ProfileImageName(Guid organizationId, Guid userId) =>
        $"organizations/{organizationId:N}/users/{userId:N}/profile";
}
