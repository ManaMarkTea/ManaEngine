#!/usr/bin/env bash
set -euo pipefail

active_pid_file=""
server_pid=""

development_pid_file="Artifacts/Scratch/manaeditor-web-development.pid"
package_pid_file="Artifacts/Scratch/manaeditor-web-package.pid"

stop_process() {
    local pid_file=$1
    if [[ ! -f "$pid_file" ]]; then
        return 0
    fi

    local pid
    pid=$(cat "$pid_file")
    if [[ "$pid" =~ ^[0-9]+$ ]] && kill -0 "$pid" 2>/dev/null; then
        kill "$pid"
        for _ in {1..50}; do
            if ! kill -0 "$pid" 2>/dev/null; then
                break
            fi
            sleep 0.1
        done
    fi
    rm -f "$pid_file"
}

cleanup() {
    if [[ -n "$server_pid" ]] && kill -0 "$server_pid" 2>/dev/null; then
        kill "$server_pid"
        wait "$server_pid" 2>/dev/null || true
    fi
    if [[ -n "$active_pid_file" ]]; then
        rm -f "$active_pid_file"
    fi
}

track_process() {
    active_pid_file=$1
    server_pid=$2
    mkdir -p "$(dirname "$active_pid_file")"
    printf '%s\n' "$server_pid" > "$active_pid_file"
    trap cleanup EXIT INT TERM
}

wait_for_url() {
    local url=$1
    for _ in {1..9000}; do
        if curl --fail --silent --output /dev/null "$url"; then
            return 0
        fi
        if ! kill -0 "$server_pid" 2>/dev/null; then
            wait "$server_pid"
        fi
        sleep 0.1
    done
    echo "Server did not become ready at $url." >&2
    return 1
}

publish() {
    echo "Publishing ManaEditor.Web package..."
    dotnet publish ManaEditor.Web/ManaEditor.Web.csproj -c Release -m:1 --nologo
}

case "${1:-}" in
    develop)
        stop_process "$development_pid_file"
        echo "Starting ManaEditor.Web development server..."
        ASPNETCORE_URLS=http://0.0.0.0:8123 \
            dotnet run --project ManaEditor.Web/ManaEditor.Web.csproj --no-launch-profile &
        track_process "$development_pid_file" "$!"
        wait_for_url http://127.0.0.1:8123/
        wait "$server_pid"
        ;;
    stop-development)
        stop_process "$development_pid_file"
        ;;
    serve-package)
        stop_process "$package_pid_file"
        python3 -u ManaEditor.Web/serve.py 8123 &
        track_process "$package_pid_file" "$!"
        wait_for_url http://127.0.0.1:8123/
        wait "$server_pid"
        ;;
    stop-package)
        stop_process "$package_pid_file"
        ;;
    validate)
        publish
        stop_process "$package_pid_file"
        python3 -u ManaEditor.Web/serve.py 8123 &
        track_process "$package_pid_file" "$!"
        wait_for_url http://127.0.0.1:8123/
        node Tools/WebAssets/webdrive.mjs \
            Artifacts/Automation/WebDevcontainer \
            '[{"go":"http://127.0.0.1:8123/mana-icon.png"},{"wait":500},{"eval":"navigator.gpu.requestAdapter().then(a => { if (!a) throw new Error(\"No WebGPU adapter\"); return { adapter: a.info?.description || a.info?.device || \"available\" }; })"},{"go":"http://127.0.0.1:8123/?level=Content%2FLevels%2FSample%20Course.manalevel"},{"waitFor":"[BrowserPlay] Spawned","timeout":120000},{"waitFor":"First frame presented to the window","timeout":120000},{"shot":"sample-course"}]'
        ;;
    *)
        echo "Usage: $0 develop|stop-development|serve-package|stop-package|validate" >&2
        exit 2
        ;;
esac
