const assert = require('node:assert/strict');
const { mkdtempSync, rmSync } = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { after, before, test } = require('node:test');
const { AtomicHasher } = require('../src/security/atomic');
const { createMeshDb } = require('../src/database/meshdb');
const { createApp } = require('../src/server');

const tempDir = mkdtempSync(path.join(os.tmpdir(), 'g2-auth-'));
const db = createMeshDb(path.join(tempDir, 'sec.db'));
const app = createApp({
  db,
  passwordHasher: new AtomicHasher()
});
let server;
let baseUrl;

before(async () => {
  await new Promise(resolve => {
    server = app.listen(0, '127.0.0.1', resolve);
  });
  baseUrl = `http://127.0.0.1:${server.address().port}`;
});

after(async () => {
  await new Promise((resolve, reject) => {
    server.close(error => error ? reject(error) : resolve());
  });
  db.close();
  rmSync(tempDir, { recursive: true, force: true });
});

async function postJson(route, body) {
  return fetch(`${baseUrl}${route}`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify(body)
  });
}

test('reports API health', async () => {
  const response = await fetch(`${baseUrl}/api/health`);
  assert.equal(response.status, 200);
  assert.deepEqual(await response.json(), { status: 'ready' });
});

test('registers a user without returning or storing the raw password', async () => {
  const password = 'correct horse battery staple';
  const response = await postJson('/api/auth/register', { user: 'student1@sti.edu.ph', password });
  const body = await response.json();

  assert.equal(response.status, 201);
  assert.equal(body.user.User, 'student1@sti.edu.ph');
  assert.equal(Object.hasOwn(body.user, 'hash'), false);

  const stored = db.findByUser('student1@sti.edu.ph');
  assert.match(stored.hash, /^\$argon2id\$/);
  assert.notEqual(stored.hash, password);
});

test('prevents duplicate usernames and rejects malformed inputs', async () => {
  const duplicate = await postJson('/api/auth/register', {
    user: 'STUDENT1@sti.edu.ph',
    password: 'correct horse battery staple'
  });
  const legacyAlias = await postJson('/api/users', {
    user: 'student_2',
    password: 'another strong password'
  });
  const malformed = await postJson('/api/users', {
    user: 'not valid',
    password: 'short'
  });

  assert.equal(duplicate.status, 409);
  assert.equal(legacyAlias.status, 201);
  assert.equal(malformed.status, 400);
});

test('authenticates valid credentials and rejects invalid credentials generically', async () => {
  const valid = await postJson('/api/auth/login', {
    user: 'student1@sti.edu.ph',
    password: 'correct horse battery staple'
  });
  const invalid = await postJson('/api/auth/login', {
    user: 'missing_user',
    password: 'incorrect password value'
  });

  assert.equal(valid.status, 200);
  assert.equal((await valid.json()).user.User, 'student1@sti.edu.ph');
  assert.equal(invalid.status, 401);
  assert.deepEqual(await invalid.json(), { error: 'Invalid user or password.' });
});

test('rate limits repeated account-creation attempts', async () => {
  const limitedApp = createApp({ db, passwordHasher: new AtomicHasher() });
  const limitedServer = await new Promise(resolve => {
    const listener = limitedApp.listen(0, '127.0.0.1', () => resolve(listener));
  });
  const url = `http://127.0.0.1:${limitedServer.address().port}/api/auth/register`;

  try {
    const responses = [];
    for (let attempt = 0; attempt < 6; attempt += 1) {
      responses.push(await fetch(url, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ user: 'x', password: 'short' })
      }));
    }

    assert.deepEqual(responses.map(response => response.status), [400, 400, 400, 400, 400, 429]);
  } finally {
    await new Promise((resolve, reject) => {
      limitedServer.close(error => error ? reject(error) : resolve());
    });
  }
});
