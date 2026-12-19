-- Add staff assignment and threaded replies to learner support tickets.

ALTER TABLE support_tickets
  ADD COLUMN IF NOT EXISTS assigned_user_id BIGINT UNSIGNED NULL AFTER requester_user_id;

SET @add_support_assignment_fk = IF(
  EXISTS (
    SELECT 1
    FROM information_schema.KEY_COLUMN_USAGE
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'support_tickets'
      AND COLUMN_NAME = 'assigned_user_id'
      AND REFERENCED_TABLE_NAME = 'users'
      AND REFERENCED_COLUMN_NAME = 'id'
  ),
  'SELECT 1',
  'ALTER TABLE support_tickets
     ADD CONSTRAINT fk_support_tickets_assigned_user
       FOREIGN KEY (assigned_user_id) REFERENCES users (id) ON DELETE SET NULL'
);
PREPARE add_support_assignment_fk FROM @add_support_assignment_fk;
EXECUTE add_support_assignment_fk;
DEALLOCATE PREPARE add_support_assignment_fk;

CREATE TABLE IF NOT EXISTS support_ticket_messages (
  id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
  ticket_id BIGINT UNSIGNED NOT NULL,
  sender_user_id BIGINT UNSIGNED NOT NULL,
  message_body VARCHAR(4000) NOT NULL,
  created_at DATETIME(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  PRIMARY KEY (id),
  KEY idx_support_ticket_messages_thread (ticket_id, created_at, id),
  CONSTRAINT fk_support_ticket_messages_ticket
    FOREIGN KEY (ticket_id) REFERENCES support_tickets (id) ON DELETE CASCADE,
  CONSTRAINT fk_support_ticket_messages_sender
    FOREIGN KEY (sender_user_id) REFERENCES users (id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
