import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { signToken, verifyToken } from './auth.js';
import { createAiProxy } from './aiProxy.js';
import { currentPeriodYm, generateLicenseCode, hashPassword, verifyPassword } from './db.js';

export function createOwlAiServer({ db, config, aiProxy = createAiProxy(config), distDir }) {
  const server = http.createServer(async (req, res) => {
    setCorsHeaders(res);
    if (req.method === 'OPTIONS') {
      res.writeHead(204);
      res.end();
      return;
    }

    try {
      const url = new URL(req.url, `http://${req.headers.host || 'localhost'}`);
      const route = `${req.method} ${url.pathname}`;

      if (route === 'GET /api/health') {
        return sendJson(res, 200, {
          ok: true,
          service: 'owlai-subscription-backend',
          ai: aiProxy.getActiveProviderInfo('llm')
        });
      }

      if (route === 'GET /api/plans') {
        const plans = db.prepare('SELECT * FROM plans ORDER BY price_monthly_cents ASC').all();
        return sendJson(res, 200, { plans });
      }

      // Auth Routes
      if (route === 'POST /api/auth/register') {
        const body = await readJsonBody(req);
        const email = String(body.email || '').toLowerCase().trim();
        const name = String(body.name || email.split('@')[0] || 'User').trim();
        const password = String(body.password || '');

        if (!email.includes('@') || password.length < 6) {
          return sendJson(res, 400, { error: 'Valid email and password (min 6 chars) required.' });
        }

        const existing = db.prepare('SELECT id FROM users WHERE email = ?').get(email);
        if (existing) {
          return sendJson(res, 409, { error: 'An account with this email already exists.' });
        }

        const now = new Date().toISOString();
        const end = new Date(Date.now() + 14 * 86400 * 1000).toISOString();
        const insert = db
          .prepare('INSERT INTO users (email, name, password_hash, role, created_at) VALUES (?, ?, ?, ?, ?)')
          .run(email, name, hashPassword(password), 'user', now);

        const userId = Number(insert.lastInsertRowid);
        db.prepare(
          'INSERT INTO subscriptions (user_id, plan_id, status, current_period_start, current_period_end, license_key, updated_at) VALUES (?, ?, ?, ?, ?, ?, ?)'
        ).run(userId, 'free', 'trialing', now, end, null, now);

        const account = getUserAccount(db, userId);
        const token = signToken({ sub: userId, email, role: 'user' }, config.jwtSecret);
        return sendJson(res, 201, { token, ...account });
      }

      if (route === 'POST /api/auth/login') {
        const body = await readJsonBody(req);
        const email = String(body.email || '').toLowerCase().trim();
        const password = String(body.password || '');
        const userRow = db.prepare('SELECT * FROM users WHERE email = ?').get(email);

        if (!userRow || !verifyPassword(password, userRow.password_hash)) {
          return sendJson(res, 401, { error: 'Invalid email or password.' });
        }

        const account = getUserAccount(db, userRow.id);
        const token = signToken({ sub: userRow.id, email: userRow.email, role: userRow.role }, config.jwtSecret);
        return sendJson(res, 200, { token, ...account });
      }

      if (route === 'GET /api/auth/me') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;
        const account = getUserAccount(db, auth.sub);
        if (!account) return sendJson(res, 404, { error: 'User not found.' });
        return sendJson(res, 200, account);
      }

      // Subscription Management
      if (route === 'POST /api/subscriptions/redeem') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;
        const body = await readJsonBody(req);
        const code = String(body.licenseKey || body.code || '').trim().toUpperCase();
        if (!code) return sendJson(res, 400, { error: 'License key is required.' });

        const keyRow = db.prepare('SELECT * FROM license_keys WHERE code = ?').get(code);
        if (!keyRow) return sendJson(res, 404, { error: 'License key not found.' });
        if (keyRow.uses_count >= keyRow.max_uses) {
          return sendJson(res, 409, { error: 'License key has already reached its maximum activations.' });
        }

        const now = new Date();
        const end = new Date(now.getTime() + keyRow.duration_days * 86400 * 1000);
        const nowIso = now.toISOString();

        db.prepare('UPDATE license_keys SET uses_count = uses_count + 1 WHERE code = ?').run(code);
        db.prepare(`
          INSERT INTO subscriptions (user_id, plan_id, status, current_period_start, current_period_end, license_key, updated_at)
          VALUES (?, ?, 'active', ?, ?, ?, ?)
          ON CONFLICT(user_id) DO UPDATE SET
            plan_id = excluded.plan_id,
            status = 'active',
            current_period_start = excluded.current_period_start,
            current_period_end = excluded.current_period_end,
            license_key = excluded.license_key,
            updated_at = excluded.updated_at
        `).run(auth.sub, keyRow.plan_id, nowIso, end.toISOString(), code, nowIso);

        return sendJson(res, 200, getUserAccount(db, auth.sub));
      }

      if (route === 'POST /api/subscriptions/cancel') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;
        const nowIso = new Date().toISOString();
        db.prepare("UPDATE subscriptions SET status = 'canceled', updated_at = ? WHERE user_id = ?").run(nowIso, auth.sub);
        return sendJson(res, 200, getUserAccount(db, auth.sub));
      }

      // Managed Cloud AI Endpoints (Subscription-Gated + Quota Checked)
      if (route === 'POST /api/ai/transcribe') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;

        const body = await readJsonBody(req, 15 * 1024 * 1024);
        const audioB64 = String(body.audioBase64 || '');
        const language = String(body.language || 'en');
        if (!audioB64) return sendJson(res, 400, { error: 'audioBase64 is required.' });

        const wavBuffer = Buffer.from(audioB64, 'base64');
        const durationSec = Math.max(1, Math.round(Math.max(0, wavBuffer.length - 44) / 32000));

        const check = checkSubscriptionQuota(db, auth.sub, 'audio', durationSec);
        if (!check.ok) return sendJson(res, check.status, { error: check.error });

        const result = await aiProxy.transcribe(wavBuffer, language);
        recordUsage(db, auth.sub, 'transcribe', result.provider, result.model, durationSec);
        return sendJson(res, 200, { text: result.text, provider: result.provider, model: result.model });
      }

      if (route === 'POST /api/ai/answer') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;

        const body = await readJsonBody(req, 4 * 1024 * 1024);
        const check = checkSubscriptionQuota(db, auth.sub, 'answer', 1);
        if (!check.ok) return sendJson(res, check.status, { error: check.error });

        startSseResponse(res);
        try {
          const meta = await aiProxy.streamCompletion(
            {
              systemPrompt: String(body.systemPrompt || 'You are Owl AI, a concise meeting copilot.'),
              userPrompt: String(body.userPrompt || ''),
              fastMode: body.fastMode !== false
            },
            (delta) => res.write(`data: ${JSON.stringify({ delta })}\n\n`)
          );
          recordUsage(db, auth.sub, 'answer', meta.provider, meta.model, 1);
          res.write(`data: ${JSON.stringify({ meta })}\n\n`);
          res.write('data: [DONE]\n\n');
        } catch (err) {
          res.write(`data: ${JSON.stringify({ error: err.message })}\n\n`);
        } finally {
          res.end();
        }
        return;
      }

      if (route === 'POST /api/ai/analyze-screen') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;

        const body = await readJsonBody(req, 15 * 1024 * 1024);
        const pngB64 = String(body.imageBase64 || '');
        if (!pngB64) return sendJson(res, 400, { error: 'imageBase64 is required.' });

        const check = checkSubscriptionQuota(db, auth.sub, 'screen', 1);
        if (!check.ok) return sendJson(res, check.status, { error: check.error });

        const pngBuffer = Buffer.from(pngB64, 'base64');
        startSseResponse(res);
        try {
          const meta = await aiProxy.streamCompletion(
            {
              systemPrompt: String(body.systemPrompt || 'You are Owl AI analyzing a user screen screenshot.'),
              userPrompt: String(body.userPrompt || 'Analyze the screenshot and provide the answer.'),
              pngBuffer,
              fastMode: body.fastMode !== false
            },
            (delta) => res.write(`data: ${JSON.stringify({ delta })}\n\n`)
          );
          recordUsage(db, auth.sub, 'screen_scan', meta.provider, meta.model, 1);
          res.write(`data: ${JSON.stringify({ meta })}\n\n`);
          res.write('data: [DONE]\n\n');
        } catch (err) {
          res.write(`data: ${JSON.stringify({ error: err.message })}\n\n`);
        } finally {
          res.end();
        }
        return;
      }

      // Installer Downloads
      if (route === 'GET /api/downloads/info') {
        const winZip = resolveExistingFile(distDir, ['OwlAI-Windows-Setup.zip', 'Setup/OwlAI-Setup.exe']);
        const macDmg = resolveExistingFile(distDir, ['macos/OwlAI-macOS.dmg', 'OwlAI-macOS.dmg']);
        return sendJson(res, 200, {
          version: '1.0.0',
          windows: {
            available: Boolean(winZip || config.downloadWindowsUrl),
            fileName: winZip ? path.basename(winZip) : 'OwlAI-Windows-Setup.zip',
            sizeBytes: winZip ? fs.statSync(winZip).size : 0,
            downloadPath: '/api/downloads/windows'
          },
          macos: {
            available: Boolean(macDmg || config.downloadMacUrl),
            fileName: 'OwlAI-macOS.dmg',
            sizeBytes: macDmg ? fs.statSync(macDmg).size : 0,
            downloadPath: '/api/downloads/mac',
            externalUrl: config.downloadMacUrl || null
          }
        });
      }

      if (route === 'GET /api/downloads/windows') {
        const filePath = resolveExistingFile(distDir, ['OwlAI-Windows-Setup.zip', 'Setup/OwlAI-Setup.exe']);
        if (filePath) return streamDownload(res, filePath);
        if (config.downloadWindowsUrl) return redirect(res, config.downloadWindowsUrl);
        return sendJson(res, 404, { error: 'Windows installer package not found in dist/.' });
      }

      if (route === 'GET /api/downloads/mac') {
        const filePath = resolveExistingFile(distDir, ['macos/OwlAI-macOS.dmg', 'OwlAI-macOS.dmg']);
        if (filePath) return streamDownload(res, filePath);
        if (config.downloadMacUrl) return redirect(res, config.downloadMacUrl);
        return sendJson(res, 404, {
          error: 'OwlAI-macOS.dmg is built via GitHub Actions (macos-15) or on a Mac. Place it in dist/macos/OwlAI-macOS.dmg or set DOWNLOAD_MAC_URL in backend/.env.'
        });
      }

      // Admin Endpoints
      if (url.pathname.startsWith('/api/admin/')) {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;
        const userRow = db.prepare('SELECT role FROM users WHERE id = ?').get(auth.sub);
        if (!userRow || userRow.role !== 'admin') {
          return sendJson(res, 403, { error: 'Admin access required.' });
        }

        if (route === 'GET /api/admin/overview') {
          const totalUsers = db.prepare('SELECT COUNT(*) AS c FROM users').get().c;
          const activeSubs = db.prepare("SELECT COUNT(*) AS c FROM subscriptions WHERE status IN ('active', 'trialing')").get().c;
          const paidSubs = db.prepare("SELECT COUNT(*) AS c FROM subscriptions WHERE status = 'active' AND plan_id != 'free'").get().c;
          const ym = currentPeriodYm();
          const monthlyTotals = db
            .prepare('SELECT COALESCE(SUM(audio_seconds),0) AS audioSec, COALESCE(SUM(ai_requests),0) AS aiReqs, COALESCE(SUM(screen_scans),0) AS scans FROM usage_monthly WHERE period_ym = ?')
            .get(ym);

          return sendJson(res, 200, { totalUsers, activeSubs, paidSubs, periodYm: ym, monthlyTotals });
        }

        if (route === 'GET /api/admin/users') {
          const ym = currentPeriodYm();
          const rows = db.prepare(`
            SELECT u.id, u.email, u.name, u.role, u.created_at,
                   s.plan_id, s.status, s.current_period_end, s.license_key,
                   COALESCE(m.audio_seconds, 0) AS audio_seconds,
                   COALESCE(m.ai_requests, 0) AS ai_requests,
                   COALESCE(m.screen_scans, 0) AS screen_scans
            FROM users u
            LEFT JOIN subscriptions s ON s.user_id = u.id
            LEFT JOIN usage_monthly m ON m.user_id = u.id AND m.period_ym = ?
            ORDER BY u.id DESC
          `).all(ym);
          return sendJson(res, 200, { users: rows });
        }

        if (route === 'POST /api/admin/subscriptions/assign') {
          const body = await readJsonBody(req);
          const userId = Number(body.userId);
          const planId = String(body.planId || 'pro');
          const status = String(body.status || 'active');
          const durationDays = Math.max(1, Number(body.durationDays || 30));

          const plan = db.prepare('SELECT id FROM plans WHERE id = ?').get(planId);
          if (!plan) return sendJson(res, 400, { error: 'Unknown planId.' });

          const now = new Date();
          const end = new Date(now.getTime() + durationDays * 86400 * 1000);
          db.prepare(`
            INSERT INTO subscriptions (user_id, plan_id, status, current_period_start, current_period_end, license_key, updated_at)
            VALUES (?, ?, ?, ?, ?, 'ADMIN-ASSIGNED', ?)
            ON CONFLICT(user_id) DO UPDATE SET
              plan_id = excluded.plan_id,
              status = excluded.status,
              current_period_start = excluded.current_period_start,
              current_period_end = excluded.current_period_end,
              updated_at = excluded.updated_at
          `).run(userId, planId, status, now.toISOString(), end.toISOString(), now.toISOString());

          return sendJson(res, 200, { ok: true, account: getUserAccount(db, userId) });
        }

        if (route === 'GET /api/admin/licenses') {
          const licenses = db.prepare('SELECT * FROM license_keys ORDER BY created_at DESC LIMIT 100').all();
          return sendJson(res, 200, { licenses });
        }

        if (route === 'POST /api/admin/licenses') {
          const body = await readJsonBody(req);
          const planId = String(body.planId || 'pro');
          const durationDays = Math.max(1, Number(body.durationDays || 30));
          const maxUses = Math.max(1, Number(body.maxUses || 1));
          const count = Math.min(25, Math.max(1, Number(body.count || 1)));

          const plan = db.prepare('SELECT id FROM plans WHERE id = ?').get(planId);
          if (!plan) return sendJson(res, 400, { error: 'Unknown planId.' });

          const created = [];
          const now = new Date().toISOString();
          const stmt = db.prepare(
            'INSERT INTO license_keys (code, plan_id, duration_days, max_uses, uses_count, created_by, created_at) VALUES (?, ?, ?, ?, 0, ?, ?)'
          );
          for (let i = 0; i < count; i++) {
            const code = generateLicenseCode(planId);
            stmt.run(code, planId, durationDays, maxUses, auth.sub, now);
            created.push({ code, planId, durationDays, maxUses });
          }
          return sendJson(res, 201, { created });
        }
      }

      return sendJson(res, 404, { error: `Not found: ${route}` });
    } catch (err) {
      return sendJson(res, 500, { error: err.message || 'Internal server error' });
    }
  });

  return server;
}

