# The API image: the N instances behind the load balancer in the local edge simulation (docker compose --profile
# edge), and the same image a container deploy (Heroku) would run. See Docs/borda.md.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, from the project file alone, so the layer stays cached until a package changes.
COPY ticketing-platform.csproj ./
RUN dotnet restore ticketing-platform.csproj

COPY . ./
RUN dotnet publish ticketing-platform.csproj --configuration Release --no-restore --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./

# Non-root user that comes with the image. The local config file with secrets never gets in (.dockerignore): the
# config comes from environment variables, such as Database__Host.
USER $APP_UID

# Heroku gives the port in $PORT; anywhere else the API listens on 8080.
EXPOSE 8080
ENTRYPOINT ["/bin/sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet ticketing-platform.dll"]
