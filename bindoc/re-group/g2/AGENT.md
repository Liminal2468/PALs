# Integrating Cysec (G2) registration into another project

"Cysec" (package name) and "G2" (folder name) are the same project: an
Argon2id password-registration API. This file is a prompt plus a reference
contract for a coding agent working inside **another group's repository**.

The agent's working directory is the target repository, so it cannot see G2's
files unless you give it access. Do one of these before running the prompt:

- Copy the G2 folder somewhere readable (e.g. `../g2` or `vendor/cysec-ref/`)
  and replace `<G2_PATH>` in the prompt with that path, **or**
- Paste this whole file. The "Reference contract" section below is written to
  be enough on its own.

Never copy G2's `node_modules/`, `src/database/db/sec.db*`, or any real
database into the target.

## Prompt

Integrate G2's Argon2id registration flow into the application in the current
working directory. G2's source, if available, is at `<G2_PATH>`; otherwise use
the "Reference contract" below as the specification.

1. **Inspect first.** Check the git working-tree status, language/framework,
   registration and login routes, user model, database layer, migration tool,
   session handling, validation conventions, rate-limiting, and the test, lint
   and build commands. Preserve unrelated work. If the tree is dirty, say so
   and do not touch files you did not create.
2. **Place the code** in the target's existing `security/` folder. If none
   exists, create one in the target's established source layout. Port these
   responsibilities, adapting to the target's language and style:
   - a **hasher** (Argon2id, parameters below),
   - **validators** (username and password rules below),
   - a **registration handler** exposing `POST /api/auth/register` through the
     target's own routing and dependency-injection patterns.

   Do not copy G2's Express/SQLite wiring (`server.js`, `meshdb.js`) into a
   target that uses something else. If the target is not Node.js, use that
   language's maintained Argon2id library and keep the same parameters and
   behavior.
3. **Map to the existing user store.** Reuse the target's user table/model.
   Map the submitted username to its identity column and the encoded Argon2id
   string to its credential column. Add a migration only if no suitable
   column exists, following the repository's migration and backup process.
   Never rewrite or migrate existing credentials.
4. **Keep behavior consistent** with the target for duplicate accounts,
   validation errors, generic error responses, and rate limiting. Where the
   target has no policy, use G2's values from the contract.
5. **Leave login/session alone.** Registration must not create a session,
   cookie, or token unless the target already specifies that. Return only
   public user fields.
6. **Add focused tests** (see "Required tests"), then run the narrow relevant
   tests, lint, and build. Report changed files, what you assumed, and any
   remaining setup (dependency install, migration to run, proxy settings).
   Do not deploy.
7. **Write the note.** After validation passes, use a subagent for one bounded
   task: inspect the integrated code and write a concise
   `bindoc/notes/cysec.md` at the target repo root covering purpose,
   registration/login flow, password-hash storage, and security boundaries.
   Create the parent directory if needed and keep any existing notes. Review
   the draft against the real code before accepting it. If subagents are
   unavailable, say so plainly, then write the note yourself and mark it as
   written without a subagent. Do not claim a subagent step happened if it
   did not.

## Reference contract

### Endpoint

`POST /api/auth/register`, `Content-Type: application/json`

```json
{ "user": "student_1", "password": "a long unique password" }
```

| Outcome | Status | Body |
| --- | --- | --- |
| Created | 201 | `{ "user": { "Id", "User", "createdon" } }` |
| Invalid input | 400 | `{ "error": "<validation message>" }` |
| Malformed JSON | 400 | `{ "error": "Malformed JSON request." }` |
| Duplicate user | 409 | `{ "error": "User already exists." }` |
| Body over 4 KB | 413 | `{ "error": "Request body is too large." }` |
| Rate limited | 429 | `{ "error": "Too many registration attempts. Try again later." }` |
| Anything else | 500 | `{ "error": "Internal server error." }` (log only error name/code, never the body) |

G2 also keeps `POST /api/users` as a compatibility alias. **Do not add it to
the target** unless the target already needs it.

### Validation

- **Body:** JSON object, 4 KB limit, strict JSON parsing.
- **Username:** must be a string. Apply Unicode NFKC normalization and trim,
  then require either `^[a-zA-Z0-9._-]{3,32}$` or an email address of at most
  254 characters. Follow the target's account policy where it has one.
- **Password:** must be a string, 12 to 1024 **UTF-8 bytes** (count bytes, not
  characters). **Never trim, normalize, log, or echo it.** Changing the bytes
  changes the credential.

### Hashing

Argon2id, encoded verifier output (the string carries salt and parameters):

| Parameter | Value |
| --- | --- |
| type | `argon2id` |
| memoryCost | 65536 KiB |
| timeCost | 3 |
| parallelism | 1 |
| hashLength | 32 bytes |
| salt | 16 random bytes per password |

Store only the encoded string (starts with `$argon2id$v=19$m=65536,t=3,p=1$`).
Verification reads the parameters back from that string.

