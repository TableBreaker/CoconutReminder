using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoconutReminder.Models;
using CoconutReminder.Services;

namespace CoconutReminder.Tests;

[TestClass]
public sealed class LocalApiServerTests
{
    private static readonly JsonSerializerOptions JsonOpts = PersistenceService.JsonOptions;

    private string _tempDir = null!;
    private RepoStore _repoStore = null!;
    private TaskStore _store = null!;
    private TagStore _tagStore = null!;
    private LocalApiServer _server = null!;
    private HttpClient _client = null!;

    [TestInitialize]
    public async Task InitAsync()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"CoconutReminder_ApiTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var persistence = new PersistenceService(new DataPaths(_tempDir));
        _repoStore = new RepoStore(persistence);
        _repoStore.LoadFromDisk();
        _store = new TaskStore(persistence, repoStore: _repoStore);
        _tagStore = new TagStore(persistence);
        _tagStore.LoadFromDisk();
        _server = new LocalApiServer(_store, port: 0, _tagStore, _repoStore);
        await _server.StartAsync();

        _client = new HttpClient { BaseAddress = new Uri(_server.BaseUrl) };
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        _client.Dispose();
        await _server.DisposeAsync();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task FullApiLifecycle_HealthUpsertPatchCompleteFilterAndClear()
    {
        // 1. Health check
        var health = await _client.GetFromJsonAsync<HealthResponse>("/api/health", JsonOpts);
        Assert.IsNotNull(health);
        Assert.IsTrue(health.Ok);
        Assert.AreEqual(_server.BoundPort, health.Port);
        Assert.AreEqual(0, health.ActiveCount);
        Assert.AreEqual(0, health.ArchivedCount);

        // Configure two repos via /api/repos to verify path alias resolution in /api/tasks
        await _client.PostAsJsonAsync("/api/repos", new
        {
            key = "web-app",
            displayName = "Web App",
            color = "#7E93A6",
            aliases = new[] { @"D:\workspace\web-app", "frontend" },
            pinned = true
        });
        await _client.PostAsJsonAsync("/api/repos", new
        {
            key = "api-server",
            displayName = "API Server",
            color = "#849B85",
            aliases = new[] { @"D:\workspace\api-server", "backend" },
            pinned = true
        });

        // 2. Register tasks across configured paths, subpaths, and unconfigured zero-config paths
        var t1Resp = await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "task-web",
            repo = @"D:\workspace\web-app\src",
            name = "构建前端生产包",
            progress = 20,
            detail = "Vite build step 1",
            source = "ci-script"
        });
        Assert.AreEqual(HttpStatusCode.OK, t1Resp.StatusCode);
        var t1 = await t1Resp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.IsNotNull(t1);
        Assert.AreEqual("web-app", t1.Repo);
        Assert.AreEqual(BubbleTaskStatus.Running, t1.Status);
        Assert.AreEqual(20, t1.Progress);

        // Idempotent upsert on same id
        var t1UpsertResp = await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "task-web",
            repo = "frontend",
            name = "构建前端生产包 v2",
            progress = 45
        });
        Assert.AreEqual(HttpStatusCode.OK, t1UpsertResp.StatusCode);
        var t1Upserted = await t1UpsertResp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.IsNotNull(t1Upserted);
        Assert.AreEqual("web-app", t1Upserted.Repo);
        Assert.AreEqual("构建前端生产包 v2", t1Upserted.Name);
        Assert.AreEqual(45, t1Upserted.Progress);

        var t2 = await (await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "task-api",
            repo = @"D:\workspace\api-server",
            name = "执行数据库迁移",
            status = "queued"
        })).Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual("api-server", t2!.Repo);
        Assert.AreEqual(BubbleTaskStatus.Queued, t2.Status);

        // Zero-config unconfigured path extracts leaf folder name
        var t3 = await (await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "task-mobile",
            repo = @"D:\code\mobile-app\",
            name = "打包移动端测试版",
            status = "blocked",
            detail = "等待签名证书"
        })).Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual("mobile-app", t3!.Repo);
        Assert.AreEqual(BubbleTaskStatus.Blocked, t3.Status);

        var t4 = await (await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "task-docs",
            repo = "docs",
            name = "生成文档站点"
        })).Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual("docs", t4!.Repo);

        // 3. GET single task
        var fetched = await _client.GetFromJsonAsync<TaskItem>("/api/tasks/task-web", JsonOpts);
        Assert.IsNotNull(fetched);
        Assert.AreEqual(45, fetched.Progress);

        var missingResp = await _client.GetAsync("/api/tasks/non-existent");
        Assert.AreEqual(HttpStatusCode.NotFound, missingResp.StatusCode);

        // 4. PATCH partial update
        var patchReq = new HttpRequestMessage(HttpMethod.Patch, "/api/tasks/task-web")
        {
            Content = JsonContent.Create(new { progress = 85, detail = "Compressing assets" })
        };
        var patchResp = await _client.SendAsync(patchReq);
        Assert.AreEqual(HttpStatusCode.OK, patchResp.StatusCode);
        var patched = await patchResp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.IsNotNull(patched);
        Assert.AreEqual(85, patched.Progress);
        Assert.AreEqual("Compressing assets", patched.Detail);

        // 5. PATCH status -> done triggers archive
        var patchDoneResp = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, "/api/tasks/task-docs")
        {
            Content = JsonContent.Create(new { status = "done", detail = "文档已生成" })
        });
        Assert.AreEqual(HttpStatusCode.OK, patchDoneResp.StatusCode);
        var patchedDone = await patchDoneResp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual(BubbleTaskStatus.Done, patchedDone!.Status);
        Assert.IsNotNull(patchedDone.CompletedAt);

        // 6. POST /complete archives as failed
        var completeResp = await _client.PostAsJsonAsync("/api/tasks/task-mobile/complete", new
        {
            status = "failed",
            detail = "签名证书过期"
        });
        Assert.AreEqual(HttpStatusCode.OK, completeResp.StatusCode);
        var completedMobile = await completeResp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual(BubbleTaskStatus.Failed, completedMobile!.Status);

        // 7. List filtering by state & repo (including full path query param)
        var activeList = await _client.GetFromJsonAsync<TaskListResponse>("/api/tasks?state=active", JsonOpts);
        Assert.AreEqual(2, activeList!.Count);
        Assert.AreEqual(2, activeList.ActiveCount);
        Assert.AreEqual(2, activeList.ArchivedCount);

        var archivedList = await _client.GetFromJsonAsync<TaskListResponse>("/api/tasks?state=archived", JsonOpts);
        Assert.AreEqual(2, archivedList!.Count);

        var webFiltered = await _client.GetFromJsonAsync<TaskListResponse>(
            "/api/tasks?state=active&repo=" + Uri.EscapeDataString(@"D:\workspace\web-app"),
            JsonOpts);
        Assert.AreEqual(1, webFiltered!.Count);
        Assert.AreEqual("task-web", webFiltered.Tasks[0].Id);

        // 8. Delete active task
        var delResp = await _client.DeleteAsync("/api/tasks/task-api");
        Assert.AreEqual(HttpStatusCode.OK, delResp.StatusCode);

        // 9. Clear archive
        var clearResp = await _client.PostAsync("/api/archive/clear", null);
        Assert.AreEqual(HttpStatusCode.OK, clearResp.StatusCode);

        var finalHealth = await _client.GetFromJsonAsync<HealthResponse>("/api/health", JsonOpts);
        Assert.AreEqual(1, finalHealth!.ActiveCount);
        Assert.AreEqual(0, finalHealth.ArchivedCount);
    }

    [TestMethod]
    public async Task SuspendedTask_StaysActiveAndCanBeResumedOrCompleted()
    {
        const string path = "/api/tasks/mr-42";
        var response = await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "mr-42", name = "MR !42", kind = "mr", status = "blocked", isSuspended = true
        });
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.IsTrue(created.GetProperty("isSuspended").GetBoolean());
        var started = created.GetProperty("suspendedAt").GetDateTimeOffset();

        await _client.PatchAsJsonAsync(path, new { progress = 80, status = "running" });
        var active = await _client.GetFromJsonAsync<TaskListResponse>("/api/tasks?state=active&kind=mr", JsonOpts);
        var updated = active!.Tasks.Single();
        Assert.IsTrue(updated.IsSuspended);
        Assert.AreEqual(started, updated.SuspendedAt);
        Assert.AreEqual(80, updated.Progress);
        Assert.AreEqual(BubbleTaskStatus.Running, updated.Status);

        var resume = await _client.PatchAsJsonAsync(path, new { isSuspended = false });
        var resumed = await resume.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.IsFalse(resumed!.IsSuspended);
        Assert.IsNull(resumed.SuspendedAt);
        var suspend = await _client.PatchAsJsonAsync(path, new { isSuspended = true });
        Assert.IsTrue((await suspend.Content.ReadFromJsonAsync<TaskItem>(JsonOpts))!.IsSuspended);

        var complete = await _client.PostAsJsonAsync(path + "/complete", new { status = "done" });
        var archived = await complete.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual(BubbleTaskStatus.Done, archived!.Status);
        Assert.IsFalse(archived.IsSuspended);
        Assert.IsNull(archived.SuspendedAt);
    }

    [TestMethod]
    public async Task MrMergeKindAndUrl_UpsertPatchAndQueryFilter()
    {
        var mrUrl = "https://example.com/org/web-app/-/merge_requests/42";

        // Register an MR merge task using alias "merge-mr"
        var createResp = await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "mr-42",
            repo = "web-app",
            name = "合并 MR !42 到 main",
            kind = "merge-mr",
            progress = 15,
            detail = "预检中",
            source = "agent"
        });
        Assert.AreEqual(HttpStatusCode.OK, createResp.StatusCode);
        var mrTask = await createResp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.IsNotNull(mrTask);
        Assert.AreEqual("mr_merge", mrTask.Kind);
        Assert.IsTrue(mrTask.IsMrMerge);
        Assert.IsNull(mrTask.Url);

        // Register a normal general task
        var genResp = await _client.PostAsJsonAsync("/api/tasks", new
        {
            id = "gen-1",
            repo = "web-app",
            name = "普通任务"
        });
        var genTask = await genResp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual("general", genTask!.Kind);

        // PATCH to backfill url
        var patchResp = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Patch, "/api/tasks/mr-42")
        {
            Content = JsonContent.Create(new { url = mrUrl, progress = 60 })
        });
        Assert.AreEqual(HttpStatusCode.OK, patchResp.StatusCode);
        var patched = await patchResp.Content.ReadFromJsonAsync<TaskItem>(JsonOpts);
        Assert.AreEqual(mrUrl, patched!.Url);
        Assert.AreEqual(60, patched.Progress);

        // Filter by ?kind=mr_merge and alias ?kind=mr
        var mrOnly = await _client.GetFromJsonAsync<TaskListResponse>("/api/tasks?kind=mr_merge", JsonOpts);
        Assert.AreEqual(1, mrOnly!.Count);
        Assert.AreEqual("mr-42", mrOnly.Tasks[0].Id);
        Assert.AreEqual(mrUrl, mrOnly.Tasks[0].Url);

        var mrByAlias = await _client.GetFromJsonAsync<TaskListResponse>("/api/tasks?kind=mr", JsonOpts);
        Assert.AreEqual(1, mrByAlias!.Count);
        Assert.AreEqual("mr-42", mrByAlias.Tasks[0].Id);

        var generalOnly = await _client.GetFromJsonAsync<TaskListResponse>("/api/tasks?kind=general", JsonOpts);
        Assert.AreEqual(1, generalOnly!.Count);
        Assert.AreEqual("gen-1", generalOnly.Tasks[0].Id);
    }

    [TestMethod]
    public async Task TagsApi_GetPostPutDelete_AndValidation()
    {
        // 1. A new profile starts without custom tags.
        var initial = await _client.GetFromJsonAsync<TagListResponse>("/api/tags", JsonOpts);
        Assert.IsNotNull(initial);
        Assert.AreEqual(0, initial.Tags.Count);

        // 2. POST new tag with #RGB shorthand
        var postResp = await _client.PostAsJsonAsync("/api/tags", new
        {
            key = "urgent",
            label = "紧急",
            color = "#d48",
            highlightRing = true
        });
        Assert.AreEqual(HttpStatusCode.OK, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<TagDefinition>(JsonOpts);
        Assert.IsNotNull(created);
        Assert.AreEqual("urgent", created.Key);
        Assert.AreEqual("紧急", created.Label);
        Assert.AreEqual("#DD4488", created.Color);
        Assert.IsTrue(created.HighlightRing);

        // 3. POST update existing tag
        var updateResp = await _client.PostAsJsonAsync("/api/tags", new
        {
            key = "URGENT",
            label = "高优",
            color = "#c4653a",
            highlightRing = false
        });
        Assert.AreEqual(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = await updateResp.Content.ReadFromJsonAsync<TagDefinition>(JsonOpts);
        Assert.AreEqual("高优", updated!.Label);
        Assert.AreEqual("#C4653A", updated.Color);
        Assert.IsFalse(updated.HighlightRing);

        // 4. POST invalid key / reserved key / invalid color -> 400
        var badReserved = await _client.PostAsJsonAsync("/api/tags", new { key = "general", label = "普通", color = "#C97E6D" });
        Assert.AreEqual(HttpStatusCode.BadRequest, badReserved.StatusCode);

        var badColor = await _client.PostAsJsonAsync("/api/tags", new { key = "review", label = "评审", color = "blue" });
        Assert.AreEqual(HttpStatusCode.BadRequest, badColor.StatusCode);

        // 5. PUT replace full list
        var putResp = await _client.PutAsJsonAsync("/api/tags", new
        {
            tags = new[]
            {
                new { key = "mr_merge", label = "MR", color = "#C97E6D", highlightRing = true },
                new { key = "review", label = "评审", color = "#4E7D8B", highlightRing = false }
            }
        });
        Assert.AreEqual(HttpStatusCode.OK, putResp.StatusCode);
        var replaced = await putResp.Content.ReadFromJsonAsync<TagListResponse>(JsonOpts);
        Assert.IsNotNull(replaced);
        Assert.AreEqual(2, replaced.Tags.Count);
        Assert.AreEqual("review", replaced.Tags[1].Key);

        // 6. PUT invalid list (duplicate key) -> 400 without corrupting existing tags
        var badPut = await _client.PutAsJsonAsync("/api/tags", new
        {
            tags = new[]
            {
                new { key = "dup", label = "A", color = "#C97E6D", highlightRing = false },
                new { key = "DUP", label = "B", color = "#4E7D8B", highlightRing = false }
            }
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, badPut.StatusCode);

        var afterBadPut = await _client.GetFromJsonAsync<TagListResponse>("/api/tags", JsonOpts);
        Assert.AreEqual(2, afterBadPut!.Tags.Count);

        // 7. DELETE existing -> 200; DELETE missing -> 404
        var delOk = await _client.DeleteAsync("/api/tags/review");
        Assert.AreEqual(HttpStatusCode.OK, delOk.StatusCode);

        var delMissing = await _client.DeleteAsync("/api/tags/review");
        Assert.AreEqual(HttpStatusCode.NotFound, delMissing.StatusCode);

        var finalList = await _client.GetFromJsonAsync<TagListResponse>("/api/tags", JsonOpts);
        Assert.AreEqual(1, finalList!.Tags.Count);
        Assert.AreEqual("mr_merge", finalList.Tags[0].Key);
    }

    [TestMethod]
    public async Task ReposApi_GetPostPutDelete_AndValidation()
    {
        // 1. Fresh instance starts with empty repos list (zero-config)
        var initial = await _client.GetFromJsonAsync<RepoListResponse>("/api/repos", JsonOpts);
        Assert.IsNotNull(initial);
        Assert.AreEqual(0, initial.Repos.Count);

        // 2. POST new repo with #RGB shorthand
        var postResp = await _client.PostAsJsonAsync("/api/repos", new
        {
            key = "web-app",
            displayName = "Web App",
            color = "#789",
            aliases = new[] { @"D:\work\web-app", "frontend" },
            pinned = true
        });
        Assert.AreEqual(HttpStatusCode.OK, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<RepoDefinition>(JsonOpts);
        Assert.IsNotNull(created);
        Assert.AreEqual("web-app", created.Key);
        Assert.AreEqual("Web App", created.DisplayName);
        Assert.AreEqual("#778899", created.Color);
        Assert.AreEqual(2, created.Aliases.Count);
        Assert.IsTrue(created.Pinned);

        // 3. POST update existing repo
        var updateResp = await _client.PostAsJsonAsync("/api/repos", new
        {
            key = "WEB-APP",
            displayName = "Frontend",
            color = "#7E93A6",
            aliases = new[] { @"D:\work\web-app" },
            pinned = false
        });
        Assert.AreEqual(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = await updateResp.Content.ReadFromJsonAsync<RepoDefinition>(JsonOpts);
        Assert.AreEqual("Frontend", updated!.DisplayName);
        Assert.AreEqual("#7E93A6", updated.Color);
        Assert.IsFalse(updated.Pinned);

        // 4. POST invalid key / reserved key / invalid color -> 400
        var badReserved = await _client.PostAsJsonAsync("/api/repos", new { key = "all", color = "#7E93A6" });
        Assert.AreEqual(HttpStatusCode.BadRequest, badReserved.StatusCode);

        var badColor = await _client.PostAsJsonAsync("/api/repos", new { key = "api-server", color = "green" });
        Assert.AreEqual(HttpStatusCode.BadRequest, badColor.StatusCode);

        var emptyKey = await _client.PostAsJsonAsync("/api/repos", new { key = "", color = "#849B85" });
        Assert.AreEqual(HttpStatusCode.BadRequest, emptyKey.StatusCode);

        // 5. PUT replace full list
        var putResp = await _client.PutAsJsonAsync("/api/repos", new
        {
            repos = new[]
            {
                new { key = "web-app", displayName = "Web App", color = "#7E93A6", aliases = new[] { @"D:\work\web-app" }, pinned = true },
                new { key = "api-server", displayName = "API Server", color = "#849B85", aliases = new[] { @"D:\work\api-server" }, pinned = true }
            }
        });
        Assert.AreEqual(HttpStatusCode.OK, putResp.StatusCode);
        var replaced = await putResp.Content.ReadFromJsonAsync<RepoListResponse>(JsonOpts);
        Assert.IsNotNull(replaced);
        Assert.AreEqual(2, replaced.Repos.Count);
        Assert.AreEqual("api-server", replaced.Repos[1].Key);

        // 6. PUT duplicate key -> 400 without mutating state
        var badPut = await _client.PutAsJsonAsync("/api/repos", new
        {
            repos = new[]
            {
                new { key = "docs", displayName = "Docs", color = "#C2956B", pinned = false },
                new { key = "DOCS", displayName = "Docs2", color = "#A48996", pinned = false }
            }
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, badPut.StatusCode);

        var afterBadPut = await _client.GetFromJsonAsync<RepoListResponse>("/api/repos", JsonOpts);
        Assert.AreEqual(2, afterBadPut!.Repos.Count);

        // 7. DELETE existing -> 200; DELETE missing -> 404
        var delOk = await _client.DeleteAsync("/api/repos/api-server");
        Assert.AreEqual(HttpStatusCode.OK, delOk.StatusCode);

        var delMissing = await _client.DeleteAsync("/api/repos/api-server");
        Assert.AreEqual(HttpStatusCode.NotFound, delMissing.StatusCode);

        var finalList = await _client.GetFromJsonAsync<RepoListResponse>("/api/repos", JsonOpts);
        Assert.AreEqual(1, finalList!.Repos.Count);
        Assert.AreEqual("web-app", finalList.Repos[0].Key);
    }
}
