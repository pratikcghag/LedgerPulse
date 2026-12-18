FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY LedgerPulse.sln ./
COPY src/LedgerPulse.Core/LedgerPulse.Core.csproj src/LedgerPulse.Core/
COPY src/LedgerPulse.Infrastructure/LedgerPulse.Infrastructure.csproj src/LedgerPulse.Infrastructure/
COPY src/LedgerPulse.Web/LedgerPulse.Web.csproj src/LedgerPulse.Web/
COPY tests/LedgerPulse.Tests/LedgerPulse.Tests.csproj tests/LedgerPulse.Tests/
RUN dotnet restore
COPY . .
RUN dotnet publish src/LedgerPulse.Web/LedgerPulse.Web.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "LedgerPulse.Web.dll"]
