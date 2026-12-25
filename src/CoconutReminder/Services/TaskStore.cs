using CoconutReminder.Models;

namespace CoconutReminder.Services;

public sealed record TaskTransitionEventArgs(TaskItem Task, bool WasActive);

public sealed class TaskStore
{
    private readonly PersistenceService _persistence;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly RepoStore? _repoStore;
    private readonly TimeSpan _progressSaveInterval;
    private System.Threading.Timer? _pendingSave;
    private readonly object _sync = new();
    private readonly List<TaskItem> _active = new();
    private readonly List<TaskItem> _archived = new();
    private long _archiveRevision;
    private const int MaxArchivedItems = 500;

    public event Action<TaskItem>? TaskAdded;
    public event Action<TaskItem>? TaskUpdated;
    public event Action<TaskTransitionEventArgs>? TaskCompleted;
    public event Action<string>? TaskRemoved;
    public event Action<int>? ArchiveCleared;
    public event Action? TasksChanged;

    public TaskStore(
        PersistenceService persistence,
        Func<DateTimeOffset>? utcNow = null,
        RepoStore? repoStore = null,
        TimeSpan? progressSaveInterval = null)
    {
        _persistence = persistence;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _repoStore = repoStore;
        _progressSaveInterval = progressSaveInterval ?? TimeSpan.Zero;
    }

    private string NormalizeRepo(string? raw) =>
        _repoStore is not null ? _repoStore.NormalizeRepo(raw) : RepoNormalizer.Normalize(raw);

    public void LoadFromDisk(bool validatePids = true, Func<int, ProcessProbeResult>? probe = null)
    {
        lock (_sync)
        {
            FlushPendingSaves();
            var doc = _persistence.LoadTasks();
            _active.Clear();
            _archived.Clear();
            _archiveRevision++;

            foreach (var item in doc.Active)
            {
                SanitizeLoadedItem(item);
                if (item.IsActive)
                {
                    _active.Add(item);
                }
                else
                {
                    item.CompletedAt ??= item.UpdatedAt;
                    _archived.Add(item);
                }
            }

            foreach (var item in doc.Archived)
            {
                if (item.IsActive)
                {
                    item.Status = BubbleTaskStatus.Done;
                }
                SanitizeLoadedItem(item);
                item.CompletedAt ??= item.UpdatedAt;
                _archived.Add(item);
            }

            SortArchivedLocked();
        }

        if (validatePids)
        {
            SweepStaleAndExitedTasks(probe ?? ProcessProbe.DefaultProbe, isStartupRecovery: true);
        }

        TasksChanged?.Invoke();
    }

    public (int ActiveCount, int ArchivedCount) GetCounts()
    {
        lock (_sync)
        {
            return (_active.Count, _archived.Count);
        }
    }

    public List<TaskItem> GetTasks(string? state = "all", string? repoFilter = null, string? kindFilter = null)
    {
        var normalizedState = (state ?? "all").Trim().ToLowerInvariant();
        string? normalizedRepo = null;
        if (!string.IsNullOrWhiteSpace(repoFilter) &&
            !repoFilter.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            normalizedRepo = NormalizeRepo(repoFilter);
        }

        string? normalizedKind = null;
        if (!string.IsNullOrWhiteSpace(kindFilter) &&
            !kindFilter.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            normalizedKind = TaskKindNormalizer.Normalize(kindFilter);
        }

        lock (_sync)
        {
            IEnumerable<TaskItem> source = normalizedState switch
            {
                "active" => _active,
                "archived" => _archived,
                _ => _active.Concat(_archived)
            };

            if (normalizedRepo is not null)
            {
                source = source.Where(t => string.Equals(t.Repo, normalizedRepo, StringComparison.OrdinalIgnoreCase));
            }

            if (normalizedKind is not null)
            {
                source = source.Where(t => string.Equals(t.Kind, normalizedKind, StringComparison.OrdinalIgnoreCase));
            }

            return source.Select(t => t.Clone()).ToList();
        }
    }

    public TaskItem? GetActiveById(string id)
    {
        lock (_sync)
        {
            return _active.FirstOrDefault(t => t.Id == id)?.Clone();
        }
    }

    public (IReadOnlyList<TaskItem> Items, long Revision) GetArchiveSnapshot()
    {
        lock (_sync)
        {
            return (_archived.Select(t => t.Clone()).ToList(), _archiveRevision);
        }
    }

