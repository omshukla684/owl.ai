import { resolveBackendConfig } from '../src/env.js';
import { createRequestHandler } from '../src/server.js';
import { createMemoryStore, createSupabaseStore } from '../src/store.js';

let cachedHandler = null;

function getHandler() {
  if (!cachedHandler) {
    const config = resolveBackendConfig();
    const hasSupabase = Boolean(config.supabaseUrl && config.supabaseServiceKey);
    const store = hasSupabase ? createSupabaseStore(config) : createMemoryStore(config);
    cachedHandler = createRequestHandler({ store, config });
  }
  return cachedHandler;
}

export default async function handler(req, res) {
  return getHandler()(req, res);
}
