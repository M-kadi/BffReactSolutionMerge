using JwtApi;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
var services = builder.Services;

// -----------------------------
// Infrastructure: EF + Identity
// -----------------------------
services.AddDbContext<AppDbContext>(o =>
    o.UseSqlServer(cfg.GetConnectionString("DefaultConnection")));

services.AddIdentity<ApplicationUser, IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

// -----------------------------
// JWT (API protection)
// -----------------------------
var jwt = cfg.GetSection("Jwt");
var jwtKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt["Key"]!));

services.AddAuthentication(o =>
{
    o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    o.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(o =>
{
    o.RequireHttpsMetadata = true;
    o.SaveToken = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = jwt["Issuer"],
        ValidateAudience = true,
        ValidAudience = jwt["Audience"],
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = jwtKey,
        ValidateLifetime = true,
        NameClaimType = ClaimTypes.Name,
        RoleClaimType = ClaimTypes.Role,
        ClockSkew = TimeSpan.FromMinutes(1)
    };
});

services.AddAuthorization();
services.AddControllers();

// -----------------------------
// Swagger
// -----------------------------
services.AddEndpointsApiExplorer();
services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "MvcJwtStudents API", Version = "v1" });

    var jwtSecurityScheme = new OpenApiSecurityScheme
    {
        Scheme = "bearer",
        BearerFormat = "JWT",
        Name = "JWT Authentication",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Description = "Put ONLY your JWT token here (without 'Bearer ' prefix).",
        Reference = new OpenApiReference { Id = "Bearer", Type = ReferenceType.SecurityScheme }
    };

    c.AddSecurityDefinition("Bearer", jwtSecurityScheme);
    c.AddSecurityRequirement(new OpenApiSecurityRequirement {
        { jwtSecurityScheme, Array.Empty<string>() }
    });
});

// -----------------------------
// BFF infra (merged into API)
// -----------------------------

// Session needs a distributed cache (fixes “Unable to resolve IDistributedCache”).
services.AddDistributedMemoryCache();

services.AddSession(o =>
{
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always; // HTTPS only
    o.Cookie.SameSite = SameSiteMode.None;             // allow React dev origin to send cookie
    o.IdleTimeout = TimeSpan.FromHours(8);
});

// Allow React dev server (Vite default at 5173) to call the BFF with credentials.
services.AddCors(o =>
{
    o.AddPolicy("react", p => p
        .WithOrigins("http://localhost:5173", "https://localhost:5173")
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

// HttpClient the BFF proxy uses to call THIS API.
services.AddHttpClient("self");

var app = builder.Build();

// -----------------------------
// Seed DB: roles, users, test data
// -----------------------------
using (var scope = app.Services.CreateScope())
{
    var sp = scope.ServiceProvider;
    var db = sp.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();

    var roleMgr = sp.GetRequiredService<RoleManager<IdentityRole>>();
    async Task EnsureRole(string r) { if (!await roleMgr.RoleExistsAsync(r)) await roleMgr.CreateAsync(new IdentityRole(r)); }
    await EnsureRole("AdminRole");
    await EnsureRole("StudentRole");

    var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
    async Task EnsureUser(string u, string p, string role, string? email = null)
    {
        var user = await userMgr.FindByNameAsync(u);
        if (user is null)
        {
            user = new ApplicationUser { UserName = u, Email = email ?? $"{u}@local" };
            await userMgr.CreateAsync(user, p);
            await userMgr.AddToRoleAsync(user, role);
        }
    }
    await EnsureUser("admin", "Admin123!", "AdminRole");
    await EnsureUser("student", "Student123!", "StudentRole");

    if (!db.Students.Any())
        db.Students.AddRange(
            new Student { stName = "Alice", stAddress = "Street 1" },
            new Student { stName = "Bob", stAddress = "Street 2" }
        );

    if (!db.Teachers.Any())
        db.Teachers.AddRange(
            new Teacher { Name = "Dr Smith", Address = "A" },
            new Teacher { Name = "Prof Jones", Address = "B" }
        );

    db.SaveChanges();
}

// -----------------------------
// Middleware order (important)
// -----------------------------
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "MvcJwtStudents API v1"));
}

app.UseHttpsRedirection();

// CORS before session/auth when using credentials from a front-end.
app.UseCors("react");

// Session BEFORE auth—we read session in /bff/* endpoints.
app.UseSession();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

// -----------------------------
// BFF helper functions
// -----------------------------
string ApiBase(HttpContext ctx)
{
    // We are the API; build base from incoming request to match port/scheme automatically
    var r = ctx.Request;
    return $"{r.Scheme}://{r.Host}".TrimEnd('/');
}

