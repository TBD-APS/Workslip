using Workslip.Application.Images;

namespace Workslip.Tests.Images;

internal sealed class RejectUnexpectedThumbnailer : IJobImageThumbnailer
{
    public Task<byte[]?> CreateAsync(Stream content, string contentType, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("This scenario must not decode an image.");
}
