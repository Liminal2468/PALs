#!/usr/bin/env bash
set -Eeuo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
publish_dir="$script_dir/publish"
project_root="/opt/pals/mentos"
release_root="$project_root/releases"
current_link="$project_root/current"
config_file="$project_root/config.yaml"
environment_dir="/etc/pals"
environment_file="$environment_dir/mentos.env"
unit_file="/etc/systemd/system/pals.service"
state_root="/var/lib/pals"
config_tmp=""
environment_tmp=""

cleanup() {
    [[ -z "$config_tmp" ]] || rm -f -- "$config_tmp"
    [[ -z "$environment_tmp" ]] || rm -f -- "$environment_tmp"
}
trap cleanup EXIT

usage() {
    cat <<EOF
Usage: sudo $0

Install the published Mentos HOST from:
  $publish_dir

Before running:
  dotnet publish "$script_dir/Mentos.Host.csproj" -c Release -o "$publish_dir"

The installer prompts for DBSERV_URL and HOST_SHARED_KEY only when those
shared settings have not already been configured.
EOF
}

if [[ "${1:-}" == "--help" || "${1:-}" == "-h" ]]; then
    usage
    exit 0
fi
if [[ "$#" -ne 0 ]]; then
    usage >&2
    exit 2
fi
if [[ "$EUID" -ne 0 ]]; then
    printf 'Run this installer with sudo.\n' >&2
    exit 1
fi
if [[ ! -f "$publish_dir/Mentos.Host.dll" ]]; then
    printf 'Missing published app: %s\nRun dotnet publish first.\n' "$publish_dir/Mentos.Host.dll" >&2
    exit 1
fi
for command_name in dotnet systemctl curl; do
    if ! command -v "$command_name" >/dev/null 2>&1; then
        printf 'Required command is missing: %s\n' "$command_name" >&2
        exit 1
    fi
done
if [[ ! -x /usr/bin/dotnet ]]; then
    printf 'The service expects the .NET host at /usr/bin/dotnet.\n' >&2
    exit 1
fi
if ! dotnet --list-runtimes | awk '$1 == "Microsoft.AspNetCore.App" && $2 ~ /^10\./ { found = 1 } END { exit !found }'; then
    printf 'The ASP.NET Core 10 runtime is required to run Mentos.\n' >&2
    exit 1
fi

if [[ -e "$unit_file" ]] && ! cmp -s "$script_dir/pals.service" "$unit_file"; then
    printf 'Existing unit differs from %s; review and update %s manually.\n' "$script_dir/pals.service" "$unit_file" >&2
    exit 1
fi
if [[ -L "$config_file" || -L "$environment_file" ]]; then
    printf 'Refusing to install through a symlinked config or environment file.\n' >&2
    exit 1
fi
if [[ -e "$current_link" && ! -L "$current_link" ]]; then
    printf 'Current release path must be a symlink: %s\n' "$current_link" >&2
    exit 1
fi
if [[ -L "$current_link" && ! -d "$current_link" ]]; then
    printf 'Current release symlink is broken: %s\n' "$current_link" >&2
    exit 1
fi

if ! getent group pals >/dev/null 2>&1; then
    groupadd --system pals
fi
if ! id pals >/dev/null 2>&1; then
    nologin="$(command -v nologin || true)"
    if [[ -z "$nologin" ]]; then
        printf 'Could not locate nologin for the service account.\n' >&2
        exit 1
    fi
    useradd --system --gid pals --home-dir "$state_root" --no-create-home --shell "$nologin" pals
fi

install -d -o root -g pals -m 0750 "$project_root" "$release_root"
install -d -o root -g root -m 0750 "$environment_dir"
install -d -o pals -g pals -m 0750 "$state_root"

