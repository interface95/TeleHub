'use strict';

const address = /^#guid=([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$/i.exec(location.hash);
if (address) {
  showDemo(address[1].toLowerCase());
} else {
  document.querySelector('#invalid-address').hidden = false;
}

window.addEventListener('hashchange', () => location.reload());

function showDemo(id) {
  const samples = ['482016', '905274', '317862'];
  const codeKey = 'telehub.demo.codes.' + id;
  const fileKey = 'telehub.demo.file.' + id;
  const codeButton = document.querySelector('#get-sample');
  const fileButton = document.querySelector('#get-file');
  const note = document.querySelector('#scope-note');
  let used = 0;
  let downloads = 0;
  let memoryOnly = false;

  document.querySelector('#demo-id').textContent = id.slice(0, 8) + '…' + id.slice(-6);
  document.querySelector('#demo-content').hidden = false;
  note.hidden = false;

  function render() {
    const limits = readDemoLimits(id);
    document.querySelector('#sample-number').textContent = used ? samples[(used - 1) % samples.length] : '------';
    document.querySelector('#code-quota').textContent = '剩余 ' + Math.max(0, limits.codes - used) + ' / ' + limits.codes + ' 次';
    document.querySelector('#file-quota').textContent = '剩余 ' + Math.max(0, limits.files - downloads) + ' / ' + limits.files + ' 次';
    codeButton.disabled = used >= limits.codes;
    fileButton.disabled = downloads >= limits.files;
  }

  function readCount(key) {
    const count = Number(localStorage.getItem(key));
    return Number.isSafeInteger(count) && count >= 0 ? count : 0;
  }

  function syncUsage(changedKey) {
    if (!memoryOnly) {
      try {
        if (changedKey === codeKey) {
          localStorage.setItem(codeKey, String(used));
        } else if (changedKey === fileKey) {
          localStorage.setItem(fileKey, String(downloads));
        } else {
          used = readCount(codeKey);
          downloads = readCount(fileKey);
        }
      } catch {
        memoryOnly = true;
        note.textContent = '浏览器存储不可用，演示次数仅在当前页面内有效。';
      }
    }
    render();
  }

  function consume(key, button, action) {
    function apply() {
      syncUsage();
      if (button.disabled) return;
      action();
      syncUsage(key);
    }

    if (memoryOnly || !navigator.locks) return apply();
    return navigator.locks.request(key, apply).catch(() => {
      note.textContent = '未能更新演示次数，请刷新页面后重试。';
    });
  }

  codeButton.onclick = () => consume(codeKey, codeButton, () => { used++; });
  fileButton.onclick = () => consume(fileKey, fileButton, () => {
    const file = document.createElement('a');
    file.href = 'data:text/plain;charset=utf-8,' + encodeURIComponent('TeleHub 前端演示\n这是一份模拟下载的示例文本。\n');
    file.download = 'telehub-sample.txt';
    file.click();
    downloads++;
    document.querySelector('#notice').textContent = '已发起示例文件下载';
    setTimeout(() => document.querySelector('#notice').textContent = '', 2400);
  });

  window.addEventListener('storage', event => {
    if ([codeKey, fileKey, demoLimitKey(id), demoLimitKey(), null].includes(event.key)) syncUsage();
  });
  syncUsage();
}
