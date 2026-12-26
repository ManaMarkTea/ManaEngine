# Development containers

ManaEngine uses named Dev Container profiles so each environment can carry only the toolchain it needs. There is intentionally no root/default `.devcontainer/devcontainer.json`: select a profile explicitly when opening the repository.

## `web`: browser editor and game

In VS Code, run **Dev Containers: Reopen in Container** (or **Open Folder in Container**) and choose `.devcontainer/web/devcontainer.json`. Every clone and linked worktree opens at the stable `/workspaces/ManaEngine` path, regardless of its generated host checkout name. The profile works as a Linux container on amd64 and arm64 hosts, including Apple Silicon Docker Desktop.

It contains only the browser toolchain:

- .NET 11 SDK with the `wasm-tools` workload baked into a reusable image layer
- Python 3.12
- Node.js LTS
- PowerShell
- Debian Chromium plus Mesa Vulkan for headless WebGPU automation

The maintained `create-remote-user` Feature owns the configured `vscode` user contract. Deterministic tools and operating-system packages are installed while building the image; `postCreate` only restores the current checkout. The NuGet cache lives outside the user home at `/var/cache/manaengine/nuget`, avoiding Docker-created root-owned parent directories.

Desktop windowing/Vulkan setup, mobile SDKs, and VR dependencies are deliberately excluded. Use a future named profile for those workloads rather than expanding `web`.

The profile requires at least 4 CPUs, 8 GB RAM, and 32 GB free storage. A Release AOT publish is memory- and CPU-intensive; 12 GB or more RAM is recommended. Named Docker volumes preserve NuGet packages and the repository's generated `Artifacts` tree across container rebuilds. `Artifacts` is generated and gitignored, so mounting it does not hide source-controlled content.

Linked worktrees need one additional mount because their `.git` file points outside the checkout. The host-side initializer runs in a short-lived Alpine container, derives the main Git metadata path, and generates the gitignored `docker-compose.worktree.yml` override. That metadata is mounted at the identical absolute path inside the development container, so Git works without rewriting `.git`. Normal clones receive a no-op override. The generated Compose project name includes the checkout name, keeping simultaneous worktree containers isolated.

## Browser workflow

Run **Web: Launch editor in host Chrome** from Run and Debug. Its background container task uses the WebAssembly SDK's `dotnet run` host on port 8123, with the debug proxy and managed PDBs. Mana's native WebGPU callbacks require AOT even in development, so Debug uses the SDK's `RunAOTCompilationAfterBuild` path; later runs reuse the incremental output. The matching post-debug task stops the development host; there is no detached server or host project process. The VS Code JavaScript Debugger Companion launches Chrome on the local UI side with JavaScript source debugging. Use **Web: Attach managed debugger** to connect C# debugging through `/_framework/debug`. Linux Chrome receives the Vulkan and ANGLE Vulkan flags; Windows and macOS keep their native D3D12 and Metal paths.

Only the browser runs on the host. Builds, the server, and repository commands stay inside the container. Port 8123 requires the same local port so the launch URL is stable; stop another process using it before reopening the container.

Release packaging remains explicit: run **Package: Publish ManaEditor.Web (Release)**, then **Serve: ManaEditor.Web package** when the static package itself needs inspection. These tasks use `dotnet publish` and `serve.py`; the normal development launch does not.

For unattended validation, run **Validate: ManaEditor.Web (headless WebGPU)**. It reuses `Tools/WebAssets/webdrive.mjs` and container Chromium, requires a spawned level, a presented frame, and a WebGPU adapter, then writes its log and screenshot under `Artifacts/Automation/WebDevcontainer/`. Mesa's software Vulkan adapter keeps this path independent of host display/GPU passthrough, so it also works under Docker Desktop. The driver disables Chromium's process sandbox only inside this already-isolated container because Docker does not grant the namespace operations Chromium's Debian sandbox requires.
