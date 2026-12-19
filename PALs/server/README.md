# PALs general database API

`server/` is the ASP.NET Core .NET 10 DBSERV host. It preserves the existing
REST route structure while the Node/Express implementation is being replaced.
The project targets the installed .NET CLI version `10.0.400`.

## Route structure

| Prefix | Service |
|---|---|
| `/db` | General database service |
| `/acc` | Account/profile service |
| `/sched` | Scheduling service |
| `/fb` | Feedback service |
| `/adata` | Analytics service |
| `/connect` | Matching and connection service |
| `/chat` | Messaging service |
| `/auth/v1` | Authentication service |

The .NET host now has an ASP.NET Core Identity persistence foundation. Identity
uses `identity_*` tables linked to the existing PALs `users` table through
`identity_users.pal_user_id`; the PALs account and role tables are preserved.
The generated EF migration is under [`Identity/Migrations/`](Identity/Migrations/)
and the reviewed MariaDB script is
[`database/schema/schema_v5_identity.sql`](database/schema/schema_v5_identity.sql).
The frontend feature migration is
[`database/schema/schema_v6_frontend_features.sql`](database/schema/schema_v6_frontend_features.sql).
The TOTP replay-protection script is
[`database/schema/schema_v8_mfa.sql`](database/schema/schema_v8_mfa.sql).
The profile, account-audit, session-audit, and page-metadata migration is
[`database/schema/schema_v9_profile_management.sql`](database/schema/schema_v9_profile_management.sql).
Schema v14 adds school IDs and expiring dummy accounts in
[`database/schema/schema_v14_student_identity_and_dummies.sql`](database/schema/schema_v14_student_identity_and_dummies.sql);
it must be backed up and applied explicitly before using the dummy-account
commands or the compound-surname school-ID features.
These scripts are not applied automatically.

## Run locally

```bash
cp config.example.yaml config.yaml
cp .example.env .env
# Set DB_PASSWORD, HOST_SHARED_KEY, and SHARED_SECRET in .env.
# Set SENDER_EMAIL and other non-secret values in config.yaml.
./run
```

The default listener is `http://127.0.0.1:8432`. Override it with
`BIND_ADDRESS` and `PORT`, or set them in `config.yaml`. Blank or omitted YAML
values are ignored; process environment values take precedence. `DB_PASSWORD`,
`HOST_SHARED_KEY`, and `SHARED_SECRET` are loaded only from `.env` or the
process environment; values for these secrets in YAML are ignored. The
`HOST_SHARED_KEY` value must match the one in `mentos/.env`. Set
`PUBLIC_BASE_URL` to the public HTTPS origin used for password-reset links
(HTTP is accepted only for localhost development).

Student login sends a context-bound, one-time TOTP code through AWS SES. Set
`SHARED_SECRET` to a private random master secret in `.env` and set
`SENDER_EMAIL` to an SES-verified sender identity in `config.yaml`; never
commit either value.
`STEP`, `ATOMIC_ALLOWEDWINDOW`, `CODE_LENGTH`, `MAX_ATTEMPTS`, and
`PENDING_TTL` default to `30`, `1`, `6`, `5`, and `300`. Email verification
codes are fixed at six digits and are bound to their pending login attempt. AWS
credentials must come from the AWS SDK default credential chain (for example,
an attached role or environment/profile credentials), not from the YAML file.
`AWS_REGION` defaults to `ap-southeast-2`.

## Server commands

Run all commands below from the [server/](.) directory unless stated otherwise.

### Build, run, publish, and service

| Command | Purpose |
|---|---|
| `./run` | Run DBSERV with `dotnet run` using `Palsys.Server.csproj`. |
| `dotnet build Palsys.Server.csproj` | Build the server project without publishing. |
| `dotnet run --project Palsys.Server.csproj` | Start DBSERV directly with the .NET CLI. |
| `dotnet test ../server-tests/MatchingAlgorithms.Tests.csproj` | Run the server and Mentos test project from `server/`. |
| `dotnet test authentication/totp-cs/tests/Totp.Tests/Totp.Tests.csproj` | Run the standalone TOTP reference implementation tests. |
| `dotnet build authentication/vf-sender-cs/vf-sender-cs.csproj` | Build the standalone SES verification-sender reference project. |
| `dotnet publish Palsys.Server.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=false -o publish` | Create the Linux x64 self-contained publish used for the service installer. |
| `./run-published` | Start the executable in `server/publish/Palsys.Server`; requires a prior publish. |
| `sudo ./install-service.sh` | Install and enable `palsys.service` for the stable checkout location. |
| `sudo systemctl restart palsys.service` | Restart the installed DBSERV systemd service. |
| `sudo systemctl status palsys.service` | Inspect the installed DBSERV service status and recent journal context. |
| `sudo systemctl stop palsys.service` | Stop the installed DBSERV service. |
| `curl -fsS http://127.0.0.1:8432/db/health` | Check DBSERV health locally. |

