const express = require('express');
const { rateLimit } = require('express-rate-limit');
const hasher = require('./security/hash');
const { createPasswordAuth } = require('./security/auth');
const { createRegistrationHandler } = require('./security/register');
const { createMeshDb } = require('./database/meshdb');

function createApp({ db, passwordHasher = hasher }) {
  const app = express();
  const requirePassword = createPasswordAuth({ db, hasher: passwordHasher });
  const registerUser = createRegistrationHandler({ db, hasher: passwordHasher });
  const registrationLimiter = rateLimit({
    windowMs: 60_000,
    limit: 5,
    standardHeaders: 'draft-8',
    legacyHeaders: false,
    message: { error: 'Too many registration attempts. Try again later.' }
  });
  app.disable('x-powered-by');
  app.use(express.json({ limit: '4kb', strict: true }));

  app.use('/api/auth/login', rateLimit({
    windowMs: 15 * 60_000,
    limit: 10,
    standardHeaders: 'draft-8',
    legacyHeaders: false,
    message: { error: 'Too many login attempts. Try again later.' }
  }));

  app.get('/api/health', (_req, res) => {
    res.json({ status: 'ready' });
  });

  app.post('/api/auth/register', registrationLimiter, registerUser);
  app.post('/api/users', registrationLimiter, registerUser);

  app.post('/api/auth/login', requirePassword, (req, res) => {
    res.json({ user: req.authenticatedUser });
  });

  app.use((error, _req, res, _next) => {
    if (error instanceof SyntaxError && Object.hasOwn(error, 'body')) {
      return res.status(400).json({ error: 'Malformed JSON request.' });
    }
    if (error.status === 413) {
      return res.status(413).json({ error: 'Request body is too large.' });
    }
    console.error('Request failed:', { name: error.name, code: error.code });
    return res.status(500).json({ error: 'Internal server error.' });
  });

  return app;
}

function start() {
  const port = Number(process.env.PORT || 3000);
  if (!Number.isInteger(port) || port < 1 || port > 65_535) {
    throw new Error('PORT must be an integer from 1 to 65535.');
  }

  const db = createMeshDb(process.env.SEC_DB_PATH);
  const app = createApp({ db });
  const server = app.listen(port, process.env.HOST || '127.0.0.1', () => {
    console.log(`G2 password API listening on ${server.address().address}:${port}`);
  });

  function shutdown() {
    server.close(() => {
      db.close();
      process.exit(0);
    });
  }

  process.once('SIGINT', shutdown);
  process.once('SIGTERM', shutdown);
}

if (require.main === module) {
  start();
}

module.exports = { createApp, start };
