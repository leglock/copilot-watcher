# Docker support for CopilotWatcher

## Context

CopilotWatcher is a long-running .NET 10 background worker. Today it runs via `dotnet run` on a machine with the .NET 10 SDK installed and writes its snapshot + log files to `~/.copilot-watcher/`. To self-host it on a homelab/VPS without a host-installed SDK, we need a container image.

Goals:

- Ship a `Dockerfile` and `compose.yml` so a self-hoster can `docker compose up -d` and have a working watcher.
- Persist the snapshot and logs across container restarts so we don't keep emitting "initial capture" and miss changes that happen during downtime.
- Don't break the existing host-based workflow (`dotnet run`, `~/.copilot-watcher/`).

Out of scope: publishing the image to a registry, GitHub Actions workflow, health checks, Kubernetes manifests, multi-arch builds.

## Approach

Three components: a small code change to make the data directory configurable, a multi-stage `Dockerfile`, and a `compose.yml` that wires the recommended run setup. Plus `.dockerignore` and a README update.

### 1. Configurable data directory

Today the snapshot path and log directory are derived from `Environment.GetFolderPath(UserProfile)` + `".copilot-watcher"` and used by:

- `src/CopilotWatcher/Services/CopilotModelChecker.cs` — the two `const` strings at the top of the class and the `GetCacheDirectory()` / `GetCachePath()` helpers.
- `src/CopilotWatcher/Program.cs` — the Serilog file sink path under the `if (fileLoggingEnabled)` block (around the `~/.copilot-watcher/logs/` derivation).

Introduce a new options class to hold the path so both consumers read from one place:

- **New file**: `src/CopilotWatcher/DataOptions.cs`
  - Property: `string Directory { get; set; }`
  - Default value resolved at bind time isn't possible directly — instead, bind from configuration and fall back to `~/.copilot-watcher` when the bound value is null/empty.
- **`Program.cs`**:
  - Register `DataOptions` bound from configuration section `"Data"` (so `CopilotModelChecker` can resolve it via `IOptions<DataOptions>`).
  - For the Serilog file sink: the `AddSerilog` callback runs before the host is built, so resolve the path directly from `builder.Configuration` via `DataOptions.ResolveDirectory(builder.Configuration["Data:Directory"])` and use it for the file sink path. This mirrors how the existing block already reads `FileLogging:Enabled` directly off `builder.Configuration`.
- **`CopilotModelChecker.cs`**: replace the two `const` strings (cache dir name + file name) with a path computed from `IOptions<DataOptions>`. The "fall back to home if null/empty" logic lives in one shared place — a small static helper on `DataOptions` (e.g. `DataOptions.ResolveDirectory(string?)`) so `Program.cs` and the checker can't disagree.

Behavior:

- Outside Docker (no env var, no appsettings override): resolves to `~/.copilot-watcher/`. Identical to today.
- Inside Docker: the image sets `Data__Directory=/data`, so both the snapshot and logs land under the mounted volume.

The existing `Worker:IntervalHours` / `Pushover:*` / `FileLogging:Enabled` configuration keys keep working unchanged.

### 2. Dockerfile (multi-stage)

**File**: `Dockerfile` at repo root.

- **Build stage** (`mcr.microsoft.com/dotnet/sdk:10.0`):
  1. `WORKDIR /src`
  2. Copy `src/CopilotWatcher/CopilotWatcher.csproj` and `dotnet restore` it (separate layer so package restore caches independently of source changes).
  3. Copy the rest of `src/CopilotWatcher/`.
  4. `dotnet publish CopilotWatcher.csproj -c Release -o /app /p:UseAppHost=false` — framework-dependent publish.
- **Runtime stage** (`mcr.microsoft.com/dotnet/runtime:10.0`):
  1. Create a non-root user (`useradd -r -u 1000 app` or similar) and a `/data` directory `chown`ed to that user.
  2. `WORKDIR /app`, `COPY --from=build /app .`
  3. `ENV Data__Directory=/data`
  4. `VOLUME /data`
  5. `USER app`
  6. `ENTRYPOINT ["dotnet", "CopilotWatcher.dll"]`