The service installer requires a published executable and the `palsys`
system user. It creates `/var/lib/palsys/dataprotection`, links
`/usr/local/libexec/palsys-server` to `run-published`, and installs
`palsys.service`.

### Direct developer and account CLI commands

| Command | Purpose |
|---|---|
| `dotnet run --project Palsys.Server.csproj -- --seed-developer EMAIL developer` | Interactively seed or update a developer account and password. |
| `dotnet run --project Palsys.Server.csproj -- --seed-developer EMAIL admin` | Interactively seed or update an administrator account and password. |
| `dotnet run --project Palsys.Server.csproj -- --cli register-list` | List privileged Identity accounts and whether a password is assigned. |
| `dotnet run --project Palsys.Server.csproj -- --cli userctrl-list` | List non-dummy student accounts. |
| `dotnet run --project Palsys.Server.csproj -- --cli userctrl-read USERID` | Read a student account, retained sessions, learning sessions, and recorded audit activity. |
| `dotnet run --project Palsys.Server.csproj -- --cli assign developer EMAIL` | Permanently assign the developer role to an existing linked account. |
| `dotnet run --project Palsys.Server.csproj -- --cli dummy list` | List dummy accounts and their expiry/status. |
| `dotnet run --project Palsys.Server.csproj -- --cli dummy create -ID 123456 [-n NAME] [-r ROLE]...` | Create a dummy account; repeat `-r` for student, tutor, tutee, or admin roles. |
| `dotnet run --project Palsys.Server.csproj -- --cli dummy remove -ID 123456` | Remove an eligible dummy account and revoke its sessions. |

`--seed-developer` and account-management commands require database access and
must be run by an authorized operator. Interactive password prompts never place
the password in shell history or source files.

### Convenience scripts

| Command | Purpose |
|---|---|
| `./src/register dev EMAIL` | Register a developer Identity account through `--register-dev`. |
| `./src/register list` | Alias for the privileged account list. |
| `./src/assign developer EMAIL` | Assign the developer role through the direct CLI. |
| `./src/userctrl list` | List non-dummy student accounts. |
| `./src/userctrl read USERID` | Read one student's account and activity data. |
| `./src/dummy create -ID 123456 [-n NAME] [-r ROLE]...` | Create a development dummy account. |
| `./src/dummy list` | List dummy accounts. |
| `./src/dummy remove -ID 123456` | Remove a dummy account. |
| `./src/permchk FILE...` | Make each named file executable if it exists. |
| `./src/gen create key [-N LENGTH] [-p|--print]` | Create a private key file under `.keygen/`, or print a generated key after confirmation. |

Dummy creation is disabled when `DUMMY_ACCOUNT: false` or
`DUMMY_ACCOUNT=false` is active in the server configuration. Listing and
removal remain available.

### Restricted email smoke command

Run this only from the repository root, with the two confirmation environment
variables set and permission to send the fixed test email:

```bash
PALS_EMAIL_SEND_CONFIRM=1 \
PALS_PASSWORD_RESET_SMOKE_CONFIRM=1 \
SENDER_EMAIL=noreply@noteriety.top \
AWS_REGION=ap-southeast-2 \
dotnet run --project server-tests/email-smoke/EmailSenderSmoke.csproj -- --send-invalid-password-reset-smoke
```

The smoke recipient is fixed by the harness, and the generated reset key is
intentionally invalid. Ordinary builds and tests do not send email.

The login attempt is held in memory and expires at the earlier of `PENDING_TTL`
or the TOTP code's validity window. A process restart invalidates pending
attempts. SES delivery failures return a service-unavailable response and do
not leave the attempt active. No verification code or AWS credential is logged.
The raw HTML message is loaded from
[`Identity/email/email.html`](Identity/email/email.html); only its
`{{ verification_code }}` placeholder is replaced.

An opt-in SES smoke sender is available under
[`server-tests/email-smoke/`](../server-tests/email-smoke/). It requires both
`PALS_EMAIL_SEND_CONFIRM=1` and an explicit `--send-to` recipient, uses the
AWS SDK default credential chain, and never prints the generated code. Do not
run it against a recipient without permission.

