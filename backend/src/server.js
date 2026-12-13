import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { signToken, verifyToken } from './auth.js';
import { createAiProxy } from './aiProxy.js';
import { verifyPassword } from './store.js';

export function createRequestHandler({ store, config, aiProxy = createAiProxy(config), distDir = null }) {
  return async function handleRequest(req, res) {
    setCorsHeaders(res);
    if (req.method === 'OPTIONS') {
      res.writeHead(204);
      res.end();
      return;
    }

    try {
      const url = new URL(req.url || '/', `http://${req.headers.host || 'localhost'}`);
      const route = `${req.method} ${url.pathname}`;

      if (route === 'GET /api/health') {
        return sendJson(res, 200, {
          ok: true,
          service: 'owlai-subscription-backend',
          storage: store.driverName,
          ai: aiProxy.getActiveProviderInfo('llm')
        });
      }

      if (route === 'GET /api/plans') {
        const plans = await store.listPlans();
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

        const existing = await store.getUserByEmail(email);
        if (existing) {
          return sendJson(res, 409, { error: 'An account with this email already exists.' });
        }

        const account = await store.createUserWithTrial({ email, name, password });
        const token = signToken({ sub: account.user.id, email, role: account.user.role }, config.jwtSecret);
        return sendJson(res, 201, { token, ...account });
      }

      if (route === 'POST /api/auth/login') {
        const body = await readJsonBody(req);
        const email = String(body.email || '').toLowerCase().trim();
        const password = String(body.password || '');
        const userRow = await store.getUserByEmail(email);

        if (!userRow || !verifyPassword(password, userRow.password_hash)) {
          return sendJson(res, 401, { error: 'Invalid email or password.' });
        }

        const account = await store.getUserAccount(userRow.id);
        const token = signToken({ sub: userRow.id, email: userRow.email, role: userRow.role }, config.jwtSecret);
        return sendJson(res, 200, { token, ...account });
      }

      if (route === 'GET /api/auth/me') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;
        const account = await store.getUserAccount(auth.sub);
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

        const outcome = await store.redeemLicenseKey(auth.sub, code);
        if (outcome.error) {
          return sendJson(res, outcome.status || 400, { error: outcome.error });
        }
        return sendJson(res, 200, outcome.account);
      }

      if (route === 'POST /api/subscriptions/cancel') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;
        await store.cancelSubscription(auth.sub);
        return sendJson(res, 200, await store.getUserAccount(auth.sub));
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

        const check = await checkSubscriptionQuota(store, auth.sub, 'audio', durationSec);
        if (!check.ok) return sendJson(res, check.status, { error: check.error });

        const result = await aiProxy.transcribe(wavBuffer, language);
        await store.recordUsage(auth.sub, 'transcribe', result.provider, result.model, durationSec);
        return sendJson(res, 200, { text: result.text, provider: result.provider, model: result.model });
      }

      if (route === 'POST /api/ai/answer') {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;

        const body = await readJsonBody(req, 4 * 1024 * 1024);
        const check = await checkSubscriptionQuota(store, auth.sub, 'answer', 1);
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
          await store.recordUsage(auth.sub, 'answer', meta.provider, meta.model, 1);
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

        const check = await checkSubscriptionQuota(store, auth.sub, 'screen', 1);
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
          await store.recordUsage(auth.sub, 'screen_scan', meta.provider, meta.model, 1);
          res.write(`data: ${JSON.stringify({ meta })}\n\n`);
          res.write('data: [DONE]\n\n');
        } catch (err) {
          res.write(`data: ${JSON.stringify({ error: err.message })}\n\n`);
        } finally {
          res.end();
        }
        return;
      }

      // Installer Downloads (Supabase Storage -> Fallback URL -> Local dist/)
      if (route === 'GET /api/downloads/info') {
        const storageFiles = await store.listInstallerObjects();
        const winObj = storageFiles.find((f) => f.name === 'OwlAI-Windows-Setup.zip' || f.name === 'OwlAI-Setup.exe');
        const macObj = storageFiles.find((f) => f.name === 'OwlAI-macOS.dmg');

        const winLocal = resolveExistingFile(distDir, ['OwlAI-Windows-Setup.zip', 'Setup/OwlAI-Setup.exe']);
        const macLocal = resolveExistingFile(distDir, ['macos/OwlAI-macOS.dmg', 'OwlAI-macOS.dmg']);

        return sendJson(res, 200, {
          version: '1.0.0',
          windows: {
            available: Boolean(winObj || winLocal || config.downloadWindowsUrl),
            fileName: winObj?.name || (winLocal ? path.basename(winLocal) : 'OwlAI-Windows-Setup.zip'),
            sizeBytes: winObj?.metadata?.size || (winLocal ? fs.statSync(winLocal).size : 0),
            downloadPath: '/api/downloads/windows'
          },
          macos: {
            available: Boolean(macObj || macLocal || config.downloadMacUrl),
            fileName: macObj?.name || 'OwlAI-macOS.dmg',
            sizeBytes: macObj?.metadata?.size || (macLocal ? fs.statSync(macLocal).size : 0),
            downloadPath: '/api/downloads/mac'
          }
        });
      }

      if (route === 'GET /api/downloads/windows') {
        const signed =
          (await store.createInstallerSignedUrl('OwlAI-Windows-Setup.zip')) ||
          (await store.createInstallerSignedUrl('OwlAI-Setup.exe'));
        if (signed) return redirect(res, signed);

        const filePath = resolveExistingFile(distDir, ['OwlAI-Windows-Setup.zip', 'Setup/OwlAI-Setup.exe']);
        if (filePath) return streamDownload(res, filePath);
        if (config.downloadWindowsUrl) return redirect(res, config.downloadWindowsUrl);
        return sendJson(res, 404, { error: 'Windows installer not found in storage.' });
      }

      if (route === 'GET /api/downloads/mac') {
        const signed = await store.createInstallerSignedUrl('OwlAI-macOS.dmg');
        if (signed) return redirect(res, signed);

        const filePath = resolveExistingFile(distDir, ['macos/OwlAI-macOS.dmg', 'OwlAI-macOS.dmg']);
        if (filePath) return streamDownload(res, filePath);
        if (config.downloadMacUrl) return redirect(res, config.downloadMacUrl);
        return sendJson(res, 404, { error: 'macOS installer not found in storage.' });
      }

      // Admin Endpoints
      if (url.pathname.startsWith('/api/admin/')) {
        const auth = requireAuth(req, res, config.jwtSecret);
        if (!auth) return;
        const userRow = await store.getUserById(auth.sub);
        if (!userRow || userRow.role !== 'admin') {
          return sendJson(res, 403, { error: 'Admin access required.' });
        }

        if (route === 'GET /api/admin/overview') {
          return sendJson(res, 200, await store.getAdminOverview());
        }

        if (route === 'GET /api/admin/users') {
          return sendJson(res, 200, { users: await store.listAdminUsers() });
        }

        if (route === 'POST /api/admin/subscriptions/assign') {
          const body = await readJsonBody(req);
          const userId = Number(body.userId);
          const planId = String(body.planId || 'pro');
          const status = String(body.status || 'active');
          const durationDays = Math.max(1, Number(body.durationDays || 30));

          const plan = await store.getPlan(planId);
          if (!plan) return sendJson(res, 400, { error: 'Unknown planId.' });

          await store.upsertSubscription({ userId, planId, status, durationDays, licenseKey: 'ADMIN-ASSIGNED' });
          return sendJson(res, 200, { ok: true, account: await store.getUserAccount(userId) });
        }

        if (route === 'GET /api/admin/licenses') {
          return sendJson(res, 200, { licenses: await store.listLicenses() });
        }

        if (route === 'POST /api/admin/licenses') {
          const body = await readJsonBody(req);
          const planId = String(body.planId || 'pro');
          const durationDays = Math.max(1, Number(body.durationDays || 30));
          const maxUses = Math.max(1, Number(body.maxUses || 1));
          const count = Math.min(25, Math.max(1, Number(body.count || 1)));

          const plan = await store.getPlan(planId);
          if (!plan) return sendJson(res, 400, { error: 'Unknown planId.' });

          const created = await store.createLicenses({ planId, durationDays, maxUses, count, createdBy: auth.sub });
          return sendJson(res, 201, { created });
        }

        if (route === 'POST /api/admin/installers/upload-url') {
          const body = await readJsonBody(req);
          const fileName = path.basename(String(body.fileName || ''));
          if (!fileName) return sendJson(res, 400, { error: 'fileName is required.' });
          const uploadUrl = await store.createInstallerUploadSignedUrl(fileName);
          if (!uploadUrl) return sendJson(res, 400, { error: 'Supabase Storage upload URL unavailable.' });
          return sendJson(res, 200, { fileName, uploadUrl });
        }
      }

      return sendJson(res, 404, { error: `Not found: ${route}` });
    } catch (err) {
      return sendJson(res, 500, { error: err.message || 'Internal server error' });
    }
  };
}

export function createOwlAiServer(deps) {
  return http.createServer(createRequestHandler(deps));
}

async function checkSubscriptionQuota(store, userId, kind, units) {
  const account = await store.getUserAccount(userId);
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
  if (req.body !== undefined && req.body !== null) {
    if (typeof req.body === 'string') return req.body ? JSON.parse(req.body) : {};
    if (Buffer.isBuffer(req.body)) return JSON.parse(req.body.toString('utf8'));
    return req.body;
  }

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
