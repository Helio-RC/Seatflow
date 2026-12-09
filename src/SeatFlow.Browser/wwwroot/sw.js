// SeatFlow PWA Service Worker（站点根作用域，classic script，随 wwwroot 发布）
//
// 目标：安装为独立应用；首次访问后断网仍能启动（数据本就在 IndexedDB）。
//
// 分流原则（与服务端的缓存策略互补：Worker 对内容哈希文件给 immutable，对入口给 no-cache）：
//   导航            → 网络优先，失败回退缓存的 index.html
//   入口文件        → 网络优先（index.html / dotnet.js / boot.json / 卫星资源不带指纹，cache-first 会把人钉在旧版本）
//   带指纹的 _framework 资源 → 缓存优先（文件名含 10 位内容指纹，同名即同内容；卫星资源同样适用）
//   其它同源静态    → 先回缓存、后台更新
//
// 版本一致性：每次导航后取 dotnet.js（内嵌资源清单+哈希）的 SHA-256，与缓存里的摘要比对；
// 变了就清空资产缓存，避免新旧资源混用（也避免每发布一版就多占 18 MB）。

const SHELL_CACHE = 'sf-shell-v1';
const ASSET_CACHE = 'sf-assets-v1';
// 版本判据：优先取独立的 boot 配置（部分发布模式会单独输出），本项目实际产物是
// .NET 10 独立 WASM——资源清单与哈希内嵌在 _framework/dotnet.js 里，没有 blazor.boot.json。
const VERSION_PROBES = [
    './_framework/dotnet.boot.js',
    './_framework/blazor.boot.json',
    './_framework/dotnet.js',
];
const BOOT_HASH_KEY = new URL('./__sf/boot-hash', self.location).href;

// 预缓存清单：启动页 + 入口脚本 + 图标（体积合计约 0.5 MB）
const SHELL_ASSETS = [
    './',
    './index.html',
    './app.css',
    './main.js',
    './js/interop.js',
    './js/files.js',
    './js/lifecycle.js',
    './manifest.webmanifest',
    './favicon.ico',
    './icon.webp',
    './icons/icon-192.png',
    './icons/icon-512.png',
    './icons/icon-maskable-512.png',
    './icons/apple-touch-icon.png',
];

// 入口文件按路径后缀判定（用后缀而非绝对路径，子路径部署同样成立）
const ENTRY_SUFFIXES = [
    '/index.html',
    '/main.js',
    '/app.css',
    '/manifest.webmanifest',
    '/sw.js',
    '/_framework/dotnet.js',
    '/_framework/dotnet.boot.js',
    '/_framework/blazor.boot.json',
];
// 卫星资源与静态 Web 资产不带指纹，走网络优先
const ENTRY_DIR_MARKERS = ['/_framework/en-US/', '/_content/'];

// .NET WASM 发布产物形如 Avalonia.Base.2yk57afi7e.wasm / dotnet.runtime.v2rwe8u38b.js
const FINGERPRINTED = /\/[^/]+\.[a-z0-9]{10}\.(?:wasm|js)$/;

const isEntry = (pathname) =>
    ENTRY_SUFFIXES.some((suffix) => pathname.endsWith(suffix)) ||
    ENTRY_DIR_MARKERS.some((marker) => pathname.includes(marker));

const isFingerprinted = (pathname) => FINGERPRINTED.test(pathname);

// ── 安装：预缓存 shell（单条失败不阻断整体安装）────────────────────────────
self.addEventListener('install', (event) => {
    event.waitUntil((async () => {
        const cache = await caches.open(SHELL_CACHE);
        await Promise.all(SHELL_ASSETS.map(async (asset) => {
            try {
                await cache.add(asset);
            } catch (err) {
                console.warn(`SeatFlow SW: 预缓存失败 ${asset}`, err);
            }
        }));
        // 静默更新：新版本 SW 立即接管，不打断当前会话；用户下次打开即新版本
        await self.skipWaiting();
    })());
});

// ── 激活：清掉旧版本的缓存，接管未受控的页面 ────────────────────────────────
self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keep = new Set([SHELL_CACHE, ASSET_CACHE]);
        const names = await caches.keys();
        await Promise.all(names.filter((name) => !keep.has(name)).map((name) => caches.delete(name)));
        await self.clients.claim();
    })());
});

