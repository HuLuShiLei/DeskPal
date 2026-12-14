using System.Security.Claims;
using System.Text.Json.Serialization;
using DeskPal.Server.Common;
using DeskPal.Server.Data;
using DeskPal.Server.Features.Auth;
using DeskPal.Server.Features.Personal;
using DeskPal.Server.Features.Presence;
using DeskPal.Server.Features.Rooms;
using DeskPal.Server.Features.Rules;
using DeskPal.Server.Features.Stats;
using DeskPal.Shared.Messaging;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
var signingKey = jwt.GetSigningKey();

var connectionString = builder.Configuration.GetConnectionString("Default") ?? "Data Source=storage/deskpal.db";
var databaseDirectory = Path.GetDirectoryName(Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource));
if (!string.IsNullOrEmpty(databaseDirectory)) Directory.CreateDirectory(databaseDirectory);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<SessionCache>();
builder.Services.Configure<RoomOptions>(builder.Configuration.GetSection("Rooms"));
builder.Services.AddDbContext<DeskPalDbContext>(o => o.UseSqlite(connectionString));
builder.Services.Configure<RuleOptions>(builder.Configuration.GetSection("Rules"));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<StatsSyncOptions>(builder.Configuration.GetSection("StatsSync"));
builder.Services.AddScoped<RoomService>();
builder.Services.AddScoped<UserRuleService>();
builder.Services.AddScoped<PersonalSyncService>();
builder.Services.AddScoped<NoTitleRuleService>();
builder.Services.AddScoped<RuleCandidateService>();
builder.Services.AddScoped<SignupInviteService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<StatsSyncService>();
builder.Services.AddSingleton<ConnectionRegistry>();
builder.Services.AddSingleton<PresenceStore>();
builder.Services.AddSingleton<BuiltinRuleCache>();
builder.Services.AddSingleton<RoomNotifier>();
builder.Services.AddSingleton<StatsRateLimiter>();

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Issuer,
            IssuerSigningKey = signingKey,
            NameClaimType = "name",
        };
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments(HubContract.Path))
                {
                    ctx.Token = token;
                }

                return Task.CompletedTask;
            },
            OnTokenValidated = async ctx =>
            {
                var services = ctx.HttpContext.RequestServices;
                var principal = ctx.Principal!;
                if (!await services.GetRequiredService<SessionCache>().IsCurrentAsync(
                        principal.GetUserId(), principal.FindFirstValue(SessionCache.Claim), services.GetRequiredService<DeskPalDbContext>()))
                {
                    ctx.Fail("Signed in on another computer");
                }
            },
        };
    });
builder.Services.AddAuthorization();
// Usage stats responses are larger than presence updates; the default limit is 32 KB.
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 128 * 1024).AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DeskPalDbContext>();
    await db.Database.MigrateAsync();
    var rulesPath = Path.Combine(AppContext.BaseDirectory, "Features", "Rules", "builtin-rules.json");
    await BuiltinRuleSeeder.SeedAsync(db, rulesPath, app.Logger);
    app.Services.GetRequiredService<BuiltinRuleCache>().Initialize(await BuiltinRuleSeeder.LoadAsync(db));
    var unlisted = await scope.ServiceProvider.GetRequiredService<StatsSyncService>().DisableUnlistedAsync();
    if (unlisted > 0)
    {
        app.Logger.LogInformation("Turned off usage stats sync for {Count} accounts not in StatsSync:AllowedUserNames", unlisted);
    }
}

app.UseAuthentication();
app.UseAuthorization();

var revision = Environment.GetEnvironmentVariable("DESKPAL_REVISION") ?? "";
app.MapGet("/health", () => Results.Ok(new { status = "ok", revision }));
app.MapAuthEndpoints();
app.MapRoomEndpoints();
app.MapRuleEndpoints();
app.MapPersonalEndpoints();
app.MapStatsSyncEndpoints();
app.MapHub<PresenceHub>(HubContract.Path);

app.Run();

public partial class Program;