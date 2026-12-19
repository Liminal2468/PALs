-- Consolidate repeated local-school accounts, then prevent future duplicates.
-- Run against the active PALs database after all earlier schema migrations.
USE palsys;

DELIMITER //
DROP PROCEDURE IF EXISTS consolidate_duplicate_pal_users//
CREATE PROCEDURE consolidate_duplicate_pal_users()
BEGIN
  DECLARE finished BOOLEAN DEFAULT FALSE;
  DECLARE child_table VARCHAR(64);
  DECLARE child_column VARCHAR(64);
  DECLARE merge_cursor CURSOR FOR
    SELECT TABLE_NAME, COLUMN_NAME
    FROM information_schema.KEY_COLUMN_USAGE
    WHERE TABLE_SCHEMA = DATABASE()
      AND REFERENCED_TABLE_SCHEMA = DATABASE()
      AND REFERENCED_TABLE_NAME = 'users'
      AND NOT (TABLE_NAME = 'user_roles' AND COLUMN_NAME = 'user_id')
    ORDER BY TABLE_NAME, COLUMN_NAME;
  DECLARE CONTINUE HANDLER FOR NOT FOUND SET finished = TRUE;
  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    RESIGNAL;
  END;

  DROP TEMPORARY TABLE IF EXISTS pals_user_email_merge;
  CREATE TEMPORARY TABLE pals_user_email_merge (
    duplicate_id BIGINT UNSIGNED NOT NULL PRIMARY KEY,
    canonical_id BIGINT UNSIGNED NOT NULL
  ) ENGINE=InnoDB;

  INSERT INTO pals_user_email_merge (duplicate_id, canonical_id)
  SELECT ranked.duplicate_id, ranked.canonical_id
  FROM (
    SELECT u.id AS duplicate_id,
           FIRST_VALUE(u.id) OVER (
             PARTITION BY LOWER(TRIM(u.email))
             ORDER BY (identity_user.pal_user_id IS NOT NULL) DESC, u.id
           ) AS canonical_id
    FROM users u
    LEFT JOIN identity_users identity_user ON identity_user.pal_user_id = u.id
    WHERE u.email IS NOT NULL
  ) ranked
  WHERE ranked.duplicate_id <> ranked.canonical_id;

  IF EXISTS (
    SELECT 1
    FROM pals_user_email_merge merged
    JOIN users duplicate_user ON duplicate_user.id = merged.duplicate_id
    JOIN users canonical_user ON canonical_user.id = merged.canonical_id
    WHERE duplicate_user.account_status <> canonical_user.account_status
  ) THEN
    SIGNAL SQLSTATE '45000'
      SET MESSAGE_TEXT = 'Duplicate users have different account statuses; reconcile them manually.';
  END IF;

  IF EXISTS (
    SELECT 1
    FROM pals_user_email_merge merged
    JOIN user_roles role_assignment ON role_assignment.user_id = merged.duplicate_id
    JOIN roles role_type ON role_type.id = role_assignment.role_id
    WHERE role_type.role_key IN ('admin', 'developer')
  ) THEN
    SIGNAL SQLSTATE '45000'
      SET MESSAGE_TEXT = 'A duplicate has a privileged role; reconcile it manually.';
  END IF;

  START TRANSACTION;

  INSERT INTO user_roles (user_id, role_id, assigned_by_user_id, assigned_at)
  SELECT merged.canonical_id, role_assignment.role_id,
         role_assignment.assigned_by_user_id, role_assignment.assigned_at
  FROM user_roles role_assignment
  JOIN pals_user_email_merge merged ON merged.duplicate_id = role_assignment.user_id
  ON DUPLICATE KEY UPDATE
    assigned_by_user_id = COALESCE(user_roles.assigned_by_user_id, VALUES(assigned_by_user_id)),
    assigned_at = LEAST(user_roles.assigned_at, VALUES(assigned_at));

  DELETE role_assignment
  FROM user_roles role_assignment
  JOIN pals_user_email_merge merged ON merged.duplicate_id = role_assignment.user_id;

  OPEN merge_cursor;
  merge_references: LOOP
    FETCH merge_cursor INTO child_table, child_column;
    IF finished THEN
      LEAVE merge_references;
    END IF;

    SET @merge_sql = CONCAT(
      'UPDATE `', REPLACE(child_table, '`', '``'), '` AS child ',
      'JOIN pals_user_email_merge AS merged ON child.`',
      REPLACE(child_column, '`', '``'),
      '` = merged.duplicate_id ',
      'SET child.`', REPLACE(child_column, '`', '``'), '` = merged.canonical_id'
    );
    PREPARE merge_statement FROM @merge_sql;
    EXECUTE merge_statement;
    DEALLOCATE PREPARE merge_statement;
  END LOOP;
  CLOSE merge_cursor;

  UPDATE identity_users identity_user
  JOIN pals_user_email_merge merged ON merged.duplicate_id = identity_user.pal_user_id
  SET identity_user.pal_user_id = merged.canonical_id;

  UPDATE web_sessions session_record
  JOIN pals_user_email_merge merged
    ON CAST(JSON_UNQUOTE(JSON_EXTRACT(session_record.session_data, '$.Id')) AS UNSIGNED) = merged.duplicate_id
  SET session_record.session_data = JSON_SET(
    session_record.session_data, '$.Id', merged.canonical_id);

  DELETE duplicate_user
  FROM users duplicate_user
  JOIN pals_user_email_merge merged ON merged.duplicate_id = duplicate_user.id;

  UPDATE users SET email = LOWER(TRIM(email));

  COMMIT;
  DROP TEMPORARY TABLE pals_user_email_merge;
END//

DROP PROCEDURE IF EXISTS ensure_unique_pal_user_emails//
CREATE PROCEDURE ensure_unique_pal_user_emails()
BEGIN
  IF NOT EXISTS (
    SELECT 1
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'users'
      AND INDEX_NAME = 'uq_users_email'
  ) THEN
    ALTER TABLE users ADD UNIQUE KEY uq_users_email (email);
  END IF;
END//
DELIMITER ;

CALL consolidate_duplicate_pal_users();
CALL ensure_unique_pal_user_emails();
DROP PROCEDURE consolidate_duplicate_pal_users;
DROP PROCEDURE ensure_unique_pal_user_emails;
