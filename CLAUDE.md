# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this project does

A .NET 10 background worker that monitors the [GitHub Copilot model release status YAML](https://github.com/github/docs/blob/main/data/tables/copilot/model-release-status.yml) and logs when models are added or removed. See `README.md` for the user-facing overview.

## Commands

The solution file is `CopilotWatcher.slnx` (.NET 10's XML format), **not** `.sln` — `dotnet` commands need the `.slnx` extension explicitly.

```bash
# Build
dotnet build CopilotWatcher.slnx

# Add a NuGet package (run from inside the project dir)
dotnet add src/CopilotWatcher/CopilotWatcher.csproj package <PackageName>

# Run scheduled (long-running; first tick waits for the next wall-clock boundary)
dotnet run --project src/CopilotWatcher

# Run the routine once and exit (useful for ad-hoc checks and verification)
dotnet run --project src/CopilotWatcher -- --run-once

# Override the interval (must be one of: 1, 2, 3, 4, 6, 8, 12, 24)
dotnet run --project src/CopilotWatcher -- --Worker:IntervalHours=6
Worker__IntervalHours=6 dotnet run --project src/CopilotWatcher
```

There is no test project yet.

## Architecture

A handful of small classes do all the work; the interesting behavior is in how they compose.

**`Program.cs`** — Two execution paths sharing the same DI container:
- If `args` contains `--run-once`, resolves `ICopilotModelChecker` and calls `CheckAsync` once, then exits.
- Otherwise registers `Worker` as a hosted service and runs the host normally.

Both paths register `IHttpClientFactory`, `TimeProvider.System`, `ICopilotModelChecker` (singleton), `IPushoverNotifier` (singleton), `WorkerOptions` (bound from `Worker` section with `ValidateOnStart()`), and `PushoverOptions` (bound from `Pushover` section, no validation — absence is the off-switch).

**`Worker.cs`** — `BackgroundService` that aligns to wall-clock boundaries anchored to local midnight. On each iteration it computes `NextBoundary(now, intervalHours)`, `Task.Delay`s to that absolute instant via the injected `TimeProvider`, then calls `_checker.CheckAsync`. Important properties:
- **Does not fire immediately on startup** — the loop computes the next boundary first and waits. `--run-once` is the way to trigger an on-demand run.
- The boundary math always advances by at least one full interval, so starting exactly on a boundary still waits for the next one.
- `TimeProvider` is injected so the math is testable without real wall-clock waits.

**`Services/CopilotModelChecker.cs`** — The routine. On each call:
1. Fetches the YAML via `IHttpClientFactory.CreateClient(nameof(CopilotModelChecker))`.
2. Parses with a static `YamlDotNet` deserializer (`UnderscoredNamingConvention`).
3. Loads the prior snapshot from `~/.copilot-watcher/models.json` (System.Text.Json, snake_case).
4. Diffs by `Name` (ordinal) via `ComputeDiff`. First run logs a silent capture; subsequent runs emit one `Copilot model added/removed: …` line per change or `Copilot model list unchanged (N models).` when identical, then hand the diff to `IPushoverNotifier`.
5. Writes the new snapshot to `models.json.tmp` and `File.Move`s it over — atomic so a crash mid-write can't corrupt the cache.

Fetch / parse failures are caught (excluding `OperationCanceledException`), logged, and the cache is left untouched so the next tick retries. A corrupt cache file is treated as "no prior snapshot" and overwritten on the next successful run.

**`Services/PushoverNotifier.cs`** — Optional push-notification side-channel. POSTs an aggregated summary ("Added (N): …  Removed (M): …") to `https://api.pushover.net/1/messages.json` when both `Pushover:Token` and `Pushover:User` are set and the tick produced at least one add/remove. No-ops in every other case. Delivery failures are caught, logged as warnings, and never abort the check or stop the cache write.

**Logging pipeline** — `Program.cs` registers **Serilog** as the logging provider for both execution paths. Console output is unconditional; a daily-rolling file sink writes to `~/.copilot-watcher/logs/copilot-watcher-YYYYMMDD.log` with a 31-file retention limit when `FileLogging:Enabled` is `true` (the default). Log-level config lives under the `Serilog` section in `appsettings.json` (e.g. `Serilog:MinimumLevel:Default`) — the `Microsoft.Extensions.Logging` `Logging:LogLevel` keys are **not** honored once Serilog owns the pipeline.

## Project conventions and gotchas

- **`CopilotModel` must have a parameterless constructor.** YamlDotNet's default object factory cannot construct positional records — that's why the model uses `init`-only properties on a record with no positional constructor.
- **Allowed `IntervalHours` values are constrained to divisors of 24** (`{1, 2, 3, 4, 6, 8, 12, 24}`). Other values fail at host startup via `ValidateOnStart()` with a clear error. The set lives in `WorkerOptions.AllowedIntervalHours`.
- **Implicit usings are enabled** (Worker SDK default), so `Microsoft.Extensions.Hosting/Logging/DependencyInjection/Configuration` are in scope without `using` statements. Add explicit usings only for things outside the implicit set (e.g. `Microsoft.Extensions.Options`, `System.Text.Json`, `YamlDotNet.*`, `Serilog`).
- **Cache and log location** default to `~/.copilot-watcher/` (snapshot at `models.json`, logs under `logs/`). The root is configurable via `Data:Directory` (env: `Data__Directory`) — see the "Docker / data directory" bullet below for the full story.
- The upstream YAML URL and cache file/directory names are `const` strings at the top of `CopilotModelChecker`. Change them there.
- **`PushoverOptions` deliberately has no `ValidateOnStart()`** — leaving `Pushover:Token`/`Pushover:User` empty or absent is how you turn the feature off. Don't add validation that would crash startup just because the user hasn't opted in.
- **File logging defaults to on.** Disable with `"FileLogging": { "Enabled": false }` in `appsettings.json` or `FileLogging__Enabled=false` as an env var. When disabled the sink is never registered — no directory is touched and no file is created.
- **Docker / data directory.** The data directory (snapshot JSON + Serilog file sink) is configurable via `Data:Directory` (env: `Data__Directory`). Unset/empty falls back to `~/.copilot-watcher` — i.e. host runs behave exactly as before. The Docker image sets `Data__Directory=/data` and the `compose.yml` mounts a named volume there. Both `Program.cs` and `CopilotModelChecker` resolve the path through `DataOptions.ResolveDirectory(...)` — keep them in sync via that helper.
- **Dockerfile uses the base image's `app` user.** `mcr.microsoft.com/dotnet/runtime:10.0` already ships a non-root `app` user (uid 1654, not 1000), so the Dockerfile reuses it instead of running `useradd`. A vanilla `RUN useradd app` will fail; if you need a different uid, pick a different username.
- **Design docs and plans.** Larger changes get a design doc at `docs/superpowers/specs/YYYY-MM-DD-<topic>-design.md` and an implementation plan at `docs/superpowers/plans/YYYY-MM-DD-<topic>.md`. Read the most recent ones before redesigning something they cover.

## User-level rules that apply here

Two of the user's global rules in `~/.claude/rules/` shaped this project and should be honored on follow-ups:
- New .NET projects must use `net10.0`, explicit `Program.Main` (no top-level statements), and ship with a solution file.
- Folder structure follows the `/src/<Project>/` + solution-at-root layout.
