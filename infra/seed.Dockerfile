FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build
WORKDIR /source
COPY global.json Directory.Build.props ./
COPY src ./src
RUN dotnet restore src/ACUD.Seed/ACUD.Seed.csproj --locked-mode
RUN dotnet publish src/ACUD.Seed/ACUD.Seed.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1
WORKDIR /app
COPY --from=build /out .
ENTRYPOINT ["dotnet", "ACUD.Seed.dll"]