### Storage

```sql
CREATE TABLE IF NOT EXISTS "User" (
  "Id"        INTEGER PRIMARY KEY,
  "User"      TEXT NOT NULL COLLATE NOCASE UNIQUE,
  "hash"      TEXT NOT NULL CHECK ("hash" LIKE '$argon2id$%'),
  "createdon" TEXT NOT NULL            -- ISO 8601 UTC
);
```

- Uniqueness is **case-insensitive** (`Alice` and `alice` conflict). Make sure
  the target's constraint behaves the same way, or normalize case before the
  insert.
- Rely on the database constraint for duplicates. Do not check-then-insert,
  because that races. Catch the unique-violation error and return 409.
- Use parameterized statements only.

### Rate limiting

Registration: 5 requests per 60 seconds per client. G2 uses an in-memory
counter, which is per-process; a multi-instance target needs a shared store.
Only trust proxy headers for the exact number of real proxy hops in front of
the app. Never trust forwarded headers blindly.

### Reference code (Express/Node; translate idioms, keep behavior)

```js
// hasher
const { randomBytes } = require('node:crypto');
const argon2 = require('argon2');
const OPTIONS = { type: argon2.argon2id, memoryCost: 65_536, timeCost: 3,
                  parallelism: 1, hashLength: 32 };
const hash = (password) => argon2.hash(password, { ...OPTIONS, salt: randomBytes(16) });
const verify = (encoded, password) => argon2.verify(encoded, password, { type: argon2.argon2id });

// registration handler
function createRegistrationHandler({ db, hasher }) {
  return async function register(req, res, next) {
    try {
      const user = normalizeUser(req.body?.user);          // throws InputValidationError
      const password = validatePassword(req.body?.password);
      const encoded = await hasher.hash(password);
      const row = db.createUser(user, encoded);
      return res.status(201).json({ user: publicUser(row) }); // Id, User, createdon only
    } catch (error) {
      if (error instanceof InputValidationError) return res.status(400).json({ error: error.message });
      if (error.code === 'SQLITE_CONSTRAINT_UNIQUE') return res.status(409).json({ error: 'User already exists.' });
      return next(error);
    }
  };
}
```

`publicUser` must be an allowlist (copy only `Id`, `User`, `createdon`), not a
"delete the hash" blocklist, so a future column can never leak.

### G2's login (only relevant if the target has no login)

G2 verifies the password and returns the public user fields. It issues **no
session or token**. To avoid revealing which usernames exist, it verifies
against a precomputed dummy hash when the user is not found and returns the
same 401 `Invalid user or password.` for both cases. If the target already has
login, leave it untouched. If it has none, report that gap instead of
inventing a session scheme.

## Required tests

Use the target's test framework and conventions. Cover:

1. Valid registration returns 201 and only the public fields.
2. Stored value matches `^\$argon2id\$v=\d+\$m=65536,t=3,p=1\$`, is not the
   password, and verifies against the password.
3. Same password registered for two users produces different hashes (unique
   salt).
4. Duplicate user returns 409, including a different-case variant.
5. Malformed fields: missing, non-string, array or object values; username
   too short, too long, or with illegal characters; password of 11 bytes and
   1025 bytes; malformed JSON; body over the size limit.
6. SQL-injection-shaped username (e.g. `x' OR '1'='1`) returns 400, and the
   user table is unchanged.
7. A password with leading/trailing spaces is stored as given (verify with the
   exact bytes).
8. Response bodies and logs never contain the password, hash, or salt.
9. Success sets no cookie, session, or token.
10. The 6th registration in the rate-limit window returns 429.
11. Existing login/session tests still pass unchanged.

## Guardrails

- Passwords are secrets: accept them only over the server's existing secure
  transport, hash server-side with Argon2id and a unique random salt, and
  store only the encoded verifier.
- Use parameterized queries and the repository's existing storage layer. Never
  build SQL from request values.
- Keep verifier and salt out of API responses, logs, analytics, frontend code,
  and source control. Use existing secret management for any signing or
  encryption keys.
- Password storage is one-way Argon2id verification. It is not reversible
  encryption, not a public/private hash pair, and not a time-varying hash.
  Keep time-based one-time codes separate from password hashing.
- A successful password check is not durable authorization. Protect later
  routes with the target's existing session/token mechanism.
- Make the smallest compatible change. Do not overwrite project files, weaken
  existing validation, commit credentials, or touch production config. Get
  explicit authorization before destructive data changes, live migrations, or
  deployment.

## Completion check

- The route is registered in the target framework and reachable.
- Registration stores a verifiable Argon2id hash and never exposes it.
- Duplicate (case-insensitive) and invalid inputs fail safely with the
  documented statuses.
- The new tests pass, along with the target's relevant lint and build checks.
- Existing login, session, and user data are unchanged.
- The reviewed note exists at `bindoc/notes/cysec.md`.