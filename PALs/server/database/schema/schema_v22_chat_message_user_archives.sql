-- Keep user-hidden messages available to their conversation partners and PALs admins.
-- Apply after schema_v21_maintenance_notices.sql.

CREATE TABLE IF NOT EXISTS chat_message_user_archives (
  message_id BIGINT UNSIGNED NOT NULL,
  user_id BIGINT UNSIGNED NOT NULL,
  archived_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (message_id, user_id),
  KEY idx_chat_message_user_archives_user_time (user_id, archived_at),
  CONSTRAINT fk_chat_message_user_archives_message
    FOREIGN KEY (message_id) REFERENCES messages (id) ON DELETE CASCADE,
  CONSTRAINT fk_chat_message_user_archives_user
    FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
