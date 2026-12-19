

# BUild 4.0+

This document records the current matching design and API progress. The matching endpoint uses algorithm #1 by default, with algorithm #2 available as a developer-selectable alternative.

**Current project status:**

> [!NOTE]
> Rechecked against the current controllers, backend, and frontend as of 2026-11-30. The focused server test suite passes all 20 tests. DBSERV and Mentos were last deployed on 2026-11-25; the login email-domain suggestion, recent PALs UI changes, verified-tutor restrictions, and developer-route role checks are local and have not been deployed. No database-backed browser end-to-end test was run for this review.

## Corrected API status

| Route                                     | Current status                                                              |
| ----------------------------------------- | --------------------------------------------------------------------------- |
| `GET /api/v1/health`                      | Implemented                                                                 |
| `GET /api/v1/auth/options`                | Implemented                                                                 |
| `POST /api/v1/auth/login`                 | Implemented; directs existing password accounts to password entry, otherwise starts school-email verification |
| `POST /api/v1/auth/resend`                | Implemented; replaces the pending attempt after successfully resending a code |
| `POST /api/v1/verify`                     | Implemented; verifies the six-digit code bound to the HttpOnly pending-attempt cookie |
| `POST /api/v1/auth/password`              | Implemented; required password setup after first email verification for accounts without a password |
| `POST /api/v1/auth/password/login`        | Implemented; verifies password then starts required email verification       |
| `POST /api/v1/auth/logout`                | Implemented; revokes DBSERV session                                         |
| `GET /api/v1/session`                     | Implemented; persisted through DBSERV `web_sessions`, not HOST memory       |
| `DELETE /api/v1/session`                  | Implemented                                                                 |
| `POST /api/v1/auth/admin/login`           | Implemented; ASP.NET Identity-backed, requires Identity schema and a seeded account |
| `GET/PATCH /api/v1/me`                    | Implemented through DBSERV; returns profile name, role, grade, section, and bio |
| `GET /api/v1/users`                       | Implemented; admin/developer restricted                                     |
| `GET /api/v1/pages`                       | Implemented with database-backed page metadata and role filtering            |
| `GET /api/v1/tutors`                      | Implemented                                                                 |
| `GET /api/v1/tutees`                      | Implemented                                                                 |
| `GET/POST /api/v1/learning-requests`      | Implemented                                                                 |
| `GET/POST/PATCH /api/v1/sessions`         | Implemented; POST aliases the validated connection flow, and invitees confirm requests |
| `GET/POST/PATCH/DELETE /api/v1/resources` | Implemented                                                                 |
| `GET/POST /api/v1/feedback`               | Implemented                                                                 |
| `POST /api/v1/feedback/{id}/votes`        | Implemented                                                                 |
| `POST /api/v1/support`                    | Implemented                                                                 |
| `POST /api/v1/analytics/events`           | Implemented with consent check                                              |
| `GET/POST /api/v1/analytics/consent`      | Implemented; status, grant, and withdrawal                                 |
| `GET /api/v1/analytics/summary`           | Implemented; current-user data is scoped to active consent                  |
| `GET/POST/PATCH/DELETE /api/v1/schedule`  | Implemented; requires schema v7                                             |
| `GET /api/v1/dashboard`                   | Implemented                                                                 |
| `GET /api/v1/frontend/status`             | Implemented                                                                 |
| `GET /api/v1/connect/recommendations`     | Implemented; role-aware, ranked, non-persistent recommendations              |
| `POST /api/v1/connect`                    | Implemented; revalidates a match and creates a scheduled pending session     |
| `GET /api/v1/rec-peer-tutor`              | Implemented compatibility alias                                              |
| `GET /api/v1/rec-peer-tutee`              | Implemented compatibility alias                                              |
| `/api/v1/chat`                            | Implemented; member-only reads and persistent writes with client UUIDs, rate limits, and server-side language moderation |
| Provider start/callback routes            | Not implemented                                                             |
| Signup route                              | Not implemented                                                             |

Email verification uses the raw HTML template at
[`server/Identity/email/email.html`](server/Identity/email/email.html), with
only `{{ verification_code }}` replaced. The template is included in the DBSERV
publish output. The resend control starts a new verification attempt after its
30-second countdown. Accounts with passwords require password then email-code
verification; accounts without passwords start with email verification and
must set a password before continuing to `/pals`.
Identity passwords require at least eight characters, with uppercase and
lowercase letters, a digit, and a punctuation mark or symbol; whitespace alone
does not satisfy the symbol requirement.

