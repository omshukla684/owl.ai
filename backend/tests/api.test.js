import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { createOwlAiServer, createRequestHandler } from '../src/server.js';
import { createConfiguredStore, createMemoryStore, createSupabaseStore } from '../src/store.js';

function createMockAiProxy() {
  return {
    getActiveProviderInfo: () => ({ provider: 'mock', model: 'mock-flash' }),
    async transcribe(_wav, _lang) {
      return { text: 'What is distributed caching?', provider: 'mock', model: 'mock-stt' };
    },
    async streamCompletion({ userPrompt, pngBuffer }, onDelta) {
      onDelta(pngBuffer ? 'Screen solution: Use a hash map.' : `Answer to: ${userPrompt}`);
      return { provider: 'mock', model: 'mock-llm' };
    }
  };
}

test('Owl AI Subscription Backend E2E (Memory Store)', async () => {
  const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), 'owlai-be-'));
  const distDir = path.join(tempDir, 'dist');
  fs.mkdirSync(path.join(distDir, 'Setup'), { recursive: true });
  fs.writeFileSync(path.join(distDir, 'OwlAI-Windows-Setup.zip'), 'PK-STUB');

  const config = {
    port: 0,
    jwtSecret: 'test-secret-123',
    defaultAiProvider: 'mock',
    downloadMacUrl: 'https://github.com/omshukla684/owl.ai/releases/download/latest/OwlAI-macOS.dmg'
  };

  const store = createMemoryStore({
    adminEmail: 'admin@test.local',
    adminPassword: 'AdminPassword1!'
  });
  const server = createOwlAiServer({ store, config, aiProxy: createMockAiProxy(), distDir });
  await new Promise((resolve) => server.listen(0, resolve));
  const port = server.address().port;
  const baseUrl = `http://127.0.0.1:${port}`;

  try {
    const health = await fetch(`${baseUrl}/api/health`).then((r) => r.json());
    assert.equal(health.ok, true);
    assert.equal(health.storage, 'memory');

    const plansRes = await fetch(`${baseUrl}/api/plans`).then((r) => r.json());
    assert.equal(plansRes.plans.length, 3);

    const reg = await fetch(`${baseUrl}/api/auth/register`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email: 'user@test.local', name: 'Test User', password: 'UserPass123' })
    }).then((r) => r.json());

    assert.ok(reg.token);
    assert.equal(reg.subscription.plan_id, 'free');
    assert.equal(reg.subscription.status, 'trialing');

    const adminLogin = await fetch(`${baseUrl}/api/auth/login`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email: 'admin@test.local', password: 'AdminPassword1!' })
    }).then((r) => r.json());
    assert.equal(adminLogin.user.role, 'admin');

    const genKey = await fetch(`${baseUrl}/api/admin/licenses`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${adminLogin.token}`
      },
      body: JSON.stringify({ planId: 'pro', durationDays: 30, maxUses: 1, count: 1 })
    }).then((r) => r.json());

    const licenseCode = genKey.created[0].code;
    assert.ok(licenseCode.startsWith('OWL-PRO-'));

    const redeemed = await fetch(`${baseUrl}/api/subscriptions/redeem`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${reg.token}`
      },
      body: JSON.stringify({ licenseKey: licenseCode })
    }).then((r) => r.json());

    assert.equal(redeemed.subscription.plan_id, 'pro');
    assert.equal(redeemed.subscription.status, 'active');

    const fakeWav = Buffer.alloc(44 + 32000).toString('base64');
    const stt = await fetch(`${baseUrl}/api/ai/transcribe`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${reg.token}`
      },
      body: JSON.stringify({ audioBase64: fakeWav, language: 'en' })
    }).then((r) => r.json());
    assert.equal(stt.text, 'What is distributed caching?');

    const answerSse = await fetch(`${baseUrl}/api/ai/answer`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${reg.token}`
      },
      body: JSON.stringify({ userPrompt: 'What is distributed caching?' })
    }).then((r) => r.text());
    assert.ok(answerSse.includes('Answer to: What is distributed caching?'));

    const screenSse = await fetch(`${baseUrl}/api/ai/analyze-screen`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${reg.token}`
      },
      body: JSON.stringify({ imageBase64: Buffer.from('PNG').toString('base64') })
    }).then((r) => r.text());
    assert.ok(screenSse.includes('Screen solution: Use a hash map.'));

    const me = await fetch(`${baseUrl}/api/auth/me`, {
      headers: { Authorization: `Bearer ${reg.token}` }
    }).then((r) => r.json());
    assert.equal(me.usage.audio_seconds, 1);
    assert.equal(me.usage.ai_requests, 1);
    assert.equal(me.usage.screen_scans, 1);

    await fetch(`${baseUrl}/api/subscriptions/cancel`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${reg.token}` }
    });
    const blocked = await fetch(`${baseUrl}/api/ai/answer`, {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        Authorization: `Bearer ${reg.token}`
      },
      body: JSON.stringify({ userPrompt: 'Should be blocked' })
    });
    assert.equal(blocked.status, 402);

    const dlInfo = await fetch(`${baseUrl}/api/downloads/info`).then((r) => r.json());
    assert.equal(dlInfo.windows.available, true);
    assert.equal(dlInfo.macos.available, true);
  } finally {
    await new Promise((resolve) => server.close(resolve));
    fs.rmSync(tempDir, { recursive: true, force: true });
  }
});

