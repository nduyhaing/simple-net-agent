FROM mcr.microsoft.com/dotnet/sdk:11.0 AS source
WORKDIR /source
COPY src/SimpleNetAgent/SimpleNetAgent.csproj src/SimpleNetAgent/
RUN dotnet restore src/SimpleNetAgent
COPY src/ src/

# Runs the tests: docker build --target test .
FROM source AS test
COPY tests/SimpleNetAgent.Tests/SimpleNetAgent.Tests.csproj tests/SimpleNetAgent.Tests/
RUN dotnet restore tests/SimpleNetAgent.Tests
COPY tests/ tests/
RUN dotnet test tests/SimpleNetAgent.Tests --no-restore --nologo

FROM source AS build
RUN dotnet publish src/SimpleNetAgent --no-restore -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app ./
RUN mkdir /keys && chown $APP_UID /keys
ENV KeysPath=/keys
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "SimpleNetAgent.dll"]
