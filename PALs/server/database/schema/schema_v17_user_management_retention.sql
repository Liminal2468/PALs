-- Last activity, recoverable account deletion, and one-time MFA challenges.
-- Apply to the selected PALs database after schema_v16_support_ticket_chat.sql.

DELIMITER //
DROP PROCEDURE IF EXISTS apply_schema_v17_user_management_retention//
CREATE PROCEDURE apply_schema_v17_user_management_retention()
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'last_activity_at'
  ) THEN
    ALTER TABLE users ADD COLUMN last_activity_at DATETIME(3) NULL AFTER updated_at;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'deletion_requested_at'
  ) THEN
    ALTER TABLE users ADD COLUMN deletion_requested_at DATETIME(3) NULL AFTER last_activity_at;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'deletion_requested_by_user_id'
  ) THEN
    ALTER TABLE users ADD COLUMN deletion_requested_by_user_id BIGINT UNSIGNED NULL AFTER deletion_requested_at;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'anonymized_at'
  ) THEN
    ALTER TABLE users ADD COLUMN anonymized_at DATETIME(3) NULL AFTER deletion_requested_by_user_id;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND INDEX_NAME = 'idx_users_deletion_retention'
  ) THEN
    ALTER TABLE users ADD KEY idx_users_deletion_retention (account_status, deletion_requested_at, anonymized_at);
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.REFERENTIAL_CONSTRAINTS
    WHERE CONSTRAINT_SCHEMA = DATABASE()
      AND TABLE_NAME = 'users'
      AND CONSTRAINT_NAME = 'fk_users_deletion_actor'
  ) THEN
    ALTER TABLE users
      ADD CONSTRAINT fk_users_deletion_actor
      FOREIGN KEY (deletion_requested_by_user_id) REFERENCES users (id) ON DELETE SET NULL;
  END IF;
END//
CALL apply_schema_v17_user_management_retention()//
DROP PROCEDURE apply_schema_v17_user_management_retention//
DELIMITER ;

CREATE TABLE IF NOT EXISTS user_deletion_challenges (
  token_hash BINARY(32) NOT NULL,
  actor_user_id BIGINT UNSIGNED NOT NULL,
  target_user_id BIGINT UNSIGNED NOT NULL,
  created_at DATETIME(3) NOT NULL,
  expires_at DATETIME(3) NOT NULL,
  PRIMARY KEY (token_hash),
  KEY idx_user_deletion_challenges_target_expiry (target_user_id, expires_at),
  CONSTRAINT fk_user_deletion_challenges_actor
    FOREIGN KEY (actor_user_id) REFERENCES users (id) ON DELETE CASCADE,
  CONSTRAINT fk_user_deletion_challenges_target
    FOREIGN KEY (target_user_id) REFERENCES users (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
