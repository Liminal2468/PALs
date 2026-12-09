-- Re-extends the four existing validator accounts with expiring developer access.
-- Apply after schema_v17_user_management_retention.sql to the selected PALs database.

CREATE TABLE IF NOT EXISTS validator_developer_access_grants (
  identity_user_id BIGINT NOT NULL,
  email VARCHAR(256) NOT NULL,
  access_expires_at DATETIME(3) NOT NULL,
  granted_at DATETIME(3) NOT NULL,
  revoked_at DATETIME(3) NULL,
  PRIMARY KEY (identity_user_id),
  UNIQUE KEY uq_validator_developer_access_email (email),
  KEY idx_validator_developer_access_expiry (access_expires_at, revoked_at),
  CONSTRAINT fk_validator_developer_access_identity_user
    FOREIGN KEY (identity_user_id) REFERENCES identity_users (Id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

START TRANSACTION;

INSERT INTO roles (role_key, description)
VALUES ('developer', 'PALs developer account')
ON DUPLICATE KEY UPDATE description = VALUES(description);

INSERT INTO identity_roles (Name, NormalizedName, ConcurrencyStamp)
VALUES ('developer', 'DEVELOPER', UUID())
ON DUPLICATE KEY UPDATE Name = VALUES(Name);

DELETE sessions
FROM web_sessions sessions
JOIN users ON JSON_UNQUOTE(JSON_EXTRACT(sessions.session_data, '$.Id')) = CAST(users.id AS CHAR)
WHERE LOWER(users.email) IN (
    'validator.000001@cubao.sti.edu.ph',
    'validator.000002@cubao.sti.edu.ph',
    'validator.000003@cubao.sti.edu.ph',
    'validator.100000@cubao.sti.edu.ph'
  )
  AND users.is_dummy = FALSE;

INSERT INTO user_roles (user_id, role_id)
SELECT users.id, roles.id
FROM users
JOIN roles ON roles.role_key = 'developer'
WHERE LOWER(users.email) IN (
    'validator.000001@cubao.sti.edu.ph',
    'validator.000002@cubao.sti.edu.ph',
    'validator.000003@cubao.sti.edu.ph',
    'validator.100000@cubao.sti.edu.ph'
  )
  AND users.account_status = 'active'
  AND users.is_dummy = FALSE
  AND EXISTS (
    SELECT 1
    FROM identity_users
    WHERE identity_users.pal_user_id = users.id
      AND LOWER(identity_users.Email) = LOWER(users.email)
      AND identity_users.EmailConfirmed = TRUE
      AND identity_users.PasswordHash IS NOT NULL
  )
ON DUPLICATE KEY UPDATE user_id = VALUES(user_id);

INSERT INTO identity_user_roles (UserId, RoleId)
SELECT identity_users.Id, identity_roles.Id
FROM identity_users
JOIN identity_roles ON identity_roles.NormalizedName = 'DEVELOPER'
JOIN users ON users.id = identity_users.pal_user_id
WHERE LOWER(identity_users.Email) IN (
    'validator.000001@cubao.sti.edu.ph',
    'validator.000002@cubao.sti.edu.ph',
    'validator.000003@cubao.sti.edu.ph',
    'validator.100000@cubao.sti.edu.ph'
  )
  AND identity_users.EmailConfirmed = TRUE
  AND identity_users.PasswordHash IS NOT NULL
  AND users.account_status = 'active'
  AND users.is_dummy = FALSE
ON DUPLICATE KEY UPDATE UserId = VALUES(UserId);

INSERT INTO validator_developer_access_grants
    (identity_user_id, email, access_expires_at, granted_at, revoked_at)
SELECT identity_users.Id,
       LOWER(identity_users.Email),
       '2026-12-17 16:00:00.000',
       UTC_TIMESTAMP(3),
       NULL
FROM identity_users
JOIN users ON users.id = identity_users.pal_user_id
WHERE LOWER(identity_users.Email) IN (
    'validator.000001@cubao.sti.edu.ph',
    'validator.000002@cubao.sti.edu.ph',
    'validator.000003@cubao.sti.edu.ph',
    'validator.100000@cubao.sti.edu.ph'
  )
  AND identity_users.EmailConfirmed = TRUE
  AND identity_users.PasswordHash IS NOT NULL
  AND users.account_status = 'active'
  AND users.is_dummy = FALSE
ON DUPLICATE KEY UPDATE
    email = VALUES(email),
    access_expires_at = VALUES(access_expires_at),
    revoked_at = NULL;

COMMIT;
