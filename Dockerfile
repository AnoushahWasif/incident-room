# syntax=docker/dockerfile:1
# Base images are pinned by digest, so a re-pushed tag can't change what gets built.

FROM node:22.24.0-bookworm-slim@sha256:c88745c2d38bc82ba20d2bdfdb18423b1d2b8968dbcfc6dbae140044ed14b31e AS page
WORKDIR /repo/web
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS server
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/IncidentRoom.Core/IncidentRoom.Core.csproj src/IncidentRoom.Core/
COPY src/IncidentRoom.Web/IncidentRoom.Web.csproj src/IncidentRoom.Web/
# Before the code, so that changing code doesn't download every package again.
RUN dotnet restore src/IncidentRoom.Web/IncidentRoom.Web.csproj
COPY src/ src/
RUN dotnet publish src/IncidentRoom.Web/IncidentRoom.Web.csproj -c Release --no-restore -o /out

# Chiseled: no shell and no package manager.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled@sha256:b0d2fb5222beaf8dd6501192a8cafbef42a04fcfcc72602ecd4c4e756aacc2fb
WORKDIR /app
COPY --from=server /out ./
COPY --from=page /repo/src/IncidentRoom.Web/wwwroot ./wwwroot
# Plain HTTP, for the proxy in front only.
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "IncidentRoom.Web.dll"]
