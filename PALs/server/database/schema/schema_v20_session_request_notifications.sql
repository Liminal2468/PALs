-- Support learner-controlled request visibility, decline cooldowns, and
-- recipient-scoped notification events. Apply after schema_v19_feedback_downvotes.sql.

ALTER TABLE learning_requests
  MODIFY request_status ENUM(
    'open',
    'claimed',
    'matched',
    'closed',
    'cancelled',
    'archived',
    'deleted'
  ) NOT NULL DEFAULT 'open',
  ADD COLUMN keep_open_after_match BOOLEAN NOT NULL DEFAULT FALSE
    AFTER request_status;

ALTER TABLE match_recommendations
  ADD COLUMN declined_until DATETIME(3) NULL AFTER recommendation_status,
  ADD KEY idx_match_recommendations_declined_until (tutor_user_id, declined_until);

CREATE TABLE user_notifications (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  recipient_user_id BIGINT UNSIGNED NOT NULL,
  actor_user_id BIGINT UNSIGNED NULL,
  event_type VARCHAR(48) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  entity_type VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  entity_id BIGINT UNSIGNED NOT NULL,
  title VARCHAR(120) NOT NULL,
  summary VARCHAR(240) NOT NULL,
  created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  read_at DATETIME(3) NULL,
  PRIMARY KEY (id),
  KEY idx_user_notifications_recipient_read_created
    (recipient_user_id, read_at, created_at),
  KEY idx_user_notifications_entity (entity_type, entity_id, created_at),
  CONSTRAINT fk_user_notifications_recipient
    FOREIGN KEY (recipient_user_id) REFERENCES users (id) ON DELETE CASCADE,
  CONSTRAINT fk_user_notifications_actor
    FOREIGN KEY (actor_user_id) REFERENCES users (id) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
