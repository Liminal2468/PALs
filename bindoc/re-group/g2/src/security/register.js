const {
  InputValidationError,
  normalizeUser,
  publicUser,
  validatePassword
} = require('../database/checker');

function createRegistrationHandler({ db, hasher }) {
  return async function register(req, res, next) {
    try {
      const user = normalizeUser(req.body?.user);
      const password = validatePassword(req.body?.password);
      const hash = await hasher.hash(password);
      const row = db.createUser(user, hash);
      return res.status(201).json({ user: publicUser(row) });
    } catch (error) {
      if (error instanceof InputValidationError) {
        return res.status(400).json({ error: error.message });
      }
      if (error.code === 'SQLITE_CONSTRAINT_UNIQUE') {
        return res.status(409).json({ error: 'User already exists.' });
      }
      return next(error);
    }
  };
}

module.exports = { createRegistrationHandler };
