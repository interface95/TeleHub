'use strict';

const $ = selector => document.querySelector(selector);
const states = { ready: '可接码', idle: '未检测', cooldown: '限流冷却', invalid: '已失效', archived: '已结单' };
const recordLabels = { success: '成功', no_code: '暂无新码', error: '失败' };
const countryChoices = [
  ['UZ', 'UZ · 乌兹别克斯坦 (+998)'], ['CO', 'CO · 哥伦比亚 (+57)'], ['US', 'US · 美国 (+1)'], ['ID', 'ID · 印尼 (+62)'],
  ['ZA', 'ZA · 南非 (+27)'], ['PH', 'PH · 菲律宾 (+63)'], ['GB', 'GB · 英国 (+44)'], ['CA', 'CA · 加拿大 (+1)'],
  ['RU', 'RU · 俄罗斯 (+7)'], ['KZ', 'KZ · 哈萨克斯坦 (+7)'], ['KG', 'KG · 吉尔吉斯斯坦 (+996)'], ['BR', 'BR · 巴西 (+55)'],
  ['MX', 'MX · 墨西哥 (+52)'], ['SG', 'SG · 新加坡 (+65)'], ['NG', 'NG · 尼日利亚 (+234)'], ['TR', 'TR · 土耳其 (+90)']
];

let csrfToken = '';
let groups = [];
let accounts = [];
let totalAccounts = 0;
let accountCounts = { all: 0, ready: 0, idle: 0, cooldown: 0, invalid: 0, archived: 0, inStock: 0, exported: 0 };
let serviceConfig = {
  version: 1,
  publicApiEnabled: true,
  publicBaseUrl: location.origin,
  backupBaseUrl: '',
  linkPrefix: 'ly',
  htmlFetchMode: 'on_click',
  trustProxyHeaders: 'none',
  minIntervalSeconds: 5,
  perMinute: 12,
  dailyLimit: 500,
  cacheSeconds: 8,
  maxCodeAgeSeconds: 300,
  checkConcurrency: 3,
  recordRetentionDays: 30,
  defaultApiId: ''
};
let duckIpConfig = {
  apiBase: 'http://api.duckip.com/web_v1/ip/get-ip-v3',
  hasAppKey: false,
  maskedAppKey: '',
  countryCode: 'AUTO',
  rotationMode: 'PerAccount',
  lifeMinutes: 30,
  productType: 9,
  serverPublicIp: '',
  circuitOpen: false,
  circuitReason: null
};
let proxies = [];
const selected = new Map();
let page = 1;
let recordPage = 1;
let statusFilter = '';
let multiPhones = null;
let messageTimer;
let activeCheckController = null;

async function apiFetch(url, options = {}) {
  const method = (options.method || 'GET').toUpperCase();
  const headers = new Headers(options.headers || {});
  if (method !== 'GET' && method !== 'HEAD' && csrfToken) {
    headers.set('X-CSRF-TOKEN', csrfToken);
  }
  const res = await fetch(url, { ...options, headers, credentials: 'same-origin' });
  if (res.status === 401 && !url.startsWith('/api/auth/')) {
    showAuthGate(true);
    throw new Error('会话已失效，请重新登录');
  }
  if (res.status === 204) return null;
  const contentType = res.headers.get('content-type') || '';
  if (contentType.includes('application/json') || contentType.includes('application/problem+json')) {
    const data = await res.json();
    if (!res.ok) {
      const err = new Error(data.detail || data.title || `请求失败 (${res.status})`);
      err.status = res.status;
      err.data = data;
      throw err;
    }
    return data;
  }
  if (!res.ok) {
    throw new Error(`请求失败 (${res.status})`);
  }
  return res;
}

function element(tag, className = '', content = '') {
  const node = document.createElement(tag);
  node.className = className;
  node.textContent = content;
  return node;
}

function svg(tag, attributes = {}) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [k, v] of Object.entries(attributes)) node.setAttribute(k, v);
  return node;
}

function icon(name) {
  const node = svg('svg', { 'aria-hidden': true });
  node.append(svg('use', { href: '#icon-' + name }));
  return node;
}

function button(text, action, className = '', glyph = '') {
  const node = element('button', className, text);
  if (glyph) node.prepend(icon(glyph));
  node.onclick = action;
  return node;
}

function announce(message) {
  clearTimeout(messageTimer);
  const target = $('dialog').open ? $('#toast') : $('#notice');
  $('#notice').textContent = $('#toast').textContent = '';
  target.textContent = message;
  messageTimer = setTimeout(() => target.textContent = '', 3000);
}

function timestamp(value) {
  if (!value) return '—';
  const date = new Date(value);
  return date.toLocaleDateString('sv-SE').slice(5) + ' ' + date.toTimeString().slice(0, 8);
}

function cleanPhone(phone) {
  return String(phone || '').replace(/[^\d]/g, '');
}

function shortGuid(id) {
  return id.slice(0, 8) + '…' + id.slice(-6);
}

function buyerPageUrl(account, useBackup = false) {
  const rawBase = useBackup && serviceConfig.backupBaseUrl ? serviceConfig.backupBaseUrl : (serviceConfig.publicBaseUrl || location.origin);
  const base = rawBase.replace(/\/+$/, '');
  const prefix = (serviceConfig.linkPrefix || 'ly').replace(/^\/+|\/+$/g, '');
  return base + '/' + prefix + '/' + account.guid + '/GetHTML';
}

async function copyText(text, okMsg) {
  try {
    await navigator.clipboard.writeText(text);
    announce(okMsg);
  } catch {
    announce('请手动复制：' + text);
  }
}

function showAuthGate(initialized) {
  $('#auth-gate').hidden = false;
  $('#auth-err').textContent = '';
  $('#auth-password').value = '';
  $('#auth-password-confirm').value = '';
  if (initialized) {
    $('#auth-title').textContent = '管理员登录 · TeleHub';
    $('#auth-desc').textContent = '请输入管理员密码进入接码工作台。';
    $('#auth-password-confirm').hidden = true;
    $('#auth-password-confirm').required = false;
    $('#auth-submit').textContent = '登录';
  } else {
    $('#auth-title').textContent = '首次部署 · 初始化管理员密码';
    $('#auth-desc').textContent = '请设置至少 12 位的管理员密码（无默认弱密码）。';
    $('#auth-password-confirm').hidden = false;
    $('#auth-password-confirm').required = true;
    $('#auth-submit').textContent = '设置密码并进入';
  }
  $('#auth-gate').dataset.initialized = initialized ? '1' : '0';
  $('#auth-password').focus();
}

$('#auth-form').onsubmit = async event => {
  event.preventDefault();
  const initialized = $('#auth-gate').dataset.initialized === '1';
  const pwd = $('#auth-password').value;
  const confirmPwd = $('#auth-password-confirm').value;
  $('#auth-err').textContent = '';
  if (!initialized && (pwd.length < 12 || pwd !== confirmPwd)) {
    $('#auth-err').textContent = '密码长度须至少 12 位且两次输入一致';
    return;
  }
  try {
    const endpoint = initialized ? '/api/auth/login' : '/api/auth/setup';
    const data = await apiFetch(endpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ password: pwd })
    });
    csrfToken = data.csrfToken;
    $('#auth-gate').hidden = true;
    await bootstrapApp();
  } catch (err) {
    $('#auth-err').textContent = err.message || '认证失败';
  }
};

// 初始化状态筛选条
for (const [key, label] of Object.entries({ '': '全部', ...states })) {
  const chip = button(label, () => {
    statusFilter = key;
    page = 1;
    selected.clear();
    loadAccounts();
  }, 'metric');
  chip.dataset.status = key;
  chip.append(element('strong'));
  $('#accounts .stats').append(chip);
}
const stockSummaryBtn = button('现货库存概览', () => stockSummaryPanel(), 'link');
stockSummaryBtn.id = 'stock-summary-btn';
$('#accounts .stats').append(stockSummaryBtn);

for (const [code, label] of countryChoices) {
  $('#country-filter').add(new Option(label, code));
}