bool HasToken(HttpContext c) => c.Session.TryGetValue("AuthToken", out _);
string? GetToken(HttpContext c) => c.Session.TryGetValue("AuthToken", out var b) ? Encoding.UTF8.GetString(b) : null;
void SetToken(HttpContext c, string token) => c.Session.Set("AuthToken", Encoding.UTF8.GetBytes(token));
void ClearToken(HttpContext c) => c.Session.Remove("AuthToken");

// generic proxy that forwards to the API with the server-held JWT
async Task<IResult> ProxyTo(HttpContext ctx, string pathAndQuery)
{
    if (!HasToken(ctx)) return Results.Unauthorized();

    var client = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient("self");
    var target = $"{ApiBase(ctx)}{pathAndQuery}";
    var req = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), target);

    ctx.Request.EnableBuffering();
    if (ctx.Request.ContentLength is > 0)
    {
        using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true);
        var body = await sr.ReadToEndAsync();
        ctx.Request.Body.Position = 0;
        req.Content = new StringContent(body, Encoding.UTF8, ctx.Request.ContentType ?? "application/json");
    }

    // attach bearer token (server-side)
    var token = GetToken(ctx);
    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    // send to API
    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);

    // copy status/headers/content back to caller
    ctx.Response.StatusCode = (int)resp.StatusCode;
    foreach (var h in resp.Headers) ctx.Response.Headers[h.Key] = h.Value.ToArray();
    foreach (var h in resp.Content.Headers) ctx.Response.Headers[h.Key] = h.Value.ToArray();
    ctx.Response.Headers.Remove("transfer-encoding");

    await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
    return Results.Empty;
}

// -----------------------------
// BFF endpoints (now part of API)
// -----------------------------

// Login -> call /api/auth/login, store JWT server-side in session
app.MapPost("/bff/login", async (HttpContext ctx) =>
{
    using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
    var body = await sr.ReadToEndAsync();
    if (string.IsNullOrWhiteSpace(body)) return Results.BadRequest();

    using var doc = JsonDocument.Parse(body);
    var root = doc.RootElement;

    if (!root.TryGetProperty("username", out var u) ||
        !root.TryGetProperty("password", out var p))
        return Results.BadRequest(new { error = "username/password required" });

    var username = u.GetString();
    var password = p.GetString();

    var client = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient("self");
    var loginUrl = $"{ApiBase(ctx)}/api/auth/login";
    var req = new HttpRequestMessage(HttpMethod.Post, loginUrl)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { username, password }), Encoding.UTF8, "application/json")
    };

    using var resp = await client.SendAsync(req, ctx.RequestAborted);
    if (!resp.IsSuccessStatusCode) return Results.StatusCode((int)resp.StatusCode);

    var txt = await resp.Content.ReadAsStringAsync(ctx.RequestAborted);
    using var tokenDoc = JsonDocument.Parse(txt);
    if (!tokenDoc.RootElement.TryGetProperty("token", out var tokenProp))
        return Results.Unauthorized();

    var token = tokenProp.GetString();
    if (string.IsNullOrEmpty(token)) return Results.Unauthorized();

    SetToken(ctx, token);
    return Results.Ok(new { ok = true });
});

// Logout -> clear JWT from session
app.MapPost("/bff/logout", (HttpContext ctx) =>
{
    ClearToken(ctx);
    return Results.Ok(new { ok = true });
});

// Students (proxy through BFF)
app.MapMethods("/bff/students", new[] { "GET", "POST" },
    (HttpContext ctx) => ProxyTo(ctx, "/api/students"));
app.MapMethods("/bff/students/{id:int}", new[] { "GET", "PUT", "DELETE" },
    (HttpContext ctx, int id) => ProxyTo(ctx, $"/api/students/{id}"));

// Teachers (proxy through BFF)
app.MapMethods("/bff/teachers", new[] { "GET", "POST" },
    (HttpContext ctx) => ProxyTo(ctx, "/api/teachers"));
app.MapMethods("/bff/teachers/{id:int}", new[] { "GET", "PUT", "DELETE" },
    (HttpContext ctx, int id) => ProxyTo(ctx, $"/api/teachers/{id}"));

//// put near your other BFF endpoints
//app.MapGet("/bff/session", (HttpContext ctx) =>
//{
//    var authed = ctx.Session.TryGetValue("AuthToken", out _);
//    return authed ? Results.Ok(new { authenticated = true })
//                  : Results.Unauthorized();
//})
//.DisableAntiforgery();

// Health
app.MapGet("/", () => "JWT API + BFF merged");

app.Run();
