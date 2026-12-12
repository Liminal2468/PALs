const { randomBytes } = require('node:crypto');
const {
  InputValidationError,
  publicUser,
  validateCredentials
} = require('../database/checker');

function createPasswordAuth({ db, hasher }) {
  const dummyHash = hasher.hash(randomBytes(32).toString('hex'));

  return async function passwordAuth(req, res, next) {
    let credentials;
    try {
      credentials = validateCredentials(req.body);
    } catch (error) {
      if (error instanceof InputValidationError) {
        return res.status(400).json({ error: error.message });
      }
      return next(error);
    }

    try {
      const row = db.findByUser(credentials.user);
      const hash = row ? row.hash : await dummyHash;
      const validPassword = await hasher.verify(hash, credentials.password);
      if (!row || !validPassword) {
        return res.status(401).json({ error: 'Invalid user or password.' });
      }

      req.authenticatedUser = publicUser(row);
      return next();
    } catch (error) {
      return next(error);
    }
  };
}

module.exports = { createPasswordAuth };
