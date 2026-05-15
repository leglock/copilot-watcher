# Docker Support Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ship a `Dockerfile` + `compose.yml` so CopilotWatcher can run long-running in a container with persistent snapshot/log storage, without breaking the existing host-based `dotnet run` workflow.

**Architecture:** Introduce a single `Data:Directory` config knob (defaulting to `~/.copilot-watcher`) that both `CopilotModelChecker` and the Serilog file sink read from. Inside Docker, the image sets `Data__Directory=/data` and mounts a named volume there. Multi-stage Dockerfile (SDK → runtime) with non-root user; compose file with `restart: unless-stopped`, named volume, and commented-out env var examples for Pushover/interval/TZ.

**Tech Stack:** .NET 10 Worker SDK, Serilog, Docker BuildKit, Docker Compose v2.

**Spec:** `docs/superpowers/specs/2026-05-15-docker-support-design.md`

---

## Task 1: Add `DataOptions` with a path-resolution helper

**Files:**
- Create: `src/CopilotWatcher/DataOptions.cs`

This task introduces the new options class. No consumers wired up yet — that comes in Tasks 2 and 3. There's no test project in the repo and the spec doesn't ask us to add one, so we validate by reading the resulting file and by the downstream tasks exercising the API.

- [ ] **Step 1: Create `DataOptions.cs`**

Write `src/CopilotWatcher/DataOptions.cs`:

```csharp
namespace CopilotWatcher;

public sealed class DataOptions
{
    public const string SectionName = "Data";
    private const string DefaultDirectoryName = ".copilot-watcher";

    public string? Directory { get; set; }

    public static string ResolveDirectory(string? configuredDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
        {
            return configuredDirectory;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, DefaultDirectoryName);
    }
}
```

Notes:
- `Directory` is nullable so missing/empty config falls through to the home-directory default — matches today's behavior outside Docker.
- `ResolveDirectory` is `static` so `Program.cs` can call it before the DI container exists (needed for the Serilog sink path).
- `System.IO` is brought in via the Worker SDK's implicit usings; no `using` directive required.

- [ ] **Step 2: Verify it compiles**

Run from repo root:

```bash
dotnet build CopilotWatcher.slnx
```

Expected: Build succeeds, no warnings about the new file.

- [ ] **Step 3: Commit**

```bash
git add src/CopilotWatcher/DataOptions.cs
git commit -m "Add DataOptions for configurable data directory"
```

---

## Task 2: Wire `DataOptions` into `Program.cs` (registration + Serilog sink)

**Files:**
- Modify: `src/CopilotWatcher/Program.cs`

We register `DataOptions` in DI (so the checker can resolve it next task) and switch the Serilog file sink to use the resolved path. Behavior must be identical when `Data:Directory` is not set.

- [ ] **Step 1: Update Serilog file sink to use resolved data directory**

Open `src/CopilotWatcher/Program.cs`. In the `AddSerilog` callback, replace the existing `logDir` derivation:

Old (lines 18-30):

```csharp
            if (builder.Configuration.GetValue("FileLogging:Enabled", true))
            {
                var logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".copilot-watcher",
                    "logs");
                Directory.CreateDirectory(logDir);
                lc.WriteTo.File(
                    Path.Combine(logDir, "copilot-watcher-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 31,
                    shared: true);
            }
```

New:

```csharp
            if (builder.Configuration.GetValue("FileLogging:Enabled", true))
            {
                var dataDir = DataOptions.ResolveDirectory(builder.Configuration["Data:Directory"]);
                var logDir = Path.Combine(dataDir, "logs");
                Directory.CreateDirectory(logDir);
                lc.WriteTo.File(
                    Path.Combine(logDir, "copilot-watcher-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 31,
                    shared: true);
            }
```

- [ ] **Step 2: Register `DataOptions` in DI**

In the same file, just after the existing `AddOptions<PushoverOptions>(...)` block (around line 47), add:

```csharp
        builder.Services.AddOptions<DataOptions>()
            .Bind(builder.Configuration.GetSection(DataOptions.SectionName));
```

