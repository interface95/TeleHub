'use strict';

const $ = selector => document.querySelector(selector);
const groups = ['运营一组', '运营二组', '海外业务', '测试组'];
const states = { ready: '可接码', idle: '未检测', cooldown: '限流冷却', invalid: '已失效', archived: '已结单' };
const recordLabels = { success: '成功', no_code: '暂无新码', error: '失败' };
const countryChoices = [
  ['UZ', 'UZ · 乌兹别克斯坦 (+998)'], ['CO', 'CO · 哥伦比亚 (+57)'], ['US', 'US · 美国 (+1)'], ['ID', 'ID · 印尼 (+62)'],
  ['ZA', 'ZA · 南非 (+27)'], ['PH', 'PH · 菲律宾 (+63)'], ['GB', 'GB · 英国 (+44)'],
  ['CA', 'CA · 加拿大 (+1)'], ['RU', 'RU · 俄罗斯 (+7)'], ['KZ', 'KZ · 哈萨克斯坦 (+7)'],
  ['KG', 'KG · 吉尔吉斯斯坦 (+996)'], ['BR', 'BR · 巴西 (+55)'], ['MX', 'MX · 墨西哥 (+52)'],
  ['SG', 'SG · 新加坡 (+65)'], ['NG', 'NG · 尼日利亚 (+234)'], ['TR', 'TR · 土耳其 (+90)']
];
const countryExitIps = {
  UZ: '84.54.73.112', CO: '181.53.142.88', US: '69.164.218.41', ID: '114.122.90.15', ZA: '105.245.18.73',
  PH: '112.201.44.19', GB: '81.104.22.130', CA: '99.241.73.12', RU: '95.165.40.21',
  KZ: '92.46.118.9', KG: '212.112.103.44', BR: '177.92.33.64', MX: '189.203.14.52',
  SG: '118.200.41.97', NG: '102.89.42.18', TR: '78.186.94.25'
};
const devices = [
  'Samsung Galaxy S23 · Android 14 · TG 10.14',
  'iPhone 15 Pro · iOS 17.5 · TG 10.12',
  'Pixel 8 · Android 14 · TG 10.13',
  'Xiaomi 14 · Android 14 · TG 10.14',
  'iPhone 14 · iOS 17.4 · TG 10.11'
];

const serviceConfig = {
  publicApiEnabled: true,
  publicBaseUrl: 'https://668.5689889.uk',
  backupBaseUrl: 'https://bak.5689889.uk',
  linkPrefix: 'ly',
  htmlFetchMode: 'on_click',
  trustProxyHeaders: 'cloudflare',
  minIntervalSeconds: 5,
  cacheSeconds: 8,
  maxCodeAgeSeconds: 300,
  checkConcurrency: 3,
  recordRetentionDays: 30,
  defaultApiId: '2040'
};

const duckIpConfig = {
  apiBase: 'http://api.duckip.com/web_v1/ip/get-ip-v3',
  appKey: 'demo-duckip-key-local-only',
  countryCode: 'AUTO',
  rotationMode: 'PerAccount',
  lifeMinutes: 30,
  productType: 9
};

const samples = [
  { name: '乌兹别克 01', phone: '998701188099', country: 'UZ', twoFa: 'bb999' },
  { name: 'Mia Chen', phone: '14156209026', country: 'US', twoFa: 'Us@9026x' },
  { name: '周亦安', phone: '628129043579', country: 'ID', twoFa: '' },
  { name: 'Alex Wang', phone: '447700902846', country: 'GB', twoFa: 'Gb!2846' },
  { name: '许星河', phone: '639174408103', country: 'PH', twoFa: 'Ph2026!' },
  { name: 'Ethan Lee', phone: '16475103328', country: 'CA', twoFa: 'Ca#3328' },
  { name: '陈小满', phone: '27825514702', country: 'ZA', twoFa: '' },
  { name: 'Noah Zhang', phone: '573108826821', country: 'CO', twoFa: 'Co8821#' }
];

function cleanPhone(phone) {
  return String(phone || '').replace(/[^\d]/g, '');
}

function maskPhone(phone) {
  const digits = cleanPhone(phone);
  if (digits.length < 8) return digits;
  return digits.slice(0, 5) + '****' + digits.slice(-4);
}

const started = Date.now();
let accounts = Array.from({ length: 128 }, (_, i) => {
  const slot = i % 8;
  const base = samples[slot];
  const state = i % 16 === 3 ? 'idle' : i % 32 === 5 ? 'invalid' : i % 32 === 11 ? 'cooldown' : 'ready';
  const suffix = String(1000 + i).slice(-4);
  const fullPhone = i < 8 ? base.phone : base.phone.slice(0, -4) + suffix;
  const code = state === 'ready' ? String(10000 + ((i * 7919) % 89999)) : null;
  const stockState = i % 7 === 2 ? 'exported' : 'in_stock';
  return {
    name: i < 8 ? base.name : '接码账号 ' + String(i + 1).padStart(3, '0'),
    phone: fullPhone,
    maskedPhone: maskPhone(fullPhone),
    country: base.country,
    twoFa: base.twoFa,
    device: devices[i % devices.length],
    guid: crypto.randomUUID(),
    slot,
    state,
    cooldownUntil: state === 'cooldown' ? started + 180000 : null,
    stockState,
    exportNote: stockState === 'exported' ? '已出库 · 订单 #' + (2040 + i) : '',
    staticProxyName: '',
    group: groups[[0, 2, 0, 1, 1, 2, 3, 0][slot]],
    linkEnabled: i % 25 !== 9,
    maxSuccessPulls: i % 5 === 0 ? 5 : null,
    successPullCount: state === 'ready' ? (i % 3) + 1 : 0,
    lastCode: code,
    pulled: state === 'idle' ? null : started - (i + 1) * 74000
  };
});

const records = accounts.filter(a => a.pulled).map((account, idx) => {
  const isCheck = idx % 4 === 0;
  const isNoCode = !isCheck && account.state === 'ready' && idx % 11 === 2;
  return {
    account,
    actionType: isCheck ? 'pre_export_check' : 'code_pull',
    result: account.state === 'invalid' ? 'error' : isNoCode ? 'no_code' : 'success',
    codeValue: account.state === 'ready' && !isCheck && !isNoCode ? account.lastCode : null,
    detail: account.state === 'invalid'
      ? '会话已被踢出 (AUTH_KEY_UNREGISTERED)'
      : isNoCode
        ? '暂无 300s 内新验证码（已过滤历史旧码）'
        : isCheck
          ? '正常可出库'
          : '已提取官方 777000 登录码',
    callerIp: isCheck ? '管理员后台' : '203.0.113.' + ((idx * 17) % 220 + 10),
    proxyExitIp: countryExitIps[account.country] || '181.53.142.88',
    proxyCountry: account.country,
    durationMs: 420 + (idx % 7) * 95,
    at: account.pulled
  };
});

const selected = new Set();
let page = 1;
let visible = [];
let filtered = [];
let multiPhoneFilter = null;
let recordPage = 1;
let historyAccount;
let messageTimer;

function element(tag, className = '', content = '') {
  const node = document.createElement(tag);
  node.className = className;
  node.textContent = content;
  return node;
}

function svg(tag, attributes = {}) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, value);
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
  messageTimer = setTimeout(() => target.textContent = '', 2600);
}

function timestamp(value) {
  if (!value) return '—';
  const date = new Date(value);
  return date.toLocaleDateString('sv-SE').slice(5) + ' ' + date.toTimeString().slice(0, 8);
}

function buyerPageUrl(account, useBackup = false) {
  const rawBase = useBackup && serviceConfig.backupBaseUrl ? serviceConfig.backupBaseUrl : (serviceConfig.publicBaseUrl || 'https://668.5689889.uk');
  const base = rawBase.replace(/\/+$/, '');
  const prefix = (serviceConfig.linkPrefix || 'ly').replace(/^\/+|\/+$/g, '');
  return base + '/' + prefix + '/' + account.guid + '/GetHTML';
}

function buyerPipeLine(account, withTwoFa = false, useBackup = false) {
  const baseLine = cleanPhone(account.phone) + '|' + buyerPageUrl(account, useBackup);
  return withTwoFa ? baseLine + '|' + (account.twoFa || '') : baseLine;
}

function buyerApiUrl(account) {
  const base = (serviceConfig.publicBaseUrl || 'https://code.telehub.example').replace(/\/+$/, '');
  return base + '/api/v1/code/' + account.guid;
}

async function copyText(text, okMsg) {
  try {
    await navigator.clipboard.writeText(text);
    announce(okMsg);
  } catch {
    announce('演示环境请手动复制：' + text);
  }
}

let statusFilter = '';
for (const [key, label] of Object.entries({ '': '全部', ...states })) {
  const chip = button(label, () => {
    statusFilter = key;
    resetPage();
  }, 'metric');
  chip.dataset.status = key;
  chip.append(element('strong'));
  $('#accounts .stats').append(chip);
}
const stockSummaryBtn = button('现货库存概览', () => stockSummaryPanel(), 'link');
stockSummaryBtn.id = 'stock-summary-btn';
stockSummaryBtn.style.marginLeft = 'auto';
$('#accounts .stats').append(stockSummaryBtn);

function syncGroupSelects() {
  const curFilter = $('#group').value;
  const curDefault = $('#default-group').value;
  $('#group').replaceChildren(new Option('全部', ''));
  $('#default-group').replaceChildren();
  for (const group of groups) {
    $('#group').add(new Option(group, group));
    $('#default-group').add(new Option(group, group));
  }
  $('#group').value = groups.includes(curFilter) ? curFilter : '';
  $('#default-group').value = groups.includes(curDefault) ? curDefault : groups[0];
}
syncGroupSelects();
for (const [code, label] of countryChoices) {
  $('#country-filter').add(new Option(label, code));
}

function identity(account) {
  const block = element('div', 'identity');
  const data = element('div');
  const title = element('b', '', account.name);
  title.append(element('span', 'country-tag', account.country));
  if (account.stockState === 'exported') {
    const tag = element('span', 'stock-tag', '已出库');
    if (account.exportNote) tag.title = account.exportNote;
    title.append(tag);
  }
  if (!account.linkEnabled) title.append(element('span', 'link-off', '链接已停'));
  const sub = account.maskedPhone + (account.twoFa ? ' · 2FA' : '') + (account.staticProxyName ? ' · 静态:' + account.staticProxyName : '');
  data.append(title, element('small', '', sub));
  block.append(element('span', 'avatar pic' + account.slot), data);
  return block;
}

function badge(stateKey, customLabel = '') {
  return element('span', 'badge ' + stateKey, customLabel || states[stateKey] || recordLabels[stateKey] || stateKey);
}

function shortGuid(id) {
  return id.slice(0, 8) + '…' + id.slice(-6);
}

function guidBlock(account, full = false) {
  const block = element('div', 'guid');
  const id = account.guid;
  const value = element('code', '', full ? id : shortGuid(id));
  value.title = buyerPageUrl(account);
  if (!accounts.includes(account)) {
    block.append(value, element('small', 'retired', '已失效'));
    return block;
  }
  const copy = button('', () => copyText(buyerPipeLine(account), '已复制出货格式：手机号|接码链接'), 'copy', 'copy');
  copy.title = '复制：手机号|接码链接';
  copy.setAttribute('aria-label', '复制 ' + account.name + ' 的出货接码链接');
  block.append(value, copy);
  return block;
}

function updateSelection() {
  const all = $('#all');
  const checked = visible.filter(account => selected.has(account)).length;
  all.checked = visible.length > 0 && checked === visible.length;
  all.indeterminate = checked > 0 && checked < visible.length;
  all.disabled = !visible.length;
  $('#bulk').hidden = !selected.size;
  $('#quantity').textContent = '已选 ' + selected.size + ' 个账号';
  $('#select-matches').hidden = selected.size === filtered.length || visible.length === filtered.length;
  $('#select-matches').textContent = '选择全部 ' + filtered.length + ' 条';
  $('#export-file').disabled = $('#export-api').disabled = !filtered.length;
  $('#api').disabled = !accounts.length;
}

function dialogActions(confirm) {
  const actions = element('div', 'dialog-actions');
  actions.append(button('取消', () => $('dialog').close(), 'box'), confirm);
  return actions;
}

function downloadFile(name, extension, text) {
  const types = { csv: 'text/csv', txt: 'text/plain', json: 'application/json' };
  const blob = new Blob([extension === 'csv' ? '\uFEFF' : '', text], {
    type: types[extension] + ';charset=utf-8'
  });
  const file = element('a');
  file.href = URL.createObjectURL(blob);
  file.download = name + '.' + extension;
  document.body.append(file);
  try {
    file.click();
  } finally {
    file.remove();
    setTimeout(() => URL.revokeObjectURL(file.href), 30000);
  }
}

function csvCell(value) {
  const text = String(value ?? '');
  const safe = /^\s*[=+\-@]/.test(text) ? "'" + text : text;
  return '"' + safe.replaceAll('"', '""') + '"';
}

const accountFields = {
  name: '账号名称', phone: '完整手机号', twoFactorPassword: '2FA 密码',
  countryCode: '国家', guid: 'GUID', group: '分组', status: '接码状态', lastPulledAt: '上次拉取时间（UTC）'
};

