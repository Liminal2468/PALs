-- One-time password reset key hashes and required learner profile details.
-- Apply after schema_v14_student_identity_and_dummies.sql and schema_v5_identity.sql
-- have both been applied to the selected application database.

START TRANSACTION;

CREATE TEMPORARY TABLE legacy_validator_user_ids (
  user_id BIGINT UNSIGNED NOT NULL PRIMARY KEY
);

SET @collect_legacy_validator_users = IF(
  EXISTS (
    SELECT 1 FROM information_schema.tables
    WHERE table_schema = DATABASE()
      AND table_name = 'validator_bootstrap_access'
  ),
  'INSERT IGNORE INTO legacy_validator_user_ids (user_id)
   SELECT DISTINCT bootstrap.pal_user_id
   FROM validator_bootstrap_access bootstrap
   JOIN users u ON u.id = bootstrap.pal_user_id AND u.is_dummy = FALSE
   WHERE bootstrap.pal_user_id IS NOT NULL
     AND NOT EXISTS (
       SELECT 1 FROM user_roles ur
       JOIN roles r ON r.id = ur.role_id AND r.role_key = ''admin''
       WHERE ur.user_id = u.id
     )
     AND NOT EXISTS (
       SELECT 1 FROM identity_users iu
       JOIN identity_user_roles iur ON iur.UserId = iu.Id
       JOIN identity_roles ir ON ir.Id = iur.RoleId AND ir.Name = ''admin''
       WHERE iu.pal_user_id = u.id
     )',
  'SELECT 1'
);
PREPARE collect_legacy_validator_users FROM @collect_legacy_validator_users;
EXECUTE collect_legacy_validator_users;
DEALLOCATE PREPARE collect_legacy_validator_users;

INSERT INTO roles (role_key, description)
VALUES ('student', 'Student using PALs')
ON DUPLICATE KEY UPDATE description = VALUES(description);

INSERT INTO identity_roles (Name, NormalizedName)
VALUES ('student', 'STUDENT')
ON DUPLICATE KEY UPDATE Name = VALUES(Name);

INSERT INTO user_roles (user_id, role_id)
SELECT legacy.user_id, roles.id
FROM legacy_validator_user_ids legacy
JOIN roles ON roles.role_key = 'student'
ON DUPLICATE KEY UPDATE user_id = VALUES(user_id);

DELETE user_roles
FROM user_roles
JOIN roles ON roles.id = user_roles.role_id AND roles.role_key = 'developer'
JOIN legacy_validator_user_ids legacy ON legacy.user_id = user_roles.user_id;

DELETE identity_user_roles
FROM identity_user_roles
JOIN identity_roles ON identity_roles.Id = identity_user_roles.RoleId
  AND identity_roles.Name = 'developer'
JOIN identity_users ON identity_users.Id = identity_user_roles.UserId
JOIN legacy_validator_user_ids legacy ON legacy.user_id = identity_users.pal_user_id;

INSERT INTO identity_user_roles (UserId, RoleId)
SELECT identity_users.Id, identity_roles.Id
FROM identity_users
JOIN legacy_validator_user_ids legacy ON legacy.user_id = identity_users.pal_user_id
JOIN identity_roles ON identity_roles.Name = 'student'
ON DUPLICATE KEY UPDATE UserId = VALUES(UserId);

DROP TEMPORARY TABLE legacy_validator_user_ids;
DROP TABLE IF EXISTS validator_bootstrap_audits, validator_bootstrap_access;

CREATE TABLE IF NOT EXISTS identity_password_reset_keys (
  identity_user_id BIGINT NOT NULL,
  key_hash BINARY(32) NOT NULL,
  issued_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  expires_at DATETIME(3) NOT NULL,
  PRIMARY KEY (identity_user_id),
  UNIQUE KEY uq_identity_password_reset_key_hash (key_hash),
  KEY idx_identity_password_reset_key_expiry (expires_at),
  CONSTRAINT fk_identity_password_reset_key_user
    FOREIGN KEY (identity_user_id) REFERENCES identity_users (Id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

ALTER TABLE student_profiles
  ADD COLUMN IF NOT EXISTS first_name VARCHAR(80) NULL AFTER user_id,
  ADD COLUMN IF NOT EXISTS last_name VARCHAR(80) NULL AFTER first_name,
  ADD COLUMN IF NOT EXISTS middle_initial CHAR(1) NULL AFTER last_name;

ALTER TABLE student_profiles
  DROP CONSTRAINT chk_student_profiles_grade_level,
  ADD CONSTRAINT chk_student_profiles_grade_level CHECK (grade_level IN (10, 11, 12, 13));

COMMIT;