To install the systemd service for the directory containing this checkout,
run `sudo ./install-service.sh` from `server/`. The installer installs the
service through a stable launcher link that points to this directory. The
published executable can therefore be located under any checkout path; the
service does not assume `/opt/palsys`. Persistent Data Protection keys are
stored in `/var/lib/palsys/dataprotection`.

The apmain deployment uses `pals.service` from this directory and runs the
self-contained publish from `/opt/server`. It reads `config.yaml` and `.env`
from that directory, listens on `127.0.0.1:8432`, and keeps Data Protection
keys in `/var/lib/palsys/dataprotection`. The existing Tailscale Serve route
should continue to proxy to `http://127.0.0.1:8432`.

The developer interface remains under [`public/`](public/). It is static
content and is served by the ASP.NET Core host; the old Vite and Node runtime
files have been removed from the active server tree.

The public `GET /api/app/updates` endpoint returns Android update metadata.
Set `APP_UPDATE_VERSION`, `APP_UPDATE_VERSION_CODE`,
`APP_UPDATE_MIN_VERSION_CODE`, `APP_UPDATE_APK_PATH`,
`APP_UPDATE_SHA256`, and `APP_UPDATE_RELEASE_NOTES` in the production
configuration to publish an APK. `APP_UPDATE_APK_PATH` must point to a readable
signed APK; `APP_UPDATE_SHA256` is returned to the app for checksum validation.
The Mentos HOST proxies this endpoint, so Android clients only connect to the
HOST origin.

## Authentication reference projects

The original C# TOTP prototype and SES test sender are preserved under
[`authentication/`](authentication/):

- [`authentication/totp-cs/`](authentication/totp-cs/) contains the standalone
  TOTP implementation and its RFC/parity tests. Run them with
  `dotnet test authentication/totp-cs/tests/Totp.Tests/Totp.Tests.csproj`.
- [`authentication/vf-sender-cs/`](authentication/vf-sender-cs/) contains the
  standalone SES test sender. Build it with
  `dotnet build authentication/vf-sender-cs/vf-sender-cs.csproj`.

These are isolated reference projects, not the live login path. The sender
generates its own test code and uses `RECIPIENT_EMAIL`; the DBSERV login path
uses the integrated TOTP store and sends that exact code through
[`Identity/VerificationEmailSender.cs`](Identity/VerificationEmailSender.cs).
No `.env`, `.aws/credentials`, or build output was copied.

## Identity setup

After applying `schema_v5_identity.sql` to the selected development database,
seed a developer or administrator interactively:

```bash
dotnet run --project Palsys.Server.csproj -- --seed-developer reime@pals.me developer
dotnet run --project Palsys.Server.csproj -- --seed-developer admin@pals.me admin
```

The command prompts for the password and stores only an ASP.NET Identity hash.
It also creates or updates the linked PALs account and role. Do not put the
password in a command line, SQL file, `.env`, or source archive.

For routine developer registration, use the safer local commands from the
server checkout:

```bash
./src/register dev developer@example.edu
./src/register list
./src/assign developer existing-user@example.edu
./src/userctrl list
./src/userctrl read USERID
```

`src/assign developer EMAIL` permanently grants the developer role to an
existing, active, email-confirmed PALs account linked to an Identity account.
It updates both role stores in one database transaction and does not create an
account or change its password. This is a privileged operation.

Dummy accounts can be managed with `./src/dummy`. IDs must be
six digits and are preserved as text; accounts expire 30 days after creation.
The `DUMMY_ACCOUNT` boolean in `config.yaml` controls dummy-account sign-in and
creation, and defaults to `true` when omitted.
IDs `000001` and `000002` are valid dummy IDs. Without `-r`, the account
receives `student` and `admin` roles. Supplying repeatable
`-r` flags selects the specified roles; tutor accounts receive a verified
active subject when one is available. A valid dummy address signs in directly
without email delivery and receives a visible `DUMMY` profile badge; unknown
or expired dummy addresses are rejected. `dummy remove` refuses regular
accounts and accounts that still have linked test records.

The registration prompt reads the password without echo and refuses to replace
an existing Identity account's password. The list output reports only whether
a password hash exists, never the hash itself. `userctrl read` shows retained
login-session timestamps, learning sessions, and available account/session
audit events; logout deletes login-session rows, and the current schema does
not track last-seen time or device/user-agent details. These local commands
require database access through the server configuration.

Learners can request a password-reset link from the password sign-in step.
Links expire after 30 minutes and can be used once; the server stores only a
hash of each reset token. Set `PUBLIC_BASE_URL`, `SENDER_EMAIL`, and AWS SES
credentials before enabling delivery. The reset request always returns the
same confirmation to avoid account enumeration.

