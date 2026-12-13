const API_BASE = String(window.OWLAI_API_BASE || '').replace(/\/$/, '');
const WINDOWS_RELEASE_URL = 'https://github.com/omshukla684/owl.ai/releases/download/latest/OwlAI-Windows-Setup.zip';
const MAC_RELEASE_URL = 'https://github.com/omshukla684/owl.ai/releases/download/latest/OwlAI-macOS.dmg';

const state = {
  token: localStorage.getItem('owlai_token') || '',
  account: null,
  plans: [],
  downloads: null,
  authMode: 'login',
  activeTab: 'overview'
};

async function api(path, options = {}) {
  const headers = { ...(options.headers || {}) };
  if (state.token) headers.Authorization = `Bearer ${state.token}`;
  if (options.body && typeof options.body !== 'string') {
    headers['Content-Type'] = 'application/json';
    options.body = JSON.stringify(options.body);
  }
  const resp = await fetch(`${API_BASE}${path}`, { ...options, headers });
  const data = await resp.json().catch(() => ({}));
  if (!resp.ok) throw new Error(data.error || `Request failed (${resp.status})`);
  return data;
}

let toastTimer = null;
function showToast(msg, isError = false) {
  const el = document.getElementById('toast');
  el.textContent = msg;
  el.className = isError ? 'toast error' : 'toast';
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.add('hidden'), 4200);
}

function setTab(tab) {
  state.activeTab = tab;
  document.querySelectorAll('.nav-btn').forEach((b) => {
    b.classList.toggle('active', b.dataset.tab === tab);
  });
  document.querySelectorAll('.view').forEach((v) => v.classList.add('hidden'));
  document.getElementById(`view-${tab}`).classList.remove('hidden');

  if (tab === 'dashboard') renderDashboard();
  if (tab === 'admin') loadAdminData();
}

function renderHeaderAuth() {
  const box = document.getElementById('auth-header-actions');
  const adminTab = document.getElementById('tab-admin');
  if (!state.account) {
    adminTab.classList.add('hidden');
    box.innerHTML = `
      <button class="btn ghost" id="hdr-signin">Sign In</button>
      <button class="btn primary" id="hdr-trial">Start Free</button>
    `;
    document.getElementById('hdr-signin').onclick = () => openAuthModal('login');
    document.getElementById('hdr-trial').onclick = () => openAuthModal('register');
    return;
  }

  const { user, subscription } = state.account;
  adminTab.classList.toggle('hidden', user.role !== 'admin');
  box.innerHTML = `
    <span class="pill">${subscription?.plan_name || 'Free'}</span>
    <span class="muted small">${user.email}</span>
    <button class="btn ghost" id="hdr-logout">Sign Out</button>
  `;
  document.getElementById('hdr-logout').onclick = () => {
    state.token = '';
    state.account = null;
    localStorage.removeItem('owlai_token');
    renderHeaderAuth();
    renderDashboard();
    setTab('overview');
  };
}

function openAuthModal(mode = 'login') {
  state.authMode = mode;
  document.getElementById('auth-modal').classList.remove('hidden');
  updateAuthModalUi();
}

function updateAuthModalUi() {
  const isReg = state.authMode === 'register';
  document.getElementById('mode-login').classList.toggle('active', !isReg);
  document.getElementById('mode-register').classList.toggle('active', isReg);
  document.getElementById('auth-name').classList.toggle('hidden', !isReg);
  document.getElementById('auth-modal-title').textContent = isReg ? 'Create Owl AI Account' : 'Sign In to Owl AI';
  document.getElementById('auth-submit-btn').textContent = isReg ? 'Create Free Trial Account' : 'Sign In';
}

