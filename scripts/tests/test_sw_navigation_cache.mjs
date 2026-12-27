// sw.js 导航缓存行为测试（Node 内置 test runner，无需浏览器/依赖）。
//
// 用 vm 加载真实 sw.js，注入最小的 self / caches / fetch 替身，验证：
//   - 根路径且未重定向的导航响应写入根键 './'
//   - /index.html 的 308（redirected === true）不写入根键
//   - 非根路径的 200 HTML 导航也不写入根键（避免覆盖离线启动页）

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import test from 'node:test';
import vm from 'node:vm';
import { webcrypto } from 'node:crypto';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const SW_PATH = path.resolve(
  HERE,
  '../../src/SeatFlow.Browser/wwwroot/sw.js',
);
const SW_SOURCE = readFileSync(SW_PATH, 'utf8');
const ORIGIN = 'https://online.seatflow.work';
const ROOT_URL = `${ORIGIN}/`;

function makeNavigationResponse({ redirected = false, ok = true } = {}) {
  return {
    ok,
    redirected,
    clone() {
      return makeNavigationResponse({ redirected, ok });
    },
  };
}

function createHarness({
  navResponse,
  navUrl = ROOT_URL,
  scope = `${ORIGIN}/`,
}) {
  const listeners = new Map();
  const cacheStore = new Map();
  const cache = {
    async put(key, response) {
      cacheStore.set(typeof key === 'string' ? key : key.url, response);
    },
    async match(key) {
      return cacheStore.get(typeof key === 'string' ? key : key.url);
    },
    async add(key) {
      cacheStore.set(String(key), new Response(''));
    },
    async delete(key) {
      return cacheStore.delete(String(key));
    },
  };
  const caches = {
    async open() {
      return cache;
    },
    async match(key) {
      return cache.match(key);
    },
    async keys() {
      return [];
    },
    async delete() {
      return true;
    },
  };
  const fetched = [];
  const fetchImpl = async (input, init = {}) => {
    const url = typeof input === 'string' ? input : input.url;
    fetched.push(url);
    if (init && init.cache === 'no-store') {
      return new Response('// version descriptor', {
        headers: { 'content-type': 'application/javascript' },
      });
    }
    return navResponse;
  };
  const context = {
    self: {
      location: { origin: ORIGIN, href: `${ORIGIN}/sw.js` },
      registration: { scope },
      clients: { claim: async () => {} },
      skipWaiting: async () => {},
      addEventListener(type, callback) {
        if (!listeners.has(type)) listeners.set(type, []);
        listeners.get(type).push(callback);
      },
    },
    caches,
    fetch: fetchImpl,
    Response,
    Request,
    Headers,
    URL,
    URLSearchParams,
    TextEncoder,
    TextDecoder,
    crypto: webcrypto,
    console,
    setTimeout,
    clearTimeout,
  };
  vm.createContext(context);
  vm.runInContext(SW_SOURCE, context);
  return { listeners, cacheStore, fetched, navUrl };
}

async function simulateNavigation(harness) {
  const fetchListeners = harness.listeners.get('fetch');
  assert.ok(fetchListeners && fetchListeners.length > 0, 'sw.js 应注册 fetch 监听');
  const request = {
    url: harness.navUrl,
    method: 'GET',
    mode: 'navigate',
    headers: new Headers(),
  };
  const waitUntil = [];
  let respondWith;
  const event = {
    request,
    waitUntil(promise) {
      waitUntil.push(promise);
    },
    respondWith(promise) {
      respondWith = promise;
    },
  };
  for (const listener of fetchListeners) listener(event);
  assert.ok(respondWith, 'fetch 监听应为导航调用 respondWith');
  const response = await respondWith;
  await Promise.allSettled(waitUntil);
  return response;
}

test('根路径未重定向导航写入根键 ./', async () => {
  const harness = createHarness({ navResponse: makeNavigationResponse() });
  await simulateNavigation(harness);
  assert.ok(harness.cacheStore.has('./'));
});

test('根路径的重定向响应也不写入根键', async () => {
  const harness = createHarness({
    navResponse: makeNavigationResponse({ redirected: true }),
  });
  await simulateNavigation(harness);
  assert.equal(harness.cacheStore.has('./'), false);
});

test('/index.html 的 308 重定向不写入根键', async () => {
  const harness = createHarness({
    navResponse: makeNavigationResponse({ redirected: true }),
    navUrl: `${ORIGIN}/index.html`,
  });
  await simulateNavigation(harness);
  assert.equal(harness.cacheStore.has('./'), false);
});

test('非根路径的 200 HTML 导航不覆盖根键', async () => {
  const harness = createHarness({
    navResponse: makeNavigationResponse(),
    navUrl: `${ORIGIN}/other`,
  });
  await simulateNavigation(harness);
  assert.equal(harness.cacheStore.has('./'), false);
});

test('子路径部署时以作用域根路径写入根键', async () => {
  const harness = createHarness({
    navResponse: makeNavigationResponse(),
    navUrl: `${ORIGIN}/sub/`,
    scope: `${ORIGIN}/sub/`,
  });
  await simulateNavigation(harness);
  assert.ok(harness.cacheStore.has('./'));
});
