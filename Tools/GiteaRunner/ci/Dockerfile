# Image for the engine tests on the Gitea runner (label "sandwired").
# Ubuntu 24.04 with the .NET 8 SDK, as on GitHub, plus what the workflow there installs every time.
FROM mcr.microsoft.com/dotnet/sdk:8.0-noble
# The Verilog export tests simulate the exported designs with Icarus Verilog.
# lavapipe (mesa-vulkan-drivers) is a Vulkan driver that runs on the processor.
RUN apt-get update -q \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y -q --no-install-recommends \
      git iverilog libvulkan1 mesa-vulkan-drivers zip \
 && rm -rf /var/lib/apt/lists/*
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
