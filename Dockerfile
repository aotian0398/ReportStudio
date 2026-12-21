# Build the Vue frontend and publish the self-contained ASP.NET Core host.
# Runtime image:
#   docker build -t reportstudio:local .
#   docker run -d --name reportstudio -p 5188:5188 -v reportstudio-data:/data reportstudio:local
# Then open http://localhost:5188
#
# The base runtime image includes DOCX / HTML / PPTX support and both Chinese and
# English UI. PDF output additionally needs Microsoft Word or LibreOffice, and
# dashboard PDF/PNG export needs Chromium/Edge/Chrome; install those in a derived
# image (or configure Pdf__LibreOfficePath / Pdf__ChromiumPath) if required.

FROM node:22-bookworm-slim AS frontend
WORKDIR /src/frontend
RUN corepack enable
COPY frontend/package.json frontend/yarn.lock ./
RUN yarn install --frozen-lockfile
COPY frontend/ ./
RUN mkdir -p /src/src/ReportStudio.Web/wwwroot \
    && yarn build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY Directory.Build.props ReportStudio.slnx ./
COPY src/ReportStudio.Core/ReportStudio.Core.csproj src/ReportStudio.Core/
COPY src/ReportStudio.Web/ReportStudio.Web.csproj src/ReportStudio.Web/
RUN dotnet restore src/ReportStudio.Web/ReportStudio.Web.csproj
COPY src/ src/
RUN rm -rf src/ReportStudio.Web/wwwroot
COPY --from=frontend /src/src/ReportStudio.Web/wwwroot src/ReportStudio.Web/wwwroot
RUN dotnet publish src/ReportStudio.Web/ReportStudio.Web.csproj \
    -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_ENVIRONMENT=Production \
    DataDir=/data \
    DOTNET_RUNNING_IN_CONTAINER=true
COPY --from=build /app/publish ./
# SampleSeeder resolves samples relative to DataDir's parent (Root); with
# DataDir=/data that is /samples.
COPY samples/ /samples/
VOLUME ["/data"]
EXPOSE 5188
ENTRYPOINT ["dotnet", "ReportStudio.Web.dll", "--urls", "http://0.0.0.0:5188"]
