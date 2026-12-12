const fs = require('node:fs');
const path = require('node:path');
const Database = require('better-sqlite3');
const { DatabaseIntegrityError, validateUserRow } = require('./checker');

const DEFAULT_DATABASE_PATH = path.join(__dirname, 'db', 'sec.db');

function createMeshDb(databasePath = DEFAULT_DATABASE_PATH) {
  const databaseDirectory = path.dirname(databasePath);
  fs.mkdirSync(databaseDirectory, { recursive: true, mode: 0o700 });
  if (path.resolve(databasePath) === path.resolve(DEFAULT_DATABASE_PATH)) {
    fs.chmodSync(databaseDirectory, 0o700);
  }

  const database = new Database(databasePath);
  try {
    fs.chmodSync(databasePath, 0o600);
  } catch (error) {
    database.close();
    throw error;
  }

  database.pragma('journal_mode = WAL');
  database.pragma('foreign_keys = ON');

  const integrity = database.pragma('quick_check', { simple: true });
  if (integrity !== 'ok') {
    database.close();
    throw new DatabaseIntegrityError('SQLite integrity check failed.');
  }

  database.exec(`
    CREATE TABLE IF NOT EXISTS "User" (
      "Id" INTEGER PRIMARY KEY,
      "User" TEXT NOT NULL COLLATE NOCASE UNIQUE,
      "hash" TEXT NOT NULL CHECK ("hash" LIKE '$argon2id$%'),
      "createdon" TEXT NOT NULL
    )
  `);

  const findByUser = database.prepare(
    'SELECT "Id", "User", "hash", "createdon" FROM "User" WHERE "User" = ?'
  );
  const insertUser = database.prepare(
    'INSERT INTO "User" ("User", "hash", "createdon") VALUES (?, ?, ?)'
  );
  const findById = database.prepare(
    'SELECT "Id", "User", "hash", "createdon" FROM "User" WHERE "Id" = ?'
  );

  return {
    createUser(user, hash) {
      const createdon = new Date().toISOString();
      const result = insertUser.run(user, hash, createdon);
      return validateUserRow(findById.get(Number(result.lastInsertRowid)));
    },
    findByUser(user) {
      const row = findByUser.get(user);
      return row ? validateUserRow(row) : null;
    },
    close() {
      database.close();
    }
  };
}

module.exports = { createMeshDb, DEFAULT_DATABASE_PATH };
