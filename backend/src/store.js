import crypto from 'node:crypto';

export function hashPassword(password) {
  const salt = crypto.randomBytes(16).toString('hex');
  const hash = crypto.scryptSync(password, salt, 64).toString('hex');
  return `${salt}:${hash}`;
}

export function verifyPassword(password, stored) {
  const parts = String(stored || '').split(':');
  if (parts.length !== 2) return false;
  const [salt, expectedHex] = parts;
  const actual = crypto.scryptSync(password, salt, 64);
  const expected = Buffer.from(expectedHex, 'hex');
  if (actual.length !== expected.length) return false;
  return crypto.timingSafeEqual(actual, expected);
}

export function currentPeriodYm(date = new Date()) {
  const y = date.getUTCFullYear();
  const m = String(date.getUTCMonth() + 1).padStart(2, '0');
  return `${y}-${m}`;
}

export function generateLicenseCode(planId = 'pro') {
  const prefix = planId.toUpperCase().slice(0, 4);
  const seg1 = crypto.randomBytes(2).toString('hex').toUpperCase();
  const seg2 = crypto.randomBytes(2).toString('hex').toUpperCase();
  const seg3 = crypto.randomBytes(2).toString('hex').toUpperCase();
  return `OWL-${prefix}-${seg1}-${seg2}-${seg3}`;
}

const DEFAULT_PLANS = [
  {
    id: 'free',
    name: 'Free Trial',
    description: 'Starter trial with live audio, auto-answers & screen scan',
    price_monthly_cents: 0,
    audio_minutes_limit: 15,
    ai_requests_limit: 25,
    screen_scans_limit: 5
  },
  {
    id: 'pro',
    name: 'Owl Pro',
    description: 'Full meeting copilot for interviews and daily calls',
    price_monthly_cents: 1900,
    audio_minutes_limit: 600,
    ai_requests_limit: 1500,
    screen_scans_limit: 300
  },
  {
    id: 'enterprise',
    name: 'Owl Unlimited',
    description: 'Unlimited audio, AI answers & screen scans for power users',
    price_monthly_cents: 4900,
    audio_minutes_limit: -1,
    ai_requests_limit: -1,
    screen_scans_limit: -1
  }
];

/**
 * Supabase Postgres + Storage store using Supabase REST/RPC/Storage HTTP APIs.
 * Requires zero native modules and works seamlessly on Vercel Serverless & Node 18/20/22/24.
 */
