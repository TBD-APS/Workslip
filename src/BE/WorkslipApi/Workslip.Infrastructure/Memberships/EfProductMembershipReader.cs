using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using Workslip.Application.Memberships;
using Workslip.Domain;
using Workslip.Domain.Models;
using Workslip.Infrastructure.Schema;

namespace Workslip.Infrastructure.Memberships;

public sealed class EfProductMembershipReader(SqlDbContext database) : IProductMembershipReader
{
    private const int MaximumRows = 2000;

    public async Task<Result<NativeMembershipSnapshot>> ReadAsync(MembershipScope scope, string client, string identityIssuer,
        Guid actor, CancellationToken cancellationToken)
    {
        var organization = scope.NativeOrganizationId;
        var users = database.Users.AsNoTracking().Where(user => user.OrganizationId == organization);
        var filials = database.Set<OrganizationFilialRow>().AsNoTracking()
            .Where(filial => filial.OrganizationId == organization);
        var candidates = users.Where(user => user.EntraId.ToLower() == actor.ToString("D"));
        async Task<string?> AdminKind()
        {
            var matches = await candidates.Select(user => new { user.Role, user.UserKind, user.FilialId })
                .Take(2).ToArrayAsync(cancellationToken);
            return matches.Length == 1 && string.Equals(matches[0].Role, Roles.Admin, StringComparison.OrdinalIgnoreCase)
                && await filials.AnyAsync(filial => filial.Id == matches[0].FilialId, cancellationToken)
                ? UserKinds.Normalize(matches[0].UserKind) : null;
        }

        var actorKind = await AdminKind();
        if (actorKind is null) return Result<NativeMembershipSnapshot>.Forbidden();
        if (!await database.Organizations.AsNoTracking().AnyAsync(item => item.Id == organization, cancellationToken))
            return Result<NativeMembershipSnapshot>.NotFound();

        var observedAt = DateTimeOffset.UtcNow;
        var members = await (
            from user in users
            where user.UserKind == actorKind && user.Role != Roles.Superadmin
            join branch in filials on user.FilialId equals branch.Id into matches
            from branch in matches.DefaultIfEmpty()
            orderby user.Id
            select new { user.Id, user.DisplayName, user.EntraId, user.Role, user.FilialId, Filial = branch == null ? null : branch.Name })
            .Take(MaximumRows + 1).ToArrayAsync(cancellationToken);
        if (members.Length > MaximumRows || members.Any(member => member.FilialId == Guid.Empty || string.IsNullOrWhiteSpace(member.Filial)))
            return Result<NativeMembershipSnapshot>.Unavailable();

        var invites = await database.InviteTokens.AsNoTracking()
            .Where(invite => invite.OrganizationId == organization && !invite.Consumed
                && invite.UserKind == actorKind && invite.Role != Roles.Superadmin)
            .OrderBy(invite => invite.Id)
            .Select(invite => new { invite.Id, invite.EntraUserId, invite.Role, invite.RevokedAt, invite.ExpiresAt })
            .Take(MaximumRows - members.Length + 1).ToArrayAsync(cancellationToken);
        if (members.Length + invites.Length > MaximumRows) return Result<NativeMembershipSnapshot>.Unavailable();
        if (await AdminKind() != actorKind) return Result<NativeMembershipSnapshot>.Forbidden();

        var rows = members.Select(member =>
        {
            var role = KnownRole(member.Role);
            var subject = Subject(member.EntraId);
            return new NativeMembership(member.Id, string.IsNullOrWhiteSpace(member.DisplayName) ? null : member.DisplayName,
                subject is null ? null : identityIssuer, subject, role, member.FilialId, member.Filial,
                subject is not null && role.Count > 0 ? "effective" : "unknown");
        }).Concat(invites.Select(invite =>
        {
            var subject = Subject(invite.EntraUserId);
            return new NativeMembership(invite.Id, null, subject is null ? null : identityIssuer, subject,
                KnownRole(invite.Role), null, null, invite.RevokedAt is not null || invite.ExpiresAt <= observedAt ? "denied" : "invited");
        })).ToArray();
        return Result.Success(new NativeMembershipSnapshot(1, scope.InstallationId, scope.OrganizationId,
            organization, client, observedAt, rows));
    }

    private static Guid? Subject(string? value) =>
        Guid.TryParseExact(value, "D", out var subject) && subject != Guid.Empty ? subject : null;

    private static IReadOnlyList<string> KnownRole(string? role) => role?.Trim().ToLowerInvariant() switch
    {
        "admin" => [Roles.Admin],
        "user" => [Roles.User],
        "auditor" => [Roles.Auditor],
        _ => [],
    };
}