## Matching implementation and query

The default is **Weighted discovery**. It keeps all otherwise-eligible open
requests and ranks the strongest weighted matches first; lower-scoring
requests remain available to explore. Its transparent scoring baseline is:

- Require an exact subject match, an active tutee request, and an active tutor. Group-only requests and tutors marked `rejected` are excluded.
- The proficiency-gap score is 100 for a one-level gap, 75 for two levels, 50 for three, and 25 for four; equal or lower tutor proficiency is scored but does not remove an otherwise eligible request.
- Score available profile criteria with proficiency gap at 70%, same strand at 20%, and tutor grade at least the learner's at 10%. If a profile criterion is missing, omit it and renormalize over the remaining criteria.
- Recommendation reads do not persist data. `POST /api/v1/connect` revalidates the selected open request and match, then records the recommendation, score, pending session, both participants, and their link in one transaction.
- A request creator may withdraw a pending request; only the invited peer may confirm or decline it. Confirmation marks the learning request as matched. Declining leaves it open for other eligible tutors. Cancelling a confirmed session reopens the learning request.

The developer System page also offers **Weighted multi-criteria (higher proficiency only)**, which preserves the older filter requiring tutors to be above the learner; **ZPD-gap matching**, which requires a baseline and a higher tutor proficiency; and **No algorithm**, which returns eligible verified-subject matches without proficiency filtering or ranking.

The logical candidate query joins open `learning_requests` to `subjects`, active tutee and tutor accounts, `tutor_subjects`, tutor-role assignments, and both `student_profiles`. Parameters are `@user_id`, `@is_tutor`, and optional `@request_id`. For a tutor, the query returns their matching tutee requests; for a student/tutee, it returns tutors for their requests. Both paths use the same scorer and sort by score descending, then candidate name.

The browser-facing routes are `GET /api/v1/connect/recommendations` and `POST /api/v1/connect`; Mentos proxies them to the host-only DBSERV matching routes. The legacy `/api/v1/rec-peer-tutor` and `/api/v1/rec-peer-tutee` routes are aliases for recommendations. The developer System page can switch between the four available options. The selected algorithm is process-local and resets to weighted discovery when DBSERV restarts.

> [!NOTE]
> The populated dashboard, profile, tutor/tutee matching, session, feedback, resources, and analytics views use authenticated APIs. Recent PALs UI changes add grouped navigation, logout, a theme selector, analytics-consent controls, and requestor visibility for their own learning requests. These latest UI changes are local and have not been deployed. A browser/database end-to-end verification is still outstanding.

## Corrected frontend status

| Area                            | Current status                                                              |
| ------------------------------- | --------------------------------------------------------------------------- |
| Login/protected pages           | Connected                                                                   |
| Student authentication          | Existing-password accounts use password then email verification; first-time accounts must verify email and set a password; OAuth is not implemented |
| Admin authentication            | Connected to `/api/v1/auth/admin/login`                                     |
| Profile display/update          | Live account name, role, grade, section, bio, roles, subjects, email, and initials avatar |
| Tutors                          | Ranked recommendations use current requests and tutor-subject profiles      |
| Tutor search/filter/sort        | Client-side filters operate on live recommendations; availability and ratings are not provided |
| Tutees                          | Tutors see ranked, open requests matched to their tutor subjects             |
| Learning requests               | Creation and listing connected; requestors can see their own requests       |
| Session requests                | Explicit start/end time, pending invitation, and invitee confirm/decline     |
| Session actions                 | Cancel, complete, and supported status transitions persist through the API   |
| Resources                       | Live API-backed resource list and actions                                   |
| Feedback/posts/votes            | Live list, posting, vote counts, and per-account vote state                  |
| Support form                    | Connected to the support endpoint                                           |
| Analytics summary/consent       | Current-user summary; consent can be granted or withdrawn                   |
| Analytics event emission        | Consent-gated page views and page duration on in-app navigation              |
| Settings and navigation         | Local UI adds appearance selection, analytics-consent controls, grouped navigation, and logout; not yet deployed |
| Chat                            | Authenticated API-backed conversations are linked to study sessions; message writes persist in DBSERV and require active membership |
| Home statistics/recommendations | Live `/dashboard` aggregates and ranked matching recommendations             |
| Help/FAQ                        | Static content                                                              |
| Admin management UI             | Authentication connected; dedicated admin management UI is still incomplete |

