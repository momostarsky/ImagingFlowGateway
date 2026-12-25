# syntax=docker/dockerfile:1

ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG DOTNET_ASPNET_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
ARG VERSION=1.0.0
ARG GIT_SHA=unknown

FROM ${DOTNET_SDK_IMAGE} AS build
ARG VERSION
ARG GIT_SHA
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ImagingFlow.Gateway.ApiHost/ImagingFlow.Gateway.ApiHost.csproj src/ImagingFlow.Gateway.ApiHost/
COPY src/ImagingFlow.Gateway.WorkerHost/ImagingFlow.Gateway.WorkerHost.csproj src/ImagingFlow.Gateway.WorkerHost/
COPY src/ImagingFlow.Gateway.Modules/Core/ImagingFlow.Gateway.Core.csproj src/ImagingFlow.Gateway.Modules/Core/
COPY src/ImagingFlow.Gateway.Modules/Infrastructure/ImagingFlow.Gateway.Infrastructure.csproj src/ImagingFlow.Gateway.Modules/Infrastructure/
COPY src/ImagingFlow.Gateway.Modules/Api/ImagingFlow.Gateway.Api.csproj src/ImagingFlow.Gateway.Modules/Api/
COPY src/ImagingFlow.Gateway.Modules/Auth/ImagingFlow.Gateway.Auth.csproj src/ImagingFlow.Gateway.Modules/Auth/
COPY src/ImagingFlow.Gateway.Modules/Backup/ImagingFlow.Gateway.Backup.csproj src/ImagingFlow.Gateway.Modules/Backup/
COPY src/ImagingFlow.Gateway.Modules/Delivery/ImagingFlow.Gateway.Delivery.csproj src/ImagingFlow.Gateway.Modules/Delivery/
COPY src/ImagingFlow.Gateway.Modules/Diagnostics/ImagingFlow.Gateway.Diagnostics.csproj src/ImagingFlow.Gateway.Modules/Diagnostics/
COPY src/ImagingFlow.Gateway.Modules/Dicom/ImagingFlow.Gateway.Dicom.csproj src/ImagingFlow.Gateway.Modules/Dicom/
COPY src/ImagingFlow.Gateway.Modules/Ingestion/ImagingFlow.Gateway.Ingestion.csproj src/ImagingFlow.Gateway.Modules/Ingestion/
COPY src/ImagingFlow.Gateway.Modules/Jobs/ImagingFlow.Gateway.Jobs.csproj src/ImagingFlow.Gateway.Modules/Jobs/
COPY src/ImagingFlow.Gateway.Modules/Licensing/ImagingFlow.Gateway.Licensing.csproj src/ImagingFlow.Gateway.Modules/Licensing/
COPY src/ImagingFlow.Gateway.Modules/Lifecycle/ImagingFlow.Gateway.Lifecycle.csproj src/ImagingFlow.Gateway.Modules/Lifecycle/
COPY src/ImagingFlow.Gateway.Modules/Nodes/ImagingFlow.Gateway.Nodes.csproj src/ImagingFlow.Gateway.Modules/Nodes/
COPY src/ImagingFlow.Gateway.Modules/Observability/ImagingFlow.Gateway.Observability.csproj src/ImagingFlow.Gateway.Modules/Observability/
COPY src/ImagingFlow.Gateway.Modules/Persistence/ImagingFlow.Gateway.Persistence.csproj src/ImagingFlow.Gateway.Modules/Persistence/
COPY src/ImagingFlow.Gateway.Modules/Research/ImagingFlow.Gateway.Research.csproj src/ImagingFlow.Gateway.Modules/Research/
COPY src/ImagingFlow.Gateway.Modules/Routing/ImagingFlow.Gateway.Routing.csproj src/ImagingFlow.Gateway.Modules/Routing/
COPY src/ImagingFlow.Gateway.Modules/Security/ImagingFlow.Gateway.Security.csproj src/ImagingFlow.Gateway.Modules/Security/
COPY src/ImagingFlow.Gateway.Modules/Storage/ImagingFlow.Gateway.Storage.csproj src/ImagingFlow.Gateway.Modules/Storage/

RUN dotnet restore src/ImagingFlow.Gateway.ApiHost/ImagingFlow.Gateway.ApiHost.csproj \
    && dotnet restore src/ImagingFlow.Gateway.WorkerHost/ImagingFlow.Gateway.WorkerHost.csproj

COPY src/ src/

RUN dotnet publish src/ImagingFlow.Gateway.ApiHost/ImagingFlow.Gateway.ApiHost.csproj \
        --configuration Release --no-restore --output /app/api /p:UseAppHost=false \
        /p:Deterministic=true /p:ContinuousIntegrationBuild=true /p:DeterministicSourcePaths=true \
        /p:DebugType=None /p:DebugSymbols=false \
        /p:Version="${VERSION}" /p:SourceRevisionId="${GIT_SHA}" \
    && dotnet publish src/ImagingFlow.Gateway.WorkerHost/ImagingFlow.Gateway.WorkerHost.csproj \
        --configuration Release --no-restore --output /app/worker /p:UseAppHost=false \
        /p:Deterministic=true /p:ContinuousIntegrationBuild=true /p:DeterministicSourcePaths=true \
        /p:DebugType=None /p:DebugSymbols=false \
        /p:Version="${VERSION}" /p:SourceRevisionId="${GIT_SHA}"

FROM ${DOTNET_ASPNET_IMAGE} AS api
ARG VERSION
ARG GIT_SHA
LABEL org.opencontainers.image.title="ImagingFlow Gateway API" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${GIT_SHA}" \
      org.opencontainers.image.vendor="ImagingFlow"
ENV IMAGINGFLOW_VERSION="${VERSION}" \
    IMAGINGFLOW_GIT_SHA="${GIT_SHA}"
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends postgresql-client \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /var/lib/imagingflow /var/backups/imagingflow \
    && chown -R "$APP_UID:$APP_UID" /var/lib/imagingflow /var/backups/imagingflow
COPY --from=build /app/api ./
USER $APP_UID
EXPOSE 5080
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s --retries=5 \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/5080 && printf 'GET /health/live HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && grep -q '\"status\":\"ok\"' <&3"]
ENTRYPOINT ["dotnet", "ImagingFlow.Gateway.ApiHost.dll"]

FROM ${DOTNET_ASPNET_IMAGE} AS worker
ARG VERSION
ARG GIT_SHA
LABEL org.opencontainers.image.title="ImagingFlow Gateway Worker" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${GIT_SHA}" \
      org.opencontainers.image.vendor="ImagingFlow"
ENV IMAGINGFLOW_VERSION="${VERSION}" \
    IMAGINGFLOW_GIT_SHA="${GIT_SHA}"
WORKDIR /app
RUN mkdir -p /var/lib/imagingflow && chown -R "$APP_UID:$APP_UID" /var/lib/imagingflow
COPY --from=build /app/worker ./
USER $APP_UID
HEALTHCHECK --interval=10s --timeout=3s --start-period=10s --retries=5 \
    CMD ["pgrep", "-f", "ImagingFlow.Gateway.WorkerHost.dll"]
ENTRYPOINT ["dotnet", "ImagingFlow.Gateway.WorkerHost.dll"]
