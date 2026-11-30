# PALs security findings

Findings are ordered by severity, then confidence.

| Issue | Severity | Confidence | Affected files | Finding |
|---|---|---:|---|---|
| #120 | Medium | 8/10 | [schema_v3_auth.sql](../../../server/database/schema/schema_v3_auth.sql), [PalsDataStore.cs](../../../server/Data/PalsDataStore.cs), [DataController.cs](../../../server/Controllers/DataController.cs) | Removing the unique email constraint allows repeat or concurrent provisioning to create multiple active PALs users for one email. Lookups and sessions resolve by email, so duplicate rows can make the selected user ID and role ambiguous. |

## Evidence

- The authentication schema migration drops the unique email index without a replacement.
- `ProvisionStudentAsync` relies on `ON DUPLICATE KEY UPDATE` for idempotency; without a unique key on email, repeated verified login/provision requests can insert another user row.
- `FindUserAsync` selects one matching row with `LIMIT 1` and no deterministic ordering. Session lookup also resolves the account again by email rather than the stored user ID.
- Production contained five active rows for `torrente.459884@cubao.sti.edu.ph`; row 1 had the student role and rows 2–5 had no roles or linked records.

The observed rows do not by themselves prove privilege escalation. They do create identity ambiguity that could become authorization-relevant if duplicate rows acquire different roles or data.

## Remediation

1. Reconcile duplicate email records, preserving the canonical account and remapping linked records before removing redundant rows.
2. Restore a case-insensitive unique email constraint and make provisioning an atomic upsert that returns the canonical user ID.
3. Resolve sessions by their persisted user ID; retain a compatibility path for older email-only sessions.
4. Validate repeat and concurrent case-variant upserts against MariaDB, exercise ID-based and legacy session resolution, and run the server test suite.

## Status

Remediation completed on 2026-11-24. The production database now has one account for this email (canonical ID 1), no duplicate email groups, and the unique email index. Repeat/concurrent case-variant upserts passed in an isolated MariaDB schema; production ID-based and legacy session checks both returned HTTP 200. The server test suite passed 11/11, and the deployed health endpoint returned HTTP 200. A mode-600 pre-migration backup is retained at `/var/backups/palsys-before-unique-email-20261124.sql.gz`. The tutor-role update remains separate and must use the authenticated admin endpoint.
