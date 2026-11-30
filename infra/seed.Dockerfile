FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build
WORKDIR /source
COPY global.json Directory.Build.props ./
COPY src ./src
RUN dotnet restore src/Hayyiz.Seed/Hayyiz.Seed.csproj --locked-mode
RUN dotnet publish src/Hayyiz.Seed/Hayyiz.Seed.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0
WORKDIR /app
COPY --from=build /out .
ENTRYPOINT ["dotnet", "Hayyiz.Seed.dll"]
