import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { resolveBackendConfig } from './env.js';
import { createOwlAiServer } from './server.js';
import { createMemoryStore, createSupabaseStore } from './store.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const backendRoot = path.resolve(__dirname, '..');
const repoRoot = path.resolve(backendRoot, '..');

const config = resolveBackendConfig();
const hasSupabase = Boolean(config.supabaseUrl && config.supabaseServiceKey);
const store = hasSupabase ? createSupabaseStore(config) : createMemoryStore(config);

const server = createOwlAiServer({
  store,
  config,
  distDir: path.join(repoRoot, 'dist')
});

server.listen(config.port, () => {
  console.log(`Owl AI Backend running on http://localhost:${config.port} (storage: ${store.driverName})`);
});
