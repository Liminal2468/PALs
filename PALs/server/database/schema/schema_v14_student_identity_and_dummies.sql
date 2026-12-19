-- School ID backfill and short-lived validation accounts.
-- Apply after schema_v13_user_reports.sql with a migration administrator.
USE palsys;

DELIMITER //
DROP PROCEDURE IF EXISTS apply_schema_v14_student_identity_and_dummies//
CREATE PROCEDURE apply_schema_v14_student_identity_and_dummies()
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'school_id'
  ) THEN
    ALTER TABLE users ADD COLUMN school_id CHAR(11) NULL AFTER display_name;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'is_dummy'
  ) THEN
    ALTER TABLE users ADD COLUMN is_dummy BOOLEAN NOT NULL DEFAULT FALSE AFTER school_id;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND COLUMN_NAME = 'dummy_expires_at'
  ) THEN
    ALTER TABLE users ADD COLUMN dummy_expires_at DATETIME(3) NULL AFTER is_dummy;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'users' AND INDEX_NAME = 'uq_users_school_id'
  ) THEN
    ALTER TABLE users ADD UNIQUE KEY uq_users_school_id (school_id);
  END IF;
END//
CALL apply_schema_v14_student_identity_and_dummies()//
DROP PROCEDURE apply_schema_v14_student_identity_and_dummies//
DELIMITER ;

UPDATE users
SET school_id = CONCAT(
  '02000',
  SUBSTRING_INDEX(SUBSTRING_INDEX(LOWER(email), '@', 1), '.', -1)
)
WHERE school_id IS NULL
  AND LOWER(email) REGEXP '^[a-z]+([-_][a-z]+)*[.][0-9]{6}@cubao[.]sti[.]edu[.]ph$';

-- Only replace the exact old generated name for simple surnames. Edited names
-- and compound surnames remain unchanged rather than being guessed at.
UPDATE users
SET display_name = CONCAT(
  UPPER(LEFT(SUBSTRING_INDEX(email, '.', 1), 1)),
  SUBSTRING(SUBSTRING_INDEX(email, '.', 1), 2)
)
WHERE LOWER(email) REGEXP '^[a-z]+[.][0-9]{6}@cubao[.]sti[.]edu[.]ph$'
  AND BINARY display_name = BINARY CONCAT(
    UPPER(LEFT(SUBSTRING_INDEX(email, '.', 1), 1)),
    SUBSTRING(SUBSTRING_INDEX(email, '.', 1), 2),
    ' ',
    SUBSTRING_INDEX(SUBSTRING_INDEX(email, '@', 1), '.', -1)
  );
