-- User-submitted reports, report review, and temporary chat mutes.
-- Apply after schema_v12_chat_resources.sql.
USE palsys;

CREATE TABLE IF NOT EXISTS user_reports (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  reporter_user_id BIGINT UNSIGNED NOT NULL,
  reported_user_id BIGINT UNSIGNED NOT NULL,
  conversation_id BIGINT UNSIGNED NULL,
  message_id BIGINT UNSIGNED NULL,
  offense_code ENUM('harassment', 'inappropriate_content', 'spam', 'threats', 'privacy', 'other') NOT NULL,
  details VARCHAR(1000) NULL,
  status ENUM('open', 'reviewed', 'confirmed', 'dismissed') NOT NULL DEFAULT 'open',
  reviewer_user_id BIGINT UNSIGNED NULL,
  reviewed_at DATETIME(3) NULL,
  created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (id),
  KEY idx_user_reports_status_time (status, created_at),
  KEY idx_user_reports_target_time (reported_user_id, created_at),
  KEY idx_user_reports_reporter_time (reporter_user_id, created_at),
  CONSTRAINT chk_user_reports_different_users CHECK (reporter_user_id <> reported_user_id),
  CONSTRAINT fk_user_reports_reporter
    FOREIGN KEY (reporter_user_id) REFERENCES users (id) ON DELETE RESTRICT,
  CONSTRAINT fk_user_reports_target
    FOREIGN KEY (reported_user_id) REFERENCES users (id) ON DELETE RESTRICT,
  CONSTRAINT fk_user_reports_conversation
    FOREIGN KEY (conversation_id) REFERENCES conversations (id) ON DELETE SET NULL,
  CONSTRAINT fk_user_reports_message
    FOREIGN KEY (message_id) REFERENCES messages (id) ON DELETE SET NULL,
  CONSTRAINT fk_user_reports_reviewer
    FOREIGN KEY (reviewer_user_id) REFERENCES users (id) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS user_chat_mutes (
  user_id BIGINT UNSIGNED NOT NULL,
  muted_by_user_id BIGINT UNSIGNED NOT NULL,
  source_report_id BIGINT UNSIGNED NULL,
  muted_until DATETIME(3) NOT NULL,
  created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (user_id),
  KEY idx_user_chat_mutes_expiration (muted_until),
  CONSTRAINT fk_user_chat_mutes_user
    FOREIGN KEY (user_id) REFERENCES users (id) ON DELETE CASCADE,
  CONSTRAINT fk_user_chat_mutes_actor
    FOREIGN KEY (muted_by_user_id) REFERENCES users (id) ON DELETE RESTRICT,
  CONSTRAINT fk_user_chat_mutes_report
    FOREIGN KEY (source_report_id) REFERENCES user_reports (id) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