function serializeAccounts(items, format) {
  const rows = items.map(account => ({
    name: account.name,
    phone: account.phone,
    twoFactorPassword: account.twoFa || null,
    countryCode: account.country,
    guid: account.guid,
    group: account.group,
    status: states[account.state],
    lastPulledAt: account.pulled === null ? null : new Date(account.pulled).toISOString()
  }));
  if (format === 'json') return JSON.stringify(rows, null, 2) + '\n';
  const fields = Object.keys(accountFields);
  const lines = rows.map(row => fields.map(field => csvCell(row[field])).join(','));
  return [Object.values(accountFields).join(','), ...lines].join('\r\n') + '\r\n';
}

function exportPanel(kind, selectedOnly = false, account, customItems = null, customLabel = '') {
  const isFile = kind === 'accounts';
  const scope = element('select', 'account-select');
  scope.setAttribute('aria-label', '导出范围');
  const choices = [];
  function addChoice(label, items) {
    scope.add(new Option(label + '（' + items.length + ' 个账号）', choices.length));
    choices.push(items);
  }
  if (customItems) addChoice(customLabel || '正常可出库', customItems);
  else if (account) addChoice(account.name, [account]);
  else if (selected.size) addChoice('已勾选', [...selected]);
  if (!selectedOnly && !customItems) {
    addChoice('全部筛选结果', filtered);
    if (filtered.length > visible.length) addChoice('当前页', visible);
  }
  scope.disabled = choices.length === 1;
  const alertBox = element('div', 'export-alert');
  alertBox.hidden = true;
  const format = element('select', 'account-select');
  format.setAttribute('aria-label', '文件格式');
  if (isFile) {
    format.add(new Option('CSV · 适合 Excel 打开', 'csv'));
    format.add(new Option('JSON · 结构化数据', 'json'));
  } else {
    format.add(new Option('TXT · 行业出货（手机号|接码链接）', 'pipe'));
    format.add(new Option('TXT · 含 2FA（手机号|接码链接|2FA）', 'pipe_2fa'));
    format.add(new Option('TXT · 仅接码链接（每行一条）', 'txt'));
    format.add(new Option('CSV · 账号名、手机号、2FA、GUID、链接', 'csv'));
  }
  const preview = element('pre', 'export-preview');
  preview.setAttribute('aria-live', 'polite');
  const fileName = items => 'TeleHub-' + (isFile ? 'accounts' : 'api-links') + '-' + items.length;
  const markExportedCheck = element('input');
  markExportedCheck.type = 'checkbox';
  markExportedCheck.checked = !isFile;
  const markExportedLabel = element('label', 'inline-check');
  markExportedLabel.append(markExportedCheck, '导出后自动标记为「已出库」（防一号两卖）');
  const exportNoteInput = element('input', 'account-select');
  exportNoteInput.placeholder = '出库备注（可选，如买家名或订单号，方便列表反查）';
  exportNoteInput.maxLength = 64;
  markExportedCheck.onchange = () => { exportNoteInput.disabled = !markExportedCheck.checked; };

  const domainPicker = element('select', 'account-select');
  domainPicker.setAttribute('aria-label', '接码域名');
  domainPicker.add(new Option('主域名 · ' + (serviceConfig.publicBaseUrl || 'https://668.5689889.uk'), 'primary'));
  if (serviceConfig.backupBaseUrl) {
    domainPicker.add(new Option('备用域名 · ' + serviceConfig.backupBaseUrl, 'backup'));
  }
  domainPicker.disabled = domainPicker.options.length === 1;

  function buildExportLines(items) {
    const useBackup = domainPicker.value === 'backup';
    if (format.value === 'csv') {
      return ['账号名称,纯数字手机号,2FA密码,GUID,买家接码链接', ...items.map(a =>
        [csvCell(a.name), csvCell(cleanPhone(a.phone)), csvCell(a.twoFa), a.guid, buyerPageUrl(a, useBackup)].join(','))];
    }
    if (format.value === 'pipe') return items.map(a => buyerPipeLine(a, false, useBackup));
    if (format.value === 'pipe_2fa') return items.map(a => buyerPipeLine(a, true, useBackup));
    return items.map(a => buyerPageUrl(a, useBackup));
  }

  function applyMarkExported(items) {
    if (!isFile && markExportedCheck.checked) {
      const note = exportNoteInput.value.trim();
      for (const item of items) {
        item.stockState = 'exported';
        item.exportNote = note || item.exportNote || ('已出库 · ' + timestamp(Date.now()));
      }
      render();
    }
  }

  const copyOutBtn = button('复制出货文案', () => {
    const items = choices[scope.selectedIndex];
    const lines = buildExportLines(items);
    if (format.value === 'pipe') {
      const uniqueTwoFas = [...new Set(items.map(a => a.twoFa).filter(Boolean))];
      if (uniqueTwoFas.length === 1 && items.every(a => a.twoFa === uniqueTwoFas[0])) {
        lines.push('', '2fa：' + uniqueTwoFas[0]);
      }
    }
    applyMarkExported(items);
    copyText(lines.join('\n'), '已复制 ' + items.length + ' 条出货文案' + (markExportedCheck.checked ? '并标记已出库' : ''));
    $('dialog').close();
  }, 'box', 'copy');

  const download = button('下载', () => {
    const items = choices[scope.selectedIndex];
    try {
      if (isFile) {
        downloadFile(fileName(items), format.value, serializeAccounts(items, format.value));
      } else {
        const ext = format.value === 'csv' ? 'csv' : 'txt';
        downloadFile(fileName(items), ext, buildExportLines(items).join('\r\n') + '\r\n');
        applyMarkExported(items);
      }
    } catch {
      announce('文件生成失败，请重试');
      return;
    }
    $('dialog').close();
    announce(isFile
      ? '已导出 ' + items.length + ' 个账号清单'
      : '已导出 ' + items.length + ' 条买家接码链接' + (markExportedCheck.checked ? '并标记为已出库' : ''));
  }, 'primary', 'download');

  function refreshAlert(items) {
    const idleCount = items.filter(a => a.state === 'idle').length;
    const cooldownCount = items.filter(a => a.state === 'cooldown').length;
    const invalidCount = items.filter(a => a.state === 'invalid').length;
    const archivedCount = items.filter(a => a.state === 'archived').length;
    const disabledCount = items.filter(a => !a.linkEnabled && a.state !== 'archived').length;
    const exportedCount = items.filter(a => a.stockState === 'exported').length;
    if (!idleCount && !cooldownCount && !invalidCount && !archivedCount && !disabledCount && !exportedCount) {
      alertBox.hidden = true;
      alertBox.replaceChildren();
      return;
    }
    const parts = [];
    if (idleCount) parts.push(idleCount + ' 个未检测');
    if (cooldownCount) parts.push(cooldownCount + ' 个限流冷却中');
    if (invalidCount) parts.push(invalidCount + ' 个已失效');
    if (archivedCount) parts.push(archivedCount + ' 个已结单（Session已销毁）');
    if (disabledCount) parts.push(disabledCount + ' 个链接已停用');
    if (exportedCount) parts.push(exportedCount + ' 个已出库（防重卖）');
    const readyItems = items.filter(a => a.state === 'ready' && a.linkEnabled && a.stockState === 'in_stock');
    const tip = element('div', '', '当前范围包含 ' + parts.join('、') + '，建议先查号或过滤后再出库。');
    const bar = element('div', 'export-alert-actions');
    bar.append(button('先查号', () => preExportCheckPanel(items, kind), 'box', 'check'));
    if (readyItems.length) {
      bar.append(button('只导出在库正常账号（' + readyItems.length + '）', () => {
        exportPanel(kind, true, null, readyItems, '仅在库正常可出库');
      }, 'box'));
    }
    alertBox.replaceChildren(tip, bar);
    alertBox.hidden = false;
  }

  function refreshPreview() {
    const items = choices[scope.selectedIndex];
    const useBackup = domainPicker.value === 'backup';
    if (isFile) {
      preview.textContent = fileName(items) + '.' + format.value;
      download.lastChild.textContent = '下载 ' + format.value.toUpperCase();
    } else {
      const sample = format.value === 'pipe'
        ? buyerPipeLine(items[0], false, useBackup) + (items[0].twoFa ? '\n2fa：' + items[0].twoFa : '')
        : format.value === 'pipe_2fa'
          ? buyerPipeLine(items[0], true, useBackup)
          : buyerPageUrl(items[0], useBackup);
      preview.textContent = sample;
      download.lastChild.textContent = '下载 ' + (format.value === 'csv' ? 'CSV' : 'TXT');
    }
    refreshAlert(items);
  }
  scope.onchange = format.onchange = domainPicker.onchange = refreshPreview;
  refreshPreview();
  const description = isFile
    ? '导出账号清单文件，不连接 Telegram，不新增拉取记录。'
    : '导出可直接发给买家的接码链接（兼容发卡网竖线格式，支持一键复制出货文案与主备域名切换）。';
  const fields = element('div', 'export-fields');
  if (isFile) {
    for (const label of Object.values(accountFields)) fields.append(element('span', '', label));
  }
  const footerActions = element('div', 'dialog-actions');
  footerActions.append(button('取消', () => $('dialog').close(), 'box'));
  if (!isFile) footerActions.append(copyOutBtn);
  footerActions.append(download);
  openPanel(isFile ? '导出文件' : '导出 API', element('p', '', description),
    element('h3', '', '导出范围'), scope, alertBox,
    ...(!isFile ? [element('h3', '', '接码域名'), domainPicker] : []),
    element('h3', '', '文件格式'), format,
    ...(!isFile ? [markExportedLabel, exportNoteInput] : []),
    ...(isFile ? [element('h3', '', '导出字段'), fields] : []),
    element('h3', '', isFile ? '文件名' : account ? '出货格式预览' : '首条出货格式预览'), preview, footerActions);
}

let checkTimer;
function stopActiveCheck() {
  clearTimeout(checkTimer);
  checkTimer = null;
}

function preExportCheckPanel(targets, preferredExportKind = 'accounts') {
  const list = [...targets];
  if (!list.length) return;
  const needsDuckIp = list.some(a => a.state !== 'archived' && !a.staticProxyName);
  if (needsDuckIp && !duckIpConfig.appKey.trim()) {
    announce('达可云 AppKey 为空，已阻断查号（严禁回退直连），请先到「代理管理」配置');
    return;
  }
  stopActiveCheck();
  const totalCount = list.length;
  let checkedCount = 0;
  const passed = [];
  const failed = [];

  const summary = element('div', 'check-summary');
  const totalNum = element('strong', '', String(totalCount));
  const passNum = element('strong', '', '0');
  const failNum = element('strong', '', '0');
  for (const [cls, label, num] of [
    ['', '本次查号', totalNum],
    ['pass', '正常可出库', passNum],
    ['fail', '异常不可出库', failNum]
  ]) {
    const box = element('div', 'check-stat ' + cls);
    box.append(element('small', '', label), num);
    summary.append(box);
  }

  const progressWrap = element('div', 'check-progress');
  const progressLabel = element('span', '', '正通过达可云同国代理逐号验活…');
  const progressCount = element('span', '', '0 / ' + totalCount);
  const progressText = element('div', 'check-progress-text');
  progressText.append(progressLabel, progressCount);
  const bar = element('div', 'check-bar');
  const fill = element('span');
  bar.append(fill);
  progressWrap.append(progressText, bar);

  const itemsList = element('ul', 'check-list');
  const rowBadges = list.map(account => {
    const li = element('li');
    const info = element('div', 'check-item-info');
    info.append(element('b', '', account.name + ' · ' + account.country), element('code', '', account.maskedPhone));
    const status = element('span', 'badge idle', '排队中');
    li.append(info, status);
    itemsList.append(li);
    return status;
  });

  const exportFileBtn = button('仅导出正常文件', () => {
    exportPanel('accounts', true, null, passed, '正常可出库');
  }, preferredExportKind === 'accounts' ? 'primary' : 'box', 'file');
  const exportApiBtn = button('仅导出正常 API', () => {
    exportPanel('api', true, null, passed, '正常可出库');
  }, preferredExportKind === 'api' ? 'primary' : 'box', 'download');
  const moveFailedBtn = button('异常号移分组', () => {
    moveGroup(null, failed, '查出的 ' + failed.length + ' 个异常账号');
  }, 'box', 'folder');
  const abortBtn = button('中止剩余', () => {
    stopActiveCheck();
    progressLabel.textContent = '已中止（已完成 ' + checkedCount + ' / ' + totalCount + '，未开始项已取消）';
    abortBtn.disabled = true;
    exportFileBtn.disabled = exportApiBtn.disabled = !passed.length;
    moveFailedBtn.disabled = !failed.length;
    render();
    if (!$('#history').hidden) renderHistory();
    announce('已中止剩余查号，不再继续消耗达可云代理');
  }, 'box');
  const closeBtn = button('关闭', () => $('dialog').close(), 'box');
  exportFileBtn.disabled = exportApiBtn.disabled = moveFailedBtn.disabled = true;

  const actions = element('div', 'check-actions');
  actions.append(abortBtn, moveFailedBtn, exportApiBtn, exportFileBtn, closeBtn);

  openPanel('出库前查号',
    element('p', '', '按并发上限 ' + serviceConfig.checkConcurrency + ' 逐号加锁并携带原设备指纹经达可云同国代理验活，结果分为「正常可出库 / 异常不可出库」并可随时中止。'),
    summary, progressWrap, itemsList, actions);

  const stepDelay = totalCount > 30 ? 25 : 70;
  function step() {
    if (!$('dialog').open) {
      stopActiveCheck();
      return;
    }
    const account = list[checkedCount];
    const at = Date.now();
    const isArchived = account.state === 'archived';
    const useStatic = Boolean(account.staticProxyName);
    const countryMismatch = !isArchived && !useStatic && duckIpConfig.countryCode !== 'AUTO' && duckIpConfig.countryCode !== account.country;
    const isPass = !isArchived && !countryMismatch && (account.state === 'invalid' ? Math.random() < 0.2 : Math.random() < 0.88);
    if (!isArchived) {
      account.state = isPass ? 'ready' : 'invalid';
      account.pulled = at;
    }
    records.unshift({
      account,
      actionType: 'pre_export_check',
      result: isPass ? 'success' : 'error',
      codeValue: null,
      detail: isArchived
        ? '已结单归档（Session 已销毁，未消耗代理）'
        : isPass
          ? (useStatic ? '正常可出库（经静态代理）' : '正常可出库')
          : (countryMismatch ? '代理国家(' + duckIpConfig.countryCode + ')与账号国家(' + account.country + ')不一致已拦截' : '会话已失效 (AUTH_KEY_UNREGISTERED)'),
      callerIp: '管理员后台',
      proxyLabel: useStatic ? ('静态:' + account.staticProxyName) : '',
      proxyExitIp: (isArchived || countryMismatch || useStatic) ? null : (countryExitIps[account.country] || '181.53.142.88'),
      proxyCountry: (isArchived || countryMismatch || useStatic) ? null : account.country,
      durationMs: isArchived ? 5 : (380 + Math.floor(Math.random() * 450)),
      at
    });
    const statusBadge = rowBadges[checkedCount];
    statusBadge.className = 'badge ' + (isPass ? 'ready' : 'invalid');
    statusBadge.textContent = isPass ? '正常可出库' : (isArchived ? '异常不可出库(已结单)' : '异常不可出库');
    if (isPass) passed.push(account);
    else failed.push(account);
    checkedCount++;
    passNum.textContent = String(passed.length);
    failNum.textContent = String(failed.length);
    progressCount.textContent = checkedCount + ' / ' + totalCount;
    fill.style.width = Math.round((checkedCount / totalCount) * 100) + '%';

    if (checkedCount < totalCount) {
      checkTimer = setTimeout(step, stepDelay);
      return;
    }
    stopActiveCheck();
    abortBtn.disabled = true;
    progressLabel.textContent = '查号已完成';
    exportFileBtn.disabled = exportApiBtn.disabled = !passed.length;
    moveFailedBtn.disabled = !failed.length;
    render();
    if (!$('#history').hidden) renderHistory();
    announce('查号完成：正常可出库 ' + passed.length + ' 个，异常不可出库 ' + failed.length + ' 个');
  }
  checkTimer = setTimeout(step, 120);
}

