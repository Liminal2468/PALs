# Security Review Summary

**Review date:** 2026-11-30
**Scope:** Source review of Mentos routes and linked authentication, authorization, proxy, and data-handling code. No live deployment or database was exercised.

## Findings

| # | Severity | File | Lines | Vulnerability | Confidence |
|---|----------|------|-------|---------------|------------|
| 1 | 🟡 MEDIUM | [WebendController.cs](mentos/Controllers/WebendController.cs#L120), [DataController.cs](server/Controllers/DataController.cs#L335) | WebendController.cs:120-121, 135-136; DataController.cs:335-346, 448-463 | A user can assign themselves the `tutor` role through profile update and then access the tutor-only tutee endpoint, which returns open learning requests without tutor verification or subject filtering. This exposes student learning-request details to unverified users. | 8/10 |

### Details and recommended remediation

The authenticated profile-update route accepts `tutor` as a user-selectable role. DBSERV persists that role and uses it to authorize `/api/v1/tutees`. The route returns open requests with student and learning details without checking whether the tutor is verified or limiting results to the tutor's subjects. The current tutees page uses recommendations instead, but the API route remains callable by authenticated clients.

Require tutor approval through an authorized workflow before granting tutor access. Enforce verified tutor eligibility on the server for tutor-only data routes, and scope request visibility to verified tutor subjects where appropriate.

## Review coverage and limitations

Reviewed Mentos public pages and static paths; public authentication and verification routes; authenticated session, profile, users, pages, tutors/tutees, learning requests, sessions, dashboard, schedule, resources, feedback, support, analytics, connect/recommendations and aliases, and frontend status routes; and linked pipeline, cookie, origin/body, rate-limit, forwarded-header, proxy, Identity/session authorization, Razor, and frontend request-handling code.

This was a source review only. The production deployment, database permissions and contents, email delivery, and reverse-proxy configuration were not exercised. See the [detailed report](bindoc/maindoc/notes/report-2026-11-30.md).
