-- Persist administrator-authored maintenance notices with explicit UTC timing.
-- Apply after schema_v20_session_request_notifications.sql.

CREATE TABLE IF NOT EXISTS maintenance_notices (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  author_user_id BIGINT UNSIGNED NOT NULL,
  message_body VARCHAR(4000) NOT NULL,
  maintenance_at_utc DATETIME(3) NOT NULL,
  expires_at_utc DATETIME(3) NOT NULL,
  published_at_utc DATETIME(3) NOT NULL,
  PRIMARY KEY (id),
  KEY idx_maintenance_notices_active (published_at_utc, expires_at_utc),
  KEY idx_maintenance_notices_schedule (maintenance_at_utc),
  CONSTRAINT fk_maintenance_notices_author
    FOREIGN KEY (author_user_id) REFERENCES users (id) ON DELETE RESTRICT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