function confirmAccounts(remove, targets = selected) {
  const rawTargets = [...targets];
  const effective = remove ? rawTargets : rawTargets.filter(a => a.state !== 'archived');
  const skippedArchived = rawTargets.length - effective.length;
  if (!remove && !effective.length) {
    announce('选中的账号均已结单销毁 Session，无需再重置 GUID');
    return;
  }
  const effectiveSet = new Set(effective);
  const count = effective.length;
  const list = element('ul', 'affected');
  for (const account of effective) {
    const item = element('li');
    item.append(element('span', '', account.name + ' · ' + account.country), element('code', '', shortGuid(account.guid)));
    list.append(item);
  }
  const message = remove
    ? '将从当前演示中移除这 ' + count + ' 个账号并删除私有 Session 引用，保留历史拉取记录。'
    : '将为这 ' + count + ' 个账号重新生成 GUID。旧买家接码链接将立即作废，历史记录保留原编号。' +
      (skippedArchived ? '（已自动跳过 ' + skippedArchived + ' 个已结单销毁账号）' : '');
  const activeExported = remove ? effective.filter(a => a.stockState === 'exported' && a.linkEnabled).length : 0;
  const warnBox = activeExported ? element('div', 'export-alert',
    '高危警告：包含 ' + activeExported + ' 个「已出库且接码链接启用中」的账号！删除后正在登录的买家将立即 404 无法接码，请确认无售后纠纷后再删。') : null;
  const confirm = button(remove ? '确认删除' : '确认重置', () => {
    accounts = remove
      ? accounts.filter(account => !effectiveSet.has(account))
      : accounts.map(account => effectiveSet.has(account) ? { ...account, guid: crypto.randomUUID() } : account);
    if (targets === selected) selected.clear();
    $('dialog').close();
    render();
    announce(remove ? '已删除 ' + count + ' 个演示账号' : '已为 ' + count + ' 个账号重置 GUID，旧链接已失效');
  }, remove ? 'primary danger' : 'primary');
  openPanel(remove ? '删除账号' : '重置 GUID', element('p', '', message), ...(warnBox ? [warnBox] : []), list, dialogActions(confirm));
}

function returnToStockPanel(targets = selected) {
  const arr = [...targets];
  if (!arr.length) return;
  const recoverable = arr.filter(a => a.state !== 'archived');
  const skippedArchived = arr.length - recoverable.length;
  if (!recoverable.length) {
    announce('选中的账号均已结单销毁 Session，无法退回在库重新出售');
    return;
  }
  const rotateCheck = element('input');
  rotateCheck.type = 'checkbox';
  rotateCheck.checked = true;
  const rotateLabel = element('label', 'inline-check');
  rotateLabel.append(rotateCheck, '同时重置 GUID，使前买家旧接码链接立即作废（强烈推荐）');
  const confirm = button('确认退回在库', () => {
    accounts = accounts.map(account => {
      if (!recoverable.includes(account)) return account;
      const canEnable = account.state !== 'invalid';
      return {
        ...account,
        stockState: 'in_stock',
        exportNote: '',
        successPullCount: 0,
        linkExpiresAt: null,
        linkEnabled: canEnable ? true : account.linkEnabled,
        guid: rotateCheck.checked ? crypto.randomUUID() : account.guid
      };
    });
    if (targets === selected) selected.clear();
    $('dialog').close();
    render();
    announce('已将 ' + recoverable.length + ' 个账号退回在库（已清零旧取码次数与过期时间' +
      (rotateCheck.checked ? '并重置 GUID' : '') + '）' +
      (skippedArchived ? '，自动跳过 ' + skippedArchived + ' 个已结单销毁账号' : ''));
  }, 'primary');
  openPanel('退回在库',
    element('p', '', '将选中的 ' + recoverable.length + ' 个可恢复账号重新标为「在库未出」，自动清零旧已用取码次数、清除旧过期时间并恢复链接启用。' +
      (skippedArchived ? '（已自动排除 ' + skippedArchived + ' 个已结单销毁 Session 的账号）' : '')),
    rotateLabel, dialogActions(confirm));
}

function batchLinkPolicyPanel(targets = selected) {
  const arr = [...targets];
  if (!arr.length) return;
  const editable = arr.filter(a => a.state !== 'archived');
  const skippedArchived = arr.length - editable.length;
  if (!editable.length) {
    announce('选中的账号均已结单销毁 Session，无法重新启用或修改链接策略');
    return;
  }
  const enabledSel = element('select', 'account-select');
  enabledSel.add(new Option('保持原状不变', 'keep'));
  enabledSel.add(new Option('统一启用接码链接', '1'));
  enabledSel.add(new Option('统一停用接码链接', '0'));

  const limitInput = element('input', 'account-select');
  limitInput.type = 'number';
  limitInput.min = '1';
  limitInput.placeholder = '留空保持原状，填数字统一设置最大成功次数（如 3）';

  const hoursInput = element('input', 'account-select');
  hoursInput.type = 'number';
  hoursInput.min = '1';
  hoursInput.placeholder = '留空保持原状，填小时数统一设置自动过期（如 24）';

  const twoFaInput = element('input', 'account-select');
  twoFaInput.placeholder = '留空保持原状，填密码统一写入 2FA（如 bb999）';

  const save = button('应用策略', () => {
    const now = Date.now();
    for (const a of editable) {
      if (enabledSel.value !== 'keep') a.linkEnabled = enabledSel.value === '1';
      if (limitInput.value) a.maxSuccessPulls = Math.max(1, Number(limitInput.value));
      if (hoursInput.value) a.linkExpiresAt = now + Math.max(1, Number(hoursInput.value)) * 3600000;
      if (twoFaInput.value.trim()) a.twoFa = twoFaInput.value.trim();
    }
    $('dialog').close();
    render();
    announce('已为 ' + editable.length + ' 个账号更新接码链接与 2FA 策略' + (skippedArchived ? '（已跳过 ' + skippedArchived + ' 个已结单账号）' : ''));
  }, 'primary');
  openPanel('批量链接策略',
    element('p', '', '一次性为选中的 ' + editable.length + ' 个账号设置链接启停、最大次数、过期时长或整批统一 2FA。' +
      (skippedArchived ? '（已自动排除 ' + skippedArchived + ' 个已结单销毁账号）' : '')),
    element('h3', '', '链接状态'), enabledSel,
    element('h3', '', '最大成功取码次数（可选）'), limitInput,
    element('h3', '', '链接自动过期时长（小时，可选）'), hoursInput,
    element('h3', '', '统一设置 2FA 密码（可选）'), twoFaInput,
    dialogActions(save));
}

function toggleLinks(targets = selected) {
  const arr = [...targets].filter(a => a.state !== 'archived');
  if (!arr.length) {
    announce('已结单销毁 Session 的账号无法重新启用链接');
    return;
  }
  const enableAll = arr.some(a => !a.linkEnabled);
  for (const a of arr) a.linkEnabled = enableAll;
  render();
  announce((enableAll ? '已启用 ' : '已停用 ') + arr.length + ' 个账号的买家接码链接');
}

function archiveSessionPanel(targets = selected) {
  const arr = [...targets];
  if (!arr.length) return;
  const list = element('ul', 'affected');
  for (const account of arr) {
    const item = element('li');
    item.append(element('span', '', account.name + ' · ' + cleanPhone(account.phone)), element('code', '', account.exportNote || '在库'));
    list.append(item);
  }
  const confirm = button('确认结单并销毁 Session', () => {
    for (const a of arr) {
      a.state = 'archived';
      a.linkEnabled = false;
      a.lastCode = null;
    }
    if (targets === selected) selected.clear();
    $('dialog').close();
    render();
    announce('已结单归档 ' + arr.length + ' 个账号（已注销后台设备并销毁私有 Session，对账记录已保留）');
  }, 'primary danger');
  openPanel('结单销毁 Session',
    element('p', '', '将向 Telegram 发送 log_out 主动退出后台设备、删除本地私有 .session 文件并永久停用接码链接；账号出库备注与拉取记录完整保留用于财务对账。'),
    list, dialogActions(confirm));
}

function stockSummaryPanel() {
  const byCountry = new Map();
  for (const a of accounts) {
    if (!byCountry.has(a.country)) {
      byCountry.set(a.country, { country: a.country, readyInStock: 0, idleInStock: 0, exported: 0, total: 0 });
    }
    const stat = byCountry.get(a.country);
    stat.total++;
    if (a.stockState === 'exported') stat.exported++;
    else if (a.state === 'ready' && a.linkEnabled) stat.readyInStock++;
    else if (a.state === 'idle') stat.idleInStock++;
  }
  const rows = [...byCountry.values()].sort((a, b) => b.readyInStock - a.readyInStock || b.total - a.total);
  const table = element('table', 'stock-grid');
  const thead = document.createElement('thead');
  const headRow = document.createElement('tr');
  for (const col of ['序号', '国家', '可售现货', '在库未测', '已出库', '总计']) headRow.append(element('th', '', col));
  thead.append(headRow);
  table.append(thead);
  const tbody = document.createElement('tbody');
  for (const [index, r] of rows.entries()) {
    const tr = element('tr', 'clickable');
    tr.title = '点击一键筛选 ' + r.country + ' 在库可接码现货';
    tr.onclick = () => {
      multiPhoneFilter = null;
      $('#country-filter').value = r.country;
      $('#stock').value = 'in_stock';
      statusFilter = 'ready';
      $('dialog').close();
      resetPage();
      announce('已筛选 ' + r.country + ' 在库可接码现货');
    };
    const label = countryChoices.find(([c]) => c === r.country)?.[1] || r.country;
    tr.append(
      element('td', 'record-number', String(index + 1)),
      element('td', '', label),
      element('td', 'stock-ready-num', String(r.readyInStock)),
      element('td', '', String(r.idleInStock)),
      element('td', '', String(r.exported)),
      element('td', '', String(r.total))
    );
    tbody.append(tr);
  }
  table.append(tbody);
  openPanel('按国家现货库存概览',
    element('p', '', '点击任意国家行，立即一键筛选该国家的「在库未出 + 可接码」现货准备出货。'),
    table, element('div', 'dialog-actions'));
  $('#body .dialog-actions').append(button('关闭', () => $('dialog').close(), 'box'));
}

