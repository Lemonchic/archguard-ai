using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ArchGuard.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace ArchGuard.Api;

public record Credentials(string Name, string Password);
public record CreateAccount(string Name, string Password, string Role = "Developer");

public static class Accounts
{
    const string Issuer = "ArchGuard";
    static readonly PasswordHasher<Account> Hasher = new();

    public static void Register(WebApplicationBuilder builder)
    {
        var secret = builder.Configuration["Jwt:Key"];
        if (!string.IsNullOrEmpty(secret) && Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Jwt__Key must have at least 32 bytes.");
        var key = new SymmetricSecurityKey(string.IsNullOrEmpty(secret)
            ? RandomNumberGenerator.GetBytes(64) : Encoding.UTF8.GetBytes(secret));
        builder.Services.AddSingleton(key);
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = new()
            {
                ValidateIssuerSigningKey = true, IssuerSigningKey = key, ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateIssuer = true, ValidIssuer = Issuer, ValidateAudience = true, ValidAudience = Issuer,
                ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(15), NameClaimType = "name", RoleClaimType = "role"
            };
        });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("manage", policy => policy.RequireRole("Admin", "Architect"))
            .AddPolicy("admin", policy => policy.RequireRole("Admin"));
    }

    static Account Make(CreateAccount data)
    {
        if (string.IsNullOrWhiteSpace(data.Name) || data.Name.Length > 50 ||
            data.Name.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.')) ||
            data.Role is not ("Admin" or "Architect" or "Developer") ||
            string.IsNullOrWhiteSpace(data.Password) || data.Password.Length is < 12 or > 200)
            throw new InvalidDataException("Потрібні коректні ім’я та роль, пароль від 12 до 200 символів.");
        var user = new Account { Name = data.Name.ToLowerInvariant(), Role = data.Role };
        user.PasswordHash = Hasher.HashPassword(user, data.Password);
        return user;
    }

    public static async Task Initialize(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchDb>();
        await db.Database.MigrateAsync();
        if (!await db.Accounts.AnyAsync())
        {
            var password = app.Configuration["Admin:Password"];
            if (string.IsNullOrEmpty(password))
                throw new InvalidOperationException("Set Admin__Password (12+ characters) to create the first administrator.");
            db.Accounts.Add(Make(new(app.Configuration["Admin:Name"] ?? "admin", password, "Admin")));
            await db.SaveChangesAsync();
        }
        // ponytail: одна репліка, джерела лише в пам’яті. Для кількох процесів потрібні стійка черга та оренда завдань.
        await db.Scans.Where(s => s.State == ScanState.Queued || s.State == ScanState.Running)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.State, ScanState.Failed)
                .SetProperty(s => s.Finished, DateTimeOffset.UtcNow)
                .SetProperty(s => s.Error, "Сервер перезапущено. Завантажте джерела ще раз."));
    }

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/login", async (Credentials data, ArchDb db, SymmetricSecurityKey key, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(data.Name) || data.Name.Length > 50 ||
                string.IsNullOrWhiteSpace(data.Password) || data.Password.Length > 200) return Results.Unauthorized();
            var name = data.Name.Trim().ToLowerInvariant();
            var user = await db.Accounts.SingleOrDefaultAsync(a => a.Name == name, ct);
            if (user == null || Hasher.VerifyHashedPassword(user, user.PasswordHash, data.Password) == PasswordVerificationResult.Failed)
                return Results.Unauthorized();
            var expires = DateTime.UtcNow.AddHours(8);
            var token = new JwtSecurityToken(Issuer, Issuer, [
                    new Claim("sub", user.Id.ToString()), new Claim("name", user.Name), new Claim("role", user.Role)
                ], expires: expires, signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
            return Results.Ok(new { token = new JwtSecurityTokenHandler().WriteToken(token), expires, user.Name, user.Role });
        }).RequireRateLimiting("login").WithSummary("Видати токен користувача на вісім годин").Produces(200).Produces(401);
        app.MapGet("/api/accounts", async (ArchDb db, CancellationToken ct) =>
            await db.Accounts.OrderBy(a => a.Name).Select(a => new { a.Name, a.Role }).ToListAsync(ct))
            .RequireAuthorization("admin").WithSummary("Переглянути учасників робочого простору");
        app.MapPost("/api/accounts", async (CreateAccount data, ArchDb db, CancellationToken ct) =>
        {
            var account = Make(data);
            db.Accounts.Add(account);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { account.Name, account.Role });
        }).RequireAuthorization("admin").WithSummary("Додати учасника з обраною роллю").Produces(200).ProducesProblem(409);
    }
}
