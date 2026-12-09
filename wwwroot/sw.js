const cachePrefix = 'campus-connect-public-';
const cacheName = cachePrefix + 'v1';
const offlinePath = '/offline.html';
const iconPath = '/icons/icon-192.png';
const publicPaths = [
  offlinePath,
  '/css/site.css',
  '/lib/bootstrap/dist/css/bootstrap.min.css',
  '/Images/LOGO.png',
  iconPath
];

self.addEventListener('install', (event) => {
  const assets = publicPaths.map((path) => new Request(path, {
    credentials: 'omit',
    redirect: 'error',
    cache: 'reload'
  }));
  event.waitUntil(caches.open(cacheName).then((cache) => cache.addAll(assets)));
});

self.addEventListener('activate', (event) => {
  event.waitUntil((async () => {
    const names = await caches.keys();
    await Promise.all(names
      .filter((name) => name.startsWith(cachePrefix) && name !== cacheName)
      .map((name) => caches.delete(name)));
    await self.clients.claim();
  })());
});

self.addEventListener('fetch', (event) => {
  const { request } = event;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin) return;

  if (request.mode === 'navigate') {
    event.respondWith(fetch(request).catch(async () => {
      const offline = await caches.match(offlinePath, { cacheName });
      return offline || Response.error();
    }));
  } else if (request.method === 'GET' && !url.search && publicPaths.includes(url.pathname)) {
    event.respondWith(caches.match(request, { cacheName }).then((hit) => hit || fetch(request)));
  }
});

function appUrl(value) {
  try {
    const url = new URL(typeof value === 'string' ? value : '/', self.location.origin);
    if (url.origin === self.location.origin && url.protocol === self.location.protocol
        && !url.username && !url.password) {
      return url.href;
    }
  } catch {
    // Use the home page when the notification destination cannot be read.
  }
  return new URL('/', self.location.origin).href;
}

self.addEventListener('push', (event) => {
  let payload;
  try {
    payload = event.data?.json();
  } catch {
    // The generic alert is also safe for an unreadable payload.
  }
  const { title, body, url, tag } = payload || {};
  event.waitUntil(self.registration.showNotification(
    typeof title === 'string' && title.trim() ? title : 'Campus Connect · Volta',
    {
      body: typeof body === 'string' && body.trim() ? body : 'Confira o andamento da volta no Campus Connect.',
      icon: iconPath,
      badge: iconPath,
      tag: typeof tag === 'string' && tag.trim() ? tag : 'campusconnect-return',
      data: { url: appUrl(url) }
    }
  ));
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const url = appUrl(event.notification.data?.url);
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    const existing = windows.find((client) => client.url === url)
      || windows.find((client) => new URL(client.url).origin === self.location.origin);
    if (existing && await existing.focus().catch(() => null)) return;
    await self.clients.openWindow(url);
  })());
});
