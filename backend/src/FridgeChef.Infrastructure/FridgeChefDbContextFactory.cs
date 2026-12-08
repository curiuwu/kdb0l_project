using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FridgeChef.Api;

public sealed class FridgeChefDbContextFactory : IDesignTimeDbContextFactory<FridgeChefDbContext>
{
    public FridgeChefDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Sqlite") ?? "Data Source=fridgechef.design.db";
        return new FridgeChefDbContext(new DbContextOptionsBuilder<FridgeChefDbContext>().UseSqlite(connection).Options);
    }
}
