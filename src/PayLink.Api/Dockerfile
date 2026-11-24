
# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY ["src/PayLink.Api/PayLink.Api.csproj", "src/PayLink.Api/"]

RUN dotnet restore "src/PayLink.Api/PayLink.Api.csproj"

COPY . .

WORKDIR /src/src/PayLink.Api

RUN dotnet publish "PayLink.Api.csproj" -c Release -o /app/publish

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final

WORKDIR /app

COPY --from=build /app/publish .

EXPOSE 8080

ENV ASPNETCORE_URLS=http://+:8080

ENTRYPOINT ["dotnet", "PayLink.Api.dll"]
