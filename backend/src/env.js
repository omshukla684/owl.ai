import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const backendRoot = path.resolve(__dirname, '..');

export function loadEnvFile(envPath) {
  if (!fs.existsSync(envPath)) return;
  const content = fs.readFileSync(envPath, 'utf8');
  for (const rawLine of content.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line || line.startsWith('#')) continue;
    const eqIdx = line.indexOf('=');
    if (eqIdx <= 0) continue;
    const key = line.slice(0, eqIdx).trim();
    let val = line.slice(eqIdx + 1).trim();
    if ((val.startsWith('"') && val.endsWith('"')) || (val.startsWith("'") && val.endsWith("'"))) {
      val = val.slice(1, -1);
    }
    if (process.env[key] === undefined) {
      process.env[key] = val;
    }
  }
}

export function resolveBackendConfig() {
  const cwd = process.cwd();
  loadEnvFile(path.join(backendRoot, '.env'));
  loadEnvFile(path.join(cwd, '.env'));

  return {
    port: Number(process.env.PORT || 4000),
    jwtSecret: process.env.JWT_SECRET || 'change-this-secret-in-production-owlai',
    adminEmail: process.env.ADMIN_EMAIL || 'admin@owlai.local',
    adminPassword: process.env.ADMIN_PASSWORD || 'Admin@123456',

    // Direct Postgres (supports DATABASE_URL, Vercel POSTGRES_URL, or discrete PG* vars)
    databaseUrl: process.env.DATABASE_URL || process.env.POSTGRES_URL || process.env.POSTGRES_URL_NON_POOLING || '',
    pgHost: process.env.PGHOST || process.env.POSTGRES_HOST || '',
    pgPort: Number(process.env.PGPORT || 5432),
    pgDatabase: process.env.PGDATABASE || process.env.POSTGRES_DATABASE || 'postgres',
    pgUser: process.env.PGUSER || process.env.POSTGRES_USER || 'postgres',
    pgPassword: process.env.PGPASSWORD || process.env.POSTGRES_PASSWORD || '',

    // Supabase REST + Storage (supports both SUPABASE_URL and NEXT_PUBLIC_SUPABASE_URL)
    supabaseUrl: process.env.SUPABASE_URL || process.env.NEXT_PUBLIC_SUPABASE_URL || '',
    supabasePublishableKey: process.env.NEXT_PUBLIC_SUPABASE_PUBLISHABLE_KEY || process.env.SUPABASE_ANON_KEY || '',
    supabaseServiceKey: process.env.SUPABASE_SERVICE_ROLE_KEY || '',
    supabaseStorageBucket: process.env.SUPABASE_STORAGE_BUCKET || 'installers',

    // Managed AI Provider Keys
    defaultAiProvider: (process.env.DEFAULT_AI_PROVIDER || 'gemini').toLowerCase(),
    geminiApiKey: process.env.GEMINI_API_KEY || '',
    geminiSttModel: process.env.GEMINI_STT_MODEL || 'gemini-2.5-flash',
    geminiLlmModel: process.env.GEMINI_LLM_MODEL || 'gemini-2.5-flash',
    groqApiKey: process.env.GROQ_API_KEY || '',
    groqSttModel: process.env.GROQ_STT_MODEL || 'whisper-large-v3-turbo',
    groqLlmModel: process.env.GROQ_LLM_MODEL || 'llama-3.3-70b-versatile',
    openAiApiKey: process.env.OPENAI_API_KEY || '',
    openAiSttModel: process.env.OPENAI_STT_MODEL || 'whisper-1',
    openAiLlmModel: process.env.OPENAI_LLM_MODEL || 'gpt-4o-mini',

    // Optional external fallback URLs
    downloadWindowsUrl: process.env.DOWNLOAD_WINDOWS_URL || '',
    downloadMacUrl: process.env.DOWNLOAD_MAC_URL || ''
  };
}