function syncGroupSelects() {
  const curFilter = $('#group').value;
  const curDefault = $('#default-group').value;
  $('#group').replaceChildren(new Option('全部', ''));
  $('#default-group').replaceChildren();
  for (const g of groups) {
    $('#group').add(new Option(g.name, String(g.id)));
    $('#default-group').add(new Option(g.name, String(g.id)));
  }
  $('#group').value = groups.some(g => String(g.id) === curFilter) ? curFilter : '';
  $('#default-group').value = groups.some(g => String(g.id) === curDefault) ? curDefault : (groups[0] ? String(groups[0].id) : '');
}

async function loadInitialData() {
  const [grps, sys, duck, staticList] = await Promise.all([
    apiFetch('/api/groups'),
    apiFetch('/api/settings'),
    apiFetch('/api/proxies/duckip'),
    apiFetch('/api/proxies/static')
  ]);
  groups = grps;
  serviceConfig = sys;
  duckIpConfig = duck;
  proxies = staticList;
  syncGroupSelects();
  syncServiceSettingsForm();
  syncDuckIpForm();
  renderProxies();
}

async function bootstrapApp() {
  await loadInitialData();
  await loadAccounts();
}

async function loadAccounts() {
  const params = new URLSearchParams();
  params.set('page', String(page));
  params.set('pageSize', $('#size').value);
  if ($('#group').value) params.set('groupId', $('#group').value);
  if ($('#country-filter').value) params.set('countryCode', $('#country-filter').value);
  if ($('#stock').value) params.set('stockState', $('#stock').value);
  if (statusFilter) params.set('status', statusFilter);
  const q = $('#query').value.trim();
  if (q) params.set('q', q);
  if (multiPhones?.length) params.set('phones', multiPhones.join(','));

  const data = await apiFetch('/api/accounts?' + params.toString());
  accounts = data.items;
  totalAccounts = data.total;
  accountCounts = data.counts;
  renderAccountsTable();
}

function identity(account) {
  const block = element('div', 'identity');
  const data = element('div');
  const title = element('b', '', account.name);
  title.append(element('span', 'country-tag', account.countryCode));
  if (account.stockState === 'exported') {
    const tag = element('span', 'stock-tag', '已出库');
    if (account.exportNote) tag.title = account.exportNote;
    title.append(tag);
  }
  if (!account.linkEnabled) title.append(element('span', 'link-off', '链接已停'));
  const sub = account.maskedPhone + (account.hasTwoFa ? ' · 2FA' : '');
  data.append(title, element('small', '', sub));
  block.append(element('span', 'avatar pic' + (account.id % 8)), data);
  return block;
}

function badge(stateKey, customLabel = '') {
  return element('span', 'badge ' + stateKey, customLabel || states[stateKey] || recordLabels[stateKey] || stateKey);
}

function guidBlock(account, full = false) {
  const block = element('div', 'guid');
  const value = element('code', '', full ? account.guid : shortGuid(account.guid));
  value.title = buyerPageUrl(account);
  const copy = button('', () => copyText(buyerPageUrl(account), '已复制买家接码链接'), 'copy', 'copy');
  copy.title = '复制买家接码链接';
  block.append(value, copy);
  return block;
}

function renderAccountsTable() {
  for (const chip of document.querySelectorAll('.metric')) {
    const key = chip.dataset.status;
    chip.setAttribute('aria-pressed', key === statusFilter);
    const val = key ? (accountCounts[key] ?? 0) : accountCounts.all;
    chip.querySelector('strong').textContent = String(val);
  }
  for (const select of document.querySelectorAll('.box select')) {
    if (select.selectedOptions[0]) {
      select.parentElement.querySelector('span').textContent = select.selectedOptions[0].text;
    }
  }
  const size = Number($('#size').value);
  const offset = (page - 1) * size;
  $('tbody').replaceChildren(...accounts.map((account, index) => row(account, offset + index + 1)));
  $('#empty').hidden = totalAccounts > 0;
  $('#empty-label').textContent = accountCounts.all ? '没有匹配的账号' : '暂无账号';
  $('#reset').textContent = accountCounts.all ? '清除筛选' : '导入 Session';
  $('#total').textContent = '共 ' + totalAccounts + ' 条';
  const pageCount = Math.ceil(totalAccounts / size);
  pagination($('#pages'), page, pageCount, number => {
    page = number;
    loadAccounts();
  });
  updateSelection();
}

function row(account, number) {
  const tr = element('tr');
  const check = element('input');
  check.type = 'checkbox';
  check.checked = selected.has(account.id);
  check.onchange = () => {
    if (check.checked) selected.set(account.id, account);
    else selected.delete(account.id);
    updateSelection();
  };
  const actions = element('div', 'row-actions');
  const more = button('', event => toggleAccountMenu(account, event.currentTarget), 'more', 'more');
  const detail = button('详情', () => details(account.id), 'link row-action', 'eye');
  const api = button('接码', () => apiPreview(account), 'link row-action', 'code');
  actions.append(detail, api, more);

  const statusWrap = element('div', 'status-stack');
  statusWrap.append(badge(account.status));
  if (account.maxSuccessPulls) {
    statusWrap.append(element('span', 'status-sub', '已取 ' + account.successPullCount + '/' + account.maxSuccessPulls + ' 次'));
  }

  const lastWrap = element('div');
  lastWrap.append(element('span', 'last', timestamp(account.lastPulledAt)));
  if (account.lastCode) {
    lastWrap.append(document.createElement('br'), element('span', 'code-pill', account.lastCode));
  }

  tr.insertCell().append(check);
  tr.append(element('td', 'record-number', String(number)));
  for (const item of [identity(account), guidBlock(account), element('span', '', account.group.name), statusWrap, lastWrap, actions]) {
    const td = tr.insertCell();
    td.append(item);
  }
  return tr;
}

function updateSelection() {
  const all = $('#all');
  const checked = accounts.filter(a => selected.has(a.id)).length;
  all.checked = accounts.length > 0 && checked === accounts.length;
  all.indeterminate = checked > 0 && checked < accounts.length;
  all.disabled = !accounts.length;
  $('#bulk').hidden = !selected.size;
  $('#quantity').textContent = '已选 ' + selected.size + ' 个账号';
  $('#select-matches').hidden = true;
  $('#export-file').disabled = $('#export-api').disabled = !accounts.length && !selected.size;
  $('#api').disabled = !accountCounts.all;
}

function pagination(pages, current, count, changePage) {
  pages.replaceChildren();
  if (!count) return;
  const add = (num, glyph = '') => {
    const btn = button(glyph ? '' : String(num), () => changePage(num), '', glyph);
    btn.disabled = num < 1 || num > count;
    if (!glyph && num === current) btn.setAttribute('aria-current', 'page');
    pages.append(btn);
  };
  add(current - 1, 'left');
  for (let i = 1; i <= count; i++) {
    if (count <= 5 || i === 1 || i === count || Math.abs(current - i) <= 1) add(i);
    else if (pages.lastChild.tagName === 'BUTTON') pages.append(element('span', '', '…'));
  }
  add(current + 1, 'right');
}

function openPanel(title, ...content) {
  if (activeCheckController) {
    activeCheckController.abort();
    activeCheckController = null;
  }
  $('#title').replaceChildren(icon('settings'), title);
  $('#toast').textContent = '';
  $('#body').replaceChildren(...content);
  if (!$('dialog').open) $('dialog').showModal();
}

function dialogActions(confirm) {
  const actions = element('div', 'dialog-actions');
  actions.append(button('取消', () => $('dialog').close(), 'box'), confirm);
  return actions;
}

