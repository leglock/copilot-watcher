# CopilotWatcher

Monitors the [official list of GitHub Copilot models](https://github.com/github/docs/blob/main/data/tables/copilot/model-release-status.yml) and logs whenever a model is added or removed. Built as a .NET 10 background worker that polls on a fixed wall-clock cadence (default: every hour at `:00`, anchored to local midnight).

<div align="center">

![Wile E. Coyote scanning the horizon with binoculars](https://media.tenor.com/ACBGhLB0v0gAAAAd/looney-tunes-telescope.gif)

*Live footage of `CheckCopilotModels` between adds and removes.*

</div>

## How it works

Every tick, the worker:

1. Fetches the latest `model-release-status.yml` from `github/docs`.
2. Parses it and diffs the model list (by `name`) against the previous snapshot cached at `~/.copilot-watcher/models.json`.
3. Logs one `Copilot model added: …` or `Copilot model removed: …` line per change, or `Copilot model list unchanged (N models).` when nothing differs.
4. Atomically rewrites the cache so the next tick compares against the most recent pull, not the original baseline.

The first run after a fresh install is a silent capture (`Initial Copilot model snapshot captured …`), so the worker doesn't emit 20+ "added" lines on startup. Fetch failures and corrupted caches are logged and recovered from on the next tick — they don't crash the worker.

## Requirements

- .NET 10 SDK

## Run

Scheduled mode (long-running, first run at the next boundary):

```bash
dotnet run --project src/CopilotWatcher
```

One-shot mode (run the routine once and exit):

```bash
dotnet run --project src/CopilotWatcher -- --run-once
```

## Configuration

`appsettings.json` → `Worker:IntervalHours` controls the schedule (default `1`).
Allowed values: `1, 2, 3, 4, 6, 8, 12, 24` (divisors of 24 so each tick lands on
a clean clock-face position, anchored to local midnight). Invalid values fail
fast at startup.

Override at runtime:

```bash
# Environment variable
Worker__IntervalHours=6 dotnet run --project src/CopilotWatcher

# Command-line
dotnet run --project src/CopilotWatcher -- --Worker:IntervalHours=6
```

## Build

```bash
dotnet build CopilotWatcher.slnx
```
