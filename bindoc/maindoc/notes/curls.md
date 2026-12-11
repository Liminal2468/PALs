# Calling PALs with curl

The browser-facing API is Mentos at `https://pals.noteriety.top`. Use it for
student sign-in and application requests. DBSERV is private; its feature routes
are intended for Mentos and require a server-to-server shared key. Do not put
the DBSERV key in browser code, public scripts, or shared command history.

The examples use Bash-compatible syntax. Replace the sample email and feedback
ID with your own valid values. `curl -i` prints the HTTP status and response
headers followed by the response body.

## Check the public application

```bash
BASE_URL='https://pals.noteriety.top'
curl -i "$BASE_URL/api/v1/health"
```

The public health route is a liveness check; it does not prove that every
database-backed feature is available.

## Check DBSERV health

From a machine authorized on the PALs tailnet, set `DBSERV_URL` to the current
private HTTPS origin provided by the system operator:

```bash
DBSERV_URL='https://<DBSERV-tailnet-hostname>'
curl -i "$DBSERV_URL/db/health"
```

`/db/health` is a liveness response for DBSERV, not a feature-level database
check. Do not replace the
private tailnet origin with a public URL or expose the service to the internet.
Other DBSERV feature routes under `/internal/v1` are not public APIs; they
require `X-Pals-Host-Key`, and user-scoped operations also require
`X-Pals-Session`.

## Sign in and retain the session cookie

The cookie jar stores the pending-login cookie and, after verification, the
authenticated session cookie. Treat it as a credential: do not share it or
commit it. Create it with private permissions:

```bash
umask 077
COOKIE_JAR="$HOME/.pals-curl-cookies"
touch "$COOKIE_JAR"
chmod 600 "$COOKIE_JAR"
```

Request a sign-in code for a recognized student account:

```bash
curl -i \
  -c "$COOKIE_JAR" -b "$COOKIE_JAR" \
  -H 'Content-Type: application/json' \
  -d '{"email":"your.school.email@cubao.sti.edu.ph","termsAccepted":true}' \
  "$BASE_URL/api/v1/auth/login"
```

This may send a verification email. Run it only for your own account when you
intend to sign in. Accounts that already have a password may instead return
`passwordRequired`; use the password-login flow in the
[API contract](../../../server/API.md) before verifying.

Enter the six-digit code received by email:

```bash
curl -i \
  -c "$COOKIE_JAR" -b "$COOKIE_JAR" \
  -H 'Content-Type: application/json' \
  -d '{"code":"123456"}' \
  "$BASE_URL/api/v1/verify"
```

The successful verification response sets the authenticated session cookie in
the cookie jar. Check the signed-in session:

```bash
curl -i -b "$COOKIE_JAR" "$BASE_URL/api/v1/session"
```

Then call a session-protected route, such as the feedback list:

```bash
curl -i -b "$COOKIE_JAR" "$BASE_URL/api/v1/feedback"
```

To sign out and revoke the session:

```bash
curl -i \
  -X POST \
  -b "$COOKIE_JAR" -c "$COOKIE_JAR" \
  "$BASE_URL/api/v1/auth/logout"
```

## Vote on feedback

Use the real feedback post ID. These requests change the current user's
persistent vote; the second direction replaces the first.

```bash
FEEDBACK_ID=123

# Up-vote
curl -i -X POST -b "$COOKIE_JAR" \
  "$BASE_URL/api/v1/feedback/$FEEDBACK_ID/votes"

# Down-vote
curl -i -X POST -b "$COOKIE_JAR" \
  "$BASE_URL/api/v1/feedback/$FEEDBACK_ID/votes/down"
```

## Response status codes

The exact response body depends on the route. A common API error body is:

```json
{
  "error": {
    "code": "error_code",
    "message": "Human-readable message."
  }
}
```

| HTTP status | Meaning | What to check |
|---|---|---|
| `200 OK` | Request succeeded and usually returns JSON. Health checks return a small readiness/liveness response. | Read the response body for the route-specific result. |
| `201 Created` | A resource was created, such as a support ticket. | Check the response body and any `Location` header. |
| `204 No Content` | Request succeeded and intentionally has no response body. | Treat the empty body as success. |
| `400 Bad Request` | The request body, parameters, or required user action did not pass validation. | Check the error `code` and `message`; correct the request. |
| `401 Unauthorized` | Authentication is missing, invalid, or expired. | Sign in again or provide the required valid credentials. |
| `403 Forbidden` | The caller is authenticated or recognized but is not allowed, or a required HOST trust check failed. | Check the account role and whether this route is intended for Mentos/HOST only. |
| `404 Not Found` | The route or requested resource does not exist or is not visible to this caller. | Check the URL and resource ID. |
| `409 Conflict` | The request conflicts with current state, such as replay protection or a recently used verification code. | Follow the response message; wait or start the permitted flow again. |
| `410 Gone` | A one-time verification attempt expired or exceeded its allowed attempts. | Start sign-in again to request a new code. |
| `429 Too Many Requests` | A rate limit rejected the request. | Wait before retrying; do not loop requests. |
| `500 Internal Server Error` | An unexpected server error occurred. | Retry once later; contact the operator if it continues. |
| `502 Bad Gateway` | Mentos could not get a valid response from DBSERV. | Check DBSERV health and the private HOST-to-DBSERV connection. |
| `503 Service Unavailable` | A required service or dependency is temporarily unavailable. | Retry later; contact the operator if the condition persists. |

`curl -i` displays the status line, so inspect it even when the response body is
empty. An HTTP error does not necessarily mean `curl` itself exits with an
error; add `--fail-with-body` if you want curl to return a non-zero exit status
while still showing an error response body.

For route-level details, see the [PALs API contract](../../../server/API.md).