New learner profiles require first and last name, section, grade (10, 11, 12,
or College), and at least one learning interest. Middle initial and About are
optional. Completing onboarding assigns both tutor and tutee roles, which are
not editable through profile settings.

Admins and developers can manage student profiles in the developer dashboard.
The profile dialog shows activity and recent requests, saves tutor-only,
tutee-only, or hybrid roles, and sends plain-text SES email only to the saved
account address. Composed messages are sent from
`noreply@noteriety.top`; the email body is HTML-escaped in the shared
[`email.html`](Identity/email/email.html)-style template.

The Delete user flow requires a fresh, replay-protected TOTP code and a second
confirmation after a server-enforced ten-second delay. It disables access
immediately and revokes active HOST sessions. Admins/developers may re-enable
the account for 30 days. After that, a six-hour retention worker removes
credentials and direct profile identifiers, anonymizes the account, and
preserves shared chat, learning-session, and audit history. Private profile
preferences are removed and free-text learning requests are cleared. Activity
tracking is recorded at most once per minute when a valid session is used;
older accounts have no retroactive activity timestamp.

Apply
[`schema_v17_user_management_retention.sql`](database/schema/schema_v17_user_management_retention.sql)
with a migration administrator before deploying the new account-management
endpoints. Tutor/tutee-only identities do not receive the developer directory
navigation or API data.

The four validator accounts' temporary developer grants are restored by
[`schema_v18_validator_developer_access.sql`](database/schema/schema_v18_validator_developer_access.sql).
Those grants expire at 2026-12-17 16:00 UTC (23:59:59 PHT); developer and HOST
sessions are capped at that cutoff, and expired grants cannot start new
sessions. Validator addresses use the developer sign-in flow, not student
email-code or password login. Deploy the release with grant checks before
applying v18; applying the role assignments to an older release would bypass
the expiry enforcement.

Persistent feedback down-votes require
[`schema_v19_feedback_downvotes.sql`](database/schema/schema_v19_feedback_downvotes.sql)
after v18 and before deploying code that reads the vote type. Existing feedback
votes default to up-votes.

Tutor session offers, learner request disposition, pair-specific two-minute
decline cooldowns, and recipient-scoped notification logs require
[`schema_v20_session_request_notifications.sql`](database/schema/schema_v20_session_request_notifications.sql)
after v19. This feature migration is not applied automatically; back up the
target database and apply it with a migration administrator before deploying
the release that uses these routes. The notification feed has authenticated
read APIs, but notification UI and push delivery are not part of this release.

Administrator-authored maintenance notices require
[`schema_v21_maintenance_notices.sql`](database/schema/schema_v21_maintenance_notices.sql)
after v20. Back up the target database and apply the migration with a
migration administrator before deploying code that reads or writes
`maintenance_notices`; do not grant the DBSERV application account schema
management privileges. Notices publish immediately, enter maintenance at the
administrator-selected start, and expose a 30-minute post-maintenance completion
state after the selected end. The Mentos scheduler accepts PHT date/time input
and sends UTC timestamps to DBSERV. Request examples are in
[`MaintenanceNotices.http`](MaintenanceNotices.http).

The explicitly gated password-reset email smoke command is documented in
[`server-tests/email-smoke/README.md`](../server-tests/email-smoke/README.md).
It sends only to the fixed, user-approved test inbox and contains an invalid
reset key; ordinary builds and tests never send email.

The developer dashboard also includes a live database connection/schema
overview and a read-only inventory of the latest 100 learning resources. Both
views are restricted to administrator/developer Identity roles; table row
figures are database estimates. The database view can inspect rows in
paginated, read-only table views; credential/session tables and secret,
binary, or JSON columns are excluded, long text is truncated, and browsing is
capped at 25,000 rows per table. Activity charts use indexed timestamp columns
and show the previous 14 UTC days.

The System page can select weighted discovery, strict weighted scoring,
ZPD-gap scoring, or "No algorithm (subject matches only)." Weighted discovery
is the default for Find Tutors recommendations: it keeps all eligible open
requests for verified tutor subjects and ranks them by proficiency gap (70%),
same strand (20%), and tutor grade at least the learner's (10%). The home
dashboard shows ranked tutor recommendations for the learner's open requests.
Find Tutees lists all active open requests and does not use tutor
verification or the matching algorithm. Strict weighted scoring excludes tutors
whose proficiency is not above the learner's; ZPD-gap scoring also requires a
proficiency baseline. No algorithm returns eligible requests without
proficiency filtering or ranking. The selection is process-local and resets
to weighted discovery after a DBSERV restart. Learners set their current
proficiency when creating a request; tutor proficiency is stored per verified
tutor subject, but is not currently editable through a user-facing UI. Dummy
tutor accounts start at level 3.

