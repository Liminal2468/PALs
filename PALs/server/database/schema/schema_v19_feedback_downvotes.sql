ALTER TABLE feedback_votes
  ADD COLUMN vote_type ENUM('up', 'down') NOT NULL DEFAULT 'up' AFTER voter_user_id;
