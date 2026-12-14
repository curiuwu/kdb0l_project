using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace FridgeChef.Api;

public sealed class FridgeChefDbContext(DbContextOptions<FridgeChefDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Ingredient> Ingredients => Set<Ingredient>();
    public DbSet<IngredientCategory> IngredientCategories => Set<IngredientCategory>();
    public DbSet<FridgeItem> FridgeItems => Set<FridgeItem>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeCategory> RecipeCategories => Set<RecipeCategory>();
    public DbSet<RecipeIngredient> RecipeIngredients => Set<RecipeIngredient>();
    public DbSet<RecipeStep> RecipeSteps => Set<RecipeStep>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<ShoppingListItem> ShoppingListItems => Set<ShoppingListItem>();
    public DbSet<CookingHistory> CookingHistory => Set<CookingHistory>();
    public DbSet<UserPreferences> Preferences => Set<UserPreferences>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Ignore<IdentityUserClaim<Guid>>();
        builder.Ignore<IdentityUserLogin<Guid>>();
        builder.Ignore<IdentityUserToken<Guid>>();
        builder.Ignore<IdentityRoleClaim<Guid>>();
        builder.Ignore<IngredientAlias>();
        builder.Ignore<IngredientAllergen>();
        builder.Ignore<CookingHistoryItem>();
        builder.Ignore<UserExcludedIngredient>();
        builder.Ignore<UserAllergen>();

        builder.Entity<Ingredient>(entity =>
        {
            entity.HasIndex(x => x.NormalizedName).IsUnique();
            entity.Property(x => x.Name).HasMaxLength(150);
            entity.Property(x => x.NormalizedName).HasMaxLength(150);
        });

        builder.Entity<FridgeItem>(entity =>
        {
            entity.Property(x => x.Quantity).HasPrecision(12, 3);
            entity.Property(x => x.Version).IsConcurrencyToken().ValueGeneratedNever();
            entity.HasIndex(x => new { x.UserId, x.ExpirationDate });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.ToTable(table => table.HasCheckConstraint("CK_FridgeItems_Quantity", "CAST(Quantity AS NUMERIC) > 0"));
        });
        builder.Entity<RecipeIngredient>(entity =>
        {
            entity.HasKey(x => new { x.RecipeId, x.IngredientId });
            entity.Property(x => x.Quantity).HasPrecision(12, 3);
            entity.ToTable(table => table.HasCheckConstraint("CK_RecipeIngredients_Quantity", "CAST(Quantity AS NUMERIC) > 0"));
        });
        builder.Entity<RecipeStep>(entity => entity.HasIndex(x => new { x.RecipeId, x.StepNumber }).IsUnique());

        builder.Entity<Favorite>(entity =>
        {
            entity.HasKey(x => new { x.UserId, x.RecipeId });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Recipe).WithMany().HasForeignKey(x => x.RecipeId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ShoppingListItem>(entity =>
        {
            entity.Property(x => x.Quantity).HasPrecision(12, 3);
            entity.HasIndex(x => x.UserId);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.ToTable(table => table.HasCheckConstraint("CK_ShoppingListItems_Quantity", "CAST(Quantity AS NUMERIC) > 0"));
        });
        builder.Entity<CookingHistory>(entity =>
        {
            entity.HasIndex(x => new { x.UserId, x.IdempotencyKey }).IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Recipe).WithMany().HasForeignKey(x => x.RecipeId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<UserPreferences>(entity =>
        {
            entity.HasIndex(x => x.UserId).IsUnique();
            entity.HasOne<ApplicationUser>().WithOne(x => x.Preferences).HasForeignKey<UserPreferences>(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<FridgeItem>().Where(x => x.State == EntityState.Modified))
        {
            entry.Entity.Version++;
            entry.Entity.UpdatedAt = DateTimeOffset.UtcNow;
        }
        return base.SaveChangesAsync(cancellationToken);
    }
}
