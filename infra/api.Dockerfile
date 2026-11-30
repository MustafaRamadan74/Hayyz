FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build
WORKDIR /source
COPY global.json Directory.Build.props ./
COPY src ./src
RUN dotnet restore src/Hayyiz.Api/Hayyiz.Api.csproj --locked-mode
RUN dotnet publish src/Hayyiz.Api/Hayyiz.Api.csproj -c Release --no-restore -o /out
FROM mcr.microsoft.com/dotnet/aspnet:11.0.0
WORKDIR /app
COPY --from=build /out .
RUN mkdir -p /app/keys && chown $APP_UID /app/keys && chmod 700 /app/keys
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Hayyiz.Api.dll"]