<sub style="display:flex; color: gray; font-style: italic; justify-content: center;">Production DBSERV and Mentos were last deployed on 2026-11-25; the active DBSERV configuration uses the palsys database and six-digit email codes. Local PALs UI and server authorization changes dated 2026-11-30 have not been deployed. Database-backed browser end-to-end testing is not recorded here; developer Identity routes require a seeded Identity account.</sub>


---
<sub style="color: gray; font-style: oblique;">The following is not related to the file but i had to use this for notes purposes.</sub>


**Comparison of the six algorithms**

| N.  | Algorithm                       | Computable alone | Best for        | Data needed                   | Interpretability | Cold start                 | Fit (1-on-1)      |
| --- | ------------------------------- | ---------------- | --------------- | ----------------------------- | ---------------- | -------------------------- | ----------------- |
| 1   | Weighted multi-criteria scoring | Yes              | 1-on-1 ranking  | Profile fields                | High             | None                       | High              |
| 2   | ZPD-gap matching                | Yes (one factor) | 1-on-1 ranking  | Proficiency per subject       | High             | Needs proficiency baseline | High as component |
| 3   | Heterogeneous pairing           | No (principle)   | Both            | Any ability measure           | Medium           | Depends on measure         | Medium            |
| 4   | Min-entropy grouping            | Yes              | Study groups    | Multi-attribute, whole cohort | Low-Medium       | Needs whole cohort         | Low (batch)       |
| 5   | Recommender system              | No (umbrella)    | Both            | Profiles (+ ratings)          | Varies           | Content-based OK           | Medium-High       |
| 6   | Feedback re-ranking             | Yes (layer only) | Refining either | Session ratings               | Medium           | Weak until sessions        | Medium            |

**Relation and comparison**

| Relationship   | Algorithms                                     | Relation                                                                                                                                                                                                       |
| -------------- | ---------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Contains       | #5 Recommender system → #1, #2, #6             | #5 is an umbrella. A content-based recommender is essentially #1 plus #2, with #6 as its feedback layer.                                                                                                       |
| Implements     | #2 ZPD-gap matching → #3 Heterogeneous pairing | #3 is the principle (prefer different levels). #2 is how you compute it.                                                                                                                                       |
| Layers on      | #6 Feedback re-ranking → #1, #2                | #6 refines the scores from #1 and #2 once session ratings exist. It cannot run alone.                                                                                                                          |
| Combines into  | #2 → #1                                        | The ZPD-gap works best as a scoring term inside #1, since it only measures one factor.                                                                                                                         |
| Alternative to | #4 Min-entropy grouping ↔ #1/#2                | #4 optimizes a whole group at once (study groups). #1/#2 rank candidates for one tutee (1-on-1). Choose by use case.                                                                                           |
| Tension with   | #3 Heterogeneous pairing ↔ RQ3 "Similarity"    | The literature says pair different levels, while RQ3 measures similarity. This resolves if similarity is computed on non-proficiency attributes (preferences, schedule, strand) and difference on proficiency. |

**Quick dependency view**

| Layer                 | Algorithms             | Pipeline Roles                                                         |
| --------------------- | ---------------------- | ---------------------------------------------------------------------- |
| Label / justification | #5, #3                 | Names the overall system and explains why it prefers a proficiency gap |
| Base ranker           | #1 (with #2 as a term) | Scores and ranks tutors on day one                                     |
| Refinement            | #6                     | Adjusts rankings as ratings accumulate                                 |
| Separate module       | #4                     | Study-group formation only                                             |

`Mentos` partially applies the ISO/IEC 25010:2023 product-quality model. The numeric table below is the prior internal baseline; it was not re-scored for this status update.

