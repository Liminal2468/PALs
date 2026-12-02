-- Chat audit, reactions, system announcements, and user-owned resource files.
-- Apply after schema_v1.sql through schema_v11_chat.sql.
USE palsys;

DELIMITER //
DROP PROCEDURE IF EXISTS apply_schema_v12_chat_resources//
CREATE PROCEDURE apply_schema_v12_chat_resources()
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'resources' AND COLUMN_NAME = 'status'
  ) THEN
    ALTER TABLE resources
      ADD COLUMN status VARCHAR(10) NOT NULL DEFAULT 'active' AFTER moderation_status;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'resources' AND COLUMN_NAME = 'file_storage_key'
  ) THEN
    ALTER TABLE resources ADD COLUMN file_storage_key VARCHAR(190) NULL AFTER resource_url;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'resources' AND COLUMN_NAME = 'original_file_name'
  ) THEN
    ALTER TABLE resources ADD COLUMN original_file_name VARCHAR(255) NULL AFTER file_storage_key;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'resources' AND COLUMN_NAME = 'content_type'
  ) THEN
    ALTER TABLE resources ADD COLUMN content_type VARCHAR(127) NULL AFTER original_file_name;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'resources' AND COLUMN_NAME = 'file_size_bytes'
  ) THEN
    ALTER TABLE resources ADD COLUMN file_size_bytes BIGINT UNSIGNED NULL AFTER content_type;
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'resources' AND INDEX_NAME = 'idx_resources_owner_lifecycle'
  ) THEN
    ALTER TABLE resources ADD KEY idx_resources_owner_lifecycle (owner_user_id, status, created_at);
  END IF;
END//
CALL apply_schema_v12_chat_resources()//
DROP PROCEDURE apply_schema_v12_chat_resources//
DELIMITER ;

CREATE TABLE IF NOT EXISTS chat_message_reactions (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  message_id BIGINT UNSIGNED NOT NULL,
  user_id BIGINT UNSIGNED NOT NULL,
  reaction VARCHAR(24) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (id),
  UNIQUE KEY uq_chat_reaction_message_user (message_id, user_id),
  KEY idx_chat_reactions_message (message_id, created_at),
  CONSTRAINT fk_chat_reactions_message
    FOREIGN KEY (message_id) REFERENCES messages (id) ON DELETE CASCADE,
  CONSTRAINT fk_chat_reactions_user
    FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS chat_moderation_violations (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  user_id BIGINT UNSIGNED NOT NULL,
  conversation_id BIGINT UNSIGNED NOT NULL,
  peer_user_id BIGINT UNSIGNED NOT NULL,
  trigger_code VARCHAR(40) NOT NULL,
  created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (id),
  KEY idx_chat_violations_time (created_at),
  KEY idx_chat_violations_user_time (user_id, created_at),
  KEY idx_chat_violations_conversation_time (conversation_id, created_at),
  CONSTRAINT fk_chat_violations_user
    FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE RESTRICT,
  CONSTRAINT fk_chat_violations_conversation
    FOREIGN KEY (conversation_id) REFERENCES conversations (id) ON DELETE CASCADE,
  CONSTRAINT fk_chat_violations_peer
    FOREIGN KEY (peer_user_id) REFERENCES users (id) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS chat_api_call_logs (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  account_user_id BIGINT UNSIGNED NULL,
  conversation_id BIGINT UNSIGNED NULL,
  http_method VARCHAR(8) NOT NULL,
  route VARCHAR(160) NOT NULL,
  response_status SMALLINT UNSIGNED NOT NULL,
  rate_limited BOOLEAN NOT NULL DEFAULT FALSE,
  duration_ms INT UNSIGNED NOT NULL DEFAULT 0,
  created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (id),
  KEY idx_chat_api_calls_time (created_at),
  KEY idx_chat_api_calls_account_time (account_user_id, created_at),
  KEY idx_chat_api_calls_conversation_time (conversation_id, created_at),
  CONSTRAINT fk_chat_api_calls_account
    FOREIGN KEY (account_user_id) REFERENCES users (id) ON DELETE SET NULL,
  CONSTRAINT fk_chat_api_calls_conversation
    FOREIGN KEY (conversation_id) REFERENCES conversations (id) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS system_announcements (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  author_user_id BIGINT UNSIGNED NOT NULL,
  title VARCHAR(160) NOT NULL,
  message_body TEXT NOT NULL,
  audience_role ENUM('all_learners', 'student', 'tutor', 'tutee') NOT NULL DEFAULT 'all_learners',
  status ENUM('published', 'archived') NOT NULL DEFAULT 'published',
  published_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  updated_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3),
  PRIMARY KEY (id),
  KEY idx_system_announcements_audience (status, audience_role, published_at),
  CONSTRAINT fk_system_announcements_author
    FOREIGN KEY (author_user_id) REFERENCES users (id) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
