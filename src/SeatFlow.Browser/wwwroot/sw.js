// SeatFlow PWA Service Worker（站点根作用域，classic script，随 wwwroot 发布）
//
// 目标：安装为独立应用；装过一次之后断网仍能启动（数据本就在 IndexedDB）。
//
// 分流原则（与 Cloudflare Pages 的响应头策略互补：_headers 对入口给 no-cache，
// 对 _framework 下带指纹的 wasm/dat 给 immutable）：
//   导航            → 网络优先，失败回退缓存的根路径 './'（已缓存的最新 index.html）
//   入口文件        → 网络优先（index.html / dotnet.js 等不带指纹，cache-first 会把人钉在旧版本）
//   带指纹的 _framework 资源 → 缓存优先（文件名含 10 位内容指纹，同名即同内容）
//   其它同源静态    → 先回缓存、后台更新
//
// 分流判定表（按 Release 产物核对过；回归时照这张表检查）：
//   Avalonia.Base.2yk57afi7e.wasm          → 指纹资源（cache-first）
//   dotnet.native.6ilbvndvcf.js            → 指纹资源
//   dotnet.runtime.v2rwe8u38b.js           → 指纹资源
//   en-US/…resources.jpyogxnxkr.wasm       → 指纹资源（卫星资源同样带指纹）
//   icudt_CJK.tjcz0u77k5.dat               → 指纹资源
//   _framework/dotnet.js                   → 入口（network-first，版本清单内嵌于此）
//   index.html / main.js / app.css         → 入口
//   _content/Avalonia.Browser/avalonia.js  → 入口（无指纹）
//
// 「装过一次就能离线开」靠两步合起来保证：
//   1) install 预缓存 shell（含版本清单 _framework/dotnet.js）；
//   2) 页面启动后把本次真正加载过的资源 postMessage 给本 SW 回填（见 main.js 的 startOfflineWarmup）——
//      SW 只能拦截它接管之后的请求，首批运行时资源在注册前就已取回，只靠 install 会缺。
//
// 版本一致性：每次导航后取版本清单的 SHA-256，与缓存的摘要比对；
// 变了就在**下一次导航开始时**清空资产缓存（不在页面加载中途删，避免抹掉新一代条目）。

const SHELL_CACHE = 'sf-shell-v1';
const ASSET_CACHE = 'sf-assets-v1';
const PURGE_FLAG_KEY = './__sf/purge-pending';
const BOOT_HASH_KEY = './__sf/boot-hash';

// 版本判据：本项目产物是 .NET 10 独立 WASM——资源清单与哈希内嵌在 _framework/dotnet.js，
// 没有 blazor.boot.json；后两个候选只是兼容其它发布布局的兜底。
const VERSION_PROBES = [
    './_framework/dotnet.js',
    './_framework/dotnet.boot.js',
    './_framework/blazor.boot.json',
];

// 预缓存清单：启动页 + 入口脚本 + 图标（体积合计约 0.5 MB）
// 启动页只列 './'：Pages 把 /index.html 308 重定向到 /，单独再缓存 index.html 只会多存一份重定向结果。
const SHELL_ASSETS = [
    './',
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
    // 版本清单与运行时入口：不带指纹，必须在 install 时就落到缓存，
    // 否则「首次在线访问后立刻断网」的第二次启动会卡在模块导入失败。
    './_framework/dotnet.js',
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
// 兜底：卫星资源/静态 Web 资产若某天不再带指纹，也按「入口」走网络优先。
// （当前产物里它们是带指纹的，会先命中下面的指纹判定。）
const ENTRY_DIR_MARKERS = ['/_framework/en-US/', '/_content/'];

// .NET WASM 发布产物形如 Avalonia.Base.2yk57afi7e.wasm / dotnet.runtime.v2rwe8u38b.js / icudt_CJK.tjcz0u77k5.dat
const FINGERPRINTED = /\/[^/]+\.[a-z0-9]{10}\.(?:wasm|js|dat)$/;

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

// ── 激活：清掉本 SW 的旧版本缓存，接管未受控的页面 ──────────────────────────
self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keep = new Set([SHELL_CACHE, ASSET_CACHE]);
        const names = await caches.keys();
        // 只动本 SW 命名的缓存（sf-*），别碰同源上其它 Service Worker 的缓存
        await Promise.all(names
            .filter((name) => name.startsWith('sf-') && !keep.has(name))
            .map((name) => caches.delete(name)));
        await self.clients.claim();
    })());
});

