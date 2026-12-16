FROM mcr.microsoft.com/dotnet/sdk:11.0.101-alpine3.25 AS build
WORKDIR /src

COPY . /src

RUN dotnet tool restore

RUN dotnet run cake.cs -- --target PublishController --configuration=Release
RUN rm -rf /src/app/publish/wwwroot

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1-alpine3.25 AS runtime
WORKDIR /app
COPY --from=build /src/app/publish ./
COPY --from=build /src/app/publish-app/wwwroot/app/ ./wwwroot/app/

HEALTHCHECK --interval=15s --timeout=10s --start-period=5s --retries=2  \  
   CMD wget -q -O /dev/null http://localhost:5010/_system/health || exit 1

USER $APP_UID
ENTRYPOINT ["dotnet", "Robalo.Controller.Api.dll"]