// 导入真实 Session / 文件夹 / Zip
function importPanel() {
  const drop = element('div', 'upload-drop');
  const folderInput = element('input');
  folderInput.type = 'file';
  folderInput.multiple = true;
  folderInput.webkitdirectory = true;
  folderInput.hidden = true;

  const fileInput = element('input');
  fileInput.type = 'file';
  fileInput.multiple = true;
  fileInput.accept = '.session,.json,.zip';
  fileInput.hidden = true;

  const btns = element('div', 'upload-btns');
  btns.append(
    button('选择文件夹（推荐）', () => folderInput.click(), 'box', 'folder'),
    button('选择文件 / .zip', () => fileInput.click(), 'box', 'upload'),
    folderInput,
    fileInput
  );
  const hint = element('span', '', '可直接将整个账号文件夹（如 573027224929）拖入此处，自动配对 .session + .json');
  drop.append(hint, btns);

  const previewBox = element('div', 'upload-preview');
  previewBox.hidden = true;
  const collected = new Map();

  function isIgnoredFile(name) {
    const base = name.split('/').pop() || '';
    return !base || base === '.DS_Store' || base === 'Thumbs.db' || base === 'desktop.ini' || base.startsWith('._');
  }

  function addFiles(list) {
    for (const f of list) {
      const rel = (f.webkitRelativePath || f.relativePath || f.name).replace(/^\/+/, '');
      if (isIgnoredFile(rel)) continue;
      const ext = rel.split('.').pop()?.toLowerCase();
      if (!['session', 'json', 'zip'].includes(ext)) continue;
      collected.set(rel, { file: f, path: rel });
    }
    renderPreview();
  }

  function renderPreview() {
    if (!collected.size) {
      previewBox.hidden = true;
      return;
    }
    const pairs = new Map();
    const zips = [];
    for (const item of collected.values()) {
      const ext = item.path.split('.').pop()?.toLowerCase();
      if (ext === 'zip') {
        zips.push(item.path);
        continue;
      }
      const key = item.path.replace(/\.(session|json)$/i, '');
      const cur = pairs.get(key) || { session: false, json: false };
      if (ext === 'session') cur.session = true;
      if (ext === 'json') cur.json = true;
      pairs.set(key, cur);
    }
    previewBox.hidden = false;
    previewBox.replaceChildren();
    for (const [key, st] of pairs.entries()) {
      const row = element('div', 'upload-preview-row');
      const label = st.session && st.json ? '已配对 (.session + .json)' : st.session ? '仅 .session' : '仅 .json';
      row.append(element('span', '', key), badge(st.session && st.json ? 'ready' : 'idle', label));
      previewBox.append(row);
    }
    for (const z of zips) {
      const row = element('div', 'upload-preview-row');
      row.append(element('span', '', z), badge('ready', 'ZIP 批量包'));
      previewBox.append(row);
    }
  }

  async function readEntry(entry, prefix = '') {
    if (entry.isFile) {
      const file = await new Promise(resolve => entry.file(resolve));
      file.relativePath = prefix + entry.name;
      addFiles([file]);
      return;
    }
    if (entry.isDirectory) {
      const reader = entry.createReader();
      const allEntries = [];
      while (true) {
        const batch = await new Promise(resolve => reader.readEntries(resolve));
        if (!batch.length) break;
        allEntries.push(...batch);
      }
      for (const child of allEntries) {
        await readEntry(child, prefix + entry.name + '/');
      }
    }
  }

  drop.ondragover = e => {
    e.preventDefault();
    drop.classList.add('dragover');
  };
  drop.ondragleave = () => drop.classList.remove('dragover');
  drop.ondrop = async e => {
    e.preventDefault();
    drop.classList.remove('dragover');
    const items = e.dataTransfer?.items;
    if (items?.length && items[0].webkitGetAsEntry) {
      for (const item of items) {
        const entry = item.webkitGetAsEntry();
        if (entry) await readEntry(entry);
      }
      return;
    }
    if (e.dataTransfer?.files?.length) addFiles(e.dataTransfer.files);
  };
  folderInput.onchange = () => addFiles(folderInput.files);
  fileInput.onchange = () => addFiles(fileInput.files);

  const groupSel = element('select', 'account-select');
  for (const g of groups) groupSel.add(new Option(g.name, String(g.id)));
  groupSel.value = $('#group').value || $('#default-group').value || (groups[0] ? String(groups[0].id) : '');

  const defaultTwoFa = element('input', 'account-select');
  defaultTwoFa.placeholder = '可选：默认统一 2FA 密码（如 bb999）';

  const limitInput = element('input', 'account-select');
  limitInput.type = 'number';
  limitInput.min = '1';
  limitInput.placeholder = '可选：最大成功取码次数';

  const submit = button('开始导入', async () => {
    if (!collected.size) {
      announce('请先选择或拖入要导入的文件夹 / Session 文件');
      return;
    }
    submit.disabled = true;
    submit.textContent = '正在解析导入…';
    try {
      const fd = new FormData();
      fd.append('groupId', groupSel.value);
      if (defaultTwoFa.value.trim()) fd.append('defaultTwoFa', defaultTwoFa.value.trim());
      if (limitInput.value) fd.append('maxSuccessPulls', limitInput.value);
      for (const item of collected.values()) {
        fd.append('files', item.file, item.path);
        fd.append('paths', item.path);
      }

      const res = await apiFetch('/api/accounts/import', { method: 'POST', body: fd });
      $('dialog').close();
      await loadAccounts();
      announce(`导入完成：成功 ${res.importedCount} 个，跳过/失败 ${res.failedCount} 个`);
    } catch (err) {
      announce(err.message);
    } finally {
      submit.disabled = false;
      submit.textContent = '开始导入';
    }
  }, 'primary');

  openPanel('批量导入 Session',
    element('p', '', '支持整文件夹拖拽/选择（自动配对 .session + .json 并过滤系统隐藏文件）及 .zip 批量包。重复手机号默认跳过不覆盖现有 GUID。'),
    drop,
    previewBox,
    element('h3', '', '导入到分组'), groupSel,
    element('h3', '', '默认统一 2FA（可选）'), defaultTwoFa,
    element('h3', '', '最大成功取码次数（可选）'), limitInput,
    dialogActions(submit));
}

// 账号详情查看与编辑
async function details(accountId) {
  try {
    const account = await apiFetch('/api/accounts/' + accountId);
    const info = element('dl');
    const phoneRow = element('div', 'guid');
    phoneRow.append(element('code', '', account.phone), button('', () => copyText(account.phone, '已复制手机号'), 'copy', 'copy'));

    const twoFaRow = element('div', 'guid');
    twoFaRow.append(element('code', '', account.twoFactorPassword || '未设置'));
    if (account.twoFactorPassword) {
      twoFaRow.append(button('', () => copyText(account.twoFactorPassword, '已复制 2FA'), 'copy', 'copy'));
    }

    const fileQuotaText = `${account.fileDownloadCount || 0} / ${account.maxFileDownloads ?? serviceConfig.defaultMaxFileDownloads ?? '不限'}`;
    for (const [label, val] of [
      ['完整手机号', phoneRow],
      ['2FA 密码', twoFaRow],
      ['设备指纹', element('span', 'muted', account.deviceSummary || '默认')],
      ['文件下载次数', element('span', 'muted', fileQuotaText)],
      ['接码链接', guidBlock(account, true)],
      ['当前状态', badge(account.status)]
    ]) {
      const dd = element('dd');
      dd.append(val);
      info.append(element('dt', '', label), dd);
    }

    const editGrid = element('div', 'detail-edit-grid');
    const countrySel = element('select', 'box');
    for (const [c, l] of countryChoices) countrySel.add(new Option(l, c));
    if (!countryChoices.some(([c]) => c === account.countryCode)) {
      countrySel.add(new Option(account.countryCode, account.countryCode));
    }
    countrySel.value = account.countryCode;

    const linkSel = element('select', 'box');
    linkSel.add(new Option('已启用', '1'));
    linkSel.add(new Option('已停用', '0'));
    linkSel.value = account.linkEnabled ? '1' : '0';

    const twoFaInput = element('input', 'box');
    twoFaInput.value = account.twoFactorPassword || '';

    const proxySel = element('select', 'box');
    proxySel.add(new Option('默认跟随达可云同国住宅代理', ''));
    for (const p of proxies.filter(x => x.enabled)) {
      proxySel.add(new Option(`静态 · ${p.name} (${p.protocol})`, String(p.id)));
    }
    proxySel.value = account.staticProxyId ? String(account.staticProxyId) : '';

    const stockSel = element('select', 'box');
    stockSel.add(new Option('在库未出', 'in_stock'));
    stockSel.add(new Option('已出库', 'exported'));
    stockSel.value = account.stockState;

    const noteInput = element('input', 'box');
    noteInput.value = account.exportNote || '';
    noteInput.placeholder = '出库备注/买家单号';

    const maxFileInput = element('input', 'box');
    maxFileInput.type = 'number';
    maxFileInput.min = '0';
    maxFileInput.value = account.maxFileDownloads ?? '';
    maxFileInput.placeholder = '留空跟随全局默认，0 为停用';

    for (const [lbl, ctrl] of [
      ['归属国家', countrySel],
      ['链接状态', linkSel],
      ['2FA 密码', twoFaInput],
      ['代理策略', proxySel],
      ['库存状态', stockSel],
      ['出库备注', noteInput],
      ['文件下载上限', maxFileInput]
    ]) {
      const f = element('label', 'field');
      f.append(element('span', '', lbl), ctrl);
      editGrid.append(f);
    }

    const saveBtn = button('保存修改', async () => {
      try {
        await apiFetch('/api/accounts/' + account.id, {
          method: 'PATCH',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            version: account.version,
            countryCode: countrySel.value,
            linkEnabled: linkSel.value === '1',
            twoFactorPassword: twoFaInput.value.trim() || null,
            staticProxyId: proxySel.value ? Number(proxySel.value) : null,
            stockState: stockSel.value,
            exportNote: noteInput.value.trim() || null,
            maxFileDownloads: maxFileInput.value === '' ? null : Number(maxFileInput.value)
          })
        });
        $('dialog').close();
        await loadAccounts();
        announce('已保存账号修改');
      } catch (err) {
        announce(err.message);
      }
    }, 'primary');

    openPanel('账号详情', identity(account), info, editGrid, dialogActions(saveBtn));
  } catch (err) {
    announce(err.message);
  }
}