// ── 页面启动后的离线预热：把本次实际加载过的资源回填进缓存 ───────────────────
self.addEventListener('message', (event) => {
    const data = event.data;
    if (!data || data.type !== 'sf:precache' || !Array.isArray(data.urls)) return;
    event.waitUntil(warmupCache(data.urls));
});

async function warmupCache(urls) {
    const cache = await caches.open(ASSET_CACHE);
    const scope = self.registration.scope;
    for (const raw of urls.slice(0, 2000)) {
        let url;
        try {
            url = new URL(raw);
        } catch (err) {
            continue;
        }
        if (url.origin !== self.location.origin || !url.href.startsWith(scope)) continue;
        try {
            if (await cache.match(url.href)) continue;
            // no-cache：走 HTTP 缓存重校验，通常命中 304，不会重下 18 MB
            const response = await fetch(url.href, { cache: 'no-cache' });
            if (response.ok) await cache.put(url.href, response.clone());
        } catch (err) {
            // 单条失败（配额、网络抖动）不影响其余资源
        }
    }
}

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

// 导航：网络优先（始终拿最新的启动页），断网回退缓存的根路径 './'
async function handleNavigate(event) {
    const request = event.request;

    // 上一轮导航检测到新版本时只打了标记，这里（新页面还没开始请求资源）才真正清缓存
    await runPendingPurge();

    try {
        const response = await fetch(request);
        if (response && response.ok) {
            try {
                // 导航到 /index.html 时 Pages 会 308 重定向到 /，redirected 为 true 的响应绝不能写入
                // 根键 './'；否则根键会被重定向响应独占，离线回退拿到的就不是真正的启动页。
                // 只允许作用域根路径的导航写入根键（根部署为 '/'，子路径部署为 '/sub/'），
                // 避免将来新增其它 200 HTML 路由时覆盖离线启动页。
                const scopePath = new URL(self.registration.scope).pathname;
                if (response.redirected === false && new URL(request.url).pathname === scopePath) {
                    const cache = await caches.open(SHELL_CACHE);
                    // 固定以 './' 为键：导航地址可能带查询串，缓存键必须稳定
                    await cache.put('./', response.clone());
                }
            } catch (err) {
                console.warn('SeatFlow SW: 缓存启动页失败', err);
            }
            event.waitUntil(syncRuntimeVersion());
        }
        return response;
    } catch (err) {
        const cached = await caches.match('./', { cacheName: SHELL_CACHE });
        if (cached) return cached;
        throw err;
    }
}

