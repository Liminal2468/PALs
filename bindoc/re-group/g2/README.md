# G2 password service

This project provides a small Node.js password-registration and verification
API. It stores Argon2id password verifiers in a local SQLite database.

## Requirements and commands

Use Node.js 22 or newer.

```bash
npm install
npm test
npm run build
npm start
```

The API listens on `127.0.0.1:3000` by default and creates
`src/database/db/sec.db` with its schema on first start. The default database
directory is mode `0700` and the database file is mode `0600`. Override the
listener with `HOST` and `PORT`, or use `SEC_DB_PATH` to select a database file.
Keep the database out of source control and restrict access to its host filesystem.

Vite's development page runs separately with `npm run dev:vite`; it proxies
`/api` calls to the API on port 3000.

## API

Register a user:

```http
POST /api/auth/register
Content-Type: application/json

{"user":"student_1","password":"a long unique password"}
```

`POST /api/users` remains as a compatibility alias.

Check credentials:

```http
POST /api/auth/login
Content-Type: application/json

{"user":"student_1","password":"a long unique password"}
```

Registration returns `201`, duplicate usernames return `409`, invalid input
returns `400`, and incorrect or unknown credentials return the same `401`
response. Registration and login are rate limited. A successful login returns
the public user fields only; it does not issue a session cookie or access
token. Add a reviewed session mechanism before using this API to protect
stateful application routes.

## Password and database model

The `"User"` table has `Id`, `User`, `hash`, and `createdon` columns. A unique
constraint prevents duplicate usernames. Queries use prepared statements,
database integrity is checked on startup, and stored rows are validated
before use.

Passwords are validated but never trimmed or otherwise sanitized, because
changing password bytes would change the credential. Usernames are normalized
and restricted to a small allowlist. Argon2id creates a random salt for each
password; its encoded verifier (including salt and cost parameters) is the
only password-derived value stored. The verifier is never returned by the API.
There is no public/private hash pair and no time-varying password hash:
password hashes must remain stable so the submitted password can be checked.
The configured Argon2id time cost makes each hash computationally expensive.

The server binds to loopback by default. For remote use, keep it behind an
HTTPS reverse proxy, configure trusted proxy behavior deliberately, and use a
proper session/token flow rather than exposing the login response as a session.