function moveGroup(account, customTargets = null, customLabel = '') {
  const targets = customTargets ? [...customTargets] : account ? [account] : [...selected];
  const group = element('select', 'account-select');
  group.setAttribute('aria-label', '目标分组');
  function fillGroupOptions(selectValue) {
    group.replaceChildren();
    for (const name of groups) group.add(new Option(name));
    if (selectValue && groups.includes(selectValue)) group.value = selectValue;
  }
  fillGroupOptions(account?.group);
  const newRow = element('div', 'new-group-row');
  const newName = element('input', 'box');
  newName.placeholder = '输入新分组名称（如 12月乌兹别克批）';
  newName.maxLength = 32;
  const addGroupBtn = button('新建分组', () => {
    const val = newName.value.trim();
    if (!val || groups.includes(val)) {
      announce('请输入不重复的新分组名称');
      return;
    }
    groups.push(val);
    syncGroupSelects();
    fillGroupOptions(val);
    newName.value = '';
    announce('已新建分组：' + val);
  }, 'box');
  newRow.append(newName, addGroupBtn);

  const label = customLabel || (account ? account.name + ' · ' + shortGuid(account.guid) : '选中的 ' + targets.length + ' 个账号');
  const confirm = button('确认移动', () => {
    for (const target of targets) target.group = group.value;
    $('dialog').close();
    if (!account && !customTargets) selected.clear();
    render();
    announce('已将 ' + targets.length + ' 个账号移动到' + group.value);
  }, 'primary');
  openPanel('移动分组', element('p', '', '将 ' + label + ' 移动到'), group, newRow, dialogActions(confirm));
}

const accountMenu = $('#account-menu');
let menuTrigger;
let menuScrollY;

function closeAccountMenu(restoreFocus = false) {
  if (!menuTrigger) return;
  const trigger = menuTrigger;
  menuTrigger = null;
  trigger.setAttribute('aria-expanded', 'false');
  accountMenu.hidden = true;
  if (restoreFocus) trigger.focus({ preventScroll: true });
}

function toggleAccountMenu(account, trigger) {
  const same = menuTrigger === trigger;
  closeAccountMenu();
  if (same) return;
  menuTrigger = trigger;
  menuScrollY = window.scrollY;
  trigger.setAttribute('aria-expanded', 'true');
  accountMenu.setAttribute('aria-label', account.name + ' 的操作');
  const actions = [
    ['出库前查号', 'check', () => preExportCheckPanel([account])],
    ['复制出货文案', 'link', () => copyText(
      buyerPipeLine(account, false) + (account.twoFa ? '\n2fa：' + account.twoFa : ''),
      '已复制出货文案（手机号|接码链接' + (account.twoFa ? ' + 2fa' : '') + '）'
    )],
    [account.linkEnabled ? '停用接码链接' : '启用接码链接', 'lock', () => toggleLinks(new Set([account]))],
    ...(account.stockState === 'exported' ? [['退回在库（换码）', 'reset', () => returnToStockPanel(new Set([account]))]] : []),
    ...(account.state !== 'archived' ? [['结单销毁 Session', 'lock', () => archiveSessionPanel(new Set([account]))]] : []),
    ['导出 API', 'download', () => exportPanel('api', true, account)],
    ['导出文件', 'file', () => exportPanel('accounts', true, account)],
    ['重置 GUID', 'reset', () => confirmAccounts(false, new Set([account]))],
    ['移动分组', 'folder', () => moveGroup(account)],
    ['删除账号', 'trash', () => confirmAccounts(true, new Set([account]))]
  ];
  accountMenu.replaceChildren(...actions.map(([label, glyph, action]) => {
    const item = button(label, () => {
      closeAccountMenu(true);
      action();
    }, '', glyph);
    if (glyph === 'trash') item.classList.add('delete-item');
    item.setAttribute('role', 'menuitem');
    item.tabIndex = -1;
    return item;
  }));
  const rect = trigger.getBoundingClientRect();
  accountMenu.hidden = false;
  const height = accountMenu.offsetHeight;
  const top = rect.bottom + height + 12 <= innerHeight ? rect.bottom + 4 : rect.top - height - 4;
  accountMenu.style.top = Math.max(6, top) + 'px';
  accountMenu.style.left = Math.max(6, rect.right - accountMenu.offsetWidth) + 'px';
  accountMenu.firstElementChild.focus({ preventScroll: true });
}

accountMenu.onkeydown = event => {
  if (event.key === 'Tab') {
    closeAccountMenu(true);
    return;
  }
  const items = [...accountMenu.children];
  const index = items.indexOf(document.activeElement);
  const next = { ArrowDown: index + 1, ArrowUp: index - 1, Home: 0, End: items.length - 1 }[event.key];
  if (typeof next !== 'number') return;
  event.preventDefault();
  items[(next + items.length) % items.length].focus();
};

function dismissAccountMenu(event) {
  if (menuTrigger && !accountMenu.contains(event.target) && !menuTrigger.contains(event.target)) closeAccountMenu();
}
document.addEventListener('click', dismissAccountMenu);
document.addEventListener('focusin', dismissAccountMenu);
window.addEventListener('resize', () => closeAccountMenu());
window.addEventListener('scroll', () => {
  if (menuTrigger && window.scrollY !== menuScrollY) closeAccountMenu();
});

function row(account, number) {
  const tr = element('tr');
  const check = element('input');
  check.type = 'checkbox';
  check.checked = selected.has(account);
  check.setAttribute('aria-label', '选择 ' + account.name);
  check.onchange = () => {
    if (check.checked) selected.add(account);
    else selected.delete(account);
    updateSelection();
  };
  const actions = element('div', 'row-actions');
  const more = button('', event => toggleAccountMenu(account, event.currentTarget), 'more', 'more');
  more.setAttribute('aria-label', account.name + ' 的更多操作');
  more.setAttribute('aria-haspopup', 'menu');
  more.setAttribute('aria-controls', 'account-menu');
  more.setAttribute('aria-expanded', 'false');
  const detail = button('详情', () => details(account), 'link row-action', 'eye');
  const api = button('接码', () => apiPreview(account), 'link row-action', 'code');
  detail.title = '查看与编辑详情';
  api.title = '接码预览';
  actions.append(detail, api, more);

  const statusWrap = element('div', 'status-stack');
  statusWrap.append(badge(account.state));
  if (account.maxSuccessPulls) {
    statusWrap.append(element('span', 'status-sub', '已取 ' + account.successPullCount + '/' + account.maxSuccessPulls + ' 次'));
  }

  const lastWrap = element('div');
  const last = element('span', 'last', timestamp(account.pulled));
  if (account.pulled) last.title = new Date(account.pulled).toLocaleString('zh-CN', { hour12: false });
  lastWrap.append(last);
  if (account.lastCode) {
    lastWrap.append(document.createElement('br'), element('span', 'code-pill', account.lastCode));
  }

  tr.insertCell().append(check);
  tr.append(element('td', 'record-number', String(number)));
  for (const item of [identity(account), guidBlock(account), element('span', '', account.group), statusWrap, lastWrap, actions]) {
    const td = tr.insertCell();
    td.append(item);
  }
  return tr;
}

function pagination(pages, page, count, changePage) {
  pages.replaceChildren();
  if (!count) return;
  function add(number, glyph = '') {
    const control = button(glyph ? '' : number, () => {
      const panel = pages.closest('.panel');
      changePage(number);
      pages.querySelector('[aria-current]')?.focus({ preventScroll: true });
      if (panel.getBoundingClientRect().top < 0) {
        panel.scrollIntoView();
        panel.querySelector('tbody input, #records')?.focus({ preventScroll: true });
      }
    }, '', glyph);
    control.disabled = number < 1 || number > count;
    if (glyph) control.setAttribute('aria-label', glyph === 'left' ? '上一页' : '下一页');
    if (!glyph && number === page) control.setAttribute('aria-current', 'page');
    pages.append(control);
  }
  add(page - 1, 'left');
  for (let i = 1; i <= count; i++) {
    if (count <= 5 || i === 1 || i === count || Math.abs(page - i) <= 1 || (page === 1 && i === 3) || (page === count && i === count - 2)) add(i);
    else if (pages.lastChild.tagName === 'BUTTON') pages.append(element('span', '', '…'));
  }
  add(page + 1, 'right');
}

function matchesAccount(account, query) {
  return [account.name, account.phone, account.maskedPhone, account.country, account.exportNote || '', account.guid, shortGuid(account.guid)]
    .some(field => field.toLowerCase().replaceAll(' ', '').includes(query));
}

function render() {
  closeAccountMenu();
  const group = $('#group').value;
  const country = $('#country-filter').value;
  const stock = $('#stock').value;
  const query = $('#query').value.trim().toLowerCase().replaceAll(' ', '');
  filtered = accounts.filter(a => (!multiPhoneFilter || multiPhoneFilter.has(cleanPhone(a.phone))) && (!group || a.group === group) && (!country || a.country === country) && (!stock || a.stockState === stock) && (!statusFilter || a.state === statusFilter) &&
    matchesAccount(a, query));
  const size = Number($('#size').value);
  const count = Math.ceil(filtered.length / size);
  page = Math.min(page, count || 1);
  const offset = (page - 1) * size;
  visible = filtered.slice(offset, offset + size);
  for (const account of selected) {
    if (!filtered.includes(account)) selected.delete(account);
  }
  for (const chip of document.querySelectorAll('.metric')) {
    const key = chip.dataset.status;
    chip.setAttribute('aria-pressed', key === statusFilter);
    chip.querySelector('strong').textContent = key ? accounts.filter(a => a.state === key).length : accounts.length;
  }
  for (const select of document.querySelectorAll('.box select')) {
    select.parentElement.querySelector('span').textContent = select.selectedOptions[0].text;
  }
  $('tbody').replaceChildren(...visible.map((account, index) => row(account, offset + index + 1)));
  $('#empty').hidden = filtered.length > 0;
  $('#empty-label').textContent = accounts.length ? '没有匹配的账号' : '暂无账号';
  $('#reset').textContent = accounts.length ? '清除筛选' : '导入 Session';
  $('#total').textContent = '共 ' + filtered.length + ' 条';
  pagination($('#pages'), page, count, number => {
    page = number;
    render();
  });
  updateSelection();
}

function resetPage() {
  selected.clear();
  page = 1;
  render();
}

function clearFilters() {
  multiPhoneFilter = null;
  statusFilter = $('#query').value = $('#group').value = $('#country-filter').value = $('#stock').value = '';
  resetPage();
}

function multiLookupPanel() {
  const area = element('textarea', 'multi-input');
  area.placeholder = '每行粘贴一个手机号，或直接粘贴买家发来的 手机号|接码链接 文本，例如：\n998701188099|https://668.5689889.uk/ly/.../GetHTML\n14156209026';
  const confirm = button('筛选并勾选命中账号', () => {
    const rawLines = area.value.split(/\r?\n/).map(s => s.trim()).filter(Boolean);
    const parsed = new Set();
    for (const line of rawLines) {
      const head = line.split('|')[0];
      const digits = cleanPhone(head);
      if (digits.length >= 7) parsed.add(digits);
    }
    if (!parsed.size) {
      announce('未识别到有效手机号，请检查输入内容');
      return;
    }
    multiPhoneFilter = parsed;
    statusFilter = $('#query').value = $('#group').value = $('#country-filter').value = $('#stock').value = '';
    page = 1;
    selected.clear();
    const matched = accounts.filter(a => multiPhoneFilter.has(cleanPhone(a.phone)));
    for (const a of matched) selected.add(a);
    $('dialog').close();
    render();
    const missing = parsed.size - matched.length;
    announce('已定位并勾选 ' + matched.length + ' 个账号' + (missing > 0 ? '（' + missing + ' 个号码未在库中找到）' : ''));
  }, 'primary');
  openPanel('多号批量定位',
    element('p', '', '粘贴买家售后发来的一批手机号（自动兼容 手机号|链接 文本），一键筛出并勾选，方便直接批量查号或退回在库。'),
    area, dialogActions(confirm));
}

function pickByCountPanel() {
  const candidates = filtered.filter(a => a.stockState === 'in_stock' && a.state === 'ready' && a.linkEnabled);
  const input = element('input', 'account-select');
  input.type = 'number';
  input.min = '1';
  input.max = String(Math.max(1, candidates.length));
  input.value = String(Math.min(10, Math.max(1, candidates.length)));
  const confirm = button('精准勾选', () => {
    const n = Math.max(1, Number(input.value) || 0);
    if (!candidates.length) {
      announce('当前筛选下没有「在库 + 可接码 + 链接启用」的现货');
      return;
    }
    const picked = candidates.slice(0, n);
    selected.clear();
    for (const a of picked) selected.add(a);
    $('dialog').close();
    render();
    announce('已从当前筛选现货中精准勾选 ' + picked.length + ' 个账号' + (picked.length < n ? '（现货仅剩 ' + picked.length + ' 个）' : ''));
  }, 'primary');
  openPanel('按量快速选号',
    element('p', '', '当前筛选范围内共有 ' + candidates.length + ' 个「在库未出 + 可接码 + 链接启用」现货。输入要出货的数量，一键精准勾选前 N 个：'),
    input, dialogActions(confirm));
}