// 出库前查号（受控并发 + 中止剩余）
async function preExportCheckPanel(targets) {
  if (!targets.length) return;
  activeCheckController = new AbortController();
  const signal = activeCheckController.signal;

  const summary = element('div', 'check-summary');
  const totalNum = element('strong', '', String(targets.length));
  const passNum = element('strong', '', '0');
  const failNum = element('strong', '', '0');
  for (const [cls, lbl, num] of [['', '本次查号', totalNum], ['pass', '正常可出库', passNum], ['fail', '异常不可出库', failNum]]) {
    const b = element('div', 'check-stat ' + cls);
    b.append(element('small', '', lbl), num);
    summary.append(b);
  }

  const statusText = element('p', 'subnote', '正在通过同国住宅代理连接 Telegram 验活（get_me）…');
  const list = element('ul', 'check-list');
  const abortBtn = button('中止剩余', () => {
    activeCheckController?.abort();
    abortBtn.disabled = true;
    statusText.textContent = '已发送中止信号，不再继续消耗代理';
  }, 'box');
  const closeBtn = button('关闭', () => $('dialog').close(), 'primary');

  openPanel('出库前查号', summary, statusText, list, dialogActions(closeBtn));
  $('#body .dialog-actions').prepend(abortBtn);

  let readyCount = 0;
  let failCount = 0;
  const chunkSize = Math.max(1, serviceConfig.checkConcurrency || 3);
  try {
    for (let i = 0; i < targets.length; i += chunkSize) {
      if (signal.aborted) break;
      const chunk = targets.slice(i, i + chunkSize).map(a => ({ id: a.id, version: a.version }));
      const res = await apiFetch('/api/accounts/pre-export-check', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ targets: chunk }),
        signal
      });
      for (const item of res.items) {
        if (item.exportable) readyCount++;
        else failCount++;
        const li = element('li');
        li.append(element('span', '', item.name), badge(item.exportable ? 'ready' : 'invalid', item.exportable ? '正常可出库' : (item.reason || '异常不可出库')));
        list.append(li);
      }
      passNum.textContent = String(readyCount);
      failNum.textContent = String(failCount);
    }
    statusText.textContent = `查号完成：正常可出库 ${readyCount} 个，异常 ${failCount} 个`;
    abortBtn.disabled = true;
    await loadAccounts();
  } catch (err) {
    if (err.name !== 'AbortError') {
      statusText.textContent = '查号中断：' + err.message;
    }
  }
}

// 导出 API / 导出文件
function exportPanel(kind, selectedOnly = false, singleAccount = null) {
  const isFile = kind === 'accounts';
  const items = singleAccount ? [singleAccount] : (selected.size ? [...selected.values()] : accounts);
  if (!items.length) {
    announce('当前没有可导出的账号');
    return;
  }
  const format = element('select', 'account-select');
  if (isFile) {
    format.add(new Option('CSV · 适合 Excel', 'csv'));
    format.add(new Option('JSON · 结构化数据', 'json'));
  } else {
    format.add(new Option('TXT · 行业出货（手机号|接码链接）', 'pipe'));
    format.add(new Option('TXT · 含 2FA（手机号|接码链接|2FA）', 'pipe_2fa'));
    format.add(new Option('TXT · 纯接码链接', 'txt'));
    format.add(new Option('CSV · 完整表格', 'csv'));
  }
  const useBackupCheck = element('input');
  useBackupCheck.type = 'checkbox';
  const useBackupLabel = element('label', 'inline-check');
  useBackupLabel.append(useBackupCheck, '使用备用域名拼接接码链接');

  const markCheck = element('input');
  markCheck.type = 'checkbox';
  markCheck.checked = !isFile;
  const markLabel = element('label', 'inline-check');
  markLabel.append(markCheck, '导出后自动标记为「已出库」（防一号两卖）');
  const noteInput = element('input', 'account-select');
  noteInput.placeholder = '出库备注（可选，如买家名/订单号）';

  const warnParts = [];
  const idleCnt = items.filter(a => a.status === 'idle').length;
  const invalidCnt = items.filter(a => a.status === 'invalid' || a.status === 'archived').length;
  const exportedCnt = items.filter(a => a.stockState === 'exported').length;
  if (idleCnt) warnParts.push(`${idleCnt} 个未检测`);
  if (invalidCnt) warnParts.push(`${invalidCnt} 个已失效/已结单`);
  if (exportedCnt) warnParts.push(`${exportedCnt} 个已出库（防重卖）`);
  const alertBox = warnParts.length
    ? element('div', 'export-alert', `提醒：所选包含 ${warnParts.join('、')}，建议先查号或过滤后再出库。`)
    : null;

  const downloadBtn = button('下载导出', async () => {
    try {
      const res = await apiFetch('/api/accounts/export', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          kind,
          format: format.value,
          targets: items.map(a => ({ id: a.id, version: a.version })),
          markExported: !isFile && markCheck.checked,
          exportNote: noteInput.value.trim() || null,
          useBackupDomain: !isFile && useBackupCheck.checked
        })
      });
      const blob = await res.blob();
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob);
      a.download = `TeleHub-${kind}-${items.length}.${format.value === 'json' ? 'json' : format.value === 'csv' ? 'csv' : 'txt'}`;
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 10000);
      $('dialog').close();
      await loadAccounts();
      announce('导出成功');
    } catch (err) {
      announce(err.message);
    }
  }, 'primary', 'download');

  openPanel(isFile ? '导出文件' : '导出 API',
    element('p', '', `将导出当前选中的 ${items.length} 个账号。`),
    ...(alertBox ? [alertBox] : []),
    element('h3', '', '导出格式'), format,
    ...(!isFile && serviceConfig.backupBaseUrl ? [useBackupLabel] : []),
    ...(!isFile ? [markLabel, noteInput] : []),
    dialogActions(downloadBtn));
}

// 批量操作封装
async function runBatch(action, targets, extra = {}, okMsg = '操作成功') {
  try {
    await apiFetch('/api/accounts/batch', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        action,
        targets: targets.map(a => ({ id: a.id, version: a.version })),
        ...extra
      })
    });
    selected.clear();
    $('dialog').close();
    await loadAccounts();
    announce(okMsg);
  } catch (err) {
    announce(err.message);
  }
}

