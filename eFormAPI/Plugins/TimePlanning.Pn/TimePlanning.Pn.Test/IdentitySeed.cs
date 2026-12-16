using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using TimePlanning.Pn.Infrastructure.Helpers;

#nullable enable
namespace TimePlanning.Pn.Test;

/// <summary>Seeds Identity users, roles and logins into a BaseDbContext; shared by the fixtures
/// that need a caller (fictional data only).</summary>
internal static class IdentitySeed
{
    public static async Task<EformUser> SeedUserAsync(BaseDbContext db, string email,
        string? roleName = null, bool isActive = true)
    {
        var user = new EformUser
        {
            UserName = email,
            Email = email,
            FirstName = "Test",
            LastName = "User",
            IsActive = isActive
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        if (roleName != null)
        {
            var role = new EformRole { Name = roleName, NormalizedName = roleName.ToUpperInvariant() };
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            db.UserRoles.Add(new EformUserRole { UserId = user.Id, RoleId = role.Id });
            await db.SaveChangesAsync();
        }

        return user;
    }

    /// <summary>The one marker that makes a caller a delegated principal.</summary>
    public static Task SeedDelegatedLoginAsync(BaseDbContext db, EformUser user) =>
        SeedLoginAsync(db, user, SiteScopeResolver.DelegatedLoginProvider, $"advisor-{user.Id}");

    public static async Task SeedLoginAsync(BaseDbContext db, EformUser user, string provider, string providerKey)
    {
        db.UserLogins.Add(new IdentityUserLogin<int>
        {
            UserId = user.Id,
            LoginProvider = provider,
            ProviderKey = providerKey,
            ProviderDisplayName = provider
        });
        await db.SaveChangesAsync();
    }
}
