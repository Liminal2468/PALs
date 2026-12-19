# Deploying DBSERV and Mentos

## Production layout

- `root@dbpals` runs DBSERV from `/opt/server/current`; its versioned releases
  are under `/opt/server/releases/`. The existing systemd unit is
  `pals.service`, and the local health endpoint is
  `http://127.0.0.1:8432/db/health`.
- `root@pals` runs Mentos from `/opt/pals/mentos/current`; its versioned
  releases are under `/opt/pals/mentos/releases/`. Its `pals.service` listens
  on `127.0.0.1:8000`, and the local health endpoint is
  `http://127.0.0.1:8000/api/v1/health`.
- Mentos reaches DBSERV through the private Tailscale HTTPS name configured in
  `/opt/pals/mentos/config.yaml`.

The two hosts have a service named `pals.service`; always run commands on the
intended host. Preserve the existing production service units and shared
configuration. Do not copy `.env`, `config.yaml`, keys, or credentials into
release directories or archives.

## Prepare and validate

From the repository root, review the intended changes and run the server tests:

```bash
git status --short
dotnet test server-tests/MatchingAlgorithms.Tests.csproj
```

Publish to a fresh temporary directory outside the repository. DBSERV is
self-contained for Linux x64; Mentos uses the installed .NET 10 runtime:

```bash
workdir="$(mktemp -d /tmp/pals-deploy.XXXXXX)"
mkdir -p "$workdir/server" "$workdir/mentos"
dotnet publish server/Palsys.Server.csproj -c Release -r linux-x64 \
  --self-contained true -p:PublishSingleFile=false -o "$workdir/server"
dotnet publish mentos/Mentos.Host.csproj -c Release -o "$workdir/mentos"
```

Check that neither publish contains environment/configuration files or private
keys. Archive only the application files. For Mentos, include its installer,
unit template, and publish directory:

```bash
mkdir -p "$workdir/mentos-stage/publish"
cp -a "$workdir/mentos/." "$workdir/mentos-stage/publish/"
cp mentos/install.sh mentos/pals.service "$workdir/mentos-stage/"
tar -C "$workdir/server" -czf "$workdir/server.tar.gz" .
tar -C "$workdir/mentos-stage" -czf "$workdir/mentos-installer.tar.gz" .
```

Choose a unique UTC release ID, transfer the archives to `/tmp` on their
respective hosts, and compare SHA-256 hashes before extracting or installing:

```bash
release_id="$(date -u +%Y%m%dT%H%M%SZ)-app-update"
scp "$workdir/server.tar.gz" \
  "root@dbpals:/tmp/pals-deploy-${release_id}-server.tar.gz"
scp "$workdir/mentos-installer.tar.gz" \
  "root@pals:/tmp/pals-deploy-${release_id}-mentos.tar.gz"
sha256sum "$workdir/server.tar.gz" "$workdir/mentos-installer.tar.gz"
ssh root@dbpals "sha256sum /tmp/pals-deploy-${release_id}-server.tar.gz"
ssh root@pals "sha256sum /tmp/pals-deploy-${release_id}-mentos.tar.gz"
```

Do not continue if a transferred archive is missing, has a different hash, or
fails `tar -tzf`.

## Deploy DBSERV to dbpals

Check that the current release and `pals.service` are healthy, and save the
resolved old release path for rollback:

```bash
ssh root@dbpals \
  'printf "current="; readlink -f /opt/server/current; printf "service="; systemctl is-active pals.service; curl -fsS http://127.0.0.1:8432/db/health'
```

On `dbpals`, extract into a new release, apply the existing ownership/mode,
and atomically switch `current`:

```bash
release_id="THE_RELEASE_ID_USED_ABOVE"
release="/opt/server/releases/$release_id"
old_release="$(readlink -f /opt/server/current)"
mkdir -m 0750 "$release"
tar -xzf "/tmp/pals-deploy-${release_id}-server.tar.gz" -C "$release"
chown -R root:palsys "$release"
chmod -R u=rwX,g=rX,o= "$release"
ln -s "$release" "/opt/server/.current.$release_id"
mv -Tf "/opt/server/.current.$release_id" /opt/server/current
systemctl restart pals.service
```

Wait up to 30 seconds for `/db/health` to report `ready` before treating the
deployment as successful. If restart or readiness fails, restore the saved
release by creating a temporary symlink to `"$old_release"`, moving it over
`/opt/server/current` with `mv -Tf`, restarting `pals.service`, and verifying
health again. Keep the failed release for diagnosis until rollback is verified.

The deployed DBSERV unit is already configured to execute
`/opt/server/current/Palsys.Server`; do not replace it with a checkout's unit
file or run `server/install-service.sh` on this host.

## Deploy Mentos to pals

Mentos' installer validates the existing systemd unit, creates a versioned
release, switches `/opt/pals/mentos/current`, restarts the service, and checks
health. It preserves the existing config and protected environment file. On
`pals`, unpack the verified installer archive into a new private staging
directory and run it as root:

