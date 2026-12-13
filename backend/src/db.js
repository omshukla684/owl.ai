import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { DatabaseSync } from 'node:sqlite';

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

export function createDatabase(dbPath, options = {}) {
  const dir = path.dirname(dbPath);
  if (dir && dir !== '.') {
    fs.mkdirSync(dir, { recursive: true });
  }

  const db = new DatabaseSync(dbPath);
  db.exec('PRAGMA journal_mode = WAL;');
  db.exec('PRAGMA foreign_keys = ON;');

  db.exec(`
    CREATE TABLE IF NOT EXISTS users (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      email TEXT NOT NULL UNIQUE,
      name TEXT NOT NULL,
      password_hash TEXT NOT NULL,
      role TEXT NOT NULL DEFAULT 'user',
      created_at TEXT NOT NULL
    );

    CREATE TABLE IF NOT EXISTS plans (
      id TEXT PRIMARY KEY,
      name TEXT NOT NULL,
      description TEXT NOT NULL,
      price_monthly_cents INTEGER NOT NULL,
      audio_minutes_limit INTEGER NOT NULL,
      ai_requests_limit INTEGER NOT NULL,
      screen_scans_limit INTEGER NOT NULL
    );

    CREATE TABLE IF NOT EXISTS subscriptions (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      user_id INTEGER NOT NULL UNIQUE REFERENCES users(id) ON DELETE CASCADE,
      plan_id TEXT NOT NULL REFERENCES plans(id),
      status TEXT NOT NULL,
      current_period_start TEXT NOT NULL,
      current_period_end TEXT NOT NULL,
      license_key TEXT,
      updated_at TEXT NOT NULL
    );

    CREATE TABLE IF NOT EXISTS license_keys (
      code TEXT PRIMARY KEY,
      plan_id TEXT NOT NULL REFERENCES plans(id),
      duration_days INTEGER NOT NULL,
      max_uses INTEGER NOT NULL DEFAULT 1,
      uses_count INTEGER NOT NULL DEFAULT 0,
      created_by INTEGER REFERENCES users(id),
      created_at TEXT NOT NULL
    );

    CREATE TABLE IF NOT EXISTS usage_monthly (
      user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
      period_ym TEXT NOT NULL,
      audio_seconds INTEGER NOT NULL DEFAULT 0,
      ai_requests INTEGER NOT NULL DEFAULT 0,
      screen_scans INTEGER NOT NULL DEFAULT 0,
      PRIMARY KEY (user_id, period_ym)
    );

    CREATE TABLE IF NOT EXISTS usage_logs (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
      kind TEXT NOT NULL,
      provider TEXT NOT NULL,
      model TEXT NOT NULL,
      units INTEGER NOT NULL,
      created_at TEXT NOT NULL
    );
  `);

  seedDefaults(db, options);
  return db;
}

function seedDefaults(db, options) {
  const upsertPlan = db.prepare(`
    INSERT INTO plans (id, name, description, price_monthly_cents, audio_minutes_limit, ai_requests_limit, screen_scans_limit)
    VALUES (?, ?, ?, ?, ?, ?, ?)
    ON CONFLICT(id) DO UPDATE SET
      name = excluded.name,
      description = excluded.description,
      price_monthly_cents = excluded.price_monthly_cents,
      audio_minutes_limit = excluded.audio_minutes_limit,
      ai_requests_limit = excluded.ai_requests_limit,
      screen_scans_limit = excluded.screen_scans_limit
  `);

  upsertPlan.run('free', 'Free Trial', 'Starter trial with live audio, auto-answers & screen scan', 0, 15, 25, 5);
  upsertPlan.run('pro', 'Owl Pro', 'Full meeting copilot for interviews and daily calls', 1900, 600, 1500, 300);
  upsertPlan.run('enterprise', 'Owl Unlimited', 'Unlimited audio, AI answers & screen scans for power users', 4900, -1, -1, -1);

  const adminEmail = (options.adminEmail || process.env.ADMIN_EMAIL || 'admin@owlai.local').toLowerCase().trim();
  const adminPassword = options.adminPassword || process.env.ADMIN_PASSWORD || 'Admin@123456';

  const existingAdmin = db.prepare('SELECT id FROM users WHERE email = ?').get(adminEmail);
  if (!existingAdmin) {
    const now = new Date().toISOString();
    const res = db
      .prepare('INSERT INTO users (email, name, password_hash, role, created_at) VALUES (?, ?, ?, ?, ?)')
      .run(adminEmail, 'Owl Admin', hashPassword(adminPassword), 'admin', now);

    const end = new Date(Date.now() + 3650 * 86400 * 1000).toISOString();
    db.prepare(
      'INSERT INTO subscriptions (user_id, plan_id, status, current_period_start, current_period_end, license_key, updated_at) VALUES (?, ?, ?, ?, ?, ?, ?)'
    ).run(res.lastInsertRowid, 'enterprise', 'active', now, end, 'ADMIN-ENTERPRISE', now);
  }
}

