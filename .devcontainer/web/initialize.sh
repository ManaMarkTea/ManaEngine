#!/bin/sh
set -eu

profile_dir=/workspace/.devcontainer/web
output="$profile_dir/docker-compose.worktree.yml"
template="$profile_dir/docker-compose.worktree.yml.in"
host_workspace=$(printf '%s' "$LOCAL_WORKSPACE_FOLDER" | tr '\\' '/')
checkout_name=${host_workspace##*/}
project_suffix=$(printf '%s' "$checkout_name" \
    | tr '[:upper:]' '[:lower:]' \
    | sed 's/[^a-z0-9_-]/-/g; s/^[^a-z0-9]*//; s/[^a-z0-9]*$//' \
    | cut -c1-32)
if [ -z "$project_suffix" ]; then
    project_suffix=checkout
fi
project_name="manaengine-web-$project_suffix"
service='    {}'

if [ -f /workspace/.git ]; then
    gitdir=$(sed -n 's/^gitdir: //p' /workspace/.git | head -n 1 | tr '\\' '/')
    if [ -z "$gitdir" ]; then
        echo "The worktree .git file has no gitdir pointer." >&2
        exit 1
    fi

    case "$gitdir" in
        /* | [A-Za-z]:/*) ;;
        *)
            echo "The worktree gitdir must be absolute: $gitdir" >&2
            exit 1
            ;;
    esac

    case "$gitdir" in
        */.git/worktrees/*) main_gitdir=${gitdir%/worktrees/*} ;;
        *)
            echo "The worktree gitdir is not under a main .git/worktrees directory: $gitdir" >&2
            exit 1
            ;;
    esac

    escaped=$(printf '%s' "$main_gitdir" | sed 's/"/\\"/g')
    service=$(cat <<EOF
    volumes:
      # The worktree's .git file contains this host-absolute path. Mounting the
      # main metadata at the identical path makes that pointer valid unchanged.
      - type: bind
        source: "$escaped"
        target: "$escaped"
        consistency: cached
EOF
)
fi

awk -v project="$project_name" -v service="$service" '
    { gsub(/__PROJECT_NAME__/, project); gsub(/__WORKTREE_SERVICE__/, service); print }
' "$template" > "$output"
