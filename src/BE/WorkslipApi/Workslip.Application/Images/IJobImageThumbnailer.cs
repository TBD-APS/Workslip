namespace Workslip.Application.Images;

public interface IJobImageThumbnailer
{
    Task<byte[]?> CreateAsync(Stream content, string contentType, CancellationToken cancellationToken);
}