function stockSummaryPanel() {
  apiFetch('/api/accounts/stock-summary').then(rows => {
    const table = element('table', 'stock-grid');
    const thead = document.createElement('thead');
    const hr = document.createElement('tr');
    for (const c of ['国家', '可售现货', '在库未测', '已出库', '总计']) hr.append(element('th', '', c));
    thead.append(hr);
    table.append(thead);
    const tbody = document.createElement('tbody');
    for (const r of rows) {
      const tr = element('tr', 'clickable');
      tr.onclick = () => {
        $('#country-filter').value = r.countryCode;
        $('#stock').value = 'in_stock';
        statusFilter = 'ready';
        page = 1;
        $('dialog').close();
        loadAccounts();
      };
      tr.append(
        element('td', '', r.countryCode),
        element('td', 'stock-ready-num', String(r.readyInStock)),
        element('td', '', String(r.idleInStock)),
        element('td', '', String(r.exported)),
        element('td', '', String(r.total))
      );
      tbody.append(tr);
    }
    table.append(tbody);
    openPanel('按国家现货库存概览', element('p', '', '点击任意国家行立即筛选该国在库可接码现货。'), table, dialogActions(button('关闭', () => $('dialog').close(), 'primary')));
  }).catch(err => announce(err.message));
}

function multiLookupPanel() {
  const area = element('textarea', 'multi-input');
  area.placeholder = '每行粘贴手机号或 手机号|接码链接';
  const btn = button('筛选命中账号', async () => {
    const phones = area.value.split(/\r?\n/).map(l => cleanPhone(l.split('|')[0])).filter(p => p.length >= 7);
    if (!phones.length) {
      announce('未识别到有效手机号');
      return;
    }
    multiPhones = phones;
    page = 1;
    $('dialog').close();
    await loadAccounts();
  }, 'primary');
  openPanel('多号批量定位', area, dialogActions(btn));
}

function moveGroup(targets) {
  const sel = element('select', 'account-select');
  for (const g of groups) sel.add(new Option(g.name, String(g.id)));
  const newName = element('input', 'box');
  newName.placeholder = '或输入新分组名称';
  const addBtn = button('新建分组', async () => {
    if (!newName.value.trim()) return;
    try {
      const created = await apiFetch('/api/groups', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: newName.value.trim() })
      });
      groups.push(created);
      syncGroupSelects();
      sel.add(new Option(created.name, String(created.id)));
      sel.value = String(created.id);
      newName.value = '';
    } catch (err) {
      announce(err.message);
    }
  }, 'box');
  const rowDiv = element('div', 'new-group-row');
  rowDiv.append(newName, addBtn);
  const confirm = button('确认移动', () => runBatch('move', targets, { groupId: Number(sel.value) }, '已移动分组'), 'primary');
  openPanel('移动分组', sel, rowDiv, dialogActions(confirm));
}

function apiPreview(account) {
  const current = account || accounts[0];
  if (!current) return;
  const input = element('input', 'box');
  input.value = current.guid;
  const pre = element('pre', '', '点击下方按钮通过真实代理拉取一次 777000 验证码…');
  const pullBtn = button('立即拉取验证码', async () => {
    pullBtn.disabled = true;
    pre.textContent = '正在连接 Telegram (777000)…';
    try {
      const data = await apiFetch(`/api/v1/code/${encodeURIComponent(input.value.trim())}?preview=1&waitSeconds=5`);
      pre.textContent = JSON.stringify(data, null, 2);
      await loadAccounts();
    } catch (err) {
      pre.textContent = JSON.stringify(err.data || { error: err.message }, null, 2);
    } finally {
      pullBtn.disabled = false;
    }
  }, 'primary');
  const openBuyer = button('打开买家极简页', () => window.open(buyerPageUrl({ guid: input.value.trim() }), '_blank', 'noopener'), 'box');
  openPanel('接码预览', input, pre, dialogActions(pullBtn));
  $('#body .dialog-actions').prepend(openBuyer);
}

// 行内更多菜单
const accountMenu = $('#account-menu');
const dynamicMenuSheet = new CSSStyleSheet();
document.adoptedStyleSheets = [...document.adoptedStyleSheets, dynamicMenuSheet];
let menuTrigger = null;
function closeAccountMenu() {
  if (!menuTrigger) return;
  menuTrigger = null;
  accountMenu.hidden = true;
}
function toggleAccountMenu(account, trigger) {
  if (menuTrigger === trigger) {
    closeAccountMenu();
    return;
  }
  menuTrigger = trigger;
  const items = [
    ['出库前查号', 'check', () => preExportCheckPanel([account])],
    ['复制出货文案', 'link', async () => {
      try {
        const d = await apiFetch('/api/accounts/' + account.id);
        const text = `${d.phone}|${buyerPageUrl(d)}` + (d.twoFactorPassword ? `\n2fa：${d.twoFactorPassword}` : '');
        await copyText(text, '已复制出货文案（完整手机号|接码链接）');
      } catch (err) {
        announce(err.message);
      }
    }],
    [account.linkEnabled ? '停用接码链接' : '启用接码链接', 'lock', () => runBatch('setLinkEnabled', [account], { linkEnabled: !account.linkEnabled })],
    ...(account.stockState === 'exported' ? [['退回在库', 'reset', () => runBatch('returnToStock', [account], { rotateGuid: true }, '已退回在库并重置 GUID')]] : []),
    ...(account.status !== 'archived' ? [['结单销毁 Session', 'lock', () => runBatch('archiveSession', [account], {}, '已结单销毁 Session')]] : []),
    ['导出 API', 'download', () => exportPanel('api', true, account)],
    ['重置 GUID', 'reset', () => runBatch('rotateGuid', [account], {}, '已重置 GUID')],
    ['移动分组', 'folder', () => moveGroup([account])],
    ['删除账号', 'trash', () => confirmDeleteAccounts([account])]
  ];
  accountMenu.replaceChildren(...items.map(([label, glyph, fn]) => {
    const b = button(label, () => { closeAccountMenu(); fn(); }, '', glyph);
    if (glyph === 'trash') b.classList.add('delete-item');
    return b;
  }));
  const rect = trigger.getBoundingClientRect();
  accountMenu.hidden = false;
  const top = Math.min(innerHeight - accountMenu.offsetHeight - 8, rect.bottom + 4);
  const left = Math.max(8, rect.right - accountMenu.offsetWidth);
  dynamicMenuSheet.replaceSync(`#account-menu { top: ${top}px; left: ${left}px; }`);
}
document.addEventListener('click', e => {
  if (menuTrigger && !accountMenu.contains(e.target) && !menuTrigger.contains(e.target)) closeAccountMenu();
});

// 达可云与静态代理
function syncDuckIpForm() {
  $('#duck-api').value = duckIpConfig.apiBase;
  $('#duck-key').value = '';
  $('#duck-key').placeholder = duckIpConfig.hasAppKey ? `已配置 (${duckIpConfig.maskedAppKey})，留空保持不变` : '请输入达可云 AppKey';
  $('#duck-country').value = duckIpConfig.countryCode;
  $('#duck-rotation').value = duckIpConfig.rotationMode;
  $('#duck-life').value = String(duckIpConfig.lifeMinutes);
  $('#duck-pt').value = String(duckIpConfig.productType);
  $('#server-public-ip').textContent = duckIpConfig.serverPublicIp || '未知';
  $('#settings-ip').textContent = duckIpConfig.serverPublicIp || '未知';
  const healthText = duckIpConfig.circuitOpen ? `已熔断（${duckIpConfig.circuitReason || '故障'}）` : '正常（未熔断）';
  $('#duckip-health').textContent = healthText;
  if ($('#settings-health')) $('#settings-health').textContent = healthText;
}

$('#duckip-toggle').onclick = () => {
  const editing = $('#duckip-config').hidden;
  $('#duckip-config').hidden = !editing;
  $('#duckip-save').hidden = !editing;
  $('#duckip-toggle').textContent = editing ? '取消' : '设置';
};

$('#duckip-save').onclick = async () => {
  try {
    duckIpConfig = await apiFetch('/api/proxies/duckip', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        apiBase: $('#duck-api').value.trim(),
        appKey: $('#duck-key').value.trim() || null,
        countryCode: $('#duck-country').value,
        rotationMode: $('#duck-rotation').value,
        lifeMinutes: Number($('#duck-life').value) || 30,
        productType: Number($('#duck-pt').value) || 9
      })
    });
    syncDuckIpForm();
    $('#duckip-config').hidden = true;
    $('#duckip-save').hidden = true;
    $('#duckip-toggle').textContent = '设置';
    announce('已保存达可云配置');
  } catch (err) {
    announce(err.message);
  }
};

