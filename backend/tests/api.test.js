import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { createDatabase } from '../src/db.js';
import { createOwlAiServer } from '../src/server.js';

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

test('Owl AI Subscription Backend E2E', async () => {
  const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), 'owlai-be-'));
  const dbPath = path.join(tempDir, 'test.db');
  const distDir = path.join(tempDir, 'dist');
  fs.mkdirSync(path.join(distDir, 'Setup'), { recursive: true });
  fs.writeFileSync(path.join(distDir, 'OwlAI-Windows-Setup.zip'), 'PK-STUB');

  const config = {
    port: 0,
    jwtSecret: 'test-secret-123',
    defaultAiProvider: 'mock',
    downloadMacUrl: 'https://github.com/omshukla684/owl.ai/actions'
  };

  const db = createDatabase(dbPath, {
    adminEmail: 'admin@test.local',
    adminPassword: 'AdminPassword1!'
  });
  const server = createOwlAiServer({ db, config, aiProxy: createMockAiProxy(), distDir });
  await new Promise((resolve) => server.listen(0, resolve));
  const port = server.address().port;
  const baseUrl = `http://127.0.0.1:${port}`;

  try {
    // 1. Health & Plans
    const health = await fetch(`${baseUrl}/api/health`).then((r) => r.json());
    assert.equal(health.ok, true);

    const plansRes = await fetch(`${baseUrl}/api/plans`).then((r) => r.json());
    assert.equal(plansRes.plans.length, 3);

    // 2. Register user -> gets 14-day Free Trial
    const reg = await fetch(`${baseUrl}/api/auth/register`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email: 'user@test.local', name: 'Test User', password: 'UserPass123' })
    }).then((r) => r.json());

    assert.ok(reg.token);
    assert.equal(reg.subscription.plan_id, 'free');
    assert.equal(reg.subscription.status, 'trialing');

    // 3. Admin login + generate Pro license key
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

    // 4. User redeems license key -> upgraded to Owl Pro active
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

    // 5. Managed AI Transcribe, Answer SSE, and Screen Analysis SSE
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

    // 6. Verify usage counters incremented
    const me = await fetch(`${baseUrl}/api/auth/me`, {
      headers: { Authorization: `Bearer ${reg.token}` }
    }).then((r) => r.json());
    assert.equal(me.usage.audio_seconds, 1);
    assert.equal(me.usage.ai_requests, 1);
    assert.equal(me.usage.screen_scans, 1);

    // 7. Canceled subscription blocks AI proxy with 402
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

    // 8. Installer download info & Windows file download
    const dlInfo = await fetch(`${baseUrl}/api/downloads/info`).then((r) => r.json());
    assert.equal(dlInfo.windows.available, true);
    assert.equal(dlInfo.macos.available, true);
  } finally {
    await new Promise((resolve) => server.close(resolve));
    db.close();
    fs.rmSync(tempDir, { recursive: true, force: true });
  }
});