```bash
stage="/tmp/pals-deploy-${release_id}-mentos-stage"
install -d -m 0700 "$stage"
tar -xzf "/tmp/pals-deploy-${release_id}-mentos.tar.gz" -C "$stage"
cd "$stage"
./install.sh
```

Do not overwrite a mismatched service unit or recreate the config/environment
files as part of a routine application deployment. The installer will stop
before activation if the unit differs. It restores the prior release if the
restart or health check fails; inspect `systemctl status pals.service` and
verify the current symlink and health before retrying.

## Post-deployment checks and cleanup

Verify both local health endpoints and the inter-host private connection:

```bash
ssh root@dbpals \
  'systemctl is-active pals.service && curl -fsS http://127.0.0.1:8432/db/health'
ssh root@pals \
  'systemctl is-active pals.service && curl -fsS -H "X-Forwarded-Proto: https" http://127.0.0.1:8000/api/v1/health'
ssh root@pals \
  'curl -fsS https://dbpals.softshell-grue.ts.net/db/health'
curl -fsS https://pals.noteriety.top/api/v1/health
```

For static frontend changes, request the new cache-busted asset URLs and compare
their hashes with the local publish. Do not submit real-user actions as smoke
tests without authorization. Once health, release paths, and assets are
verified, remove only the temporary archives and staging directories created
for this release. Retain the previous versioned releases for rollback.

This deployment procedure changes application files only. If a change requires
a database schema migration, stop and handle it as a separate, reviewed
operation with a protected database backup; do not apply migrations as an
incidental step in an application release.

## Recent deployment examples

On 2026-12-18, deployed per-user chat message hiding, administrator User
archives, read-only peer profiles, and the resource-upload middleware fix.
Schema v22 was tested on an isolated restore and applied to
`palsys_live_20261204T152444Z` after verifying
`/var/backups/palsys/pre-schema-v22-20261218T0929Z.sql.gz` (mode 600,
302,167 bytes, gzip integrity passed). DBSERV release
`/opt/server/releases/20261218T0932Z-chat-archives` and Mentos release
`/opt/pals/mentos/releases/20261218T013959Z` are active. Local, public, and
private inter-host health checks passed. Learner assets match the publish;
protected admin assets match the active Mentos release.

On 2026-12-15, deployed the three-stage maintenance lifecycle. DBSERV release
`/opt/server/releases/20261215T143831Z-maintenance-lifecycle` and Mentos release
`/opt/pals/mentos/releases/20261215T150945Z` are active. The admin now has a
dedicated Maintenance tab, the learner popup reflects pre/maintenance/post
state, and chat-only controls are disabled during the scheduled maintenance
window. Both services, local/public health, private Mentos-to-DBSERV
connectivity, application assembly hashes, and cache-busted frontend assets
passed. No database schema or user data changed.

On 2026-12-15, deployed administrator-scheduled maintenance notices and a
tutor-authored chat message on tutor-initiated learner-request claims. DBSERV
release `/opt/server/releases/20261215T004153Z-maintenance-tutor` and Mentos
release `/opt/pals/mentos/releases/20261215T004529Z` are active. Schema v21
was applied to `palsys_live_20261204T152444Z` after verifying the protected
backup `/var/backups/palsys/pre-schema-v21-20261215T004153Z.sql.gz` (mode
600, 286,671 bytes, gzip integrity passed). Both health endpoints, public
health, private Mentos-to-DBSERV connectivity, application assembly hashes,
public cache-busted assets, and protected admin asset file hashes passed.

On 2026-12-15, session actions were moved from a global modal into the
matching conversation. Deployed DBSERV release
`/opt/server/releases/20261215T001438Z-session-chat` and Mentos release
`/opt/pals/mentos/releases/20261215T001650Z`. Both services, local and public
health checks, the private Mentos-to-DBSERV connection, and cache-busted
frontend asset hashes passed. No database schema or user data changed.

On 2026-12-15, the session-offer lifecycle and notification log were deployed
as DBSERV release
`/opt/server/releases/20261214T234945Z-session-request-v20` and Mentos release
`/opt/pals/mentos/releases/20261214T235228Z`. Schema v20 was first tested on a
disposable restore, then applied to `palsys_live_20261204T152444Z` after
creating and verifying the protected backup
`/var/backups/palsys/pre-schema-v20-20261214T234945Z.sql.gz` (mode 600). Both
services, local and public health checks, private Mentos-to-DBSERV connectivity,
and deployed cache-busted asset hashes passed.

On 2026-12-11, the learning-request reservation and message-composer update
were deployed as DBSERV release
`/opt/server/releases/20261211T092745Z-learning-request-claim` and Mentos
release `/opt/pals/mentos/releases/20261211T100117Z`. Both services and health
checks passed, the private Mentos-to-DBSERV check returned ready, and deployed
application/asset hashes matched the local publishes. No database schema or
user data was changed.