No `ValidateOnStart()` — an empty/missing value is the legitimate "use the default" signal, mirroring the rationale already documented for `PushoverOptions`.

- [ ] **Step 3: Build to verify the file compiles**

```bash
dotnet build CopilotWatcher.slnx
```

Expected: Build succeeds.

- [ ] **Step 4: Smoke-test that host behavior is unchanged**

```bash
dotnet run --project src/CopilotWatcher -- --run-once
```

Expected:
- Exit code 0.
- `ls ~/.copilot-watcher/` shows `models.json` and `logs/copilot-watcher-<date>.log` exactly as before.
- Log line either `Copilot model list unchanged (N models).` or `Initial Copilot model snapshot captured ...` depending on whether the cache already existed.

- [ ] **Step 5: Commit**

```bash
git add src/CopilotWatcher/Program.cs
git commit -m "Resolve Serilog file sink path via DataOptions and register options"
```

---

## Task 3: Switch `CopilotModelChecker` to use the resolved data directory

**Files:**
- Modify: `src/CopilotWatcher/Services/CopilotModelChecker.cs`

Replace the hardcoded `CacheDirectoryName` constant and the home-directory derivation inside `EnsureCachePath` with the value resolved from `IOptions<DataOptions>`. Keep `CacheFileName` as a private const — it's still hardcoded by design.

- [ ] **Step 1: Add `using Microsoft.Extensions.Options;` and inject `IOptions<DataOptions>`**

In `src/CopilotWatcher/Services/CopilotModelChecker.cs`, add to the top of the file:

```csharp
using Microsoft.Extensions.Options;
```

Then add a field and update the constructor. The new field goes just before the existing `_httpClientFactory` field (line 30):

```csharp
    private readonly string _dataDirectory;
```

Update the constructor (lines 34-42) to:

```csharp
    public CopilotModelChecker(
        IHttpClientFactory httpClientFactory,
        IPushoverNotifier notifier,
        IOptions<DataOptions> dataOptions,
        ILogger<CopilotModelChecker> logger)
    {
        _httpClientFactory = httpClientFactory;
        _notifier = notifier;
        _dataDirectory = DataOptions.ResolveDirectory(dataOptions.Value.Directory);
        _logger = logger;
    }
```

