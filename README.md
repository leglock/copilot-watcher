# CopilotWatcher

.NET 10 worker that runs a `CheckCopilotModels` routine on wall-clock 15-minute boundaries (`:00`, `:15`, `:30`, `:45`).

## Requirements

- .NET 10 SDK

## Run

Scheduled mode (long-running, first run at the next 15-minute boundary):

```bash
dotnet run --project src/CopilotWatcher
```

One-shot mode (run the routine once and exit):

```bash
dotnet run --project src/CopilotWatcher -- --run-once
```

## Build

```bash
dotnet build CopilotWatcher.slnx
```
