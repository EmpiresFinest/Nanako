# syntax=docker/dockerfile:1

# ----------------------------------------------------------------------------
# Nanako — Blazor Server web UI for tagging Hydrus images (SauceNAO/IQDB + a
# local ONNX AI failover). Linux/amd64 image for Unraid.
# ----------------------------------------------------------------------------

# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Restore first (cached unless a .csproj changes). The Web project references
# Core, so restoring Web pulls both.
COPY src/Hatate.Core/Hatate.Core.csproj src/Hatate.Core/
COPY src/Hatate.Web/Hatate.Web.csproj src/Hatate.Web/
RUN dotnet restore src/Hatate.Web/Hatate.Web.csproj

# Build + publish.
COPY src/ src/
# The in-app Help embeds docs/*.md at build time (see Hatate.Web.csproj).
COPY docs/ docs/
RUN dotnet publish src/Hatate.Web/Hatate.Web.csproj \
    -c Release -o /app/publish /p:UseAppHost=false

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

# ONNX Runtime's native library links OpenMP (libgomp), which is not in the base
# ASP.NET image. Without it the local AI tagger fails to load a model.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgomp1 \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish ./

# Persisted state — map these as volumes on Unraid. The app creates them on start
# and reads/writes settings.json, whitelist/ignoreds, thumbnails, and AI models.
ENV HATATE_CONFIG_DIR=/config \
    HATATE_DATA_DIR=/data \
    HATATE_MODELS_DIR=/models \
    ASPNETCORE_URLS=http://+:8080

VOLUME ["/config", "/data", "/models"]
EXPOSE 8080

ENTRYPOINT ["dotnet", "Hatate.Web.dll"]