if [[ ! -e "$config_file" ]]; then
    read -r -p 'Private DBSERV base URL (for example https://palsys.example.ts.net): ' dbserv_url
    if [[ ! "$dbserv_url" =~ ^https?://[A-Za-z0-9.-]+(:[0-9]{1,5})?/?$ ]]; then
        printf 'Enter an HTTP(S) origin with no path, query, or credentials.\n' >&2
        exit 1
    fi
    dbserv_url="${dbserv_url%/}"
    config_tmp="$(mktemp "$project_root/.config.yaml.XXXXXX")"
    printf 'DBSERV_URL: "%s"\n' "$dbserv_url" > "$config_tmp"
    install -o root -g pals -m 0640 "$config_tmp" "$config_file"
    rm -f -- "$config_tmp"
    config_tmp=""
elif ! grep -Eq '^[[:space:]]*DBSERV_URL[[:space:]]*:' "$config_file"; then
    printf 'Existing config has no DBSERV_URL setting: %s\n' "$config_file" >&2
    exit 1
fi
chown root:pals "$config_file"
chmod 0640 "$config_file"

if [[ ! -e "$environment_file" ]]; then
    install -o root -g root -m 0600 /dev/null "$environment_file"
fi
if ! grep -Eq '^HOST_SHARED_KEY=.+$' "$environment_file"; then
    read -r -s -p 'HOST_SHARED_KEY matching DBSERV: ' shared_key
    printf '\n'
    if [[ ! "$shared_key" =~ ^[A-Za-z0-9._~+/=-]{32,512}$ ]]; then
        printf 'HOST_SHARED_KEY must be 32-512 characters using letters, digits, or . _ ~ + / = -.\n' >&2
        exit 1
    fi
    read -r -s -p 'Confirm HOST_SHARED_KEY: ' shared_key_confirmation
    printf '\n'
    if [[ "$shared_key" != "$shared_key_confirmation" ]]; then
        printf 'HOST_SHARED_KEY values did not match.\n' >&2
        exit 1
    fi
    unset shared_key_confirmation
    environment_tmp="$(mktemp "$environment_dir/.mentos.env.XXXXXX")"
    cat -- "$environment_file" > "$environment_tmp"
    printf '\nHOST_SHARED_KEY=%s\n' "$shared_key" >> "$environment_tmp"
    unset shared_key
    install -o root -g root -m 0600 "$environment_tmp" "$environment_file"
    rm -f -- "$environment_tmp"
    environment_tmp=""
fi
chown root:root "$environment_file"
chmod 0600 "$environment_file"

release_id="$(date -u +%Y%m%dT%H%M%SZ)"
release_dir="$release_root/$release_id"
if [[ -e "$release_dir" ]]; then
    printf 'Release already exists: %s\n' "$release_dir" >&2
    exit 1
fi
install -d -o root -g pals -m 0750 "$release_dir"
cp -a -- "$publish_dir/." "$release_dir/"
chown -R root:pals "$release_dir"
chmod -R u=rwX,g=rX,o= "$release_dir"

old_release=""
if [[ -L "$current_link" ]]; then
    old_release="$(readlink -f "$current_link")"
fi
next_link="$project_root/.current.$release_id"
ln -s "$release_dir" "$next_link"
mv -Tf -- "$next_link" "$current_link"

if [[ ! -e "$unit_file" ]]; then
    install -o root -g root -m 0644 "$script_dir/pals.service" "$unit_file"
fi
systemctl daemon-reload
systemctl enable pals.service
if ! systemctl restart pals.service; then
    printf 'Mentos service failed to restart; checking service status.\n' >&2
    systemctl show pals.service -p ActiveState -p SubState >&2
    if [[ -n "$old_release" ]]; then
        rollback_link="$project_root/.current.rollback.$release_id"
        ln -s "$old_release" "$rollback_link"
        mv -Tf -- "$rollback_link" "$current_link"
        if ! systemctl restart pals.service; then
            printf 'Rollback restart failed; inspect pals.service immediately.\n' >&2
        fi
    fi
    exit 1
fi

ready=0
for attempt in $(seq 1 30); do
    if curl --silent --fail --max-time 2 \
        --header 'X-Forwarded-Proto: https' \
        http://127.0.0.1:8000/api/v1/health >/dev/null; then
        ready=1
        break
    fi
    sleep 1
done
if [[ "$ready" -ne 1 ]]; then
    printf 'Mentos did not become healthy. Check: journalctl -u pals.service\n' >&2
    systemctl show pals.service -p ActiveState -p SubState >&2
    if [[ -n "$old_release" ]]; then
        rollback_link="$project_root/.current.rollback.$release_id"
        ln -s "$old_release" "$rollback_link"
        mv -Tf -- "$rollback_link" "$current_link"
        if ! systemctl restart pals.service; then
            printf 'Rollback restart failed; inspect pals.service immediately.\n' >&2
        fi
    fi
    exit 1
fi

printf 'Mentos installed and healthy.\n'
printf 'Release: %s\n' "$release_dir"
printf 'Shared config: %s\n' "$config_file"
printf 'Protected environment: %s\n' "$environment_file"