export function getUserAccount(db, userId) {
  const user = db.prepare('SELECT id, email, name, role, created_at FROM users WHERE id = ?').get(userId);
  if (!user) return null;

  const sub = db.prepare(`
    SELECT s.*, p.name AS plan_name, p.price_monthly_cents,
           p.audio_minutes_limit, p.ai_requests_limit, p.screen_scans_limit
    FROM subscriptions s
    JOIN plans p ON p.id = s.plan_id
    WHERE s.user_id = ?
  `).get(userId);

  const ym = currentPeriodYm();
  const usage = db
    .prepare('SELECT audio_seconds, ai_requests, screen_scans FROM usage_monthly WHERE user_id = ? AND period_ym = ?')
    .get(userId, ym) || { audio_seconds: 0, ai_requests: 0, screen_scans: 0 };

  return { user, subscription: sub, usage: { periodYm: ym, ...usage } };
}

function checkSubscriptionQuota(db, userId, kind, units) {
  const account = getUserAccount(db, userId);
  const sub = account?.subscription;
  if (!sub) return { ok: false, status: 402, error: 'No subscription found. Please activate a plan in the Owl AI portal.' };

  if (sub.status !== 'active' && sub.status !== 'trialing') {
    return { ok: false, status: 402, error: `Subscription is ${sub.status}. Renew or redeem a license key in the Owl AI portal.` };
  }
  if (new Date(sub.current_period_end).getTime() < Date.now()) {
    return { ok: false, status: 402, error: 'Subscription period has expired. Please renew in the Owl AI portal.' };
  }

  const u = account.usage;
  if (kind === 'audio' && sub.audio_minutes_limit >= 0) {
    const limitSec = sub.audio_minutes_limit * 60;
    if (u.audio_seconds + units > limitSec) {
      return { ok: false, status: 402, error: `Monthly audio quota reached (${sub.audio_minutes_limit} min). Upgrade your plan.` };
    }
  }
  if (kind === 'answer' && sub.ai_requests_limit >= 0 && u.ai_requests + units > sub.ai_requests_limit) {
    return { ok: false, status: 402, error: `Monthly AI answer quota reached (${sub.ai_requests_limit}). Upgrade your plan.` };
  }
  if (kind === 'screen' && sub.screen_scans_limit >= 0 && u.screen_scans + units > sub.screen_scans_limit) {
    return { ok: false, status: 402, error: `Monthly screen scan quota reached (${sub.screen_scans_limit}). Upgrade your plan.` };
  }
  return { ok: true };
}

