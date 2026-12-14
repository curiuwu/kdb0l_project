using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FridgeChef.Api;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDataProtection();
builder.Services.AddOptions<KeyManagementOptions>().Configure<IConfiguration, ILoggerFactory>((options, config, logger) =>
{
    var directory = Directory.CreateDirectory(config["DataProtection:KeyPath"] ?? "data/keys");
    options.XmlRepository = new FileSystemXmlRepository(directory, logger);
});
builder.Services.AddDbContext<FridgeChefDbContext>((services, options) =>
{
    var connection = services.GetRequiredService<IConfiguration>().GetConnectionString("Sqlite")
        ?? throw new InvalidOperationException("ConnectionStrings:Sqlite не задана.");
    var source = new SqliteConnectionStringBuilder(connection).DataSource;
    if (!string.IsNullOrWhiteSpace(source) && source != ":memory:")
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(source))!);
    options.UseSqlite(connection);
});
builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 8;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
}).AddEntityFrameworkStores<FridgeChefDbContext>().AddClaimsPrincipalFactory<LocalClaimsPrincipalFactory>();
builder.Services.AddScoped<SeedService>();
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "fridgechef.auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
    options.Events.OnValidatePrincipal = async context =>
    {
        await SecurityStampValidator.ValidatePrincipalAsync(context);
        if (context.Principal is null) return;
        var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.GetUserAsync(context.Principal);
        if (user is { IsDisabled: false }) return;
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
    };
});
builder.Services.AddAntiforgery(o => { o.HeaderName = "X-CSRF-TOKEN"; o.Cookie.Name = "fridgechef.csrf"; }); builder.Services.AddAuthorization(); builder.Services.AddScoped<IRecommendationService, RecommendationService>(); builder.Services.AddValidation();
builder.Services.Configure<ForwardedHeadersOptions>(o => { o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto; });
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins("http://localhost:5173").AllowAnyHeader().AllowAnyMethod().AllowCredentials())); builder.Services.AddOpenApi(); builder.Services.AddSwaggerGen(); builder.Services.AddRateLimiter(o => { o.RejectionStatusCode = 429; o.OnRejected = async (context, _) => await Results.Problem(statusCode: 429, title: "Слишком много запросов.").ExecuteAsync(context.HttpContext); o.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })); });
var app = builder.Build();
app.UseExceptionHandler(e => e.Run(async c => { var error = c.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error; var status = error switch { KeyNotFoundException => 404, ArgumentException => 400, DbUpdateConcurrencyException => 409, _ => 500 }; await Results.Problem(statusCode: status, title: status == 500 ? "Внутренняя ошибка сервера" : error?.Message).ExecuteAsync(c); }));
app.UseForwardedHeaders(); app.UseDefaultFiles(); app.UseStaticFiles(); app.UseCors(); app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.UseAntiforgery(); if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }
app.Use(async (context, next) => { if (context.Request.Path.StartsWithSegments("/api/v1") && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method)) { try { await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context); } catch (AntiforgeryValidationException) { context.Response.StatusCode = StatusCodes.Status400BadRequest; await context.Response.WriteAsJsonAsync(new { title = "Недействительный CSRF-токен", status = 400 }); return; } } await next(); });
app.MapGet("/health", async (FridgeChefDbContext db, CancellationToken ct) => await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "Healthy" }) : Results.Problem(statusCode: 503, title: "База данных недоступна.")).AllowAnonymous(); if (app.Environment.IsDevelopment()) app.MapOpenApi();
var api = app.MapGroup("/api/v1");
api.MapGet("/auth/csrf", (IAntiforgery xsrf, HttpContext c) => { var tokens = xsrf.GetAndStoreTokens(c); return Results.Ok(new { token = tokens.RequestToken }); }).AllowAnonymous();
api.MapPost("/auth/register", async (RegisterRequest request, UserManager<ApplicationUser> users, FridgeChefDbContext db, CancellationToken ct) =>
{
    if (request.Password != request.ConfirmPassword)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["confirmPassword"] = ["Пароли не совпадают."] });
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var user = new ApplicationUser { UserName = request.Email, Email = request.Email, DisplayName = request.DisplayName };
    var result = await users.CreateAsync(user, request.Password);
    if (!result.Succeeded)
        return Results.ValidationProblem(result.Errors.GroupBy(error => error.Code)
            .ToDictionary(group => group.Key, group => group.Select(error => error.Description).ToArray()));
    AdminRoles.EnsureUpdated(await users.AddToRoleAsync(user, AdminRoles.User));
    await tx.CommitAsync(ct);
    return Results.Created("/api/v1/auth/me", new { id = user.Id, displayName = user.DisplayName, email = user.Email });
}).AllowAnonymous();
api.MapPost("/auth/login", async (LoginRequest request, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn) =>
{
    var user = await users.FindByEmailAsync(request.Email);
    if (user is not null && !user.IsDisabled && (await signIn.PasswordSignInAsync(user, request.Password, true, true)).Succeeded)
        return Results.NoContent();
    return Results.Problem(statusCode: 401, title: "Неверный email или пароль.");
}).AllowAnonymous().RequireRateLimiting("auth");
api.MapPost("/auth/logout", async (SignInManager<ApplicationUser> signIn) => { await signIn.SignOutAsync(); return Results.NoContent(); }).RequireAuthorization();
api.MapGet("/auth/me", async (ClaimsPrincipal p, UserManager<ApplicationUser> users) => { var u = await users.GetUserAsync(p); return u is null ? Results.Unauthorized() : Results.Ok(new { id = u.Id, displayName = u.DisplayName, email = u.Email, roles = await users.GetRolesAsync(u) }); }).RequireAuthorization();
api.MapPut("/auth/profile", async (UpdateProfileRequest r, ClaimsPrincipal p, UserManager<ApplicationUser> users) => { var u = await users.GetUserAsync(p); if (u is null) return Results.Unauthorized(); u.DisplayName = r.DisplayName; await users.UpdateAsync(u); return Results.NoContent(); }).RequireAuthorization();
api.MapPut("/auth/password", async (ChangePasswordRequest r, ClaimsPrincipal p, UserManager<ApplicationUser> users) => { if (r.NewPassword != r.ConfirmPassword) return Results.ValidationProblem(new Dictionary<string, string[]> { ["confirmPassword"] = ["Пароли не совпадают."] }); var u = await users.GetUserAsync(p); if (u is null) return Results.Unauthorized(); var result = await users.ChangePasswordAsync(u, r.CurrentPassword, r.NewPassword); return result.Succeeded ? Results.NoContent() : Results.ValidationProblem(result.Errors.ToDictionary(x => x.Code, x => new[] { x.Description })); }).RequireAuthorization();
api.MapGet("/ingredient-categories", async (FridgeChefDbContext db) => Results.Ok(await db.IngredientCategories.OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Slug }).ToListAsync())).AllowAnonymous();
api.MapGet("/ingredients", async (FridgeChefDbContext db) => Results.Ok(await db.Ingredients.Where(x => x.IsActive).Include(x => x.Category).OrderBy(x => x.Name).Select(x => new IngredientDto(x.Id, x.Name, x.Category.Name, UnitConversion.Display(x.BaseUnit))).ToListAsync())).AllowAnonymous();
api.MapGet("/ingredients/{id:guid}", async (Guid id, FridgeChefDbContext db) => { var ingredient = await db.Ingredients.Where(x => x.IsActive && x.Id == id).Include(x => x.Category).FirstOrDefaultAsync() ?? throw new KeyNotFoundException("Ингредиент не найден."); return Results.Ok(new IngredientDto(ingredient.Id, ingredient.Name, ingredient.Category.Name, UnitConversion.Display(ingredient.BaseUnit))); }).AllowAnonymous();
api.MapGet("/ingredients/search", async (string? query, FridgeChefDbContext db, CancellationToken ct) =>
{
    var term = UnitConversion.Normalize(query ?? "");
    var items = await db.Ingredients.AsNoTracking().Include(item => item.Category)
        .Where(item => item.IsActive).ToListAsync(ct);
    var results = items.Select(item => new
        {
            Item = item,
            ExactName = item.NormalizedName == term,
            ExactAlias = item.Aliases.Any(alias => alias.NormalizedAlias == term),
            NamePrefix = item.NormalizedName.StartsWith(term, StringComparison.Ordinal),
            TextMatch = item.NormalizedName.Contains(term, StringComparison.Ordinal)
                || item.Aliases.Any(alias => alias.NormalizedAlias.Contains(term, StringComparison.Ordinal)),
            CategoryMatch = term.Length > 0 && (UnitConversion.Normalize(item.Category.Name) == term
                || item.Category.Slug == term || (item.Category.Slug == "fish" && term is "рыб" or "рыба" or "рыбы"))
        })
        .Where(result => result.TextMatch || result.CategoryMatch)
        .OrderByDescending(result => result.ExactName)
        .ThenByDescending(result => result.ExactAlias)
        .ThenByDescending(result => result.CategoryMatch)
        .ThenByDescending(result => result.NamePrefix)
        .ThenBy(result => result.Item.Name).ThenBy(result => result.Item.Id)
        .Where((result, index) => index < 20 || result.CategoryMatch)
        .Select(result => result.Item);
    return Results.Ok(results.Select(item => new IngredientDto(item.Id, item.Name, item.Category.Name,
        UnitConversion.Display(item.BaseUnit), item.ImageUrl)));
}).AllowAnonymous();
api.MapFridge(); api.MapRecipes(); api.MapPersonalEndpoints(); api.MapAdminEndpoints();
app.MapFallback(async context =>
{
    var root = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
    var file = Path.Combine(root, "index.html");
    if (context.Request.Path.StartsWithSegments("/api") || !File.Exists(file))
    {
        await Results.Problem(statusCode: 404, title: "Страница не найдена.").ExecuteAsync(context);
        return;
    }
    await Results.File(file, "text/html").ExecuteAsync(context);
});
if (app.Configuration.GetValue("Database:Migrate", false))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<FridgeChefDbContext>();
    await db.Database.MigrateAsync();
    var seed = scope.ServiceProvider.GetRequiredService<SeedService>();
    await seed.EnsureRolesAsync();
    if (app.Configuration.GetValue("Database:Seed", false)) await seed.SeedAsync(CancellationToken.None);
}
if (app.Configuration.GetValue("Database:InitializeOnly", false)) return;
app.Run();
public partial class Program { }
