# See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

# This stage is used when running from VS in fast mode (Default for Debug configuration)
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:12b1135f5f8b3c0a214f2a680ff2033dff4f684f445d6c697d9524ceeb303586 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081


# This stage is used to build the service project
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:bef136a371963aaa46ec97882845ef6f54dec15728bb4b128b1c2a400ffbc9b4 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["Nunam.API/Nunam.API.csproj", "Nunam.API/"]
RUN dotnet restore "./Nunam.API/Nunam.API.csproj"
COPY . .
WORKDIR "/src/Nunam.API"
RUN dotnet build "./Nunam.API.csproj" -c $BUILD_CONFIGURATION -o /app/build

# This stage is used to publish the service project to be copied to the final stage
FROM build AS publish
ARG BUILD_CONFIGURATION=Release
# The release's version, which the metrics report; builds between releases stay 0.0.0.
ARG VERSION=0.0.0
RUN dotnet publish "./Nunam.API.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false /p:Version=$VERSION

# This stage is used in production or when running from VS in regular mode (Default when not using the Debug configuration)
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
# SigLIP's vision and text models, for searching with a picture or with words; ImageModel pins the same files and hashes.
ADD --chmod=755 --checksum=sha256:ef14a954f3d57e1806666432bd9785004c1dc27100aa260eee0cb0f10a5de058 \
    https://huggingface.co/Xenova/siglip-base-patch16-224/resolve/4649052661e53c7000355844105f8a1792088239/onnx/vision_model_quantized.onnx \
    /app/models/siglip-vision-q8.onnx
ADD --chmod=755 --checksum=sha256:ad0329b1f35acc66d8953ff2559ce358da8eb0a7011794cf951523d63a4dbce2 \
    https://huggingface.co/Xenova/siglip-base-patch16-224/resolve/4649052661e53c7000355844105f8a1792088239/onnx/text_model_quantized.onnx \
    /app/models/siglip-text-q8.onnx
ADD --chmod=755 --checksum=sha256:4a17c975210be5ab4c36b47d8dae4eefb866dbfb1e676e394aad85dc30a3ae08 \
    https://huggingface.co/Xenova/siglip-base-patch16-224/resolve/4649052661e53c7000355844105f8a1792088239/tokenizer.json \
    /app/models/siglip-tokenizer.json
ENTRYPOINT ["dotnet", "Nunam.API.dll"]