Notes:

- Use the `runtime` image, not `aspnet` — this is a worker, no HTTP stack needed.
- `UseAppHost=false` skips generating the platform-specific native launcher; we invoke via `dotnet CopilotWatcher.dll`, which keeps the image smaller and avoids a small wasted file.
- No health check (explicitly chosen — no natural probe, single-container self-host, restart policy covers the loud failure modes).

### 3. compose.yml

**File**: `compose.yml` at repo root (Compose v2 default name — no need for the legacy `docker-compose.yml` name).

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

- `TZ=UTC` is explicit so users see the knob and know the worker's schedule anchors to local midnight in whatever TZ they pick. Commented `Pushover__*` and `Worker__IntervalHours` lines act as inline documentation.
- Named volume (`copilot-watcher-data`) rather than a bind mount keeps the example portable; users can swap to `./data:/data` if they want filesystem visibility.

### 4. .dockerignore

**File**: `.dockerignore` at repo root. Exclude:

- `**/bin/`, `**/obj/`
- `.git/`, `.vs/`, `.idea/`
- `*.user`, `*.suo`
- `docs/`, `README.md` (not needed in build context — keeps it small)
- The plan / spec directories if any leak in

Smaller context = faster builds and avoids accidentally baking local dev artifacts into the image.

### 5. README update

Add a "Run with Docker" section near the existing "Run" section. Cover:

- `docker compose up -d --build` to start.
- How to set Pushover creds via the `environment:` block or `.env` file alongside compose.
- That snapshot + logs live in the `copilot-watcher-data` volume and survive restarts.
- The `TZ` env var if they want schedule anchoring in something other than UTC.

Keep the host-based "Run" instructions intact — Docker is an additional path, not a replacement.

## Critical files

To modify:

- `src/CopilotWatcher/Program.cs` — register `DataOptions`, use resolved path for Serilog file sink.
- `src/CopilotWatcher/Services/CopilotModelChecker.cs` — replace cache-dir/file consts with values from `IOptions<DataOptions>`.
- `README.md` — add "Run with Docker" section.
- `CLAUDE.md` — note the new `Data:Directory` config key and the Docker-related files (under "Project conventions and gotchas" or a small new subsection — keep terse).

To create:

- `src/CopilotWatcher/DataOptions.cs` — options class + `ResolveDirectory` static helper.
- `Dockerfile` — multi-stage build.
- `compose.yml` — compose service definition.
- `.dockerignore` — build-context filter.

## Verification

End-to-end checks before declaring done:

1. **Host build still works**: `dotnet build CopilotWatcher.slnx` succeeds.
2. **Host run still uses `~/.copilot-watcher`**: `dotnet run --project src/CopilotWatcher -- --run-once` writes/updates `~/.copilot-watcher/models.json` and logs as before. (Confirm via `ls -la ~/.copilot-watcher/`.)
3. **Docker build works**: `docker build -t copilot-watcher:test .` from repo root completes.
4. **Compose run works**: `docker compose up -d --build` starts the container; `docker compose logs -f copilot-watcher` shows the startup banner and the "next boundary" wait.
5. **Volume persistence**: After the first scheduled tick (or via a temporary `command: ["dotnet", "CopilotWatcher.dll", "--run-once"]` override), `docker compose exec copilot-watcher ls /data` shows `models.json` and `logs/`. `docker compose down && docker compose up -d` keeps the snapshot — confirmed by the next run logging "unchanged" instead of "initial snapshot captured".
6. **Non-root user**: `docker compose exec copilot-watcher whoami` returns `app` (or whatever name we pick), not `root`. `ls -la /data` shows the directory is owned by that user.
7. **Pushover env passthrough**: setting `Pushover__Token` / `Pushover__User` in the compose `environment:` block reaches the app — confirmed by triggering a diff (e.g. deleting `models.json` from the volume) and seeing a push.
