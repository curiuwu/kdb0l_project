using Microsoft.AspNetCore.Identity;

namespace FridgeChef.Api;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";
    public bool IsDisabled { get; set; }
    public UserPreferences? Preferences { get; set; }
}