function renderPlans() {
  const grid = document.getElementById('plans-grid');
  grid.innerHTML = state.plans.map((p) => {
    const isPro = p.id === 'pro';
    const price = p.price_monthly_cents === 0 ? '$0' : `$${(p.price_monthly_cents / 100).toFixed(0)}<span class="muted small">/mo</span>`;
    const audio = p.audio_minutes_limit < 0 ? 'Unlimited' : `${p.audio_minutes_limit} min / mo`;
    const ai = p.ai_requests_limit < 0 ? 'Unlimited' : `${p.ai_requests_limit} answers / mo`;
    const scans = p.screen_scans_limit < 0 ? 'Unlimited' : `${p.screen_scans_limit} scans / mo`;

    return `
      <div class="card plan-card ${isPro ? 'featured' : ''}">
        <div>
          <div class="card-head">
            <span class="pill ${isPro ? '' : 'violet'}">${p.id.toUpperCase()}</span>
            ${isPro ? '<span class="pill">MOST POPULAR</span>' : ''}
          </div>
          <h3>${p.name}</h3>
          <div class="plan-price">${price}</div>
          <p class="muted small">${p.description}</p>
          <div class="kv-list">
            <div><span>Meeting Audio</span><strong>${audio}</strong></div>
            <div><span>AI Auto-Answers</span><strong>${ai}</strong></div>
            <div><span>Screen Vision</span><strong>${scans}</strong></div>
            <div><span>Screen-Share Stealth</span><strong>Included</strong></div>
          </div>
        </div>
        <button class="btn ${isPro ? 'primary' : 'ghost'} full plan-action" data-plan="${p.id}">
          ${p.id === 'free' ? 'Start 14-Day Free Trial' : 'Activate with License Key'}
        </button>
      </div>
    `;
  }).join('');

  grid.querySelectorAll('.plan-action').forEach((btn) => {
    btn.onclick = () => {
      if (!state.account) openAuthModal('register');
      else setTab('dashboard');
    };
  });
}

function renderDashboard() {
  const guest = document.getElementById('dashboard-guest');
  const authed = document.getElementById('dashboard-authed');
  if (!state.account) {
    guest.classList.remove('hidden');
    authed.classList.add('hidden');
    return;
  }

  guest.classList.add('hidden');
  authed.classList.remove('hidden');
  const { user, subscription, usage } = state.account;

  document.getElementById('sub-plan-name').textContent = subscription.plan_name;
  document.getElementById('sub-status-badge').textContent = subscription.status.toUpperCase();
  document.getElementById('sub-email').textContent = user.email;
  document.getElementById('sub-period-end').textContent = new Date(subscription.current_period_end).toLocaleDateString();
  document.getElementById('sub-license').textContent = subscription.license_key || '14-Day Trial';
  document.getElementById('usage-month').textContent = usage.periodYm;

  const audioMin = Math.round((usage.audio_seconds / 60) * 10) / 10;
  setQuotaBar('audio', audioMin, subscription.audio_minutes_limit, 'min');
  setQuotaBar('ai', usage.ai_requests, subscription.ai_requests_limit, '');
  setQuotaBar('scan', usage.screen_scans, subscription.screen_scans_limit, '');
}

function setQuotaBar(prefix, used, limit, unit) {
  const lbl = document.getElementById(`q-${prefix}-label`);
  const bar = document.getElementById(`q-${prefix}-bar`);
  if (limit < 0) {
    lbl.textContent = `${used} ${unit} / Unlimited`.trim();
    bar.style.width = '18%';
    return;
  }
  lbl.textContent = `${used} / ${limit} ${unit}`.trim();
  const pct = limit === 0 ? 100 : Math.min(100, Math.round((used / limit) * 100));
  bar.style.width = `${pct}%`;
}

