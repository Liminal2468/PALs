# Database configuration

Provision MariaDB from its CLI. These instructions assume MariaDB and the
database API run on the same host, with the API connecting to `127.0.0.1:3306`.
The `dbpals` account is for the API only; do not use MariaDB's `root` account
for API connections.

## Create the database and API user

Open an administrative MariaDB session:

```bash
sudo mariadb
```

At the MariaDB prompt, create the database and a least-privilege API account.
Replace the password placeholder with a unique, strong secret:

```sql
CREATE DATABASE IF NOT EXISTS palsysdb
  CHARACTER SET utf8mb4
  COLLATE utf8mb4_unicode_ci;

CREATE USER 'dbpals'@'127.0.0.1'
  IDENTIFIED BY 'REPLACE_WITH_A_UNIQUE_STRONG_PASSWORD';

GRANT SELECT, INSERT, UPDATE, DELETE
  ON palsysdb.*
  TO 'dbpals'@'127.0.0.1';

SHOW GRANTS FOR 'dbpals'@'127.0.0.1';
```

Use the password manager or secret-management method approved for the server.
Do not put the real password in a shell command, source control, or a message.
`CREATE USER` is for first-time provisioning; if the account already exists,
use the reset procedure below instead. `FLUSH PRIVILEGES` is not needed after
`CREATE USER`, `GRANT`, or `ALTER USER`.

The API account has no schema-management privileges. Create and migrate tables
using a separate administrative or migration account. The API's
`DB_ALLOWED_TABLES` setting must list the tables that actually exist in
`palsysdb`.

If MariaDB is on another host, replace `'127.0.0.1'` with a narrowly scoped
MariaDB host value matching the API host, and set `DB_HOST` to the MariaDB
server's reachable address. Do not grant the account access from `'%'` unless
there is a deliberate, separately secured reason.

## Set or reset the password

To change the password for an existing account, connect as a MariaDB
administrator and run:

```sql
ALTER USER 'dbpals'@'127.0.0.1'
  IDENTIFIED BY 'REPLACE_WITH_A_NEW_UNIQUE_STRONG_PASSWORD';
```

After changing it in MariaDB, update `DB_PASSWORD` in `server/.env` to the
same value and restart DBSERV. Treat the `.env` file as a secret: keep it out
of source control and preserve restrictive permissions when editing or
deploying it.

## Configure DBSERV

The active server has one non-secret configuration file. From `server/`, create
the local files:

```bash
cp config.example.yaml config.yaml
cp .example.env .env
```

Edit `config.yaml` for the MariaDB connection and table allowlist:

```yaml
DB_HOST: 127.0.0.1
DB_PORT: 3306
DB_USER: dbpals
DB_NAME: palsysdb
```

Set `DB_PASSWORD`, `HOST_SHARED_KEY`, and `SHARED_SECRET` in `.env`.
`DB_PASSWORD` and the shared authentication secrets are deliberately ignored
in YAML. The API rejects resources not listed in `DB_ALLOWED_TABLES`.

> [!NOTE]
> The tables in `DB_ALLOWED_TABLES` are preset tables that are aligned with the current schema version. Use comma's to add more tables.

Before starting the API, verify the account can connect over TCP; `-p` prompts
for the password without placing it in the command:

```bash
mariadb --host=127.0.0.1 --port=3306 --user=dbpals --password palsysdb
```

Then start DBSERV from the `server/` directory:

```bash
./run
```

The .NET DBSERV host reads non-secret settings from `server/config.yaml` and
reads `DB_PASSWORD`, `HOST_SHARED_KEY`, and `SHARED_SECRET` from `server/.env`
or the process environment. Mentos reads the matching `HOST_SHARED_KEY` from
`mentos/.env`.

## Restore unique PALs email accounts

After applying all earlier schema migrations, stop DBSERV, take a database
backup, and run `schema_v10_unique_user_emails.sql` with a MariaDB
administrator. The migration consolidates duplicate user references and
normalizes email casing/whitespace, then restores the case-insensitive unique
email index. It aborts rather than
silently merging accounts with conflicting account states or privileged
roles. Restart DBSERV only after verifying the migration completed.

## Chat and resource feature migration

The chat reactions, system announcements, text-free moderation/API metadata,
resource lifecycle, and uploaded-file metadata require
[`schema_v12_chat_resources.sql`](schema/schema_v12_chat_resources.sql) after
the v11 chat migration. The runtime does not apply schema changes. Back up the
`palsys` database and use a database migration administrator to apply v12; do
not use the DBSERV application account. On apmain, v12 was applied on
2026-12-02 after a database backup.