export function createSupabaseStore(config) {
  const baseUrl = config.supabaseUrl.replace(/\/$/, '');
  const serviceKey = config.supabaseServiceKey;
  const bucket = config.supabaseStorageBucket || 'installers';
  let adminSeedPromise = null;

  async function sbRest(pathAndQuery, { method = 'GET', body, prefer } = {}) {
    const headers = {
      apikey: serviceKey,
      Authorization: `Bearer ${serviceKey}`,
      'Content-Type': 'application/json'
    };
    if (prefer) headers.Prefer = prefer;

    const resp = await fetch(`${baseUrl}/rest/v1/${pathAndQuery}`, {
      method,
      headers,
      body: body !== undefined ? JSON.stringify(body) : undefined
    });

    const text = await resp.text();
    const json = text ? JSON.parse(text) : null;
    if (!resp.ok) {
      throw new Error(json?.message || json?.error || `Supabase error (${resp.status}): ${text.slice(0, 200)}`);
    }
    return json;
  }

  async function ensureSeeded() {
    if (!adminSeedPromise) {
      adminSeedPromise = (async () => {
        // Ensure plans exist
        await sbRest('plans?on_conflict=id', {
          method: 'POST',
          body: DEFAULT_PLANS,
          prefer: 'resolution=merge-duplicates,return=minimal'
        });

        // Ensure admin user exists
        const adminEmail = (config.adminEmail || 'admin@owlai.local').toLowerCase().trim();
        const existing = await sbRest(`users?email=eq.${encodeURIComponent(adminEmail)}&select=id`);
        if (!existing || existing.length === 0) {
          const now = new Date().toISOString();
          const end = new Date(Date.now() + 3650 * 86400 * 1000).toISOString();
          const created = await sbRest('users', {
            method: 'POST',
            body: {
              email: adminEmail,
              name: 'Owl Admin',
              password_hash: hashPassword(config.adminPassword || 'Admin@123456'),
              role: 'admin',
              created_at: now
            },
            prefer: 'return=representation'
          });
          const adminId = created[0].id;
          await sbRest('subscriptions', {
            method: 'POST',
            body: {
              user_id: adminId,
              plan_id: 'enterprise',
              status: 'active',
              current_period_start: now,
              current_period_end: end,
              license_key: 'ADMIN-ENTERPRISE',
              updated_at: now
            },
            prefer: 'return=minimal'
          });
        }
      })().catch((err) => {
        adminSeedPromise = null;
        throw err;
      });
    }
    return adminSeedPromise;
  }

  return {
    driverName: 'supabase-postgres',

    async listPlans() {
      await ensureSeeded();
      return sbRest('plans?select=*&order=price_monthly_cents.asc');
    },

    async getPlan(planId) {
      await ensureSeeded();
      const rows = await sbRest(`plans?id=eq.${encodeURIComponent(planId)}&select=*`);
      return rows[0] || null;
    },

    async getUserByEmail(email) {
      await ensureSeeded();
      const rows = await sbRest(`users?email=eq.${encodeURIComponent(email.toLowerCase().trim())}&select=*`);
      return rows[0] || null;
    },

    async getUserById(id) {
      await ensureSeeded();
      const rows = await sbRest(`users?id=eq.${Number(id)}&select=id,email,name,role,created_at`);
      return rows[0] || null;
    },

    async createUserWithTrial({ email, name, password }) {
      await ensureSeeded();
      const now = new Date().toISOString();
      const end = new Date(Date.now() + 14 * 86400 * 1000).toISOString();
      const created = await sbRest('users', {
        method: 'POST',
        body: {
          email: email.toLowerCase().trim(),
          name,
          password_hash: hashPassword(password),
          role: 'user',
          created_at: now
        },
        prefer: 'return=representation'
      });
      const user = created[0];
      await sbRest('subscriptions', {
        method: 'POST',
        body: {
          user_id: user.id,
          plan_id: 'free',
          status: 'trialing',
          current_period_start: now,
          current_period_end: end,
          license_key: null,
          updated_at: now
        },
        prefer: 'return=minimal'
      });
      return this.getUserAccount(user.id);
    },

    async getUserAccount(userId) {
      await ensureSeeded();
      const users = await sbRest(`users?id=eq.${Number(userId)}&select=id,email,name,role,created_at`);
      const user = users[0];
      if (!user) return null;

      const subs = await sbRest(`subscriptions?user_id=eq.${Number(userId)}&select=*,plans(*)`);
      const rawSub = subs[0] || null;
      let subscription = null;
      if (rawSub) {
        const p = rawSub.plans || {};
        subscription = {
          id: rawSub.id,
          user_id: rawSub.user_id,
          plan_id: rawSub.plan_id,
          status: rawSub.status,
          current_period_start: rawSub.current_period_start,
          current_period_end: rawSub.current_period_end,
          license_key: rawSub.license_key,
          updated_at: rawSub.updated_at,
          plan_name: p.name || rawSub.plan_id,
          price_monthly_cents: p.price_monthly_cents ?? 0,
          audio_minutes_limit: p.audio_minutes_limit ?? 0,
          ai_requests_limit: p.ai_requests_limit ?? 0,
          screen_scans_limit: p.screen_scans_limit ?? 0
        };
      }

      const ym = currentPeriodYm();
      const usages = await sbRest(`usage_monthly?user_id=eq.${Number(userId)}&period_ym=eq.${encodeURIComponent(ym)}&select=*`);
      const usage = usages[0] || { audio_seconds: 0, ai_requests: 0, screen_scans: 0 };
      return { user, subscription, usage: { periodYm: ym, audio_seconds: usage.audio_seconds, ai_requests: usage.ai_requests, screen_scans: usage.screen_scans } };
    },

    async upsertSubscription({ userId, planId, status, durationDays, licenseKey }) {
      const now = new Date();
      const end = new Date(now.getTime() + durationDays * 86400 * 1000);
      await sbRest('subscriptions?on_conflict=user_id', {
        method: 'POST',
        body: {
          user_id: Number(userId),
          plan_id: planId,
          status,
          current_period_start: now.toISOString(),
          current_period_end: end.toISOString(),
          license_key: licenseKey ?? null,
          updated_at: now.toISOString()
        },
        prefer: 'resolution=merge-duplicates,return=minimal'
      });
    },

    async cancelSubscription(userId) {
      await sbRest(`subscriptions?user_id=eq.${Number(userId)}`, {
        method: 'PATCH',
        body: { status: 'canceled', updated_at: new Date().toISOString() },
        prefer: 'return=minimal'
      });
    },

    async getLicenseKey(code) {
      const rows = await sbRest(`license_keys?code=eq.${encodeURIComponent(code)}&select=*`);
      return rows[0] || null;
    },

    async redeemLicenseKey(userId, code) {
      const keyRow = await this.getLicenseKey(code);
      if (!keyRow) return { error: 'License key not found.', status: 404 };
      if (keyRow.uses_count >= keyRow.max_uses) {
        return { error: 'License key has already reached its maximum activations.', status: 409 };
      }

      await sbRest(`license_keys?code=eq.${encodeURIComponent(code)}`, {
        method: 'PATCH',
        body: { uses_count: keyRow.uses_count + 1 },
        prefer: 'return=minimal'
      });

      await this.upsertSubscription({
        userId,
        planId: keyRow.plan_id,
        status: 'active',
        durationDays: keyRow.duration_days,
        licenseKey: code
      });

      return { account: await this.getUserAccount(userId) };
    },

    async recordUsage(userId, kind, provider, model, units) {
      const ym = currentPeriodYm();
      const audioDelta = kind === 'transcribe' ? units : 0;
      const aiDelta = kind === 'answer' ? units : 0;
      const scanDelta = kind === 'screen_scan' ? units : 0;

      await sbRest('rpc/increment_monthly_usage', {
        method: 'POST',
        body: {
          p_user_id: Number(userId),
          p_period_ym: ym,
          p_audio_delta: audioDelta,
          p_ai_delta: aiDelta,
          p_scan_delta: scanDelta
        }
      });

      await sbRest('usage_logs', {
        method: 'POST',
        body: {
          user_id: Number(userId),
          kind,
          provider,
          model,
          units,
          created_at: new Date().toISOString()
        },
        prefer: 'return=minimal'
      });
    },

    async getAdminOverview() {
      await ensureSeeded();
      const [users, subs, usage] = await Promise.all([
        sbRest('users?select=id'),
        sbRest('subscriptions?select=plan_id,status'),
        sbRest(`usage_monthly?period_ym=eq.${encodeURIComponent(currentPeriodYm())}&select=audio_seconds,ai_requests,screen_scans`)
      ]);

      const activeSubs = subs.filter((s) => s.status === 'active' || s.status === 'trialing').length;
      const paidSubs = subs.filter((s) => s.status === 'active' && s.plan_id !== 'free').length;
      const monthlyTotals = usage.reduce(
        (acc, r) => ({
          audioSec: acc.audioSec + (r.audio_seconds || 0),
          aiReqs: acc.aiReqs + (r.ai_requests || 0),
          scans: acc.scans + (r.screen_scans || 0)
        }),
        { audioSec: 0, aiReqs: 0, scans: 0 }
      );

      return {
        totalUsers: users.length,
        activeSubs,
        paidSubs,
        periodYm: currentPeriodYm(),
        monthlyTotals
      };
    },

    async listAdminUsers() {
      await ensureSeeded();
      const ym = currentPeriodYm();
      const [users, subs, usages] = await Promise.all([
        sbRest('users?select=id,email,name,role,created_at&order=id.desc'),
        sbRest('subscriptions?select=user_id,plan_id,status,current_period_end,license_key'),
        sbRest(`usage_monthly?period_ym=eq.${encodeURIComponent(ym)}&select=user_id,audio_seconds,ai_requests,screen_scans`)
      ]);

      const subMap = new Map(subs.map((s) => [s.user_id, s]));
      const usageMap = new Map(usages.map((u) => [u.user_id, u]));

      return users.map((u) => {
        const s = subMap.get(u.id) || {};
        const m = usageMap.get(u.id) || {};
        return {
          ...u,
          plan_id: s.plan_id || null,
          status: s.status || null,
          current_period_end: s.current_period_end || null,
          license_key: s.license_key || null,
          audio_seconds: m.audio_seconds || 0,
          ai_requests: m.ai_requests || 0,
          screen_scans: m.screen_scans || 0
        };
      });
    },

    async listLicenses() {
      return sbRest('license_keys?select=*&order=created_at.desc&limit=100');
    },

    async createLicenses({ planId, durationDays, maxUses, count, createdBy }) {
      const now = new Date().toISOString();
      const rows = [];
      for (let i = 0; i < count; i++) {
        rows.push({
          code: generateLicenseCode(planId),
          plan_id: planId,
          duration_days: durationDays,
          max_uses: maxUses,
          uses_count: 0,
          created_by: createdBy,
          created_at: now
        });
      }
      await sbRest('license_keys', { method: 'POST', body: rows, prefer: 'return=minimal' });
      return rows.map((r) => ({ code: r.code, planId: r.plan_id, durationDays: r.duration_days, maxUses: r.max_uses }));
    },

    // Supabase Storage Installer Helpers
    async listInstallerObjects() {
      const resp = await fetch(`${baseUrl}/storage/v1/object/list/${encodeURIComponent(bucket)}`, {
        method: 'POST',
        headers: {
          apikey: serviceKey,
          Authorization: `Bearer ${serviceKey}`,
          'Content-Type': 'application/json'
        },
        body: JSON.stringify({ prefix: '', limit: 50, offset: 0 })
      });
      if (!resp.ok) return [];
      const data = await resp.json().catch(() => []);
      return Array.isArray(data) ? data : [];
    },

    async createInstallerSignedUrl(objectName, expiresInSeconds = 300) {
      const resp = await fetch(
        `${baseUrl}/storage/v1/object/sign/${encodeURIComponent(bucket)}/${encodeURIComponent(objectName)}`,
        {
          method: 'POST',
          headers: {
            apikey: serviceKey,
            Authorization: `Bearer ${serviceKey}`,
            'Content-Type': 'application/json'
          },
          body: JSON.stringify({ expiresIn: expiresInSeconds })
        }
      );
      if (!resp.ok) return null;
      const data = await resp.json().catch(() => null);
      if (!data?.signedURL) return null;
      return data.signedURL.startsWith('http') ? data.signedURL : `${baseUrl}/storage/v1${data.signedURL}`;
    },

    async createInstallerUploadSignedUrl(objectName) {
      const resp = await fetch(
        `${baseUrl}/storage/v1/object/upload/sign/${encodeURIComponent(bucket)}/${encodeURIComponent(objectName)}`,
        {
          method: 'POST',
          headers: {
            apikey: serviceKey,
            Authorization: `Bearer ${serviceKey}`,
            'Content-Type': 'application/json'
          }
        }
      );
      if (!resp.ok) return null;
      const data = await resp.json().catch(() => null);
      if (!data?.url) return null;
      return data.url.startsWith('http') ? data.url : `${baseUrl}/storage/v1${data.url}`;
    }
  };
}

