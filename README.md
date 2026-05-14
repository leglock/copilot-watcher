# CopilotWatcher

.NET 10 worker that runs a `CheckCopilotModels` routine on wall-clock boundaries anchored to local midnight (default: every hour at `:00`).

<div align="center">

![House painter sitting next to a fan, waiting for paint to dry](https://media.giphy.com/media/SCbw92UKOMh2oynnht/giphy.gif)

*Live footage of `CheckCopilotModels` between adds and removes.*

</div>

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
