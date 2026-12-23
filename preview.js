'use strict';

const $ = selector => document.querySelector(selector);
const groups = ['运营一组', '运营二组', '海外业务', '测试组'];
const states = { success: '拉取成功', idle: '未拉取', error: '拉取失败' };
const names = ['林知远', 'Mia Chen', '周亦安', 'Alex Wang', '许星河', 'Ethan Lee', '陈小满', 'Noah Zhang'];
const phones = ['+86 138 **** 6821', '+1 415 *** 9026', '+86 186 **** 3579', '+44 7700 ** 2846',
  '+86 159 **** 8103', '+1 650 *** 3328', '+86 132 **** 4702', '+65 9123 ** 76'];
const started = Date.now();
let accounts = Array.from({ length: 128 }, (_, i) => {
  const slot = i % 8;
  const offset = [1, 4, 12, null, 32, 45, null, 77][slot];
  const state = i % 16 === 3 ? 'idle' : i % 32 === 5 ? 'error' : 'success';
  return {
    name: i < 8 ? names[i] : '演示账号 ' + String(i + 1).padStart(3, '0'),
    phone: i < 8 ? phones[i] : '未关联手机号',
    guid: crypto.randomUUID(), slot, state, group: groups[[0, 2, 0, 1, 1, 2, 3, 0][slot]],
    event: offset ? started - (offset + 90 * Math.floor(i / 8)) * 60000 : null,
    pulled: state === 'idle' ? null : started - (i + 1) * 74000
  };
});
const records = accounts.filter(a => a.pulled).map(account => ({
  account, state: account.state, at: account.pulled
}));
const selected = new Set();
let page = 1;
let visible = [];
let filtered = [];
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
  messageTimer = setTimeout(() => target.textContent = '', 2300);
}

