using Ardalis.Result;

namespace Workslip.Application.Memberships;

public sealed record MembershipScope(Guid InstallationId, Guid OrganizationId, Guid NativeOrganizationId);

public sealed record NativeMembership(Guid Id, string? Name, string? IdentityIssuer, Guid? IdentitySubject,
    IReadOnlyList<string> Roles, Guid? FilialId, string? Filial, string Status);

public sealed record NativeMembershipSnapshot(int Version, Guid InstallationId, Guid OrganizationId, Guid NativeOrganizationId,
    string ClientId, DateTimeOffset ObservedAt, IReadOnlyList<NativeMembership> Members);

public interface IProductMembershipReader
{
    Task<Result<NativeMembershipSnapshot>> ReadAsync(MembershipScope scope, string client, string identityIssuer,
        Guid actor, CancellationToken cancellationToken);
}