    public TaskItem? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        lock (_sync)
        {
            var found = _active.FirstOrDefault(t => t.Id == id)
                        ?? _archived.FirstOrDefault(t => t.Id == id);
            return found?.Clone();
        }
    }

    public TaskItem UpsertTask(CreateOrUpsertTaskRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new ArgumentException("Task name is required.", nameof(request));
        }

        var now = _utcNow();
        var id = string.IsNullOrWhiteSpace(request.Id)
            ? $"t_{Guid.NewGuid():N}"[..12]
            : request.Id.Trim();
        var repo = NormalizeRepo(request.Repo);
        var hasKind = !string.IsNullOrWhiteSpace(request.Kind);
        var normalizedKind = hasKind ? TaskKindNormalizer.Normalize(request.Kind) : TaskKindNormalizer.General;
        var hasUrl = request.Url is not null;
        var normalizedUrl = string.IsNullOrWhiteSpace(request.Url) ? null : request.Url.Trim();
        var status = BubbleTaskStatus.Running;
        var hasStatus = !string.IsNullOrWhiteSpace(request.Status);
        if (hasStatus)
        {
            if (!BubbleTaskStatusExtensions.TryParseStatus(request.Status, out status))
            {
                throw new ArgumentException($"Invalid status: {request.Status}", nameof(request));
            }
        }

        int? clampedProgress = request.Progress.HasValue
            ? Math.Clamp(request.Progress.Value, 0, 100)
            : null;

        TaskItem snapshot;
        bool fireAdded = false;
        bool fireUpdated = false;
        TaskTransitionEventArgs? fireCompleted = null;

        lock (_sync)
        {
            var activeIndex = _active.FindIndex(t => t.Id == id);
            var archivedIndex = activeIndex < 0 ? _archived.FindIndex(t => t.Id == id) : -1;
            var previous = activeIndex >= 0 ? GetMetadata(_active[activeIndex]) : default;

            if (activeIndex >= 0 || archivedIndex >= 0)
            {
                var existing = activeIndex >= 0 ? _active[activeIndex] : _archived[archivedIndex];
                // A suspend/resume or a refresh while suspended must not implicitly promote a queued/blocked task.
                if (activeIndex >= 0 && !hasStatus && (existing.IsSuspended || request.IsSuspended.HasValue))
                {
                    status = existing.Status;
                }
                if (archivedIndex >= 0 && status.IsActive())
                {
                    ResetForNewRun(existing, now);
                }

                existing.Repo = repo;
                existing.Name = request.Name.Trim();
                if (hasKind) existing.Kind = normalizedKind;
                if (hasUrl) existing.Url = normalizedUrl;
                existing.Status = status;
                if (request.Progress.HasValue) existing.Progress = clampedProgress;
                if (request.Detail is not null) existing.Detail = request.Detail;
                if (request.Source is not null) existing.Source = request.Source;
                if (request.Pid.HasValue) existing.Pid = request.Pid.Value > 0 ? request.Pid.Value : null;
                if (request.TtlSeconds.HasValue) existing.TtlSeconds = request.TtlSeconds.Value > 0 ? request.TtlSeconds.Value : null;
                existing.UpdatedAt = now;
                existing.LastHeartbeatAt = now;
                ApplySuspension(existing, request.IsSuspended);

                if (activeIndex >= 0 && status.IsTerminal())
                {
                    existing.CompletedAt = now;
                    _active.RemoveAt(activeIndex);
                    InsertArchivedLocked(existing);
                    snapshot = existing.Clone();
                    fireCompleted = new TaskTransitionEventArgs(snapshot, WasActive: true);
                }
                else if (archivedIndex >= 0 && status.IsActive())
                {
                    _archived.RemoveAt(archivedIndex);
                    _active.Add(existing);
                    snapshot = existing.Clone();
                    fireAdded = true;
                }
                else
                {
                    if (archivedIndex >= 0)
                    {
                        existing.CompletedAt ??= now;
                        SortArchivedLocked();
                    }
                    snapshot = existing.Clone();
                    fireUpdated = true;
                }
            }
            else
            {
                var created = new TaskItem
                {
                    Id = id,
                    Repo = repo,
                    Name = request.Name.Trim(),
                    Kind = normalizedKind,
                    Url = normalizedUrl,
                    Status = status,
                    Progress = clampedProgress,
                    Detail = request.Detail,
                    Source = string.IsNullOrWhiteSpace(request.Source) ? "manual" : request.Source.Trim(),
                    Pid = request.Pid is > 0 ? request.Pid : null,
                    TtlSeconds = request.TtlSeconds is > 0 ? request.TtlSeconds : null,
                    CreatedAt = now,
                    UpdatedAt = now,
                    LastHeartbeatAt = now,
                    CompletedAt = status.IsTerminal() ? now : null
                };
                ApplySuspension(created, request.IsSuspended);

                if (status.IsActive())
                {
                    _active.Add(created);
                    snapshot = created.Clone();
                    fireAdded = true;
                }
                else
                {
                    InsertArchivedLocked(created);
                    snapshot = created.Clone();
                    fireCompleted = new TaskTransitionEventArgs(snapshot, WasActive: false);
                }
            }

            if (archivedIndex >= 0 || snapshot.IsTerminal) _archiveRevision++;
            try { PersistLocked(progressOnly: activeIndex >= 0 && previous == GetMetadata(snapshot)); }
            catch when (fireAdded && archivedIndex < 0)
            {
                // A failed add must not appear later when an unrelated change is saved.
                _active.RemoveAt(_active.Count - 1);
                throw;
            }
        }

        if (fireAdded) TaskAdded?.Invoke(snapshot);
        if (fireUpdated) TaskUpdated?.Invoke(snapshot);
        if (fireCompleted is not null) TaskCompleted?.Invoke(fireCompleted);
        TasksChanged?.Invoke();

        return snapshot;
    }

    public TaskItem? PatchTask(string id, PatchTaskRequest request) =>
        PatchTaskCore(id, request, activeOnly: false);

    internal TaskItem? PatchActiveTask(string id, PatchTaskRequest request) =>
        PatchTaskCore(id, request, activeOnly: true);

    private TaskItem? PatchTaskCore(string id, PatchTaskRequest request, bool activeOnly)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        BubbleTaskStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            if (!BubbleTaskStatusExtensions.TryParseStatus(request.Status, out var st))
            {
                throw new ArgumentException($"Invalid status: {request.Status}", nameof(request));
            }
            parsedStatus = st;
        }

        var now = _utcNow();
        TaskItem snapshot;
        bool fireAdded = false;
        bool fireUpdated = false;
        TaskTransitionEventArgs? fireCompleted = null;

        lock (_sync)
        {
            var activeIndex = _active.FindIndex(t => t.Id == id);
            var archivedIndex = !activeOnly && activeIndex < 0 ? _archived.FindIndex(t => t.Id == id) : -1;

            if (activeIndex < 0 && archivedIndex < 0)
            {
                return null;
            }

            var target = activeIndex >= 0 ? _active[activeIndex] : _archived[archivedIndex];
            // A CLI caller expects either a durable result or a failure. Retain only
            // the state needed to undo the edit, including archive eviction on completion.
            var original = activeOnly ? target.Clone() : null;
            var archive = activeOnly && parsedStatus?.IsTerminal() == true ? _archived.ToArray() : null;
            var previous = GetMetadata(target);
            if (archivedIndex >= 0 && parsedStatus?.IsActive() == true)
            {
                ResetForNewRun(target, now);
            }

            if (!string.IsNullOrWhiteSpace(request.Repo))
            {
                target.Repo = NormalizeRepo(request.Repo);
            }

            if (!string.IsNullOrWhiteSpace(request.Name))
            {
                target.Name = request.Name.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.Kind))
            {
                target.Kind = TaskKindNormalizer.Normalize(request.Kind);
            }

            if (request.Url is not null)
            {
                target.Url = string.IsNullOrWhiteSpace(request.Url) ? null : request.Url.Trim();
            }

            if (request.ClearProgress == true)
            {
                target.Progress = null;
            }
            else if (request.Progress.HasValue)
            {
                target.Progress = Math.Clamp(request.Progress.Value, 0, 100);
            }

            if (request.Detail is not null)
            {
                target.Detail = request.Detail;
            }

            if (request.Source is not null)
            {
                target.Source = request.Source;
            }

            if (request.Pid.HasValue)
            {
                target.Pid = request.Pid.Value > 0 ? request.Pid.Value : null;
            }

            if (request.TtlSeconds.HasValue)
            {
                target.TtlSeconds = request.TtlSeconds.Value > 0 ? request.TtlSeconds.Value : null;
            }

            target.UpdatedAt = now;
            target.LastHeartbeatAt = now;
            target.Status = parsedStatus ?? target.Status;
            ApplySuspension(target, request.IsSuspended);

            if (activeIndex >= 0 && target.IsTerminal)
            {
                if (target.Status == BubbleTaskStatus.Done && target.Progress.HasValue) target.Progress = 100;
                target.CompletedAt = now;
                _active.RemoveAt(activeIndex);
                InsertArchivedLocked(target);
                snapshot = target.Clone();
                fireCompleted = new TaskTransitionEventArgs(snapshot, WasActive: true);
            }
            else if (archivedIndex >= 0 && target.IsActive)
            {
                _archived.RemoveAt(archivedIndex);
                _active.Add(target);
                snapshot = target.Clone();
                fireAdded = true;
            }
            else
            {
                snapshot = target.Clone();
                fireUpdated = true;
            }

            try { PersistLocked(progressOnly: !activeOnly && activeIndex >= 0 && previous == GetMetadata(snapshot)); }
            catch when (original is not null)
            {
                if (archive is null) _active[activeIndex] = original;
                else
                {
                    _active.Insert(activeIndex, original);
                    _archived.Clear();
                    _archived.AddRange(archive);
                }
                throw;
            }
            if (archivedIndex >= 0 || snapshot.IsTerminal) _archiveRevision++;
        }

        if (fireAdded) TaskAdded?.Invoke(snapshot);
        if (fireUpdated) TaskUpdated?.Invoke(snapshot);
        if (fireCompleted is not null) TaskCompleted?.Invoke(fireCompleted);
        TasksChanged?.Invoke();

        return snapshot;
    }

    public TaskItem? CompleteTask(
        string id,
        BubbleTaskStatus terminalStatus = BubbleTaskStatus.Done,
        string? detail = null,
        bool appendDetail = false) =>
        CompleteTaskCore(id, terminalStatus, detail, appendDetail, observed: null);

    private TaskItem? CompleteTaskCore(
        string id, BubbleTaskStatus terminalStatus, string? detail, bool appendDetail, TaskItem? observed)
    {
        if (!terminalStatus.IsTerminal())
        {
            throw new ArgumentException("Completion status must be done, failed, or cancelled.", nameof(terminalStatus));
        }

        var now = _utcNow();
        TaskItem snapshot;
        bool wasActive;

        lock (_sync)
        {
            var activeIndex = _active.FindIndex(t => t.Id == id);
            var archivedIndex = activeIndex < 0 ? _archived.FindIndex(t => t.Id == id) : -1;

            if (activeIndex < 0 && archivedIndex < 0)
            {
                return null;
            }

            var target = activeIndex >= 0 ? _active[activeIndex] : _archived[archivedIndex];
            wasActive = activeIndex >= 0;

            // A heartbeat, suspension, completion or restart can arrive after the watchdog released the lock.
            if (observed is not null && (!wasActive || target.IsSuspended || target.CreatedAt != observed.CreatedAt ||
                target.LastHeartbeatAt != observed.LastHeartbeatAt || target.Pid != observed.Pid ||
                target.TtlSeconds != observed.TtlSeconds))
            {
                return null;
            }

            target.Status = terminalStatus;
            ApplySuspension(target, false);
            if (terminalStatus == BubbleTaskStatus.Done && target.Progress.HasValue)
            {
                target.Progress = 100;
            }

            if (!string.IsNullOrWhiteSpace(detail))
            {
                if (appendDetail && !string.IsNullOrWhiteSpace(target.Detail))
                {
                    target.Detail = $"{target.Detail} | {detail.Trim()}";
                }
                else
                {
                    target.Detail = detail.Trim();
                }
            }

            target.UpdatedAt = now;
            target.LastHeartbeatAt = now;
            target.CompletedAt = now;

            if (wasActive)
            {
                _active.RemoveAt(activeIndex);
                InsertArchivedLocked(target);
            }
            else
            {
                SortArchivedLocked();
            }

            snapshot = target.Clone();
            _archiveRevision++;
            PersistLocked();
        }

        TaskCompleted?.Invoke(new TaskTransitionEventArgs(snapshot, wasActive));
        TasksChanged?.Invoke();
        return snapshot;
    }

    public bool DeleteTask(string id) => DeleteTaskCore(id, null);

    // UI actions apply only to the archive snapshot the user saw. A new run can reuse the same
    // ID and even the same timestamps, so compare the revision under the mutation lock.
    public bool DeleteArchivedTask(string id, long revision) => DeleteTaskCore(id, revision);

    private bool DeleteTaskCore(string id, long? archiveRevision)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        bool removed;
        lock (_sync)
        {
            if (archiveRevision.HasValue && archiveRevision != _archiveRevision) return false;
            removed = !archiveRevision.HasValue && _active.RemoveAll(t => t.Id == id) > 0;
            if (!removed)
            {
                removed = _archived.RemoveAll(t => t.Id == id) > 0;
                if (removed) _archiveRevision++;
            }

            if (removed)
            {
                PersistLocked();
            }
        }

        if (removed)
        {
            TaskRemoved?.Invoke(id);
            TasksChanged?.Invoke();
        }

        return removed;
    }

    public int ClearArchived() => ClearArchivedCore(null);

    public int ClearArchivedIfUnchanged(long revision) => ClearArchivedCore(revision);

    private int ClearArchivedCore(long? archiveRevision)
    {
        int count;
        lock (_sync)
        {
            if (archiveRevision.HasValue && archiveRevision != _archiveRevision) return 0;
            count = _archived.Count;
            if (count == 0)
            {
                return 0;
            }

            _archived.Clear();
            _archiveRevision++;
            PersistLocked();
        }

        ArchiveCleared?.Invoke(count);
        TasksChanged?.Invoke();
        return count;
    }

    public void UpdateNormalizedPositions(IReadOnlyDictionary<string, (double NormX, double NormY)> positions, bool persist = true)
    {
        if (positions.Count == 0)
        {
            return;
        }

        lock (_sync)
        {
            bool changed = false;
            foreach (var item in _active)
            {
                if (positions.TryGetValue(item.Id, out var pos))
                {
                    var cx = Math.Clamp(pos.NormX, 0.05, 0.95);
                    var cy = Math.Clamp(pos.NormY, 0.05, 0.95);
                    if (item.NormX != cx || item.NormY != cy)
                    {
                        item.NormX = cx;
                        item.NormY = cy;
                        changed = true;
                    }
                }
            }

            if (changed && persist)
            {
                PersistLocked();
            }
        }
    }

    public int SweepStaleAndExitedTasks(Func<int, ProcessProbeResult> probe, bool isStartupRecovery)
    {
        var now = _utcNow();
        var toFail = new List<(TaskItem Observed, string Reason)>();

        lock (_sync)
        {
            foreach (var task in _active)
            {
                if (task.IsSuspended) continue;

                if (task.Pid is > 0)
                {
                    var result = probe(task.Pid.Value);
                    if (!result.IsRunning)
                    {
                        var reason = isStartupRecovery
                            ? L.Format("Str_Watchdog_RestartExited", task.Pid.Value)
                            : L.Format("Str_Watchdog_ProcessExited", task.Pid.Value);
                        toFail.Add((task.Clone(), reason));
                        continue;
                    }

                    if (!result.AccessDenied &&
                        result.StartTimeUtc.HasValue &&
                        result.StartTimeUtc.Value > task.CreatedAt.AddSeconds(5))
                    {
                        var reason = isStartupRecovery
                            ? L.Format("Str_Watchdog_RestartPidReused", task.Pid.Value)
                            : L.Format("Str_Watchdog_ProcessPidReused", task.Pid.Value);
                        toFail.Add((task.Clone(), reason));
                        continue;
                    }
                }

                if (!isStartupRecovery && task.TtlSeconds is > 0)
                {
                    var elapsedSinceHeartbeat = (now - task.LastHeartbeatAt).TotalSeconds;
                    if (elapsedSinceHeartbeat > task.TtlSeconds.Value)
                    {
                        toFail.Add((task.Clone(), L.Format("Str_Watchdog_HeartbeatTimeout", task.TtlSeconds.Value)));
                    }
                }
            }
        }

        int failedCount = 0;
        foreach (var (observed, reason) in toFail)
        {
            if (CompleteTaskCore(observed.Id, BubbleTaskStatus.Failed, reason, appendDetail: true, observed) is not null)
            {
                failedCount++;
            }
        }

        return failedCount;
    }

    public void SaveSnapshotNow()
    {
        lock (_sync)
        {
            PersistLocked();
        }
    }

    public void FlushPendingSaves()
    {
        lock (_sync)
        {
            if (_pendingSave is not null)
            {
                PersistLocked();
            }
        }
    }

    private static void ApplySuspension(TaskItem task, bool? requested)
    {
        task.IsSuspended = task.IsActive && (requested ?? task.IsSuspended);
        task.SuspendedAt = task.IsSuspended ? task.SuspendedAt ?? task.UpdatedAt : null;
    }

    // Reusing a completed ID starts a new run. Keep task metadata and bubble position.
    private static void ResetForNewRun(TaskItem task, DateTimeOffset now)
    {
        task.CreatedAt = now;
        task.CompletedAt = null;
        ApplySuspension(task, false);
        task.Progress = null;
        task.Detail = null;
        task.Pid = null;
        task.TtlSeconds = null;
    }

    private void InsertArchivedLocked(TaskItem item)
    {
        _archived.Insert(0, item);
        SortArchivedLocked();
        if (_archived.Count > MaxArchivedItems)
        {
            _archived.RemoveRange(MaxArchivedItems, _archived.Count - MaxArchivedItems);
        }
    }

    private void SortArchivedLocked()
    {
        _archived.Sort((a, b) =>
        {
            var ta = a.CompletedAt ?? a.UpdatedAt;
            var tb = b.CompletedAt ?? b.UpdatedAt;
            return tb.CompareTo(ta);
        });
    }

    // Compare effective metadata to batch progress-only writes.
    private static (string Repo, string Name, string Kind, string? Url, BubbleTaskStatus Status, bool IsSuspended,
        string? Detail, string? Source, int? Pid, int? TtlSeconds) GetMetadata(TaskItem task) =>
        (task.Repo, task.Name, task.Kind, task.Url, task.Status, task.IsSuspended,
         task.Detail, task.Source, task.Pid, task.TtlSeconds);

    private void PersistLocked(bool progressOnly = false)
    {
        if (progressOnly && _progressSaveInterval > TimeSpan.Zero)
        {
            // Start once per batch. Continuous heartbeats must not postpone the write indefinitely.
            _pendingSave ??= new System.Threading.Timer(
                WritePendingProgress, null, _progressSaveInterval, Timeout.InfiniteTimeSpan);
            return;
        }

        // SaveTasks serializes synchronously under _sync, so no separate or stale snapshot is needed.
        var doc = new TaskStorageDocument
        {
            SchemaVersion = 1,
            SavedAt = _utcNow(),
            Active = _active,
            Archived = _archived
        };
        _persistence.SaveTasks(doc);
        _pendingSave?.Dispose();
        _pendingSave = null;
    }

    private void WritePendingProgress(object? state)
    {
        lock (_sync)
        {
            if (_pendingSave is null)
            {
                return;
            }

            try
            {
                PersistLocked();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning("Task progress save failed: {0}", ex.Message);
                _pendingSave.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void SanitizeLoadedItem(TaskItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Id))
        {
            item.Id = $"t_{Guid.NewGuid():N}"[..12];
        }

        item.Repo = NormalizeRepo(item.Repo);
        item.Kind = TaskKindNormalizer.Normalize(item.Kind);
        item.Url = string.IsNullOrWhiteSpace(item.Url) ? null : item.Url.Trim();
        if (string.IsNullOrWhiteSpace(item.Name))
        {
            item.Name = L.Get("Str_Task_Unnamed");
        }

        if (item.Progress.HasValue)
        {
            item.Progress = Math.Clamp(item.Progress.Value, 0, 100);
        }

        if (item.CreatedAt == default)
        {
            item.CreatedAt = DateTimeOffset.UtcNow;
        }

        if (item.UpdatedAt == default)
        {
            item.UpdatedAt = item.CreatedAt;
        }

        if (item.LastHeartbeatAt == default)
        {
            item.LastHeartbeatAt = item.UpdatedAt;
        }

        ApplySuspension(item, null);
    }
}