Uploaded resource files are stored outside the public web root in
`server/storage/resources` by default. Set `RESOURCE_STORAGE_PATH` to an
appropriate private persistent directory when deploying the file upload
feature. On apmain, `RESOURCE_STORAGE_PATH` is set to
`/var/lib/palsys/resources` so uploads persist across release switches.

## User reports and chat mutes

User-submitted reports and temporary moderation mutes require
[`schema_v13_user_reports.sql`](schema/schema_v13_user_reports.sql) after
schema v12. Reports store the reporter, reported account, offense category,
optional details, and optional conversation/message references; message text is
not copied into the report. The developer Reports page can mark reports as
reviewed, apply a 24-hour chat mute, or suspend/reinstate a non-privileged
account.

Migrations are not applied automatically. On apmain, v13 was applied after v12
on 2026-12-02 following a database backup. For integration/API testing, apply
v12 and v13 in sequence to a separate test database and verify the report and
account-action flows there.

## Support ticket conversations

Private ticket assignment and threaded replies require
[`schema_v16_support_ticket_chat.sql`](schema/schema_v16_support_ticket_chat.sql)
after schema v15. Apply it with a migration administrator; it adds
`support_tickets.assigned_user_id` and the `support_ticket_messages` table.
Add `support_ticket_messages` to `DB_ALLOWED_TABLES` when enabling the admin
database browser for this schema. The application stores each opening report
on its support ticket and subsequent messages in the thread table.

## Temporary validator developer access

The four existing validator accounts' temporary developer grants require
[`schema_v18_validator_developer_access.sql`](schema/schema_v18_validator_developer_access.sql)
after schema v17. It records their access expiry as 2026-12-17 16:00:00 UTC
(2026-12-17 23:59:59 PHT), assigns the developer role without removing their
student role, and revokes their existing HOST sessions so they must sign in
again. Validator addresses route exclusively through the MFA-protected
developer flow. The application rejects validator developer sign-ins without
an active grant and caps both developer cookies and trusted HOST sessions at
the grant expiry.

## Feedback up/down votes

Persistent feedback down-votes require
[`schema_v19_feedback_downvotes.sql`](schema/schema_v19_feedback_downvotes.sql)
after schema v18. Back up the active database and apply this migration with a
database migration administrator before deploying the server version that reads
`feedback_votes.vote_type`. Existing vote rows receive the default `up` value,
so current vote history and counts are preserved.

Back up the selected database, deploy the release containing v18 grant checks,
then apply the migration with a migration administrator. Do not assign these
developer roles while an older release is active. Verify all four grants and
their expiry before considering the extension complete; the release restart
must happen before the migration, not after it.

## Session request decisions and notification events

The tutor-offer lifecycle, learner archive/keep/soft-delete choices, two-minute
tutor-to-learner decline cooldown, and per-recipient notification feed require
[`schema_v20_session_request_notifications.sql`](schema/schema_v20_session_request_notifications.sql)
after schema v19. This migration adds request states and fields, a cooldown
column/index, and `user_notifications`; it is not applied by the application.
Back up the selected database and apply v20 with a database migration
administrator before deploying the server release that expects these columns
and table. Do not grant the DBSERV application account schema-management
privileges. No notification text contains message content; message events
contain metadata only.

## Maintenance notices

Maintenance notices require
[`schema_v21_maintenance_notices.sql`](schema/schema_v21_maintenance_notices.sql)
after schema v20. The table stores the administrator/developer PALs account
that authored the message, its content, the scheduled maintenance instant, the
notice expiry, and its publication instant. Timestamps are UTC `DATETIME(3)`
values; the Mentos admin UI accepts and displays PHT. Notices publish when the
administrator submits them, move from pre-maintenance to maintenance at the
scheduled start, and remain available in a post-maintenance completion state
for 30 minutes after the scheduled end.

Back up the selected database and apply v21 with a migration administrator
before deploying server code that uses this table. The `dbpals` application
account needs only its existing CRUD grants and must not receive schema
management privileges.

## User-hidden chat messages

Per-user message hiding and the administrator User archives view require
[`schema_v22_chat_message_user_archives.sql`](schema/schema_v22_chat_message_user_archives.sql)
after schema v21. The migration stores only the message, user, and archive
timestamp; message text remains in the original conversation record. A message
hidden by one participant remains visible to other participants and is
available to administrators in the Mentos Chat → User archives tab. Apply the
migration with a database administrator before deploying the server changes,
and include `chat_message_user_archives` in `DB_ALLOWED_TABLES` if it is needed
in the database browser.
