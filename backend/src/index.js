import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createDatabase } from './db.js';
import { resolveBackendConfig } from './env.js';
import { createOwlAiServer } from './server.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const backendRoot = path.resolve(__dirname, '..');
const repoRoot = path.resolve(backendRoot, '..');

const config = resolveBackendConfig();
const db = createDatabase(path.join(backendRoot, 'data', 'owlai.db'));
const server = createOwlAiServer({
  db,
  config,
  distDir: path.join(repoRoot, 'dist')
});

server.listen(config.port, () => {
  console.log(`Owl AI Subscription Backend running on http://localhost:${config.port}`);
});

