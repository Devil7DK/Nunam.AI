# See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

# This stage is used when running from VS in fast mode (Default for Debug configuration)
FROM mcr.microsoft.com/dotnet/runtime:10.0@sha256:64a538092439382d055c87c0f49092efb8bca883c736c54ae523da7fd8e02d18 AS base
USER $APP_UID
WORKDIR /app


# This stage is used to build the service project
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:bef136a371963aaa46ec97882845ef6f54dec15728bb4b128b1c2a400ffbc9b4 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["Nunam.AIWorker/Nunam.AIWorker.csproj", "Nunam.AIWorker/"]
RUN dotnet restore "./Nunam.AIWorker/Nunam.AIWorker.csproj"
COPY . .
WORKDIR "/src/Nunam.AIWorker"
RUN dotnet build "./Nunam.AIWorker.csproj" -c $BUILD_CONFIGURATION -o /app/build

# This stage is used to publish the service project to be copied to the final stage
FROM build AS publish
ARG BUILD_CONFIGURATION=Release
# The release's version, which the metrics report; builds between releases stay 0.0.0.
ARG VERSION=0.0.0
RUN dotnet publish "./Nunam.AIWorker.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false /p:Version=$VERSION

# This stage is used in production or when running from VS in regular mode (Default when not using the Debug configuration)
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
# The local safety classifier; LocalSafetyClassifier pins the same file and hash. --chmod applies to
# the models folder ADD creates as well, so it needs the execute bit for the worker's user to enter it.
ADD --chmod=755 --checksum=sha256:432763a6899ebc418c55f784b98f90565e5fc694c778d2ffcb0294b12f6a7404 \
    https://huggingface.co/AdamCodd/vit-base-nsfw-detector/resolve/8587de998f441aac03fdd57a85d2e4cb808c7d64/onnx/model_quantized.onnx \
    /app/models/vit-base-nsfw-detector-q8.onnx
# SigLIP's vision model, for image search; ImageModel pins the same files and hashes.
ADD --chmod=755 --checksum=sha256:ef14a954f3d57e1806666432bd9785004c1dc27100aa260eee0cb0f10a5de058 \
    https://huggingface.co/Xenova/siglip-base-patch16-224/resolve/4649052661e53c7000355844105f8a1792088239/onnx/vision_model_quantized.onnx \
    /app/models/siglip-vision-q8.onnx
ENTRYPOINT ["dotnet", "Nunam.AIWorker.dll"]