function timestamp(value) {
  if (!value) return '—';
  const date = new Date(value);
  return date.toLocaleDateString('sv-SE').slice(5) + ' ' + date.toTimeString().slice(0, 8);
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
for (const group of groups) {
  $('#group').add(new Option(group, group));
  $('#default-group').add(new Option(group, group));
}

function identity(account) {
  const block = element('div', 'identity');
  const data = element('div');
  data.append(element('b', '', account.name), element('small', '', account.phone));
  block.append(element('span', 'avatar pic' + account.slot), data);
  return block;
}

function badge(account) {
  return element('span', 'badge ' + account.state, states[account.state]);
}

function shortGuid(id) {
  return id.slice(0, 8) + '…' + id.slice(-6);
}

function guidBlock(account, full = false) {
  const block = element('div', 'guid');
  const id = account.guid;
  const value = element('code', '', full ? id : shortGuid(id));
  value.title = id;
  if (!accounts.includes(account)) {
    block.append(value, element('small', 'retired', '已失效'));
    return block;
  }
  const copy = button('', async () => {
    try {
      await navigator.clipboard.writeText(id);
      announce('已复制完整 GUID');
    } catch {
      if (!full) details(account);
      const range = document.createRange();
      range.selectNodeContents($('#body .guid code'));
      window.getSelection().removeAllRanges();
      window.getSelection().addRange(range);
      announce('已选中 GUID，请手动复制');
    }
  }, 'copy', 'copy');
  copy.title = '复制完整 GUID';
  copy.setAttribute('aria-label', '复制 ' + account.name + ' 的 GUID');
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
  name: '账号名称', guid: 'GUID', group: '分组', status: '上次拉取结果', lastPulledAt: '上次拉取时间（UTC）'
};

function serializeAccounts(items, format) {
  const rows = items.map(account => ({
    name: account.name,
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

function exportPanel(kind, selectedOnly = false, account) {
  const isFile = kind === 'accounts';
  const scope = element('select', 'account-select');
  scope.setAttribute('aria-label', '导出范围');
  const choices = [];
  function addChoice(label, items) {
    scope.add(new Option(label + '（' + items.length + ' 个账号）', choices.length));
    choices.push(items);
  }
  if (account) addChoice(account.name, [account]);
  else if (selected.size) addChoice('已勾选', [...selected]);
  if (!selectedOnly) {
    addChoice('全部筛选结果', filtered);
    if (filtered.length > visible.length) addChoice('当前页', visible);
  }
  scope.disabled = choices.length === 1;
  const format = element('select', 'account-select');
  format.setAttribute('aria-label', '文件格式');
  if (isFile) {
    format.add(new Option('CSV · 适合 Excel 打开', 'csv'));
    format.add(new Option('JSON · 结构化数据', 'json'));
  } else {
    format.add(new Option('TXT · 每行一个示例地址', 'txt'));
    format.add(new Option('CSV · 账号名称、GUID、示例地址', 'csv'));
  }
  const preview = element('pre', 'export-preview');
  preview.setAttribute('aria-live', 'polite');
  const address = item => 'https://telehub.invalid/notification-status/' + item.guid;
  const fileName = items => 'TeleHub-' + kind + '-' + items.length;
  const download = button('下载', () => {
    const items = choices[scope.selectedIndex];
    try {
      if (isFile) {
        downloadFile(fileName(items), format.value, serializeAccounts(items, format.value));
      } else {
        const lines = format.value === 'csv'
          ? ['账号名称,GUID,通知状态示例地址', ...items.map(a => csvCell(a.name) + ',' + a.guid + ',' + address(a))]
          : items.map(address);
        downloadFile(fileName(items), format.value, lines.join('\r\n') + '\r\n');
      }
    } catch {
      announce('文件生成失败，请重试');
      return;
    }
    $('dialog').close();
    announce(isFile ? '已导出 ' + items.length + ' 个账号' : '已生成 ' + items.length + ' 个账号的示例地址');
  }, 'primary', 'download');
  function refreshPreview() {
    const items = choices[scope.selectedIndex];
    preview.textContent = isFile ? fileName(items) + '.' + format.value : address(items[0]);
    download.lastChild.textContent = '下载 ' + format.value.toUpperCase();
  }
  scope.onchange = format.onchange = refreshPreview;
  refreshPreview();
  const description = isFile
    ? '仅导出账号列表，不包含手机号、会话文件或拉取记录。'
    : '仅导出通知状态的模拟地址，无法联网调用。';
  const fields = element('div', 'export-fields');
  if (isFile) {
    for (const label of Object.values(accountFields)) fields.append(element('span', '', label));
  }
  openPanel(isFile ? '导出文件' : '导出 API', element('p', '', description),
    element('h3', '', '导出范围'), scope, element('h3', '', '文件格式'), format,
    ...(isFile ? [element('h3', '', '账号字段'), fields] : []),
    element('h3', '', isFile ? '文件名' : account ? '地址预览' : '首条地址预览'), preview, dialogActions(download));
}

function confirmAccounts(remove, targets = selected) {
  const count = targets.size;
  const list = element('ul', 'affected');
  for (const account of targets) {
    const item = element('li');
    item.append(element('span', '', account.name), element('code', '', shortGuid(account.guid)));
    list.append(item);
  }
  const message = remove
    ? '将从当前演示中移除这 ' + count + ' 个账号，保留历史拉取记录。'
    : '将为这 ' + count + ' 个账号重新生成 GUID。旧编号和旧示例地址将失效，历史记录保留原编号。';
  const confirm = button(remove ? '确认删除' : '确认重置', () => {
    // Replace objects so existing history keeps the original identifiers.
    accounts = remove
      ? accounts.filter(account => !targets.has(account))
      : accounts.map(account => targets.has(account) ? { ...account, guid: crypto.randomUUID() } : account);
    if (targets === selected) selected.clear();
    $('dialog').close();
    render();
    announce(remove ? '已删除 ' + count + ' 个演示账号' : '已为 ' + count + ' 个账号重置 GUID');
  }, remove ? 'primary danger' : 'primary');
  openPanel(remove ? '删除账号' : '重置 GUID', element('p', '', message), list, dialogActions(confirm));
}

function moveGroup(account) {
  const targets = account ? [account] : [...selected];
  const group = element('select', 'account-select');
  group.setAttribute('aria-label', '目标分组');
  for (const name of groups) group.add(new Option(name));
  if (account) group.value = account.group;
  const label = account ? account.name + ' · ' + shortGuid(account.guid) : '选中的 ' + targets.length + ' 个账号';
  const confirm = button('确认移动', () => {
    for (const target of targets) target.group = group.value;
    $('dialog').close();
    if (!account) selected.clear();
    render();
    announce('已移动到' + group.value);
  }, 'primary');
  openPanel('移动分组', element('p', '', '将 ' + label + ' 移动到'), group, dialogActions(confirm));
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
    ['导出 API', 'download', () => exportPanel('status', true, account)],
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

function row(account) {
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
  const api = button('API 预览', () => apiPreview(account), 'link row-action', 'code');
  detail.title = '详情';
  api.title = 'API 预览';
  actions.append(detail, api, more);
  const last = element('span', 'last', timestamp(account.pulled));
  if (account.pulled) last.title = new Date(account.pulled).toLocaleString('zh-CN', { hour12: false });
  for (const item of [check, identity(account), guidBlock(account), element('span', '', account.group), badge(account), last, actions]) {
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
  return [account.name, account.phone, account.guid, shortGuid(account.guid)]
    .some(field => field.toLowerCase().replaceAll(' ', '').includes(query));
}

function render() {
  closeAccountMenu();
  const group = $('#group').value;
  const query = $('#query').value.trim().toLowerCase().replaceAll(' ', '');
  filtered = accounts.filter(a => (!group || a.group === group) && (!statusFilter || a.state === statusFilter) &&
    matchesAccount(a, query));
  const size = Number($('#size').value);
  const count = Math.ceil(filtered.length / size);
  page = Math.min(page, count || 1);
  visible = filtered.slice((page - 1) * size, page * size);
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
  $('tbody').replaceChildren(...visible.map(row));
  $('#empty').hidden = filtered.length > 0;
  $('#empty-label').textContent = accounts.length ? '没有匹配的账号' : '暂无账号';
  $('#reset').textContent = accounts.length ? '清除筛选' : '批量导入';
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
  statusFilter = $('#query').value = $('#group').value = '';
  resetPage();
}

function openPanel(title, ...content) {
  const glyph = {
    '账号详情': 'eye', 'API 预览': 'code', '导出 API': 'download', '导出文件': 'file', '批量导入 Session': 'upload',
    '删除账号': 'trash', '重置 GUID': 'reset', '移动分组': 'folder', '添加代理': 'server', '编辑代理': 'server'
  }[title];
  $('#title').replaceChildren(icon(glyph), title);
  $('dialog').classList.toggle('destructive', glyph === 'trash');
  $('#toast').textContent = '';
  $('#body').replaceChildren(...content);
  if (!$('dialog').open) $('dialog').showModal();
  else $('#close').focus();
}

function details(account) {
  const info = element('dl');
  for (const [label, value] of [['账号 GUID', guidBlock(account, true)], ['分组', account.group], ['上次拉取结果', badge(account)],
    ['上次拉取时间', timestamp(account.pulled)]]) {
    const data = element('dd');
    data.append(value);
    info.append(element('dt', '', label), data);
  }
  openPanel('账号详情', identity(account), info, button('API 预览', () => apiPreview(account), 'primary', 'code'));
}

function renderHistory() {
  const result = $('#result');
  result.parentElement.querySelector('span').textContent = result.selectedOptions[0].text;
  const query = $('#find-record').value.trim().toLowerCase().replaceAll(' ', '');
  const minutes = Number($('[data-minutes][aria-pressed=true]').dataset.minutes);
  const since = minutes ? Date.now() - minutes * 60000 : 0;
  const matches = records.filter(item => item.at >= since && (!result.value || result.value === item.state)
    && matchesAccount(item.account, query));
  const sizePicker = $('#record-size');
  const size = Number(sizePicker.value);
  sizePicker.parentElement.querySelector('span').textContent = sizePicker.selectedOptions[0].text;
  const count = Math.ceil(matches.length / size);
  recordPage = Math.min(recordPage, count || 1);
  const rows = matches.slice((recordPage - 1) * size, recordPage * size);
  historyAccount = rows.find(item => accounts.includes(item.account))?.account;
  $('#records').replaceChildren(...rows.map(item => {
    const line = element('div', 'entry');
    line.append(identity(item.account), guidBlock(item.account), badge(item), element('time', '', timestamp(item.at)));
    return line;
  }));
  if (!matches.length) {
    const empty = element('div', 'no-data');
    empty.append(icon('search'), '没有匹配的拉取记录',
      button('清除筛选', clearHistoryFilters, 'link'));
    $('#records').append(empty);
  }
  $('#record-count').textContent = '共 ' + matches.length + ' 条记录';
  pagination($('#record-pages'), recordPage, count, number => {
    recordPage = number;
    renderHistory();
  });
}

function clearHistoryFilters() {
  $('#result').value = $('#find-record').value = '';
  $('[data-minutes="0"]').click();
}

function resetHistory() {
  recordPage = 1;
  renderHistory();
}

function apiPreview(account) {
  const picker = element('select', 'account-select');
  picker.setAttribute('aria-label', '预览账号');
  for (const a of accounts) picker.add(new Option(a.name + ' · ' + a.guid.slice(0, 8), a.guid));
  picker.value = account?.guid || '';
  const form = element('form', 'lookup');
  const input = element('input', 'box');
  input.placeholder = '输入完整 GUID';
  input.setAttribute('aria-label', '查询账号 GUID');
  input.spellcheck = false;
  input.maxLength = 64;
  const submit = element('button', 'primary', '模拟调用');
  form.append(input, submit);
  const response = element('pre');
  response.setAttribute('aria-live', 'polite');
  function prepare() {
    input.value = picker.value;
    response.textContent = '等待调用';
  }
  input.oninput = () => {
    picker.value = input.value.trim().toLowerCase();
    response.textContent = '等待调用';
  };
  form.onsubmit = event => {
    event.preventDefault();
    const current = accounts.find(a => a.guid === input.value.trim().toLowerCase());
    if (!current) {
      response.textContent = JSON.stringify({ error: '未找到账号，请检查完整 GUID' }, null, 2);
      return;
    }
    const at = Date.now();
    current.pulled = at;
    current.state = 'success';
    records.unshift({ account: current, state: current.state, at });
    response.textContent = JSON.stringify({
      guid: current.guid,
      status: current.state,
      lastNotificationAt: current.event ? new Date(current.event).toISOString() : null
    }, null, 2);
    render();
    if (!$('#history').hidden) renderHistory();
    announce('模拟调用完成，已写入拉取记录');
  };
  picker.onchange = prepare;
  prepare();
  openPanel('API 预览', element('p', '', '选择账号或粘贴完整 GUID，点击模拟调用后才会查询通知状态。'), picker, form,
    element('h3', '', '响应示例 · JSON'), response, element('p', '', '仅使用演示数据，不发送网络请求。'));
}

function importPanel() {
  const items = ['华东运营', '海外客服', '产品支持'].map((name, i) => ({
    name, guid: crypto.randomUUID(), slot: i + 1, state: 'idle', phone: '未关联手机号', event: null
  }));
  const area = element('div', 'samples');
  const checks = items.map((item, i) => {
    const check = element('input');
    check.type = 'checkbox';
    check.checked = true;
    const label = element('label');
    label.append(check, icon('folder'), 'demo-0' + (i + 1) + '.session', element('span', '', item.name));
    area.append(label);
    return check;
  });
  const group = element('select', 'account-select');
  group.setAttribute('aria-label', '导入到分组');
  for (const name of groups) group.add(new Option(name));
  group.value = $('#group').value || $('#default-group').value;
  const submit = button('确认导入', () => {
    const chosen = items.filter((item, index) => checks[index].checked);
    accounts.unshift(...chosen.map(item => ({ ...item, pulled: null, group: group.value })));
    $('dialog').close();
    clearFilters();
    announce('已导入 ' + chosen.length + ' 个示例账号并分配 GUID');
  }, 'primary');
  area.onchange = () => submit.disabled = !checks.some(check => check.checked);
  openPanel('批量导入 Session', element('p', '', '勾选模拟条目，每个账号将分配独立 GUID。刷新页面后恢复初始数据。'),
    area, element('h3', '', '导入到分组'), group, dialogActions(submit));
}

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
$('#export-api').onclick = () => exportPanel('status');
$('#bulk-export').onclick = () => exportPanel('status', true);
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
$('#clear').onclick = clearFilters;
$('#reset').onclick = () => accounts.length ? clearFilters() : importPanel();
$('#import').onclick = importPanel;
$('#api').onclick = () => apiPreview($('#history').hidden ? visible[0] : historyAccount);
$('#close').onclick = () => $('dialog').close();
$('#clear-history-filters').onclick = clearHistoryFilters;
$('#find-record').oninput = $('#result').onchange = resetHistory;
for (const range of document.querySelectorAll('[data-minutes]')) {
  range.onclick = () => {
    $('[data-minutes][aria-pressed=true]').setAttribute('aria-pressed', 'false');
    range.setAttribute('aria-pressed', 'true');
    resetHistory();
  };
}
$('#record-size').onchange = resetHistory;

const proxies = [
  { name: '香港 01', type: 'SOCKS5', enabled: true },
  { name: '东京 01', type: 'HTTP', enabled: true },
  { name: '新加坡 01', type: 'SOCKS5', enabled: false }
];

function renderProxies() {
  const enabled = proxies.filter(proxy => proxy.enabled).length;
  $('#proxy-count').textContent = '共 ' + proxies.length + ' 个代理';
  $('#enabled-count').textContent = enabled + ' 已启用';
  $('#disabled-count').textContent = (proxies.length - enabled) + ' 已停用';
  $('#nodes').replaceChildren(...proxies.map(proxy => {
    const line = element('div', 'entry');
    const label = element('b', 'node-name', proxy.name);
    label.prepend(icon('server'));
    const actions = element('div', 'row-actions');
    const toggle = button(proxy.enabled ? '停用' : '启用', () => {
      proxy.enabled = !proxy.enabled;
      renderProxies();
      $('#nodes').children[proxies.indexOf(proxy)].querySelector('button').focus();
    }, 'link');
    actions.append(toggle, button('编辑', () => proxyPanel(proxy), 'link'));
    line.append(label, element('span', 'protocol', proxy.type),
      element('span', 'badge ' + (proxy.enabled ? 'success' : 'idle'), proxy.enabled ? '已启用' : '已停用'), actions);
    return line;
  }));
}

function proxyPanel(proxy) {
  const name = element('input', 'account-select');
  name.setAttribute('aria-label', '代理名称');
  name.maxLength = 20;
  name.placeholder = '例如 香港 02';
  name.value = proxy?.name || '';
  const type = element('select', 'account-select');
  type.setAttribute('aria-label', '代理类型');
  for (const protocol of ['SOCKS5', 'HTTP']) type.add(new Option(protocol));
  type.value = proxy?.type || 'SOCKS5';
  const save = button('保存', () => {
    const value = name.value.trim();
    if (!value || proxies.some(item => item !== proxy && item.name === value)) {
      announce('请填写不重复的代理名称');
      name.focus();
      return;
    }
    const item = { name: value, type: type.value, enabled: proxy?.enabled ?? false };
    if (proxy) proxies[proxies.indexOf(proxy)] = item;
    else proxies.push(item);
    $('dialog').close();
    renderProxies();
    announce('已保存代理条目');
  }, 'primary');
  openPanel(proxy ? '编辑代理' : '添加代理', element('p', '', '仅用于演示，请勿填写地址或凭据。'),
    element('h3', '', '代理名称'), name, element('h3', '', '代理类型'), type, dialogActions(save));
}
$('#add').onclick = () => proxyPanel();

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
    if (view === 'proxies') renderProxies();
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
applySettings(loadSettings());
