const { randomBytes } = require('node:crypto');
const argon2 = require('argon2');

const HASH_OPTIONS = Object.freeze({
  type: argon2.argon2id,
  memoryCost: 65_536,
  timeCost: 3,
  parallelism: 1,
  hashLength: 32
});

class AtomicHasher {
  async hash(password) {
    return argon2.hash(password, {
      ...HASH_OPTIONS,
      salt: randomBytes(16)
    });
  }

  async verify(encodedHash, password) {
    return argon2.verify(encodedHash, password, { type: argon2.argon2id });
  }
}

module.exports = { AtomicHasher };