function recordUsage(db, userId, kind, provider, model, units) {
  const ym = currentPeriodYm();
  const audioDelta = kind === 'transcribe' ? units : 0;
  const aiDelta = kind === 'answer' ? units : 0;
  const scanDelta = kind === 'screen_scan' ? units : 0;

  db.prepare(`
    INSERT INTO usage_monthly (user_id, period_ym, audio_seconds, ai_requests, screen_scans)
    VALUES (?, ?, ?, ?, ?)
    ON CONFLICT(user_id, period_ym) DO UPDATE SET
      audio_seconds = audio_seconds + excluded.audio_seconds,
      ai_requests = ai_requests + excluded.ai_requests,
      screen_scans = screen_scans + excluded.screen_scans
  `).run(userId, ym, audioDelta, aiDelta, scanDelta);

  db.prepare(
    'INSERT INTO usage_logs (user_id, kind, provider, model, units, created_at) VALUES (?, ?, ?, ?, ?, ?)'
  ).run(userId, kind, provider, model, units, new Date().toISOString());
}

function requireAuth(req, res, secret) {
  const header = req.headers.authorization || '';
  const token = header.startsWith('Bearer ') ? header.slice(7).trim() : '';
  const payload = verifyToken(token, secret);
  if (!payload) {
    sendJson(res, 401, { error: 'Authentication required. Please sign in to your Owl AI account.' });
    return null;
  }
  return payload;
}

