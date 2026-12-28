'use strict';

const initialDemoLimits = { codes: 3, files: 1 };
const demoLimitKey = (id = 'default') => 'telehub.demo.limits.' + id;

function readDemoLimits(id) {
  const keys = id ? [demoLimitKey(id), demoLimitKey()] : [demoLimitKey()];
  for (const key of keys) {
    try {
      const limits = JSON.parse(localStorage.getItem(key));
      if (limits && [limits.codes, limits.files].every(n => Number.isSafeInteger(n) && n >= 0)) {
        return limits;
      }
    } catch {
      // 存储不可用或数据损坏时继续使用默认上限。
    }
  }
  return initialDemoLimits;
}
