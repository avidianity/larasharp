FROM mcr.microsoft.com/dotnet/sdk:11.0.101@sha256:2a660309f71c98a08ed4f643fa97af262918c1ceb692121c05b08ad9b5e36e01 AS build
WORKDIR /source
COPY . .
RUN dotnet restore src/Larasharp.Host --locked-mode
ARG VERSION=0.0.0
RUN dotnet publish src/Larasharp.Host --no-restore -c Release -o /out -p:Version="$VERSION"

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1@sha256:5cc5fe85eb117efd296c76547c44d24ff2aea1e90000a881f0a1c15748efda60
WORKDIR /app
COPY --from=build /out/ ./
RUN mkdir -p /app/storage && chown app /app/storage
USER app
ENTRYPOINT ["dotnet", "Larasharp.Host.dll"]
CMD ["serve"]
