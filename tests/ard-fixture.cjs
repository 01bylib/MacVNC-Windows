// Test-only counterpart to the Windows CNG implementation. No network or user credentials.
const crypto = require('node:crypto');
const readline = require('node:readline');
const assert = require('node:assert/strict');
const io = readline.createInterface({input: process.stdin});
const group = crypto.getDiffieHellman(process.argv[2]);
const pub = group.generateKeys();
const header = Buffer.alloc(4);
header.writeUInt16BE(2, 0);
header.writeUInt16BE(pub.length, 2);
console.log(Buffer.concat([header, group.getPrime(), pub]).toString('base64'));
io.once('line', line => {
  const packet = Buffer.from(line, 'base64');
  assert.equal(packet.length, 128 + pub.length);
  const secret = group.computeSecret(packet.subarray(128));
  const key = crypto.createHash('md5').update(secret).digest();
  const cipher = crypto.createDecipheriv('aes-128-ecb', key, null);
  cipher.setAutoPadding(false);
  const record = Buffer.concat([cipher.update(packet.subarray(0, 128)), cipher.final()]);
  const matches = (offset, fixture) => {
    const expected = Buffer.from(fixture + '\0', 'utf8');
    return record.subarray(offset, offset + expected.length).equals(expected);
  };
  const ok = matches(0, 'dev测试') && matches(64, 'Test-示例12345678!');
  secret.fill(0);
  key.fill(0);
  record.fill(0);
  console.log(ok ? 'OK' : 'FAIL');
  io.close();
  process.exitCode = ok ? 0 : 1;
});
