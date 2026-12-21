using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using CoconutReminder.Models;

namespace CoconutReminder.Services;

public sealed class LocalApiServer : IAsyncDisposable
{
    public static readonly string ApiVersion = typeof(LocalApiServer).Assembly.GetName().Version!.ToString(3);

    private readonly TaskStore _store;
    private readonly TagStore? _tagStore;
    private readonly RepoStore? _repoStore;
    private readonly int _requestedPort;
    private WebApplication? _app;

    public int BoundPort { get; private set; }
    public string BaseUrl => $"http://127.0.0.1:{BoundPort}";
    public bool IsRunning { get; private set; }
    public string? LastError { get; private set; }

    public LocalApiServer(
        TaskStore store,
        int port,
        TagStore? tagStore = null,
        RepoStore? repoStore = null)
    {
        _store = store;
        _tagStore = tagStore;
        _repoStore = repoStore;
        _requestedPort = port;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            return;
        }

        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, _requestedPort);
            });

            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.SerializerOptions.PropertyNameCaseInsensitive = true;
            });

            var app = builder.Build();
            MapEndpoints(app);

            await app.StartAsync(cancellationToken);

            var addressesFeature = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
            var boundAddress = addressesFeature?.Addresses.FirstOrDefault();
            if (boundAddress is not null && Uri.TryCreate(boundAddress, UriKind.Absolute, out var uri))
            {
                BoundPort = uri.Port;
            }
            else
            {
                BoundPort = _requestedPort;
            }

            _app = app;
            IsRunning = true;
            LastError = null;
        }
        catch (Exception ex)
        {
            IsRunning = false;
            LastError = ex.Message;
            throw;
        }
    }

    private void MapEndpoints(WebApplication app)
    {
        app.MapGet("/api/health", () =>
        {
            var (activeCount, archivedCount) = _store.GetCounts();
            return Results.Ok(new HealthResponse
            {
                Ok = true,
                Port = BoundPort,
                ActiveCount = activeCount,
                ArchivedCount = archivedCount,
                Version = ApiVersion
            });
        });

        app.MapGet("/api/tasks", (string? state, string? repo, string? kind) =>
        {
            var tasks = _store.GetTasks(state, repo, kind);
            var (activeCount, archivedCount) = _store.GetCounts();
            return Results.Ok(new TaskListResponse
            {
                Tasks = tasks,
                Count = tasks.Count,
                ActiveCount = activeCount,
                ArchivedCount = archivedCount
            });
        });

        app.MapGet("/api/tasks/{id}", (string id) =>
        {
            var task = _store.GetById(id);
            return task is null
                ? Results.NotFound(new { error = "Task not found", id })
                : Results.Ok(task);
        });

        app.MapPost("/api/tasks", async (HttpContext ctx) =>
        {
            CreateOrUpsertTaskRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<CreateOrUpsertTaskRequest>(PersistenceService.JsonOptions);
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(new { error = "Invalid JSON payload", detail = ex.Message });
            }

            if (req is null || string.IsNullOrWhiteSpace(req.Name))
            {
                return Results.BadRequest(new { error = "Field 'name' is required" });
            }

            try
            {
                var task = _store.UpsertTask(req);
                return Results.Ok(task);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPatch("/api/tasks/{id}", async (string id, HttpContext ctx) =>
        {
            PatchTaskRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<PatchTaskRequest>(PersistenceService.JsonOptions);
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(new { error = "Invalid JSON payload", detail = ex.Message });
            }

            if (req is null)
            {
                return Results.BadRequest(new { error = "Request body is required" });
            }

            try
            {
                var updated = _store.PatchTask(id, req);
                return updated is null
                    ? Results.NotFound(new { error = "Task not found", id })
                    : Results.Ok(updated);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/tasks/{id}/complete", async (string id, HttpContext ctx) =>
        {
            CompleteTaskRequest? req = null;
            if (ctx.Request.ContentLength is null or > 0)
            {
                try
                {
                    req = await ctx.Request.ReadFromJsonAsync<CompleteTaskRequest>(PersistenceService.JsonOptions);
                }
                catch (JsonException)
                {
                    // Allow empty body or non-JSON empty payload
                }
            }

            var terminalStatus = BubbleTaskStatus.Done;
            if (!string.IsNullOrWhiteSpace(req?.Status))
            {
                if (!BubbleTaskStatusExtensions.TryParseApiString(req.Status, out var parsed) || !parsed.IsTerminal())
                {
                    return Results.BadRequest(new { error = "Status must be one of: done, failed, cancelled" });
                }
                terminalStatus = parsed;
            }

            var completed = _store.CompleteTask(id, terminalStatus, req?.Detail);
            return completed is null
                ? Results.NotFound(new { error = "Task not found", id })
                : Results.Ok(completed);
        });

        app.MapDelete("/api/tasks/{id}", (string id) =>
        {
            var removed = _store.DeleteTask(id);
            return removed
                ? Results.Ok(new { ok = true, id })
                : Results.NotFound(new { error = "Task not found", id });
        });

        app.MapPost("/api/archive/clear", () =>
        {
            var cleared = _store.ClearArchived();
            return Results.Ok(new { ok = true, clearedCount = cleared });
        });

        // Tag endpoints
        app.MapGet("/api/tags", () =>
        {
            var tags = _tagStore?.GetTags() ?? new List<TagDefinition>();
            return Results.Ok(new TagListResponse { Tags = tags });
        });

        app.MapPost("/api/tags", async (HttpContext ctx) =>
        {
            if (_tagStore is null)
            {
                return Results.Problem("Tag store is not configured", statusCode: 500);
            }

            UpsertTagRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<UpsertTagRequest>(PersistenceService.JsonOptions);
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(new { error = "Invalid JSON payload", detail = ex.Message });
            }

            if (req is null)
            {
                return Results.BadRequest(new { error = "Request body is required" });
            }

            try
            {
                var saved = _tagStore.UpsertTag(req);
                return Results.Ok(saved);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPut("/api/tags", async (HttpContext ctx) =>
        {
            if (_tagStore is null)
            {
                return Results.Problem("Tag store is not configured", statusCode: 500);
            }

            ReplaceTagsRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<ReplaceTagsRequest>(PersistenceService.JsonOptions);
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(new { error = "Invalid JSON payload", detail = ex.Message });
            }

            if (req?.Tags is null)
            {
                return Results.BadRequest(new { error = "Field 'tags' is required" });
            }

            try
            {
                var replaced = _tagStore.ReplaceAllTags(req.Tags);
                return Results.Ok(new TagListResponse { Tags = replaced });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapDelete("/api/tags/{key}", (string key) =>
        {
            if (_tagStore is null)
            {
                return Results.Problem("Tag store is not configured", statusCode: 500);
            }

            var normalizedKey = TaskKindNormalizer.Normalize(key);
            var removed = _tagStore.DeleteTag(key);
            return removed
                ? Results.Ok(new { ok = true, key = normalizedKey })
                : Results.NotFound(new { error = "Tag not found", key });
        });

        // Repo endpoints
        app.MapGet("/api/repos", () =>
        {
            var repos = _repoStore?.GetRepos() ?? new List<RepoDefinition>();
            return Results.Ok(new RepoListResponse { Repos = repos });
        });

        app.MapPost("/api/repos", async (HttpContext ctx) =>
        {
            if (_repoStore is null)
            {
                return Results.Problem("Repo store is not configured", statusCode: 500);
            }

            UpsertRepoRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<UpsertRepoRequest>(PersistenceService.JsonOptions);
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(new { error = "Invalid JSON payload", detail = ex.Message });
            }

            if (req is null)
            {
                return Results.BadRequest(new { error = "Request body is required" });
            }

            try
            {
                var saved = _repoStore.UpsertRepo(req);
                return Results.Ok(saved);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPut("/api/repos", async (HttpContext ctx) =>
        {
            if (_repoStore is null)
            {
                return Results.Problem("Repo store is not configured", statusCode: 500);
            }

            ReplaceReposRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<ReplaceReposRequest>(PersistenceService.JsonOptions);
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(new { error = "Invalid JSON payload", detail = ex.Message });
            }

            if (req?.Repos is null)
            {
                return Results.BadRequest(new { error = "Field 'repos' is required" });
            }

            try
            {
                var replaced = _repoStore.ReplaceAllRepos(req.Repos);
                return Results.Ok(new RepoListResponse { Repos = replaced });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapDelete("/api/repos/{key}", (string key) =>
        {
            if (_repoStore is null)
            {
                return Results.Problem("Repo store is not configured", statusCode: 500);
            }

            var normalizedKey = key.Trim().ToLowerInvariant();
            var removed = _repoStore.DeleteRepo(key);
            return removed
                ? Results.Ok(new { ok = true, key = normalizedKey })
                : Results.NotFound(new { error = "Repo not found", key });
        });
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_app is not null)
        {
            try
            {
                await _app.StopAsync(cancellationToken);
            }
            finally
            {
                await _app.DisposeAsync();
                _app = null;
                IsRunning = false;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