## Database schemas

The active schemas are under [`database/schema/`](database/schema/). The v1
through v4 PALs schemas preserve the general account and feature structures;
`schema_v5_identity.sql` adds the linked ASP.NET Identity persistence tables;
`schema_v6_frontend_features.sql` adds resources, feedback, and support tables;
`schema_v7_sessions_schedule.sql` adds persistent HOST sessions and calendar
events; `schema_v8_mfa.sql` adds short-lived hashed TOTP replay protection.
`schema_v9_profile_management.sql` adds complete profile preferences, account
and session audits, and safe page metadata. These scripts are not applied
automatically.
`schema_v14_student_identity_and_dummies.sql` adds stable school IDs and
expiring dummy-account metadata. Before applying it to production, verify the
target is the existing `palsys` database, take and verify a fresh restricted
backup, and check for duplicate school IDs.
`schema_v15_password_reset_and_profile_onboarding.sql` removes legacy
validator-bootstrap grants (preserving admin accounts and converting the
remaining linked accounts to learners), then adds the hashed one-time
password-reset key table, profile names, and Grade 10/College values; apply it
after v14, with the Identity schema already applied to the active service's
configured database.

After the earlier schemas are applied, run the v9 migration against the
selected database with a migration administrator:

```bash
sudo mariadb palsys < database/schema/schema_v9_profile_management.sql
```

Apply v14 explicitly after v13:

```bash
sudo mariadb palsys < database/schema/schema_v14_student_identity_and_dummies.sql
```

Apply v15 explicitly after v14:

```bash
# Set ACTIVE_DB_NAME to DB_NAME from the active server/config.yaml first.
: "${ACTIVE_DB_NAME:?Set ACTIVE_DB_NAME from server/config.yaml}"
sudo mariadb "$ACTIVE_DB_NAME" < database/schema/schema_v15_password_reset_and_profile_onboarding.sql
```
Earlier Node-line copies remain under
[`bindoc/build/v2-nodeline/builddocs/schemas/`](../bindoc/build/v2-nodeline/builddocs/schemas/)
as migration references.

Do not expose MariaDB/MySQL directly to HOST clients. The database layer
enforces parameterized queries, ownership checks, route-level authorization,
allowlisted profile roles, audited management mutations, and bounded analytics
events. Page management stores metadata only; it cannot read or write arbitrary
files under the application directories.

## TOTP developer MFA

PALs owns the authentication flow. Google Authenticator is supported as a
standard TOTP client; Google Sign-In is not used as an external identity
provider. ASP.NET Identity stores the authenticator configuration and the
server verifies the code. The short-lived replay table stores only a SHA-256
digest of a successfully used code.

Admin and developer accounts always require TOTP. A first-time sign-in checks
the account password first, then opens a setup-only session for up to 15 minutes.
That session can only read MFA status, start setup, confirm the authenticator,
or sign out; it cannot reach the dashboard or developer APIs. After confirming
the code, the user receives a trusted five-day session. TOTP codes remain
short-lived and single-use; the five-day duration applies only to the session.
Use any compatible authenticator app; an email inbox is not required for TOTP.

The PALs interface opens with its tutor-oriented request view for student peer
accounts. Every student, tutor, or tutee account can browse all active open
learning requests and offer peer support without a verified tutor subject.
Request ownership and the selected match are checked server-side when a
session offer is submitted. The Find Tutors view remains available for a
student's own learning requests and matches to verified tutors.

First-time setup displays a QR code generated locally by DBSERV, with the
manual setup key retained as a fallback. The setup response is marked
non-cacheable.

Mentos serves the developer interface at `/admin` and proxies its requests to
the developer API. DBSERV provides the developer Identity login, session
validation, and TOTP flow; only trusted developer sessions can use dashboard
APIs. The `/pals` administrator login also requires TOTP and receives the same
five-day session after successful verification.

For private/local setup checks, the endpoints are:

```bash
curl -b cookies.txt -c cookies.txt -X POST http://127.0.0.1:8432/dev/mfa/setup
curl -b cookies.txt -c cookies.txt -X POST http://127.0.0.1:8432/dev/mfa/confirm -H 'Content-Type: application/json' -d '{"code":"123456"}'
```

The setup response contains an `otpauth://` URI and manual key. Recovery codes
are returned only once; store them securely and do not commit or log them.

## Node-line recovery

The removed implementation is recoverable from
[`bindoc/build/v2-nodeline/`](../bindoc/build/v2-nodeline/), which contains
source archives and renamed `node-` documentation.
