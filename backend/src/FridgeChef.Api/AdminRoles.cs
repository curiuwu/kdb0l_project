using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

internal static class AdminRoles
{
    public const string Admin = "Admin";
    public const string Editor = "CatalogEditor";
    public const string User = "User";

    public static async Task<ILookup<Guid, string>> ForUsersAsync(FridgeChefDbContext db, Guid[] userIds,
        CancellationToken ct)
    {
        var assignments = await (from membership in db.Set<IdentityUserRole<Guid>>()
                                 join role in db.Roles on membership.RoleId equals role.Id
                                 where userIds.Contains(membership.UserId)
                                 select new { membership.UserId, role.Name }).ToListAsync(ct);
        return assignments.Where(item => item.Name is not null).ToLookup(item => item.UserId, item => item.Name!);
    }

    public static async Task<IResult> UpdateAsync(Guid id, AdminUserRoleRequest request, ClaimsPrincipal principal,
        FridgeChefDbContext db, UserManager<ApplicationUser> users, CancellationToken ct)
    {
        if (request.Role is not (Admin or Editor or User))
            throw new ArgumentException("Выберите допустимую роль.");

        var actorId = EndpointMappings.UserId(principal);
        if (actorId == id)
            throw new ArgumentException("Изменить собственную роль нельзя.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var actor = await db.Users.FindAsync([actorId], ct);
        if (actor is null || actor.IsDisabled || !await users.IsInRoleAsync(actor, Admin)) return Results.Forbid();
        var user = await db.Users.FindAsync([id], ct) ?? throw new KeyNotFoundException("Пользователь не найден.");

        var existingRoles = await users.GetRolesAsync(user);
        if (existingRoles.Count == 1 && existingRoles[0] == request.Role) return Results.NoContent();

        if (!existingRoles.Contains(request.Role))
            EnsureUpdated(await users.AddToRoleAsync(user, request.Role));

        var previousRoles = existingRoles.Where(role => role != request.Role).ToList();
        if (previousRoles.Count > 0) EnsureUpdated(await users.RemoveFromRolesAsync(user, previousRoles));

        EnsureUpdated(await users.UpdateSecurityStampAsync(user));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static void EnsureUpdated(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new DbUpdateConcurrencyException("Учётную запись не удалось обновить. Повторите операцию.");
    }
}

public sealed record AdminUserRoleRequest(string Role);