function openPanel(title, ...content) {
  stopActiveCheck();
  const glyph = {
    '账号详情': 'eye', '接码预览': 'code', '导出 API': 'download', '导出文件': 'file',
    '出库前查号': 'check', '批量导入 Session': 'upload', '删除账号': 'trash', '重置 GUID': 'reset', '退回在库': 'reset', '批量链接策略': 'link', '多号批量定位': 'list', '按量快速选号': 'check', '结单销毁 Session': 'lock', '按国家现货库存概览': 'rows',
    '移动分组': 'folder', '添加静态代理': 'server', '编辑静态代理': 'server', '修改登录密码': 'lock'
  }[title] || 'settings';
  $('#title').replaceChildren(icon(glyph), title);
  $('dialog').classList.toggle('destructive', glyph === 'trash');
  $('#toast').textContent = '';
  $('#body').replaceChildren(...content);
  if (!$('dialog').open) $('dialog').showModal();
  else $('#close').focus();
}

function details(account) {
  const info = element('dl');
  const phoneRow = element('div', 'guid');
  phoneRow.append(element('code', '', account.phone), button('', () => copyText(account.phone, '已复制完整手机号'), 'copy', 'copy'));

  const twoFaRow = element('div', 'guid');
  twoFaRow.append(element('code', '', account.twoFa || '未设置'));
  if (account.twoFa) twoFaRow.append(button('', () => copyText(account.twoFa, '已复制 2FA 密码'), 'copy', 'copy'));

  for (const [label, value] of [
    ['完整手机号', phoneRow],
    ['2FA 密码', twoFaRow],
    ['原设备指纹', element('span', 'muted', account.device)],
    ['买家接码链接', guidBlock(account, true)],
    ['链接有效期', element('span', 'muted', account.linkExpiresAt ? ('截止 ' + timestamp(account.linkExpiresAt)) : '长期有效（未设自动过期）')],
    ['当前状态', badge(account.state)]
  ]) {
    const data = element('dd');
    data.append(value);
    info.append(element('dt', '', label), data);
  }

  const editGrid = element('div', 'detail-edit-grid');
  const countryWrap = element('label', 'field');
  countryWrap.append(element('span', '', '归属国家（修正 +1/+7 歧义）'));
  const countrySelect = element('select', 'box');
  for (const [code, label] of countryChoices) countrySelect.add(new Option(label, code));
  countrySelect.value = account.country;
  countryWrap.append(countrySelect);

  const linkWrap = element('label', 'field');
  linkWrap.append(element('span', '', '买家接码链接状态'));
  const linkSelect = element('select', 'box');
  linkSelect.add(new Option('已启用（允许取码）', '1'));
  linkSelect.add(new Option('已停用（拒绝取码）', '0'));
  linkSelect.value = account.linkEnabled ? '1' : '0';
  if (account.state === 'archived') linkSelect.disabled = true;
  linkWrap.append(linkSelect);

  const limitWrap = element('label', 'field');
  limitWrap.append(element('span', '', '最大成功取码次数（留空不限）'));
  const limitInput = element('input', 'box');
  limitInput.type = 'number';
  limitInput.min = '1';
  limitInput.placeholder = '不限制';
  limitInput.value = account.maxSuccessPulls ?? '';
  limitWrap.append(limitInput);

  const twoFaWrap = element('label', 'field');
  twoFaWrap.append(element('span', '', '更新 2FA 密码'));
  const twoFaInput = element('input', 'box');
  twoFaInput.placeholder = '无 2FA 可留空';
  twoFaInput.value = account.twoFa;
  twoFaWrap.append(twoFaInput);

  const proxyWrap = element('label', 'field');
  proxyWrap.append(element('span', '', '代理策略（默认走达可云）'));
  const proxySelect = element('select', 'box');
  proxySelect.add(new Option('默认跟随达可云同国住宅代理', ''));
  for (const p of proxies.filter(item => item.enabled)) {
    proxySelect.add(new Option('静态覆盖 · ' + p.name + ' (' + p.type + ')', p.name));
  }
  proxySelect.value = account.staticProxyName || '';
  proxyWrap.append(proxySelect);

  const stockWrap = element('label', 'field');
  stockWrap.append(element('span', '', '出库库存状态'));
  const stockSelect = element('select', 'box');
  stockSelect.add(new Option('在库未出', 'in_stock'));
  stockSelect.add(new Option('已出库', 'exported'));
  stockSelect.value = account.stockState;
  stockWrap.append(stockSelect);

  const noteWrap = element('label', 'field');
  noteWrap.append(element('span', '', '出库备注（买家名 / 订单号）'));
  const noteInput = element('input', 'box');
  noteInput.maxLength = 64;
  noteInput.placeholder = '例如 订单 #2042 或买家名';
  noteInput.value = account.exportNote || '';
  noteWrap.append(noteInput);

  editGrid.append(countryWrap, linkWrap, limitWrap, twoFaWrap, proxyWrap, stockWrap, noteWrap);

  const actions = element('div', 'check-actions');
  actions.append(
    button('立即拉取验证码', () => apiPreview(account), 'box', 'code'),
    button('保存修改', () => {
      account.country = countrySelect.value;
      account.linkEnabled = linkSelect.value === '1';
      account.maxSuccessPulls = limitInput.value ? Math.max(1, Number(limitInput.value)) : null;
      account.twoFa = twoFaInput.value.trim();
      account.staticProxyName = proxySelect.value;
      account.stockState = stockSelect.value;
      account.exportNote = noteInput.value.trim();
      $('dialog').close();
      render();
      announce('已保存账号国家、代理、2FA 与出库/链接策略');
    }, 'primary')
  );

  openPanel('账号详情', identity(account), info, editGrid, actions);
}

function demoLimitPanel(account) {
  const id = account?.guid;
  const limits = readDemoLimits(id);
  const form = element('form', 'demo-limits');
  const fields = element('div', 'detail-edit-grid');

  function limitInput(label, value) {
    const field = element('label', 'field');
    const input = element('input', 'box');
    input.type = 'number';
    input.required = true;
    input.min = '0';
    input.max = String(Number.MAX_SAFE_INTEGER);
    input.value = String(value);
    field.append(element('span', '', label), input);
    fields.append(field);
    return input;
  }

  const codes = limitInput('获取验证码次数上限', limits.codes);
  const files = limitInput('下载文件次数上限', limits.files);
  function save(values) {
    try {
      if (values) localStorage.setItem(demoLimitKey(id), JSON.stringify(values));
      else localStorage.removeItem(demoLimitKey(id));
    } catch {
      announce('保存失败，请允许浏览器使用本地存储');
      return;
    }
    if (!account) updateDemoSummary();
    $('dialog').close();
    announce(values ? '已保存演示次数上限' : '此地址已恢复使用默认次数');
  }

  const actions = dialogActions(element('button', 'primary', '保存设置'));
  actions.firstElementChild.type = 'button';
  if (account) {
    const reset = button('使用默认值', () => save(null), 'link');
    reset.type = 'button';
    actions.prepend(reset);
  }
  form.onsubmit = event => {
    event.preventDefault();
    save({ codes: Number(codes.value), files: Number(files.value) });
  };
  form.append(fields, element('p', 'subnote', '填 0 停用对应操作。修改上限会保留已用次数。'), actions);
  const scope = account
    ? account.name + ' · ' + shortGuid(id) + '，仅设置这个演示地址。'
    : '适用于当前浏览器中所有未单独设置次数的演示地址。';
  openPanel(account ? '次数设置' : '默认次数设置', element('p', '', scope), form);
  codes.focus();
}

function demoAddress(account) {
  const cell = element('div', 'record-access');
  const link = element('a', 'link');
  link.href = 'access-preview.html#guid=' + encodeURIComponent(account.guid);
  link.target = '_blank';
  link.rel = 'noopener noreferrer';
  link.title = link.href;
  link.setAttribute('aria-label', '打开 ' + account.name + ' 的演示页（新窗口）');
  link.append(icon('link'), element('span', '', '打开'));
  const copy = button('', () => copyText(link.href, '已复制演示访问地址'), 'copy', 'copy');
  copy.title = '复制访问地址';
  copy.setAttribute('aria-label', '复制 ' + account.name + ' 的演示访问地址');
  const limits = button('次数设置', () => demoLimitPanel(account), 'edit-limits');
  limits.setAttribute('aria-label', account.name + ' 的次数设置');
  cell.append(link, copy, limits);
  return cell;
}

function renderHistory() {
  const result = $('#result');
  const actionType = $('#record-action');
  result.parentElement.querySelector('span').textContent = result.selectedOptions[0].text;
  actionType.parentElement.querySelector('span').textContent = actionType.selectedOptions[0].text;
  const query = $('#find-record').value.trim().toLowerCase().replaceAll(' ', '');
  const minutes = Number($('[data-minutes][aria-pressed=true]').dataset.minutes);
  const since = minutes ? Date.now() - minutes * 60000 : 0;
  const matches = records.filter(item => {
    if (item.at < since) return false;
    if (actionType.value && actionType.value !== item.actionType) return false;
    if (result.value && result.value !== item.result) return false;
    if (!query) return true;
    return matchesAccount(item.account, query) ||
      (item.codeValue || '').includes(query) ||
      (item.callerIp || '').toLowerCase().includes(query) ||
      (item.detail || '').toLowerCase().includes(query);
  });
  const successTotal = matches.filter(i => i.result === 'success').length;
  const noCodeTotal = matches.filter(i => i.result === 'no_code').length;
  const errorTotal = matches.filter(i => i.result === 'error').length;
  const sumEl = $('#history-summary');
  sumEl.replaceChildren();
  for (const [cls, label, val] of [
    ['', '当前筛选总计', matches.length],
    ['ok', '成功', successTotal],
    ['warn', '暂无新码', noCodeTotal],
    ['err', '失败 / 失效', errorTotal]
  ]) {
    const s = element('span', cls, label + ' ');
    s.append(element('strong', '', String(val)));
    sumEl.append(s);
  }
  const exportRecBtn = button('导出记录 CSV', () => {
    const lines = [
      '时间,账号名称,手机号,GUID,操作类型,结果,验证码,说明,来源IP,达可云出口IP,国家,耗时(ms)',
      ...matches.map(m => [
        timestamp(m.at), csvCell(m.account.name), csvCell(m.account.maskedPhone), m.account.guid,
        m.actionType === 'pre_export_check' ? '出库查号' : '买家接码',
        recordLabels[m.result] || m.result, m.codeValue || '', csvCell(m.detail),
        csvCell(m.callerIp), m.proxyExitIp || '', m.proxyCountry || '', m.durationMs
      ].join(','))
    ];
    downloadFile('TeleHub-pull-records-' + matches.length, 'csv', lines.join('\r\n') + '\r\n');
    announce('已导出 ' + matches.length + ' 条对账拉取记录 CSV');
  }, 'link');
  const defaultsButton = button('默认次数', () => demoLimitPanel(), 'link', 'settings');
  defaultsButton.style.marginLeft = 'auto';
  exportRecBtn.disabled = !matches.length;
  sumEl.append(defaultsButton, exportRecBtn);
  const sizePicker = $('#record-size');
  const size = Number(sizePicker.value);
  sizePicker.parentElement.querySelector('span').textContent = sizePicker.selectedOptions[0].text;
  const count = Math.ceil(matches.length / size);
  recordPage = Math.min(recordPage, count || 1);
  const offset = (recordPage - 1) * size;
  const rows = matches.slice(offset, offset + size);
  const byGuid = new Map(accounts.map(account => [account.guid, account]));
  historyAccount = rows.map(item => byGuid.get(item.account.guid)).find(Boolean);
  $('#records').replaceChildren(...rows.map((item, index) => {
    const line = element('div', 'entry');
    const number = element('span', 'record-number', String(offset + index + 1));
    const current = byGuid.get(item.account.guid);
    const idCol = current ? element('button', 'record-account-btn') : element('div');
    if (current) {
      idCol.type = 'button';
      idCol.title = '点击查看该账号详情与复查';
      idCol.onclick = () => details(current);
    }
    idCol.append(identity(current || item.account));
    const guidCol = element('div');
    guidCol.append(guidBlock(current || item.account));
    if (item.proxyLabel) {
      guidCol.append(element('div', 'status-sub', item.proxyLabel));
    } else if (item.proxyExitIp) {
      guidCol.append(element('div', 'status-sub', '达可云 ' + item.proxyCountry + ' · ' + item.proxyExitIp));
    }
    const resCol = element('div', 'status-stack');
    const typeTag = item.actionType === 'pre_export_check' ? '查号' : '接码';
    resCol.append(badge(item.result, typeTag + ' · ' + (item.codeValue ? item.codeValue : recordLabels[item.result])));
    resCol.append(element('span', 'status-sub', item.detail));

    const timeCol = element('div');
    timeCol.append(element('time', '', timestamp(item.at)), element('div', 'status-sub', item.callerIp + ' · ' + item.durationMs + 'ms'));
    const address = current ? demoAddress(current) : element('span', 'record-access muted', '已失效');
    line.append(number, idCol, guidCol, resCol, timeCol, address);
    return line;
  }));
  if (!matches.length) {
    const empty = element('div', 'no-data');
    empty.append(icon('search'), '没有匹配的拉取记录', button('清除筛选', clearHistoryFilters, 'link'));
    $('#records').append(empty);
  }
  $('#record-count').textContent = '共 ' + matches.length + ' 条记录';
  pagination($('#record-pages'), recordPage, count, number => {
    recordPage = number;
    renderHistory();
  });
}

function clearHistoryFilters() {
  $('#result').value = $('#record-action').value = $('#find-record').value = '';
  $('[data-minutes="0"]').click();
}