async function loadAdminData() {
  if (!state.account || state.account.user.role !== 'admin') return;
  try {
    const [ov, usersRes, licRes] = await Promise.all([
      api('/api/admin/overview'),
      api('/api/admin/users'),
      api('/api/admin/licenses')
    ]);

    document.getElementById('admin-stats').innerHTML = `
      <div class="stat-card"><div class="muted small">Total Users</div><div class="stat-val">${ov.totalUsers}</div></div>
      <div class="stat-card"><div class="muted small">Active Subscriptions</div><div class="stat-val">${ov.activeSubs}</div></div>
      <div class="stat-card"><div class="muted small">Paid Plans</div><div class="stat-val">${ov.paidSubs}</div></div>
      <div class="stat-card"><div class="muted small">Monthly AI Calls</div><div class="stat-val">${ov.monthlyTotals.aiReqs + ov.monthlyTotals.scans}</div></div>
    `;

    const body = document.getElementById('admin-users-body');
    body.innerHTML = usersRes.users.map((u) => `
      <tr>
        <td><strong>${u.name}</strong><br/><span class="muted small">${u.email}</span></td>
        <td>${u.role}</td>
        <td><span class="pill">${u.plan_id || 'none'}</span></td>
        <td>${u.status || '—'}</td>
        <td>${u.current_period_end ? new Date(u.current_period_end).toLocaleDateString() : '—'}</td>
        <td class="mono small">${Math.round(u.audio_seconds / 60)}m / ${u.ai_requests} / ${u.screen_scans}</td>
        <td>
          <div class="inline-form">
            <select data-user-plan="${u.id}">
              <option value="free" ${u.plan_id === 'free' ? 'selected' : ''}>free</option>
              <option value="pro" ${u.plan_id === 'pro' ? 'selected' : ''}>pro</option>
              <option value="enterprise" ${u.plan_id === 'enterprise' ? 'selected' : ''}>enterprise</option>
            </select>
            <button class="btn primary assign-btn" data-user="${u.id}">Set 30d</button>
          </div>
        </td>
      </tr>
    `).join('');

    body.querySelectorAll('.assign-btn').forEach((btn) => {
      btn.onclick = async () => {
        const userId = Number(btn.dataset.user);
        const planId = body.querySelector(`select[data-user-plan="${userId}"]`).value;
        try {
          await api('/api/admin/subscriptions/assign', {
            method: 'POST',
            body: { userId, planId, status: 'active', durationDays: 30 }
          });
          showToast(`Assigned ${planId} (30 days) to user #${userId}`);
          loadAdminData();
        } catch (err) {
          showToast(err.message, true);
        }
      };
    });

    const keysBox = document.getElementById('generated-keys-box');
    keysBox.innerHTML = licRes.licenses.slice(0, 12).map((k) => `
      <span class="key-chip" title="Click to copy" data-copy="${k.code}">
        ${k.code} · ${k.plan_id} (${k.uses_count}/${k.max_uses})
      </span>
    `).join('');
    keysBox.querySelectorAll('.key-chip').forEach((chip) => {
      chip.onclick = () => {
        navigator.clipboard?.writeText(chip.dataset.copy);
        showToast(`Copied license key: ${chip.dataset.copy}`);
      };
    });
  } catch (err) {
    showToast(err.message, true);
  }
}

async function triggerDownload(kind) {
  const dl = state.downloads;
  if (kind === 'windows') {
    if (dl?.windows?.available) {
      window.open(`${API_BASE}/api/downloads/windows`, '_blank', 'noopener');
      return;
    }
    window.open(WINDOWS_RELEASE_URL, '_blank', 'noopener');
    return;
  }

  if (dl?.macos?.available) {
    window.open(`${API_BASE}/api/downloads/mac`, '_blank', 'noopener');
    return;
  }
  window.open(MAC_RELEASE_URL, '_blank', 'noopener');
}

function wirePreviewToggle() {
  const toggle = document.getElementById('stealth-sim-toggle');
  const canvas = document.getElementById('preview-canvas');
  if (!toggle || !canvas) return;
  toggle.querySelectorAll('.mode-btn').forEach((btn) => {
    btn.onclick = () => {
      toggle.querySelectorAll('.mode-btn').forEach((b) => b.classList.remove('active'));
      btn.classList.add('active');
      canvas.classList.toggle('is-shared', btn.dataset.mode === 'shared');
    };
  });
}

