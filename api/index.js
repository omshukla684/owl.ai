import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { resolveBackendConfig } from '../backend/src/env.js';
import { createRequestHandler } from '../backend/src/server.js';
import { createMemoryStore, createSupabaseStore } from '../backend/src/store.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, '..');

let cachedHandler = null;

function getHandler() {
  if (!cachedHandler) {
    const config = resolveBackendConfig();
    const hasSupabase = Boolean(config.supabaseUrl && config.supabaseServiceKey);
    const store = hasSupabase ? createSupabaseStore(config) : createMemoryStore(config);
    cachedHandler = createRequestHandler({
      store,
      config,
      distDir: path.join(repoRoot, 'dist')
    });
  }
  return cachedHandler;
}

export default async function handler(req, res) {
  return getHandler()(req, res);
}