$('#duckip-test').onclick = async () => {
  const box = $('#duckip-result');
  box.hidden = false;
  box.className = 'duckip-result';
  box.textContent = '正在通过 250ms 全局节流锁测试提取并核验真实出口国家…';
  try {
    const res = await apiFetch('/api/proxies/duckip/test', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ countryCode: $('#duck-country').value === 'AUTO' ? 'US' : $('#duck-country').value })
    });
    if (res.ok) {
      box.className = 'duckip-result ok';
      box.textContent = `提取与核验通过：${res.proxyNode} ｜ 实测出口 ${res.exitIp} (${res.exitCountry}) ｜ 耗时 ${res.durationMs}ms`;
    } else {
      box.className = 'duckip-result fail';
      box.textContent = `测试失败：${res.errorDetail || '未知错误'}（耗时 ${res.durationMs}ms）`;
    }
  } catch (err) {
    box.className = 'duckip-result fail';
    box.textContent = err.message;
  }
};

function renderProxies() {
  const enabled = proxies.filter(p => p.enabled).length;
  $('#proxy-count').textContent = `共 ${proxies.length} 个静态代理`;
  $('#enabled-count').textContent = `${enabled} 已启用`;
  $('#disabled-count').textContent = `${proxies.length - enabled} 已停用`;
  $('#nodes').replaceChildren(...proxies.map((proxy, idx) => {
    const line = element('div', 'entry');
    const nameWrap = element('div');
    nameWrap.append(element('b', 'node-name', proxy.name), element('div', 'status-sub', `${proxy.host}:${proxy.port}`));
    const actions = element('div', 'row-actions');
    actions.append(
      button(proxy.enabled ? '停用' : '启用', async () => {
        await apiFetch('/api/proxies/static/' + proxy.id, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ ...proxy, password: null, enabled: !proxy.enabled })
        });
        proxies = await apiFetch('/api/proxies/static');
        renderProxies();
      }, 'link'),
      button('编辑', () => proxyPanel(proxy), 'link'),
      button('删除', async () => {
        await apiFetch('/api/proxies/static/' + proxy.id, { method: 'DELETE' });
        proxies = await apiFetch('/api/proxies/static');
        renderProxies();
      }, 'link')
    );
    line.append(
      element('span', 'record-number', String(idx + 1)),
      nameWrap,
      element('span', 'protocol', proxy.protocol),
      element('span', 'badge ' + (proxy.enabled ? 'ready' : 'idle'), proxy.enabled ? '已启用' : '已停用'),
      actions
    );
    return line;
  }));
}

function proxyPanel(proxy = null) {
  const name = element('input', 'account-select');
  name.placeholder = '代理名称';
  name.value = proxy?.name || '';
  const proto = element('select', 'account-select');
  proto.add(new Option('SOCKS5', 'SOCKS5'));
  proto.add(new Option('HTTP', 'HTTP'));
  proto.value = proxy?.protocol || 'SOCKS5';
  const host = element('input', 'account-select');
  host.placeholder = '主机 IP';
  host.value = proxy?.host || '';
  const port = element('input', 'account-select');
  port.type = 'number';
  port.placeholder = '端口';
  port.value = proxy?.port ? String(proxy.port) : '';
  const user = element('input', 'account-select');
  user.placeholder = '用户名（可选）';
  user.value = proxy?.username || '';
  const pass = element('input', 'account-select');
  pass.type = 'password';
  pass.placeholder = proxy ? '密码（留空保持不变）' : '密码（可选）';

  const save = button('保存静态代理', async () => {
    try {
      const url = proxy ? `/api/proxies/static/${proxy.id}` : '/api/proxies/static';
      await apiFetch(url, {
        method: proxy ? 'PUT' : 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          version: proxy?.version || null,
          name: name.value.trim(),
          protocol: proto.value,
          host: host.value.trim(),
          port: Number(port.value),
          username: user.value.trim() || null,
          password: pass.value || null,
          enabled: proxy ? proxy.enabled : true
        })
      });
      proxies = await apiFetch('/api/proxies/static');
      $('dialog').close();
      renderProxies();
      announce(proxy ? '已更新静态代理' : '已添加静态代理');
    } catch (err) {
      announce(err.message);
    }
  }, 'primary');
  openPanel(proxy ? '编辑静态代理' : '添加静态代理', name, proto, host, port, user, pass, dialogActions(save));
}

// 拉取记录
async function renderHistory() {
  const params = new URLSearchParams();
  params.set('page', String(recordPage));
  params.set('pageSize', $('#record-size').value);
  const minutes = Number($('[data-minutes][aria-pressed=true]')?.dataset.minutes || 0);
  if (minutes > 0) params.set('minutes', String(minutes));
  if ($('#record-action').value) params.set('actionType', $('#record-action').value);
  if ($('#result').value) params.set('result', $('#result').value);
  if ($('#find-record').value.trim()) params.set('q', $('#find-record').value.trim());

  const data = await apiFetch('/api/pull-records?' + params.toString());
  const sumEl = $('#history-summary');
  sumEl.replaceChildren();
  for (const [cls, lbl, val] of [
    ['', '总计', data.summary.total],
    ['ok', '成功', data.summary.success],
    ['warn', '暂无新码', data.summary.noCode],
    ['err', '失败', data.summary.error]
  ]) {
    const s = element('span', cls, lbl + ' ');
    s.append(element('strong', '', String(val)));
    sumEl.append(s);
  }
  const exportBtn = button('导出记录 CSV', () => {
    window.open('/api/pull-records/export?' + params.toString(), '_blank', 'noopener');
  }, 'link history-export-btn');
  sumEl.append(exportBtn);

  const size = Number($('#record-size').value);
  const offset = (recordPage - 1) * size;
  $('#records').replaceChildren(...data.items.map((item, idx) => {
    const line = element('div', 'entry');
    const actionLabel = item.actionType === 'pre_export_check' ? '查号' : item.actionType === 'file_download' ? '下载' : '接码';
    line.append(
      element('span', 'record-number', String(offset + idx + 1)),
      element('div', '', `${item.accountName} (${item.maskedPhone || '—'})`),
      element('div', '', shortGuid(item.guid)),
      badge(item.result, `${actionLabel} · ${item.codeValue || recordLabels[item.result] || item.result}`),
      element('div', '', `${timestamp(item.checkedAt)} · ${item.callerIp}`),
      element('span', 'muted', item.errorDetail || (item.proxyCountry ? `${item.proxyCountry} ${item.proxyExitIp || ''}` : '—'))
    );
    return line;
  }));
  $('#record-count').textContent = `共 ${data.total} 条记录`;
  pagination($('#record-pages'), recordPage, Math.ceil(data.total / size), n => {
    recordPage = n;
    renderHistory();
  });
}

// 系统设置
function syncServiceSettingsForm() {
  $('#public-api-enabled').value = serviceConfig.publicApiEnabled ? '1' : '0';
  $('#public-base').value = serviceConfig.publicBaseUrl || '';
  $('#backup-base').value = serviceConfig.backupBaseUrl || '';
  $('#link-prefix').value = serviceConfig.linkPrefix || 'ly';
  $('#html-fetch-mode').value = serviceConfig.htmlFetchMode || 'on_click';
  $('#trust-proxy-headers').value = serviceConfig.trustProxyHeaders || 'none';
  $('#min-interval').value = String(serviceConfig.minIntervalSeconds || 5);
  $('#cache-seconds').value = String(serviceConfig.cacheSeconds || 8);
  $('#max-code-age').value = String(serviceConfig.maxCodeAgeSeconds || 300);
  $('#check-concurrency').value = String(serviceConfig.checkConcurrency || 3);
  $('#record-retention').value = String(serviceConfig.recordRetentionDays || 30);
  $('#default-api-id').value = serviceConfig.defaultApiId ? String(serviceConfig.defaultApiId) : '';
  const codeLim = serviceConfig.defaultMaxCodePulls ?? '不限';
  const fileLim = serviceConfig.defaultMaxFileDownloads ?? '不限';
  if ($('#demo-limits-summary')) {
    $('#demo-limits-summary').textContent = `获取验证码 ${codeLim} 次 · 下载文件 ${fileLim} 次（0 为停用）`;
  }
  $('#service-save-state').textContent = '已同步服务端配置';
}