function resetHistory() {
  recordPage = 1;
  renderHistory();
}

function apiPreview(account) {
  const picker = element('select', 'account-select');
  picker.setAttribute('aria-label', '选择账号');
  for (const a of accounts) picker.add(new Option(a.name + ' (' + a.country + ') · ' + a.guid.slice(0, 8), a.guid));
  picker.value = account?.guid || accounts[0]?.guid || '';

  const form = element('form', 'lookup');
  const input = element('input', 'box');
  input.placeholder = '输入完整 GUID';
  input.setAttribute('aria-label', '查询账号 GUID');
  input.spellcheck = false;
  input.maxLength = 64;
  const submit = element('button', 'primary', '模拟拉取验证码');
  form.append(input, submit);

  let mode = 'json';
  const tabs = element('div', 'tab-switch');
  const jsonTab = button('JSON 接口返回', () => { mode = 'json'; syncMode(); }, '');
  const webTab = button('买家极简接码页', () => { mode = 'buyer'; syncMode(); }, '');
  const docTab = button('脚本对接示例', () => { mode = 'snippet'; syncMode(); }, '');
  tabs.append(jsonTab, webTab, docTab);

  const response = element('pre');
  response.setAttribute('aria-live', 'polite');
  const buyerCard = element('div', 'buyer-card');
  buyerCard.hidden = true;
  const snippetWrap = element('div');
  snippetWrap.hidden = true;
  const snippetCode = element('pre', 'export-preview');
  const copySnippetBtn = button('复制对接示例', () => copyText(snippetCode.textContent, '已复制脚本对接示例'), 'box', 'copy');
  snippetWrap.append(snippetCode, element('div', 'export-alert-actions'));
  snippetWrap.lastChild.append(copySnippetBtn);

  let lastPayload = null;
  let buyerCooldown = 0;
  let buyerCooldownTimer = null;
  function stopBuyerCooldown() {
    clearInterval(buyerCooldownTimer);
    buyerCooldownTimer = null;
    buyerCooldown = 0;
  }
  function startBuyerCooldown() {
    stopBuyerCooldown();
    buyerCooldown = Math.max(1, serviceConfig.minIntervalSeconds || 5);
    buyerCooldownTimer = setInterval(() => {
      if (!$('dialog').open) {
        stopBuyerCooldown();
        return;
      }
      buyerCooldown--;
      if (buyerCooldown <= 0) stopBuyerCooldown();
      if (mode === 'buyer') renderBuyerCard();
    }, 1000);
  }
  function renderSnippet() {
    const g = input.value.trim() || '{guid}';
    const base = (serviceConfig.publicBaseUrl || 'https://code.telehub.example').replace(/\/+$/, '');
    const prefix = (serviceConfig.linkPrefix || 'ly').replace(/^\/+|\/+$/g, '');
    snippetCode.textContent =
      '# 1. 买家极简网页（首屏 0 代理消耗，显示纯数字手机号与 2fa）\n' +
      base + '/' + prefix + '/' + g + '/GetHTML\n\n' +
      '# 2. 脚本/软件接口（支持 waitSeconds=0..15 长轮询，全链路 ≤30s）\n' +
      'curl "' + base + '/' + prefix + '/' + g + '/GetCode?waitSeconds=15"\n' +
      'curl "' + base + '/api/v1/code/' + g + '?waitSeconds=15"\n\n' +
      '# 状态码速查：\n' +
      '# 200 ready=已获新码 | no_code=暂无新码\n' +
      '# 403 链接停用/超次 | 404 链接已作废\n' +
      '# 410 过期或死号熔断 | 429 限流冷却 | 503 维护或代理不可用';
  }
  function syncMode() {
    jsonTab.setAttribute('aria-pressed', String(mode === 'json'));
    webTab.setAttribute('aria-pressed', String(mode === 'buyer'));
    docTab.setAttribute('aria-pressed', String(mode === 'snippet'));
    response.hidden = mode !== 'json';
    buyerCard.hidden = mode !== 'buyer';
    snippetWrap.hidden = mode !== 'snippet';
    if (mode === 'buyer') renderBuyerCard();
    if (mode === 'snippet') renderSnippet();
  }

  function renderBuyerCard() {
    const current = accounts.find(a => a.guid === input.value.trim().toLowerCase());
    if (!current) {
      buyerCard.replaceChildren(element('div', 'buyer-meta', '未找到对应账号的接码链接'));
      return;
    }
    const codeText = lastPayload?.code || current.lastCode || '-----';
    const modeHint = serviceConfig.htmlFetchMode === 'ssr_direct'
      ? 'SSR 直出模式（打开即服务端直出验证码，兼容传统脚本抓网页）'
      : '首屏直显手机号与 2fa（0 代理消耗）· 请先在 TG 点发码再点下方取码';
    const meta = lastPayload
      ? (lastPayload.error ? lastPayload.error : ('官方 777000 · ' + lastPayload.ageSeconds + 's 前收到（' + serviceConfig.maxCodeAgeSeconds + 's 内新码）· ' + lastPayload.proxyCountry))
      : modeHint;
    const btns = element('div', 'buyer-btns');
    const fetchBtn = button(
      buyerCooldown > 0 ? (buyerCooldown + 's 后可再次获取') : 'Get Code / 获取验证码',
      () => form.requestSubmit(),
      'primary', 'reset'
    );
    fetchBtn.disabled = buyerCooldown > 0;
    btns.append(
      fetchBtn,
      button('Copy Phone / 复制号码', () => copyText(cleanPhone(current.phone), '已复制纯数字手机号'), 'box', 'copy'),
      button('Copy Code / 复制验证码', () => copyText(codeText, '已复制验证码 ' + codeText), 'box', 'copy')
    );
    if (current.twoFa) {
      btns.append(button('Copy 2FA (' + current.twoFa + ')', () => copyText(current.twoFa, '已复制 2FA 密码'), 'box', 'lock'));
    }
    const buyerState = !serviceConfig.publicApiEnabled
      ? 'maintenance'
      : current.state === 'invalid' || current.state === 'archived'
        ? 'invalid'
        : !current.linkEnabled
          ? 'disabled'
          : (current.linkExpiresAt && Date.now() >= current.linkExpiresAt)
            ? 'expired'
            : 'ready';
    const openFullUrl = 'buyer-preview.html?phone=' + encodeURIComponent(cleanPhone(current.phone)) +
      '&twofa=' + encodeURIComponent(current.twoFa || '') +
      '&country=' + encodeURIComponent(current.country) +
      '&interval=' + encodeURIComponent(serviceConfig.minIntervalSeconds) +
      '&state=' + encodeURIComponent(buyerState);
    btns.append(button('打开完整买家页', () => window.open(openFullUrl, '_blank', 'noopener'), 'box', 'link'));
    const twoFaLine = element('div', 'buyer-meta', '2fa：' + (current.twoFa || 'None / 未设置'));
    const recentWrap = element('div', 'recent-codes');
    if (lastPayload?.recentCodes?.length) {
      recentWrap.append('最近 777000 新码：');
      for (const item of lastPayload.recentCodes) {
        recentWrap.append(element('span', '', item.code + ' (' + item.ageSeconds + 's前)'));
      }
    }
    buyerCard.replaceChildren(
      element('div', 'buyer-phone', 'Phone / 手机号：' + cleanPhone(current.phone) + ' · ' + current.country),
      element('div', 'buyer-code', codeText),
      twoFaLine,
      element('div', 'buyer-meta', meta),
      ...(lastPayload?.recentCodes?.length ? [recentWrap] : []),
      btns
    );
  }

  function prepare() {
    input.value = picker.value;
    lastPayload = null;
    response.textContent = '等待调用 · GET ' + (serviceConfig.publicBaseUrl || 'https://code.telehub.example') + '/api/v1/code/' + (input.value || '{guid}') + '?waitSeconds=15';
    renderBuyerCard();
    renderSnippet();
  }
  input.oninput = () => {
    picker.value = input.value.trim().toLowerCase();
    lastPayload = null;
    response.textContent = '等待调用';
    renderBuyerCard();
  };

  form.onsubmit = event => {
    event.preventDefault();
    if (!serviceConfig.publicApiEnabled) {
      lastPayload = { error: '503 · 对外接码总开关已关闭（维护模式），未触达代理与 TG' };
      response.textContent = JSON.stringify({ status: 503, code: 'MAINTENANCE_MODE', title: '系统维护中，请稍后再试' }, null, 2);
      renderBuyerCard();
      return;
    }
    const current = accounts.find(a => a.guid === input.value.trim().toLowerCase());
    if (!current) {
      lastPayload = { error: '404 · GUID 不存在或已重置作废' };
      response.textContent = JSON.stringify({ status: 404, code: 'GUID_NOT_FOUND', title: 'GUID 不存在或已重置作废' }, null, 2);
      renderBuyerCard();
      return;
    }
    if (!current.linkEnabled) {
      lastPayload = { error: '403 · 接码链接已停用，未触发代理提取' };
      response.textContent = JSON.stringify({ status: 403, code: 'LINK_DISABLED', title: '接码链接已停用' }, null, 2);
      renderBuyerCard();
      return;
    }
    if (current.linkExpiresAt && Date.now() >= current.linkExpiresAt) {
      lastPayload = { error: '410 · 接码链接已过自动过期时间，未触发代理提取' };
      response.textContent = JSON.stringify({ status: 410, code: 'LINK_EXPIRED', title: '接码链接已过期' }, null, 2);
      renderBuyerCard();
      return;
    }
    if (current.maxSuccessPulls && current.successPullCount >= current.maxSuccessPulls) {
      lastPayload = { error: '403 · 已达最大取码次数上限 (' + current.maxSuccessPulls + ' 次)' };
      response.textContent = JSON.stringify({ status: 403, code: 'QUOTA_EXCEEDED', title: '已达最大取码次数上限' }, null, 2);
      renderBuyerCard();
      return;
    }
    if (current.state === 'cooldown') {
      const waitSec = Math.max(15, Math.ceil(((current.cooldownUntil || Date.now() + 90000) - Date.now()) / 1000));
      lastPayload = { error: '429 · 账号处于 Telegram 限流冷却期，请 ' + waitSec + ' 秒后再试（不误杀活号、未消耗代理）' };
      response.textContent = JSON.stringify({ status: 429, code: 'TG_FLOOD_WAIT', retryAfterSeconds: waitSec, title: 'TG 官方限流冷却中' }, null, 2);
      renderBuyerCard();
      return;
    }
    if (current.state === 'archived') {
      lastPayload = { error: '410 · 账号已过保结单并销毁后台 Session，保留历史对账记录，无法再取码' };
      response.textContent = JSON.stringify({ status: 410, code: 'SESSION_ARCHIVED', title: '账号已结单归档（后台 Session 已销毁）' }, null, 2);
      renderBuyerCard();
      return;
    }
    if (current.state === 'invalid') {
      lastPayload = { error: '410 · 账号已失效/被踢出，已熔断不再消耗达可云代理' };
      response.textContent = JSON.stringify({ status: 410, code: 'ACCOUNT_INVALID', title: '账号已失效（死号已熔断）' }, null, 2);
      renderBuyerCard();
      return;
    }
    const useStatic = Boolean(current.staticProxyName);
    if (!useStatic && !duckIpConfig.appKey.trim()) {
      lastPayload = { error: '503 · 达可云 AppKey 为空，已硬阻断（严禁回退直连）' };
      response.textContent = JSON.stringify({ status: 503, code: 'PROXY_UNAVAILABLE', title: '达可云 AppKey 未配置，已阻断未直连' }, null, 2);
      renderBuyerCard();
      return;
    }
    const at = Date.now();
    const newCode = String(10000 + Math.floor(Math.random() * 89999));
    const ageSeconds = Math.floor(Math.random() * 14) + 2;
    const exitIp = useStatic ? (proxies.find(p => p.name === current.staticProxyName)?.host || '43.132.18.21') : (countryExitIps[current.country] || '181.53.142.88');
    const prevCode = current.lastCode;
    current.pulled = at;
    current.state = 'ready';
    current.lastCode = newCode;
    current.successPullCount++;
    records.unshift({
      account: current,
      actionType: 'code_pull',
      result: 'success',
      codeValue: newCode,
      detail: useStatic ? ('已提取官方 777000 登录码（经静态代理）') : '已提取官方 777000 登录码',
      callerIp: '管理员预览',
      proxyLabel: useStatic ? ('静态:' + current.staticProxyName + ' · ' + exitIp) : '',
      proxyExitIp: exitIp,
      proxyCountry: current.country,
      durationMs: 520 + Math.floor(Math.random() * 380),
      at
    });
    const recentCodes = [{ code: newCode, receivedAt: new Date(at - ageSeconds * 1000).toISOString(), ageSeconds }];
    if (prevCode && prevCode !== newCode) {
      recentCodes.push({ code: prevCode, receivedAt: new Date(at - (ageSeconds + 65) * 1000).toISOString(), ageSeconds: ageSeconds + 65 });
    }
    lastPayload = {
      guid: current.guid,
      status: 'ready',
      codeType: 'app_login_code',
      phone: cleanPhone(current.phone),
      code: newCode,
      twoFactorPassword: current.twoFa || null,
      receivedAt: recentCodes[0].receivedAt,
      ageSeconds,
      recentCodes,
      cacheHit: false,
      proxyExitIp: exitIp,
      proxyCountry: current.country,
      remainingPulls: current.maxSuccessPulls ? Math.max(0, current.maxSuccessPulls - current.successPullCount) : null
    };
    response.textContent = JSON.stringify(lastPayload, null, 2);
    startBuyerCooldown();
    renderBuyerCard();
    render();
    if (!$('#history').hidden) renderHistory();
    announce('已拉取官方登录码 ' + newCode + '，并写入拉取记录');
  };
  picker.onchange = prepare;
  prepare();
  syncMode();
  openPanel('接码预览',
    element('p', '', '通过达可云同国代理并携带原设备指纹读取 777000 最新 5–6 位及 Web 登录码与 2FA，可切换预览买家极简页与脚本对接示例。'),
    picker, form, tabs, response, buyerCard, snippetWrap);
}

