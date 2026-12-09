FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/SpaceWeather.Api -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    ConnectionStrings__SpaceWeather="Data Source=/data/spaceweather.db"
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "SpaceWeather.Api.dll"]
