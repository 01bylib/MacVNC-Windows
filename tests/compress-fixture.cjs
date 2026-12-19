// Encode one synthetic desktop rectangle, matching the Z_SYNC_FLUSH boundary in RFB.
// No access to the live desktop or network. Input is the rendered sample in Benchmark.cs.
const zlib = require('node:zlib');
const input = [];
process.stdin.on('data', chunk => input.push(chunk));
process.stdin.on('end', () => {
  const compressed = zlib.deflateSync(Buffer.concat(input), {
    level: 1,
    finishFlush: zlib.constants.Z_SYNC_FLUSH
  });
  const length = Buffer.alloc(4);
  length.writeUInt32BE(compressed.length);
  process.stdout.write(length);
  process.stdout.write(compressed);
});
