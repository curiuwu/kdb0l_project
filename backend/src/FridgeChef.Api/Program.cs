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
builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(o => { o.User.RequireUniqueEmail = true; o.Password.RequiredLength = 8; o.Lockout.MaxFailedAccessAttempts = 5; o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15); }).AddEntityFrameworkStores<FridgeChefDbContext>().AddDefaultTokenProviders(); builder.Services.AddScoped<SeedService>();
builder.Services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
builder.Services.ConfigureApplicationCookie(o => { o.Cookie.Name = "fridgechef.auth"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Lax; o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always; o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; }; o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; }; o.Events.OnValidatePrincipal = async c => { var manager = c.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationUser>>(); var user = await manager.GetUserAsync(c.Principal!); if (user is null || user.IsDisabled) { c.RejectPrincipal(); await c.HttpContext.SignOutAsync(); } }; });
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
api.MapPost("/auth/register", async (RegisterRequest r, UserManager<ApplicationUser> users) => { if (r.Password != r.ConfirmPassword) return Results.ValidationProblem(new Dictionary<string, string[]> { ["confirmPassword"] = ["Пароли не совпадают."] }); var u = new ApplicationUser { UserName = r.Email, Email = r.Email, DisplayName = r.DisplayName }; var result = await users.CreateAsync(u, r.Password); if (!result.Succeeded) return Results.ValidationProblem(result.Errors.GroupBy(x => x.Code).ToDictionary(x => x.Key, x => x.Select(e => e.Description).ToArray())); await users.AddToRoleAsync(u, "User"); return Results.Created("/api/v1/auth/me", new { id = u.Id, displayName = u.DisplayName, email = u.Email }); }).AllowAnonymous();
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
    var items = await db.Ingredients.AsNoTracking().Include(x => x.Category).Include(x => x.Aliases)
        .Where(x => x.IsActive && (x.NormalizedName.Contains(term) || x.Aliases.Any(a => a.NormalizedAlias.Contains(term))))
        .OrderByDescending(x => x.NormalizedName == term)
        .ThenByDescending(x => x.Aliases.Any(a => a.NormalizedAlias == term))
        .ThenByDescending(x => x.NormalizedName.StartsWith(term)).ThenBy(x => x.Name).ThenBy(x => x.Id).Take(20).ToListAsync(ct);
    return Results.Ok(items.Select(x => new IngredientDto(x.Id, x.Name, x.Category.Name, UnitConversion.Display(x.BaseUnit), x.ImageUrl)));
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
if (app.Configuration.GetValue("Database:Migrate", false)) { using var scope = app.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<FridgeChefDbContext>(); await db.Database.MigrateAsync(); if (app.Configuration.GetValue("Database:Seed", false)) await scope.ServiceProvider.GetRequiredService<SeedService>().SeedAsync(CancellationToken.None); }
if (app.Configuration.GetValue("Database:InitializeOnly", false)) return;
app.Run();
public partial class Program { }
