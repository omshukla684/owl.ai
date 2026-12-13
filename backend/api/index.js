import { resolveBackendConfig } from '../src/env.js';
import { createRequestHandler } from '../src/server.js';
import { createConfiguredStore } from '../src/store.js';

let cachedHandler = null;

function getHandler() {
  if (!cachedHandler) {
    const config = resolveBackendConfig();
    const store = createConfiguredStore(config);
    cachedHandler = createRequestHandler({ store, config });
  }
  return cachedHandler;
}

export default async function handler(req, res) {
  return getHandler()(req, res);
}