> [!IMPORTANT]
>  product-quality characteristics for evaluation, not a certification pass/fail test. [Official ISO reference](https://www.iso.org/standard/78176.html)

|Characteristic|Score|
|---|---|
|Functional suitability|5.0|
|Performance efficiency|4.5|
|Compatibility|6.0|
|Interaction capability|5.0|
|Reliability|4.5|
|Security|5.0|
|Maintainability|6.5|
|Flexibility|6.0|
|Safety|3.5|
|Overall|**5.1/10**|

The project remains at prototype/integration stage. Matching, populated-page data, session-request handling, and production deployment are implemented. Database-backed browser end-to-end testing, formal performance/security/privacy reviews, and some administrative and resource-management UI remain outstanding.




# BUild 4.0+

This document records the current matching design and API progress. The matching endpoint uses algorithm #1 by default, with algorithm #2 available as a developer-selectable alternative.

**Current project status:**

> [!NOTE]
> Rechecked against the current controllers, backend, and frontend as of 2026-11-30. The focused server test suite passes all 20 tests. DBSERV and Mentos were last deployed on 2026-11-25; the login email-domain suggestion, recent PALs UI changes, verified-tutor restrictions, and developer-route role checks are local and have not been deployed. No database-backed browser end-to-end test was run for this review.

## Corrected API status

| Route                                     | Current status                                                              |
| ----------------------------------------- | --------------------------------------------------------------------------- |
| `GET /api/v1/health`                      | Implemented                                                                 |
| `GET /api/v1/auth/options`                | Implemented                                                                 |
| `POST /api/v1/auth/login`                 | Implemented; directs existing password accounts to password entry, otherwise starts school-email verification |
| `POST /api/v1/auth/resend`                | Implemented; replaces the pending attempt after successfully resending a code |
| `POST /api/v1/verify`                     | Implemented; verifies the six-digit code bound to the HttpOnly pending-attempt cookie |
| `POST /api/v1/auth/password`              | Implemented; required password setup after first email verification for accounts without a password |
| `POST /api/v1/auth/password/login`        | Implemented; verifies password then starts required email verification       |
| `POST /api/v1/auth/logout`                | Implemented; revokes DBSERV session                                         |
| `GET /api/v1/session`                     | Implemented; persisted through DBSERV `web_sessions`, not HOST memory       |
| `DELETE /api/v1/session`                  | Implemented                                                                 |
| `POST /api/v1/auth/admin/login`           | Implemented; ASP.NET Identity-backed, requires Identity schema and a seeded account |
| `GET/PATCH /api/v1/me`                    | Implemented through DBSERV; returns profile name, role, grade, section, and bio |
| `GET /api/v1/users`                       | Implemented; admin/developer restricted                                     |
| `GET /api/v1/pages`                       | Implemented with database-backed page metadata and role filtering            |
| `GET /api/v1/tutors`                      | Implemented                                                                 |
| `GET /api/v1/tutees`                      | Implemented                                                                 |
| `GET/POST /api/v1/learning-requests`      | Implemented                                                                 |
| `GET/POST/PATCH /api/v1/sessions`         | Implemented; POST aliases the validated connection flow, and invitees confirm requests |
| `GET/POST/PATCH/DELETE /api/v1/resources` | Implemented                                                                 |
| `GET/POST /api/v1/feedback`               | Implemented                                                                 |
| `POST /api/v1/feedback/{id}/votes`        | Implemented                                                                 |
| `POST /api/v1/support`                    | Implemented                                                                 |
| `POST /api/v1/analytics/events`           | Implemented with consent check                                              |
| `GET/POST /api/v1/analytics/consent`      | Implemented; status, grant, and withdrawal                                 |
| `GET /api/v1/analytics/summary`           | Implemented; current-user data is scoped to active consent                  |
| `GET/POST/PATCH/DELETE /api/v1/schedule`  | Implemented; requires schema v7                                             |
| `GET /api/v1/dashboard`                   | Implemented                                                                 |
| `GET /api/v1/frontend/status`             | Implemented                                                                 |
| `GET /api/v1/connect/recommendations`     | Implemented; role-aware, ranked, non-persistent recommendations              |
| `POST /api/v1/connect`                    | Implemented; revalidates a match and creates a scheduled pending session     |
| `GET /api/v1/rec-peer-tutor`              | Implemented compatibility alias                                              |
| `GET /api/v1/rec-peer-tutee`              | Implemented compatibility alias                                              |
| `/api/v1/chat`                            | Not implemented; DBSERV exposes only `GET /chat/health` as a liveness route  |

Email verification uses the raw HTML template at
[`server/Identity/email/email.html`](server/Identity/email/email.html), with
only `{{ verification_code }}` replaced. The template is included in the DBSERV
publish output. The resend control starts a new verification attempt after its
30-second countdown. Accounts with passwords require password then email-code
verification; accounts without passwords start with email verification and
must set a password before continuing to `/pals`.
Identity passwords require at least eight characters, with uppercase and
lowercase letters, a digit, and a punctuation mark or symbol; whitespace alone
does not satisfy the symbol requirement.

## Matching implementation and query

The default is **Weighted discovery**. It keeps all otherwise-eligible open
requests and ranks the strongest weighted matches first; lower-scoring
requests remain available to explore. Its transparent scoring baseline is:

- Require an exact subject match, an active tutee request, and an active tutor. Group-only requests and tutors marked `rejected` are excluded.
- The proficiency-gap score is 100 for a one-level gap, 75 for two levels, 50 for three, and 25 for four; equal or lower tutor proficiency is scored but does not remove an otherwise eligible request.
- Score available profile criteria with proficiency gap at 70%, same strand at 20%, and tutor grade at least the learner's at 10%. If a profile criterion is missing, omit it and renormalize over the remaining criteria.
- Recommendation reads do not persist data. `POST /api/v1/connect` revalidates the selected open request and match, then records the recommendation, score, pending session, both participants, and their link in one transaction.
- A request creator may withdraw a pending request; only the invited peer may confirm or decline it. Confirmation marks the learning request as matched. Declining leaves it open for other eligible tutors. Cancelling a confirmed session reopens the learning request.

The developer System page also offers **Weighted multi-criteria (higher proficiency only)**, which preserves the older filter requiring tutors to be above the learner; **ZPD-gap matching**, which requires a baseline and a higher tutor proficiency; and **No algorithm**, which returns eligible verified-subject matches without proficiency filtering or ranking.

The logical candidate query joins open `learning_requests` to `subjects`, active tutee and tutor accounts, `tutor_subjects`, tutor-role assignments, and both `student_profiles`. Parameters are `@user_id`, `@is_tutor`, and optional `@request_id`. For a tutor, the query returns their matching tutee requests; for a student/tutee, it returns tutors for their requests. Both paths use the same scorer and sort by score descending, then candidate name.

The browser-facing routes are `GET /api/v1/connect/recommendations` and `POST /api/v1/connect`; Mentos proxies them to the host-only DBSERV matching routes. The legacy `/api/v1/rec-peer-tutor` and `/api/v1/rec-peer-tutee` routes are aliases for recommendations. The developer System page can switch between the four available options. The selected algorithm is process-local and resets to weighted discovery when DBSERV restarts.

> [!NOTE]
> The populated dashboard, profile, tutor/tutee matching, session, feedback, resources, and analytics views use authenticated APIs. Recent PALs UI changes add grouped navigation, logout, a theme selector, analytics-consent controls, and requestor visibility for their own learning requests. These latest UI changes are local and have not been deployed. A browser/database end-to-end verification is still outstanding.

## Corrected frontend status

| Area                            | Current status                                                              |
| ------------------------------- | --------------------------------------------------------------------------- |
| Login/protected pages           | Connected                                                                   |
| Student authentication          | Existing-password accounts use password then email verification; first-time accounts must verify email and set a password; OAuth is not implemented |
| Admin authentication            | Connected to `/api/v1/auth/admin/login`                                     |
| Profile display/update          | Live account name, role, grade, section, bio, roles, subjects, email, and initials avatar |
| Tutors                          | Ranked recommendations use current requests and tutor-subject profiles      |
| Tutor search/filter/sort        | Client-side filters operate on live recommendations; availability and ratings are not provided |
| Tutees                          | Tutors see ranked, open requests matched to their tutor subjects             |
| Learning requests               | Creation and listing connected; requestors can see their own requests       |
| Session requests                | Explicit start/end time, pending invitation, and invitee confirm/decline     |
| Session actions                 | Cancel, complete, and supported status transitions persist through the API   |
| Resources                       | Live API-backed resource list and actions                                   |
| Feedback/posts/votes            | Live list, posting, vote counts, and per-account vote state                  |
| Support form                    | Connected to the support endpoint                                           |
| Analytics summary/consent       | Current-user summary; consent can be granted or withdrawn                   |
| Analytics event emission        | Consent-gated page views and page duration on in-app navigation              |
| Settings and navigation         | Local UI adds appearance selection, analytics-consent controls, grouped navigation, and logout; not yet deployed |
| Chat                            | No `/api/v1/chat` endpoint or chat interface is implemented                   |
| Home statistics/recommendations | Live `/dashboard` aggregates and ranked matching recommendations             |
| Help/FAQ                        | Static content                                                              |
| Admin management UI             | Authentication connected; dedicated admin management UI is still incomplete |

<sub style="display:flex; color: gray; font-style: italic; justify-content: center;">Production DBSERV and Mentos were last deployed on 2026-11-25; the active DBSERV configuration uses the palsys database and six-digit email codes. Local PALs UI and server authorization changes dated 2026-11-30 have not been deployed. Database-backed browser end-to-end testing is not recorded here; developer Identity routes require a seeded Identity account.</sub>


---
<sub style="color: gray; font-style: oblique;">The following is not related to the file but i had to use this for notes purposes.</sub>


**Comparison of the six algorithms**

| N.  | Algorithm                       | Computable alone | Best for        | Data needed                   | Interpretability | Cold start                 | Fit (1-on-1)      |
| --- | ------------------------------- | ---------------- | --------------- | ----------------------------- | ---------------- | -------------------------- | ----------------- |
| 1   | Weighted multi-criteria scoring | Yes              | 1-on-1 ranking  | Profile fields                | High             | None                       | High              |
| 2   | ZPD-gap matching                | Yes (one factor) | 1-on-1 ranking  | Proficiency per subject       | High             | Needs proficiency baseline | High as component |
| 3   | Heterogeneous pairing           | No (principle)   | Both            | Any ability measure           | Medium           | Depends on measure         | Medium            |
| 4   | Min-entropy grouping            | Yes              | Study groups    | Multi-attribute, whole cohort | Low-Medium       | Needs whole cohort         | Low (batch)       |
| 5   | Recommender system              | No (umbrella)    | Both            | Profiles (+ ratings)          | Varies           | Content-based OK           | Medium-High       |
| 6   | Feedback re-ranking             | Yes (layer only) | Refining either | Session ratings               | Medium           | Weak until sessions        | Medium            |

**Relation and comparison**

| Relationship   | Algorithms                                     | Relation                                                                                                                                                                                                       |
| -------------- | ---------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Contains       | #5 Recommender system → #1, #2, #6             | #5 is an umbrella. A content-based recommender is essentially #1 plus #2, with #6 as its feedback layer.                                                                                                       |
| Implements     | #2 ZPD-gap matching → #3 Heterogeneous pairing | #3 is the principle (prefer different levels). #2 is how you compute it.                                                                                                                                       |
| Layers on      | #6 Feedback re-ranking → #1, #2                | #6 refines the scores from #1 and #2 once session ratings exist. It cannot run alone.                                                                                                                          |
| Combines into  | #2 → #1                                        | The ZPD-gap works best as a scoring term inside #1, since it only measures one factor.                                                                                                                         |
| Alternative to | #4 Min-entropy grouping ↔ #1/#2                | #4 optimizes a whole group at once (study groups). #1/#2 rank candidates for one tutee (1-on-1). Choose by use case.                                                                                           |
| Tension with   | #3 Heterogeneous pairing ↔ RQ3 "Similarity"    | The literature says pair different levels, while RQ3 measures similarity. This resolves if similarity is computed on non-proficiency attributes (preferences, schedule, strand) and difference on proficiency. |

**Quick dependency view**

| Layer                 | Algorithms             | Pipeline Roles                                                         |
| --------------------- | ---------------------- | ---------------------------------------------------------------------- |
| Label / justification | #5, #3                 | Names the overall system and explains why it prefers a proficiency gap |
| Base ranker           | #1 (with #2 as a term) | Scores and ranks tutors on day one                                     |
| Refinement            | #6                     | Adjusts rankings as ratings accumulate                                 |
| Separate module       | #4                     | Study-group formation only                                             |

`Mentos` partially applies the ISO/IEC 25010:2023 product-quality model. The numeric table below is the prior internal baseline; it was not re-scored for this status update.

> [!IMPORTANT]
>  product-quality characteristics for evaluation, not a certification pass/fail test. [Official ISO reference](https://www.iso.org/standard/78176.html)

|Characteristic|Score|
|---|---|
|Functional suitability|5.0|
|Performance efficiency|4.5|
|Compatibility|6.0|
|Interaction capability|5.0|
|Reliability|4.5|
|Security|5.0|
|Maintainability|6.5|
|Flexibility|6.0|
|Safety|3.5|
|Overall|**5.1/10**|

The project remains at prototype/integration stage. Matching, populated-page data, session-request handling, and production deployment are implemented. Database-backed browser end-to-end testing, formal performance/security/privacy reviews, and some administrative and resource-management UI remain outstanding.


# 5.0-cs

The changes in 4.9-cs are a lot, with a bunch of issues and UI migration being fixed, so here are what i added/changed in the new version.

**Chat features**
Although its more if a miscellaneous now, i added a few features such as moderation, activity logging, and API logs. I also added reaction features, insignificant from the main point of the build but i need a leeway from overly thinking of the excessive parts.

A default user will be added to every student, teacher, admin alike chat system named `SYSTEM ANNOUCEMENT` this will contain global wide announcement where Admin and Developer can annouce. 

i am considering adding notification permission on the user side so that they can receive tutor message notification.

**Resource menu**
I apologize to @Liminal2468 for changing a lil' bit of this section, due to the few UI problems. The added featurees are:
- Resource add.
- Resource ownership.
- Resource identification and such.

I Would also note that the new part is inspired by a certain catalog menu from our schools ELMS platform.

**Other changes in 5.0-cs**
- Added a developer Requests page for reviewing student learning requests.
- Added Chat moderation tabs for text-free message logs, recent GET/POST API calls and rate-limit hits, and moderation violations with user, conversation, counterpart, and time details.
- Added a per-account FIFO chat send queue: five sends per second, up to 50 waiting messages. Chat audit, API-call, and violation metadata is retained for 90 days; message text is not included in moderation logs.
- Added chat identity tags and reaction support, including double-click/tap reactions. Learners can read the SYSTEM ANNOUNCEMENT channel, while only admins and developers can publish announcements.
- Added developer and learner resource management with owner-scoped editing, archive, confirmed deletion, and downloads when available. File uploads are validated, limited to 50 MB, and stored outside the public web directory.
- Added a developer database browser with table summaries and paginated read-only inspection, excluding sensitive credential and session data.
- Added an AI moderation option to developer settings as a disabled, not-yet-implemented choice; normal moderation remains available.
- Fixed the mobile header/sidebar overlap in the PALs interface.

The schema for the latest chat and resource changes is prepared as v12 but has not yet been applied to the live database.

As for the checklist here are the parts done (although i use a table seems that @Liminal2468 wants me to use the checklist):

| Status |      |
| ------ | ---- |
| Tags   | #dev |


# PALs Development Roadmap

> Project: PALs -- Algorithmic Peer-Assisted Learning Web Application

### Progress Legend

- **Not started:** `[ ]`
- **In progress:** `[ / ]` followed by `-  In progress`
- **Complete:** `[ x ]`

# Phase 1 - Planning

### Requirements

-   [ ] Finalize functional requirements
-   [ ] Finalize non-functional requirements
-   [x] Define user roles 
-   [ ] Finalize research scope

### Architecture

-   [x] Select frontend stack
-   [x] Select backend stack
-   [x] Select database
-   [ ] Draw system architecture
-   [ ] Draw ER Diagram
-   [ ] Draw API architecture

# Phase 2 - UI / UX

### Screens / Wireframes

-   [x] Landing Page
-   [x] Login
-   [x] Register
-   [x] Terms & Conditions
-   [x] Profile Setup
-   [x] Dashboard
-   [x] Matching
-   [x] Chat
-   [x] Calendar
-   [x] Resources
-   [x] Analytics
-   [x] Settings
-   [x] Admin Panel

### UX

-   [ ] User flow -  In progress
-   [x] Navigation
-   [ ] Responsive design -  In progress
-   [ ] Accessibility -  In progress
-   [ ] Dark mode -  In progress

# Phase 3  Database

### Tables

-   [x] Users
-   [x] Profiles
-   [x] Subjects
-   [x] Availability
-   [x] Matches
-   [x] Sessions
-   [x] Messages
-   [ ] Groups
-   [x] Resources
-   [x] Ratings
-   [ ] Reports
-   [ ] Notifications
-   [x] Analytics
-   [x] Audit Logs

### Database Tasks

-   [x] Primary keys
-   [x] Foreign keys
-   [x] Indexes
-   [x] Constraints
-   [ ] Backups

# Phase 4 - Backend

### Authentication

-   [x] Login
-   [x] Logout
-   [x] Registration
-   [x] Session Management

### API

-   [x] Authentication API
-   [x] Profile API
-   [x] Matching API (ranked recommendations and connection requests)
-   [x] Messaging API
-   [x] Scheduling API
-   [x] Feedback API
-   [x] Analytics API

### Business Logic

-   [x] Matching Engine
-   [x] Scheduling
-   [ ] Notifications
-   [ ] Rating System

# Phase 5 - Frontend

### Components

-   [x] Navbar
-   [x] Sidebar
-   [x] Cards
-   [x] Forms
-   [x] Calendar
-   [x] Chat
-   [ ] Notifications
-   [x] Search
-   [x] Profile
-   [x] Dashboard Widgets

# Phase 6 - Matching Algorithm

### Inputs

-   [x] Subject
-   [x] Grade Level
-   [x] Strand
-   [x] Skill Level
-   [ ] Availability
-   [x] Role
-   [ ] Learning Style
-   [ ] Ratings
-   [ ] Reliability

### Scoring

-   [ ] Subject Match (35%)
-   [ ] Schedule Match (25%)
-   [ ] Skill Difference (20%)
-   [ ] Learning Style (10%)
-   [ ] Rating (5%)
-   [ ] Reliability (5%)

### Output

-   [x] Rank candidates
-   [ ] Return Top 5 matches

# Phase 7 - Security

### Authentication

-   [x] Password hashing
-   [x] HTTPS
-   [ ] Secure Cookies
-   [x] Session Tokens

### Protection

-   [x] Input validation
-   [x] SQL Injection protection
-   [ ] XSS protection
-   [ ] CSRF protection
-   [x] Rate limiting

### Permissions

-   [x] Student
-   [x] Tutor
-   [x] Admin

# Phase 8 - Moderation

### Automated Filtering

-   [x] Profanity
-   [ ] Personal Information
-   [ ] Phone Numbers
-   [ ] Emails
-   [ ] Links (Dangerous)
-   [ ] Threats
-   [ ] Harassment

### Reporting

-   [x] User reports — DBSERV schema/API and Mentos chat/profile entry points are deployed; authenticated integration testing remains pending
-   [x] Admin review — Reports APIs and developer UI are deployed; authenticated review testing remains pending
-   [x] Suspension system — suspend/reinstate API is deployed; authenticated action testing remains pending

# Phase 9 - Terms & Policies

-   [x] Terms & Conditions
-   [x] Privacy Policy
-   [x] Consent Form
-   [x] Analytics Disclosure
-   [ ] Academic Use Policy
-   [ ] Community Guidelines

# Phase 10 - Analytics

### Metrics

-   [ ] Login Frequency
-   [ ] Session Duration
-   [ ] Matches
-   [ ] Ratings
-   [ ] Active Users
-   [ ] Subject Popularity
-   [ ] Retention Rate

# Phase 11 - Testing

### Functional

-   [x] Unit Testing
-   [ ] Integration Testing — schedule after the test database has schemas v12-v13 and the feature build is deployed
-   [ ] API Testing — schedule in the same test environment before production deployment

### Quality

-   [ ] Performance Testing
-   [ ] Security Testing
-   [ ] UI Testing
-   [ ] ISO 25010 Evaluation

### Research

-   [ ] Questionnaire 1
-   [ ] Longitudinal Analytics
-   [ ] Questionnaire 2

# Phase 12 - Deployment

-   [x] Hosting
-   [x] Database Deployment (database is deployed on apmain; schemas v12-v13 were applied on 2026-12-02 after backup)
-   [x] Domain
-   [x] SSL
-   [ ] Monitoring
-   [ ] Automated Backups

# Future Improvements

### Version 2

-   [ ] Filter system
-   [ ] Smart Recommendations
-   [ ] Whiteboard
### Notes

Note for @Liminal2468 use tripple dash for horizonal rule in markdown next time.


The following are what i finished some parts of this checklist is still unchecked but that is a question the leader will answer later. For now i sleep in peace.


# Build 6.4-cs

The newer version consist of the new UI fixes and suggestions:

- PATCH ResourceUploadMultipartGuard - Allows multipart uploads on the resource upload route while rejecting invalid request content types.
- PATCH MobileChatLayout - Improves mobile chat spacing and expands the chat layout to use the available page height.
- PATCH MarkdownTableRendering - Adds safe Markdown table rendering and matching chat styles.
- PATCH DummyAccountFeatureToggle - Adds the `DUMMY_ACCOUNT` setting to control dummy sign-in and CLI account creation.
- ADDED UserMessageArchives - Lets users hide messages from their own view while preserving them in the administrator's User archives.
- ADDED PeerProfileViewer - Adds a read-only peer profile modal in chat without exposing private account-management data.
- ADDED DummyAccountManagement - Adds expiring dummy accounts with create, list, remove, and session-audit support.
- ADDED ChatArchiveSchemaV22 - Adds the database table needed for per-user hidden-message archives.
- ADDED READMEQuoteNotes - Restores and updates the project README's signature quote notes for the current two-service architecture.