(`DataOptions` lives in the `CopilotWatcher` namespace; this file is in `CopilotWatcher.Services`, so the type is reachable without an extra `using` because the parent namespace is implicit in C#'s name resolution. If the compiler can't find it, add `using CopilotWatcher;` at the top.)

- [ ] **Step 2: Remove the `CacheDirectoryName` constant and update `EnsureCachePath` to use the field**

Delete line 16:

```csharp
    private const string CacheDirectoryName = ".copilot-watcher";
```

Change `EnsureCachePath` from a `static` method (lines 83-89) to an instance method that reads `_dataDirectory`:

Old:

```csharp
    private static string EnsureCachePath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dir = Path.Combine(home, CacheDirectoryName);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, CacheFileName);
    }
```

New:

```csharp
    private string EnsureCachePath()
    {
        Directory.CreateDirectory(_dataDirectory);
        return Path.Combine(_dataDirectory, CacheFileName);
    }
```

The single caller at line 57 (`var cachePath = EnsureCachePath();`) needs no changes — it now resolves to the instance method.

- [ ] **Step 3: Build**

```bash
dotnet build CopilotWatcher.slnx
```

Expected: Build succeeds. If it fails with "type or namespace 'DataOptions' could not be found", add `using CopilotWatcher;` to the top of the file.

- [ ] **Step 4: Smoke-test host behavior is unchanged**

```bash
dotnet run --project src/CopilotWatcher -- --run-once
```

Expected:
- Exit code 0.
- `~/.copilot-watcher/models.json` is still updated.
- Log output matches the previous run exactly (modulo timestamps).

- [ ] **Step 5: Verify overriding `Data:Directory` works**

```bash
Data__Directory=/tmp/copilot-watcher-test dotnet run --project src/CopilotWatcher -- --run-once
```

Expected:
- Exit code 0.
- `ls /tmp/copilot-watcher-test/` shows `models.json` and `logs/copilot-watcher-<date>.log`.
- `~/.copilot-watcher/` was not touched by this run.

Clean up: `rm -rf /tmp/copilot-watcher-test`.

- [ ] **Step 6: Commit**

```bash
git add src/CopilotWatcher/Services/CopilotModelChecker.cs
git commit -m "Resolve cache directory via DataOptions in CopilotModelChecker"
```

---

## Task 4: Add `.dockerignore`

**Files:**
- Create: `.dockerignore`

Keeps the Docker build context small and prevents host build artifacts / IDE state from leaking into image layers.

- [ ] **Step 1: Create `.dockerignore` at repo root**

Write `/.dockerignore`:

```gitignore
# Build outputs
**/bin/
**/obj/

# VCS / IDE
.git/
.gitignore
.vs/
.idea/
*.user
*.suo
*.userosscache

# Docs and design artifacts not needed in the image
docs/
README.md
CLAUDE.md

# Docker artifacts themselves
Dockerfile
.dockerignore
compose.yml
docker-compose.yml
```

- [ ] **Step 2: Commit**

```bash
git add .dockerignore
git commit -m "Add .dockerignore to slim the build context"
```

---

## Task 5: Add the `Dockerfile`

**Files:**
- Create: `Dockerfile`

Multi-stage: SDK image builds and publishes; runtime image runs as a non-root user with `/data` pre-created and owned.

- [ ] **Step 1: Create `Dockerfile` at repo root**

Write `/Dockerfile`:

```dockerfile
# syntax=docker/dockerfile:1.7
ARG DOTNET_VERSION=10.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src

# Restore in its own layer so package restore caches independently of source.
COPY src/CopilotWatcher/CopilotWatcher.csproj ./CopilotWatcher/
RUN dotnet restore ./CopilotWatcher/CopilotWatcher.csproj

# Copy the rest of the project and publish.
COPY src/CopilotWatcher/ ./CopilotWatcher/
RUN dotnet publish ./CopilotWatcher/CopilotWatcher.csproj \
    -c Release \
    -o /app \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:${DOTNET_VERSION} AS runtime
WORKDIR /app

# Non-root user owning the data volume mount point.
RUN useradd --system --uid 1000 --user-group --no-create-home app \
 && mkdir -p /data \
 && chown -R app:app /data

COPY --from=build /app ./

ENV Data__Directory=/data \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_NOLOGO=true

VOLUME ["/data"]
USER app

ENTRYPOINT ["dotnet", "CopilotWatcher.dll"]
```

Notes for the implementer:
- The `# syntax=` directive enables BuildKit features; harmless if the user's daemon doesn't honor it.
- `useradd --no-create-home` keeps the image smaller — the worker never needs `/home/app`. The Worker SDK's `~/.copilot-watcher` default is irrelevant inside the container because `Data__Directory=/data` overrides it.
- `DOTNET_RUNNING_IN_CONTAINER=true` is informational (some libraries change behavior on it) and `DOTNET_NOLOGO=true` quiets the SDK banner — both are conventional in MS sample Dockerfiles.

- [ ] **Step 2: Build the image**

```bash
docker build -t copilot-watcher:test .
```

Expected:
- Build completes successfully.
- Final image size is in the ~200-250 MB range (runtime image base).

- [ ] **Step 3: Run the image once with `--run-once` to verify the app boots inside the container**

```bash
docker run --rm copilot-watcher:test --run-once
```

Expected:
- Either `Initial Copilot model snapshot captured (N models). Cached at /data/models.json.` or `Copilot model list unchanged (N models).` — the former on first ever run for an empty volume, the latter on subsequent runs. Since this is `--rm` with no volume, expect the "initial snapshot" line.
- Process exits 0.

- [ ] **Step 4: Verify the container user is non-root**

```bash
docker run --rm --entrypoint sh copilot-watcher:test -c 'whoami && id'
```

Expected: `app` and `uid=1000(app) gid=1000(app) groups=1000(app)`.

- [ ] **Step 5: Commit**

```bash
git add Dockerfile
git commit -m "Add multi-stage Dockerfile with non-root runtime user"
```

---

## Task 6: Add `compose.yml`

**Files:**
- Create: `compose.yml`

Recommended self-host setup: named volume, restart policy, env var hints for Pushover / interval / TZ.

- [ ] **Step 1: Create `compose.yml` at repo root**

Write `/compose.yml`:

```yaml
services:
  copilot-watcher:
    build: .
    image: copilot-watcher:latest
    container_name: copilot-watcher
    restart: unless-stopped
    volumes:
      - copilot-watcher-data:/data
    environment:
      - TZ=UTC
      # - Worker__IntervalHours=1
      # - Pushover__Token=
      # - Pushover__User=

volumes:
  copilot-watcher-data:
```

- [ ] **Step 2: Build and start the stack**

```bash
docker compose up -d --build
```

Expected:
- Image builds (or reuses cache from Task 5).
- `copilot-watcher` container reaches `Started` state.

- [ ] **Step 3: Verify logs show the worker waiting for its next boundary**

```bash
docker compose logs copilot-watcher
```

Expected output contains lines similar to:
- `Application started. Press Ctrl+C to shut down.`
- No errors, no crash loop.

- [ ] **Step 4: Trigger a one-shot run inside the container to populate `/data`**

```bash
docker compose exec copilot-watcher dotnet CopilotWatcher.dll --run-once
```

Expected:
- Log line `Initial Copilot model snapshot captured (N models). Cached at /data/models.json.` (first time) or `Copilot model list unchanged (N models).` (subsequent times).
- Exit code 0.

- [ ] **Step 5: Verify `/data` contents and ownership**

```bash
docker compose exec copilot-watcher ls -la /data /data/logs
```

Expected:
- `models.json` and `logs/` both owned by `app:app`.
- At least one `copilot-watcher-<date>.log` under `logs/`.

- [ ] **Step 6: Verify volume persistence across container recreation**

```bash
docker compose down
docker compose up -d
docker compose exec copilot-watcher dotnet CopilotWatcher.dll --run-once
docker compose logs --tail=20 copilot-watcher
```

Expected: the last log line is `Copilot model list unchanged (N models).` — proving the volume preserved the snapshot.

- [ ] **Step 7: Tear down**

```bash
docker compose down
```

(Leave the volume in place for now — it'll be cleaned up in the final verification.)

- [ ] **Step 8: Commit**

```bash
git add compose.yml
git commit -m "Add compose.yml with named volume and env var hints"
```

---

## Task 7: README — add the "Run with Docker" section

**Files:**
- Modify: `README.md`

Add the Docker instructions without disturbing the existing host-based "Run" section. Insert the new section after the existing "Run" section (which ends at line 40) and before "Configuration" (line 42).

- [ ] **Step 1: Insert the new section**

In `README.md`, insert this block immediately after the existing "Run" section (after line 40, before the `## Configuration` heading):

```markdown
## Run with Docker

Long-running self-host via Compose. The snapshot and log files live in a named volume so they survive container restarts:

```bash
docker compose up -d --build
docker compose logs -f copilot-watcher
```

Cached snapshot and logs land under `/data` inside the container (named volume `copilot-watcher-data`). To override the schedule or wire up Pushover, uncomment the relevant lines in `compose.yml`:

```yaml
    environment:
      - TZ=America/New_York            # schedule anchors to local midnight in this TZ
      - Worker__IntervalHours=6
      - Pushover__Token=<app-token>
      - Pushover__User=<user-key>
```

Alternatively, drop those values into a `.env` file next to `compose.yml`; Compose auto-loads it.
```

(Note: the code fences inside the inserted block above need to be literal triple-backticks in the README — leave them as-is when copying.)

- [ ] **Step 2: Render-check the result**

Open `README.md` and confirm:
- The new section appears between "Run" and "Configuration".
- Code blocks render cleanly (no nested-fence rendering issues).
- The existing host-based instructions in "Run" are untouched.

- [ ] **Step 3: Commit**

```bash
git add README.md
git commit -m "Document Docker / Compose usage in README"
```

---

## Task 8: CLAUDE.md — note the new config key and Docker artifacts

**Files:**
- Modify: `CLAUDE.md`

Keep this short — CLAUDE.md is for orientation, not duplicating the README.

- [ ] **Step 1: Add a Docker bullet under "Project conventions and gotchas"**

Open `CLAUDE.md`. In the "Project conventions and gotchas" section, append this bullet at the end of the list:

```markdown
- **Docker / data directory.** The data directory (snapshot JSON + Serilog file sink) is configurable via `Data:Directory` (env: `Data__Directory`). Unset/empty falls back to `~/.copilot-watcher` — i.e. host runs behave exactly as before. The Docker image sets `Data__Directory=/data` and the `compose.yml` mounts a named volume there. Both `Program.cs` and `CopilotModelChecker` resolve the path through `DataOptions.ResolveDirectory(...)` — keep them in sync via that helper.
```

- [ ] **Step 2: Commit**

```bash
git add CLAUDE.md
git commit -m "Note Data:Directory config key and Docker layout in CLAUDE.md"
```

---

## Task 9: End-to-end verification and cleanup

**Files:** none modified — this is a final pass against the spec's verification checklist.

- [ ] **Step 1: Host build still works**

```bash
dotnet build CopilotWatcher.slnx
```

Expected: Build succeeded.

- [ ] **Step 2: Host run still writes to `~/.copilot-watcher`**

```bash
dotnet run --project src/CopilotWatcher -- --run-once
ls -la ~/.copilot-watcher/
```

Expected: `models.json` present and recently modified; `logs/copilot-watcher-<today>.log` present.

- [ ] **Step 3: Docker image builds**

```bash
docker build -t copilot-watcher:verify .
```

Expected: Build succeeds.

- [ ] **Step 4: Compose stack runs**

```bash
docker compose up -d --build
docker compose ps
```

Expected: `copilot-watcher` service is `Up`.

- [ ] **Step 5: Volume persistence**

```bash
docker compose exec copilot-watcher dotnet CopilotWatcher.dll --run-once
docker compose exec copilot-watcher ls /data /data/logs
docker compose down
docker compose up -d
docker compose exec copilot-watcher dotnet CopilotWatcher.dll --run-once
docker compose logs --tail=5 copilot-watcher
```

Expected: last log line is `Copilot model list unchanged (N models).` — the snapshot survived.

- [ ] **Step 6: Non-root user inside the container**

```bash
docker compose exec copilot-watcher whoami
docker compose exec copilot-watcher ls -la /data
```

Expected: `app`; `/data` and its contents are owned by `app:app`.

- [ ] **Step 7: Pushover env passthrough (only if you have credentials handy — otherwise skip)**

Edit `compose.yml` temporarily to uncomment `Pushover__Token` / `Pushover__User` and set real values, then:

```bash
docker compose exec copilot-watcher rm /data/models.json
docker compose down
docker compose up -d
docker compose exec copilot-watcher dotnet CopilotWatcher.dll --run-once
docker compose exec copilot-watcher dotnet CopilotWatcher.dll --run-once
```

Expected: the second `--run-once` (which sees a "removed all models" diff against the fresh snapshot from the first) triggers a Pushover notification. **Revert the `compose.yml` edits before committing anything.**

- [ ] **Step 8: Tear down**

```bash
docker compose down -v          # -v deletes the named volume
docker image rm copilot-watcher:test copilot-watcher:verify copilot-watcher:latest 2>/dev/null || true
```

- [ ] **Step 9: Final sanity check — git is clean**

```bash
git status
```

Expected: working tree clean; all task commits present in `git log`.
