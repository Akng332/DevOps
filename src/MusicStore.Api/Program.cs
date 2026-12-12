using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MusicStore.Api.Data;
using MusicStore.Api.Services;
using System.Text;
using Microsoft.Extensions.FileProviders;
using Npgsql;
using MusicStore.Api.Observability;
using System.Diagnostics;

if (args.Contains("--healthcheck", StringComparer.Ordinal))
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var response = await client.GetAsync("http://127.0.0.1:8080/api/health");
        Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException)
    {
        Environment.ExitCode = 1;
    }
    catch (TaskCanceledException)
    {
        Environment.ExitCode = 1;
    }
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    options.UseUtcTimestamp = true;
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

// 1. Добавляем сервисы
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// 2. Подключение к PostgreSQL
var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Database connection string is missing");
var dbPasswordFile = builder.Configuration["DbPasswordFile"];
if (!string.IsNullOrWhiteSpace(dbPasswordFile))
{
    var password = File.ReadAllText(dbPasswordFile).TrimEnd('\r', '\n');
    if (password.Length == 0)
        throw new InvalidOperationException("Database password file is empty");
    connectionString = new NpgsqlConnectionStringBuilder(connectionString)
    {
        Password = password
    }.ConnectionString;
}
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// 3. Регистрируем наши кастомные сервисы
builder.Services.AddScoped<PasswordHasher>();
builder.Services.AddScoped<JwtTokenService>();
builder.Services.AddSingleton<RequestMetrics>();

// 4. Настройка JWT аутентификации
var jwtKeyFile = builder.Configuration["JwtKeyFile"];
var jwtKey = string.IsNullOrWhiteSpace(jwtKeyFile)
    ? builder.Configuration["Jwt:Key"]
    : File.ReadAllText(jwtKeyFile).TrimEnd('\r', '\n');
if (string.IsNullOrWhiteSpace(jwtKey))
    throw new InvalidOperationException("JWT Key is missing");
builder.Configuration["Jwt:Key"] = jwtKey;
if (Encoding.UTF8.GetByteCount(jwtKey) < 32)
    throw new InvalidOperationException("JWT Key must contain at least 32 bytes");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();
var requestMetrics = app.Services.GetRequiredService<RequestMetrics>();
var requestLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MusicStore.Requests");

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var hasher = scope.ServiceProvider.GetRequiredService<PasswordHasher>();

    // Схема создаётся отдельно с учётной записью для миграций.
    // При запуске приложения используются только права runtime-пользователя.
    await DbSeeder.SeedAsync(
        db,
        hasher,
        builder.Configuration["BootstrapAdmin:Username"],
        builder.Configuration["BootstrapAdmin:Password"]);
}
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Простая обработка ошибок (требование лабы)
app.Use(async (context, next) =>
{
    var route = RequestMetrics.RouteFor(context.Request.Path);
    if (route == "/metrics")
    {
        await next(context);
        return;
    }

    var watch = Stopwatch.StartNew();
    try
    {
        await next(context);
    }
    catch
    {
        context.Response.StatusCode = 500;
        throw;
    }
    finally
    {
        watch.Stop();
        var status = context.Response.StatusCode;
        requestMetrics.Record(context.Request.Method, route, status, watch.Elapsed);
        if (status >= 500)
            requestLogger.LogWarning("HTTP request completed: event_type={EventType} method={Method} route={Route} status={Status} request_id={RequestId} duration_ms={DurationMs}",
                "http_request_completed", context.Request.Method, route, status, context.TraceIdentifier, watch.Elapsed.TotalMilliseconds);
        else
            requestLogger.LogInformation("HTTP request completed: event_type={EventType} method={Method} route={Route} status={Status} request_id={RequestId} duration_ms={DurationMs}",
                "http_request_completed", context.Request.Method, route, status, context.TraceIdentifier, watch.Elapsed.TotalMilliseconds);
    }
});

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync("{\"error\": \"Internal Server Error\"}");
    });
});

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(
        Path.Combine(builder.Environment.ContentRootPath, "images")),
    RequestPath = "/images"
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapGet("/version", () => Results.Ok(new
{
    version = Environment.GetEnvironmentVariable("APP_VERSION") ?? "dev"
}));
app.MapGet("/metrics", async (AppDbContext db) =>
{
    var databaseUp = false;
    int? discCount = null;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    try
    {
        databaseUp = await db.Database.CanConnectAsync(timeout.Token);
        if (databaseUp) discCount = await db.Discs.CountAsync(timeout.Token);
    }
    catch (Exception)
    {
        databaseUp = false;
    }

    return Results.Text(requestMetrics.Render(databaseUp, discCount), "text/plain; version=0.0.4; charset=utf-8");
});

app.Run();
