const USER_PATTERN = /^[a-zA-Z0-9._-]{3,32}$/;
const EMAIL_PATTERN = /^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}$/;
const ARGON2ID_HASH_PATTERN = /^\$argon2id\$v=\d+\$m=\d+,t=\d+,p=\d+\$/;
const MAX_PASSWORD_BYTES = 1024;
const MIN_PASSWORD_BYTES = 12;

class InputValidationError extends Error {
  constructor(message) {
    super(message);
    this.name = 'InputValidationError';
  }
}

class DatabaseIntegrityError extends Error {
  constructor(message) {
    super(message);
    this.name = 'DatabaseIntegrityError';
  }
}

function normalizeUser(value) {
  if (typeof value !== 'string') {
    throw new InputValidationError('User must be a string.');
  }

  const user = value.normalize('NFKC').trim();
  if (!USER_PATTERN.test(user) && !(user.length <= 254 && EMAIL_PATTERN.test(user))) {
    throw new InputValidationError('User must be a valid username or email address.');
  }

  return user;
}

function validatePassword(value) {
  if (typeof value !== 'string') {
    throw new InputValidationError('Password must be a string.');
  }

  const byteLength = Buffer.byteLength(value, 'utf8');
  if (byteLength < MIN_PASSWORD_BYTES || byteLength > MAX_PASSWORD_BYTES) {
    throw new InputValidationError(`Password must be ${MIN_PASSWORD_BYTES}-${MAX_PASSWORD_BYTES} UTF-8 bytes.`);
  }

  return value;
}

function validateCredentials(body) {
  if (!body || typeof body !== 'object' || Array.isArray(body)) {
    throw new InputValidationError('A JSON object is required.');
  }

  return {
    user: normalizeUser(body.user),
    password: validatePassword(body.password)
  };
}

function validateUserRow(row) {
  if (!row || !Number.isSafeInteger(row.Id) || row.Id < 1 ||
      typeof row.User !== 'string' || typeof row.hash !== 'string' ||
      !ARGON2ID_HASH_PATTERN.test(row.hash) ||
      typeof row.createdon !== 'string' ||
      Number.isNaN(Date.parse(row.createdon))) {
    throw new DatabaseIntegrityError('The user record is malformed.');
  }

  return row;
}

function publicUser(row) {
  const validRow = validateUserRow(row);
  return {
    Id: validRow.Id,
    User: validRow.User,
    createdon: validRow.createdon
  };
}

module.exports = {
  DatabaseIntegrityError,
  InputValidationError,
  normalizeUser,
  publicUser,
  validateCredentials,
  validatePassword,
  validateUserRow
};
