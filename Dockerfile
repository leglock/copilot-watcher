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
# The .NET runtime base image ships an 'app' user (uid 1654); use it directly.
RUN mkdir -p /data \
 && chown -R app:app /data

COPY --from=build /app ./

ENV Data__Directory=/data \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_NOLOGO=true

VOLUME ["/data"]
USER app

ENTRYPOINT ["dotnet", "CopilotWatcher.dll"]