function importPanel() {
  const items = [
    { file: '573108829901.session + .json', name: '哥伦比亚新号 01', phone: '573108829901', country: 'CO', twoFa: 'Co#9901', device: devices[0] },
    { file: '14156207712_tdata.zip', name: '美国直登号 02 (tdata)', phone: '14156207712', country: 'US', twoFa: 'Us@7712', device: devices[1] },
    { file: '998701188099.session（重复手机号演示）', name: '乌兹别克 01（库内已存在）', phone: '998701188099', country: 'UZ', twoFa: 'bb999', device: devices[0] }
  ];
  const area = element('div', 'samples');
  const checks = items.map(item => {
    const check = element('input');
    check.type = 'checkbox';
    check.checked = true;
    const label = element('label');
    label.append(check, icon('folder'), item.file, element('span', '', item.country + ' · ' + (item.twoFa ? '含 2FA' : '无 2FA')));
    area.append(label);
    return check;
  });
  const group = element('select', 'account-select');
  group.setAttribute('aria-label', '导入到分组');
  for (const name of groups) group.add(new Option(name));
  group.value = $('#group').value || $('#default-group').value;

  const defaultTwoFaInput = element('input', 'account-select');
  defaultTwoFaInput.placeholder = '留空则按各号原 .json；填密码（如 bb999）给未自带 2FA 的号统一填充';

  const limitInput = element('input', 'account-select');
  limitInput.type = 'number';
  limitInput.min = '1';
  limitInput.placeholder = '留空表示不限制最大成功取码次数';

  const submit = button('确认导入 Session', () => {
    const chosen = items.filter((_, index) => checks[index].checked);
    const maxPulls = limitInput.value ? Math.max(1, Number(limitInput.value)) : null;
    const fallbackTwoFa = defaultTwoFaInput.value.trim();
    const existingPhones = new Set(accounts.map(a => cleanPhone(a.phone)));
    const fresh = [];
    let skipped = 0;
    for (const item of chosen) {
      if (existingPhones.has(cleanPhone(item.phone))) {
        skipped++;
        continue;
      }
      fresh.push(item);
    }
    accounts.unshift(...fresh.map((item, i) => ({
      name: item.name,
      phone: cleanPhone(item.phone),
      maskedPhone: maskPhone(item.phone),
      country: item.country,
      twoFa: item.twoFa || fallbackTwoFa,
      device: item.device,
      guid: crypto.randomUUID(),
      slot: (i + 1) % 8,
      state: 'idle',
      cooldownUntil: null,
      stockState: 'in_stock',
      exportNote: '',
      staticProxyName: '',
      group: group.value,
      linkEnabled: true,
      maxSuccessPulls: maxPulls,
      successPullCount: 0,
      lastCode: null,
      pulled: null
    })));
    $('dialog').close();
    clearFilters();
    announce('导入完成：成功 ' + fresh.length + ' 个' + (skipped ? '，跳过重复手机号 ' + skipped + ' 个（未覆盖原 GUID）' : ''));
  }, 'primary');
  area.onchange = () => submit.disabled = !checks.some(check => check.checked);
  const apiWarn = !serviceConfig.defaultApiId
    ? element('div', 'export-alert', '提示：「设置」中尚未填写默认 Telegram API ID，若导入无配套 .json 的裸 .session 将无法连接 TG。')
    : null;
  openPanel('批量导入 Session',
    element('p', '', '优先原生导入 Telethon .session + 同名 .json 或 .zip 批量包；tdata .zip 仅支持无本地锁屏密码版本。重复手机号默认跳过不覆盖原 GUID。'),
    ...(apiWarn ? [apiWarn] : []),
    area, element('h3', '', '导入到分组'), group,
    element('h3', '', '默认统一 2FA 密码（可选）'), defaultTwoFaInput,
    element('h3', '', '默认单号最大取码次数（可选）'), limitInput, dialogActions(submit));
}

// 达可云配置与一键测试提取
function syncDuckIpForm() {
  $('#duck-api').value = duckIpConfig.apiBase;
  $('#duck-key').value = duckIpConfig.appKey;
  $('#duck-country').value = duckIpConfig.countryCode;
  $('#duck-rotation').value = duckIpConfig.rotationMode;
  $('#duck-life').value = String(duckIpConfig.lifeMinutes);
  $('#duck-pt').value = String(duckIpConfig.productType);
}

const duckIpToggle = $('#duckip-toggle');
const duckIpFields = $('#duckip-config');
const duckIpHealth = $('#duckip-health');
let healthBeforeEdit;
let duckIpTestTimer;

function setDuckIpEditing(editing, { saved = false } = {}) {
  if (editing) {
    healthBeforeEdit = duckIpHealth.textContent;
  } else if (!duckIpFields.hidden && !saved) {
    clearTimeout(duckIpTestTimer);
    $('#duckip-result').hidden = true;
    duckIpHealth.textContent = healthBeforeEdit;
  }

  if (!editing) syncDuckIpForm();
  duckIpFields.hidden = !editing;
  $('#duckip-save').hidden = !editing;
  duckIpToggle.setAttribute('aria-expanded', String(editing));
  duckIpToggle.className = editing ? 'box' : 'primary';
  duckIpToggle.replaceChildren(icon(editing ? 'close' : 'settings'), editing ? '取消' : '设置');
}

duckIpToggle.onclick = () => setDuckIpEditing(duckIpFields.hidden);

$('#duckip-save').onclick = () => {
  const apiBase = $('#duck-api').value.trim();
  if (!/^https?:\/\//i.test(apiBase) || apiBase.includes('@')) {
    announce('提取接口仅允许 http/https，且禁止在 URL 中携带凭据');
    $('#duck-api').focus();
    return;
  }
  const invalidField = duckIpFields.querySelector(':invalid');
  if (invalidField) {
    invalidField.reportValidity();
    return;
  }

  duckIpConfig.apiBase = apiBase;
  duckIpConfig.appKey = $('#duck-key').value.trim();
  duckIpConfig.countryCode = $('#duck-country').value;
  duckIpConfig.rotationMode = $('#duck-rotation').value;
  duckIpConfig.lifeMinutes = Math.max(5, Math.min(1440, Number($('#duck-life').value) || 30));
  duckIpConfig.productType = Math.max(1, Number($('#duck-pt').value) || 9);
  setDuckIpEditing(false, { saved: true });
  duckIpToggle.focus();
  announce('已保存达可云代理通道配置');
};

$('#duckip-test').onclick = () => {
  clearTimeout(duckIpTestTimer);
  const box = $('#duckip-result');
  const key = $('#duck-key').value.trim();
  const target = $('#duck-country').value === 'AUTO' ? 'US' : $('#duck-country').value;
  box.hidden = false;
  if (!key) {
    box.className = 'duckip-result fail';
    box.textContent = '测试阻断：达可云 AppKey 为空。已触发全局熔断拦截，绝不回退本机直连 IP。';
    duckIpHealth.textContent = '已熔断（AppKey 未配置）';
    return;
  }
  box.className = 'duckip-result';
  box.textContent = '正在排队通过 250ms 全局节流锁向达可云提取 ' + target + ' 住宅 SOCKS5 节点，并核验真实出口归属地…';
  duckIpTestTimer = setTimeout(() => {
    const exitIp = countryExitIps[target] || '69.164.218.41';
    const port = 10000 + Math.floor(Math.random() * 40000);
    const ms = 640 + Math.floor(Math.random() * 420);
    box.className = 'duckip-result ok';
    box.textContent = '提取与国家核验通过：SOCKS5 节点 ' + exitIp + ':' + port + ' ｜ 实测出口 IP ' + exitIp + '（' + target + '，匹配目标国家）｜ 耗时 ' + ms + 'ms ｜ 有效期 ' + ($('#duck-life').value || 30) + ' 分钟';
    duckIpHealth.textContent = '正常（未熔断）';
  }, 450);
};

const proxies = [
  { name: '香港备用 01', type: 'SOCKS5', host: '43.132.18.21', port: 1080, username: 'hk_user', enabled: true },
  { name: '新加坡专线 01', type: 'HTTP', host: '118.200.41.97', port: 8080, username: '', enabled: false }
];

function renderProxies() {
  const enabled = proxies.filter(proxy => proxy.enabled).length;
  $('#proxy-count').textContent = '共 ' + proxies.length + ' 个静态代理';
  $('#enabled-count').textContent = enabled + ' 已启用';
  $('#disabled-count').textContent = (proxies.length - enabled) + ' 已停用';
  $('#nodes').replaceChildren(...proxies.map((proxy, index) => {
    const line = element('div', 'entry');
    const nameWrap = element('div');
    const label = element('b', 'node-name', proxy.name);
    label.prepend(icon('server'));
    nameWrap.append(label, element('div', 'status-sub', proxy.host + ':' + proxy.port + (proxy.username ? ' · 已配凭据' : ' · 无密码')));
    const actions = element('div', 'row-actions');
    const toggle = button(proxy.enabled ? '停用' : '启用', () => {
      proxy.enabled = !proxy.enabled;
      let unbound = 0;
      if (!proxy.enabled) {
        for (const a of accounts) {
          if (a.staticProxyName === proxy.name) {
            a.staticProxyName = '';
            unbound++;
          }
        }
      }
      renderProxies();
      if (unbound) {
        render();
        announce('已停用静态代理「' + proxy.name + '」，原绑定的 ' + unbound + ' 个账号已自动回退至达可云通道');
      }
    }, 'link');
    const remove = button('删除', () => {
      const idx = proxies.indexOf(proxy);
      if (idx >= 0) proxies.splice(idx, 1);
      let unbound = 0;
      for (const a of accounts) {
        if (a.staticProxyName === proxy.name) {
          a.staticProxyName = '';
          unbound++;
        }
      }
      renderProxies();
      if (unbound) render();
      announce('已删除静态代理「' + proxy.name + '」' + (unbound ? '，原绑定的 ' + unbound + ' 个账号已回退至达可云通道' : ''));
    }, 'link');
    remove.style.color = 'var(--danger)';
    actions.append(toggle, button('编辑', () => proxyPanel(proxy), 'link'), remove);
    line.append(element('span', 'record-number', String(index + 1)), nameWrap, element('span', 'protocol', proxy.type),
      element('span', 'badge ' + (proxy.enabled ? 'ready' : 'idle'), proxy.enabled ? '已启用' : '已停用'), actions);
    return line;
  }));
}

function proxyPanel(proxy) {
  const name = element('input', 'account-select');
  name.placeholder = '例如 美国静态 01';
  name.value = proxy?.name || '';
  const type = element('select', 'account-select');
  for (const protocol of ['SOCKS5', 'HTTP']) type.add(new Option(protocol));
  type.value = proxy?.type || 'SOCKS5';
  const host = element('input', 'account-select');
  host.placeholder = '主机 IP 或域名';
  host.value = proxy?.host || '';
  const port = element('input', 'account-select');
  port.type = 'number';
  port.placeholder = '端口（如 1080）';
  port.value = proxy?.port || '';
  const username = element('input', 'account-select');
  username.placeholder = '用户名（可选）';
  username.value = proxy?.username || '';

  const save = button('保存静态代理', () => {
    const n = name.value.trim();
    const h = host.value.trim();
    const p = Number(port.value);
    if (!n || !h || !p || p < 1 || p > 65535) {
      announce('请填写有效的名称、主机地址和端口');
      return;
    }
    if (proxies.some(item => item !== proxy && item.name === n)) {
      announce('已存在同名静态代理，请更换名称');
      return;
    }
    const oldName = proxy?.name;
    const item = { name: n, type: type.value, host: h, port: p, username: username.value.trim(), enabled: proxy?.enabled ?? true };
    if (proxy) {
      proxies[proxies.indexOf(proxy)] = item;
      if (oldName && oldName !== n) {
        for (const a of accounts) {
          if (a.staticProxyName === oldName) a.staticProxyName = n;
        }
        render();
      }
    } else {
      proxies.push(item);
    }
    $('dialog').close();
    renderProxies();
    announce('已保存静态代理条目');
  }, 'primary');
  openPanel(proxy ? '编辑静态代理' : '添加静态代理',
    element('p', '', '仅在为个别账号手动指定覆盖时使用，未绑定的账号默认全部走达可云动态住宅代理。'),
    element('h3', '', '代理名称'), name, element('h3', '', '协议'), type,
    element('h3', '', '主机地址'), host, element('h3', '', '端口'), port,
    element('h3', '', '用户名（可选）'), username, dialogActions(save));
}