async function networkFirst(request, cacheName) {
    try {
        const response = await fetch(request);
        if (response && response.ok) {
            // 缓存记账是尽力而为：写缓存失败不能把已经拿到的响应变成失败
            try {
                const cache = await caches.open(cacheName);
                await cache.put(request, response.clone());
            } catch (err) {
                console.warn(`SeatFlow SW: 缓存 ${request.url} 失败`, err);
            }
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
        try {
            const cache = await caches.open(cacheName);
            await cache.put(request, response.clone());
        } catch (err) {
            console.warn(`SeatFlow SW: 缓存 ${request.url} 失败`, err);
        }
    }
    return response;
}

async function staleWhileRevalidate(event, request) {
    // 查全部缓存：install 预缓存的图标在 SHELL_CACHE 里，不能只看 ASSET_CACHE
    const cached = await caches.match(request);

    const network = fetch(request)
        .then(async (response) => {
            if (response && response.ok) {
                try {
                    const cache = await caches.open(ASSET_CACHE);
                    await cache.put(request, response.clone());
                } catch (err) {
                    console.warn(`SeatFlow SW: 缓存 ${request.url} 失败`, err);
                }
            }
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

// ── 版本一致性：版本清单摘要变化 ⇒ 下一次导航时清空资产缓存 ─────────────────
async function sha256Hex(buffer) {
    const digest = await crypto.subtle.digest('SHA-256', buffer);
    return Array.from(new Uint8Array(digest), (b) => b.toString(16).padStart(2, '0')).join('');
}

// 版本清单可能是 JS（dotnet.js / dotnet.boot.js）或 JSON（blazor.boot.json），
// 但绝不能是 HTML：中间层（CDN/Worker/SPA 兜底）常把「未知路径」回成 200 的 HTML 页，
// 直接拿它算摘要会让版本信号失真（内容不变 ⇒ 新版本永远不清理；或内容变化 ⇒ 误清缓存）。
const HTML_LIKE_CONTENT_TYPE = /^(?:text\/html|application\/xhtml\+xml)\b/i;
// 清单文件本身只有几十到几百 KB，超过这个量级的「清单」肯定不对
const MAX_DESCRIPTOR_BYTES = 8 * 1024 * 1024;

let descriptorWarned = false;

function warnDescriptorOnce(message) {
    if (descriptorWarned) return;
    descriptorWarned = true;
    console.warn(`SeatFlow SW: ${message}`);
}

// 跳过 UTF-8 BOM 与前导空白后看首字节：'<' 说明是 HTML 文档（而不是 JS/JSON）
function looksLikeHtml(buffer) {
    const bytes = new Uint8Array(buffer);
    let i = 0;
    if (bytes.length >= 3 && bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf) i = 3;
    while (i < bytes.length &&
           (bytes[i] === 0x20 || bytes[i] === 0x09 || bytes[i] === 0x0a || bytes[i] === 0x0d)) {
        i++;
    }
    return i < bytes.length && bytes[i] === 0x3c;
}

async function fetchVersionDescriptor() {
    for (const url of VERSION_PROBES) {
        try {
            const response = await fetch(url, { cache: 'no-store' });
            if (!response.ok) continue;

            const contentType = (response.headers.get('content-type') || '').toLowerCase();
            if (HTML_LIKE_CONTENT_TYPE.test(contentType)) {
                warnDescriptorOnce(`版本清单 ${url} 返回 HTML（${contentType}），已跳过`);
                continue;
            }

            const buffer = await response.arrayBuffer();
            // content-type 缺失或被设错时（部分托管给 octet-stream / text/plain）再按首字节判一次
            if (looksLikeHtml(buffer)) {
                warnDescriptorOnce(`版本清单 ${url} 内容像 HTML，已跳过`);
                continue;
            }
            if (buffer.byteLength === 0 || buffer.byteLength > MAX_DESCRIPTOR_BYTES) {
                warnDescriptorOnce(`版本清单 ${url} 体积异常（${buffer.byteLength} 字节），已跳过`);
                continue;
            }
            return buffer;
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
            // 新版本发布：打标记，下一次导航开始时清理（此刻页面正在写入新一代条目，不能删）
            await cache.put(PURGE_FLAG_KEY, new Response(hash));
        }
        if (previous !== hash) {
            await cache.put(BOOT_HASH_KEY, new Response(hash));
        }
    } catch (err) {
        // 离线或摘要不可用：保持现有缓存不动
        console.warn('SeatFlow SW: 版本比对跳过', err);
    }
}

async function runPendingPurge() {
    try {
        const cache = await caches.open(SHELL_CACHE);
        const flag = await cache.match(PURGE_FLAG_KEY);
        if (!flag) return;
        await caches.delete(ASSET_CACHE);
        await cache.delete(PURGE_FLAG_KEY);
        console.info('SeatFlow SW: 已清理上一代资源缓存');
    } catch (err) {
        console.warn('SeatFlow SW: 清理旧缓存失败', err);
    }
}
