using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PolicyEngine.Api.Middleware;
using PolicyEngine.Api.Services;
using PolicyEngine.Authorization.Constants;
using PolicyEngine.Authorization.Extensions;
using PolicyEngine.Persistence.Data;
using PolicyEngine.Persistence.Services;
using PolicyEngine.Shared.Interfaces;
using Scalar.AspNetCore;
using Serilog;

// ── SERILOG ─────────────────────────────────────────────────────────────────
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger(); // Catch early errors

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services) // Allows using DI services in sinks/enrichers
        .Enrich.FromLogContext());

    // ── AUTHENTICATION ──────────────────────────────────────────────────────────
    // Validates Auth0-issued JWTs on every request.
    // Auth0 signs tokens with RS256 — the public key is fetched automatically
    // from the Auth0 JWKS endpoint (no secret needed).
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.Authority = $"https://{builder.Configuration["Auth0:Domain"]}/";

            options.Audience = builder.Configuration["Auth0:Audience"];

            options.MapInboundClaims = false;

            options.TokenValidationParameters = new TokenValidationParameters
            {
                NameClaimType = "sub"
            };
        });

	// ── AUTHORIZATION ───────────────────────────────────────────────────────────
	builder.Services.AddPermissionAuthorization();
	builder.Services.AddAuthorizationCore(options =>
	{
		options.AddPolicy("ReadPolicies", policy =>
	        policy.RequireClaim(AuthClaimTypes.Permissions, Permissions.ReadPolicies));

		options.AddPolicy("ManagePolicies", policy =>
			policy.RequireClaim(AuthClaimTypes.Permissions, Permissions.ManagePolicies));

		options.AddPolicy("ReadDashboard", policy =>
	        policy.RequireClaim(AuthClaimTypes.Permissions, Permissions.ReadDashboard));
	});

    // ── CORS ────────────────────────────────────────────────────────────────────
    // Drop blank entries (e.g. Cors:FrontendUrl not configured) and only allow
    // localhost origins in Development.
    var frontendUrls = new List<string>
    {
        builder.Configuration["Cors:FrontendUrl"] ?? string.Empty
    };

    if (builder.Environment.IsDevelopment())
    {
        frontendUrls.Add("http://localhost:5068");
        frontendUrls.Add("https://localhost:7026");
    }

    var allowedOrigins = frontendUrls
        .Where(url => !string.IsNullOrWhiteSpace(url))
        .Select(url => url.TrimEnd('/'))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    builder.Services.AddCors(options =>
    {
        options.AddPolicy("BlazorClient", policy => policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod());
    });

    // ── RATE LIMITING ───────────────────────────────────────────────────────────
    // Protects the API from abuse and prevents noisy neighbors in a multi-tenant
    // environment.
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        // Default policy — applies to all endpoints
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            var partitionKey = context.User.FindFirst(AuthClaimTypes.TenantId)?.Value
                               ?? context.Connection.RemoteIpAddress?.ToString()
                               ?? "anonymous";

            return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
        });

        // Stricter policy for write operations.
        options.AddPolicy("writes", context =>
        {
            var partitionKey = context.User.FindFirst(AuthClaimTypes.TenantId)?.Value
                               ?? context.Connection.RemoteIpAddress?.ToString()
                               ?? "anonymous";

            return RateLimitPartition.GetFixedWindowLimiter($"writes:{partitionKey}", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
        });
    });

    if (!builder.Environment.IsDevelopment())
    {
        builder.Services.AddApplicationInsightsTelemetry();
    }

    builder.Services.AddControllers();
    builder.Services.AddOpenApi();
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddScoped<IDashboardService, DashboardService>();
    builder.Services.AddScoped<IPolicyService, PolicyService>();
    builder.Services.AddScoped<ITenantProvider, TenantProvider>();
    builder.Services.AddSingleton<Microsoft.IO.RecyclableMemoryStreamManager>();

    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseSqlServer(connectionString));

    var app = builder.Build();

    if (app.Environment.IsDevelopment())
    {
        app.UseDeveloperExceptionPage();

        // Mock middleware stays active in Development so we can still test
        // locally via Scalar with the X-Tenant header — no Auth0 token needed.
        app.UseMiddleware<TestUserMiddleware>();

        app.MapOpenApi();
        app.MapScalarApiReference(options =>
        {
            options.WithTitle("Policy Engine API");
        });
    }

    app.UseHttpsRedirection();
    app.UseCors("BlazorClient");
    app.UseSerilogRequestLogging();
    app.UseAuthentication();
    // After authentication so the limiter can see the tenant claim, and before
    // authorization so rejected/unauthorized floods are throttled too.
    app.UseRateLimiter();
    app.UseAuthorization();
    app.UseMiddleware<AuditMiddleware>();
    app.MapControllers();
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
