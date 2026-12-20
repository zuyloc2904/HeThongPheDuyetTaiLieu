FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/DocumentService/ ./DocumentService/
RUN dotnet restore DocumentService/DocumentService.Api/DocumentService.Api.csproj
RUN dotnet publish DocumentService/DocumentService.Api/DocumentService.Api.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "DocumentService.Api.dll"]