function setCorsHeaders(res) {
  res.setHeader('Access-Control-Allow-Origin', '*');
  res.setHeader('Access-Control-Allow-Methods', 'GET, POST, OPTIONS');
  res.setHeader('Access-Control-Allow-Headers', 'Content-Type, Authorization');
}

function sendJson(res, status, data) {
  res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8' });
  res.end(JSON.stringify(data));
}

function startSseResponse(res) {
  res.writeHead(200, {
    'Content-Type': 'text/event-stream; charset=utf-8',
    'Cache-Control': 'no-cache',
    Connection: 'keep-alive'
  });
}

function redirect(res, location) {
  res.writeHead(302, { Location: location });
  res.end();
}

function streamDownload(res, filePath) {
  const stat = fs.statSync(filePath);
  const name = path.basename(filePath);
  res.writeHead(200, {
    'Content-Type': 'application/octet-stream',
    'Content-Length': stat.size,
    'Content-Disposition': `attachment; filename="${name}"`
  });
  fs.createReadStream(filePath).pipe(res);
}

function resolveExistingFile(baseDir, candidates) {
  if (!baseDir) return null;
  for (const rel of candidates) {
    const full = path.join(baseDir, rel);
    if (fs.existsSync(full) && fs.statSync(full).isFile()) return full;
  }
  return null;
}

async function readJsonBody(req, maxBytes = 2 * 1024 * 1024) {
  const chunks = [];
  let size = 0;
  for await (const chunk of req) {
    size += chunk.length;
    if (size > maxBytes) throw new Error('Request payload too large');
    chunks.push(chunk);
  }
  const raw = Buffer.concat(chunks).toString('utf8').trim();
  return raw ? JSON.parse(raw) : {};
}

