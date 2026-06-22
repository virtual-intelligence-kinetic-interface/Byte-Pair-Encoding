# Build
FROM mcr.microsoft.com/dotnet/sdk:9.0-alpine AS build
WORKDIR /src
COPY src/Bpe/Bpe.csproj src/Bpe/
RUN dotnet restore src/Bpe
COPY src/ src/
RUN dotnet publish src/Bpe -c Release -o /app --no-restore

# Run
FROM mcr.microsoft.com/dotnet/runtime:9.0-alpine
WORKDIR /app
COPY --from=build /app .
# keep GC conservative: the evaluation container runs with --memory=1g
ENV DOTNET_gcServer=0 \
    DOTNET_GCHeapHardLimitPercent=80
ENTRYPOINT ["dotnet", "/app/Bpe.dll"]
