# Cysec password service

Cysec is G2's small Node.js/Express service for registering users and checking
passwords. It stores account records in a local SQLite database. It is a
credential-verification backend, not a complete session or authorization
system.

## Registration and login

`POST /api/auth/register` accepts a `user` and `password`. The legacy
`POST /api/users` route uses the same registration handler. Usernames are
normalized and checked as either a valid username or email address. Passwords
must be 12-1024 UTF-8 bytes; the service validates their length without
trimming or transforming them. Registration is limited to five attempts per
request IP address per minute.

`POST /api/auth/login` checks the same credentials. A successful response
contains only public account fields. Unknown users and incorrect passwords
receive the same generic unauthorized response; the service performs a dummy
Argon2id verification for an unknown user to reduce timing differences. Login
is limited to ten attempts per request IP address per 15 minutes.

## Password storage

The service hashes passwords with Argon2id using a fresh random 16-byte salt
for every hash, a 65,536 KiB memory cost, a time cost of three iterations, one
parallel lane, and a 32-byte output. The encoded Argon2id verifier includes
its salt and parameters, so only that verifier is stored; the original
password is not stored or returned. Password hashes are stable one-way
verifiers, not public/private key pairs, reversible encryption, or
time-varying values.

## SQLite records and input handling

The `"User"` table stores `Id`, `User`, `hash`, and `createdon`. `User` is
unique case-insensitively. Database reads and writes use prepared statements;
stored rows are checked for valid shape, and SQLite runs an integrity check
at startup. Usernames are normalized and allowlisted, while passwords are
validated without alteration.

The default database is `src/database/db/sec.db`. Its containing directory is
restricted to owner access (`0700`) and the database file to owner read/write
(`0600`). The database file is excluded from source control because it may
contain sensitive credential verifiers.

## Boundaries

The API binds to `127.0.0.1:3000` by default. Remote use should go through the
application's HTTPS reverse proxy. A successful login currently returns
verified public user data but does not issue a session cookie or access token;
the host application must use its existing session mechanism to authorize
later requests. Vite provides a development page and proxies `/api` requests
to the local API.