// ── 请求分流 ────────────────────────────────────────────────────────────────
self.addEventListener('fetch', (event) => {
    const request = event.request;
    if (request.method !== 'GET') return;

    const url = new URL(request.url);
    if (url.origin !== self.location.origin) return;
    // Range 请求（音视频/断点续传）不经过缓存，避免返回 200 完整响应
    if (request.headers.has('range')) return;

    if (request.mode === 'navigate') {
        event.respondWith(handleNavigate(event));
    } else if (isFingerprinted(url.pathname)) {
        event.respondWith(cacheFirst(request, ASSET_CACHE));
    } else if (isEntry(url.pathname)) {
        event.respondWith(networkFirst(request, SHELL_CACHE));
    } else {
        event.respondWith(staleWhileRevalidate(event, request));
    }
});

// 导航：网络优先（始终拿最新的 index.html），断网回退缓存
async function handleNavigate(event) {
    const request = event.request;
    try {
        const response = await fetch(request);
        if (response && response.ok) {
            const cache = await caches.open(SHELL_CACHE);
            // 固定以 ./index.html 为键：站内可能带查询串导航，缓存键必须稳定
            await cache.put('./index.html', response.clone());
            event.waitUntil(syncRuntimeVersion());
        }
        return response;
    } catch (err) {
        const cached = await caches.match('./index.html', { cacheName: SHELL_CACHE });
        if (cached) return cached;
        throw err;
    }
}

async function networkFirst(request, cacheName) {
    try {
        const response = await fetch(request);
        if (response && response.ok) {
            const cache = await caches.open(cacheName);
            await cache.put(request, response.clone());
        }
        return response;
    } catch (err) {
        const cached = await caches.match(request);
        if (cached) return cached;
        throw err;
    }
}

async function cacheFirst(request, cacheName) {
    const cached = await caches.match(request);
    if (cached) return cached;

    const response = await fetch(request);
    if (response && response.ok) {
        const cache = await caches.open(cacheName);
        await cache.put(request, response.clone());
    }
    return response;
}

async function staleWhileRevalidate(event, request) {
    const cache = await caches.open(ASSET_CACHE);
    const cached = await cache.match(request);

    const network = fetch(request)
        .then(async (response) => {
            if (response && response.ok) await cache.put(request, response.clone());
            return response;
        })
        .catch(() => null);

    if (cached) {
        // 有缓存就先给缓存，后台更新（失败无所谓）
        event.waitUntil(network);
        return cached;
    }

    const fresh = await network;
    if (fresh) return fresh;
    throw new Error(`SeatFlow SW: 离线且无缓存 ${request.url}`);
}

// ── 版本一致性：dotnet.js（资源清单+哈希）摘要变化 ⇒ 清空资产缓存 ───────────
async function sha256Hex(buffer) {
    const digest = await crypto.subtle.digest('SHA-256', buffer);
    return Array.from(new Uint8Array(digest), (b) => b.toString(16).padStart(2, '0')).join('');
}

async function fetchVersionDescriptor() {
    for (const url of VERSION_PROBES) {
        try {
            const response = await fetch(url, { cache: 'no-store' });
            if (response.ok) return await response.arrayBuffer();
        } catch (err) {
            // 该候选不存在或离线：试下一个
        }
    }
    return null;
}

async function syncRuntimeVersion() {
    try {
        const descriptor = await fetchVersionDescriptor();
        if (!descriptor) return;

        const hash = await sha256Hex(descriptor);
        const cache = await caches.open(SHELL_CACHE);
        const stored = await cache.match(BOOT_HASH_KEY);
        const previous = stored ? (await stored.text()).trim() : '';

        if (previous && previous !== hash) {
            // 新版本发布：旧指纹资源不会再被请求，直接清掉（下次打开重新按需下载）
            await caches.delete(ASSET_CACHE);
            console.info('SeatFlow SW: 检测到新版本，已清空资源缓存');
        }
        if (previous !== hash) {
            await cache.put(BOOT_HASH_KEY, new Response(hash));
        }
    } catch (err) {
        // 离线或摘要不可用：保持现有缓存不动
        console.warn('SeatFlow SW: 版本比对跳过', err);
    }
}