/**
 * In-memory store implementing the identical async contract for offline unit/integration tests.
 */
export function createMemoryStore(options = {}) {
  let nextUserId = 1;
  let nextSubId = 1;
  const users = [];
  const plans = new Map(DEFAULT_PLANS.map((p) => [p.id, { ...p }]));
  const subscriptions = new Map();
  const licenses = new Map();
  const usageMonthly = new Map();
  const usageLogs = [];

  const adminEmail = (options.adminEmail || process.env.ADMIN_EMAIL || 'admin@owlai.local').toLowerCase().trim();
  const adminPassword = options.adminPassword || process.env.ADMIN_PASSWORD || 'Admin@123456';
  const now = new Date().toISOString();
  const adminUser = {
    id: nextUserId++,
    email: adminEmail,
    name: 'Owl Admin',
    password_hash: hashPassword(adminPassword),
    role: 'admin',
    created_at: now
  };
  users.push(adminUser);
  subscriptions.set(adminUser.id, {
    id: nextSubId++,
    user_id: adminUser.id,
    plan_id: 'enterprise',
    status: 'active',
    current_period_start: now,
    current_period_end: new Date(Date.now() + 3650 * 86400 * 1000).toISOString(),
    license_key: 'ADMIN-ENTERPRISE',
    updated_at: now
  });

  return {
    driverName: 'memory',

    async listPlans() {
      return [...plans.values()].sort((a, b) => a.price_monthly_cents - b.price_monthly_cents);
    },

    async getPlan(planId) {
      return plans.get(planId) || null;
    },

    async getUserByEmail(email) {
      return users.find((u) => u.email === email.toLowerCase().trim()) || null;
    },

    async getUserById(id) {
      const u = users.find((x) => x.id === Number(id));
      if (!u) return null;
      const { password_hash: _, ...rest } = u;
      return rest;
    },

    async createUserWithTrial({ email, name, password }) {
      const nowIso = new Date().toISOString();
      const user = {
        id: nextUserId++,
        email: email.toLowerCase().trim(),
        name,
        password_hash: hashPassword(password),
        role: 'user',
        created_at: nowIso
      };
      users.push(user);
      subscriptions.set(user.id, {
        id: nextSubId++,
        user_id: user.id,
        plan_id: 'free',
        status: 'trialing',
        current_period_start: nowIso,
        current_period_end: new Date(Date.now() + 14 * 86400 * 1000).toISOString(),
        license_key: null,
        updated_at: nowIso
      });
      return this.getUserAccount(user.id);
    },

    async getUserAccount(userId) {
      const u = users.find((x) => x.id === Number(userId));
      if (!u) return null;
      const { password_hash: _, ...user } = u;
      const rawSub = subscriptions.get(u.id);
      const plan = rawSub ? plans.get(rawSub.plan_id) : null;
      const subscription = rawSub && plan ? {
        ...rawSub,
        plan_name: plan.name,
        price_monthly_cents: plan.price_monthly_cents,
        audio_minutes_limit: plan.audio_minutes_limit,
        ai_requests_limit: plan.ai_requests_limit,
        screen_scans_limit: plan.screen_scans_limit
      } : null;

      const ym = currentPeriodYm();
      const usage = usageMonthly.get(`${u.id}:${ym}`) || { audio_seconds: 0, ai_requests: 0, screen_scans: 0 };
      return { user, subscription, usage: { periodYm: ym, ...usage } };
    },

    async upsertSubscription({ userId, planId, status, durationDays, licenseKey }) {
      const nowD = new Date();
      const end = new Date(nowD.getTime() + durationDays * 86400 * 1000);
      const prev = subscriptions.get(Number(userId));
      subscriptions.set(Number(userId), {
        id: prev?.id || nextSubId++,
        user_id: Number(userId),
        plan_id: planId,
        status,
        current_period_start: nowD.toISOString(),
        current_period_end: end.toISOString(),
        license_key: licenseKey ?? null,
        updated_at: nowD.toISOString()
      });
    },

    async cancelSubscription(userId) {
      const s = subscriptions.get(Number(userId));
      if (s) {
        s.status = 'canceled';
        s.updated_at = new Date().toISOString();
      }
    },

    async getLicenseKey(code) {
      return licenses.get(code) || null;
    },

    async redeemLicenseKey(userId, code) {
      const keyRow = licenses.get(code);
      if (!keyRow) return { error: 'License key not found.', status: 404 };
      if (keyRow.uses_count >= keyRow.max_uses) {
        return { error: 'License key has already reached its maximum activations.', status: 409 };
      }
      keyRow.uses_count += 1;
      await this.upsertSubscription({
        userId,
        planId: keyRow.plan_id,
        status: 'active',
        durationDays: keyRow.duration_days,
        licenseKey: code
      });
      return { account: await this.getUserAccount(userId) };
    },

    async recordUsage(userId, kind, provider, model, units) {
      const ym = currentPeriodYm();
      const key = `${userId}:${ym}`;
      const cur = usageMonthly.get(key) || { audio_seconds: 0, ai_requests: 0, screen_scans: 0 };
      if (kind === 'transcribe') cur.audio_seconds += units;
      if (kind === 'answer') cur.ai_requests += units;
      if (kind === 'screen_scan') cur.screen_scans += units;
      usageMonthly.set(key, cur);
      usageLogs.push({ user_id: userId, kind, provider, model, units, created_at: new Date().toISOString() });
    },

    async getAdminOverview() {
      const subs = [...subscriptions.values()];
      const activeSubs = subs.filter((s) => s.status === 'active' || s.status === 'trialing').length;
      const paidSubs = subs.filter((s) => s.status === 'active' && s.plan_id !== 'free').length;
      const ym = currentPeriodYm();
      const monthlyTotals = { audioSec: 0, aiReqs: 0, scans: 0 };
      for (const [k, v] of usageMonthly.entries()) {
        if (k.endsWith(`:${ym}`)) {
          monthlyTotals.audioSec += v.audio_seconds;
          monthlyTotals.aiReqs += v.ai_requests;
          monthlyTotals.scans += v.screen_scans;
        }
      }
      return { totalUsers: users.length, activeSubs, paidSubs, periodYm: ym, monthlyTotals };
    },

    async listAdminUsers() {
      const ym = currentPeriodYm();
      return [...users].reverse().map((u) => {
        const s = subscriptions.get(u.id) || {};
        const m = usageMonthly.get(`${u.id}:${ym}`) || {};
        return {
          id: u.id,
          email: u.email,
          name: u.name,
          role: u.role,
          created_at: u.created_at,
          plan_id: s.plan_id || null,
          status: s.status || null,
          current_period_end: s.current_period_end || null,
          license_key: s.license_key || null,
          audio_seconds: m.audio_seconds || 0,
          ai_requests: m.ai_requests || 0,
          screen_scans: m.screen_scans || 0
        };
      });
    },

    async listLicenses() {
      return [...licenses.values()].reverse();
    },

    async createLicenses({ planId, durationDays, maxUses, count, createdBy }) {
      const created = [];
      const nowIso = new Date().toISOString();
      for (let i = 0; i < count; i++) {
        const code = generateLicenseCode(planId);
        licenses.set(code, {
          code,
          plan_id: planId,
          duration_days: durationDays,
          max_uses: maxUses,
          uses_count: 0,
          created_by: createdBy,
          created_at: nowIso
        });
        created.push({ code, planId, durationDays, maxUses });
      }
      return created;
    },

    async listInstallerObjects() {
      return [];
    },

    async createInstallerSignedUrl() {
      return null;
    },

    async createInstallerUploadSignedUrl() {
      return null;
    }
  };
}