$('#save-service-settings').onclick = async () => {
  try {
    serviceConfig = await apiFetch('/api/settings', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        version: serviceConfig.version,
        publicApiEnabled: $('#public-api-enabled').value === '1',
        publicBaseUrl: $('#public-base').value.trim(),
        backupBaseUrl: $('#backup-base').value.trim() || null,
        linkPrefix: $('#link-prefix').value.trim() || 'ly',
        htmlFetchMode: $('#html-fetch-mode').value,
        trustProxyHeaders: $('#trust-proxy-headers').value,
        defaultApiId: $('#default-api-id').value ? Number($('#default-api-id').value) : null,
        defaultApiHash: null,
        minIntervalSeconds: Number($('#min-interval').value) || 5,
        perMinute: serviceConfig.perMinute || 12,
        dailyLimit: serviceConfig.dailyLimit || 500,
        cacheSeconds: Number($('#cache-seconds').value) || 8,
        maxCodeAgeSeconds: Number($('#max-code-age').value) || 300,
        checkConcurrency: Number($('#check-concurrency').value) || 3,
        recordRetentionDays: Number($('#record-retention').value) || 30,
        defaultMaxCodePulls: serviceConfig.defaultMaxCodePulls ?? null,
        defaultMaxFileDownloads: serviceConfig.defaultMaxFileDownloads ?? null
      })
    });
    syncServiceSettingsForm();
    announce('已保存服务配置');
  } catch (err) {
    announce(err.message);
  }
};

$('#change-password').onclick = () => {
  const cur = element('input', 'account-select');
  cur.type = 'password';
  cur.placeholder = '当前密码';
  const next = element('input', 'account-select');
  next.type = 'password';
  next.placeholder = '新密码（至少 12 位）';
  const confirmPwd = element('input', 'account-select');
  confirmPwd.type = 'password';
  confirmPwd.placeholder = '再次输入新密码';
  const save = button('确认修改', async () => {
    if (!cur.value || next.value.length < 12 || next.value !== confirmPwd.value) {
      announce('请检查当前密码、新密码长度（≥12位）且两次输入一致');
      return;
    }
    try {
      await apiFetch('/api/auth/change-password', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ currentPassword: cur.value, newPassword: next.value })
      });
      $('dialog').close();
      announce('密码已修改，所有旧设备会话已失效');
    } catch (err) {
      announce(err.message);
    }
  }, 'primary');
  openPanel('修改登录密码', cur, next, confirmPwd, dialogActions(save));
};

// 事件绑定
$('#all').onchange = e => {
  for (const a of accounts) {
    if (e.target.checked) selected.set(a.id, a);
    else selected.delete(a.id);
  }
  renderAccountsTable();
};
$('#cancel').onclick = () => { selected.clear(); renderAccountsTable(); };
$('#bulk-check').onclick = () => preExportCheckPanel([...selected.values()]);
$('#bulk-export').onclick = () => exportPanel('api', true);
$('#bulk-file').onclick = () => exportPanel('accounts', true);
$('#bulk-return-stock').onclick = () => runBatch('returnToStock', [...selected.values()], { rotateGuid: true }, '已退回在库并重置 GUID');
$('#bulk-archive').onclick = () => runBatch('archiveSession', [...selected.values()], {}, '已结单销毁 Session');
$('#bulk-toggle-link').onclick = () => batchLinkPolicyPanel([...selected.values()]);
$('#reset-guid').onclick = () => runBatch('rotateGuid', [...selected.values()], {}, '已重置 GUID');
$('#move').onclick = () => moveGroup([...selected.values()]);
$('#delete-accounts').onclick = () => confirmDeleteAccounts([...selected.values()]);

$('#import').onclick = importPanel;
$('#export-api').onclick = () => exportPanel('api');
$('#export-file').onclick = () => exportPanel('accounts');
$('#api').onclick = () => apiPreview(accounts[0]);
$('#add').onclick = () => proxyPanel();
$('#multi-lookup').onclick = multiLookupPanel;
$('#pick-count').onclick = pickByCountPanel;
$('#clear-history-filters').onclick = () => {
  $('#result').value = $('#record-action').value = $('#find-record').value = '';
  $('[data-minutes][aria-pressed=true]')?.setAttribute('aria-pressed', 'false');
  $('[data-minutes="0"]')?.setAttribute('aria-pressed', 'true');
  recordPage = 1;
  renderHistory();
};
$('#collapse').onclick = () => {
  const collapsed = document.body.classList.toggle('collapsed');
  $('#collapse').setAttribute('aria-expanded', String(!collapsed));
};
$('#home').onclick = () => document.querySelector('[data-view="accounts"]').click();
$('#recent').onclick = () => document.querySelector('[data-view="history"]').click();
$('#profile').onclick = () => document.querySelector('[data-view="settings"]').click();
$('#quick-search').onclick = () => {
  document.querySelector('[data-view="accounts"]').click();
  $('#query').focus();
};
$('#switch-theme').onclick = () => {
  const opts = $('#theme-options');
  opts.hidden = !opts.hidden;
  $('#switch-theme').setAttribute('aria-expanded', String(!opts.hidden));
};
function setTheme(theme) {
  document.documentElement.dataset.theme = theme;
  for (const btn of document.querySelectorAll('.themes button')) {
    btn.setAttribute('aria-pressed', String(btn.dataset.theme === theme));
  }
}
for (const btn of document.querySelectorAll('.themes button')) {
  btn.onclick = () => {
    setTheme(btn.dataset.theme);
    savePreferences();
    $('#theme-options').hidden = true;
    $('#switch-theme').setAttribute('aria-expanded', 'false');
  };
}
document.addEventListener('click', e => {
  if (!$('#theme-options').hidden && !e.target.closest('.theme-picker')) {
    $('#theme-options').hidden = true;
    $('#switch-theme').setAttribute('aria-expanded', 'false');
  }
});

const narrow = matchMedia('(max-width: 900px)');
function setDrawer(open) {
  $('#sidebar').hidden = narrow.matches && !open;
  $('#shade').hidden = !open;
  $('main').inert = open;
  $('#drawer').setAttribute('aria-expanded', String(open));
}
$('#drawer').onclick = () => setDrawer(true);
$('#shade').onclick = () => setDrawer(false);
narrow.addEventListener('change', () => setDrawer(false));
setDrawer(false);

document.addEventListener('keydown', e => {
  if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'k' && !$('dialog').open) {
    e.preventDefault();
    $('#quick-search').click();
  }
  if (e.key === 'Escape' && menuTrigger) closeAccountMenu();
  if (e.key === 'Escape' && !$('#theme-options').hidden) {
    $('#theme-options').hidden = true;
    $('#switch-theme').setAttribute('aria-expanded', 'false');
  }
  if (e.key === 'Escape' && !$('#shade').hidden) setDrawer(false);
});

const prefKey = 'telehub.preferences';
function savePreferences() {
  try {
    localStorage.setItem(prefKey, JSON.stringify({
      theme: document.documentElement.dataset.theme || 'dark',
      density: $('#density').value,
      size: $('#page-size').value,
      defaultGroup: $('#default-group').value
    }));
  } catch {}
}
function applyPreferences() {
  let prefs = { theme: 'dark', density: 'normal', size: '8', defaultGroup: '' };
  try {
    prefs = { ...prefs, ...(JSON.parse(localStorage.getItem(prefKey) || '{}')) };
  } catch {}
  setTheme(['dark', 'light', 'auto'].includes(prefs.theme) ? prefs.theme : 'dark');
  $('#density').value = prefs.density === 'compact' ? 'compact' : 'normal';
  document.body.classList.toggle('compact', $('#density').value === 'compact');
  const sz = ['8', '16', '32'].includes(String(prefs.size)) ? String(prefs.size) : '8';
  $('#size').value = $('#page-size').value = sz;
  if (prefs.defaultGroup && [...$('#default-group').options].some(o => o.value === prefs.defaultGroup)) {
    $('#default-group').value = prefs.defaultGroup;
  }
}
$('#density').onchange = () => {
  document.body.classList.toggle('compact', $('#density').value === 'compact');
  savePreferences();
};
$('#default-group').onchange = savePreferences;
$('#page-size').onchange = () => {
  $('#size').value = $('#page-size').value;
  page = 1;
  savePreferences();
  loadAccounts();
};
$('#defaults').onclick = () => {
  localStorage.removeItem(prefKey);
  applyPreferences();
  page = 1;
  loadAccounts();
  announce('已恢复默认偏好');
};
applyPreferences();

