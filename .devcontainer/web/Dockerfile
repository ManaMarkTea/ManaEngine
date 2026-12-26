FROM mcr.microsoft.com/dotnet/sdk:11.0 AS dotnet-sdk

# Browser AOT is an image capability. This layer is reused until the SDK or
# workload changes, rather than reinstalling wasm-tools for every checkout.
RUN dotnet workload install wasm-tools --skip-manifest-update

FROM mcr.microsoft.com/devcontainers/base:trixie

COPY --from=dotnet-sdk /usr/share/dotnet /usr/share/dotnet
ENV DOTNET_ROOT=/usr/share/dotnet \
    DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK=1

# Debian Chromium is multi-architecture and avoids Ubuntu's snap package. The
# empty cache mountpoints seed new Docker volumes with the existing vscode
# user's ownership, so lifecycle scripts never repair home-directory ownership.
RUN ln -s /usr/share/dotnet/dotnet /usr/local/bin/dotnet \
    && apt-get update \
    && apt-get install -y --no-install-recommends \
        chromium \
        libatomic1 \
        libvulkan1 \
        mesa-vulkan-drivers \
    && install -d -o vscode -g vscode \
        /var/cache/manaengine/nuget \
        /workspaces/ManaEngine/Artifacts \
    && rm -rf /var/lib/apt/lists/*
