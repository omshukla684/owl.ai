import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { createOwlAiServer } from '../../backend/src/server.js';
import { createMemoryStore } from '../../backend/src/store.js';
import { createFrontendServer } from '../server.js';

test('Frontend portal serves assets and proxies /api to backend', async () => {
  const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), 'owlai-fe-'));
  const store = createMemoryStore();
  const backend = createOwlAiServer({ store, config: { jwtSecret: 'fe-test' }, distDir: tempDir });
  await new Promise((r) => backend.listen(0, r));
  const bePort = backend.address().port;

  const frontend = createFrontendServer({ backendUrl: `http://127.0.0.1:${bePort}` });
  await new Promise((r) => frontend.listen(0, r));
  const fePort = frontend.address().port;
  const feUrl = `http://127.0.0.1:${fePort}`;

  try {
    const html = await fetch(feUrl).then((r) => r.text());
    assert.ok(html.includes('OWL AI'));
    assert.ok(html.includes('My Subscription'));

    const cfg = await fetch(`${feUrl}/portal-config.js`).then((r) => r.text());
    assert.ok(cfg.includes('OWLAI_API_BASE'));

    const js = await fetch(`${feUrl}/portal.js`).then((r) => r.text());
    assert.ok(js.includes('/api/subscriptions/redeem'));

    const plans = await fetch(`${feUrl}/api/plans`).then((r) => r.json());
    assert.equal(plans.plans.length, 3);
  } finally {
    await new Promise((r) => frontend.close(r));
    await new Promise((r) => backend.close(r));
    fs.rmSync(tempDir, { recursive: true, force: true });
  }
});