$('.settings-card')?.addEventListener('input', () => {
  if ($('#service-save-state')) $('#service-save-state').textContent = '有未保存的修改';
});

function pickByCountPanel() {
  const candidates = accounts.filter(a => a.stockState === 'in_stock' && a.status === 'ready' && a.linkEnabled);
  const input = element('input', 'account-select');
  input.type = 'number';
  input.min = '1';
  input.value = String(Math.min(10, Math.max(1, candidates.length)));
  const confirm = button('精准勾选', () => {
    const n = Math.max(1, Number(input.value) || 0);
    if (!candidates.length) {
      announce('当前页没有「在库 + 可接码 + 链接启用」的现货');
      return;
    }
    selected.clear();
    for (const a of candidates.slice(0, n)) selected.set(a.id, a);
    $('dialog').close();
    renderAccountsTable();
    announce(`已勾选 ${selected.size} 个在库现货`);
  }, 'primary');
  openPanel('按量快速选号', element('p', '', `当前页共有 ${candidates.length} 个在库可接码现货，输入要勾选的数量：`), input, dialogActions(confirm));
}

function batchLinkPolicyPanel(targets) {
  if (!targets.length) return;
  const enabledSel = element('select', 'account-select');
  enabledSel.add(new Option('保持原状', 'keep'));
  enabledSel.add(new Option('统一启用链接', '1'));
  enabledSel.add(new Option('统一停用链接', '0'));
  const maxInput = element('input', 'account-select');
  maxInput.type = 'number';
  maxInput.min = '1';
  maxInput.placeholder = '可选：最大成功次数';
  const hrsInput = element('input', 'account-select');
  hrsInput.type = 'number';
  hrsInput.min = '1';
  hrsInput.placeholder = '可选：N 小时后自动过期';
  const twoFaInput = element('input', 'account-select');
  twoFaInput.placeholder = '可选：统一写入 2FA 密码';
  const save = button('应用策略', () => {
    runBatch('setLinkPolicy', targets, {
      linkEnabled: enabledSel.value === 'keep' ? null : enabledSel.value === '1',
      maxSuccessPulls: maxInput.value ? Number(maxInput.value) : null,
      linkExpiresInHours: hrsInput.value ? Number(hrsInput.value) : null,
      twoFactorPassword: twoFaInput.value.trim() || null
    }, '已更新批量链接策略');
  }, 'primary');
  openPanel('批量链接策略', enabledSel, maxInput, hrsInput, twoFaInput, dialogActions(save));
}

function confirmDeleteAccounts(targets) {
  if (!targets.length) return;
  const activeExported = targets.filter(a => a.stockState === 'exported' && a.linkEnabled).length;
  const warn = activeExported
    ? element('div', 'export-alert', `高危警告：包含 ${activeExported} 个「已出库且接码链接启用中」的账号！删除后正在登录的买家将立即 404 无法接码。`)
    : null;
  const confirm = button('确认删除', () => runBatch('delete', targets, {}, `已删除 ${targets.length} 个账号`), 'primary danger');
  openPanel('删除账号', element('p', '', `确认删除选中的 ${targets.length} 个账号并销毁私有 Session 吗？`), ...(warn ? [warn] : []), dialogActions(confirm));
}
$('#clear').onclick = $('#reset').onclick = () => {
  multiPhones = null;
  statusFilter = $('#query').value = $('#group').value = $('#country-filter').value = $('#stock').value = '';
  page = 1;
  selected.clear();
  loadAccounts();
};
$('#query').oninput = $('#group').onchange = $('#country-filter').onchange = $('#stock').onchange = $('#size').onchange = () => {
  page = 1;
  loadAccounts();
};
$('#settings-demo-limits').onclick = () => {
  const codeInput = element('input', 'account-select');
  codeInput.type = 'number';
  codeInput.min = '0';
  codeInput.value = serviceConfig.defaultMaxCodePulls ?? '';
  codeInput.placeholder = '留空不限，填 0 停用';
  const fileInput = element('input', 'account-select');
  fileInput.type = 'number';
  fileInput.min = '0';
  fileInput.value = serviceConfig.defaultMaxFileDownloads ?? 1;
  fileInput.placeholder = '默认 1 次，填 0 停用';
  const save = button('保存默认次数', async () => {
    try {
      serviceConfig = await apiFetch('/api/settings', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          version: serviceConfig.version,
          publicApiEnabled: serviceConfig.publicApiEnabled,
          publicBaseUrl: serviceConfig.publicBaseUrl,
          backupBaseUrl: serviceConfig.backupBaseUrl,
          linkPrefix: serviceConfig.linkPrefix,
          htmlFetchMode: serviceConfig.htmlFetchMode,
          trustProxyHeaders: serviceConfig.trustProxyHeaders,
          defaultApiId: serviceConfig.defaultApiId,
          defaultApiHash: null,
          minIntervalSeconds: serviceConfig.minIntervalSeconds,
          perMinute: serviceConfig.perMinute,
          dailyLimit: serviceConfig.dailyLimit,
          cacheSeconds: serviceConfig.cacheSeconds,
          maxCodeAgeSeconds: serviceConfig.maxCodeAgeSeconds,
          checkConcurrency: serviceConfig.checkConcurrency,
          recordRetentionDays: serviceConfig.recordRetentionDays,
          defaultMaxCodePulls: codeInput.value === '' ? null : Number(codeInput.value),
          defaultMaxFileDownloads: fileInput.value === '' ? null : Number(fileInput.value)
        })
      });
      syncServiceSettingsForm();
      $('dialog').close();
      announce('已保存默认次数上限');
    } catch (err) {
      announce(err.message);
    }
  }, 'primary');
  openPanel('默认次数设置',
    element('h3', '', '默认获取验证码次数上限'), codeInput,
    element('h3', '', '默认下载原始文件次数上限'), fileInput,
    dialogActions(save));
};
$('#close').onclick = () => $('dialog').close();
$('#copy-settings-ip').onclick = $('#copy-server-ip').onclick = () => copyText($('#server-public-ip').textContent, '已复制公网 IP');

for (const tab of document.querySelectorAll('.settings-tabs [role=tab]')) {
  tab.onclick = () => {
    for (const t of document.querySelectorAll('.settings-tabs [role=tab]')) {
      const active = t === tab;
      t.setAttribute('aria-selected', String(active));
      $('#' + t.getAttribute('aria-controls')).hidden = !active;
    }
    $('.settings-card').hidden = tab.id === 'personal-tab';
  };
}

for (const item of document.querySelectorAll('[data-view]')) {
  item.onclick = () => {
    const view = item.dataset.view;
    $('#sidebar [aria-current]')?.removeAttribute('aria-current');
    item.setAttribute('aria-current', 'page');
    for (const t of document.querySelectorAll('[data-view]')) $('#' + t.dataset.view).hidden = t !== item;
    $('#api').hidden = view !== 'accounts' && view !== 'history';
    $('#import').hidden = $('#export-api').hidden = $('#export-file').hidden = view !== 'accounts';
    $('#add').hidden = view !== 'proxies';
    $('h1').textContent = item.textContent;
    document.title = 'TeleHub · ' + item.textContent;
    $('#current').textContent = item.textContent;
    if (view === 'history') renderHistory();
    if (view === 'proxies') renderProxies();
    setDrawer(false);
  };
}

$('#find-record').oninput = $('#result').onchange = $('#record-action').onchange = $('#record-size').onchange = () => {
  recordPage = 1;
  renderHistory();
};
for (const r of document.querySelectorAll('[data-minutes]')) {
  r.onclick = () => {
    $('[data-minutes][aria-pressed=true]')?.setAttribute('aria-pressed', 'false');
    r.setAttribute('aria-pressed', 'true');
    recordPage = 1;
    renderHistory();
  };
}

(async () => {
  try {
    const status = await apiFetch('/api/auth/status');
    if (!status.initialized || !status.authenticated) {
      showAuthGate(status.initialized);
      return;
    }
    csrfToken = status.csrfToken;
    await bootstrapApp();
  } catch (err) {
    showAuthGate(true);
  }
})();
