using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using Topgrading.Api.Authorization;
using Topgrading.Api.Helpers;
using Topgrading.Api.Middleware;
using Topgrading.Api.Repositories;
using Topgrading.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Column-name mapping plus the DateOnly handler Dapper needs to send employment dates.
DapperConfiguration.Register();

// The form is plain text; cap the body so a flood costs the rate limiter, not the database.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 256 * 1024);

// ---------------------------------------------------------------- forwarded headers
// Behind a proxy/CDN every request would otherwise carry the proxy's IP: the rate limiter
// would see one partition for the whole world. Only headers from known proxies are honoured —
// an open configuration would let anyone spoof X-Forwarded-For and evade the limiter.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Clear();
    options.KnownNetworks.Clear();

    // Un solo salto: el BFF reescribe la cabecera con la IP del cliente y descarta la que traía
    // la petición, así que nunca hay una cadena legítima de más de un elemento. Con un límite
    // mayor, quien llegue directo a la API podría anteponer entradas y elegir su partición.
    options.ForwardLimit = 1;

    // El frontend sale por cualquiera de las IPs de su plan de App Service, así que son unas
    // treinta. Como lista de `appsettings` sería inmanejable de mantener en Azure, se acepta
    // además una sola variable separada por comas (`Network__KnownProxiesCsv`).
    var deLista = builder.Configuration.GetSection("Network:KnownProxies").Get<string[]>() ?? [];
    var deCsv = (builder.Configuration["Network:KnownProxiesCsv"] ?? "").Split(
        ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    foreach (var proxy in deLista.Concat(deCsv))
    {
        if (System.Net.IPAddress.TryParse(proxy, out var address)) options.KnownProxies.Add(address);
    }
});

// ---------------------------------------------------------------- authentication
var jwt = builder.Configuration.GetSection("Jwt");
var signingKey = jwt["Key"];
if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    // Empty-but-present must fail too, and HMAC-SHA256 needs at least 256 bits of key.
    throw new InvalidOperationException(
        "Jwt:Key is missing or shorter than 32 bytes. Use User Secrets in development "
        + "or an environment variable in production.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer           = true,
            ValidateAudience         = true,
            ValidateLifetime         = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens      = true,
            // Pinning the algorithm kills the whole algorithm-confusion class up front.
            ValidAlgorithms          = [SecurityAlgorithms.HmacSha256],
            ValidIssuer              = jwt["Issuer"],
            ValidAudience            = jwt["Audience"],
            IssuerSigningKey         = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ClockSkew                = TimeSpan.FromSeconds(jwt.GetValue("ClockSkewSeconds", 30))
        };
    });

// ---------------------------------------------------------------- authorization
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

builder.Services.AddAuthorizationBuilder()
    // Deny by default: anything without an explicit policy still demands a valid token.
    .SetFallbackPolicy(new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build())
    // Staff endpoints name a permission code (Constants/Perm.cs) as their policy; the provider
    // builds it on demand. Only the candidate's own routes stay on a role: no permission
    // represents "this is my form", and the handler never grants a permission to a CANDIDATE.
    .AddPolicy(AuthPolicy.CandidateOnly, p => p.RequireRole(RoleCode.Candidate));

// ---------------------------------------------------------------- rate limiting
// Complementary to the per-account lockout held in the database, which survives restarts.
var rateLimit = builder.Configuration.GetSection("RateLimit");
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Safety net: every route, including ones that forget to opt in.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ClientKey(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rateLimit.GetValue("GlobalPermitLimit", 300),
                Window      = TimeSpan.FromMinutes(rateLimit.GetValue("WindowMinutes", 1))
            }));

    // Tighter budget for the anonymous surface: login, refresh, forgot/reset password.
    options.AddPolicy(RateLimitPolicy.Auth, context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: ClientKey(context),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = rateLimit.GetValue("AuthPermitLimit", 10),
            Window      = TimeSpan.FromMinutes(rateLimit.GetValue("WindowMinutes", 1))
        }));
});

static string ClientKey(HttpContext context) =>
    context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

// ---------------------------------------------------------------- CORS
const string FrontendCors = "frontend";
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

if (!builder.Environment.IsDevelopment())
{
    // Fail loudly at startup instead of silently in the user's browser.
    if (allowedOrigins.Length == 0)
        throw new InvalidOperationException("Cors:AllowedOrigins must be configured outside Development.");

    if (allowedOrigins.Any(o => o == "*"))
        throw new InvalidOperationException("Cors:AllowedOrigins cannot be '*' together with credentials.");

    if (allowedOrigins.Any(o => !Uri.TryCreate(o, UriKind.Absolute, out _)))
        throw new InvalidOperationException("Cors:AllowedOrigins entries must be absolute URIs with scheme.");
}

builder.Services.AddCors(options => options.AddPolicy(FrontendCors, policy => policy
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));   // required: the refresh token travels as an HttpOnly cookie

// ---------------------------------------------------------------- errors (RFC 9457)
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = ctx =>
    {
        ctx.ProblemDetails.Instance = ctx.HttpContext.Request.Path;
        // Never leak internals; the technical detail belongs in the log.
        ctx.ProblemDetails.Extensions.Remove("exception");
    });

builder.Services.AddHsts(options =>
{
    options.MaxAge            = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
});

// ---------------------------------------------------------------- application services
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddSingleton<PasswordService>();
builder.Services.AddSingleton<JwtService>();
builder.Services.AddSingleton<IEmailService, SmtpEmailService>();
builder.Services.AddSingleton<IPhotoTokenService, PhotoTokenService>();
// Envía credenciales y deja constancia del resultado. Un solo lugar, para que ningún punto de
// envío pueda olvidarse de registrar cómo terminó.
builder.Services.AddScoped<CredentialMailer>();
builder.Services.AddSingleton<IImageProcessor, ImageProcessor>();
builder.Services.AddSingleton<IPhotoStorage, LocalPhotoStorage>();
builder.Services.AddScoped<AuthRepo>();
builder.Services.AddScoped<AppUserRepo>();
builder.Services.AddScoped<CatalogRepo>();
builder.Services.AddScoped<ClientRepo>();
builder.Services.AddScoped<VacancyRepo>();
builder.Services.AddScoped<CandidateRepo>();
builder.Services.AddScoped<ApplicationRepo>();
builder.Services.AddScoped<FormRepo>();
builder.Services.AddScoped<EvaluationRepo>();
builder.Services.AddScoped<SnapshotRepo>();
builder.Services.AddScoped<DashboardRepo>();
builder.Services.AddScoped<ReportRepo>();
builder.Services.AddScoped<PermissionRepo>();
builder.Services.AddScoped<IPermissionCacheService, PermissionCacheService>();

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// ---------------------------------------------------------------- pipeline
app.UseForwardedHeaders();         // first: everything below must see the real client IP
app.UseExceptionHandler();
app.UseStatusCodePages();          // turns bare 401/403/404 into problem+json too

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"]        = "no-referrer";
    headers["X-Frame-Options"]        = "DENY";
    await next();
});

app.UseCors(FrontendCors);
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<PasswordChangeRequiredMiddleware>();
app.UseAuthorization();

app.MapControllers();

// Liveness only: no data, no database round-trip.
app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
   .AllowAnonymous()
   .RequireRateLimiting(RateLimitPolicy.Auth)
   .WithName("Health");

app.Run();

/// <summary>Exposed so the integration test host can reference this assembly.</summary>
public partial class Program;