test('SupabaseStore Storage Signed URL & Vercel pre-parsed req.body handler', async () => {
  const originalFetch = globalThis.fetch;
  try {
    globalThis.fetch = async (url) => {
      const s = String(url);
      if (s.includes('/storage/v1/object/list/')) {
        return new Response(JSON.stringify([{ name: 'OwlAI-macOS.dmg', metadata: { size: 12345 } }]), { status: 200 });
      }
      if (s.includes('/storage/v1/object/sign/installers/OwlAI-macOS.dmg')) {
        return new Response(JSON.stringify({ signedURL: '/object/sign/installers/OwlAI-macOS.dmg?token=abc' }), { status: 200 });
      }
      return new Response('[]', { status: 200 });
    };

    const sbStore = createSupabaseStore({
      supabaseUrl: 'https://demo.supabase.co',
      supabaseServiceKey: 'sb-secret-key',
      supabaseStorageBucket: 'installers'
    });

    const objs = await sbStore.listInstallerObjects();
    assert.equal(objs[0].name, 'OwlAI-macOS.dmg');

    const signed = await sbStore.createInstallerSignedUrl('OwlAI-macOS.dmg');
    assert.equal(signed, 'https://demo.supabase.co/storage/v1/object/sign/installers/OwlAI-macOS.dmg?token=abc');
  } finally {
    globalThis.fetch = originalFetch;
  }

  // Test Vercel pre-parsed req.body handling
  const memStore = createMemoryStore();
  const handler = createRequestHandler({ store: memStore, config: { jwtSecret: 'vercel-sec' } });
  let statusCode = 0;
  let bodyOut = '';
  const mockRes = {
    setHeader() {},
    writeHead(code) { statusCode = code; },
    end(txt) { bodyOut = txt || ''; }
  };
  await handler({
    method: 'POST',
    url: '/api/auth/register',
    headers: { host: 'example.vercel.app' },
    body: { email: 'vercel@test.local', name: 'Vercel', password: 'Password123' }
  }, mockRes);
  assert.equal(statusCode, 201);
  assert.ok(JSON.parse(bodyOut).token);

  // Verify createConfiguredStore selection priority
  assert.equal(createConfiguredStore({}).driverName, 'memory');
  assert.equal(createConfiguredStore({ supabaseUrl: 'https://x.supabase.co', supabaseServiceKey: 'k' }).driverName, 'supabase-rest');
  assert.equal(createConfiguredStore({ databaseUrl: 'postgresql://u:p@h:5432/db' }).driverName, 'supabase-postgres-pg');
});