async function bootstrap() {
  wirePreviewToggle();

  document.querySelectorAll('.nav-btn').forEach((b) => {
    b.onclick = () => setTab(b.dataset.tab);
  });
  document.getElementById('nav-home').onclick = () => setTab('overview');
  document.getElementById('hero-open-auth').onclick = () => openAuthModal('register');
  document.getElementById('dash-signin-btn').onclick = () => openAuthModal('login');
  document.getElementById('auth-close').onclick = () => document.getElementById('auth-modal').classList.add('hidden');
  document.getElementById('auth-modal').onclick = (e) => {
    if (e.target.id === 'auth-modal') document.getElementById('auth-modal').classList.add('hidden');
  };
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') document.getElementById('auth-modal').classList.add('hidden');
  });

  document.getElementById('mode-login').onclick = () => { state.authMode = 'login'; updateAuthModalUi(); };
  document.getElementById('mode-register').onclick = () => { state.authMode = 'register'; updateAuthModalUi(); };

  document.getElementById('hero-download-win').onclick = () => triggerDownload('windows');
  document.getElementById('hero-download-mac').onclick = () => triggerDownload('mac');
  document.getElementById('card-dl-win').onclick = () => triggerDownload('windows');
  document.getElementById('card-dl-mac').onclick = () => triggerDownload('mac');
  document.getElementById('dash-dl-win').onclick = () => triggerDownload('windows');
  document.getElementById('dash-dl-mac').onclick = () => triggerDownload('mac');

  document.getElementById('auth-form').onsubmit = async (e) => {
    e.preventDefault();
    try {
      const email = document.getElementById('auth-email').value.trim();
      const password = document.getElementById('auth-password').value;
      const name = document.getElementById('auth-name').value.trim();
      const endpoint = state.authMode === 'register' ? '/api/auth/register' : '/api/auth/login';
      const data = await api(endpoint, { method: 'POST', body: { email, password, name } });
      state.token = data.token;
      localStorage.setItem('owlai_token', data.token);
      state.account = { user: data.user, subscription: data.subscription, usage: data.usage };
      document.getElementById('auth-modal').classList.add('hidden');
      renderHeaderAuth();
      setTab(data.user.role === 'admin' ? 'admin' : 'dashboard');
      showToast(`Signed in as ${data.user.email}`);
    } catch (err) {
      showToast(err.message, true);
    }
  };

  document.getElementById('redeem-form').onsubmit = async (e) => {
    e.preventDefault();
    try {
      const code = document.getElementById('redeem-code').value.trim();
      state.account = await api('/api/subscriptions/redeem', { method: 'POST', body: { licenseKey: code } });
      document.getElementById('redeem-code').value = '';
      renderHeaderAuth();
      renderDashboard();
      showToast(`Activated ${state.account.subscription.plan_name}!`);
    } catch (err) {
      showToast(err.message, true);
    }
  };

  document.getElementById('btn-refresh-sub').onclick = async () => {
    try {
      state.account = await api('/api/auth/me');
      renderHeaderAuth();
      renderDashboard();
      showToast('Subscription refreshed.');
    } catch (err) {
      showToast(err.message, true);
    }
  };

  document.getElementById('btn-cancel-sub').onclick = async () => {
    try {
      state.account = await api('/api/subscriptions/cancel', { method: 'POST' });
      renderHeaderAuth();
      renderDashboard();
      showToast('Subscription canceled.');
    } catch (err) {
      showToast(err.message, true);
    }
  };

  document.getElementById('gen-license-form').onsubmit = async (e) => {
    e.preventDefault();
    try {
      const planId = document.getElementById('lic-plan').value;
      const durationDays = Number(document.getElementById('lic-days').value);
      const maxUses = Number(document.getElementById('lic-uses').value);
      const count = Number(document.getElementById('lic-count').value);
      const res = await api('/api/admin/licenses', {
        method: 'POST',
        body: { planId, durationDays, maxUses, count }
      });
      showToast(`Generated ${res.created.length} key(s): ${res.created[0].code}`);
      loadAdminData();
    } catch (err) {
      showToast(err.message, true);
    }
  };

  document.getElementById('btn-admin-refresh').onclick = () => loadAdminData();

  try {
    const [plansRes, dlInfo] = await Promise.all([api('/api/plans'), api('/api/downloads/info')]);
    state.plans = plansRes.plans || [];
    state.downloads = dlInfo;
    renderPlans();
    document.getElementById('download-meta').textContent = 'Windows 10/11 (.zip) & macOS 13+ (.dmg) installers ready';
  } catch {
    document.getElementById('download-meta').textContent = 'Windows 10/11 (.zip) & macOS 13+ (.dmg) installers available';
  }

  if (state.token) {
    try {
      state.account = await api('/api/auth/me');
    } catch {
      state.token = '';
      localStorage.removeItem('owlai_token');
    }
  }
  renderHeaderAuth();
}

bootstrap();
