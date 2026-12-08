-- Link study sessions to persistent conversations and add idempotent message IDs.
-- Apply after schema_v1 through schema_v10 using a migration administrator.
USE palsys;

-- schema_v1 normally creates this table; ensure it also exists on partial installs.
CREATE TABLE IF NOT EXISTS messages (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  client_message_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NULL,
  conversation_id BIGINT UNSIGNED NOT NULL,
  sender_user_id BIGINT UNSIGNED NOT NULL,
  message_body TEXT NOT NULL,
  moderation_status ENUM('pending', 'visible', 'flagged', 'removed') NOT NULL DEFAULT 'pending',
  sent_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  edited_at DATETIME(3) NULL,
  PRIMARY KEY (id),
  UNIQUE KEY uq_messages_client_id (conversation_id, sender_user_id, client_message_id),
  KEY idx_messages_conversation_time (conversation_id, sent_at),
  KEY idx_messages_sender_time (sender_user_id, sent_at),
  CONSTRAINT fk_messages_conversation
    FOREIGN KEY (conversation_id) REFERENCES conversations (id) ON DELETE CASCADE,
  CONSTRAINT fk_messages_sender
    FOREIGN KEY (sender_user_id) REFERENCES users (id) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

DELIMITER //
DROP PROCEDURE IF EXISTS apply_chat_schema_v11//
CREATE PROCEDURE apply_chat_schema_v11()
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'conversations'
      AND COLUMN_NAME = 'study_session_id'
  ) THEN
    ALTER TABLE conversations
      ADD COLUMN study_session_id BIGINT UNSIGNED NULL AFTER id;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'conversations'
      AND INDEX_NAME = 'uq_conversations_study_session'
  ) THEN
    ALTER TABLE conversations
      ADD UNIQUE KEY uq_conversations_study_session (study_session_id);
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.REFERENTIAL_CONSTRAINTS
    WHERE CONSTRAINT_SCHEMA = DATABASE()
      AND TABLE_NAME = 'conversations'
      AND CONSTRAINT_NAME = 'fk_conversations_study_session'
  ) THEN
    ALTER TABLE conversations
      ADD CONSTRAINT fk_conversations_study_session
      FOREIGN KEY (study_session_id) REFERENCES study_sessions (id)
      ON DELETE CASCADE;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'messages'
      AND COLUMN_NAME = 'client_message_id'
  ) THEN
    ALTER TABLE messages
      ADD COLUMN client_message_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NULL AFTER id;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'messages'
      AND INDEX_NAME = 'uq_messages_client_id'
  ) THEN
    ALTER TABLE messages
      ADD UNIQUE KEY uq_messages_client_id
      (conversation_id, sender_user_id, client_message_id);
  END IF;

  INSERT IGNORE INTO conversations
      (conversation_type, created_by_user_id, study_session_id, created_at)
  SELECT
      CASE WHEN ss.session_type = 'group' THEN 'study_group' ELSE 'one_to_one' END,
      ss.created_by_user_id,
      ss.id,
      ss.created_at
  FROM study_sessions ss
  WHERE NOT EXISTS (
      SELECT 1 FROM conversations c WHERE c.study_session_id = ss.id
  );

  INSERT IGNORE INTO conversation_members (conversation_id, user_id, joined_at)
  SELECT c.id, sp.user_id, COALESCE(sp.joined_at, ss.created_at)
  FROM conversations c
  JOIN study_sessions ss ON ss.id = c.study_session_id
  JOIN session_participants sp ON sp.study_session_id = ss.id
  WHERE sp.participation_status IN ('invited', 'accepted');
END//

CALL apply_chat_schema_v11()//
DROP PROCEDURE apply_chat_schema_v11//
DELIMITER ;
