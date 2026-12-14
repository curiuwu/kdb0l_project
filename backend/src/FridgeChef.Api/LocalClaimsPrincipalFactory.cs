using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace FridgeChef.Api;

internal sealed class LocalClaimsPrincipalFactory(UserManager<ApplicationUser> users, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser>(users, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var claims = Options.ClaimsIdentity;
        var identity = new ClaimsIdentity(IdentityConstants.ApplicationScheme, claims.UserNameClaimType, claims.RoleClaimType);
        identity.AddClaim(new Claim(claims.UserIdClaimType, await UserManager.GetUserIdAsync(user)));
        identity.AddClaim(new Claim(claims.UserNameClaimType, await UserManager.GetUserNameAsync(user) ?? ""));
        if (await UserManager.GetEmailAsync(user) is { } email)
            identity.AddClaim(new Claim(claims.EmailClaimType, email));
        identity.AddClaim(new Claim(claims.SecurityStampClaimType, await UserManager.GetSecurityStampAsync(user)));

        foreach (var role in await UserManager.GetRolesAsync(user))
            identity.AddClaim(new Claim(claims.RoleClaimType, role));

        return identity;
    }
}