// 设置页分组
const settingsTabs = [...document.querySelectorAll('.settings-tabs [role=tab]')];
const settingsCard = $('.settings-card');

function selectSettingsTab(tab) {
  for (const item of settingsTabs) {
    const active = item === tab;
    item.tabIndex = active ? 0 : -1;
    item.setAttribute('aria-selected', String(active));
    $('#' + item.getAttribute('aria-controls')).hidden = !active;
  }

  settingsCard.hidden = tab.id === 'personal-tab';
  if (tab.id === 'limits-tab') updateDemoSummary();
  if (tab.id === 'runtime-tab') $('#settings-health').textContent = duckIpHealth.textContent;
}

settingsTabs.forEach((tab, index) => {
  tab.onclick = () => selectSettingsTab(tab);
  tab.onkeydown = event => {
    const count = settingsTabs.length;
    const next = {
      ArrowLeft: (index + count - 1) % count,
      ArrowRight: (index + 1) % count,
      Home: 0,
      End: count - 1
    }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    selectSettingsTab(settingsTabs[next]);
    settingsTabs[next].focus();
  };
});

function updateDemoSummary() {
  const { codes, files } = readDemoLimits();
  $('#demo-limits-summary').textContent = '获取验证码 ' + codes + ' 次 · 下载文件 ' + files + ' 次';
}

$('#settings-demo-limits').onclick = () => demoLimitPanel();
$('#settings-ip').textContent = $('#server-public-ip').textContent;
$('#copy-settings-ip').onclick = $('#copy-server-ip').onclick = () => copyText($('#server-public-ip').textContent, '已复制出口公网 IP');
settingsCard.oninput = () => {
  $('#service-save-state').textContent = '有未保存的修改';
};

function syncServiceSettingsForm() {
  $('#service-save-state').textContent = '服务配置仅在本次演示中有效。';
  $('#public-api-enabled').value = serviceConfig.publicApiEnabled ? '1' : '0';
  $('#public-base').value = serviceConfig.publicBaseUrl;
  $('#backup-base').value = serviceConfig.backupBaseUrl;
  $('#link-prefix').value = serviceConfig.linkPrefix;
  $('#html-fetch-mode').value = serviceConfig.htmlFetchMode;
  $('#trust-proxy-headers').value = serviceConfig.trustProxyHeaders;
  $('#min-interval').value = String(serviceConfig.minIntervalSeconds);
  $('#cache-seconds').value = String(serviceConfig.cacheSeconds);
  $('#max-code-age').value = String(serviceConfig.maxCodeAgeSeconds);
  $('#check-concurrency').value = String(serviceConfig.checkConcurrency);
  $('#record-retention').value = String(serviceConfig.recordRetentionDays);
  $('#default-api-id').value = serviceConfig.defaultApiId;
}

$('#save-service-settings').onclick = () => {
  const invalid = settingsCard.querySelector(':invalid');
  if (invalid) {
    selectSettingsTab($('#' + invalid.closest('[role=tabpanel]').getAttribute('aria-labelledby')));
    invalid.reportValidity();
    return;
  }

  serviceConfig.publicApiEnabled = $('#public-api-enabled').value === '1';
  serviceConfig.publicBaseUrl = $('#public-base').value.trim() || 'https://668.5689889.uk';
  serviceConfig.backupBaseUrl = $('#backup-base').value.trim();
  serviceConfig.linkPrefix = ($('#link-prefix').value.trim() || 'ly').replace(/[^a-zA-Z0-9_-]/g, '') || 'ly';
  serviceConfig.htmlFetchMode = $('#html-fetch-mode').value;
  serviceConfig.trustProxyHeaders = $('#trust-proxy-headers').value;
  serviceConfig.minIntervalSeconds = Math.max(1, Number($('#min-interval').value) || 5);
  serviceConfig.cacheSeconds = Number($('#cache-seconds').value || 8);
  serviceConfig.maxCodeAgeSeconds = Math.max(30, Math.min(3600, Number($('#max-code-age').value) || 300));
  serviceConfig.checkConcurrency = Math.max(1, Math.min(10, Number($('#check-concurrency').value) || 3));
  serviceConfig.recordRetentionDays = Math.max(7, Math.min(180, Number($('#record-retention').value) || 30));
  serviceConfig.defaultApiId = $('#default-api-id').value.trim();
  syncServiceSettingsForm();
  announce(serviceConfig.publicApiEnabled ? '已保存服务配置' : '已保存服务配置，对外服务已暂停');
};

$('#change-password').onclick = () => {
  const cur = element('input', 'account-select');
  cur.type = 'password';
  cur.placeholder = '输入当前登录密码';
  const next = element('input', 'account-select');
  next.type = 'password';
  next.placeholder = '输入新密码（至少 12 位）';
  const confirmPwd = element('input', 'account-select');
  confirmPwd.type = 'password';
  confirmPwd.placeholder = '再次输入新密码';
  const save = button('确认修改', () => {
    if (!cur.value || next.value.length < 12 || next.value !== confirmPwd.value) {
      announce('请检查当前密码、新密码长度（≥12位）且两次输入一致');
      return;
    }
    $('dialog').close();
    announce('演示：密码已更新，正式版将注销所有设备旧会话');
  }, 'primary');
  openPanel('修改登录密码',
    element('p', '', '保存后所有设备的管理后台登录会话将立即失效，需使用新密码重新登录。'),
    element('h3', '', '当前密码'), cur, element('h3', '', '新密码'), next, element('h3', '', '确认新密码'), confirmPwd, dialogActions(save));
};

$('#all').onchange = event => {
  for (const account of visible) {
    if (event.target.checked) selected.add(account);
    else selected.delete(account);
  }
  render();
};
$('#select-matches').onclick = () => {
  filtered.forEach(account => selected.add(account));
  render();
};
$('#bulk-check').onclick = () => preExportCheckPanel([...selected]);
$('#bulk-toggle-link').onclick = () => batchLinkPolicyPanel(selected);
$('#bulk-return-stock').onclick = () => returnToStockPanel(selected);
$('#bulk-archive').onclick = () => archiveSessionPanel(selected);
$('#export-api').onclick = () => exportPanel('api');
$('#bulk-export').onclick = () => exportPanel('api', true);
$('#export-file').onclick = () => exportPanel('accounts');
$('#bulk-file').onclick = () => exportPanel('accounts', true);
$('#reset-guid').onclick = () => confirmAccounts(false);
$('#delete-accounts').onclick = () => confirmAccounts(true);
$('#move').onclick = () => moveGroup();
$('#cancel').onclick = () => {
  selected.clear();
  render();
  $('tbody input')?.focus({ preventScroll: true });
};
$('#query').oninput = resetPage;
$('#group').onchange = resetPage;
$('#country-filter').onchange = resetPage;
$('#stock').onchange = resetPage;
$('#multi-lookup').onclick = multiLookupPanel;
$('#pick-count').onclick = pickByCountPanel;
$('#clear').onclick = clearFilters;
$('#reset').onclick = () => accounts.length ? clearFilters() : importPanel();
$('#import').onclick = importPanel;
$('#api').onclick = () => apiPreview($('#history').hidden ? visible[0] : historyAccount);
$('#close').onclick = () => $('dialog').close();
$('dialog').addEventListener('close', stopActiveCheck);
$('#add').onclick = () => proxyPanel();
$('#clear-history-filters').onclick = clearHistoryFilters;
$('#find-record').oninput = $('#result').onchange = $('#record-action').onchange = resetHistory;
for (const range of document.querySelectorAll('[data-minutes]')) {
  range.onclick = () => {
    $('[data-minutes][aria-pressed=true]').setAttribute('aria-pressed', 'false');
    range.setAttribute('aria-pressed', 'true');
    resetHistory();
  };
}
$('#record-size').onchange = resetHistory;

$('#collapse').onclick = () => {
  const collapsed = document.body.classList.toggle('collapsed');
  $('#collapse').setAttribute('aria-expanded', String(!collapsed));
  $('#collapse').setAttribute('aria-label', collapsed ? '展开导航' : '收起导航');
};
$('#home').onclick = () => {
  $('[data-view=accounts]').click();
  clearFilters();
};
$('#profile').onclick = () => $('[data-view=settings]').click();
$('#recent').onclick = () => $('[data-view=history]').click();
$('#quick-search').onclick = () => {
  $('[data-view=accounts]').click();
  $('#query').focus();
  $('#query').select();
};
const themeTrigger = $('#switch-theme');
const themeOptions = $('#theme-options');
function toggleThemeOptions(open) {
  themeOptions.hidden = !open;
  themeTrigger.setAttribute('aria-expanded', String(open));
  if (open) themeOptions.querySelector('[aria-pressed=true]').focus();
}

themeTrigger.onclick = () => toggleThemeOptions(themeOptions.hidden);
function dismissThemeOptions(event) {
  if (!themeOptions.hidden && !event.target.closest('.theme-picker')) toggleThemeOptions(false);
}
document.addEventListener('click', dismissThemeOptions);
document.addEventListener('focusin', dismissThemeOptions);

const narrow = matchMedia('(max-width: 900px)');
function setDrawer(open) {
  const wasOpen = !$('#shade').hidden;
  $('#sidebar').hidden = narrow.matches && !open;
  $('#shade').hidden = !open;
  $('main').inert = open;
  $('#drawer').setAttribute('aria-expanded', String(open));
  if (open) $('#sidebar [aria-current]').focus();
  else if (wasOpen && narrow.matches) $('#drawer').focus({ preventScroll: true });
}

$('#drawer').onclick = () => setDrawer(true);
$('#shade').onclick = () => setDrawer(false);
document.addEventListener('keydown', event => {
  if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === 'k' && !$('dialog').open) {
    event.preventDefault();
    $('#quick-search').click();
  }
  if (event.key === 'Escape' && menuTrigger) {
    closeAccountMenu(true);
    return;
  }
  if (event.key === 'Escape' && !themeOptions.hidden) {
    toggleThemeOptions(false);
    themeTrigger.focus();
    return;
  }
  if (event.key === 'Escape' && !$('#shade').hidden) setDrawer(false);
});
narrow.addEventListener('change', () => setDrawer(false));
setDrawer(false);

const navigation = document.querySelectorAll('[data-view]');
for (const item of navigation) {
  item.title = item.textContent;
  item.setAttribute('aria-label', item.textContent);
  item.onclick = () => {
    const view = item.dataset.view;
    $('#sidebar [aria-current]').removeAttribute('aria-current');
    item.setAttribute('aria-current', 'page');
    for (const tab of navigation) $('#' + tab.dataset.view).hidden = tab !== item;
    $('#api').hidden = view !== 'accounts' && view !== 'history';
    $('#import').hidden = $('#export-api').hidden = $('#export-file').hidden = view !== 'accounts';
    $('#add').hidden = view !== 'proxies';
    $('h1').textContent = item.textContent;
    document.title = 'TeleHub · ' + item.textContent;
    $('#current').textContent = item.textContent;
    if (view === 'history') renderHistory();
    if (view === 'proxies') {
      setDuckIpEditing(false);
      renderProxies();
    }
    if (view === 'settings') selectSettingsTab($('.settings-tabs [aria-selected=true]'));
    setDrawer(false);
    window.scrollTo(0, 0);
  };
}

const settingsKey = 'telehub.preview.preferences';
const defaults = { theme: 'dark', size: '8', density: 'normal', group: groups[0] };
function loadSettings() {
  try {
    return JSON.parse(localStorage.getItem(settingsKey)) || defaults;
  } catch {
    return defaults;
  }
}

function saveSettings() {
  try {
    localStorage.setItem(settingsKey, JSON.stringify({
      theme: document.documentElement.dataset.theme,
      size: $('#size').value,
      density: $('#density').value,
      group: $('#default-group').value
    }));
  } catch {
    $('#saved').textContent = '浏览器未允许保存，偏好仅在当前页面生效。';
  }
}

function setTheme(theme) {
  document.documentElement.dataset.theme = theme;
  for (const control of document.querySelectorAll('.themes button')) {
    control.setAttribute('aria-pressed', control.dataset.theme === theme);
  }
}

function applySettings(values) {
  setTheme(['dark', 'light', 'auto'].includes(values.theme) ? values.theme : defaults.theme);
  $('#density').value = values.density === 'compact' ? 'compact' : defaults.density;
  $('#default-group').value = groups.includes(values.group) ? values.group : defaults.group;
  $('#page-size').value = $('#size').value = ['8', '16', '32'].includes(values.size) ? values.size : defaults.size;
  document.body.classList.toggle('compact', $('#density').value === 'compact');
  resetPage();
}

for (const control of document.querySelectorAll('.themes button')) {
  control.onclick = () => {
    setTheme(control.dataset.theme);
    saveSettings();
    toggleThemeOptions(false);
    themeTrigger.focus();
  };
}
$('#density').onchange = () => {
  document.body.classList.toggle('compact', $('#density').value === 'compact');
  saveSettings();
};
$('#default-group').onchange = saveSettings;
$('#size').onchange = $('#page-size').onchange = event => {
  $('#size').value = $('#page-size').value = event.target.value;
  resetPage();
  saveSettings();
};
$('#defaults').onclick = () => {
  applySettings(defaults);
  saveSettings();
  announce('已恢复默认偏好');
};
syncServiceSettingsForm();
applySettings(loadSettings());
